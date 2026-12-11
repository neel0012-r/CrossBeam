using CrossBeam.Core.Models;
using CrossBeam.Core.Storage;
using Xunit;

namespace CrossBeam.Tests;

public sealed class PocketStoreTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "CrossBeamPocket_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task AddOutboundFiles_PersistsAcrossReloadAndMarksMissingSourceGracefully()
    {
        var root = CreateTempDir();
        try
        {
            var pocketPath = Path.Combine(root, "pocket.json");
            var stagingDir = Path.Combine(root, "Staging");
            var srcFile = Path.Combine(root, "movie.mp4");
            await File.WriteAllTextAsync(srcFile, "fake-video-content");

            var store = new PocketStore(pocketPath, stagingDir);
            var added = await store.AddOutboundFilesAsync([srcFile], ["dev1"]);
            Assert.Single(added);
            Assert.Equal(srcFile, added[0].SourcePath);

            // Simulate user deleting original file while Worker was offline
            File.Delete(srcFile);

            var reloaded = new PocketStore(pocketPath, stagingDir);
            await reloaded.LoadAsync();
            var items = reloaded.GetItemsForDevice("dev1");

            Assert.Single(items);
            Assert.Equal(PocketItemStatus.SourceMissing, items[0].Status);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task AddOutboundFiles_ArchivesDroppedDirectoryToStagingAndCleansAfterDelivery()
    {
        var root = CreateTempDir();
        try
        {
            var pocketPath = Path.Combine(root, "pocket.json");
            var stagingDir = Path.Combine(root, "Staging");
            var folderToSend = Path.Combine(root, "MyNotes");
            Directory.CreateDirectory(folderToSend);
            await File.WriteAllTextAsync(Path.Combine(folderToSend, "a.txt"), "hello world");

            var store = new PocketStore(pocketPath, stagingDir);
            var added = await store.AddOutboundFilesAsync([folderToSend], ["dev1", "dev2"]);
            Assert.Single(added);
            var item = added[0];
            Assert.Equal(PocketItemKind.FolderArchive, item.Kind);
            Assert.True(File.Exists(item.StagedPath));

            // Deliver to first device only: staged archive must still exist for dev2
            await store.MarkDeliveredAsync(item.Id, "dev1");
            Assert.True(File.Exists(item.StagedPath));

            // Deliver to second device: staged archive must auto-clean
            await store.MarkDeliveredAsync(item.Id, "dev2");
            Assert.False(File.Exists(item.StagedPath));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PruneExpiredStaging_RemovesFilesOlderThanTtl()
    {
        var root = CreateTempDir();
        try
        {
            var pocketPath = Path.Combine(root, "pocket.json");
            var stagingDir = Path.Combine(root, "Staging");
            Directory.CreateDirectory(stagingDir);

            var oldFile = Path.Combine(stagingDir, "old.zip");
            var freshFile = Path.Combine(stagingDir, "fresh.zip");
            File.WriteAllText(oldFile, "old");
            File.WriteAllText(freshFile, "fresh");
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-8));

            var store = new PocketStore(pocketPath, stagingDir);
            int removed = store.PruneExpiredStaging(TimeSpan.FromDays(7));

            Assert.Equal(1, removed);
            Assert.False(File.Exists(oldFile));
            Assert.True(File.Exists(freshFile));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task DeleteItemAsync_RemovesItemAndStagedZipWithoutDeletingOriginalSource()
    {
        var root = CreateTempDir();
        try
        {
            var pocketPath = Path.Combine(root, "pocket.json");
            var stagingDir = Path.Combine(root, "Staging");
            var srcFile = Path.Combine(root, "keepme.txt");
            await File.WriteAllTextAsync(srcFile, "important");

            var store = new PocketStore(pocketPath, stagingDir);
            var files = await store.AddOutboundFilesAsync([srcFile], ["dev1"]);
            var staged = await store.AddOutboundStagedBytesAsync("snap.png", [1, 2, 3], "image/png", ["dev1"]);
            Assert.True(File.Exists(staged.StagedPath));

            Assert.True(await store.DeleteItemAsync(files[0].Id));
            Assert.True(await store.DeleteItemAsync(staged.Id));
            Assert.True(File.Exists(srcFile));
            Assert.False(File.Exists(staged.StagedPath));
            Assert.Empty(store.GetAllItems());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task GetItemsVisibleToDevice_IncludesInboundSentByThatPhone()
    {
        var root = CreateTempDir();
        try
        {
            var store = new PocketStore(Path.Combine(root, "pocket.json"), Path.Combine(root, "Staging"));
            await store.AddOutboundTextAsync("From PC", ["dev1"]);
            await store.RecordInboundItemAsync(new PocketItem
            {
                Kind = PocketItemKind.Text,
                DisplayName = "From Phone",
                TextContent = "From Phone",
                SourceDeviceId = "dev1"
            });
            await store.RecordInboundItemAsync(new PocketItem
            {
                Kind = PocketItemKind.Text,
                DisplayName = "Other Phone",
                TextContent = "Other Phone",
                SourceDeviceId = "dev2"
            });

            var dev1Items = store.GetItemsVisibleToDevice("dev1");
            Assert.Equal(2, dev1Items.Count);
            Assert.Contains(dev1Items, i => i.Direction == TransferDirection.PcToPhone && i.TextContent == "From PC");
            Assert.Contains(dev1Items, i => i.Direction == TransferDirection.PhoneToPc && i.TextContent == "From Phone");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
