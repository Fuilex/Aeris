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
    private readonly SemaphoreSlim _aapConnectGate = new(1, 1);

    private AirPodsDeviceState _state = new();
    private VolumeState _volumeState = new(0f, false, false, null);
    private AppSettings _settings;
    private AirPodsModel? _lastBleModel;
    private AirPodsColor? _lastBleColor;
    private AirPodsModel? _lastAapModel;
    private bool _wasConnected;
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

        _audioService.Initialize();
        await _bluetoothService.InitializeAsync().ConfigureAwait(false);
        _serviceMonitor.Start();
        _aapClient.UpdateServiceAvailability(_serviceMonitor.Status);

        if (_bluetoothService.IsBluetoothEnabled)
            _bleDiscovery.Start();

        await RefreshRealDevicesAsync().ConfigureAwait(false);
        _connectionWatchTimer?.Change(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4));
    }

    public async Task RefreshRealDevicesAsync()
    {
        if (IsDemoMode || _disposed) return;

        var paired = _bluetoothService.GetPairedAppleDevices();
        bool btEnabled = _bluetoothService.IsBluetoothEnabled;

        if (paired.Count == 0)
        {
            var lastModel = _settings.LastConnectedModel ?? AirPodsModel.AirPodsPro2UsbC;
            var lastColor = _settings.LastConnectedColor ?? AirPodsColor.White;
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
            _audioService.SetTargetDeviceContainer(Guid.Empty);
            return;
        }

        var primary = paired.FirstOrDefault(d => _audioService.TryGetActiveEndpointName(d.ContainerId, d.FriendlyName, out _))
            ?? paired.FirstOrDefault(d => string.Equals(d.BluetoothAddress, _settings.LastConnectedDeviceAddress, StringComparison.OrdinalIgnoreCase))
            ?? paired.FirstOrDefault(d => d.IsConnected)
            ?? paired[0];

        // Authoritative zero-paging live connection check:
        // NEVER call BluetoothDevice.FromBluetoothAddressAsync() inside the polling loop —
        // on Windows 11 it pages the AirPods over Classic Bluetooth every poll, stealing the ACL
        // link from iPhone for ~3 s and causing disconnects/empty UI.
        // An AirPods headset is actively connected to Windows iff its Core Audio render endpoint
        // is DEVICE_STATE_ACTIVE or our live AAP L2CAP session is open.
        bool hasAudioEndpoint = _audioService.TryGetActiveEndpointName(primary.ContainerId, primary.FriendlyName, out _);
        bool isConnected = btEnabled && (hasAudioEndpoint || _aapClient.IsConnected);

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
            _batteryAggregator.ApplyWindowsHfpFallback(primary.BatteryPercent.Value, caps.IsOverEarSingleBattery, DateTimeOffset.UtcNow);
        }

        if (isConnected)
        {
            _audioService.SetTargetDeviceContainer(primary.ContainerId);
            if (!_wasConnected)
            {
                _settings.LastConnectedDeviceAddress = primary.BluetoothAddress;
                _settings.LastConnectedDeviceName = primary.FriendlyName;
                _settings.LastConnectedModel = resolvedModel;
                _settings.LastConnectedColor = resolvedColor;
                SaveSettings();
            }

            if (_serviceMonitor.Status == AerisServiceStatus.Running && !_aapClient.IsConnected)
            {
                _ = EnsureAapConnectedAsync(primary.BluetoothAddress, forceImmediate: !_wasConnected);
            }
        }
        else if (_wasConnected)
        {
            _audioService.SetTargetDeviceContainer(Guid.Empty);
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

        UpdateState(nextState);

        if (isConnected && !_wasConnected)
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

    private async Task EnsureAapConnectedAsync(string bluetoothAddress, bool forceImmediate = false)
    {
        if (IsDemoMode || _disposed || string.IsNullOrWhiteSpace(bluetoothAddress))
            return;

        if (!forceImmediate && DateTimeOffset.UtcNow - _lastAapAttemptUtc < TimeSpan.FromSeconds(5))
            return;

        if (!await _aapConnectGate.WaitAsync(0).ConfigureAwait(false))
            return;

        try
        {
            if (_aapClient.IsConnected || _serviceMonitor.Status != AerisServiceStatus.Running)
                return;

            _lastAapAttemptUtc = DateTimeOffset.UtcNow;
            await _aapClient.ConnectAsync(bluetoothAddress, _settings.AllowOffModeInBar).ConfigureAwait(false);
        }
        finally
        {
            _aapConnectGate.Release();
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

        if (e.Status == AerisServiceStatus.Running && _state.IsConnected && !string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            _ = EnsureAapConnectedAsync(_state.BluetoothAddress, forceImmediate: true);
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
            caps.IsOverEarSingleBattery, e.ReceivedAt);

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

        // Detect AirPods actively worn in-ear while connected to another device (e.g., iPhone)
        // and offer a non-intrusive right-side banner to switch them to this PC.
        bool wornNearPc = (d.IsLeftInEar || d.IsRightInEar) && e.Rssi >= -82;
        if (_settings.NotifyOnOtherDevice &&
            nextBleState.IsPaired &&
            nextBleState.IsBluetoothEnabled &&
            !nextBleState.IsConnected &&
            wornNearPc &&
            DateTimeOffset.UtcNow >= _otherDeviceToastSnoozeUntilUtc)
        {
            _otherDeviceToastSnoozeUntilUtc = DateTimeOffset.UtcNow.AddMinutes(5);
            ConnectedToOtherDeviceDetected?.Invoke(this, nextBleState);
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
                bool? firstPodIsLeft = null;
                foreach (var entry in batRep.Entries)
                {
                    int? pct = entry.Percent >= 0 ? entry.Percent : null;
                    bool chg = AacpPacketParser.IsChargingStatus(entry.ChargingState);
                    switch (entry.ComponentType)
                    {
                        case AacpPacketParser.ComponentSingle: single = pct; sChg = chg; break;
                        case AacpPacketParser.ComponentLeft:
                            left = pct; lChg = chg;
                            firstPodIsLeft ??= true;
                            break;
                        case AacpPacketParser.ComponentRight:
                            right = pct; rChg = chg;
                            firstPodIsLeft ??= false;
                            break;
                        case AacpPacketParser.ComponentCase: casePct = pct; cChg = chg; break;
                    }
                }
                var updated = _batteryAggregator.ApplyAacpReading(left, right, casePct, single, lChg, rChg, cChg, sChg, DateTimeOffset.UtcNow);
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

        if (_state.IsConnected) return true;
        if (string.IsNullOrWhiteSpace(_state.BluetoothAddress))
        {
            BluetoothDeviceService.OpenWindowsBluetoothSettings();
            return false;
        }

        bool ok = await _bluetoothService.RequestReconnectAsync(_state.BluetoothAddress).ConfigureAwait(false);
        await Task.Delay(700).ConfigureAwait(false);
        await RefreshRealDevicesAsync().ConfigureAwait(false);
        if (!ok && !_state.IsConnected)
        {
            BluetoothDeviceService.OpenWindowsBluetoothSettings();
        }
        return _state.IsConnected;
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

        bool ok = await _bluetoothService.RequestReconnectAsync(_state.BluetoothAddress).ConfigureAwait(false);
        if (!ok)
        {
            BluetoothDeviceService.OpenWindowsBluetoothSettings();
        }
        else
        {
            await RefreshRealDevicesAsync().ConfigureAwait(false);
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
        if (_serviceMonitor.Status != AerisServiceStatus.Running || string.IsNullOrWhiteSpace(_state.BluetoothAddress))
            return false;

        await EnsureAapConnectedAsync(_state.BluetoothAddress, forceImmediate: true).ConfigureAwait(false);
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
    }
}
