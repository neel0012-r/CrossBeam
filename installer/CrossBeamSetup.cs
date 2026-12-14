using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("CrossBeam Setup")]
[assembly: AssemblyProduct("CrossBeam")]
[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]

namespace CrossBeam.Installer
{
    public sealed class SetupApp
    {
        private const string DefaultRepo = "neel0012-r/CrossBeam";
        private const string FullZipName = "CrossBeam-win-x64.zip";
        private const string PatchZipName = "CrossBeam-app.zip";
        private const string RuntimeStamp = "net10.0-wasdk2.3.1";

        [STAThread]
        public static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;
            ServicePointManager.DefaultConnectionLimit = 8;

            bool autoUpdate = false;
            bool uninstall = false;
            string repo = DefaultRepo;
            string localZip = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--update", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/update", StringComparison.OrdinalIgnoreCase))
                {
                    autoUpdate = true;
                }
                else if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    uninstall = true;
                }
                else if (string.Equals(a, "--repo", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    repo = args[++i];
                }
                else if (string.Equals(a, "--local-zip", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    localZip = args[++i];
                }
            }

            if (uninstall)
            {
                RunUninstall();
                return 0;
            }

            Application app = new Application();
            SetupWindow win = new SetupWindow(repo, localZip, autoUpdate);
            app.Run(win);
            return 0;
        }

        private static void RunUninstall()
        {
            MessageBoxResult confirm = MessageBox.Show(
                "Remove CrossBeam from this computer?\nYour files in the Downloads folder will not be touched.",
                "Uninstall CrossBeam",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;

            StopRunningProcesses();

            try { RunHiddenProcess("schtasks.exe", "/Delete /TN \"\\CrossBeam\\CrossBeamWorker\" /F"); }
            catch { }

            string installDir = GetDefaultInstallDir();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\CrossBeam", false))
                {
                    if (key != null)
                    {
                        object loc = key.GetValue("InstallLocation");
                        if (loc is string && !string.IsNullOrEmpty((string)loc))
                            installDir = (string)loc;
                    }
                }
            }
            catch { }

            try
            {
                string desktopShortcut = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CrossBeam.lnk");
                if (File.Exists(desktopShortcut)) File.Delete(desktopShortcut);

                string startMenuShortcut = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CrossBeam.lnk");
                if (File.Exists(startMenuShortcut)) File.Delete(startMenuShortcut);
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall", true))
                {
                    if (key != null) key.DeleteSubKeyTree("CrossBeam", false);
                }
            }
            catch { }

            try
            {
                string batchPath = Path.Combine(Path.GetTempPath(), "crossbeam_cleanup.cmd");
                string selfExe = Process.GetCurrentProcess().MainModule.FileName;
                File.WriteAllText(batchPath,
                    "@echo off\r\n" +
                    "ping 127.0.0.1 -n 3 > nul\r\n" +
                    "rmdir /s /q \"" + installDir + "\"\r\n" +
                    "del \"" + selfExe + "\" > nul 2>&1\r\n" +
                    "del \"%~f0\" > nul 2>&1\r\n");

                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + batchPath + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(psi);
            }
            catch { }

            MessageBox.Show("CrossBeam has been uninstalled.", "CrossBeam", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        public static string GetDefaultInstallDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "CrossBeam");
        }

        public static void StopRunningProcesses()
        {
            string[] names = new string[] { "CrossBeam.UI", "CrossBeam.Worker" };
            foreach (string name in names)
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName(name);
                    foreach (Process p in procs)
                    {
                        try
                        {
                            p.Kill();
                            p.WaitForExit(2000);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        public static void RunHiddenProcess(string file, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process p = Process.Start(psi))
            {
                if (p != null) p.WaitForExit(6000);
            }
        }

        internal sealed class ReleaseAssetInfo
        {
            public string VersionTag;
            public string FullZipUrl;
            public string FullShaUrl;
            public string PatchZipUrl;
            public string PatchShaUrl;
        }

        private static class DwmNative
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct MARGINS
            {
                public int Left, Right, Top, Bottom;
            }

            [DllImport("dwmapi.dll")]
            public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

            [DllImport("dwmapi.dll")]
            public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

            public static void TryEnableWin11RoundedCorners(IntPtr hwnd)
            {
                try
                {
                    int round = 2; /* DWMWCP_ROUND */
                    DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
                }
                catch { }
            }
        }

        private sealed class SetupWindow : Window
        {
            private readonly string _repo;
            private readonly string _localZip;
            private readonly bool _autoUpdate;

            private BitmapSource _appIconSource;
            private TextBlock _versionPill;
            private TextBlock _headingText;
            private TextBlock _introText;

            private StackPanel _optionsPage;
            private StackPanel _progressPage;
            private StackPanel _finishPage;

            private TextBox _pathBox;
            private CheckBox _chkStartup;
            private CheckBox _chkShortcuts;
            private CheckBox _chkLaunchAfter;

            private TextBlock _statusText;
            private TextBlock _pctText;
            private TextBlock _detailText;
            private Border _barTrack;
            private Border _barFill;
            private TextBlock _errorText;

            private Button _primaryBtn;
            private Button _cancelBtn;

            private bool _busy;
            private bool _finished;
            private string _installedDir;
            private long _lastUiTick;

            public SetupWindow(string repo, string localZip, bool autoUpdate)
            {
                _repo = repo;
                _localZip = localZip;
                _autoUpdate = autoUpdate;
                _installedDir = GetDefaultInstallDir();

                Title = "CrossBeam - Setup Wizard";
                Width = 532;
                Height = 382;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanMinimize;
                AllowsTransparency = false;
                Background = Brushes.White;

                try
                {
                    string selfPath = Assembly.GetExecutingAssembly().Location;
                    System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(selfPath);
                    if (ico != null)
                    {
                        _appIconSource = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                            ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        Icon = _appIconSource;
                    }
                }
                catch { }

                BuildClassicWizardUi();
                SourceInitialized += OnSourceInitialized;
                Loaded += OnLoaded;
            }

            private void OnSourceInitialized(object sender, EventArgs e)
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                DwmNative.TryEnableWin11RoundedCorners(hwnd);
            }

            private static Brush Hex(string hex)
            {
                return (SolidColorBrush)(new BrushConverter().ConvertFrom(hex));
            }

            private static Style CreateWizardButtonStyle(bool primary)
            {
                string bg = primary ? "#FF2B27F5" : "#FFF3F4F6";
                string hoverBg = primary ? "#FF1E1BD8" : "#FFE5E7EB";
                string fg = primary ? "#FFFFFFFF" : "#FF111827";
                string borderHex = primary ? "#FF2B27F5" : "#FFD1D5DB";

                Style st = new Style(typeof(Button));
                ControlTemplate tpl = new ControlTemplate(typeof(Button));

                FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
                border.Name = "bd";
                border.SetValue(Border.BackgroundProperty, Hex(bg));
                border.SetValue(Border.BorderBrushProperty, Hex(borderHex));
                border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
                border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

                FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                border.AppendChild(cp);

                tpl.VisualTree = border;

                Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Border.BackgroundProperty, Hex(hoverBg), "bd"));
                tpl.Triggers.Add(hover);

                Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
                disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5, "bd"));
                tpl.Triggers.Add(disabled);

                st.Setters.Add(new Setter(Button.TemplateProperty, tpl));
                st.Setters.Add(new Setter(Button.ForegroundProperty, Hex(fg)));
                st.Setters.Add(new Setter(Button.FontFamilyProperty, new FontFamily("Segoe UI")));
                st.Setters.Add(new Setter(Button.CursorProperty, Cursors.Hand));
                return st;
            }

            private static Style CreateWizardCheckStyle()
            {
                Style st = new Style(typeof(CheckBox));
                ControlTemplate tpl = new ControlTemplate(typeof(CheckBox));

                FrameworkElementFactory sp = new FrameworkElementFactory(typeof(StackPanel));
                sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

                FrameworkElementFactory box = new FrameworkElementFactory(typeof(Border));
                box.Name = "box";
                box.SetValue(Border.WidthProperty, 16.0);
                box.SetValue(Border.HeightProperty, 16.0);
                box.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
                box.SetValue(Border.BackgroundProperty, Brushes.White);
                box.SetValue(Border.BorderBrushProperty, Hex("#FF9CA3AF"));
                box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                box.SetValue(Border.VerticalAlignmentProperty, VerticalAlignment.Center);

                FrameworkElementFactory mark = new FrameworkElementFactory(typeof(TextBlock));
                mark.Name = "mark";
                mark.SetValue(TextBlock.TextProperty, "\u2713");
                mark.SetValue(TextBlock.FontSizeProperty, 10.5);
                mark.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
                mark.SetValue(TextBlock.ForegroundProperty, Brushes.White);
                mark.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                mark.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
                mark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
                box.AppendChild(mark);

                FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.MarginProperty, new Thickness(8, 0, 0, 0));
                cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);

                sp.AppendChild(box);
                sp.AppendChild(cp);
                tpl.VisualTree = sp;

                Trigger chk = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
                chk.Setters.Add(new Setter(Border.BackgroundProperty, Hex("#FF2B27F5"), "box"));
                chk.Setters.Add(new Setter(Border.BorderBrushProperty, Hex("#FF2B27F5"), "box"));
                chk.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "mark"));
                tpl.Triggers.Add(chk);

                st.Setters.Add(new Setter(CheckBox.TemplateProperty, tpl));
                st.Setters.Add(new Setter(CheckBox.ForegroundProperty, Hex("#FF1F2937")));
                st.Setters.Add(new Setter(CheckBox.FontFamilyProperty, new FontFamily("Segoe UI")));
                st.Setters.Add(new Setter(CheckBox.FontSizeProperty, 12.5));
                st.Setters.Add(new Setter(CheckBox.CursorProperty, Cursors.Hand));
                return st;
            }

            private void BuildClassicWizardUi()
            {
                Grid root = new Grid();
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // Top split area: Classic Left Graphic Banner + Right White Wizard Pane
                Grid topArea = new Grid();
                topArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
                topArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(topArea, 0);

                // --- LEFT BANNER PANEL (InstallShield Classic Geometry + CrossBeam App Icon) ---
                Border leftBanner = new Border();
                LinearGradientBrush bannerBg = new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#FF0F172A"),
                    (Color)ColorConverter.ConvertFromString("#FF1E3A8A"),
                    new Point(0, 0), new Point(1, 1));
                leftBanner.Background = bannerBg;
                leftBanner.ClipToBounds = true;
                Grid.SetColumn(leftBanner, 0);

                Grid bannerLayers = new Grid();

                // Decorative translucent diagonal arcs matching classic wizard artwork
                Border arc1 = new Border();
                arc1.Width = 220;
                arc1.Height = 220;
                arc1.CornerRadius = new CornerRadius(110);
                arc1.Background = Hex("#186C68FF");
                arc1.Margin = new Thickness(-80, 110, 0, -40);
                arc1.HorizontalAlignment = HorizontalAlignment.Left;
                arc1.VerticalAlignment = VerticalAlignment.Bottom;
                bannerLayers.Children.Add(arc1);

                Border arc2 = new Border();
                arc2.Width = 170;
                arc2.Height = 170;
                arc2.CornerRadius = new CornerRadius(85);
                arc2.BorderBrush = Hex("#2E38BDF8");
                arc2.BorderThickness = new Thickness(18);
                arc2.Margin = new Thickness(38, 130, -50, -30);
                arc2.HorizontalAlignment = HorizontalAlignment.Right;
                arc2.VerticalAlignment = VerticalAlignment.Bottom;
                bannerLayers.Children.Add(arc2);

                // Framed white-bordered App Icon box near top-center/right (InstallShield style)
                StackPanel bannerContent = new StackPanel();
                bannerContent.Margin = new Thickness(16, 26, 16, 18);

                Border iconFrame = new Border();
                iconFrame.Width = 64;
                iconFrame.Height = 64;
                iconFrame.Background = Brushes.White;
                iconFrame.BorderBrush = Hex("#55FFFFFF");
                iconFrame.BorderThickness = new Thickness(2);
                iconFrame.CornerRadius = new CornerRadius(10);
                iconFrame.HorizontalAlignment = HorizontalAlignment.Right;
                iconFrame.Padding = new Thickness(4);
                iconFrame.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 14,
                    ShadowDepth = 2,
                    Opacity = 0.4
                };

                if (_appIconSource != null)
                {
                    Image icoImg = new Image();
                    icoImg.Source = _appIconSource;
                    icoImg.Stretch = Stretch.Uniform;
                    RenderOptions.SetBitmapScalingMode(icoImg, BitmapScalingMode.HighQuality);
                    iconFrame.Child = icoImg;
                }
                bannerContent.Children.Add(iconFrame);

                StackPanel bannerFooter = new StackPanel();
                bannerFooter.VerticalAlignment = VerticalAlignment.Bottom;
                bannerFooter.Margin = new Thickness(16, 0, 16, 16);

                TextBlock brandWord = new TextBlock();
                brandWord.Text = "CrossBeam";
                brandWord.FontFamily = new FontFamily("Segoe UI");
                brandWord.FontSize = 15;
                brandWord.FontWeight = FontWeights.Bold;
                brandWord.Foreground = Brushes.White;
                bannerFooter.Children.Add(brandWord);

                _versionPill = new TextBlock();
                _versionPill.Text = "Version 1.1.1";
                _versionPill.FontFamily = new FontFamily("Segoe UI");
                _versionPill.FontSize = 11.5;
                _versionPill.Foreground = Hex("#FF93C5FD");
                _versionPill.Margin = new Thickness(0, 2, 0, 0);
                bannerFooter.Children.Add(_versionPill);

                bannerLayers.Children.Add(bannerContent);
                bannerLayers.Children.Add(bannerFooter);
                leftBanner.Child = bannerLayers;
                topArea.Children.Add(leftBanner);

                // --- RIGHT WHITE WIZARD PANE ---
                Border rightPane = new Border();
                rightPane.Background = Brushes.White;
                rightPane.Padding = new Thickness(26, 22, 26, 20);
                Grid.SetColumn(rightPane, 1);

                StackPanel rightMain = new StackPanel();

                _headingText = new TextBlock();
                _headingText.Text = _autoUpdate ? "Updating CrossBeam..." : "Installing CrossBeam";
                _headingText.FontFamily = new FontFamily("Segoe UI");
                _headingText.FontSize = 17.5;
                _headingText.FontWeight = FontWeights.Bold;
                _headingText.Foreground = Hex("#FF111827");
                _headingText.Margin = new Thickness(0, 0, 0, 8);
                rightMain.Children.Add(_headingText);

                _introText = new TextBlock();
                _introText.Text = _autoUpdate
                    ? "CrossBeam Setup is downloading and applying the latest app update."
                    : "CrossBeam Setup will guide you through installing the local Wi-Fi screen-edge portal on your Windows PC.";
                _introText.FontFamily = new FontFamily("Segoe UI");
                _introText.FontSize = 12.5;
                _introText.Foreground = Hex("#FF4B5563");
                _introText.TextWrapping = TextWrapping.Wrap;
                _introText.Margin = new Thickness(0, 0, 0, 18);
                rightMain.Children.Add(_introText);

                Grid bodyGrid = new Grid();
                Style chkStyle = CreateWizardCheckStyle();

                // --- PAGE 1: Options ---
                _optionsPage = new StackPanel();

                TextBlock pathLabel = new TextBlock();
                pathLabel.Text = "Destination folder:";
                pathLabel.FontFamily = new FontFamily("Segoe UI");
                pathLabel.FontSize = 12;
                pathLabel.FontWeight = FontWeights.SemiBold;
                pathLabel.Foreground = Hex("#FF374151");
                pathLabel.Margin = new Thickness(0, 0, 0, 5);
                _optionsPage.Children.Add(pathLabel);

                Grid pathGrid = new Grid();
                pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                pathGrid.Margin = new Thickness(0, 0, 0, 14);

                _pathBox = new TextBox();
                _pathBox.Text = GetDefaultInstallDir();
                _pathBox.Background = Hex("#FFF9FAFB");
                _pathBox.BorderBrush = Hex("#FFD1D5DB");
                _pathBox.BorderThickness = new Thickness(1);
                _pathBox.Foreground = Hex("#FF111827");
                _pathBox.FontFamily = new FontFamily("Segoe UI");
                _pathBox.FontSize = 11.5;
                _pathBox.Padding = new Thickness(7, 5, 7, 5);
                _pathBox.Margin = new Thickness(0, 0, 8, 0);
                _pathBox.VerticalContentAlignment = VerticalAlignment.Center;
                Grid.SetColumn(_pathBox, 0);
                pathGrid.Children.Add(_pathBox);

                Button browseBtn = new Button();
                browseBtn.Content = "Browse...";
                browseBtn.Padding = new Thickness(12, 5, 12, 5);
                browseBtn.FontSize = 12;
                browseBtn.Style = CreateWizardButtonStyle(primary: false);
                browseBtn.Click += OnBrowseClick;
                Grid.SetColumn(browseBtn, 1);
                pathGrid.Children.Add(browseBtn);
                _optionsPage.Children.Add(pathGrid);

                _chkStartup = new CheckBox();
                _chkStartup.Content = "Launch silently when Windows starts (0% idle CPU)";
                _chkStartup.IsChecked = true;
                _chkStartup.Style = chkStyle;
                _chkStartup.Margin = new Thickness(0, 0, 0, 9);
                _optionsPage.Children.Add(_chkStartup);

                _chkShortcuts = new CheckBox();
                _chkShortcuts.Content = "Create Desktop & Start Menu shortcuts";
                _chkShortcuts.IsChecked = true;
                _chkShortcuts.Style = chkStyle;
                _optionsPage.Children.Add(_chkShortcuts);

                bodyGrid.Children.Add(_optionsPage);

                // --- PAGE 2: Progress ---
                _progressPage = new StackPanel();
                _progressPage.Visibility = Visibility.Collapsed;
                _progressPage.Margin = new Thickness(0, 4, 0, 0);

                Grid statTop = new Grid();
                statTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                statTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                _statusText = new TextBlock();
                _statusText.Text = _autoUpdate ? "Checking fast delta update..." : "Preparing to install...";
                _statusText.FontFamily = new FontFamily("Segoe UI");
                _statusText.FontSize = 12.5;
                _statusText.FontWeight = FontWeights.SemiBold;
                _statusText.Foreground = Hex("#FF111827");
                Grid.SetColumn(_statusText, 0);
                statTop.Children.Add(_statusText);

                _pctText = new TextBlock();
                _pctText.Text = "0%";
                _pctText.FontFamily = new FontFamily("Segoe UI");
                _pctText.FontSize = 12;
                _pctText.FontWeight = FontWeights.SemiBold;
                _pctText.Foreground = Hex("#FF2B27F5");
                Grid.SetColumn(_pctText, 1);
                statTop.Children.Add(_pctText);

                _progressPage.Children.Add(statTop);

                _barTrack = new Border();
                _barTrack.Height = 14;
                _barTrack.CornerRadius = new CornerRadius(3);
                _barTrack.Background = Hex("#FFE5E7EB");
                _barTrack.BorderBrush = Hex("#FFD1D5DB");
                _barTrack.BorderThickness = new Thickness(1);
                _barTrack.Margin = new Thickness(0, 10, 0, 8);
                _barTrack.ClipToBounds = true;

                _barFill = new Border();
                _barFill.Height = 12;
                _barFill.Width = 0;
                _barFill.HorizontalAlignment = HorizontalAlignment.Left;
                LinearGradientBrush wizardBar = new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#FF2B27F5"),
                    (Color)ColorConverter.ConvertFromString("#FF0EA5E9"),
                    0);
                _barFill.Background = wizardBar;
                _barTrack.Child = _barFill;
                _progressPage.Children.Add(_barTrack);

                _detailText = new TextBlock();
                _detailText.Text = "Connecting to GitHub Releases...";
                _detailText.FontFamily = new FontFamily("Segoe UI");
                _detailText.FontSize = 11.5;
                _detailText.Foreground = Hex("#FF6B7280");
                _detailText.TextTrimming = TextTrimming.CharacterEllipsis;
                _progressPage.Children.Add(_detailText);

                _errorText = new TextBlock();
                _errorText.Visibility = Visibility.Collapsed;
                _errorText.FontFamily = new FontFamily("Segoe UI");
                _errorText.FontSize = 11.5;
                _errorText.Foreground = Hex("#FFDC2626");
                _errorText.TextWrapping = TextWrapping.Wrap;
                _errorText.Margin = new Thickness(0, 10, 0, 0);
                _progressPage.Children.Add(_errorText);

                bodyGrid.Children.Add(_progressPage);

                // --- PAGE 3: Finish ---
                _finishPage = new StackPanel();
                _finishPage.Visibility = Visibility.Collapsed;

                TextBlock doneTitle = new TextBlock();
                doneTitle.Text = "\u2713 CrossBeam has been installed on your computer.";
                doneTitle.FontFamily = new FontFamily("Segoe UI");
                doneTitle.FontSize = 13.5;
                doneTitle.FontWeight = FontWeights.SemiBold;
                doneTitle.Foreground = Hex("#FF059669");
                doneTitle.TextWrapping = TextWrapping.Wrap;
                doneTitle.Margin = new Thickness(0, 0, 0, 14);
                _finishPage.Children.Add(doneTitle);

                _chkLaunchAfter = new CheckBox();
                _chkLaunchAfter.Content = "Launch CrossBeam now";
                _chkLaunchAfter.IsChecked = true;
                _chkLaunchAfter.Style = chkStyle;
                _finishPage.Children.Add(_chkLaunchAfter);

                bodyGrid.Children.Add(_finishPage);

                rightMain.Children.Add(bodyGrid);
                rightPane.Child = rightMain;
                topArea.Children.Add(rightPane);
                root.Children.Add(topArea);

                // --- BOTTOM CLASSIC WIZARD FOOTER BAR ---
                Border footerBar = new Border();
                footerBar.Background = Hex("#FFF3F4F6");
                footerBar.BorderBrush = Hex("#FFE5E7EB");
                footerBar.BorderThickness = new Thickness(0, 1, 0, 0);
                footerBar.Padding = new Thickness(18, 12, 18, 12);
                Grid.SetRow(footerBar, 1);

                Grid footerGrid = new Grid();
                footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock legalTxt = new TextBlock();
                legalTxt.Text = "CrossBeam Setup";
                legalTxt.FontFamily = new FontFamily("Segoe UI");
                legalTxt.FontSize = 11.5;
                legalTxt.Foreground = Hex("#FF9CA3AF");
                legalTxt.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(legalTxt, 0);
                footerGrid.Children.Add(legalTxt);

                StackPanel btnRow = new StackPanel();
                btnRow.Orientation = Orientation.Horizontal;
                Grid.SetColumn(btnRow, 1);

                _primaryBtn = new Button();
                _primaryBtn.Content = _autoUpdate ? "Update" : "Install";
                _primaryBtn.MinWidth = 86;
                _primaryBtn.Padding = new Thickness(16, 6, 16, 6);
                _primaryBtn.FontSize = 12.5;
                _primaryBtn.FontWeight = FontWeights.SemiBold;
                _primaryBtn.Style = CreateWizardButtonStyle(primary: true);
                _primaryBtn.Margin = new Thickness(0, 0, 8, 0);
                _primaryBtn.Click += OnPrimaryClick;
                btnRow.Children.Add(_primaryBtn);

                _cancelBtn = new Button();
                _cancelBtn.Content = "Cancel";
                _cancelBtn.MinWidth = 82;
                _cancelBtn.Padding = new Thickness(16, 6, 16, 6);
                _cancelBtn.FontSize = 12.5;
                _cancelBtn.Style = CreateWizardButtonStyle(primary: false);
                _cancelBtn.Click += delegate { if (!_busy) Close(); };
                btnRow.Children.Add(_cancelBtn);

                footerGrid.Children.Add(btnRow);
                footerBar.Child = footerGrid;
                root.Children.Add(footerBar);

                Content = root;
            }

            private void OnLoaded(object sender, RoutedEventArgs e)
            {
                if (_autoUpdate)
                    BeginInstall();
            }

            private void OnBrowseClick(object sender, RoutedEventArgs e)
            {
                using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dlg.Description = "Choose install folder";
                    dlg.SelectedPath = string.IsNullOrWhiteSpace(_pathBox.Text) ? GetDefaultInstallDir() : _pathBox.Text;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                    {
                        string chosen = dlg.SelectedPath.Trim();
                        if (!chosen.EndsWith("\\CrossBeam", StringComparison.OrdinalIgnoreCase))
                            chosen = Path.Combine(chosen, "CrossBeam");
                        _pathBox.Text = chosen;
                    }
                }
            }

            private void OnPrimaryClick(object sender, RoutedEventArgs e)
            {
                if (_finished)
                {
                    LaunchInstalledUi();
                    Close();
                    return;
                }
                BeginInstall();
            }

            private void LaunchInstalledUi()
            {
                if (_chkLaunchAfter == null || _chkLaunchAfter.IsChecked == true)
                {
                    string uiExe = Path.Combine(_installedDir, "CrossBeam.UI.exe");
                    if (File.Exists(uiExe))
                        Process.Start(new ProcessStartInfo(uiExe) { UseShellExecute = true, WorkingDirectory = _installedDir });
                }
            }

            private bool CanUseDeltaPatch(string targetDir)
            {
                try
                {
                    string coreClr = Path.Combine(targetDir, "coreclr.dll");
                    string wasdk = Path.Combine(targetDir, "Microsoft.ui.xaml.dll");
                    if (!File.Exists(coreClr) || !File.Exists(wasdk))
                        return false;

                    string rtFile = Path.Combine(targetDir, ".runtime-id");
                    if (File.Exists(rtFile))
                        return string.Equals(File.ReadAllText(rtFile).Trim(), RuntimeStamp, StringComparison.Ordinal);

                    string deps = Path.Combine(targetDir, "CrossBeam.UI.deps.json");
                    if (File.Exists(deps))
                    {
                        string text = File.ReadAllText(deps);
                        return text.Contains("net10.0") && text.Contains("Microsoft.WindowsAppSDK/2.3.1");
                    }
                    return false;
                }
                catch
                {
                    return false;
                }
            }

            private async void BeginInstall()
            {
                if (_busy) return;
                _busy = true;

                _installedDir = string.IsNullOrWhiteSpace(_pathBox.Text) ? GetDefaultInstallDir() : _pathBox.Text.Trim();
                bool addStartup = _chkStartup.IsChecked == true;
                bool addShortcuts = _chkShortcuts.IsChecked == true;

                _optionsPage.Visibility = Visibility.Collapsed;
                _finishPage.Visibility = Visibility.Collapsed;
                _progressPage.Visibility = Visibility.Visible;
                _errorText.Visibility = Visibility.Collapsed;
                _headingText.Text = _autoUpdate ? "Updating CrossBeam" : "Installing CrossBeam";

                _primaryBtn.IsEnabled = false;
                _cancelBtn.IsEnabled = false;

                try
                {
                    string zipPath = _localZip;
                    string expectedSha = null;
                    string versionLabel = "1.1.1";
                    bool isDeltaPatch = false;

                    if (string.IsNullOrEmpty(zipPath))
                    {
                        SetProgress("Checking release...", 8, "github.com/" + _repo, force: true);
                        ReleaseAssetInfo release = await FetchLatestReleaseAsync(_repo);

                        if (!string.IsNullOrEmpty(release.VersionTag))
                        {
                            versionLabel = release.VersionTag;
                            _versionPill.Text = "Version " + versionLabel.TrimStart('v', 'V');
                        }

                        bool hasLocalRuntime = CanUseDeltaPatch(_installedDir);
                        isDeltaPatch = hasLocalRuntime && !string.IsNullOrEmpty(release.PatchZipUrl);

                        string chosenUrl = isDeltaPatch ? release.PatchZipUrl : release.FullZipUrl;
                        string chosenShaUrl = isDeltaPatch ? release.PatchShaUrl : release.FullShaUrl;

                        if (string.IsNullOrEmpty(chosenUrl))
                            throw new InvalidOperationException("Release archive not found on GitHub Releases.");

                        string tempZip = Path.Combine(Path.GetTempPath(), "CrossBeam-" + Guid.NewGuid().ToString("N") + ".zip");
                        await DownloadFileFastAsync(chosenUrl, tempZip, isDeltaPatch ? "Downloading fast delta patch..." : "Downloading CrossBeam...");
                        zipPath = tempZip;

                        if (!string.IsNullOrEmpty(chosenShaUrl))
                            expectedSha = await TryDownloadShaAsync(chosenShaUrl);
                    }

                    if (!string.IsNullOrEmpty(expectedSha))
                    {
                        SetProgress("Verifying checksum...", 84, "SHA-256 verification", force: true);
                        string actualSha = await Task.Run(delegate { return ComputeSha256(zipPath); });
                        if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Archive failed SHA-256 checksum.");
                    }

                    SetProgress("Updating files...", 88, isDeltaPatch ? "Applying changed app files only" : _installedDir, force: true);
                    int updatedFiles = await Task.Run(delegate
                    {
                        StopRunningProcesses();
                        return ExtractChangedOnly(zipPath, _installedDir, isDeltaPatch);
                    });

                    SetProgress("Finishing setup...", 97, string.Format("{0} file(s) updated", updatedFiles), force: true);
                    await Task.Run(delegate
                    {
                        string uiExe = Path.Combine(_installedDir, "CrossBeam.UI.exe");
                        string workerExe = Path.Combine(_installedDir, "CrossBeam.Worker.exe");
                        string iconPath = Path.Combine(_installedDir, "app.ico");

                        if (addStartup && File.Exists(workerExe))
                        {
                            string psCmd =
                                "$a = New-ScheduledTaskAction -Execute '" + workerExe.Replace("'", "''") + "'; " +
                                "$t = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME; " +
                                "$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero); " +
                                "Register-ScheduledTask -TaskPath '\\CrossBeam\\' -TaskName 'CrossBeamWorker' -Action $a -Trigger $t -Settings $s -Force | Out-Null";
                            RunHiddenProcess("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + psCmd.Replace("\"", "\\\"") + "\"");
                        }

                        if (addShortcuts && File.Exists(uiExe))
                        {
                            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                            CreateShortcut(Path.Combine(programs, "CrossBeam.lnk"), uiExe, iconPath, "CrossBeam Portal");

                            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                            CreateShortcut(Path.Combine(desktop, "CrossBeam.lnk"), uiExe, iconPath, "CrossBeam Portal");
                        }

                        string selfSrc = Process.GetCurrentProcess().MainModule.FileName;
                        string setupDest = Path.Combine(_installedDir, "CrossBeamSetup.exe");
                        try
                        {
                            if (!string.Equals(selfSrc, setupDest, StringComparison.OrdinalIgnoreCase))
                                File.Copy(selfSrc, setupDest, true);
                        }
                        catch { }

                        RegisterUninstaller(versionLabel, _installedDir, setupDest, iconPath);
                    });

                    try
                    {
                        if (string.IsNullOrEmpty(_localZip) && File.Exists(zipPath))
                            File.Delete(zipPath);
                    }
                    catch { }

                    SetProgress("Complete", 100, isDeltaPatch ? "Fast delta update applied" : "Installed", force: true);

                    _busy = false;
                    _finished = true;

                    if (_autoUpdate)
                    {
                        await Task.Delay(200);
                        LaunchInstalledUi();
                        Close();
                        return;
                    }

                    _headingText.Text = "Installation Complete";
                    _introText.Text = "CrossBeam is ready. Scan the QR code on the Home tab once to link your phone.";
                    _progressPage.Visibility = Visibility.Collapsed;
                    _finishPage.Visibility = Visibility.Visible;
                    _primaryBtn.Content = "Finish";
                    _primaryBtn.IsEnabled = true;
                    _cancelBtn.Visibility = Visibility.Collapsed;
                }
                catch (Exception ex)
                {
                    _busy = false;
                    _headingText.Text = "Setup Interrupted";
                    _introText.Text = "Setup encountered an issue and could not finish.";
                    _primaryBtn.Content = "Retry";
                    _primaryBtn.IsEnabled = true;
                    _cancelBtn.IsEnabled = true;
                    SetProgress("Could not finish setup", 0, "Check connection and retry", force: true);
                    _errorText.Text = ex.Message;
                    _errorText.Visibility = Visibility.Visible;
                }
            }

            private void SetProgress(string status, double pct, string detail, bool force)
            {
                long now = Environment.TickCount;
                if (!force && (now - _lastUiTick) < 45)
                    return;
                _lastUiTick = now;

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _statusText.Text = status;
                    _pctText.Text = string.Format("{0:0}%", pct);
                    _detailText.Text = detail;

                    double trackW = _barTrack.ActualWidth > 10 ? _barTrack.ActualWidth : 300.0;
                    double targetW = Math.Max(0.0, Math.Min(trackW, trackW * (pct / 100.0)));

                    DoubleAnimation anim = new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(120));
                    QuadraticEase ease = new QuadraticEase();
                    ease.EasingMode = EasingMode.EaseOut;
                    anim.EasingFunction = ease;
                    _barFill.BeginAnimation(FrameworkElement.WidthProperty, anim);
                }));
            }

            private static async Task<ReleaseAssetInfo> FetchLatestReleaseAsync(string repo)
            {
                try
                {
                    using (HttpClient http = new HttpClient())
                    {
                        http.Timeout = TimeSpan.FromSeconds(10);
                        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CrossBeamSetup/1.0.0");
                        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                        string json = await http.GetStringAsync("https://api.github.com/repos/" + repo + "/releases/latest");
                        ReleaseAssetInfo parsed = ParseReleaseJson(json);
                        if (parsed != null && !string.IsNullOrEmpty(parsed.FullZipUrl))
                            return parsed;
                    }
                }
                catch { }

                ReleaseAssetInfo fallback = new ReleaseAssetInfo();
                fallback.VersionTag = "1.1.1";
                fallback.FullZipUrl = "https://github.com/" + repo + "/releases/latest/download/" + FullZipName;
                fallback.FullShaUrl = "https://github.com/" + repo + "/releases/latest/download/" + FullZipName + ".sha256";
                fallback.PatchZipUrl = "https://github.com/" + repo + "/releases/latest/download/" + PatchZipName;
                fallback.PatchShaUrl = "https://github.com/" + repo + "/releases/latest/download/" + PatchZipName + ".sha256";
                return fallback;
            }

            private static ReleaseAssetInfo ParseReleaseJson(string json)
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                if (root == null) return null;

                ReleaseAssetInfo info = new ReleaseAssetInfo();
                if (root.ContainsKey("tag_name") && root["tag_name"] != null)
                    info.VersionTag = root["tag_name"].ToString();

                if (root.ContainsKey("assets") && root["assets"] is IEnumerable)
                {
                    foreach (object obj in (IEnumerable)root["assets"])
                    {
                        Dictionary<string, object> a = obj as Dictionary<string, object>;
                        if (a == null) continue;
                        string name = a.ContainsKey("name") && a["name"] != null ? a["name"].ToString() : "";
                        string dl = a.ContainsKey("browser_download_url") && a["browser_download_url"] != null ? a["browser_download_url"].ToString() : "";
                        if (string.Equals(name, FullZipName, StringComparison.OrdinalIgnoreCase)) info.FullZipUrl = dl;
                        else if (string.Equals(name, FullZipName + ".sha256", StringComparison.OrdinalIgnoreCase)) info.FullShaUrl = dl;
                        else if (string.Equals(name, PatchZipName, StringComparison.OrdinalIgnoreCase)) info.PatchZipUrl = dl;
                        else if (string.Equals(name, PatchZipName + ".sha256", StringComparison.OrdinalIgnoreCase)) info.PatchShaUrl = dl;
                    }
                }
                return info;
            }

            private async Task DownloadFileFastAsync(string url, string destPath, string statusLabel)
            {
                using (HttpClient http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromMinutes(10);
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CrossBeamSetup/1.0.0");

                    using (HttpResponseMessage resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                    {
                        resp.EnsureSuccessStatusCode();
                        long total = resp.Content.Headers.ContentLength.HasValue ? resp.Content.Headers.ContentLength.Value : -1;
                        long readTotal = 0;
                        DateTime start = DateTime.UtcNow;

                        using (Stream src = await resp.Content.ReadAsStreamAsync())
                        using (FileStream fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, useAsync: true))
                        {
                            byte[] buf = new byte[262144];
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length)) > 0)
                            {
                                await fs.WriteAsync(buf, 0, n);
                                readTotal += n;

                                double elapsed = Math.Max(0.12, (DateTime.UtcNow - start).TotalSeconds);
                                double mbps = (readTotal / 1048576.0) / elapsed;
                                double pct = total > 0 ? 10.0 + (70.0 * readTotal / total) : 45.0;
                                string detail = total > 0
                                    ? string.Format("{0:F1} / {1:F1} MB  \u2022  {2:F1} MB/s", readTotal / 1048576.0, total / 1048576.0, mbps)
                                    : string.Format("{0:F1} MB  \u2022  {1:F1} MB/s", readTotal / 1048576.0, mbps);
                                SetProgress(statusLabel, pct, detail, force: false);
                            }
                        }
                    }
                }
            }

            private static async Task<string> TryDownloadShaAsync(string url)
            {
                try
                {
                    using (HttpClient http = new HttpClient())
                    {
                        http.Timeout = TimeSpan.FromSeconds(10);
                        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CrossBeamSetup/1.0.0");
                        string raw = await http.GetStringAsync(url);
                        if (string.IsNullOrWhiteSpace(raw)) return null;
                        string[] parts = raw.Trim().Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        return parts.Length > 0 ? parts[0].Trim() : null;
                    }
                }
                catch { return null; }
            }

            private static string ComputeSha256(string path)
            {
                using (SHA256 sha = SHA256.Create())
                using (FileStream fs = File.OpenRead(path))
                {
                    byte[] hash = sha.ComputeHash(fs);
                    StringBuilder sb = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                    return sb.ToString();
                }
            }

            private static int ExtractChangedOnly(string zipPath, string targetDir, bool isDeltaPatch)
            {
                Directory.CreateDirectory(targetDir);
                int updatedCount = 0;
                HashSet<string> createdDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                byte[] copyBuf = new byte[262144];

                using (ZipArchive archive = ZipFile.OpenRead(zipPath))
                {
                    string fullTarget = Path.GetFullPath(targetDir);
                    if (!fullTarget.EndsWith(Path.DirectorySeparatorChar.ToString()))
                        fullTarget += Path.DirectorySeparatorChar;

                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name))
                            continue;

                        string dest = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                        if (!dest.StartsWith(fullTarget, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (File.Exists(dest))
                        {
                            FileInfo existing = new FileInfo(dest);
                            if (existing.Length == entry.Length)
                            {
                                if (!isDeltaPatch && !entry.Name.StartsWith("CrossBeam", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                if (AreStreamAndFileIdentical(entry, dest))
                                    continue;
                            }
                        }

                        string dir = Path.GetDirectoryName(dest);
                        if (createdDirs.Add(dir))
                            Directory.CreateDirectory(dir);

                        using (Stream src = entry.Open())
                        using (FileStream dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 262144))
                        {
                            int n;
                            while ((n = src.Read(copyBuf, 0, copyBuf.Length)) > 0)
                                dst.Write(copyBuf, 0, n);
                        }
                        updatedCount++;
                    }
                }

                return updatedCount;
            }

            private static bool AreStreamAndFileIdentical(ZipArchiveEntry entry, string diskPath)
            {
                try
                {
                    byte[] hashEntry;
                    using (SHA256 sha = SHA256.Create())
                    using (Stream s = entry.Open())
                        hashEntry = sha.ComputeHash(s);

                    byte[] hashDisk;
                    using (SHA256 sha = SHA256.Create())
                    using (FileStream fs = File.OpenRead(diskPath))
                        hashDisk = sha.ComputeHash(fs);

                    if (hashEntry.Length != hashDisk.Length) return false;
                    for (int i = 0; i < hashEntry.Length; i++)
                        if (hashEntry[i] != hashDisk[i]) return false;
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            private static void CreateShortcut(string lnkPath, string targetExe, string iconPath, string description)
            {
                try
                {
                    Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType == null) return;
                    object shell = Activator.CreateInstance(shellType);
                    object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                    Type scType = shortcut.GetType();
                    scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetExe });
                    scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(targetExe) });
                    scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
                    if (File.Exists(iconPath))
                        scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconPath + ",0" });
                    scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                }
                catch { }
            }

            private static void RegisterUninstaller(string version, string installDir, string setupExe, string iconPath)
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\CrossBeam"))
                    {
                        if (key == null) return;
                        key.SetValue("DisplayName", "CrossBeam");
                        key.SetValue("DisplayVersion", version.TrimStart('v', 'V'));
                        key.SetValue("Publisher", "CrossBeam Open Source");
                        key.SetValue("InstallLocation", installDir);
                        key.SetValue("UninstallString", "\"" + setupExe + "\" --uninstall");
                        key.SetValue("DisplayIcon", File.Exists(iconPath) ? iconPath : Path.Combine(installDir, "CrossBeam.UI.exe"));
                        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    }
                }
                catch { }
            }
        }
    }
}
