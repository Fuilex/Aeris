using System.Runtime.InteropServices.WindowsRuntime;
using Aeris.Core.Protocol;
using Windows.Devices.Bluetooth.Advertisement;

namespace Aeris.Windows.Services;

public sealed record BleContinuityEvent(
    ulong SenderBleAddress,
    short Rssi,
    ContinuityAdvertisementData Data,
    DateTimeOffset ReceivedAt);

/// <summary>
/// Passive WinRT BluetoothLEAdvertisementWatcher listening strictly for Apple Continuity
/// Proximity Pairing frames (Company ID 0x004C, Type 0x07). Minimal CPU overhead, zero admin.
/// </summary>
public sealed class AirPodsDiscoveryService : IDisposable
{
    private BluetoothLEAdvertisementWatcher? _watcher;
    private readonly object _gate = new();
    private DateTimeOffset _lastEmitted = DateTimeOffset.MinValue;
    private short _bestRssi = short.MinValue;
    private byte _lastStatusByte;
    private bool _disposed;

    public event EventHandler<BleContinuityEvent>? ContinuityAdvertisementReceived;

    public bool IsRunning => _watcher?.Status == BluetoothLEAdvertisementWatcherStatus.Started;

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _watcher is not null) return;

            try
            {
                var watcher = new BluetoothLEAdvertisementWatcher
                {
                    ScanningMode = BluetoothLEScanningMode.Passive
                };

                var filterData = new BluetoothLEManufacturerData
                {
                    CompanyId = AppleContinuityParser.AppleCompanyId
                };
                watcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(filterData);

                watcher.Received += OnAdvertisementReceived;
                watcher.Start();
                _watcher = watcher;
            }
            catch
            {
                // Bluetooth radio may be absent or disabled; service remains inert cleanly
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_watcher is null) return;
            try
            {
                _watcher.Received -= OnAdvertisementReceived;
                if (_watcher.Status is BluetoothLEAdvertisementWatcherStatus.Started or BluetoothLEAdvertisementWatcherStatus.Created)
                    _watcher.Stop();
            }
            catch
            {
                // Ignore shutdown races
            }
            _watcher = null;
        }
    }

    private void OnAdvertisementReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        // Filter weak distant neighbors (e.g., another room) unless close enough to be the user's AirPods
        if (args.RawSignalStrengthInDBm < -82)
            return;

        foreach (var mfg in args.Advertisement.ManufacturerData)
        {
            if (mfg.CompanyId != AppleContinuityParser.AppleCompanyId)
                continue;

            byte[] bytes = mfg.Data.ToArray();
            if (!AppleContinuityParser.TryParse(bytes, out var parsed) || parsed is null)
                continue;

            var now = DateTimeOffset.UtcNow;
            // Debounce identical spam frames: emit immediately if status changed or stronger RSSI or > 1.2s elapsed
            lock (_gate)
            {
                bool changed = parsed.RawStatusByte != _lastStatusByte;
                bool intervalOk = (now - _lastEmitted) >= TimeSpan.FromMilliseconds(1200);
                bool stronger = args.RawSignalStrengthInDBm >= _bestRssi - 8;

                if (!changed && !intervalOk)
                    continue;
                if (!stronger && (now - _lastEmitted) < TimeSpan.FromSeconds(4))
                    continue;

                _lastEmitted = now;
                _bestRssi = args.RawSignalStrengthInDBm;
                _lastStatusByte = parsed.RawStatusByte;
            }

            ContinuityAdvertisementReceived?.Invoke(this, new BleContinuityEvent(
                args.BluetoothAddress,
                args.RawSignalStrengthInDBm,
                parsed,
                now));
            break;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
