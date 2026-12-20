using System.Diagnostics;
using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.Core.Network;
using CrossBeam.Core.Security;
using CrossBeam.Core.Storage;
using CrossBeam.Worker.Edge;
using CrossBeam.Worker.Ipc;
using CrossBeam.Worker.Native;
using CrossBeam.Worker.SystemIntegration;
using CrossBeam.Worker.Tray;

namespace CrossBeam.Worker;

internal static class Program
{
    private const string MutexName = @"Local\CrossBeamWorkerMutex";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
            return;

        Win32Interop.OleInitialize(nint.Zero);
        var gdiInput = new Win32Interop.GdiplusStartupInput { GdiplusVersion = 1 };
        Win32Interop.GdiplusStartup(out nint gdiToken, ref gdiInput, nint.Zero);

        try
        {
            RunWorkerHost();
        }
        finally
        {
            if (gdiToken != nint.Zero) Win32Interop.GdiplusShutdown(gdiToken);
            Win32Interop.OleUninitialize();
        }
    }

    private static void RunWorkerHost()
    {
        var settingsStore = new SettingsStore();
        var bondManager = new BondManager();
        var pocketStore = new PocketStore();

        var settings = settingsStore.LoadAsync().GetAwaiter().GetResult();
        if (!settings.StartupInitialized)
        {
            settings.StartupInitialized = true;
            settingsStore.SaveAsync(settings).GetAwaiter().GetResult();
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                WindowsSystemHelpers.SetStartupTask(settings.AutoStartOnLogin, exePath);
        }

        bondManager.LoadAsync().GetAwaiter().GetResult();
        pocketStore.LoadAsync().GetAwaiter().GetResult();
        pocketStore.PruneExpiredStaging(TimeSpan.FromDays(7));

        long revision = 1;
        int sessionWindowW = 0;
        int sessionWindowH = 0;
        object pairLock = new();
        PairingSession activePair = bondManager.CreatePairingSession();

        bondManager.StateChanged += () => Interlocked.Increment(ref revision);
        pocketStore.Changed += () => Interlocked.Increment(ref revision);

        using var server = new LanTransferServer(bondManager, pocketStore, () => settings);
        int boundPort = server.StartAsync(settings.Port).GetAwaiter().GetResult();
        server.ActiveSseClientsChanged += _ => Interlocked.Increment(ref revision);
        server.ClientTrafficObserved += () => Interlocked.Increment(ref revision);

        using var tray = new TrayAndToastHost();
        using var pill = new NativeDropPillWindow();
        using var edgeTrigger = new OleDropTargetWindow(
            pill,
            () => settings,
            bondManager.GetDevices,
            (payload, targetIds) => _ = HandleDropPayloadAsync(payload, targetIds));

        tray.SetHotkeyEnabled(settings.EnableHotkey);

        server.PairingRequested += req =>
        {
            tray.PostToSta(() =>
            {
                if (settings.ShowCornerToast)
                    tray.ShowWindowsNotification("Pairing Request", $"{req.DeviceName} wants to bond — open CrossBeam");
            });
        };

        server.InboundTransferReceived += item =>
        {
            tray.PostToSta(() =>
            {
                if (settings.AutoCopyReceivedText && item.TextContent is { Length: > 0 } txt)
                    Win32Interop.SetClipboardUnicodeText(txt);

                if (settings.ShowCornerToast)
                    tray.ShowWindowsNotification("Received from Phone", item.DisplayName);

                if (settings.TrimIdleMemory)
                    Win32Interop.TrimWorkingSet();
            });
        };

        tray.StatusTextProvider = () =>
        {
            int online = server.ActiveClientCount;
            int total = bondManager.GetDevices().Count;
            return online > 0
                ? $"CrossBeam · {online} phone{(online == 1 ? "" : "s")} online"
                : (total > 0 ? $"CrossBeam · {total} paired (waiting)" : "CrossBeam · Ready to pair");
        };
        tray.OpenUiRequested += LaunchUiProcess;
        tray.BeamClipboardRequested += () => _ = BeamClipboardAsync();
        tray.OpenDownloadsRequested += () =>
        {
            try
            {
                Directory.CreateDirectory(settings.DownloadDirectory);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{settings.DownloadDirectory}\"") { UseShellExecute = true });
            }
            catch { }
        };
        tray.EdgePauseToggled += paused =>
        {
            settings.EnableDragTrigger = !paused;
            edgeTrigger.Reposition();
        };
        tray.DisplayGeometryChanged += () => edgeTrigger.Reposition();
        tray.ExitRequested += () => Win32Interop.PostQuitMessage(0);

        using var ipc = new WorkerIpcServer(req => HandleIpcAsync(req));
        ipc.Start();

        if (settings.TrimIdleMemory)
            Win32Interop.TrimWorkingSet();

        tray.RunMessageLoop();

        async Task HandleDropPayloadAsync(DropPayload payload, IReadOnlyList<string> explicitTargets)
        {
            try
            {
                var targets = explicitTargets.Count > 0 ? explicitTargets : ResolveDefaultTargets();
                if (payload.FilePaths.Count > 0)
                {
                    await pocketStore.AddOutboundFilesAsync(payload.FilePaths, targets).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                    tray.PostToSta(() =>
                    {
                        if (settings.ShowCornerToast)
                            tray.ShowWindowsNotification("Beamed to Phone", $"{payload.FilePaths.Count} item(s) sent via screen edge");
                    });
                }
                else if (payload.ImageBmpBytes is not null)
                {
                    await pocketStore.AddOutboundStagedBytesAsync(
                        $"image_{DateTime.Now:HHmmss}.bmp", payload.ImageBmpBytes, "image/bmp", targets).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                    tray.PostToSta(() =>
                    {
                        if (settings.ShowCornerToast)
                            tray.ShowWindowsNotification("Beamed Image", "Ready in your phone Pocket");
                    });
                }
                else if (!string.IsNullOrWhiteSpace(payload.Text))
                {
                    await pocketStore.AddOutboundTextAsync(payload.Text, targets).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                    tray.PostToSta(() =>
                    {
                        if (settings.ShowCornerToast)
                            tray.ShowWindowsNotification("Beamed Text", "Ready in your phone Pocket");
                    });
                }
            }
            catch (Exception ex)
            {
                tray.PostToSta(() => tray.ShowWindowsNotification("Beam Failed", ex.Message));
            }
        }

        async Task BeamClipboardAsync()
        {
            try
            {
                var files = Win32Interop.TryGetClipboardFiles();
                var bmpBytes = files.Count == 0 ? Win32Interop.TryGetClipboardDibAsBmp() : null;
                var text = (files.Count == 0 && bmpBytes is null) ? Win32Interop.TryGetClipboardText() : null;
                var targets = ResolveDefaultTargets();

                if (files.Count > 0)
                {
                    await pocketStore.AddOutboundFilesAsync(files, targets).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                }
                else if (bmpBytes is not null)
                {
                    await pocketStore.AddOutboundStagedBytesAsync(
                        $"clipboard_{DateTime.Now:HHmmss}.bmp", bmpBytes, "image/bmp", targets).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                }
                else if (!string.IsNullOrWhiteSpace(text))
                {
                    await pocketStore.AddOutboundTextAsync(text, targets).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                tray.PostToSta(() => tray.ShowWindowsNotification("Clipboard Beam Failed", ex.Message));
            }
        }

        IReadOnlyList<string> ResolveDefaultTargets()
        {
            var devs = bondManager.GetDevices();
            if (devs.Count == 0) return [];
            if (settings.DeliveryMode == DeliveryMode.AllDevices)
                return devs.Select(d => d.Id).ToList();
            var def = devs.FirstOrDefault(d => d.IsDefault) ?? devs[0];
            return [def.Id];
        }

        async Task<WorkerIpcResponse> HandleIpcAsync(WorkerIpcRequest req)
        {
            switch (req.Command)
            {
                case IpcCommand.GetState:
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.UpdateSettings:
                    var updated = req.ReadPayload<CrossBeamSettings>();
                    if (updated is null) return WorkerIpcResponse.Fail("Invalid settings");
                    var normalized = updated.CloneNormalized();
                    int oldPort = settings.Port;
                    bool portChanged = normalized.Port != oldPort;
                    bool autoStartChanged = normalized.AutoStartOnLogin != settings.AutoStartOnLogin;

                    if (portChanged)
                    {
                        await server.StopAsync().ConfigureAwait(false);
                        try
                        {
                            boundPort = await server.StartAsync(normalized.Port).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            boundPort = await server.StartAsync(oldPort).ConfigureAwait(false);
                            return WorkerIpcResponse.Fail($"Could not bind port {normalized.Port}: {ex.Message}");
                        }
                    }

                    settings = normalized;
                    await settingsStore.SaveAsync(settings).ConfigureAwait(false);
                    if (autoStartChanged)
                        WindowsSystemHelpers.SetStartupTask(settings.AutoStartOnLogin, Environment.ProcessPath ?? "");

                    Interlocked.Increment(ref revision);
                    tray.PostToSta(() =>
                    {
                        tray.SetHotkeyEnabled(settings.EnableHotkey);
                        edgeTrigger.Reposition();
                        if (settings.TrimIdleMemory) Win32Interop.TrimWorkingSet();
                    });
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.BeamFiles:
                    var fp = req.ReadPayload<BeamFilesPayload>();
                    if (fp is null || fp.Paths.Count == 0) return WorkerIpcResponse.Fail("No files provided");
                    var ft = fp.TargetDeviceIds is { Count: > 0 } ? fp.TargetDeviceIds : ResolveDefaultTargets();
                    await pocketStore.AddOutboundFilesAsync(fp.Paths, ft).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.BeamText:
                    var tp = req.ReadPayload<BeamTextPayload>();
                    if (tp is null || string.IsNullOrWhiteSpace(tp.Text)) return WorkerIpcResponse.Fail("Text cannot be empty");
                    var tt = tp.TargetDeviceIds is { Count: > 0 } ? tp.TargetDeviceIds : ResolveDefaultTargets();
                    await pocketStore.AddOutboundTextAsync(tp.Text, tt).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.StartPairing:
                    lock (pairLock)
                        activePair = bondManager.CreatePairingSession();
                    Interlocked.Increment(ref revision);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.ApprovePair:
                    var ap = req.ReadPayload<PairActionPayload>();
                    if (ap is null) return WorkerIpcResponse.Fail("Missing requestId");
                    var res = await bondManager.ApprovePendingRequestAsync(ap.RequestId).ConfigureAwait(false);
                    return res.Success ? WorkerIpcResponse.Ok(BuildStateSnapshot()) : WorkerIpcResponse.Fail(res.Error ?? "Failed");

                case IpcCommand.RejectPair:
                    var rp = req.ReadPayload<PairActionPayload>();
                    if (rp is not null) bondManager.RejectPendingRequest(rp.RequestId);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.SetDefaultDevice:
                    var sd = req.ReadPayload<DeviceActionPayload>();
                    if (sd is null) return WorkerIpcResponse.Fail("Missing deviceId");
                    await bondManager.SetDefaultDeviceAsync(sd.DeviceId).ConfigureAwait(false);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.RenameDevice:
                    var rd = req.ReadPayload<DeviceActionPayload>();
                    if (rd is null || string.IsNullOrWhiteSpace(rd.NewName)) return WorkerIpcResponse.Fail("Invalid name");
                    await bondManager.RenameDeviceAsync(rd.DeviceId, rd.NewName).ConfigureAwait(false);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.RevokeDevice:
                    var rv = req.ReadPayload<DeviceActionPayload>();
                    if (rv is null) return WorkerIpcResponse.Fail("Missing deviceId");
                    await server.NotifyDeviceRevokedAsync(rv.DeviceId).ConfigureAwait(false);
                    await bondManager.RevokeDeviceAsync(rv.DeviceId).ConfigureAwait(false);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.PingDevices:
                    await server.PingBondedClientsAsync().ConfigureAwait(false);
                    return WorkerIpcResponse.OkEmpty();

                case IpcCommand.ClearHistory:
                    await pocketStore.ClearAllAsync().ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.DeleteItem:
                    var del = req.ReadPayload<DeleteItemPayload>();
                    if (del is null || string.IsNullOrWhiteSpace(del.ItemId)) return WorkerIpcResponse.Fail("Missing itemId");
                    await pocketStore.DeleteItemAsync(del.ItemId).ConfigureAwait(false);
                    await server.NotifyPocketUpdatedAsync().ConfigureAwait(false);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.SetWindowSize:
                    var sz = req.ReadPayload<WindowSizePayload>();
                    if (sz is null || sz.WidthPx < 640 || sz.HeightPx < 420) return WorkerIpcResponse.Fail("Invalid window size");
                    Volatile.Write(ref sessionWindowW, sz.WidthPx);
                    Volatile.Write(ref sessionWindowH, sz.HeightPx);
                    return WorkerIpcResponse.OkEmpty();

                case IpcCommand.RevokeAll:
                    foreach (var d in bondManager.GetDevices())
                        await server.NotifyDeviceRevokedAsync(d.Id).ConfigureAwait(false);
                    await bondManager.RevokeAllAsync().ConfigureAwait(false);
                    await pocketStore.ClearAllAsync().ConfigureAwait(false);
                    lock (pairLock)
                        activePair = bondManager.CreatePairingSession();
                    Interlocked.Increment(ref revision);
                    return WorkerIpcResponse.Ok(BuildStateSnapshot());

                case IpcCommand.ShutdownWorker:
                    tray.PostToSta(() => Win32Interop.PostQuitMessage(0));
                    return WorkerIpcResponse.OkEmpty();

                default:
                    return WorkerIpcResponse.Fail("Unknown command");
            }
        }

        WorkerStateSnapshot BuildStateSnapshot()
        {
            PairingSession pair;
            lock (pairLock)
            {
                if (activePair.Consumed || activePair.ExpiresUtc <= DateTimeOffset.UtcNow.AddSeconds(15))
                {
                    activePair = bondManager.CreatePairingSession();
                    Interlocked.Increment(ref revision);
                }
                pair = activePair;
            }

            return new WorkerStateSnapshot
            {
                Revision = Interlocked.Read(ref revision),
                LastWindowWidthPx = Volatile.Read(ref sessionWindowW),
                LastWindowHeightPx = Volatile.Read(ref sessionWindowH),
                IsRunning = server.IsRunning,
                Port = boundPort,
                LanIp = LanAddressResolver.GetPreferredLanIPv4().ToString(),
                MdnsHost = LanAddressResolver.GetMachineSlug() + ".local",
                PairCode = pair.Code,
                PairUrlMdns = LanAddressResolver.BuildMdnsUrl(boundPort, pair.Code),
                PairUrlRawIp = LanAddressResolver.BuildRawIpUrl(boundPort, pair.Code),
                BondUrlMdns = LanAddressResolver.BuildMdnsUrl(boundPort),
                BondUrlRawIp = LanAddressResolver.BuildRawIpUrl(boundPort),
                ConnectedPhoneCount = server.ActiveClientCount,
                TotalHttpConnections = server.TotalConnections,
                LastRemoteClient = server.LastRemoteClient,
                Settings = settings,
                Monitors = Win32Interop.GetMonitorDetails().ToList(),
                OnlineDeviceIds = server.GetActiveDeviceIds().ToList(),
                Devices = bondManager.GetDevices().ToList(),
                PendingPairs = bondManager.GetPendingRequests().ToList(),
                Items = pocketStore.GetAllItems().ToList()
            };
        }
    }

    private static void LaunchUiProcess()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            var sameDir = Path.Combine(baseDir, "CrossBeam.UI.exe");
            string? exe = File.Exists(sameDir) ? sameDir : null;
            if (exe is null)
            {
                var dir = new DirectoryInfo(baseDir);
                while (dir is not null)
                {
                    if (dir.Name.Equals("src", StringComparison.OrdinalIgnoreCase))
                    {
                        var uiBin = Path.Combine(dir.FullName, "CrossBeam.UI", "bin");
                        if (Directory.Exists(uiBin))
                        {
                            exe = Directory.EnumerateFiles(uiBin, "CrossBeam.UI.exe", SearchOption.AllDirectories)
                                .OrderByDescending(File.GetLastWriteTimeUtc)
                                .FirstOrDefault();
                        }
                        break;
                    }
                    dir = dir.Parent;
                }
            }
            if (exe is not null)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch { }
    }
}
