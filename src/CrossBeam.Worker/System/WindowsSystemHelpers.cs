using System.Diagnostics;

namespace CrossBeam.Worker.SystemIntegration;

/// <summary>Windows Task Scheduler auto-start &amp; 1-click firewall rule helpers.</summary>
public static class WindowsSystemHelpers
{
    private const string TaskName = @"\CrossBeam\CrossBeamWorker";
    private const string FirewallRuleName = "CrossBeam LAN Portal";

    public static bool SetStartupTask(bool enabled, string workerExePath)
    {
        try
        {
            var args = enabled
                ? $"/Create /TN \"{TaskName}\" /TR \"\\\"{workerExePath}\\\"\" /SC ONLOGON /RL LIMITED /F"
                : $"/Delete /TN \"{TaskName}\" /F";

            using var proc = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
            proc?.WaitForExit(4000);
            return proc?.ExitCode == 0 || !enabled;
        }
        catch
        {
            return false;
        }
    }

    public static bool EnsureFirewallRuleElevated(int port)
    {
        try
        {
            var cmd = $"netsh advfirewall firewall delete rule name=\"{FirewallRuleName}\" & netsh advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow protocol=TCP localport={port} profile=any";
            using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {cmd}")
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            proc?.WaitForExit(15000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
