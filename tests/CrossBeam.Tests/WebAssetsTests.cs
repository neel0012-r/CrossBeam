using System.Net;
using System.Text.Json;
using CrossBeam.Core.Models;
using CrossBeam.Core.Network;
using CrossBeam.Core.Security;
using CrossBeam.Core.Storage;
using Xunit;

namespace CrossBeam.Tests;

public sealed class WebAssetsTests
{
    [Fact]
    public void EmbeddedWebAssets_ExistAndContainNoExternalCdns()
    {
        var asm = typeof(LanTransferServer).Assembly;
        var names = asm.GetManifestResourceNames();

        foreach (var file in new[] { "index.html", "app.css", "app.js", "sw.js", "manifest.json" })
        {
            var res = names.FirstOrDefault(n => n.EndsWith("." + file, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(res);
            using var s = asm.GetManifestResourceStream(res!)!;
            using var sr = new StreamReader(s);
            var text = sr.ReadToEnd();
            Assert.False(string.IsNullOrWhiteSpace(text));

            if (file == "index.html")
            {
                Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("http://", text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("id=\"galleryInput\"", text, StringComparison.Ordinal);
                Assert.Contains("id=\"fileInput\"", text, StringComparison.Ordinal);
                Assert.Contains("id=\"cameraInput\"", text, StringComparison.Ordinal);
                Assert.Contains("id=\"videoInput\"", text, StringComparison.Ordinal);
                Assert.Contains("id=\"cameraChoice\"", text, StringComparison.Ordinal);
                Assert.DoesNotContain("new DataTransfer", text, StringComparison.Ordinal);
            }
            if (file == "app.js")
            {
                Assert.Contains("galleryInput", text, StringComparison.Ordinal);
                Assert.Contains("videoInput", text, StringComparison.Ordinal);
                Assert.Contains("/manifest.json?bond=", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Clipboard permission denied", text, StringComparison.Ordinal);
            }
            if (file == "manifest.json")
            {
                using var doc = JsonDocument.Parse(text);
                Assert.Equal("CrossBeam", doc.RootElement.GetProperty("short_name").GetString());
                Assert.False(doc.RootElement.TryGetProperty("start_url", out _));
            }
        }
    }

    [Fact]
    public async Task LanTransferServer_ServesMobilePwaRootAndManifest()
    {
        var root = Path.Combine(Path.GetTempPath(), "CrossBeamWeb_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var bonds = new BondManager(Path.Combine(root, "bonds.dat"), new DpapiSecretProtector());
        var pocket = new PocketStore(Path.Combine(root, "pocket.json"), Path.Combine(root, "Staging"));
        await using var server = new LanTransferServer(bonds, pocket, () => new CrossBeamSettings(), IPAddress.Loopback);
        try
        {
            int port = await server.StartAsync(0);
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            var htmlResp = await http.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
            var html = await htmlResp.Content.ReadAsStringAsync();
            Assert.Contains("CrossBeam", html, StringComparison.Ordinal);

            var manifestResp = await http.GetAsync("/manifest.json");
            Assert.Equal(HttpStatusCode.OK, manifestResp.StatusCode);

            var swResp = await http.GetAsync("/sw.js");
            Assert.Equal(HttpStatusCode.OK, swResp.StatusCode);

            // Verify HEAD download headers work (required by Android/iOS download managers for large MP4 files)
            var approve = await bonds.ApprovePendingRequestAsync(
                bonds.SubmitPairingRequest(bonds.CreatePairingSession().Code, "Phone1")!.RequestId);
            var approve2 = await bonds.ApprovePendingRequestAsync(
                bonds.SubmitPairingRequest(bonds.CreatePairingSession().Code, "Phone2")!.RequestId);
            var sampleFile = Path.Combine(root, "sample_video.mp4");
            await File.WriteAllBytesAsync(sampleFile, new byte[8192]);
            var added = await pocket.AddOutboundFilesAsync([sampleFile], [approve.Device!.Id]);
            var headReq = new HttpRequestMessage(HttpMethod.Head, $"/api/pocket/{added[0].Id}/download?token={approve.RawSecret}");
            var headResp = await http.SendAsync(headReq);
            Assert.Equal(HttpStatusCode.OK, headResp.StatusCode);
            Assert.Equal(8192, headResp.Content.Headers.ContentLength);
            Assert.Equal("video/mp4", headResp.Content.Headers.ContentType?.MediaType);
            // HEAD must NOT mark the item as delivered
            Assert.Empty(pocket.GetById(added[0].Id)!.DeliveredDeviceIds);

            // Verify Phone1 ShareToAllDevices text relays cleanly to Phone2
            var sharedItem = new PocketItem
            {
                Kind = PocketItemKind.Text,
                Direction = TransferDirection.PhoneToPc,
                DisplayName = "Shared to all",
                TextContent = "hello all phones",
                SourceDeviceId = approve.Device.Id,
                ShareToAllDevices = true
            };
            await pocket.RecordInboundItemAsync(sharedItem);
            Assert.Contains(pocket.GetItemsVisibleToDevice(approve2.Device!.Id), i => i.TextContent == "hello all phones");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
