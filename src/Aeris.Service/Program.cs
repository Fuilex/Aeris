// Derived from WPods.Service (https://github.com/FPNDev/wpods v0.4.5) under GNU GPL-3.0.
// Adapted for Aeris 2.0.

using System.Diagnostics;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32;
using Aeris.Service;

return args.FirstOrDefault() switch
{
    "--install" => ServiceSetup.Install(start: !args.Contains("--no-start")),
    "--stop" => ServiceSetup.Stop(keepAdapter: true),
    "--uninstall" => ServiceSetup.Uninstall(),
    "--restore-native" => Engine.RestoreNative() ? 0 : 1,
    "--replug" => RadioDriver.Find(out _) is { } radio && RadioDriver.CyclePort(radio) ? 0 : 1,
    "--guard" => Guard(),
    "--status" => ServiceSetup.Status(),
    "--adapter-info" => ServiceSetup.AdapterInfo(),
    null => RunService(),
    _ => Usage(),
};

static int Guard()
{
    Log.Warn("guard", "the service keeps failing: giving the adapter back to Windows");
    Engine.GuardTripped = true;
    bool restored = Engine.RestoreNative();
    try
    {
        using var sc = new ServiceController(ServiceSetup.Name);
        sc.Start();
    }
    catch (InvalidOperationException e)
    {
        Log.Warn("guard", $"service not started: {e.Message}");
    }
    return restored ? 0 : 1;
}

static int RunService()
{
    ServiceBase.Run(new AerisBluetoothService());
    return 0;
}

static int Usage()
{
    Console.Error.WriteLine("usage: Aeris.Service.exe [--install [--no-start] | --stop | --uninstall | --restore-native | --replug | --guard | --status | --adapter-info]");
    return 2;
}

internal sealed class AerisBluetoothService : ServiceBase
{
    private Engine? _engine;

    public AerisBluetoothService()
    {
        ServiceName = ServiceSetup.Name;
        CanShutdown = true;
        CanStop = true;
        CanHandlePowerEvent = true;
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        Log.Info("service", $"power: {powerStatus}");
        switch (powerStatus)
        {
            case PowerBroadcastStatus.Suspend:
                _engine?.OnSuspend();
                break;
            case PowerBroadcastStatus.ResumeSuspend or PowerBroadcastStatus.ResumeAutomatic:
                _engine?.OnResume();
                break;
        }
        return true;
    }

    protected override void OnStart(string[] args)
    {
        Log.Info("service", $"start, version {typeof(AerisBluetoothService).Assembly.GetName().Version}");
        _engine = new Engine();
        _engine.Start();
    }

    protected override void OnStop()
    {
        Log.Info("service", "stop");
        RequestAdditionalTime(30000);
        _engine?.Stop(restoreNative: !Engine.KeepAdapterOnStop);
    }

    protected override void OnShutdown()
    {
        Log.Info("service", "shutdown");
        _engine?.Stop(restoreNative: false);
    }
}

internal static class ServiceSetup
{
    public const string Name = "AerisService";

    private static string Exe => Environment.ProcessPath!;

    public static int Install(bool start)
    {
        // Save a snapshot of the native adapter before any switch happens.
        if (RadioDriver.Find(out _) is { } found && !RadioDriver.IsOnWinUsb(found))
        {
            AdapterBackup.SaveIfNative(found);
        }

        string bin = $"\"{Exe}\"";
        bool exists = ServiceController.GetServices().Any(s => s.ServiceName == Name);
        int r = Sc(exists ? "config" : "create", Name, "binPath=", bin, "start=", "auto", "obj=", "LocalSystem", "DisplayName=", "Aeris Bluetooth Service");
        if (r != 0)
        {
            return r;
        }
        Sc("description", Name, "Runs the Bluetooth adapter for Aeris to enable native Apple AirPods control (ANC, Transparency, Adaptive Audio, Battery, Ear Detection).");
        // Restart after 1 s, then 5 s; the third failure within 10 minutes automatically restores the native Bluetooth driver (--guard).
        if (Sc("failure", Name, "reset=", "600", "actions=", "restart/1000/restart/5000/run/0", "command=", $"{bin} --guard") != 0
            || Sc("failureflag", Name, "1") != 0)
        {
            return 1;
        }
        Engine.GuardTripped = false;
        Engine.Uninstalling = false;
        Engine.WaitsForRestart = !start;
        UsbIpServer.SetShutdownTask(false);
        if (!start)
        {
            return 0;
        }
        try
        {
            using var sc = new ServiceController(Name);
            if (sc.Status != ServiceControllerStatus.Running)
            {
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            Console.Error.WriteLine($"start failed: {e.Message}");
            return 1;
        }
    }

    public static int Stop(bool keepAdapter)
    {
        try
        {
            using var sc = new ServiceController(Name);
            if (sc.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending))
            {
                Engine.KeepAdapterOnStop = keepAdapter;
                sc.Stop();
            }
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            return 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
        catch (System.ServiceProcess.TimeoutException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    public static int Uninstall()
    {
        Engine.Uninstalling = true;
        int stopped = Stop(keepAdapter: false);
        bool exists = ServiceController.GetServices().Any(s => s.ServiceName == Name);
        if (exists && Sc("delete", Name) != 0)
        {
            return 1;
        }
        if (stopped != 0)
        {
            return 1;
        }
        UsbIpServer.SetShutdownTask(true);
        if (!Engine.RestoreNative())
        {
            return 1;
        }
        Registry.LocalMachine.DeleteSubKeyTree(RadioDriver.StateKey, throwOnMissingSubKey: false);
        return 0;
    }

    public static int Status()
    {
        string service;
        try
        {
            using var sc = new ServiceController(Name);
            service = sc.Status.ToString();
        }
        catch (InvalidOperationException)
        {
            service = "not installed";
        }
        string? id = RadioDriver.StoredInstance ?? RadioDriver.Find(out _);
        Console.WriteLine($"service: {service}");
        Console.WriteLine($"usbip-win2: {(UsbIpServer.ClientInstalled ? "installed" : "missing")}");
        Console.WriteLine($"adapter: {id ?? "none"}{(id is not null && RadioDriver.IsPresent(id) ? RadioDriver.IsOnWinUsb(id) ? " (WinUSB)" : " (native driver)" : "")}");
        Console.WriteLine($"guard tripped: {Engine.GuardTripped}");
        Console.WriteLine($"waits for restart: {Engine.WaitsForRestart}");
        return 0;
    }

    public static int AdapterInfo()
    {
        string? id = RadioDriver.StoredInstance ?? RadioDriver.Find(out string reason);
        var info = new
        {
            AdapterInstanceId = id,
            Present = id is not null && RadioDriver.IsPresent(id),
            OnWinUsb = id is not null && RadioDriver.IsOnWinUsb(id),
            IsCompositeFunction = id is not null && RadioDriver.IsFunction(id),
            State = id is not null ? RadioDriver.DescribeState(id) : "none",
            UsbIpInstalled = UsbIpServer.ClientInstalled,
            GuardTripped = Engine.GuardTripped,
            WaitsForRestart = Engine.WaitsForRestart,
            OriginalBackup = AdapterBackup.Load()
        };
        Console.WriteLine(JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static int Sc(params string[] args)
    {
        var psi = new ProcessStartInfo("sc.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string a in args)
        {
            psi.ArgumentList.Add(a);
        }
        using Process p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        if (p.ExitCode != 0)
        {
            Console.Error.WriteLine($"sc {args[0]}: {output}");
        }
        return p.ExitCode;
    }
}
