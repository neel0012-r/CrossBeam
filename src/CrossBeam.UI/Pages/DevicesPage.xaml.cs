using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using CrossBeam.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CrossBeam.UI.Pages;

public sealed partial class DevicesPage : Page
{
    private long _lastRevision = -1;

    public DevicesPage()
    {
        InitializeComponent();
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
        Render(state.Devices);
    }

    private void Render(List<BondedDevice> devices)
    {
        SlotSubtitle.Text = $"{devices.Count} of 3 lifetime device slots used";
        DevicesListPanel.Children.Clear();
        NoDevicesText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var dev in devices)
        {
            var card = new Border { Style = (Style)Application.Current.Resources["SettingsCardStyle"] };
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Spacing = 4 };
            left.Children.Add(new TextBlock
            {
                Text = dev.IsDefault ? $"{dev.Name}  ·  Default Target" : dev.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = 15
            });
            left.Children.Add(new TextBlock
            {
                Text = $"Bonded {dev.CreatedUtc.ToLocalTime():d} · Last active {dev.LastSeenUtc.ToLocalTime():g}",
                FontSize = 12,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (!dev.IsDefault)
            {
                var defBtn = new Button { Content = "Set Default" };
                defBtn.Click += async (_, _) =>
                    await WorkerClient.Instance.SendCommandAsync(IpcCommand.SetDefaultDevice, new DeviceActionPayload { DeviceId = dev.Id });
                actions.Children.Add(defBtn);
            }

            var renameBtn = new Button { Content = "Rename" };
            renameBtn.Click += async (_, _) => await PromptRenameAsync(dev);
            actions.Children.Add(renameBtn);

            var revokeBtn = new Button { Content = "Revoke" };
            revokeBtn.Click += async (_, _) =>
                await WorkerClient.Instance.SendCommandAsync(IpcCommand.RevokeDevice, new DeviceActionPayload { DeviceId = dev.Id });
            actions.Children.Add(revokeBtn);

            Grid.SetColumn(actions, 1);
            grid.Children.Add(actions);
            card.Child = grid;
            DevicesListPanel.Children.Add(card);
        }
    }

    private async Task PromptRenameAsync(BondedDevice dev)
    {
        var input = new TextBox { Text = dev.Name, MaxLength = 40 };
        var dlg = new ContentDialog
        {
            Title = "Rename paired device",
            Content = input,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            await WorkerClient.Instance.SendCommandAsync(
                IpcCommand.RenameDevice,
                new DeviceActionPayload { DeviceId = dev.Id, NewName = input.Text.Trim() });
        }
    }

    private async void PingAllBtn_Click(object sender, RoutedEventArgs e) =>
        await WorkerClient.Instance.SendCommandAsync(IpcCommand.PingDevices);
}
