using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Aeris.Core.Services;

namespace Aeris.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage();
            return AerisCliExitCodes.Success;
        }

        bool asJson = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));
        string[] filtered = args.Where(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (filtered.Length == 0)
        {
            PrintUsage();
            return AerisCliExitCodes.InvalidArguments;
        }

        string cmd = filtered[0];
        string[] cmdArgs = filtered.Skip(1).ToArray();
        if (!AerisIpcProtocol.IsAllowedCommand(cmd))
        {
            WriteError(asJson, AerisCliExitCodes.InvalidArguments, $"Unsupported command '{cmd}'.");
            return AerisCliExitCodes.InvalidArguments;
        }

        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "local";
        string pipeName = AerisIpcProtocol.GetUserScopedPipeName(sid);

        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
            pipe.ReadMode = PipeTransmissionMode.Message;

            var req = new AerisIpcRequest(AerisIpcProtocol.SchemaVersion, cmd, cmdArgs);
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(req));
            await pipe.WriteAsync(payload, cts.Token).ConfigureAwait(false);

            byte[] buf = new byte[32768];
            int total = 0;
            do
            {
                int n = await pipe.ReadAsync(buf.AsMemory(total), cts.Token).ConfigureAwait(false);
                if (n == 0) break;
                total += n;
            }
            while (!pipe.IsMessageComplete && total < buf.Length);

            string rawResp = Encoding.UTF8.GetString(buf, 0, total);
            var resp = JsonSerializer.Deserialize<AerisIpcResponse>(rawResp);
            if (resp is null)
            {
                WriteError(asJson, AerisCliExitCodes.CommandFailed, "Invalid response from Aeris.");
                return AerisCliExitCodes.CommandFailed;
            }

            if (asJson)
            {
                Console.WriteLine(rawResp);
            }
            else if (resp.Data.HasValue)
            {
                Console.WriteLine(JsonSerializer.Serialize(resp.Data.Value, new JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                Console.WriteLine(resp.Message);
            }

            return resp.ExitCode;
        }
        catch (TimeoutException)
        {
            WriteError(asJson, AerisCliExitCodes.AppNotRunning, "Aeris is not running or did not respond.");
            return AerisCliExitCodes.AppNotRunning;
        }
        catch (OperationCanceledException)
        {
            WriteError(asJson, AerisCliExitCodes.Timeout, "Timed out waiting for Aeris IPC.");
            return AerisCliExitCodes.Timeout;
        }
        catch (Exception ex)
        {
            WriteError(asJson, AerisCliExitCodes.AppNotRunning, $"Could not connect to Aeris: {ex.Message}");
            return AerisCliExitCodes.AppNotRunning;
        }
    }

    private static void WriteError(bool asJson, int exitCode, string message)
    {
        if (asJson)
        {
            var err = new AerisIpcResponse(AerisIpcProtocol.SchemaVersion, exitCode, false, message);
            Console.WriteLine(JsonSerializer.Serialize(err));
        }
        else
        {
            Console.Error.WriteLine(message);
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Aeris 3 CLI (local user-scoped IPC, schema v1)");
        Console.WriteLine("Usage: aeris-cli <command> [args] [--json]");
        Console.WriteLine("Commands:");
        Console.WriteLine("  status [--json]           Show active AirPods connection, mode, and battery");
        Console.WriteLine("  devices [--json]          List known AirPods pairs");
        Console.WriteLine("  mode <off|transparency|adaptive|anc|cycle>");
        Console.WriteLine("  profile <name|id>         Apply a scenario profile");
        Console.WriteLine("  eq preset <name>          Apply a saved hardware EQ preset");
        Console.WriteLine("  conversation <on|off|toggle>");
        Console.WriteLine("  battery [--json]          Show battery levels and source");
        Console.WriteLine("  mic mute                  Toggle audio mute");
        Console.WriteLine("  automation <pause|resume> Pause (1h) or resume local rules");
        Console.WriteLine("  restore                   Undo last automated change");
    }
}
