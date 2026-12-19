// Aeris 2.0 — Original Bluetooth adapter metadata backup for safe rollback and recovery.
// Licensed under GNU GPL-3.0.

using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace Aeris.Service;

internal sealed record OriginalAdapterSnapshot(
    string InstanceId,
    string FriendlyName,
    string ServiceName,
    string DriverKey,
    string InfName,
    string InfSection,
    string DriverVersion,
    string ProviderName,
    string[] HardwareIds,
    bool IsCompositeFunction,
    DateTimeOffset CapturedAtUtc);

internal static class AdapterBackup
{
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Aeris");

    public static readonly string SnapshotPath = Path.Combine(DataDir, "original-adapter.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Ensures %ProgramData%\Aeris exists and is writable only by SYSTEM/Administrators while readable by users.</summary>
    public static void ProtectDataFolder()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var dirInfo = new DirectoryInfo(DataDir);
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            acl.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirInfo.SetAccessControl(acl);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Log.Warn("backup", $"could not harden {DataDir}: {ex.Message}");
        }
    }

    /// <summary>Captures the adapter's native driver details before WinUSB replaces it (never overwrites with WinUSB).</summary>
    public static OriginalAdapterSnapshot? SaveIfNative(string instanceId)
    {
        try
        {
            using RegistryKey? devKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
            if (devKey is null)
            {
                return null;
            }
            string service = devKey.GetValue("Service") as string ?? string.Empty;
            if (string.Equals(service, "WinUSB", StringComparison.OrdinalIgnoreCase))
            {
                return Load();
            }

            string friendly = devKey.GetValue("FriendlyName") as string
                ?? devKey.GetValue("DeviceDesc") as string
                ?? instanceId;
            if (friendly.Contains(';'))
            {
                friendly = friendly[(friendly.LastIndexOf(';') + 1)..];
            }
            string driverRel = devKey.GetValue("Driver") as string ?? string.Empty;
            string[] hwIds = devKey.GetValue("HardwareID") as string[] ?? [];

            string infName = string.Empty;
            string infSection = string.Empty;
            string driverVersion = string.Empty;
            string provider = string.Empty;

            if (!string.IsNullOrWhiteSpace(driverRel))
            {
                using RegistryKey? classKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverRel}");
                if (classKey is not null)
                {
                    infName = classKey.GetValue("InfPath") as string ?? string.Empty;
                    infSection = classKey.GetValue("InfSection") as string ?? string.Empty;
                    driverVersion = classKey.GetValue("DriverVersion") as string ?? string.Empty;
                    provider = classKey.GetValue("ProviderName") as string ?? string.Empty;
                }
            }

            var snapshot = new OriginalAdapterSnapshot(
                InstanceId: instanceId,
                FriendlyName: friendly,
                ServiceName: service,
                DriverKey: driverRel,
                InfName: infName,
                InfSection: infSection,
                DriverVersion: driverVersion,
                ProviderName: provider,
                HardwareIds: hwIds,
                IsCompositeFunction: RadioDriver.IsFunction(instanceId),
                CapturedAtUtc: DateTimeOffset.UtcNow);

            Directory.CreateDirectory(DataDir);
            File.WriteAllText(SnapshotPath, JsonSerializer.Serialize(snapshot, JsonOptions));
            Log.Info("backup", $"saved native adapter snapshot for {instanceId} ({friendly}, {infName} / {service})");
            return snapshot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("backup", $"failed to save adapter snapshot: {ex.Message}");
            return null;
        }
    }

    public static OriginalAdapterSnapshot? Load()
    {
        try
        {
            if (!File.Exists(SnapshotPath))
            {
                return null;
            }
            return JsonSerializer.Deserialize<OriginalAdapterSnapshot>(File.ReadAllText(SnapshotPath));
        }
        catch
        {
            return null;
        }
    }
}
