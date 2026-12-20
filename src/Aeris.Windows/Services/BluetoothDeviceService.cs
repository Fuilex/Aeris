using System.Diagnostics;
using Aeris.Windows.Interop;
using Windows.Devices.Bluetooth;
using Windows.Devices.Radios;

namespace Aeris.Windows.Services;

public sealed class BluetoothDeviceService : IDisposable
{
    private Radio? _bluetoothRadio;
    private bool _isBluetoothEnabled = true;
    private bool _disposed;

    public event EventHandler<bool>? BluetoothRadioStateChanged;

    public bool IsBluetoothEnabled => _isBluetoothEnabled;

    public async Task InitializeAsync()
    {
        await RefreshRadioStateAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Re-queries Windows Bluetooth radios. Crucial right after AerisService attaches the USB
    /// adapter via usbip-win2, because the old WinRT Radio instance disappears and a new one arrives.
    /// </summary>
    public async Task RefreshRadioStateAsync()
    {
        if (_disposed) return;
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bt is null)
                return;

            if (!ReferenceEquals(_bluetoothRadio, bt))
            {
                if (_bluetoothRadio is not null)
                {
                    try { _bluetoothRadio.StateChanged -= OnRadioStateChanged; } catch { }
                }
                _bluetoothRadio = bt;
                _bluetoothRadio.StateChanged += OnRadioStateChanged;
            }

            bool enabled = bt.State == RadioState.On;
            if (_isBluetoothEnabled != enabled)
            {
                _isBluetoothEnabled = enabled;
                BluetoothRadioStateChanged?.Invoke(this, enabled);
            }
        }
        catch
        {
            // Keep current state if WinRT Radio API is temporarily busy during USB re-enumeration
        }
    }

    private void OnRadioStateChanged(Radio sender, object args)
    {
        bool enabled = sender.State == RadioState.On;
        if (_isBluetoothEnabled != enabled)
        {
            _isBluetoothEnabled = enabled;
            BluetoothRadioStateChanged?.Invoke(this, enabled);
        }
    }

    public IReadOnlyList<BluetoothPnpDeviceInfo> GetPairedAppleDevices()
    {
        try
        {
            return CfgMgr32BluetoothReader.EnumerateAppleAudioDevices();
        }
        catch
        {
            return [];
        }
    }

    public async Task<bool> TryGetLiveConnectionStateAsync(string bluetoothAddressHex)
    {
        if (!TryParseMac(bluetoothAddressHex, out ulong addr))
            return false;

        try
        {
            using var device = await BluetoothDevice.FromBluetoothAddressAsync(addr);
            if (device is null) return false;
            return device.ConnectionStatus == BluetoothConnectionStatus.Connected;
        }
        catch
        {
            return false;
        }
    }

    public Task<bool> RequestReconnectAsync(Guid containerId, string? deviceName, AudioEndpointService audioService)
    {
        // Use Windows btha2dp.sys KSPROPERTY_ONESHOT_RECONNECT — the exact native mechanism Windows 11
        // Quick Settings uses to open full A2DP + AVRCP + HFP and pull AirPods from a nearby iPhone.
        // Never use AudioPlaybackConnection (that is A2DP Sink for playing phone audio through the PC)
        // and never use GetRfcommServicesAsync(Uncached) (opens a bare SDP ACL that AirPods drop after 3 s with 0x13).
        return Task.Run(() => audioService.TriggerBluetoothReconnect(containerId, deviceName));
    }

    public Task<bool> RequestDisconnectAsync(Guid containerId, string? deviceName, AudioEndpointService audioService)
    {
        return Task.Run(() => audioService.TriggerBluetoothDisconnect(containerId, deviceName));
    }

    public static void OpenWindowsBluetoothSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:bluetooth")
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch error
        }
    }

    public static bool TryParseMac(string hex, out ulong address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string cleaned = hex.Replace(":", "").Replace("-", "").Trim();
        return ulong.TryParse(cleaned, System.Globalization.NumberStyles.HexNumber, null, out address);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_bluetoothRadio is not null)
        {
            _bluetoothRadio.StateChanged -= OnRadioStateChanged;
            _bluetoothRadio = null;
        }
    }
}
