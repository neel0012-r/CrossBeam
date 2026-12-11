using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("CrossBeam Setup")]
[assembly: AssemblyProduct("CrossBeam")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace CrossBeam.Installer
{
    public sealed class SetupApp
    {
        private const string DefaultRepo = "neel0012-r/CrossBeam";
        private const string ZipAssetName = "CrossBeam-win-x64.zip";

        [STAThread]
        public static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;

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
                "Are you sure you want to uninstall CrossBeam from this computer?\nYour transferred files in the Downloads folder will not be deleted.",
                "Uninstall CrossBeam",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;

            StopRunningProcesses();

            try
            {
                RunHiddenProcess("schtasks.exe", "/Delete /TN \"\\CrossBeam\\CrossBeamWorker\" /F");
            }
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

            MessageBox.Show("CrossBeam has been removed from your computer.", "CrossBeam Uninstall", MessageBoxButton.OK, MessageBoxImage.Information);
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
                            p.WaitForExit(3000);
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
                if (p != null) p.WaitForExit(8000);
            }
        }

        internal sealed class ReleaseAssetInfo
        {
            public string VersionTag;
            public string ZipUrl;
            public string Sha256Url;
        }

        private sealed class SetupWindow : Window
        {
            private readonly string _repo;
            private readonly string _localZip;
            private readonly bool _autoUpdate;

            private BitmapSource _appIconSource;
            private TextBlock _headerTitle;
            private TextBlock _headerSubtitle;

            private StackPanel _optionsPage;
            private StackPanel _progressPage;
            private StackPanel _finishPage;

            private TextBox _pathBox;
            private Button _browseBtn;
            private CheckBox _chkStartup;
            private CheckBox _chkDesktop;
            private CheckBox _chkStartMenu;
            private CheckBox _chkLaunchAfter;

            private TextBlock _statusText;
            private ProgressBar _progressBar;
            private TextBlock _progressDetail;
            private TextBlock _errorBanner;

            private Button _primaryBtn;
            private Button _cancelBtn;

            private bool _busy;
            private bool _finished;
            private string _installedDir;

            public SetupWindow(string repo, string localZip, bool autoUpdate)
            {
                _repo = repo;
                _localZip = localZip;
                _autoUpdate = autoUpdate;
                _installedDir = GetDefaultInstallDir();

                Title = "CrossBeam Setup";
                Width = 520;
                Height = 400;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanMinimize;
                Background = HexBrush("#FFF3F4F6");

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

                BuildOfficialWizardUi();
                Loaded += OnLoaded;
            }

            private static Brush HexBrush(string hex)
            {
                return (SolidColorBrush)(new BrushConverter().ConvertFrom(hex));
            }

            private void BuildOfficialWizardUi()
            {
                Grid root = new Grid();
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // 1. Official Top White Header Banner
                Border headerBorder = new Border();
                headerBorder.Background = Brushes.White;
                headerBorder.BorderBrush = HexBrush("#FFE2E8F0");
                headerBorder.BorderThickness = new Thickness(0, 0, 0, 1);
                headerBorder.Padding = new Thickness(22, 16, 22, 16);

                Grid headerGrid = new Grid();
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel headerText = new StackPanel();
                headerText.VerticalAlignment = VerticalAlignment.Center;

                _headerTitle = new TextBlock();
                _headerTitle.Text = _autoUpdate ? "Updating CrossBeam" : "Install CrossBeam";
                _headerTitle.FontSize = 17;
                _headerTitle.FontWeight = FontWeights.SemiBold;
                _headerTitle.Foreground = HexBrush("#FF0F172A");

                _headerSubtitle = new TextBlock();
                _headerSubtitle.Text = "Version 1.0.0 · Local Wi-Fi Screen-Edge Portal";
                _headerSubtitle.FontSize = 12;
                _headerSubtitle.Foreground = HexBrush("#FF475569");
                _headerSubtitle.Margin = new Thickness(0, 3, 0, 0);

                headerText.Children.Add(_headerTitle);
                headerText.Children.Add(_headerSubtitle);
                Grid.SetColumn(headerText, 0);
                headerGrid.Children.Add(headerText);

                if (_appIconSource != null)
                {
                    Image logoImg = new Image();
                    logoImg.Source = _appIconSource;
                    logoImg.Width = 44;
                    logoImg.Height = 44;
                    RenderOptions.SetBitmapScalingMode(logoImg, BitmapScalingMode.HighQuality);
                    Grid.SetColumn(logoImg, 1);
                    headerGrid.Children.Add(logoImg);
                }

                headerBorder.Child = headerGrid;
                Grid.SetRow(headerBorder, 0);
                root.Children.Add(headerBorder);

                // 2. Clean White/Light-Gray Main Body
                Border bodyHost = new Border();
                bodyHost.Background = HexBrush("#FFF8FAFC");
                bodyHost.Padding = new Thickness(22, 18, 22, 16);

                Grid bodyGrid = new Grid();

                // --- PAGE 1: Options & Location ---
                _optionsPage = new StackPanel();

                TextBlock intro = new TextBlock();
                intro.Text = "Setup will download and install CrossBeam on your computer. Click Install to continue.";
                intro.FontSize = 12.5;
                intro.Foreground = HexBrush("#FF334155");
                intro.TextWrapping = TextWrapping.Wrap;
                intro.Margin = new Thickness(0, 0, 0, 14);
                _optionsPage.Children.Add(intro);

                Border groupBox = new Border();
                groupBox.Background = Brushes.White;
                groupBox.BorderBrush = HexBrush("#FFCBD5E1");
                groupBox.BorderThickness = new Thickness(1);
                groupBox.CornerRadius = new CornerRadius(4);
                groupBox.Padding = new Thickness(14);

                StackPanel groupStack = new StackPanel();

                TextBlock destLbl = new TextBlock();
                destLbl.Text = "Destination folder";
                destLbl.FontSize = 12;
                destLbl.FontWeight = FontWeights.SemiBold;
                destLbl.Foreground = HexBrush("#FF1E293B");
                destLbl.Margin = new Thickness(0, 0, 0, 6);
                groupStack.Children.Add(destLbl);

                Grid pathRow = new Grid();
                pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                _pathBox = new TextBox();
                _pathBox.Text = GetDefaultInstallDir();
                _pathBox.Padding = new Thickness(8, 5, 8, 5);
                _pathBox.FontSize = 12;
                _pathBox.VerticalContentAlignment = VerticalAlignment.Center;
                _pathBox.BorderBrush = HexBrush("#FFCBD5E1");
                Grid.SetColumn(_pathBox, 0);
                pathRow.Children.Add(_pathBox);

                _browseBtn = new Button();
                _browseBtn.Content = "Browse...";
                _browseBtn.Padding = new Thickness(12, 5, 12, 5);
                _browseBtn.Margin = new Thickness(8, 0, 0, 0);
                _browseBtn.Background = HexBrush("#FFF1F5F9");
                _browseBtn.BorderBrush = HexBrush("#FFCBD5E1");
                _browseBtn.Foreground = HexBrush("#FF0F172A");
                _browseBtn.Click += OnBrowseClick;
                Grid.SetColumn(_browseBtn, 1);
                pathRow.Children.Add(_browseBtn);

                groupStack.Children.Add(pathRow);

                _chkStartup = new CheckBox();
                _chkStartup.Content = "Launch CrossBeam automatically when Windows starts";
                _chkStartup.IsChecked = true;
                _chkStartup.FontSize = 12;
                _chkStartup.Foreground = HexBrush("#FF1E293B");
                _chkStartup.Margin = new Thickness(0, 14, 0, 6);
                groupStack.Children.Add(_chkStartup);

                _chkDesktop = new CheckBox();
                _chkDesktop.Content = "Create a Desktop shortcut";
                _chkDesktop.IsChecked = true;
                _chkDesktop.FontSize = 12;
                _chkDesktop.Foreground = HexBrush("#FF1E293B");
                _chkDesktop.Margin = new Thickness(0, 0, 0, 6);
                groupStack.Children.Add(_chkDesktop);

                _chkStartMenu = new CheckBox();
                _chkStartMenu.Content = "Create a Start Menu shortcut";
                _chkStartMenu.IsChecked = true;
                _chkStartMenu.FontSize = 12;
                _chkStartMenu.Foreground = HexBrush("#FF1E293B");
                groupStack.Children.Add(_chkStartMenu);

                groupBox.Child = groupStack;
                _optionsPage.Children.Add(groupBox);

                TextBlock footerHint = new TextBlock();
                footerHint.Text = "Downloads the latest verified release from github.com/" + _repo;
                footerHint.FontSize = 11.5;
                footerHint.Foreground = HexBrush("#FF64748B");
                footerHint.Margin = new Thickness(0, 10, 0, 0);
                _optionsPage.Children.Add(footerHint);

                bodyGrid.Children.Add(_optionsPage);

                // --- PAGE 2: Installing Progress ---
                _progressPage = new StackPanel();
                _progressPage.Visibility = Visibility.Collapsed;
                _progressPage.VerticalAlignment = VerticalAlignment.Center;

                _statusText = new TextBlock();
                _statusText.Text = "Preparing installation...";
                _statusText.FontSize = 13;
                _statusText.FontWeight = FontWeights.SemiBold;
                _statusText.Foreground = HexBrush("#FF0F172A");
                _statusText.TextWrapping = TextWrapping.Wrap;
                _statusText.Margin = new Thickness(0, 0, 0, 10);
                _progressPage.Children.Add(_statusText);

                _progressBar = new ProgressBar();
                _progressBar.Height = 18;
                _progressBar.Minimum = 0;
                _progressBar.Maximum = 100;
                _progressBar.Value = 0;
                _progressBar.Background = HexBrush("#FFE2E8F0");
                _progressBar.Foreground = HexBrush("#FF0067C0");
                _progressBar.BorderBrush = HexBrush("#FFCBD5E1");
                _progressBar.BorderThickness = new Thickness(1);
                _progressPage.Children.Add(_progressBar);

                _progressDetail = new TextBlock();
                _progressDetail.Text = "Connecting to GitHub Releases...";
                _progressDetail.FontSize = 11.5;
                _progressDetail.Foreground = HexBrush("#FF475569");
                _progressDetail.Margin = new Thickness(0, 8, 0, 0);
                _progressPage.Children.Add(_progressDetail);

                _errorBanner = new TextBlock();
                _errorBanner.Visibility = Visibility.Collapsed;
                _errorBanner.FontSize = 12;
                _errorBanner.Foreground = HexBrush("#FFB91C1C");
                _errorBanner.TextWrapping = TextWrapping.Wrap;
                _errorBanner.Margin = new Thickness(0, 14, 0, 0);
                _progressPage.Children.Add(_errorBanner);

                bodyGrid.Children.Add(_progressPage);

                // --- PAGE 3: Finish ---
                _finishPage = new StackPanel();
                _finishPage.Visibility = Visibility.Collapsed;
                _finishPage.VerticalAlignment = VerticalAlignment.Center;

                TextBlock doneTitle = new TextBlock();
                doneTitle.Text = "Completing the CrossBeam Setup Wizard";
                doneTitle.FontSize = 15;
                doneTitle.FontWeight = FontWeights.SemiBold;
                doneTitle.Foreground = HexBrush("#FF0F172A");
                doneTitle.Margin = new Thickness(0, 0, 0, 8);
                _finishPage.Children.Add(doneTitle);

                TextBlock doneDesc = new TextBlock();
                doneDesc.Text = "CrossBeam has been installed on your computer. Click Finish to close Setup.";
                doneDesc.FontSize = 12.5;
                doneDesc.Foreground = HexBrush("#FF334155");
                doneDesc.TextWrapping = TextWrapping.Wrap;
                doneDesc.Margin = new Thickness(0, 0, 0, 18);
                _finishPage.Children.Add(doneDesc);

                _chkLaunchAfter = new CheckBox();
                _chkLaunchAfter.Content = "Launch CrossBeam";
                _chkLaunchAfter.IsChecked = true;
                _chkLaunchAfter.FontSize = 12.5;
                _chkLaunchAfter.Foreground = HexBrush("#FF0F172A");
                _finishPage.Children.Add(_chkLaunchAfter);

                bodyGrid.Children.Add(_finishPage);

                bodyHost.Child = bodyGrid;
                Grid.SetRow(bodyHost, 1);
                root.Children.Add(bodyHost);

                // 3. Official Bottom Wizard Button Bar
                Border footerBorder = new Border();
                footerBorder.Background = HexBrush("#FFF1F5F9");
                footerBorder.BorderBrush = HexBrush("#FFE2E8F0");
                footerBorder.BorderThickness = new Thickness(0, 1, 0, 0);
                footerBorder.Padding = new Thickness(22, 12, 22, 12);

                StackPanel btnRow = new StackPanel();
                btnRow.Orientation = Orientation.Horizontal;
                btnRow.HorizontalAlignment = HorizontalAlignment.Right;

                _primaryBtn = new Button();
                _primaryBtn.Content = _autoUpdate ? "Update" : "Install";
                _primaryBtn.MinWidth = 88;
                _primaryBtn.Padding = new Thickness(16, 6, 16, 6);
                _primaryBtn.FontSize = 12.5;
                _primaryBtn.FontWeight = FontWeights.SemiBold;
                _primaryBtn.Background = HexBrush("#FF0067C0");
                _primaryBtn.Foreground = Brushes.White;
                _primaryBtn.BorderBrush = HexBrush("#FF005A9E");
                _primaryBtn.BorderThickness = new Thickness(1);
                _primaryBtn.Cursor = Cursors.Hand;
                _primaryBtn.Click += OnPrimaryClick;
                btnRow.Children.Add(_primaryBtn);

                _cancelBtn = new Button();
                _cancelBtn.Content = "Cancel";
                _cancelBtn.MinWidth = 84;
                _cancelBtn.Padding = new Thickness(14, 6, 14, 6);
                _cancelBtn.FontSize = 12.5;
                _cancelBtn.Margin = new Thickness(8, 0, 0, 0);
                _cancelBtn.Background = Brushes.White;
                _cancelBtn.Foreground = HexBrush("#FF0F172A");
                _cancelBtn.BorderBrush = HexBrush("#FFCBD5E1");
                _cancelBtn.BorderThickness = new Thickness(1);
                _cancelBtn.Cursor = Cursors.Hand;
                _cancelBtn.Click += delegate { if (!_busy) Close(); };
                btnRow.Children.Add(_cancelBtn);

                footerBorder.Child = btnRow;
                Grid.SetRow(footerBorder, 2);
                root.Children.Add(footerBorder);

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
                    dlg.Description = "Choose where to install CrossBeam";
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
                    if (_chkLaunchAfter.IsChecked == true)
                    {
                        string uiExe = Path.Combine(_installedDir, "CrossBeam.UI.exe");
                        if (File.Exists(uiExe))
                            Process.Start(new ProcessStartInfo(uiExe) { UseShellExecute = true, WorkingDirectory = _installedDir });
                    }
                    Close();
                    return;
                }
                BeginInstall();
            }

            private async void BeginInstall()
            {
                if (_busy) return;
                _busy = true;

                _installedDir = string.IsNullOrWhiteSpace(_pathBox.Text) ? GetDefaultInstallDir() : _pathBox.Text.Trim();
                bool addStartup = _chkStartup.IsChecked == true;
                bool addDesktop = _chkDesktop.IsChecked == true;
                bool addStartMenu = _chkStartMenu.IsChecked == true;

                _optionsPage.Visibility = Visibility.Collapsed;
                _finishPage.Visibility = Visibility.Collapsed;
                _progressPage.Visibility = Visibility.Visible;
                _errorBanner.Visibility = Visibility.Collapsed;

                _headerTitle.Text = _autoUpdate ? "Updating CrossBeam" : "Installing CrossBeam";
                _primaryBtn.IsEnabled = false;
                _cancelBtn.IsEnabled = false;

                try
                {
                    string zipPath = _localZip;
                    string expectedSha = null;
                    string versionLabel = "1.0.0";

                    if (string.IsNullOrEmpty(zipPath))
                    {
                        SetProgress("Checking latest release on GitHub...", 8, "github.com/" + _repo);
                        ReleaseAssetInfo release = await FetchLatestReleaseAsync(_repo);
                        if (release == null || string.IsNullOrEmpty(release.ZipUrl))
                        {
                            throw new InvalidOperationException(
                                "Could not find " + ZipAssetName + " in GitHub Releases for " + _repo + ".");
                        }

                        versionLabel = string.IsNullOrEmpty(release.VersionTag) ? "1.0.0" : release.VersionTag;
                        _headerSubtitle.Text = "Version " + versionLabel.TrimStart('v', 'V') + " · Local Wi-Fi Screen-Edge Portal";

                        string tempZip = Path.Combine(Path.GetTempPath(), "CrossBeam-" + Guid.NewGuid().ToString("N") + ".zip");
                        await DownloadFileWithProgressAsync(release.ZipUrl, tempZip);
                        zipPath = tempZip;

                        if (!string.IsNullOrEmpty(release.Sha256Url))
                            expectedSha = await TryDownloadShaAsync(release.Sha256Url);
                    }

                    if (!string.IsNullOrEmpty(expectedSha))
                    {
                        SetProgress("Verifying SHA-256 package checksum...", 84, "Integrity check");
                        string actualSha = await Task.Run(delegate { return ComputeSha256(zipPath); });
                        if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Downloaded package failed SHA-256 verification.");
                    }

                    SetProgress("Closing previous CrossBeam instances...", 88, _installedDir);
                    await Task.Run(delegate { StopRunningProcesses(); });

                    SetProgress("Extracting CrossBeam files...", 92, _installedDir);
                    await Task.Run(delegate { ExtractPackage(zipPath, _installedDir); });

                    SetProgress("Creating shortcuts and registering application...", 97, "");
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

                        if (addStartMenu && File.Exists(uiExe))
                        {
                            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                            CreateShortcut(Path.Combine(programs, "CrossBeam.lnk"), uiExe, iconPath, "CrossBeam Screen-Edge Portal");
                        }

                        if (addDesktop && File.Exists(uiExe))
                        {
                            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                            CreateShortcut(Path.Combine(desktop, "CrossBeam.lnk"), uiExe, iconPath, "CrossBeam Screen-Edge Portal");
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

                    _busy = false;
                    _finished = true;

                    if (_autoUpdate)
                    {
                        string launchUi = Path.Combine(_installedDir, "CrossBeam.UI.exe");
                        if (File.Exists(launchUi))
                            Process.Start(new ProcessStartInfo(launchUi) { UseShellExecute = true, WorkingDirectory = _installedDir });
                        Close();
                        return;
                    }

                    _headerTitle.Text = "Installation Complete";
                    _progressPage.Visibility = Visibility.Collapsed;
                    _finishPage.Visibility = Visibility.Visible;
                    _primaryBtn.Content = "Finish";
                    _primaryBtn.IsEnabled = true;
                    _cancelBtn.Visibility = Visibility.Collapsed;
                }
                catch (Exception ex)
                {
                    _busy = false;
                    _primaryBtn.Content = "Retry";
                    _primaryBtn.IsEnabled = true;
                    _cancelBtn.IsEnabled = true;
                    _progressBar.Value = 0;
                    _statusText.Text = "Installation could not complete";
                    _progressDetail.Text = "Please check your internet connection and retry.";
                    _errorBanner.Text = ex.Message;
                    _errorBanner.Visibility = Visibility.Visible;
                }
            }

            private void SetProgress(string status, double pct, string detail)
            {
                Dispatcher.Invoke(new Action(delegate
                {
                    _statusText.Text = status;
                    _progressBar.Value = pct;
                    _progressDetail.Text = detail;
                }));
            }

            private static async Task<ReleaseAssetInfo> FetchLatestReleaseAsync(string repo)
            {
                try
                {
                    using (HttpClient http = new HttpClient())
                    {
                        http.Timeout = TimeSpan.FromSeconds(20);
                        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CrossBeamSetup/1.0.0");
                        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                        string json = await http.GetStringAsync("https://api.github.com/repos/" + repo + "/releases/latest");
                        ReleaseAssetInfo parsed = ParseReleaseJson(json);
                        if (parsed != null && !string.IsNullOrEmpty(parsed.ZipUrl))
                            return parsed;
                    }
                }
                catch
                {
                    // Fallback below if GitHub API is rate-limited
                }

                ReleaseAssetInfo fallback = new ReleaseAssetInfo();
                fallback.VersionTag = "1.0.0";
                fallback.ZipUrl = "https://github.com/" + repo + "/releases/latest/download/" + ZipAssetName;
                fallback.Sha256Url = "https://github.com/" + repo + "/releases/latest/download/" + ZipAssetName + ".sha256";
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
                        if (string.Equals(name, ZipAssetName, StringComparison.OrdinalIgnoreCase))
                            info.ZipUrl = dl;
                        else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                            info.Sha256Url = dl;
                    }
                }
                return info;
            }

            private async Task DownloadFileWithProgressAsync(string url, string destPath)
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
                        using (FileStream fs = File.Create(destPath))
                        {
                            byte[] buf = new byte[65536];
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length)) > 0)
                            {
                                await fs.WriteAsync(buf, 0, n);
                                readTotal += n;

                                double elapsed = Math.Max(0.2, (DateTime.UtcNow - start).TotalSeconds);
                                double mbps = (readTotal / 1048576.0) / elapsed;
                                double pct = total > 0 ? 10.0 + (70.0 * readTotal / total) : 45.0;
                                string detail = total > 0
                                    ? string.Format("{0:F1} MB / {1:F1} MB ({2:F1} MB/s)", readTotal / 1048576.0, total / 1048576.0, mbps)
                                    : string.Format("{0:F1} MB downloaded ({1:F1} MB/s)", readTotal / 1048576.0, mbps);
                                SetProgress("Downloading " + ZipAssetName + "...", pct, detail);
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
                        http.Timeout = TimeSpan.FromSeconds(15);
                        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CrossBeamSetup/1.0.0");
                        string raw = await http.GetStringAsync(url);
                        if (string.IsNullOrWhiteSpace(raw)) return null;
                        string[] parts = raw.Trim().Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        return parts.Length > 0 ? parts[0].Trim() : null;
                    }
                }
                catch
                {
                    return null;
                }
            }

            private static string ComputeSha256(string path)
            {
                using (SHA256 sha = SHA256.Create())
                using (FileStream fs = File.OpenRead(path))
                {
                    byte[] hash = sha.ComputeHash(fs);
                    StringBuilder sb = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++)
                        sb.Append(hash[i].ToString("x2"));
                    return sb.ToString();
                }
            }

            private static void ExtractPackage(string zipPath, string targetDir)
            {
                Directory.CreateDirectory(targetDir);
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

                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        entry.ExtractToFile(dest, true);
                    }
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
