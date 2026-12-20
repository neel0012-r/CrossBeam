namespace CrossBeam.Core.Models;

public enum PocketItemKind
{
    File = 0,
    Image = 1,
    FolderArchive = 2,
    Text = 3,
    Url = 4
}

public enum TransferDirection
{
    PcToPhone = 0,
    PhoneToPc = 1
}

public enum PocketItemStatus
{
    Pending = 0,
    Delivered = 1,
    SourceMissing = 2,
    Completed = 3
}

/// <summary>A single beamed file, folder archive, image, link, or text entry.</summary>
public sealed class PocketItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public PocketItemKind Kind { get; set; }
    public TransferDirection Direction { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? TextContent { get; set; }
    public string? SourcePath { get; set; }
    public string? StagedPath { get; set; }
    public string? SavedLocalPath { get; set; }
    public string? SourceDeviceId { get; set; }
    public bool ShareToAllDevices { get; set; }
    public long SizeBytes { get; set; }
    public string MimeType { get; set; } = "application/octet-stream";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<string> TargetDeviceIds { get; set; } = new();
    public List<string> DeliveredDeviceIds { get; set; } = new();
    public PocketItemStatus Status { get; set; } = PocketItemStatus.Pending;

    public string? ActiveFilePath =>
        !string.IsNullOrEmpty(StagedPath) && File.Exists(StagedPath)
            ? StagedPath
            : (!string.IsNullOrEmpty(SourcePath) && File.Exists(SourcePath)
                ? SourcePath
                : (ShareToAllDevices && !string.IsNullOrEmpty(SavedLocalPath) && File.Exists(SavedLocalPath) ? SavedLocalPath : null));
}
