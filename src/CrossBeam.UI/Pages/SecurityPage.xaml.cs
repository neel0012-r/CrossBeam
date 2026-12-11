using System.Diagnostics;
using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CrossBeam.UI.Pages;

public sealed partial class SecurityPage : Page
{
    public SecurityPage()
    {
        InitializeComponent();
        VersionHeaderText.Text = $"CrossBeam v{CrossBeamSettings.AppVersion}";
    }

    private async void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MainWindow.Instance is null)
            return;

        CheckUpdatesBtn.IsEnabled = false;
        InstallUpdateBtn.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = "Checking GitHub Releases...";
        try
        {
            var res = await MainWindow.Instance.RunUpdateCheckAsync(manual: true);
            if (res.Success && res.UpdateAvailable)
            {
                UpdateStatusText.Text = $"CrossBeam v{res.LatestVersion} is available.";
                InstallUpdateBtn.Content = $"Update to v{res.LatestVersion}";
                InstallUpdateBtn.Visibility = Visibility.Visible;
            }
            else if (res.Success)
            {
                UpdateStatusText.Text = $"You are up to date (v{CrossBeamSettings.AppVersion}).";
            }
            else if (res.ErrorMessage?.Contains("404", StringComparison.OrdinalIgnoreCase) == true)
            {
                UpdateStatusText.Text = $"v{CrossBeamSettings.AppVersion} — no newer GitHub release found yet.";
            }
            else
            {
                UpdateStatusText.Text = "Could not reach GitHub right now. Check your internet connection.";
            }
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void InstallUpdateBtn_Click(object sender, RoutedEventArgs e) =>
        MainWindow.Instance?.InstallUpdateBtn_Click(sender, e);

    private void HowToUseBtn_Click(object sender, RoutedEventArgs e) =>
        MainWindow.Instance?.OpenGuide(fromHelp: true);

    private void OpenWebsiteBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(CrossBeamSettings.OfficialWebsiteUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void OpenGitHubBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo($"https://github.com/{CrossBeamSettings.DefaultGitHubRepo}") { UseShellExecute = true });
        }
        catch { }
    }

    private async void WipeAllBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ContentDialog
        {
            Title = "Revoke all bonded devices?",
            Content = "Every paired phone will be disconnected and all transfer history will be cleared.",
            PrimaryButtonText = "Revoke & Wipe",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.RevokeAll);
    }
}
