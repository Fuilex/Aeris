using System.Diagnostics;
using System.Runtime.InteropServices;
using Aeris.Core.Models;
using Aeris.Windows.Interop;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Media.Audio;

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
        try
        {
            var radios = await Radio.GetRadiosAsync();
            _bluetoothRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (_bluetoothRadio is not null)
            {
                _isBluetoothEnabled = _bluetoothRadio.State == RadioState.On;
                _bluetoothRadio.StateChanged += OnRadioStateChanged;
            }
        }
        catch
        {
            // Keep optimistic default if WinRT Radio API unavailable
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

    public async Task<bool> RequestReconnectAsync(string bluetoothAddressHex)
    {
        if (!TryParseMac(bluetoothAddressHex, out ulong addr))
            return false;

        string macClean = bluetoothAddressHex.Replace(":", "").Replace("-", "").Trim().ToUpperInvariant();

        // 1. Official Windows 10/11 AudioPlaybackConnection API (connects A2DP audio sink cleanly)
        try
        {
            var audioDevices = await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector());
            var match = audioDevices.FirstOrDefault(d =>
                d.Id.Replace(":", "").Replace("-", "").Contains(macClean, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                using var conn = AudioPlaybackConnection.TryCreateFromId(match.Id);
                if (conn is not null)
                {
                    conn.Start();
                    var res = await conn.OpenAsync();
                    if (res.Status == AudioPlaybackConnectionOpenResultStatus.Success)
                        return true;
                }
            }
        }
        catch
        {
            // Fall through to BluetoothDevice RFCOMM page fallback
        }

        // 2. Fallback: request uncached RFCOMM services to trigger Classic Bluetooth page
        try
        {
            using var device = await BluetoothDevice.FromBluetoothAddressAsync(addr);
            if (device is not null)
            {
                if (device.ConnectionStatus == BluetoothConnectionStatus.Connected)
                    return true;

                _ = await device.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
                if (device.ConnectionStatus == BluetoothConnectionStatus.Connected)
                    return true;
            }
        }
        catch
        {
            // Fall through to Bluetooth Settings fallback if OS declines programmatic paging
        }

        return false;
    }

    public async Task<bool> RequestDisconnectAsync(string bluetoothAddressHex)
    {
        if (!TryParseMac(bluetoothAddressHex, out ulong addr))
            return false;

        try
        {
            // Toggle A2DP sink & HFP services off/disabled transiently isn't ideal; use BluetoothSetServiceState isn't reversible without re-enabling.
            // Cleanest non-destructive Windows action if driver absent: return false so UI can offer Bluetooth Settings.
            await Task.CompletedTask;
            return false;
        }
        catch
        {
            return false;
        }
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
