using System.Text;
using System.Text.Json;
using CrossBeam.Core.Models;
using CrossBeam.Core.Security;

namespace CrossBeam.Core.Storage;

/// <summary>Persistent transfer pocket supporting path-streamed files, staged virtual drops, and auto-cleanup.</summary>
public sealed class PocketStore
{
    private const int MaxHistoryItems = 250;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _pocketFilePath;
    private readonly string _stagingDirectory;
    private readonly object _sync = new();
    private readonly List<PocketItem> _items = new();

    public event Action? Changed;

    public PocketStore(string? pocketFilePath = null, string? stagingDirectory = null)
    {
        _pocketFilePath = string.IsNullOrWhiteSpace(pocketFilePath) ? AppPaths.PocketFilePath : pocketFilePath;
        _stagingDirectory = string.IsNullOrWhiteSpace(stagingDirectory) ? AppPaths.StagingDirectory : stagingDirectory;
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_pocketFilePath))
            return;

        try
        {
            var json = await File.ReadAllTextAsync(_pocketFilePath, ct).ConfigureAwait(false);
            var loaded = JsonSerializer.Deserialize<List<PocketItem>>(json, JsonOptions);
            if (loaded is null)
                return;

            lock (_sync)
            {
                _items.Clear();
                foreach (var item in loaded)
                {
                    ReconcileStatusLocked(item);
                    _items.Add(item);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Keep store functional if pocket file was externally corrupted.
        }
    }

    public async Task<IReadOnlyList<PocketItem>> AddOutboundFilesAsync(
        IEnumerable<string> paths,
        IReadOnlyList<string> targetDeviceIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var targets = targetDeviceIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        var created = new List<PocketItem>();

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            var fullPath = Path.GetFullPath(rawPath);
            if (Directory.Exists(fullPath))
            {
                var stagedZip = await FolderArchiver.CreateZipAsync(fullPath, _stagingDirectory, ct).ConfigureAwait(false);
                var info = new FileInfo(stagedZip);
                created.Add(new PocketItem
                {
                    Kind = PocketItemKind.FolderArchive,
                    Direction = TransferDirection.PcToPhone,
                    DisplayName = info.Name,
                    SourcePath = fullPath,
                    StagedPath = stagedZip,
                    SizeBytes = info.Length,
                    MimeType = "application/zip",
                    TargetDeviceIds = [.. targets]
                });
            }
            else if (File.Exists(fullPath))
            {
                var info = new FileInfo(fullPath);
                created.Add(new PocketItem
                {
                    Kind = FolderArchiver.IsImageExtension(info.Name) ? PocketItemKind.Image : PocketItemKind.File,
                    Direction = TransferDirection.PcToPhone,
                    DisplayName = info.Name,
                    SourcePath = fullPath,
                    SizeBytes = info.Length,
                    MimeType = FolderArchiver.GetMimeType(info.Name),
                    TargetDeviceIds = [.. targets]
                });
            }
        }

        if (created.Count > 0)
        {
            lock (_sync)
            {
                foreach (var item in created)
                    _items.Insert(0, item);
                TrimHistoryLocked();
            }
            await PersistAsync(ct).ConfigureAwait(false);
            Changed?.Invoke();
        }

        return created.Select(CloneItem).ToList();
    }

    public async Task<PocketItem> AddOutboundTextAsync(
        string text,
        IReadOnlyList<string> targetDeviceIds,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var trimmed = text.Trim();
        var isUrl = Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        var targets = targetDeviceIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        var item = new PocketItem
        {
            Kind = isUrl ? PocketItemKind.Url : PocketItemKind.Text,
            Direction = TransferDirection.PcToPhone,
            DisplayName = trimmed.Length > 80 ? trimmed[..80] + "..." : trimmed,
            TextContent = trimmed,
            SizeBytes = Encoding.UTF8.GetByteCount(trimmed),
            MimeType = "text/plain",
            TargetDeviceIds = targets
        };

        lock (_sync)
        {
            _items.Insert(0, item);
            TrimHistoryLocked();
        }

        await PersistAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
        return CloneItem(item);
    }

    public async Task<PocketItem> AddOutboundStagedBytesAsync(
        string fileName,
        byte[] data,
        string mimeType,
        IReadOnlyList<string> targetDeviceIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        var destPath = FilenameSanitizer.ResolveUniqueSafePath(_stagingDirectory, fileName);
        await File.WriteAllBytesAsync(destPath, data, ct).ConfigureAwait(false);

        var targets = targetDeviceIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        var item = new PocketItem
        {
            Kind = FolderArchiver.IsImageExtension(destPath) ? PocketItemKind.Image : PocketItemKind.File,
            Direction = TransferDirection.PcToPhone,
            DisplayName = Path.GetFileName(destPath),
            StagedPath = destPath,
            SizeBytes = data.LongLength,
            MimeType = string.IsNullOrWhiteSpace(mimeType) ? FolderArchiver.GetMimeType(destPath) : mimeType,
            TargetDeviceIds = targets
        };

        lock (_sync)
        {
            _items.Insert(0, item);
            TrimHistoryLocked();
        }

        await PersistAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
        return CloneItem(item);
    }

    public async Task RecordInboundItemAsync(PocketItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Direction = TransferDirection.PhoneToPc;
        item.Status = PocketItemStatus.Completed;

        lock (_sync)
        {
            _items.Insert(0, CloneItem(item));
            TrimHistoryLocked();
        }

        await PersistAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public async Task MarkDeliveredAsync(string itemId, string deviceId, CancellationToken ct = default)
    {
        string? stagedToDelete = null;
        bool updated = false;

        lock (_sync)
        {
            var item = _items.FirstOrDefault(i => i.Id == itemId);
            if (item is null)
                return;

            if (!item.DeliveredDeviceIds.Contains(deviceId, StringComparer.Ordinal))
            {
                item.DeliveredDeviceIds.Add(deviceId);
                updated = true;
            }

            bool allTargetsDelivered = item.TargetDeviceIds.Count == 0
                ? item.DeliveredDeviceIds.Count > 0
                : item.TargetDeviceIds.All(t => item.DeliveredDeviceIds.Contains(t, StringComparer.Ordinal));

            if (allTargetsDelivered)
            {
                item.Status = PocketItemStatus.Delivered;
                if (!string.IsNullOrEmpty(item.StagedPath) && File.Exists(item.StagedPath))
                {
                    stagedToDelete = item.StagedPath;
                    item.StagedPath = null;
                }
            }
        }

        if (!string.IsNullOrEmpty(stagedToDelete))
        {
            try { File.Delete(stagedToDelete); } catch { /* ignore transient lock */ }
        }

        if (updated)
        {
            await PersistAsync(ct).ConfigureAwait(false);
            Changed?.Invoke();
        }
    }

    public PocketItem? GetById(string itemId)
    {
        lock (_sync)
        {
            var item = _items.FirstOrDefault(i => i.Id == itemId);
            if (item is null)
                return null;
            ReconcileStatusLocked(item);
            return CloneItem(item);
        }
    }

    public IReadOnlyList<PocketItem> GetItemsForDevice(string deviceId)
    {
        lock (_sync)
        {
            var list = new List<PocketItem>();
            foreach (var item in _items)
            {
                ReconcileStatusLocked(item);
                if (item.Direction == TransferDirection.PcToPhone &&
                    (item.TargetDeviceIds.Count == 0 || item.TargetDeviceIds.Contains(deviceId, StringComparer.Ordinal)))
                {
                    list.Add(CloneItem(item));
                }
            }
            return list;
        }
    }

    public IReadOnlyList<PocketItem> GetItemsVisibleToDevice(string deviceId)
    {
        lock (_sync)
        {
            var list = new List<PocketItem>();
            foreach (var item in _items)
            {
                ReconcileStatusLocked(item);
                bool isOutboundForDevice = item.Direction == TransferDirection.PcToPhone &&
                    (item.TargetDeviceIds.Count == 0 || item.TargetDeviceIds.Contains(deviceId, StringComparer.Ordinal));
                bool isInboundFromDevice = item.Direction == TransferDirection.PhoneToPc &&
                    (item.ShareToAllDevices || string.IsNullOrEmpty(item.SourceDeviceId) || item.SourceDeviceId == deviceId);
                if (isOutboundForDevice || isInboundFromDevice)
                    list.Add(CloneItem(item));
            }
            return list;
        }
    }

    public async Task<bool> DeleteItemAsync(string itemId, CancellationToken ct = default)
    {
        string? stagedToDelete = null;
        bool removed = false;
        lock (_sync)
        {
            int idx = _items.FindIndex(i => i.Id == itemId);
            if (idx >= 0)
            {
                stagedToDelete = _items[idx].StagedPath;
                _items.RemoveAt(idx);
                removed = true;
            }
        }

        if (!removed)
            return false;

        if (!string.IsNullOrEmpty(stagedToDelete))
        {
            try { if (File.Exists(stagedToDelete)) File.Delete(stagedToDelete); } catch { }
        }

        await PersistAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
        return true;
    }

    public IReadOnlyList<PocketItem> GetAllItems()
    {
        lock (_sync)
        {
            foreach (var item in _items)
                ReconcileStatusLocked(item);
            return _items.Select(CloneItem).ToList();
        }
    }

    public int PruneExpiredStaging(TimeSpan maxAge)
    {
        if (!Directory.Exists(_stagingDirectory))
            return 0;

        var cutoff = DateTime.UtcNow.Subtract(maxAge);
        int removed = 0;
        foreach (var file in Directory.EnumerateFiles(_stagingDirectory))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                    removed++;
                }
            }
            catch
            {
                // Ignore locked files
            }
        }
        return removed;
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        List<string> stagedFiles;
        lock (_sync)
        {
            stagedFiles = _items
                .Select(i => i.StagedPath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Cast<string>()
                .ToList();
            _items.Clear();
        }

        foreach (var path in stagedFiles)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        await PersistAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private async Task PersistAsync(CancellationToken ct)
    {
        List<PocketItem> snapshot;
        lock (_sync)
        {
            snapshot = _items.Select(CloneItem).ToList();
        }

        var dir = Path.GetDirectoryName(_pocketFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = _pocketFilePath + ".tmp." + Guid.NewGuid().ToString("N");
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        await File.WriteAllTextAsync(tmp, json, ct).ConfigureAwait(false);
        File.Move(tmp, _pocketFilePath, overwrite: true);
    }

    private static void ReconcileStatusLocked(PocketItem item)
    {
        if (item.Direction != TransferDirection.PcToPhone)
            return;

        if (item.Kind is PocketItemKind.Text or PocketItemKind.Url)
            return;

        if (item.Status == PocketItemStatus.Delivered)
            return;

        if (item.ActiveFilePath is null)
            item.Status = PocketItemStatus.SourceMissing;
    }

    private void TrimHistoryLocked()
    {
        while (_items.Count > MaxHistoryItems)
            _items.RemoveAt(_items.Count - 1);
    }

    private static PocketItem CloneItem(PocketItem i) => new()
    {
        Id = i.Id,
        Kind = i.Kind,
        Direction = i.Direction,
        DisplayName = i.DisplayName,
        TextContent = i.TextContent,
        SourcePath = i.SourcePath,
        StagedPath = i.StagedPath,
        SavedLocalPath = i.SavedLocalPath,
        SourceDeviceId = i.SourceDeviceId,
        ShareToAllDevices = i.ShareToAllDevices,
        SizeBytes = i.SizeBytes,
        MimeType = i.MimeType,
        CreatedUtc = i.CreatedUtc,
        TargetDeviceIds = [.. i.TargetDeviceIds],
        DeliveredDeviceIds = [.. i.DeliveredDeviceIds],
        Status = i.Status
    };
}
