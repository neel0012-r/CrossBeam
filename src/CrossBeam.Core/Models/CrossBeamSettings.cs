namespace CrossBeam.Core.Models;

/// <summary>Screen edge where the drag-and-drop trigger strip appears.</summary>
public enum EdgeSide
{
    Right = 0,
    Left = 1,
    Top = 2
}

/// <summary>How outbound drops choose recipient paired device(s).</summary>
public enum DeliveryMode
{
    DefaultDevice = 0,
    AllDevices = 1,
    AskEveryTime = 2
}

/// <summary>User-configurable CrossBeam preferences persisted in JSON.</summary>
public sealed class CrossBeamSettings
{
    public const string AppVersion = "1.1.1";
    public const string DefaultGitHubRepo = "neel0012-r/CrossBeam";
    public const string OfficialWebsiteUrl = "https://neel0012-r.github.io/CrossBeam/";

    public EdgeSide Edge { get; set; } = EdgeSide.Right;
    public string TargetMonitorId { get; set; } = CrossBeam.Core.Edge.MonitorEdgeLocator.MonitorModeAuto;
    public int EdgeOffsetPercent { get; set; } = 28;
    public int ZoneLengthPercent { get; set; } = 25;
    public int Port { get; set; } = 58921;
    public string PcDisplayName { get; set; } = Environment.MachineName;
    public string DownloadDirectory { get; set; } = AppPaths.DefaultDownloadDirectory;
    public DeliveryMode DeliveryMode { get; set; } = DeliveryMode.DefaultDevice;
    public bool AutoCopyReceivedText { get; set; } = true;
    public bool TrimIdleMemory { get; set; } = true;
    public bool AutoStartOnLogin { get; set; } = true;
    public bool StartupInitialized { get; set; } = false;
    public bool HasCompletedOnboarding { get; set; } = false;
    public DateTimeOffset LastUpdateCheckUtc { get; set; } = DateTimeOffset.MinValue;
    public bool EnableDragTrigger { get; set; } = true;
    public bool EnableHotkey { get; set; } = true;
    public bool ShowCornerToast { get; set; } = true;

    public string EffectivePcName =>
        string.IsNullOrWhiteSpace(PcDisplayName) ? Environment.MachineName : PcDisplayName.Trim();

    public CrossBeamSettings CloneNormalized()
    {
        var rawPcName = string.IsNullOrWhiteSpace(PcDisplayName) ? Environment.MachineName : PcDisplayName.Trim();
        if (rawPcName.Length > 40) rawPcName = rawPcName[..40];

        var copy = new CrossBeamSettings
        {
            Edge = Enum.IsDefined(Edge) ? Edge : EdgeSide.Right,
            TargetMonitorId = string.IsNullOrWhiteSpace(TargetMonitorId) ? CrossBeam.Core.Edge.MonitorEdgeLocator.MonitorModeAuto : TargetMonitorId.Trim(),
            EdgeOffsetPercent = Math.Clamp(EdgeOffsetPercent, 5, 85),
            ZoneLengthPercent = Math.Clamp(ZoneLengthPercent, 10, 80),
            Port = (Port is >= 1024 and <= 65535) ? Port : 58921,
            PcDisplayName = rawPcName,
            DownloadDirectory = string.IsNullOrWhiteSpace(DownloadDirectory)
                ? AppPaths.DefaultDownloadDirectory
                : DownloadDirectory.Trim(),
            DeliveryMode = Enum.IsDefined(DeliveryMode) ? DeliveryMode : DeliveryMode.DefaultDevice,
            AutoCopyReceivedText = AutoCopyReceivedText,
            TrimIdleMemory = TrimIdleMemory,
            AutoStartOnLogin = AutoStartOnLogin,
            StartupInitialized = StartupInitialized,
            HasCompletedOnboarding = HasCompletedOnboarding,
            LastUpdateCheckUtc = LastUpdateCheckUtc,
            EnableDragTrigger = EnableDragTrigger,
            EnableHotkey = EnableHotkey,
            ShowCornerToast = ShowCornerToast
        };
        return copy;
    }
}

public static class AppPaths
{
    public static string DataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrossBeam");

    public static string SettingsFilePath => Path.Combine(DataRoot, "settings.json");
    public static string BondsFilePath => Path.Combine(DataRoot, "bonds.dat");
    public static string PocketFilePath => Path.Combine(DataRoot, "pocket.json");
    public static string StagingDirectory => Path.Combine(DataRoot, "Staging");

    public static string DefaultDownloadDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "CrossBeam");
}
