using System.Runtime.InteropServices;

namespace Aeris.Windows.Services;

public readonly record struct SystemPowerSnapshot(
    bool IsOnBattery,
    bool IsEnergySaverActive,
    byte BatteryPercent);

/// <summary>
/// Queries Windows AC/Battery &amp; Energy Saver state so Aeris can optionally pause keep-alive
/// and heavy background processing on laptops running on battery outside active calls (A26).
/// </summary>
public static partial class PowerLifecycleMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;        // 0 = Offline (Battery), 1 = Online (AC), 255 = Unknown
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;    // 1 = Battery Saver ON
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    public static SystemPowerSnapshot Query()
    {
        try
        {
            if (GetSystemPowerStatus(out var s))
            {
                bool onBattery = s.ACLineStatus == 0;
                bool saver = (s.SystemStatusFlag & 1) != 0;
                byte pct = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : (byte)100;
                return new SystemPowerSnapshot(onBattery, saver, pct);
            }
        }
        catch
        {
            // Ignore on unsupported hosts
        }
        return new SystemPowerSnapshot(false, false, 100);
    }
}
