using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.Core.Qr;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CrossBeam.UI.Services;

public sealed class WorkerClient
{
    public static WorkerClient Instance { get; } = new();

    public WorkerStateSnapshot LatestState { get; private set; } = new();
    public bool WorkerOnline { get; private set; }

    public event Action<WorkerStateSnapshot, bool>? StateUpdated;

    public async Task<bool> RefreshAsync(bool autoStartIfMissing = false)
    {
        var resp = await TrySendAsync(WorkerIpcRequest.Create(IpcCommand.GetState)).ConfigureAwait(false);
        if (resp is null && autoStartIfMissing)
        {
            TryStartWorkerProcess();
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(250).ConfigureAwait(false);
                resp = await TrySendAsync(WorkerIpcRequest.Create(IpcCommand.GetState)).ConfigureAwait(false);
                if (resp is not null) break;
            }
        }

        if (resp is { Success: true })
        {
            var snap = resp.ReadData<WorkerStateSnapshot>();
            if (snap is not null)
            {
                LatestState = snap;
                WorkerOnline = true;
                StateUpdated?.Invoke(LatestState, true);
                return true;
            }
        }

        WorkerOnline = false;
        StateUpdated?.Invoke(LatestState, false);
        return false;
    }

    public async Task<bool> SendCommandAsync<T>(IpcCommand command, T payload)
    {
        var resp = await TrySendAsync(WorkerIpcRequest.Create(command, payload)).ConfigureAwait(false);
        if (resp is { Success: true })
        {
            var snap = resp.ReadData<WorkerStateSnapshot>();
            if (snap is not null)
            {
                LatestState = snap;
                WorkerOnline = true;
                StateUpdated?.Invoke(LatestState, true);
            }
            return true;
        }
        return false;
    }

    public async Task<bool> SendCommandAsync(IpcCommand command)
    {
        var resp = await TrySendAsync(WorkerIpcRequest.Create(command)).ConfigureAwait(false);
        if (resp is { Success: true })
        {
            if (command == IpcCommand.ShutdownWorker)
            {
                WorkerOnline = false;
                LatestState.IsRunning = false;
                StateUpdated?.Invoke(LatestState, false);
                return true;
            }

            var snap = resp.ReadData<WorkerStateSnapshot>();
            if (snap is not null)
            {
                LatestState = snap;
                WorkerOnline = true;
                StateUpdated?.Invoke(LatestState, true);
            }
            return true;
        }
        return false;
    }

    public async Task<bool> StartWorkerAsync()
    {
        TryStartWorkerProcess();
        for (int i = 0; i < 15; i++)
        {
            await Task.Delay(250).ConfigureAwait(false);
            if (await RefreshAsync().ConfigureAwait(false))
                return true;
        }
        return false;
    }

    public static Task<bool> IsFirewallAllowedAsync(int port) => Task.Run(() =>
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("netsh", "advfirewall firewall show rule name=\"CrossBeam LAN Portal\"")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null) return false;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return false;

            bool isEnabled = false;
            bool isAllow = false;
            bool hasPort = false;
            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("Enabled:", StringComparison.OrdinalIgnoreCase) &&
                    line.EndsWith("Yes", StringComparison.OrdinalIgnoreCase))
                {
                    isEnabled = true;
                }
                else if (line.StartsWith("Action:", StringComparison.OrdinalIgnoreCase) &&
                         line.EndsWith("Allow", StringComparison.OrdinalIgnoreCase))
                {
                    isAllow = true;
                }
                else if (line.StartsWith("LocalPort:", StringComparison.OrdinalIgnoreCase) &&
                         (line.Contains(port.ToString(), StringComparison.Ordinal) ||
                          line.EndsWith("Any", StringComparison.OrdinalIgnoreCase)))
                {
                    hasPort = true;
                }
            }
            return isEnabled && isAllow && hasPort;
        }
        catch
        {
            return false;
        }
    });

    public static bool EnsureFirewallRuleElevated(int port)
    {
        try
        {
            var ps = $"Get-NetConnectionProfile -ErrorAction SilentlyContinue | Where-Object {{ $_.NetworkCategory -eq 'Public' }} | Set-NetConnectionProfile -NetworkCategory Private -ErrorAction SilentlyContinue; " +
                     $"netsh advfirewall firewall delete rule name='CrossBeam LAN Portal' | Out-Null; " +
                     $"netsh advfirewall firewall add rule name='CrossBeam LAN Portal' dir=in action=allow protocol=TCP localport={port} profile=any | Out-Null";
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps));
            using var proc = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}")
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

    public static WriteableBitmap CreateQrBitmap(string payload, int scale = 7, int quietModules = 2)
    {
        bool[,] matrix = QrMatrixEncoder.Encode(payload);
        int n = matrix.GetLength(0);
        int totalModules = n + quietModules * 2;
        int imgPx = totalModules * scale;

        var pixels = new byte[imgPx * imgPx * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;     // B
            pixels[i + 1] = 255; // G
            pixels[i + 2] = 255; // R
            pixels[i + 3] = 255; // A
        }

        for (int my = 0; my < n; my++)
        {
            for (int mx = 0; mx < n; mx++)
            {
                if (!matrix[my, mx]) continue;
                int startX = (mx + quietModules) * scale;
                int startY = (my + quietModules) * scale;
                for (int dy = 0; dy < scale; dy++)
                {
                    int row = (startY + dy) * imgPx;
                    for (int dx = 0; dx < scale; dx++)
                    {
                        int idx = (row + startX + dx) * 4;
                        pixels[idx] = 0x17;     // B
                        pixels[idx + 1] = 0x11; // G
                        pixels[idx + 2] = 0x0D; // R
                        pixels[idx + 3] = 0xFF; // A
                    }
                }
            }
        }

        var wb = new WriteableBitmap(imgPx, imgPx);
        using var stream = wb.PixelBuffer.AsStream();
        stream.Write(pixels, 0, pixels.Length);
        wb.Invalidate();
        return wb;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB"];
        double val = bytes;
        int i = 0;
        while (val >= 1024 && i < units.Length - 1) { val /= 1024; i++; }
        return $"{val.ToString(i == 0 ? "0" : "0.0")} {units[i]}";
    }

    private static async Task<WorkerIpcResponse?> TrySendAsync(WorkerIpcRequest req)
    {
        try
        {
            return await WorkerIpcSerializer.SendAsync(req, timeoutMs: 1200).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static void TryStartWorkerProcess()
    {
        try
        {
            var exe = FindExecutable("CrossBeam.Worker.exe", "CrossBeam.Worker");
            if (exe is not null)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch { }
    }

    private static string? FindExecutable(string exeName, string projectFolder)
    {
        var baseDir = AppContext.BaseDirectory;
        var sameDir = Path.Combine(baseDir, exeName);
        if (File.Exists(sameDir)) return sameDir;

        var dir = new DirectoryInfo(baseDir);
        while (dir is not null)
        {
            if (dir.Name.Equals("src", StringComparison.OrdinalIgnoreCase))
            {
                var projDir = Path.Combine(dir.FullName, projectFolder, "bin");
                if (Directory.Exists(projDir))
                {
                    var match = Directory.EnumerateFiles(projDir, exeName, SearchOption.AllDirectories)
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (match is not null) return match;
                }
                break;
            }
            dir = dir.Parent;
        }
        return null;
    }
}
