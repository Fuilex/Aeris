using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Aeris.Core.Models;
using Aeris.Core.Services;

namespace Aeris.Windows.Services;

/// <summary>
/// User-SID-scoped local named-pipe IPC server for aeris-cli, Stream Deck, PowerToys, and OBS (A23).
/// Security: ACL grants access ONLY to the current Windows user SID; denies NetworkSid and all other users.
/// Strictly dispatches only whitelisted Aeris commands — never executes arbitrary shell commands.
/// </summary>
public sealed class AerisIpcServer : IDisposable
{
    private readonly AirPodsManager _manager;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _pipeName;
    private bool _disposed;

    public string PipeName => _pipeName;

    public AerisIpcServer(AirPodsManager manager)
    {
        _manager = manager;
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "local";
        _pipeName = AerisIpcProtocol.GetUserScopedPipeName(sid);
    }

    public void Start()
    {
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var currentSid = WindowsIdentity.GetCurrent().User;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                var sec = new PipeSecurity();
                sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
                if (currentSid is not null)
                    sec.AddAccessRule(new PipeAccessRule(currentSid, PipeAccessRights.FullControl, AccessControlType.Allow));

                pipe = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    4,
                    PipeTransmissionMode.Message,
                    PipeOptions.Asynchronous,
                    8192,
                    32768,
                    sec);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => HandleClientAsync(connected, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                return;
            }
            catch
            {
                pipe?.Dispose();
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                byte[] buf = new byte[8192];
                int n = await AerisServicePipes.ReadMessageAsync(pipe, buf, ct).ConfigureAwait(false);
                if (n <= 0) return;

                string json = Encoding.UTF8.GetString(buf, 0, n);
                AerisIpcRequest? req = JsonSerializer.Deserialize<AerisIpcRequest>(json);
                AerisIpcResponse resp = req is null || !AerisIpcProtocol.IsAllowedCommand(req.Command)
                    ? new AerisIpcResponse(AerisIpcProtocol.SchemaVersion, AerisCliExitCodes.InvalidArguments, false, "Unknown or disallowed command.")
                    : await DispatchAsync(req).ConfigureAwait(false);

                byte[] reply = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(resp));
                await pipe.WriteAsync(reply, ct).ConfigureAwait(false);
            }
            catch
            {
                // Client disconnected
            }
        }
    }

    private async Task<AerisIpcResponse> DispatchAsync(AerisIpcRequest req)
    {
        string cmd = req.Command.Trim().ToLowerInvariant();
        string[] args = req.Args ?? [];
        var st = _manager.CurrentState;

        switch (cmd)
        {
            case "status":
            {
                var payload = new
                {
                    connected = st.IsConnected,
                    deviceName = st.FriendlyName,
                    model = st.HardwareModel.ToString(),
                    mode = st.EffectiveListeningMode?.ToString() ?? "Unknown",
                    battery = new
                    {
                        left = st.Battery.LeftPercent,
                        right = st.Battery.RightPercent,
                        casePct = st.Battery.EffectiveCasePercent,
                        single = st.Battery.SinglePercent,
                        source = st.Battery.Source.ToString()
                    },
                    conversationAwareness = st.EffectiveConversationAwareness,
                    volumePercent = (int)Math.Round(_manager.CurrentVolume.Level * 100),
                    muted = _manager.CurrentVolume.IsMuted,
                    rulesPaused = _manager.StateCoordinator.AreRulesPaused
                };
                return Ok("ok", payload);
            }
            case "devices":
            {
                var list = st.KnownPairs.Select(p => new
                {
                    name = p.DisplayName,
                    model = p.Model.ToString(),
                    connected = p.IsConnected,
                    active = p.IsSelected
                }).ToList();
                return Ok("ok", list);
            }
            case "battery":
            {
                var b = new
                {
                    left = st.Battery.LeftPercent,
                    right = st.Battery.RightPercent,
                    casePct = st.Battery.EffectiveCasePercent,
                    single = st.Battery.SinglePercent,
                    source = st.Battery.Source.ToString(),
                    precisionStep = st.Battery.PrecisionStep
                };
                return Ok("ok", b);
            }
            case "mode":
            {
                if (!st.IsConnected) return Fail(AerisCliExitCodes.DeviceNotConnected, "AirPods not connected.");
                if (args.Length == 0) return Fail(AerisCliExitCodes.InvalidArguments, "Specify off|transparency|adaptive|anc|cycle.");
                string target = args[0].ToLowerInvariant();
                if (target == "cycle")
                {
                    await _manager.CycleListeningModeAsync().ConfigureAwait(false);
                    return Ok("Mode cycled.");
                }
                ListeningMode? parsed = target switch
                {
                    "off" => ListeningMode.Off,
                    "transparency" or "transp" => ListeningMode.Transparency,
                    "adaptive" => ListeningMode.Adaptive,
                    "anc" or "nc" or "noisecancellation" => ListeningMode.NoiseCancellation,
                    _ => null
                };
                if (!parsed.HasValue) return Fail(AerisCliExitCodes.InvalidArguments, $"Invalid mode '{target}'.");
                var res = await _manager.SetListeningModeAsync(parsed.Value).ConfigureAwait(false);
                return res is NoiseControlTransitionResult.Confirmed or NoiseControlTransitionResult.Pending or NoiseControlTransitionResult.Idle
                    ? Ok($"Mode set to {parsed.Value}.")
                    : Fail(AerisCliExitCodes.CommandFailed, $"Mode change failed: {res}");
            }
            case "profile":
            {
                if (args.Length == 0) return Fail(AerisCliExitCodes.InvalidArguments, "Specify profile id or name.");
                string q = string.Join(' ', args);
                var prof = _manager.Settings.ScenarioProfiles.FirstOrDefault(p =>
                    string.Equals(p.Id, q, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Name, q, StringComparison.OrdinalIgnoreCase));
                if (prof is null) return Fail(AerisCliExitCodes.InvalidArguments, $"Scenario profile '{q}' not found.");
                await _manager.ApplyScenarioProfileAsync(prof).ConfigureAwait(false);
                return Ok($"Applied profile '{prof.Name}'.");
            }
            case "conversation":
            {
                if (args.Length == 0) return Fail(AerisCliExitCodes.InvalidArguments, "Specify on|off|toggle.");
                bool next = args[0].ToLowerInvariant() switch
                {
                    "on" => true,
                    "off" => false,
                    _ => !(st.EffectiveConversationAwareness == true)
                };
                await _manager.SetConversationAwarenessAsync(next).ConfigureAwait(false);
                return Ok($"Conversation Awareness {(next ? "ON" : "OFF")}.");
            }
            case "mic":
            {
                if (args.Length > 0 && args[0].Equals("mute", StringComparison.OrdinalIgnoreCase))
                {
                    _manager.ToggleMute();
                    return Ok("Toggled audio mute.");
                }
                return Fail(AerisCliExitCodes.InvalidArguments, "Usage: mic mute");
            }
            case "automation":
            {
                if (args.Length > 0 && args[0].Equals("pause", StringComparison.OrdinalIgnoreCase))
                {
                    _manager.StateCoordinator.PauseAutomations(TimeSpan.FromHours(1));
                    return Ok("Automations paused for 1 hour.");
                }
                if (args.Length > 0 && args[0].Equals("resume", StringComparison.OrdinalIgnoreCase))
                {
                    _manager.StateCoordinator.ResumeAutomations();
                    return Ok("Automations resumed.");
                }
                return Fail(AerisCliExitCodes.InvalidArguments, "Usage: automation pause|resume");
            }
            case "restore":
            {
                bool ok = await _manager.UndoLastAutomatedChangeAsync().ConfigureAwait(false);
                return ok ? Ok("Restored previous state.") : Ok("No recent automated change to restore.");
            }
            case "eq":
            {
                if (args.Length >= 2 && args[0].Equals("preset", StringComparison.OrdinalIgnoreCase))
                {
                    string name = string.Join(' ', args.Skip(1));
                    bool ok = await _manager.ApplyEqPresetByNameAsync(name).ConfigureAwait(false);
                    return ok ? Ok($"EQ preset '{name}' applied.") : Fail(AerisCliExitCodes.CommandFailed, $"EQ preset '{name}' not found or AAP unavailable.");
                }
                return Fail(AerisCliExitCodes.InvalidArguments, "Usage: eq preset <name>");
            }
            default:
                return Fail(AerisCliExitCodes.InvalidArguments, "Unsupported command.");
        }
    }

    private static AerisIpcResponse Ok(string msg, object? data = null)
    {
        JsonElement? el = data is null ? null : JsonSerializer.SerializeToElement(data);
        return new AerisIpcResponse(AerisIpcProtocol.SchemaVersion, AerisCliExitCodes.Success, true, msg, el);
    }

    private static AerisIpcResponse Fail(int code, string msg) =>
        new(AerisIpcProtocol.SchemaVersion, code, false, msg, null);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}
