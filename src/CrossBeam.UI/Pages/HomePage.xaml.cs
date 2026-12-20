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
        var sideName = state.Settings.Edge switch
        {
            EdgeSide.Left => "Left",
            EdgeSide.Top => "Top",
            _ => "Right"
        };
        string edgeTag = state.Settings.EnableDragTrigger ? $"{sideName} edge active" : "Edge paused";
        NetworkSummaryText.Text = state.ConnectedPhoneCount > 0
            ? $"{state.ConnectedPhoneCount} phone online · {edgeTag}"
            : $"{state.LanIp} · {edgeTag}";
        DropHintSub.Text = $"Or drag to the {sideName.ToLowerInvariant()} edge of your screen";

        BondedSummaryText.Text = state.Devices.Count == 0
            ? "No phones paired yet (up to 3 supported)"
            : $"{state.Devices.Count} of 3 paired · {state.OnlineDeviceIds.Count} online";

        PopulateRecipientCombo(state);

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
        RenderRecentTransfers(state.Items, state.Devices);
    }

    private void PopulateRecipientCombo(WorkerStateSnapshot state)
    {
        string? prevTag = (RecipientCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        RecipientCombo.Items.Clear();

        if (state.Devices.Count == 0)
        {
            RecipientCombo.Items.Add(new ComboBoxItem { Content = "No phone paired", Tag = "default" });
            RecipientCombo.SelectedIndex = 0;
            RecipientCombo.IsEnabled = false;
            return;
        }

        RecipientCombo.IsEnabled = true;
        var defDev = state.Devices.FirstOrDefault(d => d.IsDefault) ?? state.Devices[0];
        bool defOnline = state.OnlineDeviceIds.Contains(defDev.Id, StringComparer.Ordinal);
        string defTag = state.Settings.DeliveryMode == DeliveryMode.AllDevices ? "all" : "default";

        if (state.Devices.Count > 1)
        {
            RecipientCombo.Items.Add(new ComboBoxItem
            {
                Content = $"All phones ({state.Devices.Count})",
                Tag = "all"
            });
        }

        foreach (var dev in state.Devices)
        {
            bool online = state.OnlineDeviceIds.Contains(dev.Id, StringComparer.Ordinal);
            string suffix = dev.IsDefault ? " · Default" : "";
            string dot = online ? "● " : "";
            RecipientCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{dot}{dev.Name}{suffix}",
                Tag = dev.Id
            });
        }

        string wanted = !string.IsNullOrEmpty(prevTag) ? prevTag : (defTag == "all" && state.Devices.Count > 1 ? "all" : defDev.Id);
        // If user has 2+ devices and default isn't online while another phone IS online, hint cleanly in summary
        if (state.Devices.Count > 1 && !defOnline && state.OnlineDeviceIds.Count > 0 && state.Settings.DeliveryMode == DeliveryMode.DefaultDevice)
        {
            var liveName = state.Devices.FirstOrDefault(d => state.OnlineDeviceIds.Contains(d.Id, StringComparer.Ordinal))?.Name;
            if (!string.IsNullOrEmpty(liveName))
                BondedSummaryText.Text = $"{liveName} is online · Pick recipient below";
        }

        int sel = 0;
        for (int i = 0; i < RecipientCombo.Items.Count; i++)
        {
            if (RecipientCombo.Items[i] is ComboBoxItem ci && string.Equals(ci.Tag as string, wanted, StringComparison.Ordinal))
            {
                sel = i;
                break;
            }
        }
        RecipientCombo.SelectedIndex = sel;
    }

    private List<string>? ResolveSelectedTargetIds()
    {
        var tag = (RecipientCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var devices = WorkerClient.Instance.LatestState.Devices;
        if (devices.Count == 0 || string.IsNullOrEmpty(tag) || tag == "default")
            return null;
        if (tag == "all")
            return devices.Select(d => d.Id).ToList();
        return [tag];
    }

    private static string FormatTargetLabel(PocketItem item, IReadOnlyList<BondedDevice> devices)
    {
        if (item.Direction == TransferDirection.PhoneToPc)
        {
            var src = !string.IsNullOrEmpty(item.SourceDeviceId)
                ? devices.FirstOrDefault(d => d.Id == item.SourceDeviceId)?.Name
                : null;
            return src is not null ? $"From {src}" : "From Phone";
        }

        if (item.TargetDeviceIds.Count == 0)
            return "To All Phones";
        if (devices.Count > 1 && item.TargetDeviceIds.Count >= devices.Count)
            return $"To All ({item.TargetDeviceIds.Count})";

        var names = item.TargetDeviceIds
            .Select(id => devices.FirstOrDefault(d => d.Id == id)?.Name ?? "Removed phone")
            .ToList();
        return "To " + string.Join(", ", names);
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

    private void RenderRecentTransfers(List<PocketItem> items, IReadOnlyList<BondedDevice> devices)
    {
        RecentTransfersPanel.Children.Clear();
        var recent = items.Take(4).ToList();
        NoTransfersText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var item in recent)
        {
            var targetLabel = FormatTargetLabel(item, devices);
            var meta = $"{targetLabel} · {WorkerClient.FormatBytes(item.SizeBytes)} · {item.CreatedUtc.ToLocalTime():HH:mm}";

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
            actionBtn.Click += async (_, _) => await HandleItemActionAsync(item, ResolveSelectedTargetIds());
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

    private static async Task HandleItemActionAsync(PocketItem item, List<string>? targetIds)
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
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamFiles, new BeamFilesPayload { Paths = [item.SourcePath], TargetDeviceIds = targetIds });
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
                Paths = files.Select(f => f.Path).ToList(),
                TargetDeviceIds = ResolveSelectedTargetIds()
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
                await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamFiles, new BeamFilesPayload { Paths = paths, TargetDeviceIds = ResolveSelectedTargetIds() });
        }
        else if (e.DataView.Contains(StandardDataFormats.Text))
        {
            var text = await e.DataView.GetTextAsync();
            if (!string.IsNullOrWhiteSpace(text))
                await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamText, new BeamTextPayload { Text = text, TargetDeviceIds = ResolveSelectedTargetIds() });
        }
    }
}
