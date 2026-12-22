using Aeris.Core.Models;
using Aeris.Core.Services;
using Aeris.Windows.Services;

// Read-only hardware & service diagnostic probe.
// Never opens a second exclusive AAP pipe over a running Aeris instance and never modifies adapter drivers.
bool verbose = args.Any(a => string.Equals(a, "--verbose", StringComparison.OrdinalIgnoreCase));

Console.WriteLine("=== Aeris Read-Only Hardware & Service Probe ===");

var bt = new BluetoothDeviceService();
await bt.InitializeAsync();
Console.WriteLine($"Bluetooth Radio Enabled : {bt.IsBluetoothEnabled}");

using var monitor = new AerisServiceMonitor();
var svcDiag = monitor.GetDiagnostics(false, string.Empty);

var scmStatus = AerisServicePipes.QueryOfflineServiceStatus();
bool aapPipePresent = AerisServicePipes.IsPipeAvailable(AerisServicePipes.AapPipe);
bool svcPipePresent = AerisServicePipes.IsPipeAvailable(AerisServicePipes.ServicePipe);
var effectiveStatus = svcPipePresent ? AerisServiceStatus.Running : scmStatus;

Console.WriteLine($"AerisService Status     : {effectiveStatus} (SCM={scmStatus})");
Console.WriteLine($"usbip-win2 Installed    : {svcDiag.IsUsbIpInstalled}");
Console.WriteLine($"Service Pipe Present    : {svcPipePresent}");
Console.WriteLine($"AAP Pipe Present        : {aapPipePresent} (probe does not open exclusive AAP channel)");
Console.WriteLine($"Bluetooth Adapter       : {(string.IsNullOrWhiteSpace(svcDiag.AdapterFriendlyName) ? "unknown" : svcDiag.AdapterFriendlyName)}");
Console.WriteLine($"Original Driver INF     : {(string.IsNullOrWhiteSpace(svcDiag.OriginalDriverInf) ? "n/a" : svcDiag.OriginalDriverInf)}");

using var audio = new AudioEndpointService();
audio.Initialize();
Console.WriteLine($"Active Voice Capture    : {audio.HasActiveVoiceCaptureSession()}");

var devices = bt.GetPairedAppleDevices();
Console.WriteLine($"Paired Apple BT Audio   : {devices.Count}");

foreach (var d in devices)
{
    var (model, _) = AirPodsModelResolver.Resolve(d.BluetoothAddress, d.VendorId, d.ProductId, null, d.FriendlyName);
    var caps = DeviceCapabilitiesService.GetCapabilities(model);
    bool hasAudio = audio.TryGetActiveEndpointName(d.ContainerId, d.FriendlyName, out string? epName);
    bool isDefaultOut = audio.IsDefaultConsoleRenderEndpoint(d.ContainerId, d.FriendlyName);

    string addrDisplay = verbose ? d.BluetoothAddress : RedactAddress(d.BluetoothAddress);
    Console.WriteLine($"  - Name        : {d.FriendlyName}");
    Console.WriteLine($"    Address     : {addrDisplay}");
    Console.WriteLine($"    VID / PID   : 0x{d.VendorId ?? 0:X4} / 0x{d.ProductId ?? 0:X4} -> Model: {model}");
    Console.WriteLine($"    PnP Link    : {(d.IsConnected ? "Connected" : "Disconnected")}");
    Console.WriteLine($"    Audio Output: {(hasAudio ? epName : "none")} (Default Console: {isDefaultOut})");
    Console.WriteLine($"    HFP Battery : {(d.BatteryPercent.HasValue ? $"{d.BatteryPercent}%" : "unavailable")}");
    Console.WriteLine($"    Capabilities: ANC={caps.SupportsNoiseCancellation}, Adaptive={caps.SupportsAdaptive}, ConvAwareness={caps.SupportsConversationAwareness}, CustomEQ={caps.SupportsCustomEq}");
}

static string RedactAddress(string? addr)
{
    if (string.IsNullOrWhiteSpace(addr) || addr.Length < 4) return "****";
    return $"**:**:**:**:{addr[^4..]}";
}
