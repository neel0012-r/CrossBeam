using CrossBeam.Core.Models;
using CrossBeam.Core.Storage;
using Xunit;

namespace CrossBeam.Tests;

public sealed class SettingsStoreTests
{
    [Fact]
    public async Task SettingsStore_RoundTripPersistsAndClampsInvalidValues()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "CrossBeamSettings_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "settings.json");
            var store = new SettingsStore(filePath);

            var initial = await store.LoadAsync();
            Assert.Equal(EdgeSide.Right, initial.Edge);
            Assert.Equal(58921, initial.Port);

            var updated = new CrossBeamSettings
            {
                Edge = EdgeSide.Top,
                DeliveryMode = DeliveryMode.AskEveryTime,
                Port = 80,
                EdgeOffsetPercent = 999,
                ZoneLengthPercent = 2,
                AutoCopyReceivedText = false,
                TrimIdleMemory = true,
                DownloadDirectory = Path.Combine(tempDir, "Downloads")
            };

            await store.SaveAsync(updated);
            var reloaded = await store.LoadAsync();

            Assert.Equal(EdgeSide.Top, reloaded.Edge);
            Assert.Equal(DeliveryMode.AskEveryTime, reloaded.DeliveryMode);
            Assert.Equal(58921, reloaded.Port);
            Assert.InRange(reloaded.EdgeOffsetPercent, 5, 85);
            Assert.InRange(reloaded.ZoneLengthPercent, 10, 80);
            Assert.False(reloaded.AutoCopyReceivedText);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
