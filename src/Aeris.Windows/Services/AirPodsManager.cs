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
    private readonly AudioSessionController _sessionController;
    private readonly MicRoutingService _micRouting = new();
    private readonly LowLatencyKeepAliveService _lowLatency = new();
    private readonly AudioDeviceMixerService _deviceMixer = new();
    private readonly MicPipelineService _micPipeline;
    private readonly EqPresetLibrary _eqLibrary;
    private readonly EqComparisonController _eqCompare = new();
    private readonly GameChatBalanceController _gameChatBalance = new();
    private readonly LinkQualityMonitor _linkQuality = new();
    private readonly PreCallCheckService _preCallCheck = new();
    private readonly SleepTimerEngine _sleepTimer = new();
    private readonly BatteryForecastService _batteryForecast = new();
    private readonly BatteryAlertEngine _batteryAlerts = new();
    private readonly ChargingCheckEngine _chargingCheck = new();
    private readonly UsageHistoryService _usageHistory = new();
    private readonly SelfDiagnosticsService _selfDiagnostics = new();
    private AerisIpcServer? _ipcServer;
    private DateTimeOffset? _lastSeenConnectedUtc;
    private DateTimeOffset _lastUsageTickUtc = DateTimeOffset.UtcNow;
    private readonly EarDetectionMediaService _mediaService = new();
    private readonly ConversationDuckerService _conversationDucker;
    private readonly StateCoordinator _stateCoordinator = new();
    private readonly HoldTransparencyController _holdTransparency;
    private readonly AutomationRuleEngine _automationEngine;
    private readonly BatteryAggregator _batteryAggregator = new();
    private readonly NoiseControlCoordinator _noiseCoordinator = new();
    private readonly Timer _automationTimer;
    private byte[]? _lastMediaAssistRecord;
    private byte _heartRateSeq;
    private string? _previousPcOutputName;
    private string? _pausedByLongSpeechSessionId;
    private readonly DemoAirPodsProvider? _demoProvider;
    private readonly Timer? _connectionWatchTimer;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _aapConnectGate = new(1, 1);
    private readonly SemaphoreSlim _connectToPcGate = new(1, 1);

    private AirPodsDeviceState _state = new();
    private VolumeState _volumeState = new(0f, false, false, null);
    private AppSettings _settings;
    private long _connectionGeneration = 1;
    private long _settingSequence;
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
    private DateTimeOffset _lastCaseOpenPopupUtc = DateTimeOffset.MinValue;
    private bool _lastObservedLidOpen;
    private bool _disposed;

    public bool IsDemoMode { get; }
    public AppSettings Settings => _settings;
    public DeviceAssetManager AssetManager => _assetManager;
    public AirPodsDeviceState CurrentState => _state;
    public VolumeState CurrentVolume => _volumeState;
    public DemoAirPodsProvider? DemoProvider => _demoProvider;
    public StateCoordinator StateCoordinator => _stateCoordinator;
    public AudioSessionController SessionController => _sessionController;
    public HoldTransparencyController HoldTransparency => _holdTransparency;
    public AutomationRuleEngine AutomationEngine => _automationEngine;
    public MicRoutingService MicRouting => _micRouting;
    public LowLatencyKeepAliveService LowLatency => _lowLatency;
    public AudioDeviceMixerService DeviceMixer => _deviceMixer;
    public MicPipelineService MicPipeline => _micPipeline;
    public EqPresetLibrary EqLibrary => _eqLibrary;
    public EqComparisonController EqCompare => _eqCompare;
    public GameChatBalanceController GameChatBalance => _gameChatBalance;
    public SleepTimerEngine SleepTimer => _sleepTimer;
    public BatteryForecastService BatteryForecast => _batteryForecast;
    public UsageHistoryService UsageHistory => _usageHistory;
    public SelfDiagnosticsService SelfDiagnostics => _selfDiagnostics;
    public DateTimeOffset? LastSeenConnectedUtc => _lastSeenConnectedUtc;
    public string? PreviousPcOutputName => _previousPcOutputName;
    public string? PausedByLongSpeechSessionId => _pausedByLongSpeechSessionId;

    public event EventHandler<AirPodsDeviceState>? StateChanged;
    public event EventHandler<VolumeState>? VolumeChanged;
    public event EventHandler<AirPodsDeviceState>? DeviceConnected;
    public event EventHandler<AirPodsDeviceState>? DeviceDisconnected;
    public event EventHandler<AirPodsDeviceState>? CaseOpenedDetected;
    public event EventHandler<(AirPodsDeviceState State, int Percent)>? LowBatteryAlert;
    public event EventHandler<AirPodsDeviceState>? ConnectedToOtherDeviceDetected;
    public event EventHandler<string>? StatusMessageRequested;

    public AirPodsManager(bool isDemoMode)
    {
        IsDemoMode = isDemoMode;
        _settingsService = new JsonSettingsService();
        _settings = _settingsService.Load();
        if (_settings.ScenarioProfiles.Count == 0)
        {
            _settings.ScenarioProfiles = DefaultScenarioDrafts.CreateDrafts(_settings.Language == "en");
        }
        if (_settings.EqPresets.Count == 0)
        {
            _settings.EqPresets = EqPresetLibrary.CreateBuiltInPresets();
        }
        _eqLibrary = new EqPresetLibrary(_settings.EqPresets);
        _batteryForecast.IsEnabled = _settings.BatteryForecastEnabled;
        _usageHistory.IsEnabled = _settings.UsageHistoryEnabled;
        _assetManager = new DeviceAssetManager();
        _sessionController = new AudioSessionController(_audioService);
        _micPipeline = new MicPipelineService(_aapClient);
        _holdTransparency = new HoldTransparencyController(_stateCoordinator);
        _automationEngine = new AutomationRuleEngine(_stateCoordinator);
        _conversationDucker = new ConversationDuckerService(_audioService, () => _aapClient.CallAudioActive);
        _conversationDucker.DiagnosticsChanged += OnConversationDiagnosticsChanged;
        _conversationDucker.LongSpeechPauseRequested += OnLongSpeechPauseRequested;
        _automationTimer = new Timer(_ => OnAutomationWatchTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        _mediaService.SetCanActPredicate(() =>
            !IsDemoMode && _state.IsConnected && _audioService.IsDefaultConsoleRenderEndpoint(_state.ContainerId, _state.FriendlyName));
        ApplyActivePairOptions(_settings.LastConnectedDeviceAddress);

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
            _aapClient.CallAudioChanged += (_, active) => _conversationDucker.OnCallStateChanged(active);
            _audioService.VolumeChanged += OnAudioVolumeChanged;
            _audioService.VolumeNotificationReceived += OnAudioVolumeNotificationReceived;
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
        await _bluetoothService.InitializeAsync().ConfigureAwait(false);
        _serviceMonitor.Start();
        _aapClient.UpdateServiceAvailability(_serviceMonitor.Status);

        if (_bluetoothService.IsBluetoothEnabled)
            _bleDiscovery.Start();

        await RefreshRealDevicesAsync().ConfigureAwait(false);
        _connectionWatchTimer?.Change(TimeSpan.FromMilliseconds(2500), TimeSpan.FromMilliseconds(2500));

        // Start user-SID-scoped local IPC pipe for aeris-cli / Stream Deck / OBS (A23)
        if (_ipcServer is null)
        {
            _ipcServer = new AerisIpcServer(this);
            _ipcServer.Start();
        }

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
                long gen = Interlocked.Increment(ref _connectionGeneration);
                _conversationDucker.BindEndpoint(null, null, gen, "no-paired-devices");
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

        var primary = (!string.IsNullOrWhiteSpace(_settings.SelectedDeviceAddress)
                ? paired.FirstOrDefault(d => string.Equals(d.BluetoothAddress, _settings.SelectedDeviceAddress, StringComparison.OrdinalIgnoreCase))
                : null)
            ?? paired.FirstOrDefault(d => _audioService.TryGetActiveEndpointName(d.ContainerId, d.FriendlyName, out _))
            ?? paired.FirstOrDefault(d => string.Equals(d.BluetoothAddress, _settings.LastConnectedDeviceAddress, StringComparison.OrdinalIgnoreCase))
            ?? paired.FirstOrDefault(d => d.IsConnected)
            ?? paired[0];

        // Build full known-pairs roster (W01) with clear connection stages
        var knownPairs = new List<KnownPairSummary>(paired.Count);
        foreach (var d in paired)
        {
            bool epActive = _audioService.TryGetActiveEndpointName(d.ContainerId, d.FriendlyName, out _);
            bool isSel = string.Equals(d.BluetoothAddress, primary.BluetoothAddress, StringComparison.OrdinalIgnoreCase);
            bool isAap = isSel && _aapClient.IsConnected;
            var stage = PairConnectionStage.Paired;
            if (d.IsConnected || epActive) stage |= PairConnectionStage.Connected;
            if (epActive) stage |= PairConnectionStage.AudioActive;
            if (isAap) stage |= PairConnectionStage.ControlActive;

            var (m, _) = AirPodsModelResolver.Resolve(d.BluetoothAddress, d.VendorId, d.ProductId, isSel ? (_lastAapModel ?? _lastBleModel) : null, d.FriendlyName, _settings.PerDeviceOverrides);
            var col = AirPodsModelResolver.ResolveColor(d.BluetoothAddress, m, isSel ? _lastBleColor : null, _settings.PerDeviceOverrides);
            string pairKey = AppSettings.NormalizePairKey(d.BluetoothAddress);
            _settings.PerPairSettings.TryGetValue(pairKey, out var ps);

            knownPairs.Add(new KnownPairSummary
            {
                BluetoothAddress = d.BluetoothAddress,
                ContainerId = d.ContainerId,
                FriendlyName = d.FriendlyName,
                CustomAlias = ps?.CustomAlias,
                Model = m,
                Color = col,
                Stage = stage,
                IsSelected = isSel,
                IsPinned = ps?.Pinned == true,
                BatterySummary = d.BatteryPercent.HasValue ? $"{d.BatteryPercent.Value}%" : null,
                LastSeenUtc = epActive ? DateTimeOffset.UtcNow : (_settings.KnownPairProfiles.TryGetValue(pairKey, out var kp) ? kp.LastSeenUtc : null)
            });

            _settings.KnownPairProfiles[pairKey] = new KnownPairProfile
            {
                BluetoothAddress = d.BluetoothAddress,
                LastKnownName = d.FriendlyName,
                LastKnownModel = m,
                LastKnownColor = col,
                LastConnectedUtc = epActive ? DateTimeOffset.UtcNow : (_settings.KnownPairProfiles.TryGetValue(pairKey, out var prevKp) ? prevKp.LastConnectedUtc : DateTimeOffset.MinValue),
                LastSeenUtc = DateTimeOffset.UtcNow,
                Pinned = ps?.Pinned == true
            };
        }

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
        var hardwareModel = AirPodsModelResolver.ResolveHardwareOnly(
            primary.VendorId,
            primary.ProductId,
            _lastAapModel ?? _lastBleModel,
            primary.FriendlyName);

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
            bool pairChanged = !string.Equals(_state.BluetoothAddress, primary.BluetoothAddress, StringComparison.OrdinalIgnoreCase);
            if (justConnected || pairChanged)
            {
                Interlocked.Increment(ref _connectionGeneration);
            }

            _audioService.SetTargetDeviceContainer(primary.ContainerId, primary.FriendlyName);
            ApplyActivePairOptions(primary.BluetoothAddress);
            _conversationDucker.BindEndpoint(
                _audioService.ActiveEndpointId,
                _audioService.ActiveEndpointName,
                Volatile.Read(ref _connectionGeneration),
                justConnected ? "connected" : pairChanged ? "pair-changed" : "refresh");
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
            long gen = Interlocked.Increment(ref _connectionGeneration);
            _conversationDucker.BindEndpoint(null, null, gen, "disconnected");
            _audioService.SetTargetDeviceContainer(Guid.Empty, null);
            _aapClient.Disconnect();
            _lastAapModel = null;
            _noiseCoordinator.ResetState();
            _mediaService.Reset();
            _batteryAggregator.Reset();
            _state = _state with
            {
                HasReceivedHardwareCustomEq = false,
                ConversationAwarenessEnabled = null,
                PersonalizedVolumeEnabled = null,
                OneBudAncEnabled = null,
                AdaptiveNoiseStrength = null,
                ChimeVolume = null,
                AllowOffListeningMode = null,
                EarDetectionHardwareEnabled = null,
                MicrophoneMode = null,
                ConversationAwarenessSync = HardwareSettingState<bool>.UnknownState,
                PersonalizedVolumeSync = HardwareSettingState<bool>.UnknownState,
                OneBudAncSync = HardwareSettingState<bool>.UnknownState,
                AllowOffSync = HardwareSettingState<bool>.UnknownState,
                AdaptiveNoiseStrengthSync = HardwareSettingState<int>.UnknownState,
                ChimeVolumeSync = HardwareSettingState<int>.UnknownState,
                MicrophoneModeSync = HardwareSettingState<MicrophoneMode>.UnknownState,
                PressSpeed = null,
                HoldDuration = null,
                StemModes = null,
                PressSpeedSync = HardwareSettingState<PressSpeed>.UnknownState,
                HoldDurationSync = HardwareSettingState<HoldDuration>.UnknownState,
                StemModesSync = HardwareSettingState<StemModes>.UnknownState,
                LastConversationLevel = null,
                PrimaryBudConfirmedByRolePacket = false
            };
        }

        var nextState = _state with
        {
            BluetoothAddress = primary.BluetoothAddress,
            ContainerId = primary.ContainerId,
            FriendlyName = primary.FriendlyName,
            VendorId = primary.VendorId,
            ProductId = primary.ProductId,
            ResolvedModel = resolvedModel,
            HardwareModel = hardwareModel,
            DetectedColor = resolvedColor,
            IsModelManuallyOverridden = isOverride,
            IsBluetoothEnabled = btEnabled,
            IsPaired = true,
            IsConnected = isConnected,
            KnownPairs = knownPairs,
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
            _lastSeenConnectedUtc = DateTimeOffset.UtcNow;
            _otherDeviceToastSnoozeUntilUtc = DateTimeOffset.MinValue;
            SyncStage4AudioServices(primary.BluetoothAddress, nextState);
            DeviceConnected?.Invoke(this, nextState);
        }
        else if (!isConnected && _wasConnected)
        {
            _wasConnected = false;
            _lastMediaAssistRecord = null;
            _eqCompare.AbortOnInterrupt();
            if (_audioService.IsFindMyPlaying) _audioService.StopFindMyChime();
            if (_state.HeartRateSessionActive || _state.HeartRateBpm.HasValue)
            {
                UpdateState(_state with
                {
                    HeartRateSessionActive = false,
                    HeartRateBpm = null,
                    HeartRateConfidence = null,
                    HeartRateUpdatedAtUtc = null
                });
            }
            SyncStage4AudioServices(null, nextState);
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
            AerisClientLog.Info("mgr", $"EnsureAap attempting svc={_serviceMonitor.Status} settle={initialSettleDelayMs}ms failCount={_aapConsecutiveFailures}");
            opened = await _aapClient.ConnectAsync(bluetoothAddress).ConfigureAwait(false);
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
            IsCaseLidStateInferred = true,
            Battery = bat,
            EarStateLeft = useBleEar ? earL : _state.EarStateLeft,
            EarStateRight = useBleEar ? earR : _state.EarStateRight
        };

        UpdateState(nextBleState);

        // Case-open battery popup for known connected AirPods (W03, matching WPods commit 30dc36d).
        // Never fires for unknown/stranger AirPods; suppresses BLE repeats with 15 s cooldown.
        var nowUtc = DateTimeOffset.UtcNow;
        bool lidJustOpened = d.IsCaseLidOpen && !_lastObservedLidOpen;
        _lastObservedLidOpen = d.IsCaseLidOpen;
        if (lidJustOpened &&
            _settings.ShowCaseOpenPopup &&
            nextBleState.IsPaired &&
            nextBleState.IsConnected &&
            e.Rssi >= -82 &&
            (nowUtc - _lastCaseOpenPopupUtc) >= TimeSpan.FromSeconds(15))
        {
            _lastCaseOpenPopupUtc = nowUtc;
            CaseOpenedDetected?.Invoke(this, nextBleState);
        }

        // Detect AirPods steadily worn in-ear while connected to another device (e.g., iPhone)
        // and offer a right-side banner to switch them to this PC.
        // Require 2 consecutive InEar frames and a calm period after connect/disconnect so handoff
        // transitions never trigger false prompts.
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
                    PrimaryBudIsLeft = _state.PrimaryBudConfirmedByRolePacket
                        ? _state.PrimaryBudIsLeft
                        : (firstPodIsLeft ?? _state.PrimaryBudIsLeft)
                });
                CheckLowBattery(caps.IsOverEarSingleBattery);
                break;
            }
            case AacpParsedEvent.BudRoleChanged role:
                UpdateState(_state with
                {
                    PrimaryBudIsLeft = role.LeftIsPrimary,
                    PrimaryBudConfirmedByRolePacket = true
                });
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
                // If user changed mode physically on the AirPods stem, record manual override in StateCoordinator (A06)
                if (!_state.PendingListeningMode.HasValue)
                    _stateCoordinator.RecordManualOverride(ManagedParameter.ListeningMode, "active", mode.Mode.ToString());
                _noiseCoordinator.ApplyDeviceConfirmation(mode.Mode);
                break;
            case AacpParsedEvent.AllowOffChanged allowOff:
                UpdateState(_state with
                {
                    AllowOffListeningMode = allowOff.Allowed,
                    AllowOffSync = _state.AllowOffSync.WithConfirmed(allowOff.Allowed, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.ConversationAwarenessChanged ca:
                _conversationDucker.OnHardwareConversationAwarenessReported(ca.Enabled);
                UpdateState(_state with
                {
                    ConversationAwarenessEnabled = ca.Enabled,
                    ConversationAwarenessSync = _state.ConversationAwarenessSync.WithConfirmed(ca.Enabled, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.ConversationLevelChanged convLevel:
            {
                var pairCfg = GetActivePairSettings();
                if (pairCfg.ConversationActionMode == ConversationActionMode.HardwareOnly)
                {
                    // Hardware-only mode: do not modify any Windows audio
                }
                else if (pairCfg.ConversationActionMode == ConversationActionMode.PauseMedia)
                {
                    if (convLevel.Level <= 2)
                        _ = PauseMediaForSpeechAsync();
                }
                else if (pairCfg.ConversationActionMode is ConversationActionMode.DuckMusicOnly or ConversationActionMode.DuckSelectedApps)
                {
                    if (convLevel.Level <= 2)
                    {
                        _sessionController.ApplyTargetedConversationDuck(
                            pairCfg.ConversationActionMode,
                            pairCfg.ConversationDuckLevelPercent,
                            pairCfg.ConversationTargetApps,
                            pairCfg.ConversationExcludedApps);
                    }
                    else if (convLevel.Level >= 8)
                    {
                        _sessionController.RestoreTargetedConversationDucks();
                    }
                }
                else
                {
                    _conversationDucker.PostConversationLevel(
                        convLevel.Level,
                        _audioService.ActiveEndpointId,
                        Volatile.Read(ref _connectionGeneration));
                }
                UpdateState(_state with { LastConversationLevel = convLevel.Level });
                break;
            }
            case AacpParsedEvent.EarDetectionSettingChanged earCfg:
                UpdateState(_state with { EarDetectionHardwareEnabled = earCfg.Enabled });
                break;
            case AacpParsedEvent.PersonalizedVolumeChanged pv:
                UpdateState(_state with
                {
                    PersonalizedVolumeEnabled = pv.Enabled,
                    PersonalizedVolumeSync = _state.PersonalizedVolumeSync.WithConfirmed(pv.Enabled, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.OneBudAncChanged oneBud:
                UpdateState(_state with
                {
                    OneBudAncEnabled = oneBud.Enabled,
                    OneBudAncSync = _state.OneBudAncSync.WithConfirmed(oneBud.Enabled, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.AdaptiveNoiseStrengthChanged ancStr:
                UpdateState(_state with
                {
                    AdaptiveNoiseStrength = ancStr.Level,
                    AdaptiveNoiseStrengthSync = _state.AdaptiveNoiseStrengthSync.WithConfirmed(ancStr.Level, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.ChimeVolumeChanged chimeVol:
                UpdateState(_state with
                {
                    ChimeVolume = chimeVol.Level,
                    ChimeVolumeSync = _state.ChimeVolumeSync.WithConfirmed(chimeVol.Level, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.MicrophoneModeChanged mic:
                UpdateState(_state with
                {
                    MicrophoneMode = mic.Mode,
                    MicrophoneModeSync = _state.MicrophoneModeSync.WithConfirmed(mic.Mode, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.PressSpeedChanged ps:
                UpdateState(_state with
                {
                    PressSpeed = ps.Speed,
                    PressSpeedSync = _state.PressSpeedSync.WithConfirmed(ps.Speed, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.HoldDurationChanged hd:
                UpdateState(_state with
                {
                    HoldDuration = hd.Duration,
                    HoldDurationSync = _state.HoldDurationSync.WithConfirmed(hd.Duration, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.StemModesChanged sm:
                UpdateState(_state with
                {
                    StemModes = sm.Modes,
                    StemModesSync = _state.StemModesSync.WithConfirmed(sm.Modes, DateTimeOffset.UtcNow)
                });
                break;
            case AacpParsedEvent.MetadataReceived meta:
            {
                var nextModel = _state.ResolvedModel;
                var nextHwModel = _state.HardwareModel;
                if (AirPodsModelCatalog.TryGetByAppleModelNumber(meta.ModelName, out var modelInfo))
                {
                    _lastAapModel = modelInfo.Model;
                    nextHwModel = modelInfo.Model;
                    if (!_state.IsModelManuallyOverridden)
                    {
                        nextModel = modelInfo.Model;
                    }
                }
                UpdateState(_state with
                {
                    ResolvedModel = nextModel,
                    HardwareModel = nextHwModel,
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
            case AacpParsedEvent.HearingAidChanged ha:
                UpdateState(_state with
                {
                    HearingAidEnrolled = ha.Enrolled,
                    HearingAidEnabled = ha.Enabled
                });
                break;
            case AacpParsedEvent.HearingAssistChanged hass:
                UpdateState(_state with { HearingAssistEnabled = hass.Enabled });
                break;
            case AacpParsedEvent.MediaAssistRecordReceived ma:
                _lastMediaAssistRecord = ma.RawRecord;
                UpdateState(_state with
                {
                    MediaAssistEnrolled = ma.Enrolled,
                    MediaAssistCallsEnabled = ma.CallsEnabled,
                    MediaAssistMediaEnabled = ma.MediaEnabled,
                    HasMediaAssistRecord = true
                });
                break;
            case AacpParsedEvent.HeartRateReadingReceived hr:
                // Volatile in-RAM only; never logged, persisted, or exported (W20 privacy rule).
                if (_state.HeartRateSessionActive)
                {
                    UpdateState(_state with
                    {
                        HeartRateBpm = hr.Bpm,
                        HeartRateConfidence = hr.Confidence,
                        HeartRateUpdatedAtUtc = hr.ReceivedAtUtc
                    });
                }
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
        _conversationDucker.BindEndpoint(
            vol.IsAvailable ? vol.EndpointId : null,
            vol.IsAvailable ? vol.EndpointName : null,
            Volatile.Read(ref _connectionGeneration),
            "audio-state");
        VolumeChanged?.Invoke(this, vol);
    }

    private void OnAudioVolumeNotificationReceived(object? sender, VolumeNotificationEventArgs e)
    {
        if (!e.IsConversationDuckContext)
        {
            _stateCoordinator.RecordManualOverride(
                ManagedParameter.MasterVolume,
                "active",
                e.Level.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }
        _conversationDucker.PostExternalVolumeNotification(e, Volatile.Read(ref _connectionGeneration));
    }

    private async void OnLongSpeechPauseRequested(object? sender, EventArgs e) =>
        await PauseMediaForSpeechAsync().ConfigureAwait(false);

    private async Task PauseMediaForSpeechAsync()
    {
        string? pausedId = await _mediaService.PauseActiveMediaForConversationAsync().ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(pausedId))
        {
            _pausedByLongSpeechSessionId = pausedId;
            bool en = _settings.Language == "en";
            StatusMessageRequested?.Invoke(this, en
                ? "Media paused during conversation"
                : "Воспроизведение на паузе во время разговора");
        }
    }

    public async Task<bool> ResumeMediaPausedForConversationAsync()
    {
        string? id = _pausedByLongSpeechSessionId;
        _pausedByLongSpeechSessionId = null;
        if (string.IsNullOrWhiteSpace(id)) return false;
        return await _mediaService.ResumeSpecificSessionDirectAsync(id).ConfigureAwait(false);
    }

    public async Task TriggerTimedTransparencyAsync(int seconds = 15)
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        var act = _holdTransparency.TriggerTimed(
            seconds,
            caps,
            _state.EffectiveListeningMode,
            _volumeState.Level,
            _volumeState.IsMuted,
            _settings.HoldTransparencyDuckPercent);
        await ApplyHoldTransparencyActionAsync(act).ConfigureAwait(false);
    }

    public async Task BeginHoldTransparencyAsync()
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        var act = _holdTransparency.BeginHold(
            caps,
            _state.EffectiveListeningMode,
            _volumeState.Level,
            _volumeState.IsMuted,
            _settings.HoldTransparencyDuckPercent);
        await ApplyHoldTransparencyActionAsync(act).ConfigureAwait(false);
    }

    public async Task ReleaseHoldTransparencyAsync(string reason = "release")
    {
        var act = _holdTransparency.Release(reason);
        await ApplyHoldTransparencyActionAsync(act).ConfigureAwait(false);
    }

    private async Task ApplyHoldTransparencyActionAsync(HoldTransparencyAction act)
    {
        if (act.ShouldSetListeningMode && act.TargetListeningMode.HasValue)
            await SetListeningModeAsync(act.TargetListeningMode.Value).ConfigureAwait(false);
        if (act.ShouldSetVolume && act.TargetVolume.HasValue)
            SetVolume(act.TargetVolume.Value);
    }

    public async Task ApplyScenarioProfileAsync(ScenarioProfile profile)
    {
        if (profile is null) return;
        if (profile.ListeningMode.HasValue)
        {
            var res = _stateCoordinator.AcquireLease(
                ManagedParameter.ListeningMode,
                "active",
                StateOwnerPriority.AppProfile,
                profile.Id,
                profile.Name,
                (_state.EffectiveListeningMode ?? ListeningMode.Off).ToString(),
                profile.ListeningMode.Value.ToString(),
                "scenario-profile");
            if (res.Accepted)
                await SetListeningModeAsync(profile.ListeningMode.Value).ConfigureAwait(false);
        }
        if (profile.AdaptiveNoiseStrength.HasValue)
            await SetAdaptiveNoiseStrengthAsync(profile.AdaptiveNoiseStrength.Value).ConfigureAwait(false);
        if (profile.MicrophoneMode.HasValue)
            await SetMicrophoneModeAsync(profile.MicrophoneMode.Value).ConfigureAwait(false);
        if (profile.ConversationActionMode.HasValue)
            SetConversationActionMode(profile.ConversationActionMode.Value);
        if (profile.ConversationDuckLevelPercent.HasValue)
            SetConversationDuckLevelPercent(profile.ConversationDuckLevelPercent.Value);
        if (profile.EarPauseMode.HasValue)
            SetEarPauseMode(profile.EarPauseMode.Value);
        if (profile.ApplyVolume && profile.TargetVolume01.HasValue)
            SetVolume(profile.TargetVolume01.Value);
        if (profile.ApplyCustomEq && profile.TargetCustomEq is not null)
            await SetCustomEqAsync(profile.TargetCustomEq).ConfigureAwait(false);
        foreach (var (appId, vol) in profile.AppVolumeOverrides)
            _sessionController.SetAppVolume(appId, vol);
    }

    public async Task<bool> UndoLastAutomatedChangeAsync()
    {
        var latest = _stateCoordinator.GetLatestChange();
        if (latest is null) return false;
        var res = _stateCoordinator.UndoAuditEntry(latest.Id);
        if (!res.ShouldRestore || string.IsNullOrWhiteSpace(res.RestoreValue)) return false;

        if (latest.Parameter == ManagedParameter.ListeningMode && Enum.TryParse<ListeningMode>(res.RestoreValue, out var mode))
        {
            await SetListeningModeAsync(mode).ConfigureAwait(false);
            return true;
        }
        if (latest.Parameter == ManagedParameter.MasterVolume &&
            float.TryParse(res.RestoreValue, System.Globalization.CultureInfo.InvariantCulture, out float vol))
        {
            SetVolume(vol);
            return true;
        }
        return false;
    }

    public void SetConversationActionMode(ConversationActionMode mode)
    {
        GetActivePairSettings().ConversationActionMode = mode;
        if (mode != ConversationActionMode.DuckAllMedia)
            _sessionController.RestoreTargetedConversationDucks();
        SaveSettings();
    }

    /// <summary>
    /// Releases AirPods from this PC cleanly and reports honestly without pretending iPhone accepted (A10).
    /// </summary>
    public async Task<string> ReleaseAirPodsToOtherDeviceAsync()
    {
        bool en = _settings.Language == "en";
        if (string.IsNullOrWhiteSpace(_state.BluetoothAddress))
            return en ? "No active AirPods pair" : "Нет активной пары AirPods";

        var (_, defaultName) = _audioService.GetDefaultConsoleRenderEndpointInfo();
        if (!string.IsNullOrWhiteSpace(defaultName) &&
            !defaultName.Contains(_state.FriendlyName, StringComparison.OrdinalIgnoreCase))
        {
            _previousPcOutputName = defaultName;
        }

        bool ok = await DisconnectPairAsync(_state.BluetoothAddress).ConfigureAwait(false);
        if (ok)
        {
            return en
                ? "Released from this PC. Your phone or another device can now connect."
                : "Наушники отпущены этим ПК. Теперь их может подключить телефон или другое устройство.";
        }
        return en
            ? "Could not release audio link; opening Windows sound settings."
            : "Не удалось отпустить аудиоканал; открываю настройки звука Windows.";
    }

    private void OnAutomationWatchTick()
    {
        if (_disposed) return;

        // Enforce Hold/Timed Transparency deadline (A01 lost KeyUp watchdog / 15-30-60s timer)
        if (_holdTransparency.CheckTimeout() is { } expired)
        {
            _ = ApplyHoldTransparencyActionAsync(expired);
        }

        // Sleep Timer tick (A17)
        if (_sleepTimer.IsActive)
        {
            bool callActive = _aapClient.CallAudioActive || (!IsDemoMode && _audioService.HasActiveVoiceCaptureSession());
            var stTick = _sleepTimer.Tick(DateTimeOffset.UtcNow, callActive, _state.IsConnected);
            if (stTick.FadeMultiplier01 is float mult)
            {
                int pct = Math.Clamp((int)Math.Round(mult * 100f), 10, 90);
                _sessionController.ApplyTargetedConversationDuck(ConversationActionMode.DuckMusicOnly, pct, null, null);
            }
            if (stTick.ShouldPauseMediaNow)
            {
                _ = NowPlayingMediaService.PauseActiveAsync(_settings.PinnedMediaPlayerId);
            }
            if (stTick.ShouldRestoreBaselineNow)
            {
                _sessionController.RestoreTargetedConversationDucks();
            }
        }

        // Power lifecycle laptop battery saver (A26): pause keep-alive on battery outside calls
        if (!IsDemoMode && _settings.PauseKeepAliveOnLaptopBattery)
        {
            var pwr = PowerLifecycleMonitor.Query();
            bool inCall = _aapClient.CallAudioActive || _audioService.HasActiveVoiceCaptureSession();
            _lowLatency.SetPowerSuppression((pwr.IsOnBattery && pwr.IsEnergySaverActive) && !inCall);
        }

        // Local usage history & battery intelligence tick (A18-A21)
        var nowUtc = DateTimeOffset.UtcNow;
        double deltaSec = (nowUtc - _lastUsageTickUtc).TotalSeconds;
        _lastUsageTickUtc = nowUtc;
        if (_state.IsConnected)
        {
            _lastSeenConnectedUtc = nowUtc;
            var caps = GetHardwareCapabilities();
            bool worn = _state.EarStateLeft == EarDetectionState.InEar || _state.EarStateRight == EarDetectionState.InEar;
            bool inCall = _aapClient.CallAudioActive;
            _usageHistory.RecordTick(DateTimeOffset.Now, deltaSec, worn, isPlayingAudio: worn && !inCall, inCall, _state.EffectiveListeningMode);

            int? activePct = _state.Battery.LowestActivePercent(caps.IsOverEarSingleBattery);
            if (activePct.HasValue && _state.EffectiveListeningMode.HasValue)
            {
                _batteryForecast.AddSample(new BatteryDrainSample(
                    nowUtc, activePct.Value, _state.EffectiveListeningMode.Value, _state.Battery.Source, IsCharging: false));
            }

            _batteryAlerts.BudLowThreshold = _settings.LowBatteryThreshold;
            _batteryAlerts.CaseLowThreshold = _settings.CaseLowBatteryThreshold;
            var smartAlerts = _batteryAlerts.Evaluate(_state.Battery, caps.IsOverEarSingleBattery, _state.EarStateLeft, _state.EarStateRight, _state.EffectiveMicrophoneMode ?? MicrophoneMode.Automatic, nowUtc);
            foreach (var alert in smartAlerts)
            {
                StatusMessageRequested?.Invoke(this, alert.Message);
            }

            _chargingCheck.TargetChargePercent = _settings.TargetChargeAlertPercent;
            var chg = _chargingCheck.Evaluate(_state.Battery, _state.EarStateLeft, _state.EarStateRight, nowUtc);
            if (chg.SeatingWarningActive && !string.IsNullOrWhiteSpace(chg.SeatingWarningMessage))
                StatusMessageRequested?.Invoke(this, chg.SeatingWarningMessage);
            if (chg.TargetChargeReached && !string.IsNullOrWhiteSpace(chg.TargetChargeMessage))
                StatusMessageRequested?.Invoke(this, chg.TargetChargeMessage);

            // Optional sanitized OBS text file export (A23)
            if (!string.IsNullOrWhiteSpace(_settings.ObsStatusExportPath))
            {
                try
                {
                    string obsText = AerisIpcProtocol.FormatObsStatusText(_state, _volumeState.IsMuted, new ObsExportOptions());
                    File.WriteAllText(_settings.ObsStatusExportPath, obsText);
                }
                catch { }
            }
        }

        // Evaluate local scriptless rules (A05)
        if (!IsDemoMode && _state.IsConnected && _settings.AutomationRules.Any(r => r.IsEnabled))
        {
            var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
            var sessions = _sessionController.GetActiveSessions();
            var activeApps = sessions.Where(s => s.IsActive).Select(s => s.AppId).ToList();
            var snap = new AutomationContextSnapshot(
                _state.IsConnected,
                _state.BluetoothAddress,
                _state.EarStateLeft,
                _state.EarStateRight,
                _state.Battery.LowestActivePercent(caps.IsOverEarSingleBattery),
                _aapClient.CallAudioActive || _audioService.HasActiveVoiceCaptureSession(),
                activeApps,
                DateTimeOffset.Now,
                _state.EffectiveListeningMode);

            var actions = _automationEngine.Evaluate(_settings.AutomationRules, snap);
            foreach (var act in actions)
            {
                if (act.TargetListeningMode.HasValue)
                    _ = SetListeningModeAsync(act.TargetListeningMode.Value);
                else if (act.IsEntering && !string.IsNullOrWhiteSpace(act.TargetProfileId))
                {
                    var prof = _settings.ScenarioProfiles.FirstOrDefault(p => p.Id == act.TargetProfileId);
                    if (prof is not null) _ = ApplyScenarioProfileAsync(prof);
                }
            }
        }
    }

    private void OnConversationDiagnosticsChanged(object? sender, ConversationDuckDiagnostics diag)
    {
        UpdateState(_state with { ConversationDiagnostics = diag });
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

        // AirPods Pro 2 / Pro 3 / 4 ANC reject ListeningMode.Off (0x0D 0x01) with an error chime
        // whenever AllowOff (0x34) is not enabled in AirPods memory. Because we never write 0x34
        // silently on connect, enable 0x34 on-demand ONLY when the user explicitly requests Off.
        if (!IsDemoMode && mode == ListeningMode.Off)
        {
            var caps = GetHardwareCapabilities();
            if (caps.RequiresAllowOffSetting && _state.EffectiveAllowOff != true)
            {
                bool allowedSent = await _aapClient.SendAllowOffOptionAsync(true).ConfigureAwait(false);
                if (allowedSent)
                {
                    long seq = Interlocked.Increment(ref _settingSequence);
                    UpdateState(_state with
                    {
                        AllowOffListeningMode = true,
                        AllowOffSync = _state.AllowOffSync.WithPending(true, DateTimeOffset.UtcNow, seq)
                    });
                    await Task.Delay(45).ConfigureAwait(false);
                }
            }
        }

        return await _noiseCoordinator.RequestModeAsync(mode).ConfigureAwait(false);
    }

    public async Task CycleListeningModeAsync()
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        bool allowOff = _settings.AllowOffModeInBar && (_state.EffectiveAllowOff ?? true);
        var modes = caps.GetAvailableModes(allowOff);
        if (modes.Count == 0) return;

        var current = _state.EffectiveListeningMode;
        int idx = current.HasValue ? modes.ToList().IndexOf(current.Value) : -1;
        var next = modes[(idx + 1) % modes.Count];
        await SetListeningModeAsync(next).ConfigureAwait(false);
    }

    public async Task PreviousListeningModeAsync()
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        bool allowOff = _settings.AllowOffModeInBar && (_state.EffectiveAllowOff ?? true);
        var modes = caps.GetAvailableModes(allowOff);
        if (modes.Count == 0) return;

        var current = _state.EffectiveListeningMode;
        int idx = current.HasValue ? modes.ToList().IndexOf(current.Value) : 0;
        var prev = modes[(idx - 1 + modes.Count) % modes.Count];
        await SetListeningModeAsync(prev).ConfigureAwait(false);
    }

    /// <summary>
    /// Selects <paramref name="target"/>; if already active, returns to the previous confirmed listening mode (W09).
    /// </summary>
    public async Task ToggleOrSetListeningModeAsync(ListeningMode target)
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        bool allowOff = _settings.AllowOffModeInBar && (_state.EffectiveAllowOff ?? true);
        var modes = caps.GetAvailableModes(allowOff);
        if (!modes.Contains(target)) return;

        if (_state.EffectiveListeningMode == target &&
            _noiseCoordinator.PreviousConfirmedMode is { } prev &&
            prev != target &&
            modes.Contains(prev))
        {
            await SetListeningModeAsync(prev).ConfigureAwait(false);
            return;
        }

        await SetListeningModeAsync(target).ConfigureAwait(false);
    }

    public Task ToggleConversationAwarenessAsync() =>
        SetConversationAwarenessAsync(_state.EffectiveConversationAwareness != true);

    public async Task SelectPairAsync(string bluetoothAddress)
    {
        if (string.IsNullOrWhiteSpace(bluetoothAddress) || IsDemoMode) return;
        if (string.Equals(_settings.SelectedDeviceAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_state.BluetoothAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase))
            return;

        _settings.SelectedDeviceAddress = bluetoothAddress;
        SaveSettings();

        // Isolate timers, AAP channel, and endpoint binding before switching to the newly chosen pair (W01)
        long gen = Interlocked.Increment(ref _connectionGeneration);
        _conversationDucker.BindEndpoint(null, null, gen, "pair-switched");
        _aapClient.Disconnect();
        _noiseCoordinator.ResetState();
        _mediaService.Reset();
        _batteryAggregator.Reset();
        _wasConnected = false;

        await RefreshRealDevicesAsync().ConfigureAwait(false);
    }

    public async Task<bool> ConnectPairAsync(string bluetoothAddress)
    {
        await SelectPairAsync(bluetoothAddress).ConfigureAwait(false);
        return await TryConnectToPcAsync(openSettingsOnFailure: false).ConfigureAwait(false);
    }

    public async Task<bool> DisconnectPairAsync(string bluetoothAddress)
    {
        if (IsDemoMode || string.IsNullOrWhiteSpace(bluetoothAddress)) return false;
        var match = _state.KnownPairs.FirstOrDefault(p =>
            string.Equals(p.BluetoothAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase));
        if (match is null) return false;

        if (string.Equals(_state.BluetoothAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase))
        {
            long gen = Interlocked.Increment(ref _connectionGeneration);
            _conversationDucker.BindEndpoint(null, null, gen, "manual-disconnect");
            _aapClient.Disconnect();
        }

        bool ok = await _bluetoothService.RequestDisconnectAsync(match.ContainerId, match.FriendlyName, _audioService).ConfigureAwait(false);
        await Task.Delay(450).ConfigureAwait(false);
        await RefreshRealDevicesAsync().ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> ReconnectPairAsync(string bluetoothAddress)
    {
        await DisconnectPairAsync(bluetoothAddress).ConfigureAwait(false);
        await Task.Delay(600).ConfigureAwait(false);
        return await ConnectPairAsync(bluetoothAddress).ConfigureAwait(false);
    }

    /// <summary>Removes local Aeris profile/overrides for a pair without unpairing in Windows (W01).</summary>
    public void ForgetLocalPairProfile(string bluetoothAddress)
    {
        if (string.IsNullOrWhiteSpace(bluetoothAddress)) return;
        string key = AppSettings.NormalizePairKey(bluetoothAddress);
        _settings.PerPairSettings.Remove(key);
        _settings.KnownPairProfiles.Remove(key);
        _settings.PerDeviceOverrides.Remove(bluetoothAddress);
        if (string.Equals(_settings.SelectedDeviceAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase))
            _settings.SelectedDeviceAddress = null;
        SaveSettings();
        _ = RefreshRealDevicesAsync();
    }

    public async Task<bool> SetPressSpeedAsync(PressSpeed speed)
    {
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                PressSpeed = speed,
                PressSpeedSync = _state.PressSpeedSync.WithConfirmed(speed, now)
            });
            return true;
        }
        if (!_aapClient.IsConnected) return false;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            PressSpeedSync = _state.PressSpeedSync.WithPending(speed, now, seq)
        });
        bool sent = await _aapClient.SendPressSpeedAsync(speed).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with { PressSpeedSync = _state.PressSpeedSync.WithFailed(seq, _aapClient.LastError) });
            return false;
        }
        ScheduleUnconfirmedCheck(seq, s => s.PressSpeedSync, (s, next) => s with { PressSpeedSync = next });
        return true;
    }

    public async Task<bool> SetHoldDurationAsync(HoldDuration duration)
    {
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                HoldDuration = duration,
                HoldDurationSync = _state.HoldDurationSync.WithConfirmed(duration, now)
            });
            return true;
        }
        if (!_aapClient.IsConnected) return false;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            HoldDurationSync = _state.HoldDurationSync.WithPending(duration, now, seq)
        });
        bool sent = await _aapClient.SendHoldDurationAsync(duration).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with { HoldDurationSync = _state.HoldDurationSync.WithFailed(seq, _aapClient.LastError) });
            return false;
        }
        ScheduleUnconfirmedCheck(seq, s => s.HoldDurationSync, (s, next) => s with { HoldDurationSync = next });
        return true;
    }

    public async Task<bool> SetStemModesAsync(StemModes requestedModes)
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
        bool allowOff = _settings.AllowOffModeInBar && (_state.EffectiveAllowOff ?? true);
        if (!StemModesPolicy.TryValidate(requestedModes, caps, allowOff, out var sanitized, out _))
            return false;

        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                StemModes = sanitized,
                StemModesSync = _state.StemModesSync.WithConfirmed(sanitized, now)
            });
            return true;
        }
        if (!_aapClient.IsConnected) return false;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            StemModesSync = _state.StemModesSync.WithPending(sanitized, now, seq)
        });
        bool sent = await _aapClient.SendStemModesAsync(sanitized).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with { StemModesSync = _state.StemModesSync.WithFailed(seq, _aapClient.LastError) });
            return false;
        }
        ScheduleUnconfirmedCheck(seq, s => s.StemModesSync, (s, next) => s with { StemModesSync = next });
        return true;
    }

    private void ScheduleUnconfirmedCheck<T>(
        long seq,
        Func<AirPodsDeviceState, HardwareSettingState<T>> getter,
        Func<AirPodsDeviceState, HardwareSettingState<T>, AirPodsDeviceState> setter) where T : struct
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(2500).ConfigureAwait(false);
            if (_disposed) return;
            var current = getter(_state);
            if (current.Status == SettingSyncStatus.Pending && current.Sequence == seq)
            {
                UpdateState(setter(_state, current.WithSentUnconfirmed(seq)));
            }
        });
    }

    public async Task SetConversationAwarenessAsync(bool enabled)
    {
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                ConversationAwarenessEnabled = enabled,
                ConversationAwarenessSync = _state.ConversationAwarenessSync.WithConfirmed(enabled, now)
            });
            return;
        }
        if (!_aapClient.IsConnected) return;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            ConversationAwarenessSync = _state.ConversationAwarenessSync.WithPending(enabled, now, seq)
        });

        bool sent = await _aapClient.SendConversationAwarenessAsync(enabled).ConfigureAwait(false);
        _conversationDucker.Record0x28Sent(sent);

        if (!sent)
        {
            UpdateState(_state with
            {
                ConversationAwarenessSync = _state.ConversationAwarenessSync.WithFailed(seq, _aapClient.LastError)
            });
            return;
        }

        if (!enabled)
        {
            _conversationDucker.OnHardwareConversationAwarenessReported(false);
        }

        ScheduleUnconfirmedCheck(
            seq,
            s => s.ConversationAwarenessSync,
            (s, next) => s with { ConversationAwarenessSync = next });
    }

    public async Task SetPersonalizedVolumeAsync(bool enabled)
    {
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                PersonalizedVolumeEnabled = enabled,
                PersonalizedVolumeSync = _state.PersonalizedVolumeSync.WithConfirmed(enabled, now)
            });
            return;
        }
        if (!_aapClient.IsConnected) return;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            PersonalizedVolumeSync = _state.PersonalizedVolumeSync.WithPending(enabled, now, seq)
        });

        bool sent = await _aapClient.SendPersonalizedVolumeAsync(enabled).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with
            {
                PersonalizedVolumeSync = _state.PersonalizedVolumeSync.WithFailed(seq, _aapClient.LastError)
            });
            return;
        }

        ScheduleUnconfirmedCheck(
            seq,
            s => s.PersonalizedVolumeSync,
            (s, next) => s with { PersonalizedVolumeSync = next });
    }

    public async Task SetAllowOffModeAsync(bool allowed)
    {
        var now = DateTimeOffset.UtcNow;
        _settings.AllowOffModeInBar = allowed;
        var pair = GetActivePairSettings();
        pair.AllowOffMode = allowed;
        SaveSettings();

        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                AllowOffListeningMode = allowed,
                AllowOffSync = _state.AllowOffSync.WithConfirmed(allowed, now)
            });
            return;
        }

        if (_aapClient.IsConnected)
        {
            long seq = Interlocked.Increment(ref _settingSequence);
            UpdateState(_state with
            {
                AllowOffSync = _state.AllowOffSync.WithPending(allowed, now, seq)
            });
            bool sent = await _aapClient.SendAllowOffOptionAsync(allowed).ConfigureAwait(false);
            if (!sent)
            {
                UpdateState(_state with
                {
                    AllowOffSync = _state.AllowOffSync.WithFailed(seq, _aapClient.LastError)
                });
                return;
            }
            ScheduleUnconfirmedCheck(
                seq,
                s => s.AllowOffSync,
                (s, next) => s with { AllowOffSync = next });

            // Per W07 / WPods EnforceAllowOffAsync: turning Allow Off off also removes Off from stem cycle
            // and shifts away from ListeningMode.Off to Transparency if active.
            if (!allowed)
            {
                var caps = DeviceCapabilitiesService.GetCapabilities(_state.ResolvedModel);
                if (_state.EffectiveStemModes is { } currentStem && (currentStem & StemModes.Off) != 0)
                {
                    var enforced = StemModesPolicy.EnforceConstraints(currentStem, caps, allowOff: false);
                    if (enforced != currentStem)
                        await SetStemModesAsync(enforced).ConfigureAwait(false);
                }
                if (_state.EffectiveListeningMode == ListeningMode.Off && caps.SupportsTransparency)
                {
                    await SetListeningModeAsync(ListeningMode.Transparency).ConfigureAwait(false);
                }
            }
        }
        else
        {
            UpdateState(_state with { AllowOffListeningMode = allowed });
        }
    }

    public async Task SetMicrophoneModeAsync(MicrophoneMode mode)
    {
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                MicrophoneMode = mode,
                MicrophoneModeSync = _state.MicrophoneModeSync.WithConfirmed(mode, now)
            });
            return;
        }
        if (!_aapClient.IsConnected) return;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            MicrophoneModeSync = _state.MicrophoneModeSync.WithPending(mode, now, seq)
        });
        bool sent = await _aapClient.SendMicrophoneModeAsync(mode).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with
            {
                MicrophoneModeSync = _state.MicrophoneModeSync.WithFailed(seq, _aapClient.LastError)
            });
            return;
        }

        ScheduleUnconfirmedCheck(
            seq,
            s => s.MicrophoneModeSync,
            (s, next) => s with { MicrophoneModeSync = next });
    }

    public async Task<bool> SetOneBudAncAsync(bool enabled)
    {
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                OneBudAncEnabled = enabled,
                OneBudAncSync = _state.OneBudAncSync.WithConfirmed(enabled, now)
            });
            return true;
        }
        if (!_aapClient.IsConnected) return false;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            OneBudAncSync = _state.OneBudAncSync.WithPending(enabled, now, seq)
        });
        bool sent = await _aapClient.SendOneBudAncAsync(enabled).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with
            {
                OneBudAncSync = _state.OneBudAncSync.WithFailed(seq, _aapClient.LastError)
            });
            return false;
        }

        ScheduleUnconfirmedCheck(
            seq,
            s => s.OneBudAncSync,
            (s, next) => s with { OneBudAncSync = next });
        return true;
    }

    public async Task<bool> SetAdaptiveNoiseStrengthAsync(int level0To100)
    {
        int clamped = Math.Clamp(level0To100, 0, 100);
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                AdaptiveNoiseStrength = clamped,
                AdaptiveNoiseStrengthSync = _state.AdaptiveNoiseStrengthSync.WithConfirmed(clamped, now)
            });
            return true;
        }
        if (!_aapClient.IsConnected) return false;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            AdaptiveNoiseStrengthSync = _state.AdaptiveNoiseStrengthSync.WithPending(clamped, now, seq)
        });
        bool sent = await _aapClient.SendAdaptiveNoiseStrengthAsync(clamped).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with
            {
                AdaptiveNoiseStrengthSync = _state.AdaptiveNoiseStrengthSync.WithFailed(seq, _aapClient.LastError)
            });
            return false;
        }

        ScheduleUnconfirmedCheck(
            seq,
            s => s.AdaptiveNoiseStrengthSync,
            (s, next) => s with { AdaptiveNoiseStrengthSync = next });
        return true;
    }

    public async Task<bool> SetChimeVolumeAsync(int level0To100)
    {
        int clamped = Math.Clamp(level0To100, 0, 100);
        var now = DateTimeOffset.UtcNow;
        if (IsDemoMode)
        {
            UpdateState(_state with
            {
                ChimeVolume = clamped,
                ChimeVolumeSync = _state.ChimeVolumeSync.WithConfirmed(clamped, now)
            });
            return true;
        }
        if (!_aapClient.IsConnected) return false;

        long seq = Interlocked.Increment(ref _settingSequence);
        UpdateState(_state with
        {
            ChimeVolumeSync = _state.ChimeVolumeSync.WithPending(clamped, now, seq)
        });
        bool sent = await _aapClient.SendChimeVolumeAsync(clamped).ConfigureAwait(false);
        if (!sent)
        {
            UpdateState(_state with
            {
                ChimeVolumeSync = _state.ChimeVolumeSync.WithFailed(seq, _aapClient.LastError)
            });
            return false;
        }

        ScheduleUnconfirmedCheck(
            seq,
            s => s.ChimeVolumeSync,
            (s, next) => s with { ChimeVolumeSync = next });
        return true;
    }

    public PairProfileSettings GetActivePairSettings() =>
        _settings.GetOrCreatePairSettings(
            string.IsNullOrWhiteSpace(_state.BluetoothAddress)
                ? _settings.LastConnectedDeviceAddress
                : _state.BluetoothAddress);

    public void SetConversationWindowsDucking(bool enabled)
    {
        _settings.ConversationWindowsDuckingEnabled = enabled;
        GetActivePairSettings().ConversationWindowsDuckingEnabled = enabled;
        SaveSettings();
    }

    public void SetConversationDuckLevelPercent(int percent)
    {
        int clamped = Math.Clamp(percent, 10, 90);
        _settings.ConversationDuckLevelPercent = clamped;
        GetActivePairSettings().ConversationDuckLevelPercent = clamped;
        SaveSettings();
    }

    public void SetEarPauseMode(EarPauseMode mode)
    {
        _settings.EarPauseMode = mode;
        GetActivePairSettings().EarPauseMode = mode;
        SaveSettings();
    }

    public ConversationDuckDiagnostics GetConversationDiagnostics() => _conversationDucker.Diagnostics;

    public void OnSystemSuspend()
    {
        if (IsDemoMode || _disposed) return;
        _ = ReleaseHoldTransparencyAsync("system-suspend");
        _sessionController.RestoreTargetedConversationDucks();
        _lowLatency.SetPowerSuppression(true);
        _deviceMixer.Stop();
        _stateCoordinator.AdvanceGeneration();
        _conversationDucker.OnSystemSuspend();
    }

    public void OnWorkstationLocked()
    {
        if (IsDemoMode || _disposed) return;
        _ = ReleaseHoldTransparencyAsync("workstation-locked");
    }

    public void OnSystemResume()
    {
        if (IsDemoMode || _disposed) return;
        long gen = Interlocked.Increment(ref _connectionGeneration);
        _stateCoordinator.AdvanceGeneration();
        _lowLatency.SetPowerSuppression(false);
        _conversationDucker.BindEndpoint(null, null, gen, "system-resume");
        _ = RefreshRealDevicesAsync();
    }

    public MicRouteDecision GetCurrentMicRouteDecision()
    {
        var pair = GetActivePairSettings();
        bool hfpBusy = !IsDemoMode && _state.IsConnected &&
            _micRouting.IsHandsFreeMicRecording(_state.ContainerId, _state.FriendlyName);
        var captures = IsDemoMode ? [] : _micRouting.EnumerateCaptureDevices();
        var snap = _micPipeline.GetSnapshot();
        return MicRoutingService.ResolvePolicy(
            pair,
            MicPipelineService.ModelSupportsStereoMic(_state.ResolvedModel),
            hfpBusy,
            snap.VirtualUsbMicAttached,
            captures);
    }

    public IReadOnlyList<MixerEndpointCandidate> GetMixerCandidates() =>
        IsDemoMode ? [] : _deviceMixer.EnumerateCandidateSources(_audioService.ActiveEndpointId);

    public bool TryToggleMixerSource(string deviceId, string displayName, bool isLoopback, bool enabled, out string? blockReason)
    {
        blockReason = null;
        var pair = GetActivePairSettings();
        if (enabled &&
            !string.IsNullOrWhiteSpace(_audioService.ActiveEndpointId) &&
            string.Equals(deviceId, _audioService.ActiveEndpointId, StringComparison.OrdinalIgnoreCase))
        {
            blockReason = "feedback-loop-blocked";
            return false;
        }

        var existing = pair.AudioMixerSources.FirstOrDefault(s => string.Equals(s.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            pair.AudioMixerSources.Add(new MixerSourcePreference
            {
                DeviceId = deviceId,
                DisplayName = displayName,
                IsOutputLoopback = isLoopback,
                Enabled = enabled,
                Gain01 = 0.15f // safe initial monitoring level (W17)
            });
        }
        else
        {
            existing.Enabled = enabled;
            if (!string.IsNullOrWhiteSpace(displayName)) existing.DisplayName = displayName;
        }
        SaveSettings();
        return true;
    }

    public void SetMixerSourceGain(string deviceId, float gain01)
    {
        var pair = GetActivePairSettings();
        var existing = pair.AudioMixerSources.FirstOrDefault(s => string.Equals(s.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        if (existing is null) return;
        existing.Gain01 = Math.Clamp(gain01, 0f, 1.5f);
        SaveSettings();
    }

    private void SyncStage4AudioServices(string? btAddress, AirPodsDeviceState state)
    {
        var pair = _settings.GetOrCreatePairSettings(btAddress);
        _micPipeline.ApplyDspSettings(pair);

        if (IsDemoMode)
            return;

        string? epId = state.IsConnected ? _audioService.ActiveEndpointId : null;
        string? epName = state.IsConnected ? _audioService.ActiveEndpointName : null;

        _lowLatency.Configure(pair.LowAudioLatencyEnabled, pair.LowMicLatencyEnabled, pair.LowMicLatencyTimeoutMinutes);
        _lowLatency.UpdateTargetEndpoint(epId, epName, state.IsConnected);

        _deviceMixer.ApplyConfiguration(epId, state.IsConnected && pair.AudioMixerEnabled, pair.AudioMixerSources);

        ulong addr = 0;
        AerisAapClient.TryParseBluetoothAddress(btAddress, out addr);
        var route = GetCurrentMicRouteDecision();
        _micPipeline.UpdateConnection(addr, state.FriendlyName, state.ResolvedModel, pair, route, state.IsConnected);
    }

    private void ApplyActivePairOptions(string? btAddress)
    {
        var pair = _settings.GetOrCreatePairSettings(btAddress);
        _conversationDucker.UpdateOptions(new ConversationDuckerOptions
        {
            WindowsDuckingEnabled = pair.ConversationWindowsDuckingEnabled,
            DuckPercent = pair.ConversationDuckLevelPercent,
            DuckRampMs = pair.ConversationDuckRampMs,
            RestoreRampMs = pair.ConversationRestoreRampMs,
            QuietRestoreMs = pair.ConversationQuietRestoreMs,
            LongSpeechPauseSeconds = pair.ConversationLongSpeechPauseSeconds
        });

        _mediaService.UpdateOptions(new EarPauseOptions
        {
            AutoPauseEnabled = _settings.AutoPauseOnEarRemove,
            AutoResumeEnabled = _settings.AutoResumeOnEarInsert,
            Mode = pair.EarPauseMode,
            PreferredBud = pair.EarPausePreferredBud,
            DebounceMs = pair.EarPauseDebounceMs,
            ResumeWindowSeconds = pair.EarResumeWindowSeconds
        });

        SyncStage4AudioServices(btAddress, _state);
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

    public bool IsFindMyPlaying => _audioService.IsFindMyPlaying;

    /// <summary>
    /// Safe Find My Nearby chime playback (A22): strictly refuses playback if the target bud is InEar or Unknown.
    /// </summary>
    public async Task<(bool Started, string Message)> TryStartSafeFindMySoundAsync(FindMyChannel channel)
    {
        var caps = GetHardwareCapabilities();
        var target = channel switch
        {
            FindMyChannel.Left => FindMyChannelTarget.Left,
            FindMyChannel.Right => FindMyChannelTarget.Right,
            _ => FindMyChannelTarget.Both
        };
        var safety = FindMySafetyGuard.Evaluate(
            _state.IsConnected,
            caps.IsOverEarSingleBattery,
            _state.EarStateLeft,
            _state.EarStateRight,
            target,
            isEnglish: _settings.Language == "en");

        if (!safety.Allowed)
            return (false, safety.UserMessage);

        if (!IsDemoMode)
            await _audioService.PlayFindMyChimeAsync(channel).ConfigureAwait(false);
        return (true, string.Empty);
    }

    public Task StartFindMySoundAsync(FindMyChannel channel) =>
        TryStartSafeFindMySoundAsync(channel);

    public void StopFindMySound() => _audioService.StopFindMyChime();

    // ---- Stage 6 (A11-A26) Orchestration Helpers ----

    public async Task<bool> ApplyEqPresetByNameAsync(string presetName)
    {
        var preset = _eqLibrary.All.FirstOrDefault(p =>
            string.Equals(p.Name, presetName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Id, presetName, StringComparison.OrdinalIgnoreCase));
        if (preset is null) return false;
        _eqLibrary.PushUndo(_state.CustomEq);
        return await SetCustomEqAsync(preset.ToSettings()).ConfigureAwait(false);
    }

    public EqPreset SaveCurrentEqAsPreset(string name)
    {
        var saved = _eqLibrary.SavePreset(name, _state.CustomEq, _state.HardwareModel != AirPodsModel.Unknown ? _state.HardwareModel : _state.ResolvedModel);
        _settings.EqPresets = _eqLibrary.All.ToList();
        SaveSettings();
        return saved;
    }

    public async Task<bool> UndoLastEqChangeAsync()
    {
        var prev = _eqLibrary.PopUndo();
        if (prev is null) return false;
        return await SetCustomEqAsync(prev).ConfigureAwait(false);
    }

    public void ApplyGameChatBalance(float balanceMinus1ToPlus1)
    {
        _gameChatBalance.IsEnabled = MathF.Abs(balanceMinus1ToPlus1) > 0.02f;
        _gameChatBalance.SetBalance(balanceMinus1ToPlus1);
        if (IsDemoMode) return;

        var sessions = _sessionController.GetActiveSessions();
        var plan = _gameChatBalance.ComputePlan(sessions.Select(s => (s.AppId, s.Volume01)).ToList());
        foreach (var item in plan)
            _sessionController.SetAppVolume(item.AppId, item.TargetVolume01);
    }

    public LinkQualitySnapshot GetLinkQualitySnapshot() =>
        _linkQuality.Inspect(_audioService.ActiveEndpointId, _audioService.ActiveEndpointName, _micPipeline.GetSnapshot(), _state.IsConnected);

    public PreCallCheckReport GetPreCallCheckReport() =>
        _preCallCheck.Inspect(_audioService, GetCurrentMicRouteDecision(), _micPipeline.GetSnapshot(), GetLinkQualitySnapshot(), _state.IsConnected);

    public Task<(bool Ok, string Message)> RunInMemoryVoiceTestAsync(bool applyDsp, CancellationToken ct = default)
    {
        var pair = GetActivePairSettings();
        return _preCallCheck.RunInMemoryVoiceCheckAsync(pair.ExternalMicDeviceId, _audioService.ActiveEndpointId, _micPipeline, applyDsp, ct);
    }

    public SelfDiagnosticReport RunSelfDiagnostics() =>
        _selfDiagnostics.RunChecks(_state, GetServiceDiagnostics(), GetLinkQualitySnapshot(), GetCurrentMicRouteDecision(), _micPipeline.GetSnapshot());

    public BatteryForecastResult GetBatteryForecast()
    {
        var caps = GetHardwareCapabilities();
        int pct = _state.Battery.LowestActivePercent(caps.IsOverEarSingleBattery) ?? 0;
        var mode = _state.EffectiveListeningMode ?? ListeningMode.Off;
        return _batteryForecast.Estimate(pct, mode);
    }

    public string ExportSanitizedConfigJson() =>
        ConfigPortabilityService.ExportSanitizedJson(_settings, _eqLibrary.All);

    public bool TryImportSanitizedConfigJson(string json, out string? error)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(_state.BluetoothAddress))
            map["AirPods Pair #1"] = _state.BluetoothAddress;

        if (!ConfigPortabilityService.TryApplyImport(json, _settings, map, out _, out var importedPresets, out error))
            return false;

        foreach (var p in importedPresets)
            _eqLibrary.SavePreset(p.Name, p.ToSettings(), p.ModelScope, p.Id);
        _settings.EqPresets = _eqLibrary.All.ToList();
        SaveSettings();
        return true;
    }

    public DeviceCapabilities GetHardwareCapabilities() =>
        DeviceCapabilitiesService.ResolveHardwareCapabilities(_state.HardwareModel, _state.ResolvedModel);

    public CustomEqSupportStatus GetCustomEqSupportStatus() =>
        DeviceCapabilitiesService.EvaluateCustomEqSupport(
            _state.HardwareModel != AirPodsModel.Unknown ? _state.HardwareModel : _state.ResolvedModel,
            _state.FirmwareVersion,
            _state.HasReceivedHardwareCustomEq,
            _state.IsAdvancedControlAvailable,
            IsDemoMode);

    // ---- W19: Existing Hearing Aid & Media Assist (manual toggle only, never automated) ----

    public async Task<bool> SetHearingAidEnabledAsync(bool enabled)
    {
        if (IsDemoMode || !_state.IsAdvancedControlAvailable || _state.HearingAidEnrolled != true)
            return false;
        bool ok = await _aapClient.SendHearingAidAsync(enabled).ConfigureAwait(false);
        if (ok) UpdateState(_state with { HearingAidEnabled = enabled });
        return ok;
    }

    public async Task<bool> SetMediaAssistFlagsAsync(bool callsEnabled, bool mediaEnabled)
    {
        if (IsDemoMode || !_state.IsAdvancedControlAvailable || _lastMediaAssistRecord is null || _state.MediaAssistEnrolled != true)
            return false;
        bool ok = await _aapClient.SendMediaAssistAsync(_lastMediaAssistRecord, callsEnabled, mediaEnabled).ConfigureAwait(false);
        if (ok)
        {
            _lastMediaAssistRecord = AacpPacketBuilder.BuildSetMediaAssist(_lastMediaAssistRecord, callsEnabled, mediaEnabled);
            UpdateState(_state with { MediaAssistCallsEnabled = callsEnabled, MediaAssistMediaEnabled = mediaEnabled });
        }
        return ok;
    }

    // ---- W20: AirPods Pro 3 Opt-In Heart Rate Session (volatile RAM only) ----

    public async Task<bool> StartHeartRateSessionAsync()
    {
        var caps = GetHardwareCapabilities();
        if (IsDemoMode || !_state.IsConnected || !_state.IsAdvancedControlAvailable || !caps.SupportsHeartRate)
            return false;

        _heartRateSeq = (byte)((_heartRateSeq + 1) & 0x7F);
        UpdateState(_state with { HeartRateSessionActive = true, HeartRateBpm = null, HeartRateConfidence = null, HeartRateUpdatedAtUtc = null });
        bool ok = await _aapClient.StartHeartRateSessionAsync(_heartRateSeq).ConfigureAwait(false);
        if (!ok)
            UpdateState(_state with { HeartRateSessionActive = false });
        return ok;
    }

    public async Task StopHeartRateSessionAsync()
    {
        UpdateState(_state with
        {
            HeartRateSessionActive = false,
            HeartRateBpm = null,
            HeartRateConfidence = null,
            HeartRateUpdatedAtUtc = null
        });
        if (!IsDemoMode && _state.IsAdvancedControlAvailable)
            await _aapClient.StopHeartRateSessionAsync().ConfigureAwait(false);
    }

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

        var hwModel = AirPodsModelResolver.ResolveHardwareOnly(
            _state.VendorId, _state.ProductId, _lastAapModel ?? _lastBleModel, _state.FriendlyName);

        UpdateState(_state with
        {
            ResolvedModel = resolvedModel,
            HardwareModel = hwModel,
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
        ApplyActivePairOptions(
            string.IsNullOrWhiteSpace(_state.BluetoothAddress)
                ? _settings.LastConnectedDeviceAddress
                : _state.BluetoothAddress);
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
        _automationTimer.Dispose();
        _sessionController.RestoreTargetedConversationDucks();
        _ipcServer?.Dispose();
        _lowLatency.Dispose();
        _deviceMixer.Dispose();
        _micPipeline.Dispose();
        _conversationDucker.Dispose();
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
