using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.Core.Updates;
using CrossBeam.UI.Pages;
using CrossBeam.UI.Services;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace CrossBeam.UI;

public sealed partial class MainWindow : Window
{
    private static readonly (string Label, string Tag)[] SearchSuggestions =
    [
        ("Home & QR Code Pairing", "Home"),
        ("Recent Transfers", "Home"),
        ("Send Files & Transfer History", "Transfers"),
        ("Paired Phones (Max 3)", "Devices"),
        ("Screen Edge Position (Right / Left / Top)", "Settings"),
        ("Delivery Mode (Default / All / Ask)", "Settings"),
        ("Startup with Windows & Efficiency", "Settings"),
        ("Firewall & Port Configuration", "Settings"),
        ("Privacy, Updates & Open Source", "Security")
    ];

    private sealed record GuideStep(string Title, string Subtitle, string Glyph, string Lead, string[] Bullets);

    private static readonly GuideStep[] GuideSteps =
    [
        new GuideStep(
            "Welcome to CrossBeam",
            "Private screen-edge portal between PC & Phone",
            "\uE898",
            "Share files, photos, videos, folders, and links in one smooth motion — over your local Wi-Fi only.",
            [
                "No cloud uploads, no internet needed, and no account sign-in.",
                "Up to 3 phones can bond permanently using a one-time QR scan.",
                "Ultra-light engine: closing this window frees 100% of UI memory, and the background listener rests at 0% idle CPU."
            ]),
        new GuideStep(
            "1. Pair Your Phone Once",
            "Scan once, save to Home Screen for lifetime connect",
            "\uED14",
            "Connect your phone on the same Wi-Fi in seconds:",
            [
                "If your phone cannot open the page at first, click Allow Firewall on Home once.",
                "Scan the QR code on Home with your phone camera or browser.",
                "Tap Allow on the PC banner, then add the page to your phone Home Screen so it reconnects with one tap forever."
            ]),
        new GuideStep(
            "2. Drag to Screen Edge & Drop",
            "Slim peek bar expands smoothly while dragging",
            "\uE896",
            "Hold & drag any file, photo, folder, or selected link from any window:",
            [
                "Move your dragged item toward the Right edge of your screen (adjustable to Left or Top in Settings).",
                "A slim handle bar peeks from the edge — glide onto it to smoothly expand the drop card and release to beam.",
                "Prefer keyboard? Press Ctrl + Alt + B anytime to beam what is on your clipboard."
            ]),
        new GuideStep(
            "3. Send Back From Phone & Manage",
            "Two-way pocket with remove controls & auto updates",
            "\uE8EA",
            "Your phone sees items sent from PC and items you sent from your phone:",
            [
                "On your phone, pick files, photos, or text to send straight to your PC Downloads folder.",
                "Use the Remove button on PC or phone to clear any item you no longer need.",
                "CrossBeam checks GitHub Releases once per day automatically so you always stay on the latest build."
            ])
    ];

    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _resizeSaveTimer;
    private int _pendingWindowWidthPx;
    private int _pendingWindowHeightPx;
    private bool _sizeInitialized;
    private bool _dailyUpdateEvaluated;
    private bool _checkingUpdates;
    private int _guideIndex;
    private bool _showingWhatsNew = true;
    private UpdateCheckResult? _latestUpdateResult;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    public static MainWindow? Instance { get; private set; }
    public static nint WindowHwnd { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        WindowHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarGrid);

        TryApplyWindowBranding();
        CenterAndSizeWindow();
        SidebarPcName.Text = Environment.MachineName;
        SidebarVersionText.Text = $"Version {CrossBeamSettings.AppVersion}";

        WorkerClient.Instance.StateUpdated += OnStateUpdated;

        _resizeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _resizeSaveTimer.Tick += async (_, _) =>
        {
            _resizeSaveTimer.Stop();
            await SaveSessionWindowSizeAsync(_pendingWindowWidthPx, _pendingWindowHeightPx);
        };

        AppWindow.Changed += (_, args) =>
        {
            if (!_sizeInitialized || !args.DidSizeChange) return;
            if (AppWindow.Presenter is OverlappedPresenter op && op.State != OverlappedPresenterState.Restored) return;
            var sz = AppWindow.Size;
            if (sz.Width >= 640 && sz.Height >= 420)
            {
                _pendingWindowWidthPx = sz.Width;
                _pendingWindowHeightPx = sz.Height;
                _resizeSaveTimer.Stop();
                _resizeSaveTimer.Start();
            }
        };

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _pollTimer.Tick += async (_, _) => await WorkerClient.Instance.RefreshAsync();
        _pollTimer.Start();

        Closed += (_, _) =>
        {
            _pollTimer.Stop();
            if (_resizeSaveTimer.IsEnabled)
            {
                _resizeSaveTimer.Stop();
                FlushSessionWindowSize(_pendingWindowWidthPx, _pendingWindowHeightPx);
            }
            WorkerClient.Instance.StateUpdated -= OnStateUpdated;
            SystemBackdrop = null;
            // Exit cleanly on the next dispatcher tick so WinUI 3 finishes tearing down DWM/COM with zero freeze.
            DispatcherQueue.TryEnqueue(() => Application.Current.Exit());
        };

        NavView.SelectedItem = NavView.MenuItems[0];
        NavigateTo("Home");
        _ = WorkerClient.Instance.RefreshAsync(autoStartIfMissing: true);
    }

    private void TryApplyWindowBranding()
    {
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (File.Exists(icoPath))
                AppWindow.SetIcon(icoPath);

            string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon-192.png");
            if (File.Exists(pngPath))
                TitleLogoImg.Source = new BitmapImage(new Uri(pngPath));
        }
        catch { }
    }

    private void CenterAndSizeWindow()
    {
        try
        {
            double scale = 1.0;
            uint dpi = GetDpiForWindow(WindowHwnd);
            if (dpi >= 96) scale = dpi / 96.0;

            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;

            int? sessionW = null;
            int? sessionH = null;
            if (Process.GetProcessesByName("CrossBeam.Worker").Length > 0)
            {
                try
                {
                    var resp = Task.Run(() => WorkerIpcSerializer.SendAsync(
                        WorkerIpcRequest.Create(IpcCommand.GetState), timeoutMs: 150)).GetAwaiter().GetResult();
                    var snap = resp?.ReadData<WorkerStateSnapshot>();
                    if (snap is not null && snap.LastWindowWidthPx >= 640 && snap.LastWindowHeightPx >= 420)
                    {
                        sessionW = snap.LastWindowWidthPx;
                        sessionH = snap.LastWindowHeightPx;
                    }
                }
                catch { }
            }

            int w;
            int h;
            if (sessionW is int sw && sessionH is int sh)
            {
                w = Math.Clamp(sw, Math.Min(640, area.Width), area.Width);
                h = Math.Clamp(sh, Math.Min(420, area.Height), area.Height);
            }
            else
            {
                int desiredW = (int)Math.Round(1060 * scale);
                int desiredH = (int)Math.Round(675 * scale);
                w = Math.Clamp(desiredW, Math.Min(820, area.Width), (int)(area.Width * 0.92));
                h = Math.Clamp(desiredH, Math.Min(500, area.Height), (int)(area.Height * 0.92));
            }

            int x = area.X + Math.Max(0, (area.Width - w) / 2);
            int y = area.Y + Math.Max(0, (area.Height - h) / 2);

            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
        }
        catch
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1060, 675));
        }
        finally
        {
            _sizeInitialized = true;
        }
    }

    private static async Task SaveSessionWindowSizeAsync(int w, int h)
    {
        if (w < 640 || h < 420) return;
        try
        {
            await WorkerIpcSerializer.SendAsync(
                WorkerIpcRequest.Create(IpcCommand.SetWindowSize, new WindowSizePayload { WidthPx = w, HeightPx = h }),
                timeoutMs: 250).ConfigureAwait(false);
        }
        catch { }
    }

    private static void FlushSessionWindowSize(int w, int h)
    {
        if (w < 640 || h < 420) return;
        try
        {
            Task.Run(() => WorkerIpcSerializer.SendAsync(
                WorkerIpcRequest.Create(IpcCommand.SetWindowSize, new WindowSizePayload { WidthPx = w, HeightPx = h }),
                timeoutMs: 100)).GetAwaiter().GetResult();
        }
        catch { }
    }

    private void OnStateUpdated(WorkerStateSnapshot state, bool online)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            SidebarPcName.Text = state.Settings.EffectivePcName;
            SidebarStatusText.Text = online
                ? (state.Devices.Count == 0 ? "Ready · Not paired" : $"Ready · {state.Devices.Count}/3 paired")
                : "Paused";

            if (online && !_dailyUpdateEvaluated)
            {
                _dailyUpdateEvaluated = true;
                if (UpdateChecker.ShouldAutoCheckToday(state.Settings.LastUpdateCheckUtc, DateTimeOffset.UtcNow))
                    _ = RunUpdateCheckAsync(manual: false);
            }
        });
    }

    public async Task<UpdateCheckResult> RunUpdateCheckAsync(bool manual)
    {
        if (_checkingUpdates && _latestUpdateResult is not null)
            return _latestUpdateResult;

        _checkingUpdates = true;
        DispatcherQueue.TryEnqueue(() => SidebarUpdateText.Text = "Checking...");

        UpdateCheckResult result;
        try
        {
            result = await UpdateChecker.CheckForUpdatesAsync(
                CrossBeamSettings.AppVersion,
                CrossBeamSettings.DefaultGitHubRepo);
        }
        finally
        {
            _checkingUpdates = false;
        }

        _latestUpdateResult = result;

        // Record daily check timestamp cleanly
        if (WorkerClient.Instance.WorkerOnline)
        {
            var latest = WorkerClient.Instance.LatestState.Settings.CloneNormalized();
            latest.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.UpdateSettings, latest);
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (result.Success && result.UpdateAvailable)
            {
                SidebarUpdateText.Text = $"v{result.LatestVersion} available";
                SidebarUpdateText.Foreground = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153));
                SidebarUpdateNowBtn.Content = $"Update to v{result.LatestVersion}";
                SidebarUpdateNowBtn.Visibility = Visibility.Visible;
            }
            else if (result.Success)
            {
                SidebarUpdateNowBtn.Visibility = Visibility.Collapsed;
                SidebarUpdateText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
                SidebarUpdateText.Text = "Up to date";
            }
            else
            {
                SidebarUpdateNowBtn.Visibility = Visibility.Collapsed;
                SidebarUpdateText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
                SidebarUpdateText.Text = manual ? "Check again later" : "Check for updates";
            }
        });

        return result;
    }

    public async void InstallUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdateResult is not { Success: true, UpdateAvailable: true })
            return;

        var url = _latestUpdateResult.InstallerDownloadUrl;
        if (string.IsNullOrWhiteSpace(url))
            return;

        if (url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            SidebarUpdateNowBtn.IsEnabled = false;
            SidebarUpdateNowBtn.Content = "Updating...";
            try
            {
                string setupPath = Path.Combine(Path.GetTempPath(), $"CrossBeamSetup-{Guid.NewGuid():N}.exe");
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                using var bytesStream = await http.GetStreamAsync(url);
                await using (var fs = File.Create(setupPath))
                    await bytesStream.CopyToAsync(fs);

                Process.Start(new ProcessStartInfo(setupPath, "--update") { UseShellExecute = true });
                Application.Current.Exit();
                return;
            }
            catch
            {
                SidebarUpdateNowBtn.IsEnabled = true;
                SidebarUpdateNowBtn.Content = $"Update to v{_latestUpdateResult.LatestVersion}";
            }
        }

        OpenUrl(_latestUpdateResult.ReleaseUrl ?? $"https://github.com/{CrossBeamSettings.DefaultGitHubRepo}/releases");
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag as string == "UpdateCheck")
            _ = RunUpdateCheckAsync(manual: true);
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag && tag != "UpdateCheck")
            NavigateTo(tag);
    }

    private void VersionHelpBtn_Click(object sender, RoutedEventArgs e) =>
        OpenWhatsNew();

    public void OpenWhatsNew()
    {
        _showingWhatsNew = true;
        RenderGuideModal();
        GuideOverlay.Visibility = Visibility.Visible;
    }

    public void OpenGuide(bool fromHelp = true)
    {
        _showingWhatsNew = false;
        _guideIndex = 0;
        RenderGuideModal();
        GuideOverlay.Visibility = Visibility.Visible;
    }

    private void TabWhatsNewBtn_Click(object sender, RoutedEventArgs e)
    {
        _showingWhatsNew = true;
        RenderGuideModal();
    }

    private void TabHowToBtn_Click(object sender, RoutedEventArgs e)
    {
        _showingWhatsNew = false;
        RenderGuideModal();
    }

    private void RenderGuideModal()
    {
        TabWhatsNewBtn.Style = _showingWhatsNew ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        TabHowToBtn.Style = !_showingWhatsNew ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;

        if (_showingWhatsNew)
        {
            GuideDotsPanel.Visibility = Visibility.Collapsed;
            GuideWebsiteBtn.Visibility = Visibility.Visible;
            GuideBackBtn.Visibility = Visibility.Collapsed;
            GuideSkipBtn.Content = "Check updates";

            bool hasNewer = _latestUpdateResult is { Success: true, UpdateAvailable: true };
            GuideStepIcon.Glyph = "\uE895";
            if (hasNewer)
            {
                GuideTitleText.Text = $"What's new in v{_latestUpdateResult!.LatestVersion}";
                GuideSubtitleText.Text = $"Update available (current v{CrossBeamSettings.AppVersion})";
                GuideStepBadge.Text = $"v{_latestUpdateResult.LatestVersion}";
                GuideLeadText.Text = "Release notes from GitHub Releases:";
                var lines = (_latestUpdateResult.ReleaseNotes ?? "Latest release improvements and fixes.")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.TrimStart('-', '*', '#', ' '))
                    .Where(l => l.Length > 0)
                    .Take(8)
                    .ToArray();
                RenderBullets(lines.Length > 0 ? lines : ["Latest update ready to install."]);
                GuideNextBtn.Content = "Install Update";
            }
            else
            {
                GuideTitleText.Text = $"What's new in v{CrossBeamSettings.AppVersion}";
                GuideSubtitleText.Text = "Current installed release notes";
                GuideStepBadge.Text = $"v{CrossBeamSettings.AppVersion}";
                GuideLeadText.Text = $"Highlights in CrossBeam v{CrossBeamSettings.AppVersion}:";
                RenderBullets([
                    "Two-stage screen edge portal: drag near edge to peek, hover to expand, or pull back & re-enter effortlessly.",
                    "Official Windows notifications for edge drops & phone receives (silent when sending inside the app).",
                    "Bidirectional phone web portal (All | From PC | Sent) with DPAPI encryption and per-item Remove sync.",
                    "Session-smart window sizing (0 MB UI RAM when closed, 0% idle CPU listener) & ~1 MB delta GitHub updates."
                ]);
                GuideNextBtn.Content = "Done";
            }
            return;
        }

        GuideDotsPanel.Visibility = Visibility.Visible;
        GuideWebsiteBtn.Visibility = Visibility.Collapsed;
        GuideBackBtn.Visibility = Visibility.Visible;

        var step = GuideSteps[_guideIndex];
        GuideTitleText.Text = step.Title;
        GuideSubtitleText.Text = step.Subtitle;
        GuideStepIcon.Glyph = step.Glyph;
        GuideStepBadge.Text = $"Step {_guideIndex + 1} of {GuideSteps.Length}";
        GuideLeadText.Text = step.Lead;
        RenderBullets(step.Bullets);

        var activeBrush = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248));
        var idleBrush = new SolidColorBrush(Color.FromArgb(255, 71, 85, 105));
        StepDot0.Fill = _guideIndex == 0 ? activeBrush : idleBrush;
        StepDot1.Fill = _guideIndex == 1 ? activeBrush : idleBrush;
        StepDot2.Fill = _guideIndex == 2 ? activeBrush : idleBrush;
        StepDot3.Fill = _guideIndex == 3 ? activeBrush : idleBrush;

        GuideSkipBtn.Content = "Close";
        GuideBackBtn.IsEnabled = _guideIndex > 0;
        GuideNextBtn.Content = _guideIndex == GuideSteps.Length - 1 ? "Done" : "Next";
    }

    private void RenderBullets(IEnumerable<string> bullets)
    {
        GuideBulletsPanel.Children.Clear();
        foreach (var line in bullets)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 7, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(255, 56, 189, 248))
            };
            var txt = new TextBlock
            {
                Text = line,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            };
            Grid.SetColumn(dot, 0);
            Grid.SetColumn(txt, 1);
            row.Children.Add(dot);
            row.Children.Add(txt);
            GuideBulletsPanel.Children.Add(row);
        }
    }

    private void GuideWebsiteBtn_Click(object sender, RoutedEventArgs e) =>
        OpenUrl(CrossBeamSettings.OfficialWebsiteUrl);

    private void GuideBackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_showingWhatsNew && _guideIndex > 0)
        {
            _guideIndex--;
            RenderGuideModal();
        }
    }

    private void GuideNextBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_showingWhatsNew)
        {
            if (_latestUpdateResult is { Success: true, UpdateAvailable: true })
            {
                GuideOverlay.Visibility = Visibility.Collapsed;
                InstallUpdateBtn_Click(sender, e);
                return;
            }
            GuideOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        if (_guideIndex < GuideSteps.Length - 1)
        {
            _guideIndex++;
            RenderGuideModal();
            return;
        }
        GuideOverlay.Visibility = Visibility.Collapsed;
    }

    private async void GuideSkipBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_showingWhatsNew)
        {
            GuideSkipBtn.IsEnabled = false;
            try
            {
                await RunUpdateCheckAsync(manual: true);
                RenderGuideModal();
            }
            finally
            {
                GuideSkipBtn.IsEnabled = true;
            }
            return;
        }
        GuideOverlay.Visibility = Visibility.Collapsed;
    }

    public void NavigateAndSelect(string tag)
    {
        SelectNavTag(tag);
        NavigateTo(tag);
    }

    public void NavigateTo(string tag)
    {
        Type pageType = tag switch
        {
            "Transfers" => typeof(TransfersPage),
            "Devices" => typeof(DevicesPage),
            "Settings" => typeof(SettingsPage),
            "Security" => typeof(SecurityPage),
            _ => typeof(HomePage)
        };

        if (ContentFrame.CurrentSourcePageType != pageType)
            ContentFrame.Navigate(pageType);
    }

    private void TopSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            var q = sender.Text.Trim();
            var matches = string.IsNullOrEmpty(q)
                ? SearchSuggestions.Select(s => s.Label).ToArray()
                : SearchSuggestions.Where(s => s.Label.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(s => s.Label).ToArray();
            sender.ItemsSource = matches;
        }
    }

    private void TopSearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string label)
        {
            var hit = SearchSuggestions.FirstOrDefault(s => s.Label == label);
            if (!string.IsNullOrEmpty(hit.Tag))
            {
                SelectNavTag(hit.Tag);
                NavigateTo(hit.Tag);
            }
        }
    }

    private void SelectNavTag(string tag)
    {
        foreach (var item in NavView.MenuItems.OfType<NavigationViewItem>())
        {
            if ((string?)item.Tag == tag)
            {
                NavView.SelectedItem = item;
                return;
            }
        }
        foreach (var item in NavView.FooterMenuItems.OfType<NavigationViewItem>())
        {
            if ((string?)item.Tag == tag)
            {
                NavView.SelectedItem = item;
                return;
            }
        }
    }
}
