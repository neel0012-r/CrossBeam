using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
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
                "Remove CrossBeam from this PC?\nYour downloaded files in the Downloads folder will not be touched.",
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
                string desktopShortcut = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CrossBeam.lnk");
                if (File.Exists(desktopShortcut)) File.Delete(desktopShortcut);

                string startMenuShortcut = System.IO.Path.Combine(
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
                string batchPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "crossbeam_cleanup.cmd");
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
            return System.IO.Path.Combine(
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
            public string ReleasePageUrl;
        }

        private sealed class SetupWindow : Window
        {
            private readonly string _repo;
            private readonly string _localZip;
            private readonly bool _autoUpdate;
            private readonly string _installDir;

            private TextBlock _versionBadge;
            private TextBlock _statusText;
            private TextBlock _progressLabel;
            private ProgressBar _progressBar;
            private CheckBox _chkStartup;
            private CheckBox _chkDesktop;
            private Button _installBtn;
            private Button _closeBtn;
            private bool _busy;

            public SetupWindow(string repo, string localZip, bool autoUpdate)
            {
                _repo = repo;
                _localZip = localZip;
                _autoUpdate = autoUpdate;
                _installDir = GetDefaultInstallDir();

                Title = "CrossBeam Setup";
                Width = 490;
                Height = 380;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                AllowsTransparency = true;
                Background = Brushes.Transparent;

                try
                {
                    string selfPath = Assembly.GetExecutingAssembly().Location;
                    System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(selfPath);
                    if (ico != null)
                    {
                        Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                            ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    }
                }
                catch { }

                BuildUi();
                Loaded += OnLoaded;
            }

            private static Brush HexBrush(string hex)
            {
                return (SolidColorBrush)(new BrushConverter().ConvertFrom(hex));
            }

            private void BuildUi()
            {
                Border root = new Border();
                root.CornerRadius = new CornerRadius(14);
                root.Background = HexBrush("#FF11151E");
                root.BorderBrush = HexBrush("#FF263145");
                root.BorderThickness = new Thickness(1);
                root.Padding = new Thickness(24);
                root.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    if (e.ButtonState == MouseButtonState.Pressed) DragMove();
                };

                Grid grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // Header
                Grid header = new Grid();
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border badge = new Border();
                badge.Width = 44;
                badge.Height = 44;
                badge.CornerRadius = new CornerRadius(11);
                badge.Background = HexBrush("#FF0EA5E9");
                TextBlock badgeGlyph = new TextBlock();
                badgeGlyph.Text = "\u2191";
                badgeGlyph.FontSize = 22;
                badgeGlyph.FontWeight = FontWeights.Bold;
                badgeGlyph.Foreground = Brushes.White;
                badgeGlyph.HorizontalAlignment = HorizontalAlignment.Center;
                badgeGlyph.VerticalAlignment = VerticalAlignment.Center;
                badge.Child = badgeGlyph;
                Grid.SetColumn(badge, 0);
                header.Children.Add(badge);

                StackPanel titleStack = new StackPanel();
                titleStack.Margin = new Thickness(14, 0, 0, 0);
                titleStack.VerticalAlignment = VerticalAlignment.Center;

                StackPanel titleRow = new StackPanel();
                titleRow.Orientation = Orientation.Horizontal;

                TextBlock titleTxt = new TextBlock();
                titleTxt.Text = _autoUpdate ? "Updating CrossBeam" : "Install CrossBeam";
                titleTxt.FontSize = 20;
                titleTxt.FontWeight = FontWeights.SemiBold;
                titleTxt.Foreground = HexBrush("#FFF1F5F9");
                titleRow.Children.Add(titleTxt);

                _versionBadge = new TextBlock();
                _versionBadge.Text = "  v1.0.0";
                _versionBadge.FontSize = 12;
                _versionBadge.Foreground = HexBrush("#FF38BDF8");
                _versionBadge.VerticalAlignment = VerticalAlignment.Bottom;
                _versionBadge.Margin = new Thickness(6, 0, 0, 3);
                titleRow.Children.Add(_versionBadge);

                TextBlock subTxt = new TextBlock();
                subTxt.Text = "Ultra-light PC & Phone screen-edge portal via GitHub";
                subTxt.FontSize = 12;
                subTxt.Foreground = HexBrush("#FF94A3B8");

                titleStack.Children.Add(titleRow);
                titleStack.Children.Add(subTxt);
                Grid.SetColumn(titleStack, 1);
                header.Children.Add(titleStack);

                _closeBtn = new Button();
                _closeBtn.Content = "\u2715";
                _closeBtn.Width = 30;
                _closeBtn.Height = 30;
                _closeBtn.Background = Brushes.Transparent;
                _closeBtn.Foreground = HexBrush("#FF94A3B8");
                _closeBtn.BorderThickness = new Thickness(0);
                _closeBtn.Cursor = Cursors.Hand;
                _closeBtn.Click += delegate { if (!_busy) Close(); };
                Grid.SetColumn(_closeBtn, 2);
                header.Children.Add(_closeBtn);

                Grid.SetRow(header, 0);
                grid.Children.Add(header);

                // Middle Info & Options
                StackPanel mid = new StackPanel();
                mid.Margin = new Thickness(0, 20, 0, 14);

                Border card = new Border();
                card.CornerRadius = new CornerRadius(10);
                card.Background = HexBrush("#FF171D29");
                card.BorderBrush = HexBrush("#FF263145");
                card.BorderThickness = new Thickness(1);
                card.Padding = new Thickness(14);

                StackPanel cardInner = new StackPanel();

                TextBlock pathLabel = new TextBlock();
                pathLabel.Text = "Install location: " + _installDir;
                pathLabel.FontSize = 11.5;
                pathLabel.Foreground = HexBrush("#FF94A3B8");
                pathLabel.TextTrimming = TextTrimming.CharacterEllipsis;
                cardInner.Children.Add(pathLabel);

                _chkStartup = new CheckBox();
                _chkStartup.Content = "Start CrossBeam silently with Windows (0% idle CPU)";
                _chkStartup.IsChecked = true;
                _chkStartup.Foreground = HexBrush("#FFE2E8F0");
                _chkStartup.Margin = new Thickness(0, 12, 0, 4);
                cardInner.Children.Add(_chkStartup);

                _chkDesktop = new CheckBox();
                _chkDesktop.Content = "Create Desktop & Start Menu shortcuts";
                _chkDesktop.IsChecked = true;
                _chkDesktop.Foreground = HexBrush("#FFE2E8F0");
                _chkDesktop.Margin = new Thickness(0, 4, 0, 0);
                cardInner.Children.Add(_chkDesktop);

                card.Child = cardInner;
                mid.Children.Add(card);

                _statusText = new TextBlock();
                _statusText.Text = "Ready to download the latest release from GitHub.";
                _statusText.FontSize = 12.5;
                _statusText.Foreground = HexBrush("#FFCBD5E1");
                _statusText.Margin = new Thickness(0, 16, 0, 6);
                _statusText.TextWrapping = TextWrapping.Wrap;
                mid.Children.Add(_statusText);

                _progressBar = new ProgressBar();
                _progressBar.Height = 6;
                _progressBar.Minimum = 0;
                _progressBar.Maximum = 100;
                _progressBar.Value = 0;
                _progressBar.Background = HexBrush("#FF1E293B");
                _progressBar.Foreground = HexBrush("#FF0EA5E9");
                mid.Children.Add(_progressBar);

                _progressLabel = new TextBlock();
                _progressLabel.Text = "Online installer (< 1 MB) — fetches release on demand";
                _progressLabel.FontSize = 11;
                _progressLabel.Foreground = HexBrush("#FF64748B");
                _progressLabel.Margin = new Thickness(0, 6, 0, 0);
                mid.Children.Add(_progressLabel);

                Grid.SetRow(mid, 1);
                grid.Children.Add(mid);

                // Footer buttons
                StackPanel footer = new StackPanel();
                footer.Orientation = Orientation.Horizontal;
                footer.HorizontalAlignment = HorizontalAlignment.Right;

                _installBtn = new Button();
                _installBtn.Content = _autoUpdate ? "Update Now" : "Install CrossBeam";
                _installBtn.Padding = new Thickness(20, 9, 20, 9);
                _installBtn.FontSize = 13.5;
                _installBtn.FontWeight = FontWeights.SemiBold;
                _installBtn.Background = HexBrush("#FF0EA5E9");
                _installBtn.Foreground = Brushes.White;
                _installBtn.BorderThickness = new Thickness(0);
                _installBtn.Cursor = Cursors.Hand;
                _installBtn.Click += OnInstallClick;
                footer.Children.Add(_installBtn);

                Grid.SetRow(footer, 2);
                grid.Children.Add(footer);

                root.Child = grid;
                Content = root;
            }

            private void OnLoaded(object sender, RoutedEventArgs e)
            {
                if (_autoUpdate)
                    BeginInstall();
            }

            private void OnInstallClick(object sender, RoutedEventArgs e)
            {
                BeginInstall();
            }

            private async void BeginInstall()
            {
                if (_busy) return;
                _busy = true;
                _installBtn.IsEnabled = false;
                _closeBtn.IsEnabled = false;
                _chkStartup.IsEnabled = false;
                _chkDesktop.IsEnabled = false;

                bool addStartup = _chkStartup.IsChecked == true;
                bool addShortcuts = _chkDesktop.IsChecked == true;

                try
                {
                    string zipPath = _localZip;
                    string expectedSha = null;
                    string versionLabel = "1.0.0";

                    if (string.IsNullOrEmpty(zipPath))
                    {
                        SetStatus("Checking latest release on GitHub...", 8, _repo);
                        ReleaseAssetInfo release = await FetchLatestReleaseAsync(_repo);
                        if (release == null || string.IsNullOrEmpty(release.ZipUrl))
                        {
                            throw new InvalidOperationException(
                                "No release archive (" + ZipAssetName + ") was found on github.com/" + _repo + "/releases.");
                        }

                        versionLabel = string.IsNullOrEmpty(release.VersionTag) ? "1.0.0" : release.VersionTag;
                        _versionBadge.Text = "  v" + versionLabel.TrimStart('v', 'V');

                        string tempZip = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CrossBeam-" + Guid.NewGuid().ToString("N") + ".zip");
                        await DownloadFileWithProgressAsync(release.ZipUrl, tempZip);
                        zipPath = tempZip;

                        if (!string.IsNullOrEmpty(release.Sha256Url))
                            expectedSha = await TryDownloadShaAsync(release.Sha256Url);
                    }

                    if (!string.IsNullOrEmpty(expectedSha))
                    {
                        SetStatus("Verifying SHA-256 checksum...", 84, expectedSha.Substring(0, Math.Min(16, expectedSha.Length)) + "...");
                        string actualSha = await Task.Run(delegate { return ComputeSha256(zipPath); });
                        if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Downloaded archive failed SHA-256 integrity check.");
                    }

                    SetStatus("Stopping running CrossBeam processes...", 87, _installDir);
                    await Task.Run(delegate { StopRunningProcesses(); });

                    SetStatus("Extracting CrossBeam files...", 92, _installDir);
                    await Task.Run(delegate { ExtractPackage(zipPath, _installDir); });

                    SetStatus("Configuring shortcuts & Windows startup...", 97, "");
                    await Task.Run(delegate
                    {
                        string uiExe = System.IO.Path.Combine(_installDir, "CrossBeam.UI.exe");
                        string workerExe = System.IO.Path.Combine(_installDir, "CrossBeam.Worker.exe");
                        string iconPath = System.IO.Path.Combine(_installDir, "app.ico");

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
                            CreateShortcut(System.IO.Path.Combine(programs, "CrossBeam.lnk"), uiExe, iconPath, "Zero-CPU Screen-Edge Portal");

                            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                            CreateShortcut(System.IO.Path.Combine(desktop, "CrossBeam.lnk"), uiExe, iconPath, "Zero-CPU Screen-Edge Portal");
                        }

                        string selfSrc = Process.GetCurrentProcess().MainModule.FileName;
                        string setupDest = System.IO.Path.Combine(_installDir, "CrossBeamSetup.exe");
                        try
                        {
                            if (!string.Equals(selfSrc, setupDest, StringComparison.OrdinalIgnoreCase))
                                File.Copy(selfSrc, setupDest, true);
                        }
                        catch { }

                        RegisterUninstaller(versionLabel, _installDir, setupDest, iconPath);
                    });

                    try
                    {
                        if (string.IsNullOrEmpty(_localZip) && File.Exists(zipPath))
                            File.Delete(zipPath);
                    }
                    catch { }

                    SetStatus("Installed cleanly! Launching CrossBeam...", 100, "Done");
                    string launchUi = System.IO.Path.Combine(_installDir, "CrossBeam.UI.exe");
                    if (File.Exists(launchUi))
                        Process.Start(new ProcessStartInfo(launchUi) { UseShellExecute = true, WorkingDirectory = _installDir });

                    await Task.Delay(700);
                    Close();
                }
                catch (Exception ex)
                {
                    _busy = false;
                    _installBtn.IsEnabled = true;
                    _installBtn.Content = "Retry";
                    _closeBtn.IsEnabled = true;
                    _chkStartup.IsEnabled = true;
                    _chkDesktop.IsEnabled = true;
                    SetStatus("Setup failed: " + ex.Message, 0, "Check internet connection and GitHub release availability.");
                }
            }

            private void SetStatus(string status, double progress, string detail)
            {
                Dispatcher.Invoke(new Action(delegate
                {
                    _statusText.Text = status;
                    _progressBar.Value = progress;
                    _progressLabel.Text = detail;
                }));
            }

            private static async Task<ReleaseAssetInfo> FetchLatestReleaseAsync(string repo)
            {
                using (HttpClient http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(20);
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CrossBeamSetup/1.0.0");
                    http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                    string json = await http.GetStringAsync("https://api.github.com/repos/" + repo + "/releases/latest");
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);

                    ReleaseAssetInfo info = new ReleaseAssetInfo();
                    if (root.ContainsKey("tag_name") && root["tag_name"] != null)
                        info.VersionTag = root["tag_name"].ToString();
                    if (root.ContainsKey("html_url") && root["html_url"] != null)
                        info.ReleasePageUrl = root["html_url"].ToString();

                    if (root.ContainsKey("assets") && root["assets"] is object[])
                    {
                        object[] assets = (object[])root["assets"];
                        foreach (object obj in assets)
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
                                SetStatus("Downloading CrossBeam release package...", pct, detail);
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
                    string fullTarget = System.IO.Path.GetFullPath(targetDir);
                    if (!fullTarget.EndsWith(System.IO.Path.DirectorySeparatorChar.ToString()))
                        fullTarget += System.IO.Path.DirectorySeparatorChar;

                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name))
                            continue;

                        string dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(targetDir, entry.FullName));
                        if (!dest.StartsWith(fullTarget, StringComparison.OrdinalIgnoreCase))
                            continue;

                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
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
                    scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { System.IO.Path.GetDirectoryName(targetExe) });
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
                        key.SetValue("DisplayIcon", File.Exists(iconPath) ? iconPath : System.IO.Path.Combine(installDir, "CrossBeam.UI.exe"));
                        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    }
                }
                catch { }
            }
        }
    }
}
