using System.Diagnostics;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage.Pickers;

namespace CrossBeam.UI.Pages;

public sealed partial class SettingsPage : Page
{
    private readonly bool _initialized;
    private readonly DispatcherTimer _sliderDebounceTimer;
    private bool _loading;
    private bool _wasOnline;
    private long _lastRevision = -1;
    private CrossBeamSettings _draft = new();

    public SettingsPage()
    {
        _loading = true;
        _sliderDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _sliderDebounceTimer.Tick += async (_, _) =>
        {
            _sliderDebounceTimer.Stop();
            await SaveDraftAsync();
        };

        InitializeComponent();
        _initialized = true;

        Loaded += (_, _) =>
        {
            _wasOnline = WorkerClient.Instance.WorkerOnline;
            _lastRevision = WorkerClient.Instance.LatestState.Revision;
            LoadFromState(WorkerClient.Instance.LatestState.Settings, WorkerClient.Instance.LatestState.Monitors);
            WorkerClient.Instance.StateUpdated += OnStateUpdated;
        };
        Unloaded += (_, _) =>
        {
            _sliderDebounceTimer.Stop();
            WorkerClient.Instance.StateUpdated -= OnStateUpdated;
        };
    }

    private void OnStateUpdated(WorkerStateSnapshot state, bool online)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            bool cameOnline = !_wasOnline && online;
            _wasOnline = online;
            if ((cameOnline || _lastRevision != state.Revision) && !_sliderDebounceTimer.IsEnabled)
            {
                _lastRevision = state.Revision;
                LoadFromState(state.Settings, state.Monitors);
            }
        });
    }

    private void LoadFromState(CrossBeamSettings settings, IReadOnlyList<MonitorDescriptor>? monitors = null)
    {
        _loading = true;
        _draft = settings.CloneNormalized();

        EnableTriggerSwitch.IsOn = _draft.EnableDragTrigger;
        EdgeSideCombo.SelectedIndex = (int)_draft.Edge;
        PopulateMonitorCombo(monitors ?? WorkerClient.Instance.LatestState.Monitors, _draft.TargetMonitorId);
        OffsetSlider.Value = _draft.EdgeOffsetPercent;
        LengthSlider.Value = _draft.ZoneLengthPercent;
        DeliveryModeCombo.SelectedIndex = (int)_draft.DeliveryMode;
        AutoStartSwitch.IsOn = _draft.AutoStartOnLogin;
        TrimRamSwitch.IsOn = _draft.TrimIdleMemory;
        HotkeySwitch.IsOn = _draft.EnableHotkey;
        AutoCopySwitch.IsOn = _draft.AutoCopyReceivedText;
        ToastSwitch.IsOn = _draft.ShowCornerToast;
        DownloadDirBox.Text = _draft.DownloadDirectory;
        PcNameBox.Text = _draft.EffectivePcName;
        PortBox.Text = _draft.Port.ToString();
        _ = RefreshFirewallVisibilityAsync(_draft.Port);

        _loading = false;
    }

    private void PopulateMonitorCombo(IReadOnlyList<MonitorDescriptor> monitors, string? selectedId)
    {
        TargetMonitorCombo.Items.Clear();
        TargetMonitorCombo.Items.Add(new ComboBoxItem { Content = "Auto (Outermost edge)", Tag = MonitorEdgeLocator.MonitorModeAuto });
        TargetMonitorCombo.Items.Add(new ComboBoxItem { Content = "Follow active cursor monitor", Tag = MonitorEdgeLocator.MonitorModeFollowCursor });
        TargetMonitorCombo.Items.Add(new ComboBoxItem { Content = "Primary monitor", Tag = MonitorEdgeLocator.MonitorModePrimary });

        foreach (var mon in monitors)
            TargetMonitorCombo.Items.Add(new ComboBoxItem { Content = mon.DisplayName, Tag = mon.DeviceName });

        string wanted = string.IsNullOrWhiteSpace(selectedId) ? MonitorEdgeLocator.MonitorModeAuto : selectedId;
        int matchIdx = -1;
        for (int i = 0; i < TargetMonitorCombo.Items.Count; i++)
        {
            if (TargetMonitorCombo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, wanted, StringComparison.OrdinalIgnoreCase))
            {
                matchIdx = i;
                break;
            }
        }
        if (matchIdx < 0)
        {
            TargetMonitorCombo.Items.Add(new ComboBoxItem { Content = $"Saved display ({wanted.Replace(@"\\.\DISPLAY", "Display ")}) — disconnected", Tag = wanted });
            matchIdx = TargetMonitorCombo.Items.Count - 1;
        }
        TargetMonitorCombo.SelectedIndex = matchIdx;
    }

    private async Task SaveDraftAsync()
    {
        if (_loading || !_initialized) return;
        _draft.EnableDragTrigger = EnableTriggerSwitch.IsOn;
        _draft.Edge = (EdgeSide)Math.Clamp(EdgeSideCombo.SelectedIndex, 0, 2);
        if (TargetMonitorCombo.SelectedItem is ComboBoxItem monItem && monItem.Tag is string monId)
            _draft.TargetMonitorId = monId;
        _draft.EdgeOffsetPercent = (int)OffsetSlider.Value;
        _draft.ZoneLengthPercent = (int)LengthSlider.Value;
        _draft.DeliveryMode = (DeliveryMode)Math.Clamp(DeliveryModeCombo.SelectedIndex, 0, 2);
        _draft.AutoStartOnLogin = AutoStartSwitch.IsOn;
        _draft.TrimIdleMemory = TrimRamSwitch.IsOn;
        _draft.EnableHotkey = HotkeySwitch.IsOn;
        _draft.AutoCopyReceivedText = AutoCopySwitch.IsOn;
        _draft.ShowCornerToast = ToastSwitch.IsOn;

        await WorkerClient.Instance.SendCommandAsync(IpcCommand.UpdateSettings, _draft);
    }

    private async void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !_initialized) return;
        await SaveDraftAsync();
    }

    private async void OnComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !_initialized) return;
        await SaveDraftAsync();
    }

    private void OnSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading || !_initialized) return;
        _sliderDebounceTimer.Stop();
        _sliderDebounceTimer.Start();
    }

    private async void SavePcNameBtn_Click(object sender, RoutedEventArgs e)
    {
        var next = PcNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(next)) return;
        _draft.PcDisplayName = next;
        await SaveDraftAsync();
        if (WorkerClient.Instance.WorkerOnline)
            SavePcNameBtn.Content = "Saved ✓";
    }

    private async void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, MainWindow.WindowHwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            _draft.DownloadDirectory = folder.Path;
            DownloadDirBox.Text = folder.Path;
            await SaveDraftAsync();
        }
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_draft.DownloadDirectory))
        {
            Directory.CreateDirectory(_draft.DownloadDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_draft.DownloadDirectory}\"") { UseShellExecute = true });
        }
    }

    private async void ApplyPortBtn_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(PortBox.Text, out int port) && port is >= 1024 and <= 65535)
        {
            _draft.Port = port;
            bool ok = await WorkerClient.Instance.SendCommandAsync(IpcCommand.UpdateSettings, _draft);
            ApplyPortBtn.Content = ok ? "Applied ✓" : "Port Busy";
            if (!ok)
                PortBox.Text = WorkerClient.Instance.LatestState.Port.ToString();
            else
                await RefreshFirewallVisibilityAsync(port);
        }
        else
        {
            PortBox.Text = _draft.Port.ToString();
        }
    }

    private async void FirewallBtn_Click(object sender, RoutedEventArgs e)
    {
        bool ok = WorkerClient.EnsureFirewallRuleElevated(_draft.Port);
        if (ok)
            await RefreshFirewallVisibilityAsync(_draft.Port);
        else
            FirewallBtn.Content = "Allow in Windows Firewall";
    }

    private async Task RefreshFirewallVisibilityAsync(int port)
    {
        bool allowed = await WorkerClient.IsFirewallAllowedAsync(port);
        DispatcherQueue.TryEnqueue(() =>
        {
            FirewallBtn.Visibility = allowed ? Visibility.Collapsed : Visibility.Visible;
            if (!allowed)
                FirewallBtn.Content = "Allow in Windows Firewall";
        });
    }
}
