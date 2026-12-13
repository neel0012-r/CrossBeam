using System.Diagnostics;
using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace CrossBeam.UI.Pages;

public sealed partial class HomePage : Page
{
    private readonly bool _initialized;
    private string? _pendingRequestId;
    private string? _lastQrPayload;
    private string? _currentQrUrl;
    private long _lastRevision = -1;
    private bool? _lastOnline;
    private int _lastFirewallPortChecked = -1;

    public HomePage()
    {
        InitializeComponent();
        _initialized = true;
        TryLoadHomeLogo();
        Loaded += (_, _) =>
        {
            _lastRevision = -1;
            _lastOnline = null;
            WorkerClient.Instance.StateUpdated += OnStateUpdated;
            ApplyState(WorkerClient.Instance.LatestState, WorkerClient.Instance.WorkerOnline);
        };
        Unloaded += (_, _) => WorkerClient.Instance.StateUpdated -= OnStateUpdated;
    }

    private void TryLoadHomeLogo()
    {
        try
        {
            string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon-192.png");
            if (File.Exists(pngPath))
                HomeLogoImg.Source = new BitmapImage(new Uri(pngPath));
        }
        catch { }
    }

    private void OnStateUpdated(WorkerStateSnapshot state, bool online) =>
        DispatcherQueue.TryEnqueue(() => ApplyState(state, online));

    private void ApplyState(WorkerStateSnapshot state, bool online)
    {
        if (!_initialized) return;
        if (_lastOnline == online && _lastRevision == state.Revision)
            return;

        _lastOnline = online;
        _lastRevision = state.Revision;

        PcTitleText.Text = state.Settings.EffectivePcName;
        if (!online)
        {
            NetworkSummaryText.Text = "Background service is off";
            EdgeSummaryText.Text = "Turn on to drag files to your screen edge";
            WorkerPowerBtn.Content = "Start";
            PendingPairBar.IsOpen = false;
            return;
        }

        WorkerPowerBtn.Content = "Turn Off";
        int activePort = state.Port > 0 ? state.Port : state.Settings.Port;
        if (activePort != _lastFirewallPortChecked)
        {
            _lastFirewallPortChecked = activePort;
            _ = RefreshFirewallVisibilityAsync(activePort);
        }
        NetworkSummaryText.Text = state.ConnectedPhoneCount > 0
            ? $"Connected on Wi-Fi · {state.ConnectedPhoneCount} phone active"
            : (!string.IsNullOrEmpty(state.LastRemoteClient)
                ? $"Ready on {state.LanIp} · Last signal from {state.LastRemoteClient}"
                : $"Ready on {state.LanIp} · Scan QR with phone");

        var sideName = state.Settings.Edge switch
        {
            EdgeSide.Left => "Left edge",
            EdgeSide.Top => "Top edge",
            _ => "Right edge"
        };
        EdgeSummaryText.Text = state.Settings.EnableDragTrigger
            ? $"Drag trigger active on {sideName}"
            : "Edge trigger paused";
        DropHintSub.Text = $"Or drag to the {sideName.ToLowerInvariant()} of your screen";

        BondedSummaryText.Text = state.Devices.Count == 0
            ? "No phones paired yet (up to 3 supported)"
            : $"{state.Devices.Count} of 3 paired: " + string.Join(", ", state.Devices.Select(d => d.IsDefault ? $"{d.Name} (Default)" : d.Name));

        var pending = state.PendingPairs.FirstOrDefault();
        if (pending is not null)
        {
            _pendingRequestId = pending.RequestId;
            PendingPairBar.Message = $"\"{pending.DeviceName}\" scanned your QR code and wants to pair.";
            PendingPairBar.IsOpen = true;
        }
        else
        {
            _pendingRequestId = null;
            PendingPairBar.IsOpen = false;
        }

        UpdateQrVisual(state);
        RenderRecentTransfers(state.Items);
    }

    private void UpdateQrVisual(WorkerStateSnapshot state)
    {
        bool useMdns = RawIpToggle.IsOn;
        QrModeTitle.Text = useMdns ? ".local Auto-IP QR" : "Instant Wi-Fi QR";
        QrModeHint.Text = useMdns
            ? "Auto-finds PC if IP changes (if router supports mDNS)"
            : "Opens instantly on every phone on the same Wi-Fi";

        var url = useMdns ? state.PairUrlMdns : state.PairUrlRawIp;
        if (string.IsNullOrWhiteSpace(url))
            return;

        _currentQrUrl = url;
        if (url != _lastQrPayload)
        {
            _lastQrPayload = url;
            QrCodeImage.Source = WorkerClient.CreateQrBitmap(url);
        }
    }

    private void RenderRecentTransfers(List<PocketItem> items)
    {
        RecentTransfersPanel.Children.Clear();
        var recent = items.Take(5).ToList();
        NoTransfersText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var item in recent)
        {
            var arrow = item.Direction == TransferDirection.PcToPhone ? "Sent to Phone" : "From Phone";
            var meta = $"{arrow} · {WorkerClient.FormatBytes(item.SizeBytes)} · {item.CreatedUtc.ToLocalTime():HH:mm}";

            var row = new Grid
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorTertiaryBrush"],
                ColumnSpacing = 12
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = item.DisplayName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(new TextBlock { Text = meta, FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
            Grid.SetColumn(stack, 0);
            row.Children.Add(stack);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var actionBtn = new Button
            {
                Content = item.TextContent is not null ? "Copy" : (item.Direction == TransferDirection.PhoneToPc ? "Open" : "Send Again")
            };
            actionBtn.Click += async (_, _) => await HandleItemActionAsync(item);
            actions.Children.Add(actionBtn);

            var removeBtn = new Button { Content = "Remove" };
            ToolTipService.SetToolTip(removeBtn, "Remove from transfer list");
            removeBtn.Click += async (_, _) =>
                await WorkerClient.Instance.SendCommandAsync(IpcCommand.DeleteItem, new DeleteItemPayload { ItemId = item.Id });
            actions.Children.Add(removeBtn);

            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            RecentTransfersPanel.Children.Add(row);
        }
    }

    private static async Task HandleItemActionAsync(PocketItem item)
    {
        if (item.TextContent is not null)
        {
            var dp = new DataPackage();
            dp.SetText(item.TextContent);
            Clipboard.SetContent(dp);
        }
        else if (item.Direction == TransferDirection.PhoneToPc && !string.IsNullOrEmpty(item.SavedLocalPath) && File.Exists(item.SavedLocalPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.SavedLocalPath}\"") { UseShellExecute = true });
        }
        else if (!string.IsNullOrEmpty(item.SourcePath) && (File.Exists(item.SourcePath) || Directory.Exists(item.SourcePath)))
        {
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamFiles, new BeamFilesPayload { Paths = [item.SourcePath] });
        }
    }

    private async void RenamePcBtn_Click(object sender, RoutedEventArgs e)
    {
        var current = WorkerClient.Instance.LatestState.Settings.CloneNormalized();
        var input = new TextBox { Text = current.EffectivePcName, MaxLength = 40 };
        var dlg = new ContentDialog
        {
            Title = "Rename this PC",
            Content = input,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            current.PcDisplayName = input.Text.Trim();
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.UpdateSettings, current);
        }
    }

    private async void QrHelpBtn_Click(object sender, RoutedEventArgs e)
    {
        var snap = WorkerClient.Instance.LatestState;
        string lanIp = string.IsNullOrWhiteSpace(snap.LanIp) ? "192.168.8.66" : snap.LanIp;
        string mdns = string.IsNullOrWhiteSpace(snap.MdnsHost) ? "your-pc.local" : snap.MdnsHost;
        int port = snap.Port > 0 ? snap.Port : 58921;

        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock
        {
            Text = "Both options connect to the same PC. The only difference is how your phone finds your PC's address.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        });

        body.Children.Add(new TextBlock { Text = "1. Direct Wi-Fi QR (default)", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = $"Encodes your PC's local IP directly (e.g. http://{lanIp}:{port}/...).\n• Pros: Opens instantly on any Android phone, iPhone, hotspot, or router with no DNS delay.\n• Con: If your PC's IP changes after a router restart or Wi-Fi switch, scan a fresh QR to reconnect.",
            TextWrapping = TextWrapping.Wrap
        });

        body.Children.Add(new TextBlock { Text = "2. .local Auto-IP QR (toggle on)", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = $"Encodes your PC's mDNS hostname (e.g. http://{mdns}:{port}/...).\n• Pros: If your PC's Wi-Fi IP changes, a saved Home Screen shortcut finds the new address automatically.\n• Con: Some routers, office networks, and older Android devices block or slow down multicast .local traffic.",
            TextWrapping = TextWrapping.Wrap
        });

        body.Children.Add(new TextBlock { Text = "Which one to use", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = "• For a fast, reliable first scan on any network, keep Direct Wi-Fi QR (default).\n• For a saved shortcut that auto-tracks your home Wi-Fi or iPhone when your router allows .local, turn on .local Auto-IP QR.",
            TextWrapping = TextWrapping.Wrap
        });

        var dlg = new ContentDialog
        {
            Title = "Direct Wi-Fi QR vs .local Auto-IP QR",
            Content = new ScrollViewer { MaxHeight = 420, Content = body },
            CloseButtonText = "Got it",
            XamlRoot = XamlRoot
        };
        await dlg.ShowAsync();
    }

    private void RawIpToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_initialized) return;
        UpdateQrVisual(WorkerClient.Instance.LatestState);
    }

    private void CopyQrLinkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentQrUrl))
        {
            var dp = new DataPackage();
            dp.SetText(_currentQrUrl);
            Clipboard.SetContent(dp);
            CopyLinkBtn.Content = "Copied ✓";
        }
    }

    private async void NewPairCodeBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(IpcCommand.StartPairing);

    private async void ApprovePairBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_pendingRequestId))
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.ApprovePair, new PairActionPayload { RequestId = _pendingRequestId });
    }

    private async void RejectPairBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_pendingRequestId))
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.RejectPair, new PairActionPayload { RequestId = _pendingRequestId });
    }

    private async void WorkerPowerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (WorkerClient.Instance.WorkerOnline)
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.ShutdownWorker);
        else
            await WorkerClient.Instance.StartWorkerAsync();
    }

    private async void FirewallBtn_Click(object sender, RoutedEventArgs e)
    {
        int port = WorkerClient.Instance.LatestState.Port > 0 ? WorkerClient.Instance.LatestState.Port : 58921;
        bool ok = WorkerClient.EnsureFirewallRuleElevated(port);
        if (ok)
            await RefreshFirewallVisibilityAsync(port);
        else
            FirewallBtn.Content = "Allow Firewall";
    }

    private async Task RefreshFirewallVisibilityAsync(int port)
    {
        bool allowed = await WorkerClient.IsFirewallAllowedAsync(port);
        DispatcherQueue.TryEnqueue(() =>
        {
            FirewallBtn.Visibility = allowed ? Visibility.Collapsed : Visibility.Visible;
            if (!allowed)
                FirewallBtn.Content = "Allow Firewall";
        });
    }

    private async void PickFilesBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, MainWindow.WindowHwnd);
        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 })
        {
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamFiles, new BeamFilesPayload
            {
                Paths = files.Select(f => f.Path).ToList()
            });
        }
    }

    private async void PingPhoneBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(IpcCommand.PingDevices);

    private void ViewAllTransfersBtn_Click(object sender, RoutedEventArgs e) =>
        MainWindow.Instance?.NavigateAndSelect("Transfers");

    private void QuickDropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.Text))
            e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void QuickDropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            if (paths.Count > 0)
                await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamFiles, new BeamFilesPayload { Paths = paths });
        }
        else if (e.DataView.Contains(StandardDataFormats.Text))
        {
            var text = await e.DataView.GetTextAsync();
            if (!string.IsNullOrWhiteSpace(text))
                await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamText, new BeamTextPayload { Text = text });
        }
    }
}
