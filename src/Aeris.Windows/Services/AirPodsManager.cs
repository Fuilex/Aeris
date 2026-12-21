using Aeris.Core.Models;
using Aeris.Core.Protocol;
using Aeris.Core.Services;

namespace Aeris.Windows.Services;

/// <summary>
/// Central orchestrator uniting Bluetooth PnP, passive BLE Continuity, the integrated AerisService
/// (WinUSB + usbip-win2 HCI/L2CAP proxy) AAP channel, Core Audio endpoint volume, and Ear Detection media automation.
/// In --demo mode, uses DemoAirPodsProvider exclusively.
/// </summary>
public sealed class AirPodsManager : IDisposable
{
    private readonly JsonSettingsService _settingsService;
    private readonly DeviceAssetManager _assetManager;
    private readonly BluetoothDeviceService _bluetoothService = new();
    private readonly AirPodsDiscoveryService _bleDiscovery = new();
    private readonly AerisServiceMonitor _serviceMonitor = new();
    private readonly AerisAapClient _aapClient = new();
    private readonly AudioEndpointService _audioService = new();
    private readonly EarDetectionMediaService _mediaService = new();
    private readonly BatteryAggregator _batteryAggregator = new();
    private readonly NoiseControlCoordinator _noiseCoordinator = new();
    private readonly DemoAirPodsProvider? _demoProvider;
    private readonly Timer? _connectionWatchTimer;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _aapConnectGate = new(1, 1);
    private readonly SemaphoreSlim _connectToPcGate = new(1, 1);

    private AirPodsDeviceState _state = new();
    private VolumeState _volumeState = new(0f, false, false, null);
    private AppSettings _settings;
    private AirPodsModel? _lastBleModel;
    private AirPodsColor? _lastBleColor;
    private AirPodsModel? _lastAapModel;
    private bool _wasConnected;
    private volatile bool _isConnectingToPc;
    private int _refreshPending;
    private int _aapConsecutiveFailures;
    private int _bleOtherDeviceStreak;
    private DateTimeOffset _lastBleOtherDeviceUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastDisconnectUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastConnectAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAapAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _otherDeviceToastSnoozeUntilUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public bool IsDemoMode { get; }
    public AppSettings Settings => _settings;
    public DeviceAssetManager AssetManager => _assetManager;
    public AirPodsDeviceState CurrentState => _state;
    public VolumeState CurrentVolume => _volumeState;
    public DemoAirPodsProvider? DemoProvider => _demoProvider;

    public event EventHandler<AirPodsDeviceState>? StateChanged;
    public event EventHandler<VolumeState>? VolumeChanged;
    public event EventHandler<AirPodsDeviceState>? DeviceConnected;
    public event EventHandler<AirPodsDeviceState>? DeviceDisconnected;
    public event EventHandler<(AirPodsDeviceState State, int Percent)>? LowBatteryAlert;
    public event EventHandler<AirPodsDeviceState>? ConnectedToOtherDeviceDetected;
    public event EventHandler<string>? StatusMessageRequested;

    public AirPodsManager(bool isDemoMode)
    {
        IsDemoMode = isDemoMode;
        _settingsService = new JsonSettingsService();
        _settings = _settingsService.Load();
        _assetManager = new DeviceAssetManager();

        _mediaService.AutoPauseEnabled = _settings.AutoPauseOnEarRemove;
        _mediaService.AutoResumeEnabled = _settings.AutoResumeOnEarInsert;

        _noiseCoordinator.StateChanged += OnNoiseCoordinatorStateChanged;

        if (isDemoMode)
        {
            _demoProvider = new DemoAirPodsProvider();
            _noiseCoordinator.AttachTransport(new DemoListeningModeTransport(
                _noiseCoordinator,
                () => _demoProvider.SimulateDriverConnected && !_demoProvider.IsDisconnected));
            ApplyDemoPresetInternal(0, fireConnectEvent: false);
        }
        else
        {
            _noiseCoordinator.AttachTransport(_aapClient);
            _bluetoothService.BluetoothRadioStateChanged += OnBluetoothRadioStateChanged;
            _bleDiscovery.ContinuityAdvertisementReceived += OnBleContinuityReceived;
            _serviceMonitor.StatusChanged += OnServiceMonitorStatusChanged;
            _aapClient.PacketParsed += OnAacpPacketParsed;
            _aapClient.StatusChanged += OnAapStatusChanged;
            _audioService.VolumeChanged += OnAudioVolumeChanged;
            _audioService.EndpointTopologyChanged += (_, _) => _ = RefreshRealDevicesAsync();

            _connectionWatchTimer = new Timer(_ => _ = RefreshRealDevicesAsync(), null, Timeout.Infinite, Timeout.Infinite);
        }
    }

    public async Task StartAsync()
    {
        if (IsDemoMode)
        {
            StateChanged?.Invoke(this, _state);
            VolumeChanged?.Invoke(this, _volumeState);
            return;
        }

        AerisClientLog.Info("mgr", $"StartAsync pid={Environment.ProcessId} elevated={Environment.IsPrivilegedProcess}");
        _audioService.Initialize();
        if (Math.Abs(_settings.AudioBalance) >= 0.01)
            _audioService.SetStereoBalance((float)Math.Clamp(_settings.AudioBalance, -1.0, 1.0));
        await _bluetoothService.InitializeAsync().ConfigureAwait(false);
        _serviceMonitor.Start();
        _aapClient.UpdateServiceAvailability(_serviceMonitor.Status);

        if (_bluetoothService.IsBluetoothEnabled)
            _bleDiscovery.Start();

        await RefreshRealDevicesAsync().ConfigureAwait(false);
        _connectionWatchTimer?.Change(TimeSpan.FromMilliseconds(2500), TimeSpan.FromMilliseconds(2500));

        // Right after installer starts AerisService, the USB Bluetooth adapter re-enumerates over 1-7 s.
        // Re-check the WinRT Radio handle and device state so first launch from the installer works immediately.
        _ = Task.Run(async () =>
        {
            foreach (int delayMs in new[] { 1000, 1500, 2000, 2500 })
            {
                await Task.Delay(delayMs).ConfigureAwait(false);
                if (_disposed) return;
                await _bluetoothService.RefreshRadioStateAsync().ConfigureAwait(false);
                if (_bluetoothService.IsBluetoothEnabled && !_bleDiscovery.IsRunning && !_isConnectingToPc)
                    _bleDiscovery.Start();
                await RefreshRealDevicesAsync().ConfigureAwait(false);
            }
        });
    }

    public async Task RefreshRealDevicesAsync()
    {
        if (IsDemoMode || _disposed) return;

        // Serialize refreshes so bursts of Core Audio topology events during iPhone <-> PC handoff
        // never race on _wasConnected, settings.json writes, or concurrent AAP opens.
        if (!await _refreshGate.WaitAsync(0).ConfigureAwait(false))
        {
            Interlocked.Exchange(ref _refreshPending, 1);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _refreshPending, 0);
                if (_disposed) return;
                RefreshRealDevicesCore();
            }
            while (Interlocked.CompareExchange(ref _refreshPending, 0, 1) == 1 && !_disposed);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void RefreshRealDevicesCore()
    {
        var paired = _bluetoothService.GetPairedAppleDevices();
        bool btEnabled = _bluetoothService.IsBluetoothEnabled;

        if (paired.Count == 0)
        {
            var lastModel = _settings.LastConnectedModel ?? AirPodsModel.AirPodsPro2UsbC;
            var lastColor = _settings.LastConnectedColor ?? AirPodsColor.White;
            if (_wasConnected)
            {
                _wasConnected = false;
                _lastDisconnectUtc = DateTimeOffset.UtcNow;
                _aapClient.Disconnect();
            }
            UpdateState(_state with
            {
                FriendlyName = _settings.LastConnectedDeviceName ?? "AirPods",
                BluetoothAddress = _settings.LastConnectedDeviceAddress ?? string.Empty,
                ResolvedModel = lastModel,
                DetectedColor = lastColor,
                IsBluetoothEnabled = btEnabled,
                IsPaired = false,
                IsConnected = false,
                DriverStatus = _aapClient.Status,
                ServiceStatus = _serviceMonitor.Status,
                ServiceDetail = _serviceMonitor.Detail
            });
            _audioService.SetTargetDeviceContainer(Guid.Empty, null);
            return;
        }

        var primary = paired.FirstOrDefault(d => _audioService.TryGetActiveEndpointName(d.ContainerId, d.FriendlyName, out _))
            ?? paired.FirstOrDefault(d => string.Equals(d.BluetoothAddress, _settings.LastConnectedDeviceAddress, StringComparison.OrdinalIgnoreCase))
            ?? paired.FirstOrDefault(d => d.IsConnected)
            ?? paired[0];

        // Authoritative zero-paging live connection check:
        // An AirPods headset is actively connected to this PC iff its Core Audio render endpoint
        // is DEVICE_STATE_ACTIVE. If Windows has an active Bluetooth audio endpoint for AirPods,
        // Bluetooth is physically ON even if an older WinRT Radio object went stale during usbip attach.
        bool hasAudioEndpoint = _audioService.TryGetActiveEndpointName(primary.ContainerId, primary.FriendlyName, out _);
        if (hasAudioEndpoint && !btEnabled)
        {
            btEnabled = true;
            _ = _bluetoothService.RefreshRadioStateAsync();
        }
        else if (!btEnabled)
        {
            _ = _bluetoothService.RefreshRadioStateAsync();
        }
        bool isConnected = btEnabled && hasAudioEndpoint;

        var (resolvedModel, isOverride) = AirPodsModelResolver.Resolve(
            primary.BluetoothAddress,
            primary.VendorId,
            primary.ProductId,
            _lastAapModel ?? _lastBleModel,
            primary.FriendlyName,
            _settings.PerDeviceOverrides);

        var resolvedColor = AirPodsModelResolver.ResolveColor(
            primary.BluetoothAddress,
            resolvedModel,
            _lastBleColor,
            _settings.PerDeviceOverrides);

        var caps = DeviceCapabilitiesService.GetCapabilities(resolvedModel);

        if (isConnected && primary.BatteryPercent.HasValue)
        {
            _batteryAggregator.ApplyWindowsHfpFallback(
                primary.BatteryPercent.Value,
                caps.IsOverEarSingleBattery,
                DateTimeOffset.UtcNow,
                isAacpChannelLive: _aapClient.IsConnected);
        }

        bool justConnected = isConnected && !_wasConnected;
        bool shouldEnsureAap = false;
        int aapSettleMs = 0;

        if (isConnected)
        {
            _audioService.SetTargetDeviceContainer(primary.ContainerId, primary.FriendlyName);
            _bleOtherDeviceStreak = 0;

            if (justConnected)
            {
                _aapConsecutiveFailures = 0;
                _settings.LastConnectedDeviceAddress = primary.BluetoothAddress;
                _settings.LastConnectedDeviceName = primary.FriendlyName;
                _settings.LastConnectedModel = resolvedModel;
                _settings.LastConnectedColor = resolvedColor;
                SaveSettings();
            }

            if (CanAttemptAap() && !_aapClient.IsConnected)
            {
                shouldEnsureAap = true;
                // Give Windows A2DP AVDTP + HFP RFCOMM 650 ms to finish handoff from a nearby iPhone
                // before sending L2CAP PSM 0x1001, preventing 0x14 / refused drops on newer AirPods firmware.
                aapSettleMs = justConnected ? 650 : 0;
            }
        }
        else if (_wasConnected || _aapClient.IsConnected)
        {
            _lastDisconnectUtc = DateTimeOffset.UtcNow;
            _aapConsecutiveFailures = 0;
            _audioService.SetTargetDeviceContainer(Guid.Empty, null);
            _aapClient.Disconnect();
            _lastAapModel = null;
            _noiseCoordinator.ResetState();
            _mediaService.Reset();
            _batteryAggregator.Reset();
            _state = _state with { HasReceivedHardwareCustomEq = false };
        }

        var nextState = _state with
        {
            BluetoothAddress = primary.BluetoothAddress,
            ContainerId = primary.ContainerId,
            FriendlyName = primary.FriendlyName,
            VendorId = primary.VendorId,
            ProductId = primary.ProductId,
            ResolvedModel = resolvedModel,
            DetectedColor = resolvedColor,
            IsModelManuallyOverridden = isOverride,
            IsBluetoothEnabled = btEnabled,
            IsPaired = true,
            IsConnected = isConnected,
            Battery = isConnected ? _batteryAggregator.Current : BatteryStatus.Empty,
            EarStateLeft = isConnected ? _state.EarStateLeft : EarDetectionState.Unknown,
            EarStateRight = isConnected ? _state.EarStateRight : EarDetectionState.Unknown,
            ConfirmedListeningMode = isConnected ? _state.ConfirmedListeningMode : null,
            PendingListeningMode = isConnected ? _state.PendingListeningMode : null,
            HasReceivedHardwareCustomEq = isConnected && _state.HasReceivedHardwareCustomEq,
            DriverStatus = _aapClient.Status,
            ServiceStatus = _serviceMonitor.Status,
            ServiceDetail = _serviceMonitor.Detail
        };

        // Commit nextState BEFORE launching AAP open so _state.ContainerId / FriendlyName are always current!
        UpdateState(nextState);

        if (shouldEnsureAap)
        {
            _ = EnsureAapConnectedAsync(
                primary.BluetoothAddress,
                primary.ContainerId,
                primary.FriendlyName,
                initialSettleDelayMs: aapSettleMs,
                forceImmediate: justConnected);
        }

        if (justConnected)
        {
            _wasConnected = true;
            _otherDeviceToastSnoozeUntilUtc = DateTimeOffset.MinValue;
            DeviceConnected?.Invoke(this, nextState);
        }
        else if (!isConnected && _wasConnected)
        {
            _wasConnected = false;
            DeviceDisconnected?.Invoke(this, nextState);
        }
    }

    private bool CanAttemptAap() =>
        _serviceMonitor.Status is AerisServiceStatus.Running or AerisServiceStatus.Starting
        || AerisServicePipes.IsPipeAvailable(AerisServicePipes.AapPipe);

    private async Task EnsureAapConnectedAsync(
        string bluetoothAddress,
        Guid containerId,
        string? friendlyName,
        int initialSettleDelayMs = 0,
        bool forceImmediate = false)
    {
        if (IsDemoMode || _disposed || string.IsNullOrWhiteSpace(bluetoothAddress))
            return;

        double cooldownSec = _aapConsecutiveFailures switch
        {
            0 => 1.5,
            1 => 2.5,
            _ => 4.0
        };
        if (!forceImmediate && (DateTimeOffset.UtcNow - _lastAapAttemptUtc).TotalSeconds < cooldownSec)
            return;

        if (!await _aapConnectGate.WaitAsync(0).ConfigureAwait(false))
            return;

        bool opened = false;
        try
        {
            if (initialSettleDelayMs > 0)
            {
                await Task.Delay(initialSettleDelayMs).ConfigureAwait(false);
                if (_disposed) return;
                // Re-verify the headset is still actively connected to Windows after A2DP/HFP settle
                if (!_audioService.TryGetActiveEndpointName(containerId, friendlyName, out _))
                {
                    AerisClientLog.Info("mgr", $"EnsureAap aborted after settle: endpoint gone ({friendlyName})");
                    return;
                }
            }

            if (_aapClient.IsConnected || !CanAttemptAap())
                return;

            _lastAapAttemptUtc = DateTimeOffset.UtcNow;
            AerisClientLog.Info("mgr", $"EnsureAap attempting addr={bluetoothAddress} svc={_serviceMonitor.Status} settle={initialSettleDelayMs}ms failCount={_aapConsecutiveFailures}");
            opened = await _aapClient.ConnectAsync(bluetoothAddress, _settings.AllowOffModeInBar).ConfigureAwait(false);
            if (opened)
            {
                _aapConsecutiveFailures = 0;
                _serviceMonitor.NotifyConfirmedRunning();
            }
            else
            {
                _aapConsecutiveFailures++;
            }
        }
        finally
        {
            _aapConnectGate.Release();
        }

        // Fast, bounded automatic retry if the first L2CAP open collided with iPhone handoff or service startup
        if (!opened && !_disposed && _aapConsecutiveFailures <= 3 &&
            CanAttemptAap() &&
            _audioService.TryGetActiveEndpointName(containerId, friendlyName, out _))
        {
            int retryDelayMs = _aapConsecutiveFailures * 1200;
            _ = Task.Run(async () =>
            {
                await Task.Delay(retryDelayMs).ConfigureAwait(false);
                if (!_disposed && !_aapClient.IsConnected &&
                    _audioService.TryGetActiveEndpointName(containerId, friendlyName, out _))
                {
                    await EnsureAapConnectedAsync(bluetoothAddress, containerId, friendlyName, initialSettleDelayMs: 0, forceImmediate: true).ConfigureAwait(false);
                }
            });
        }
    }

    private void OnServiceMonitorStatusChanged(object? sender, (AerisServiceStatus Status, string Detail) e)
    {
        if (IsDemoMode || _disposed) return;

        _aapClient.UpdateServiceAvailability(e.Status);
        UpdateState(_state with
        {
            ServiceStatus = e.Status,
            ServiceDetail = e.Detail,
            DriverStatus = _aapClient.Status
        });

        if (e.Status == AerisServiceStatus.Running)
        {
            _aapConsecutiveFailures = 0;
            _ = Task.Run(async () =>
            {
                await _bluetoothService.RefreshRadioStateAsync().ConfigureAwait(false);
                await RefreshRealDevicesAsync().ConfigureAwait(false);
                if (!_disposed && _state.IsConnected && !_aapClient.IsConnected && !string.IsNullOrWhiteSpace(_state.BluetoothAddress))
                {
                    await EnsureAapConnectedAsync(_state.BluetoothAddress, _state.ContainerId, _state.FriendlyName, initialSettleDelayMs: 0, forceImmediate: true).ConfigureAwait(false);
                }
            });
        }
    }

    private void OnBluetoothRadioStateChanged(object? sender, bool enabled)
    {
        if (enabled) _bleDiscovery.Start();
        else _bleDiscovery.Stop();
        _ = RefreshRealDevicesAsync();
    }

    private void OnBleContinuityReceived(object? sender, BleContinuityEvent e)
    {
        if (IsDemoMode || _disposed) return;

        var d = e.Data;
        if (d.Model != AirPodsModel.Unknown)
            _lastBleModel = d.Model;
        _lastBleColor = d.Color;

        if (_state.ProductId.HasValue && AirPodsModelCatalog.TryGetByProductId(_state.ProductId.Value, out var pairedInfo))
        {
            if (d.Model != AirPodsModel.Unknown && pairedInfo.Model != d.Model)
                return;
        }

        var (model, isOverride) = AirPodsModelResolver.Resolve(
            _state.BluetoothAddress, _state.VendorId, _state.ProductId, _lastAapModel ?? _lastBleModel, _state.FriendlyName, _settings.PerDeviceOverrides);
        var color = AirPodsModelResolver.ResolveColor(_state.BluetoothAddress, model, _lastBleColor, _settings.PerDeviceOverrides);
        var caps = DeviceCapabilitiesService.GetCapabilities(model);

        var bat = _batteryAggregator.ApplyBleContinuityReading(
            d.LeftBatteryPercent, d.RightBatteryPercent, d.CaseBatteryPercent,
            d.IsLeftCharging, d.IsRightCharging, d.IsCaseCharging,
            caps.IsOverEarSingleBattery, e.ReceivedAt,
            isAacpChannelLive: _aapClient.IsConnected);

        var earL = d.IsLeftInCase ? EarDetectionState.InCase : d.IsLeftInEar ? EarDetectionState.InEar : EarDetectionState.OutOfEar;
        var earR = d.IsRightInCase ? EarDetectionState.InCase : d.IsRightInEar ? EarDetectionState.InEar : EarDetectionState.OutOfEar;

        // When AAP is live, AAP provides authoritative 1% battery & real-time ear detection.
        bool useBleEar = !_aapClient.IsConnected;
        if (_state.IsConnected && useBleEar)
        {
            _mediaService.UpdateEarState(earL, earR, caps.IsOverEarSingleBattery);
        }

        var nextBleState = _state with
        {
            ResolvedModel = model,
            DetectedColor = color,
            IsModelManuallyOverridden = isOverride,
            IsCaseLidOpen = d.IsCaseLidOpen,
            Battery = bat,
            EarStateLeft = useBleEar ? earL : _state.EarStateLeft,
            EarStateRight = useBleEar ? earR : _state.EarStateRight
        };

        UpdateState(nextBleState);

        // Detect AirPods steadily worn in-ear while connected to another device (e.g., iPhone)
        // and offer a right-side banner to switch them to this PC.
        // Require 2 consecutive InEar frames and a calm period after connect/disconnect so handoff
        // transitions never trigger false prompts.
        var nowUtc = DateTimeOffset.UtcNow;
        bool wornNearPc = (d.IsLeftInEar || d.IsRightInEar) && e.Rssi >= -82;
        bool calmWindow = !_isConnectingToPc
            && (nowUtc - _lastDisconnectUtc) >= TimeSpan.FromSeconds(8)
            && (nowUtc - _lastConnectAttemptUtc) >= TimeSpan.FromSeconds(8);

        if (_settings.NotifyOnOtherDevice &&
            nextBleState.IsPaired &&
            nextBleState.IsBluetoothEnabled &&
            !nextBleState.IsConnected &&
            calmWindow &&
            wornNearPc &&
            nowUtc >= _otherDeviceToastSnoozeUntilUtc)
        {
            if ((nowUtc - _lastBleOtherDeviceUtc) <= TimeSpan.FromSeconds(8))
                _bleOtherDeviceStreak++;
            else
                _bleOtherDeviceStreak = 1;
            _lastBleOtherDeviceUtc = nowUtc;

            if (_bleOtherDeviceStreak >= 2)
            {
                _bleOtherDeviceStreak = 0;
                _otherDeviceToastSnoozeUntilUtc = nowUtc.AddMinutes(5);
                ConnectedToOtherDeviceDetected?.Invoke(this, nextBleState);
            }
        }
        else if (!wornNearPc || nextBleState.IsConnected)
        {
            _bleOtherDeviceStreak = 0;
        }

        CheckLowBattery(caps.IsOverEarSingleBattery);
    }

    private void OnAacpPacketParsed(object? sender, AacpParsedEvent ev)
    {
        if (IsDemoMode || _disposed) return;

        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        switch (ev)
        {
            case AacpParsedEvent.BatteryReport batRep:
            {
                int? left = null, right = null, casePct = null, single = null;
                bool lChg = false, rChg = false, cChg = false, sChg = false;
                bool hasLeft = false, hasRight = false, hasCase = false, hasSingle = false;
                bool? firstPodIsLeft = null;
                foreach (var entry in batRep.Entries)
                {
                    int? pct = entry.Percent >= 0 ? entry.Percent : null;
                    bool chg = AacpPacketParser.IsChargingStatus(entry.ChargingState);
                    switch (entry.ComponentType)
                    {
                        case AacpPacketParser.ComponentSingle:
                            hasSingle = true; single = pct; sChg = chg;
                            break;
                        case AacpPacketParser.ComponentLeft:
                            hasLeft = true; left = pct; lChg = chg;
                            firstPodIsLeft ??= true;
                            break;
                        case AacpPacketParser.ComponentRight:
                            hasRight = true; right = pct; rChg = chg;
                            firstPodIsLeft ??= false;
                            break;
                        case AacpPacketParser.ComponentCase:
                            hasCase = true; casePct = pct; cChg = chg;
                            break;
                    }
                }
                var updated = _batteryAggregator.ApplyAacpReading(
                    left, right, casePct, single,
                    lChg, rChg, cChg, sChg,
                    DateTimeOffset.UtcNow,
                    hasLeft, hasRight, hasCase, hasSingle);
                UpdateState(_state with
                {
                    Battery = updated,
                    PrimaryBudIsLeft = firstPodIsLeft ?? _state.PrimaryBudIsLeft
                });
                CheckLowBattery(caps.IsOverEarSingleBattery);
                break;
            }
            case AacpParsedEvent.BudRoleChanged role:
                UpdateState(_state with { PrimaryBudIsLeft = role.LeftIsPrimary });
                break;

            case AacpParsedEvent.EarDetectionReport ear:
            {
                EarDetectionState primary = ear.PrimaryTransitional
                    ? (_state.PrimaryBudIsLeft ? _state.EarStateLeft : _state.EarStateRight)
                    : ear.Primary;
                EarDetectionState secondary = ear.SecondaryTransitional
                    ? (_state.PrimaryBudIsLeft ? _state.EarStateRight : _state.EarStateLeft)
                    : ear.Secondary;

                EarDetectionState left = _state.PrimaryBudIsLeft ? primary : secondary;
                EarDetectionState right = _state.PrimaryBudIsLeft ? secondary : primary;

                _mediaService.UpdateEarState(left, right, caps.IsOverEarSingleBattery);
                UpdateState(_state with { EarStateLeft = left, EarStateRight = right });
                break;
            }
            case AacpParsedEvent.ListeningModeChanged mode:
                _noiseCoordinator.ApplyDeviceConfirmation(mode.Mode);
                break;
            case AacpParsedEvent.AllowOffChanged allowOff:
                UpdateState(_state with { AllowOffListeningMode = allowOff.Allowed });
                break;
            case AacpParsedEvent.ConversationAwarenessChanged ca:
                UpdateState(_state with { ConversationAwarenessEnabled = ca.Enabled });
                break;
            case AacpParsedEvent.PersonalizedVolumeChanged pv:
                UpdateState(_state with { PersonalizedVolumeEnabled = pv.Enabled });
                break;
            case AacpParsedEvent.OneBudAncChanged oneBud:
                UpdateState(_state with { OneBudAncEnabled = oneBud.Enabled });
                break;
            case AacpParsedEvent.AdaptiveNoiseStrengthChanged ancStr:
                UpdateState(_state with { AdaptiveNoiseStrength = ancStr.Level });
                break;
            case AacpParsedEvent.ChimeVolumeChanged chimeVol:
                UpdateState(_state with { ChimeVolume = chimeVol.Level });
                break;
            case AacpParsedEvent.MicrophoneModeChanged mic:
                UpdateState(_state with { MicrophoneMode = mic.Mode });
                break;
            case AacpParsedEvent.MetadataReceived meta:
            {
                var nextModel = _state.ResolvedModel;
                if (AirPodsModelCatalog.TryGetByAppleModelNumber(meta.ModelName, out var modelInfo))
                {
                    _lastAapModel = modelInfo.Model;
                    if (!_state.IsModelManuallyOverridden)
                    {
                        nextModel = modelInfo.Model;
                    }
                }
                UpdateState(_state with
                {
                    ResolvedModel = nextModel,
                    AppleModelNumber = meta.ModelName ?? _state.AppleModelNumber,
                    FirmwareVersion = meta.FirmwareVersion ?? _state.FirmwareVersion,
                    SerialNumber = meta.SerialNumber ?? _state.SerialNumber
                });
                break;
            }
            case AacpParsedEvent.CustomEqReceived eq:
                UpdateState(_state with
                {
                    CustomEq = eq.Settings.Clamped(),
                    HasReceivedHardwareCustomEq = true
                });
                break;
        }
    }

    private void OnAapStatusChanged(object? sender, DriverIntegrationStatus status)
    {
        UpdateState(_state with
        {
            DriverStatus = status,
            ServiceStatus = _serviceMonitor.Status,
            ServiceDetail = _serviceMonitor.Detail
        });

        if (status != DriverIntegrationStatus.Connected && _wasConnected)
        {
            _ = RefreshRealDevicesAsync();
        }
    }

    private void OnNoiseCoordinatorStateChanged(object? sender, ListeningModeStateChangedEventArgs e)
    {
        UpdateState(_state with
        {
            ConfirmedListeningMode = e.ConfirmedMode,
            PendingListeningMode = e.PendingMode
        });

        if (e.Result is NoiseControlTransitionResult.Failed or NoiseControlTransitionResult.TimedOut)
        {
            bool en = _settings.Language == "en";
            StatusMessageRequested?.Invoke(this, en
                ? "AirPods did not confirm mode change"
                : "Наушники не подтвердили смену режима");
        }
    }

    private void OnAudioVolumeChanged(object? sender, VolumeState vol)
    {
        _volumeState = vol;
        VolumeChanged?.Invoke(this, vol);
    }

    private void CheckLowBattery(bool isOverEar)
    {
        if (!_settings.NotifyOnLowBattery || !_state.IsConnected) return;
        if (_batteryAggregator.ShouldFireLowBatteryAlert(_settings.LowBatteryThreshold, isOverEar))
        {
            int? min = _state.Battery.LowestActivePercent(isOverEar);
            if (min.HasValue)
                LowBatteryAlert?.Invoke(this, (_state, min.Value));
        }
    }

    public async Task<NoiseControlTransitionResult> SetListeningModeAsync(ListeningMode mode)
    {
        if (!_state.IsConnected) return NoiseControlTransitionResult.DriverUnavailable;
        if (!IsDemoMode && !_aapClient.IsConnected && CanAttemptAap() &&
            !string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            await EnsureAapConnectedAsync(_state.BluetoothAddress, _state.ContainerId, _state.FriendlyName, initialSettleDelayMs: 0, forceImmediate: true).ConfigureAwait(false);
        }
        if (!_state.IsAdvancedControlAvailable)
            return NoiseControlTransitionResult.DriverUnavailable;
        return await _noiseCoordinator.RequestModeAsync(mode).ConfigureAwait(false);
    }

    public async Task CycleListeningModeAsync()
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        var modes = caps.GetAvailableModes(_settings.AllowOffModeInBar && _state.AllowOffListeningMode);
        if (modes.Count == 0) return;

        var current = _state.EffectiveListeningMode;
        int idx = current.HasValue ? modes.ToList().IndexOf(current.Value) : -1;
        var next = modes[(idx + 1) % modes.Count];
        await SetListeningModeAsync(next).ConfigureAwait(false);
    }

    public async Task SetConversationAwarenessAsync(bool enabled)
    {
        if (IsDemoMode)
        {
            UpdateState(_state with { ConversationAwarenessEnabled = enabled });
            return;
        }
        if (!_aapClient.IsConnected) return;
        // Send to AirPods; device echoes 0x09 0x28 back via OnAacpPacketParsed.
        // If write fails, re-broadcast current confirmed state so UI snaps back.
        bool sent = await _aapClient.SendConversationAwarenessAsync(enabled).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state);
        }
    }

    public async Task SetPersonalizedVolumeAsync(bool enabled)
    {
        if (IsDemoMode)
        {
            UpdateState(_state with { PersonalizedVolumeEnabled = enabled });
            return;
        }
        if (!_aapClient.IsConnected) return;
        bool sent = await _aapClient.SendPersonalizedVolumeAsync(enabled).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state);
        }
    }

    public async Task SetAllowOffModeAsync(bool allowed)
    {
        _settings.AllowOffModeInBar = allowed;
        SaveSettings();

        if (!IsDemoMode && _aapClient.IsConnected)
            await _aapClient.SendAllowOffOptionAsync(allowed).ConfigureAwait(false);

        UpdateState(_state with { AllowOffListeningMode = allowed });
    }

    public async Task SetMicrophoneModeAsync(MicrophoneMode mode)
    {
        if (IsDemoMode)
        {
            UpdateState(_state with { MicrophoneMode = mode });
            return;
        }
        if (_aapClient.IsConnected && await _aapClient.SendMicrophoneModeAsync(mode).ConfigureAwait(false))
        {
            // AirPods do not always echo 0x01 back immediately; apply after confirmed pipe write.
            UpdateState(_state with { MicrophoneMode = mode });
        }
    }

    public async Task<bool> SetOneBudAncAsync(bool enabled)
    {
        if (IsDemoMode)
        {
            UpdateState(_state with { OneBudAncEnabled = enabled });
            return true;
        }
        if (_aapClient.IsConnected && await _aapClient.SendOneBudAncAsync(enabled).ConfigureAwait(false))
        {
            UpdateState(_state with { OneBudAncEnabled = enabled });
            return true;
        }
        return false;
    }

    public async Task<bool> SetAdaptiveNoiseStrengthAsync(int level0To100)
    {
        int clamped = Math.Clamp(level0To100, 0, 100);
        if (IsDemoMode)
        {
            UpdateState(_state with { AdaptiveNoiseStrength = clamped });
            return true;
        }
        if (_aapClient.IsConnected && await _aapClient.SendAdaptiveNoiseStrengthAsync(clamped).ConfigureAwait(false))
        {
            UpdateState(_state with { AdaptiveNoiseStrength = clamped });
            return true;
        }
        return false;
    }

    public async Task<bool> SetChimeVolumeAsync(int level0To100)
    {
        int clamped = Math.Clamp(level0To100, 0, 100);
        if (IsDemoMode)
        {
            UpdateState(_state with { ChimeVolume = clamped });
            return true;
        }
        if (_aapClient.IsConnected && await _aapClient.SendChimeVolumeAsync(clamped).ConfigureAwait(false))
        {
            UpdateState(_state with { ChimeVolume = clamped });
            return true;
        }
        return false;
    }

    public async Task<bool> RenameDeviceAsync(string newName)
    {
        string trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return false;

        if (IsDemoMode)
        {
            UpdateState(_state with { FriendlyName = trimmed });
            return true;
        }
        if (_aapClient.IsConnected && await _aapClient.SendRenameDeviceAsync(trimmed).ConfigureAwait(false))
        {
            UpdateState(_state with { FriendlyName = trimmed });
            return true;
        }
        return false;
    }

    public float GetAudioBalance() =>
        IsDemoMode ? (float)Math.Clamp(_settings.AudioBalance, -1.0, 1.0) : _audioService.GetStereoBalance();

    public bool SetAudioBalance(float balance)
    {
        float clamped = Math.Clamp(balance, -1f, 1f);
        _settings.AudioBalance = Math.Round(clamped, 3);
        return IsDemoMode || _audioService.SetStereoBalance(clamped);
    }
    public bool IsFindMyPlaying => _audioService.IsFindMyPlaying;
    public Task StartFindMySoundAsync(FindMyChannel channel) =>
        IsDemoMode ? Task.CompletedTask : _audioService.PlayFindMyChimeAsync(channel);
    public void StopFindMySound() => _audioService.StopFindMyChime();

    public CustomEqSupportStatus GetCustomEqSupportStatus() =>
        DeviceCapabilitiesService.EvaluateCustomEqSupport(
            _state.ResolvedModel,
            _state.FirmwareVersion,
            _state.HasReceivedHardwareCustomEq,
            _state.IsAdvancedControlAvailable,
            IsDemoMode);

    public async Task<bool> SetCustomEqAsync(CustomEqSettings settings)
    {
        var clamped = settings.Clamped();
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                CustomEq = clamped,
                HasReceivedHardwareCustomEq = _state.IsAdvancedControlAvailable
            });
            return true;
        }

        if (!_aapClient.IsConnected && _state.IsConnected && CanAttemptAap() &&
            !string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            await EnsureAapConnectedAsync(_state.BluetoothAddress, _state.ContainerId, _state.FriendlyName, initialSettleDelayMs: 0, forceImmediate: true).ConfigureAwait(false);
        }

        if (!_aapClient.IsConnected)
            return false;

        bool sent = await _aapClient.SendCustomEqAsync(clamped).ConfigureAwait(false);
        if (sent)
        {
            UpdateState(_state with { CustomEq = clamped });
        }
        else
        {
            // Re-broadcast confirmed state if write failed
            UpdateState(_state);
        }
        return sent;
    }

    public Task<bool> SetCustomEqModeAsync(CustomEqMode mode) =>
        SetCustomEqAsync(_state.CustomEq.WithMode(mode));

    public Task<bool> SetCustomEqBandsAsync(int low, int mid, int high) =>
        SetCustomEqAsync(_state.CustomEq.WithBands(low, mid, high));

    public Task<bool> ResetCustomEqAsync() =>
        SetCustomEqAsync(_state.CustomEq.ResetBands());

    public Task<NowPlayingInfo> GetNowPlayingAsync() =>
        IsDemoMode
            ? Task.FromResult(new NowPlayingInfo("The Warning", "Neverending White Lights", false, true, null))
            : NowPlayingMediaService.GetCurrentAsync();

    public Task<bool> ToggleNowPlayingAsync() =>
        IsDemoMode
            ? Task.FromResult(true)
            : NowPlayingMediaService.TogglePlayPauseAsync();

    public void SetVolume(float level01)
    {
        float clamped = Math.Clamp(level01, 0f, 1f);
        if (IsDemoMode)
        {
            _volumeState = _volumeState with { Level = clamped, IsMuted = clamped == 0f && _volumeState.IsMuted, IsAvailable = _state.IsConnected };
            VolumeChanged?.Invoke(this, _volumeState);
            return;
        }
        _audioService.SetVolume(clamped);
    }

    public void ToggleMute()
    {
        if (IsDemoMode)
        {
            _volumeState = _volumeState with { IsMuted = !_volumeState.IsMuted };
            VolumeChanged?.Invoke(this, _volumeState);
            return;
        }
        _audioService.ToggleMute();
    }

    public void SnoozeOtherDeviceNotification(TimeSpan duration)
    {
        _otherDeviceToastSnoozeUntilUtc = DateTimeOffset.UtcNow + duration;
    }

    public async Task<bool> ConnectToPcFromToastAsync()
    {
        if (IsDemoMode && _demoProvider is not null)
        {
            if (_demoProvider.IsDisconnected)
            {
                _demoProvider.ToggleDisconnected();
                ApplyDemoPresetInternal(_demoProvider.CurrentIndex, fireConnectEvent: true);
            }
            return true;
        }

        return await TryConnectToPcAsync(openSettingsOnFailure: false).ConfigureAwait(false);
    }

    public async Task ConnectOrOpenSettingsAsync()
    {
        if (IsDemoMode && _demoProvider is not null)
        {
            _demoProvider.ToggleDisconnected();
            ApplyDemoPresetInternal(_demoProvider.CurrentIndex, fireConnectEvent: !_demoProvider.IsDisconnected);
            return;
        }

        if (_state.IsConnected || string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            BluetoothDeviceService.OpenWindowsBluetoothSettings();
            return;
        }

        await TryConnectToPcAsync(openSettingsOnFailure: true).ConfigureAwait(false);
    }

    private async Task<bool> TryConnectToPcAsync(bool openSettingsOnFailure)
    {
        if (_state.IsConnected) return true;
        if (string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            if (openSettingsOnFailure)
                BluetoothDeviceService.OpenWindowsBluetoothSettings();
            return false;
        }

        if (!await _connectToPcGate.WaitAsync(0).ConfigureAwait(false))
            return _state.IsConnected;

        _isConnectingToPc = true;
        _lastConnectAttemptUtc = DateTimeOffset.UtcNow;
        bool bleWasRunning = _bleDiscovery.IsRunning;

        try
        {
            // Temporarily pause passive BLE scanning on shared 2.4 GHz BT/Wi-Fi radios (e.g. MediaTek)
            // during Classic Bluetooth A2DP paging so handoff from a nearby iPhone succeeds reliably.
            if (bleWasRunning)
                _bleDiscovery.Stop();

            Guid containerId = _state.ContainerId;
            string deviceName = _state.FriendlyName;

            bool triggered = await _bluetoothService
                .RequestReconnectAsync(containerId, deviceName, _audioService)
                .ConfigureAwait(false);

            if (triggered)
            {
                // Poll passively for Windows' active A2DP endpoint up to 6 seconds (handoff from iPhone takes 1.5-4 s).
                for (int i = 0; i < 24 && !_disposed; i++)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                    if (_audioService.TryGetActiveEndpointName(containerId, deviceName, out _))
                    {
                        await RefreshRealDevicesAsync().ConfigureAwait(false);
                        return _state.IsConnected;
                    }
                }
            }

            await RefreshRealDevicesAsync().ConfigureAwait(false);
            if (!_state.IsConnected && openSettingsOnFailure)
            {
                BluetoothDeviceService.OpenWindowsBluetoothSettings();
            }
            return _state.IsConnected;
        }
        finally
        {
            _isConnectingToPc = false;
            _lastConnectAttemptUtc = DateTimeOffset.UtcNow;
            if (bleWasRunning && !_disposed && _bluetoothService.IsBluetoothEnabled)
                _bleDiscovery.Start();
            _connectToPcGate.Release();
        }
    }

    public void ApplyDeviceVisualOverride(AirPodsModel? model, AirPodsColor? color)
    {
        if (!string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            if (model is null && color is null)
                _settings.PerDeviceOverrides.Remove(_state.BluetoothAddress);
            else
                _settings.PerDeviceOverrides[_state.BluetoothAddress] = new DeviceVisualOverride { Model = model, Color = color };
            SaveSettings();
        }

        var (resolvedModel, isOverride) = AirPodsModelResolver.Resolve(
            _state.BluetoothAddress, _state.VendorId, _state.ProductId, _lastAapModel ?? _lastBleModel, _state.FriendlyName, _settings.PerDeviceOverrides);
        var resolvedColor = AirPodsModelResolver.ResolveColor(
            _state.BluetoothAddress, resolvedModel, _lastBleColor, _settings.PerDeviceOverrides);

        UpdateState(_state with
        {
            ResolvedModel = resolvedModel,
            DetectedColor = resolvedColor,
            IsModelManuallyOverridden = isOverride
        });
    }

    public bool RetryServiceTakeover()
    {
        if (IsDemoMode) return true;
        return _serviceMonitor.SendRetry();
    }

    public async Task<bool> ReconnectAapChannelAsync()
    {
        if (IsDemoMode) return _state.IsAdvancedControlAvailable;
        if (string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            await RefreshRealDevicesAsync().ConfigureAwait(false);
        }
        if (!CanAttemptAap() || string.IsNullOrWhiteSpace(_state.BluetoothAddress))
            return false;

        _aapConsecutiveFailures = 0;
        await EnsureAapConnectedAsync(_state.BluetoothAddress, _state.ContainerId, _state.FriendlyName, initialSettleDelayMs: 0, forceImmediate: true).ConfigureAwait(false);
        return _aapClient.IsConnected;
    }

    public AerisServiceDiagnostics GetServiceDiagnostics() =>
        _serviceMonitor.GetDiagnostics(_aapClient.IsConnected, _aapClient.LastError);

    public bool LaunchBluetoothRecovery() => AerisServiceMonitor.LaunchRecoveryUtility();

    public void SaveSettings()
    {
        _mediaService.AutoPauseEnabled = _settings.AutoPauseOnEarRemove;
        _mediaService.AutoResumeEnabled = _settings.AutoResumeOnEarInsert;
        _settingsService.Save(_settings);
    }

    public void SelectDemoPreset(int index)
    {
        if (!IsDemoMode || _demoProvider is null) return;
        ApplyDemoPresetInternal(index, fireConnectEvent: true);
    }

    public void ToggleDemoDriver()
    {
        if (!IsDemoMode || _demoProvider is null) return;
        _demoProvider.ToggleDriverSimulation();
        UpdateState(_demoProvider.BuildCurrentState() with
        {
            ServiceStatus = _demoProvider.SimulateDriverConnected ? AerisServiceStatus.Running : AerisServiceStatus.NativeGuard
        });
    }

    private void ApplyDemoPresetInternal(int index, bool fireConnectEvent)
    {
        if (_demoProvider is null) return;
        _demoProvider.SelectPreset(index);
        var next = _demoProvider.BuildCurrentState() with
        {
            ServiceStatus = _demoProvider.SimulateDriverConnected ? AerisServiceStatus.Running : AerisServiceStatus.NativeGuard
        };
        if (next.ConfirmedListeningMode.HasValue)
            _noiseCoordinator.ApplyDeviceConfirmation(next.ConfirmedListeningMode.Value);
        else
            _noiseCoordinator.ResetState();

        UpdateState(next);
        _volumeState = new VolumeState(_demoProvider.CurrentPreset.Volume, false, next.IsConnected, next.FriendlyName);
        VolumeChanged?.Invoke(this, _volumeState);

        if (fireConnectEvent && next.IsConnected)
            DeviceConnected?.Invoke(this, next);
        else if (fireConnectEvent && !next.IsConnected)
            DeviceDisconnected?.Invoke(this, next);
    }

    private void UpdateState(AirPodsDeviceState next)
    {
        _state = next;
        StateChanged?.Invoke(this, next);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connectionWatchTimer?.Dispose();
        _bleDiscovery.Dispose();
        _serviceMonitor.Dispose();
        _aapClient.Dispose();
        _audioService.Dispose();
        _mediaService.Dispose();
        _bluetoothService.Dispose();
        _aapConnectGate.Dispose();
        _refreshGate.Dispose();
        _connectToPcGate.Dispose();
    }
}
