using Aeris.Core.Services;
using Aeris.Windows.Interop;
using Aeris.Windows.Services;

// Quick live hardware probe (no mocking, no demo data)
Console.WriteLine("=== Aeris Real Hardware Check ===");
var bt = new BluetoothDeviceService();
await bt.InitializeAsync();
Console.WriteLine($"Bluetooth Radio Enabled: {bt.IsBluetoothEnabled}");

var devices = bt.GetPairedAppleDevices();
Console.WriteLine($"Paired Apple Bluetooth Audio Devices Found: {devices.Count}");
using var audio = new AudioEndpointService();
audio.Initialize();
using var aap = new MagicAapProtocolAdapter();
var driverDiag = DriverManagerService.GetDiagnostics(aap);
Console.WriteLine($"Tier 2 MagicAAP L2CAP Driver Installed: {driverDiag.IsDriverInstalled}");
Console.WriteLine($"UEFI Secure Boot Enabled: {driverDiag.IsSecureBootEnabled}");
Console.WriteLine($"Windows Test Signing Mode Enabled: {driverDiag.IsTestSigningEnabled}");
Console.WriteLine($"Local Driver INF Detected: {driverDiag.DetectedLocalInfPath ?? "none"}");

foreach (var d in devices)
{
    var (model, _) = AirPodsModelResolver.Resolve(d.BluetoothAddress, d.VendorId, d.ProductId, null, d.FriendlyName);
    bool hasAudio = audio.TryGetActiveEndpointName(d.ContainerId, out string? epName);
    Console.WriteLine($"  - Name: {d.FriendlyName}");
    Console.WriteLine($"    Address: {d.BluetoothAddress}");
    Console.WriteLine($"    ContainerId: {d.ContainerId}");
    Console.WriteLine($"    VID: 0x{d.VendorId:X4} | PID: 0x{d.ProductId:X4} -> Model: {model}");
    Console.WriteLine($"    PnP IsConnected: {d.IsConnected} | Active Core Audio Endpoint: {(hasAudio ? epName : "none")}");
    Console.WriteLine($"    HFP Battery: {(d.BatteryPercent.HasValue ? d.BatteryPercent + "%" : "unavailable")}");
}
