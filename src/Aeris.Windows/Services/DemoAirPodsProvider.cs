using Aeris.Core.Models;
using Aeris.Core.Services;

namespace Aeris.Windows.Services;

/// <summary>
/// Provides realistic test states ONLY when Aeris is launched with explicit --demo flag.
/// Never instantiated or used in normal mode.
/// </summary>
public sealed class DemoAirPodsProvider
{
    public sealed record DemoPreset(string Key, string Label, AirPodsDeviceState State, float Volume);

    private int _presetIndex;
    private bool _isDisconnected;
    private bool _simulateDriverConnected = true;

    public IReadOnlyList<DemoPreset> Presets { get; } =
    [
        new("pro2", "AirPods Pro 2", new AirPodsDeviceState
        {
            BluetoothAddress = "DEMO00002024",
            FriendlyName = "AirPods Pro (Danila)",
            VendorId = 0x004C,
            ProductId = 0x2024,
            ResolvedModel = AirPodsModel.AirPodsPro2UsbC,
            DetectedColor = AirPodsColor.White,
            IsBluetoothEnabled = true,
            IsPaired = true,
            IsConnected = true,
            IsCaseLidOpen = true,
            Battery = new BatteryStatus
            {
                LeftPercent = 84,
                RightPercent = 91,
                CasePercent = 64,
                IsCaseCharging = true,
                LastKnownCasePercent = 64,
                LastKnownCaseUpdatedAt = DateTimeOffset.Now,
                PrecisionStep = 1,
                Source = BatteryDataSource.Aacp,
                UpdatedAt = DateTimeOffset.Now
            },
            ConfirmedListeningMode = ListeningMode.Transparency,
            EarStateLeft = EarDetectionState.InEar,
            EarStateRight = EarDetectionState.InEar,
            ConversationAwarenessEnabled = true,
            PersonalizedVolumeEnabled = false,
            AllowOffListeningMode = true,
            FirmwareVersion = "8A21",
            CustomEq = new CustomEqSettings(CustomEqMode.Custom, 68, 52, 62),
            HasReceivedHardwareCustomEq = true,
            DriverStatus = DriverIntegrationStatus.Connected,
            IsDemoData = true
        }, 0.62f),

        new("airpods4anc", "AirPods 4 ANC", new AirPodsDeviceState
        {
            BluetoothAddress = "DEMO0000201B",
            FriendlyName = "AirPods 4",
            VendorId = 0x004C,
            ProductId = 0x201B,
            ResolvedModel = AirPodsModel.AirPods4Anc,
            DetectedColor = AirPodsColor.White,
            IsBluetoothEnabled = true,
            IsPaired = true,
            IsConnected = true,
            Battery = new BatteryStatus
            {
                LeftPercent = 70,
                RightPercent = 70,
                CasePercent = null,
                LastKnownCasePercent = 50,
                LastKnownCaseUpdatedAt = DateTimeOffset.Now.AddMinutes(-18),
                PrecisionStep = 10,
                Source = BatteryDataSource.BleContinuity,
                UpdatedAt = DateTimeOffset.Now
            },
            ConfirmedListeningMode = ListeningMode.Adaptive,
            EarStateLeft = EarDetectionState.InEar,
            EarStateRight = EarDetectionState.InEar,
            ConversationAwarenessEnabled = false,
            PersonalizedVolumeEnabled = false,
            AllowOffListeningMode = true,
            DriverStatus = DriverIntegrationStatus.Connected,
            IsDemoData = true
        }, 0.48f),

        new("pro3", "AirPods Pro 3", new AirPodsDeviceState
        {
            BluetoothAddress = "DEMO00002027",
            FriendlyName = "AirPods Pro 3",
            VendorId = 0x004C,
            ProductId = 0x2027,
            ResolvedModel = AirPodsModel.AirPodsPro3,
            DetectedColor = AirPodsColor.White,
            IsBluetoothEnabled = true,
            IsPaired = true,
            IsConnected = true,
            Battery = new BatteryStatus
            {
                LeftPercent = 100,
                RightPercent = 96,
                CasePercent = 82,
                IsLeftCharging = false,
                IsRightCharging = false,
                LastKnownCasePercent = 82,
                LastKnownCaseUpdatedAt = DateTimeOffset.Now,
                PrecisionStep = 1,
                Source = BatteryDataSource.Aacp,
                UpdatedAt = DateTimeOffset.Now
            },
            ConfirmedListeningMode = ListeningMode.NoiseCancellation,
            EarStateLeft = EarDetectionState.InEar,
            EarStateRight = EarDetectionState.InEar,
            ConversationAwarenessEnabled = true,
            PersonalizedVolumeEnabled = true,
            AllowOffListeningMode = true,
            FirmwareVersion = "8A14",
            DriverStatus = DriverIntegrationStatus.Connected,
            IsDemoData = true
        }, 0.74f),

        new("max-midnight", "AirPods Max (Midnight)", new AirPodsDeviceState
        {
            BluetoothAddress = "DEMO0000201F",
            FriendlyName = "AirPods Max",
            VendorId = 0x004C,
            ProductId = 0x201F,
            ResolvedModel = AirPodsModel.AirPodsMaxUsbC,
            DetectedColor = AirPodsColor.Midnight,
            IsBluetoothEnabled = true,
            IsPaired = true,
            IsConnected = true,
            Battery = new BatteryStatus
            {
                SinglePercent = 76,
                IsSingleCharging = false,
                PrecisionStep = 1,
                Source = BatteryDataSource.Aacp,
                UpdatedAt = DateTimeOffset.Now
            },
            ConfirmedListeningMode = ListeningMode.NoiseCancellation,
            EarStateLeft = EarDetectionState.InEar,
            EarStateRight = EarDetectionState.InEar,
            AllowOffListeningMode = true,
            FirmwareVersion = "7E99",
            DriverStatus = DriverIntegrationStatus.Connected,
            IsDemoData = true
        }, 0.56f),

        new("max-blue", "AirPods Max (Sky Blue)", new AirPodsDeviceState
        {
            BluetoothAddress = "DEMO0000200A",
            FriendlyName = "AirPods Max",
            VendorId = 0x004C,
            ProductId = 0x200A,
            ResolvedModel = AirPodsModel.AirPodsMax,
            DetectedColor = AirPodsColor.SkyBlue,
            IsBluetoothEnabled = true,
            IsPaired = true,
            IsConnected = true,
            Battery = new BatteryStatus
            {
                SinglePercent = 18,
                IsSingleCharging = true,
                PrecisionStep = 1,
                Source = BatteryDataSource.Aacp,
                UpdatedAt = DateTimeOffset.Now
            },
            ConfirmedListeningMode = ListeningMode.Transparency,
            EarStateLeft = EarDetectionState.InEar,
            EarStateRight = EarDetectionState.InEar,
            AllowOffListeningMode = true,
            FirmwareVersion = "6A326",
            DriverStatus = DriverIntegrationStatus.Connected,
            IsDemoData = true
        }, 0.42f),

        new("airpods2", "AirPods 2", new AirPodsDeviceState
        {
            BluetoothAddress = "DEMO0000200F",
            FriendlyName = "AirPods",
            VendorId = 0x004C,
            ProductId = 0x200F,
            ResolvedModel = AirPodsModel.AirPods2,
            DetectedColor = AirPodsColor.White,
            IsBluetoothEnabled = true,
            IsPaired = true,
            IsConnected = true,
            Battery = new BatteryStatus
            {
                LeftPercent = 60,
                RightPercent = 50,
                CasePercent = 90,
                LastKnownCasePercent = 90,
                LastKnownCaseUpdatedAt = DateTimeOffset.Now,
                PrecisionStep = 10,
                Source = BatteryDataSource.BleContinuity,
                UpdatedAt = DateTimeOffset.Now
            },
            EarStateLeft = EarDetectionState.InEar,
            EarStateRight = EarDetectionState.InEar,
            DriverStatus = DriverIntegrationStatus.NotInstalled,
            IsDemoData = true
        }, 0.50f),
    ];

    public int CurrentIndex => _presetIndex;
    public bool IsDisconnected => _isDisconnected;
    public bool SimulateDriverConnected => _simulateDriverConnected;

    public DemoPreset CurrentPreset => Presets[_presetIndex];

    public AirPodsDeviceState BuildCurrentState()
    {
        var baseState = Presets[_presetIndex].State;
        return baseState with
        {
            IsConnected = !_isDisconnected,
            DriverStatus = _simulateDriverConnected ? DriverIntegrationStatus.Connected : DriverIntegrationStatus.NotInstalled
        };
    }

    public void SelectPreset(int index)
    {
        if (index >= 0 && index < Presets.Count)
            _presetIndex = index;
    }

    public void ToggleDisconnected() => _isDisconnected = !_isDisconnected;

    public void ToggleDriverSimulation() => _simulateDriverConnected = !_simulateDriverConnected;
}

public sealed class DemoListeningModeTransport(NoiseControlCoordinator coordinator, Func<bool> isConnected)
    : IListeningModeTransport
{
    public bool IsConnected => isConnected();

    public async Task<bool> SendListeningModeAsync(ListeningMode mode, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(170, cancellationToken).ConfigureAwait(false);
            if (!IsConnected || cancellationToken.IsCancellationRequested)
                return false;
            coordinator.ApplyDeviceConfirmation(mode);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
