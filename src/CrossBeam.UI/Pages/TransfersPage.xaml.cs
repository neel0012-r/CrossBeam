using System.Diagnostics;
using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace CrossBeam.UI.Pages;

public sealed partial class TransfersPage : Page
{
    private readonly bool _initialized;
    private long _lastRevision = -1;

    public TransfersPage()
    {
        InitializeComponent();
        _initialized = true;
        Loaded += (_, _) =>
        {
            _lastRevision = -1;
            WorkerClient.Instance.StateUpdated += OnStateUpdated;
            ApplyRevision(WorkerClient.Instance.LatestState);
        };
        Unloaded += (_, _) => WorkerClient.Instance.StateUpdated -= OnStateUpdated;
    }

    private void OnStateUpdated(WorkerStateSnapshot state, bool online) =>
        DispatcherQueue.TryEnqueue(() => ApplyRevision(state));

    private void ApplyRevision(WorkerStateSnapshot state)
    {
        if (_lastRevision == state.Revision)
            return;
        _lastRevision = state.Revision;
        PopulateRecipientCombo(state);
        Render(state.Items, state.Devices);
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
        if (state.Devices.Count > 1)
            RecipientCombo.Items.Add(new ComboBoxItem { Content = $"All phones ({state.Devices.Count})", Tag = "all" });

        foreach (var dev in state.Devices)
        {
            bool online = state.OnlineDeviceIds.Contains(dev.Id, StringComparer.Ordinal);
            string dot = online ? "● " : "";
            string suffix = dev.IsDefault ? " · Default" : "";
            RecipientCombo.Items.Add(new ComboBoxItem { Content = $"{dot}{dev.Name}{suffix}", Tag = dev.Id });
        }

        string wanted = !string.IsNullOrEmpty(prevTag)
            ? prevTag
            : (state.Settings.DeliveryMode == DeliveryMode.AllDevices && state.Devices.Count > 1 ? "all" : defDev.Id);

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

    private void Render(List<PocketItem> items, IReadOnlyList<BondedDevice> devices)
    {
        var query = FilterBox.Text.Trim();
        int dirIdx = DirectionFilter.SelectedIndex;

        var filtered = items.Where(i =>
            (dirIdx == 0 ||
             (dirIdx == 1 && i.Direction == TransferDirection.PcToPhone) ||
             (dirIdx == 2 && i.Direction == TransferDirection.PhoneToPc)) &&
            (string.IsNullOrEmpty(query) ||
             i.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             (i.TextContent?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();

        TransfersListPanel.Children.Clear();
        EmptyStateText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var item in filtered)
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["SettingsCardStyle"],
                Padding = new Thickness(14, 10, 14, 10)
            };
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = item.DisplayName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var dirLabel = item.Direction == TransferDirection.PcToPhone
                ? (item.TargetDeviceIds.Count == 0
                    ? "PC → All phones"
                    : (devices.Count > 1 && item.TargetDeviceIds.Count >= devices.Count
                        ? $"PC → All ({item.TargetDeviceIds.Count})"
                        : "PC → " + string.Join(", ", item.TargetDeviceIds.Select(id => devices.FirstOrDefault(d => d.Id == id)?.Name ?? "Removed phone"))))
                : ((!string.IsNullOrEmpty(item.SourceDeviceId)
                    ? (devices.FirstOrDefault(d => d.Id == item.SourceDeviceId)?.Name ?? "Phone")
                    : "Phone") + " → PC");
            info.Children.Add(new TextBlock
            {
                Text = $"{dirLabel} · {item.Kind} · {WorkerClient.FormatBytes(item.SizeBytes)} · {item.Status} · {item.CreatedUtc.ToLocalTime():g}",
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
            Grid.SetColumn(info, 0);
            grid.Children.Add(info);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var btn = new Button
            {
                Content = item.TextContent is not null ? "Copy" : (item.Direction == TransferDirection.PhoneToPc ? "Show in Folder" : "Re-beam")
            };
            btn.Click += async (_, _) =>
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
                else if (!string.IsNullOrEmpty(item.SourcePath))
                {
                    await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamFiles, new BeamFilesPayload { Paths = [item.SourcePath], TargetDeviceIds = ResolveSelectedTargetIds() });
                }
            };
            actions.Children.Add(btn);

            var removeBtn = new Button { Content = "Remove" };
            ToolTipService.SetToolTip(removeBtn, "Remove from list");
            removeBtn.Click += async (_, _) =>
                await WorkerClient.Instance.SendCommandAsync(IpcCommand.DeleteItem, new DeleteItemPayload { ItemId = item.Id });
            actions.Children.Add(removeBtn);

            Grid.SetColumn(actions, 1);
            grid.Children.Add(actions);

            card.Child = grid;
            TransfersListPanel.Children.Add(card);
        }
    }

    private async void BeamTextBtn_Click(object sender, RoutedEventArgs e)
    {
        var txt = TextBeamBox.Text.Trim();
        if (string.IsNullOrEmpty(txt)) return;
        if (await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamText, new BeamTextPayload { Text = txt, TargetDeviceIds = ResolveSelectedTargetIds() }))
            TextBeamBox.Text = string.Empty;
    }

    private async void PickFilesBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, MainWindow.WindowHwnd);
        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 })
            await WorkerClient.Instance.SendCommandAsync(IpcCommand.BeamFiles, new BeamFilesPayload { Paths = files.Select(f => f.Path).ToList(), TargetDeviceIds = ResolveSelectedTargetIds() });
    }

    private async void ClearHistoryBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(IpcCommand.ClearHistory);

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initialized) Render(WorkerClient.Instance.LatestState.Items, WorkerClient.Instance.LatestState.Devices);
    }

    private void DirectionFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized && TransfersListPanel is not null)
            Render(WorkerClient.Instance.LatestState.Items, WorkerClient.Instance.LatestState.Devices);
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.Text))
            e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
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
