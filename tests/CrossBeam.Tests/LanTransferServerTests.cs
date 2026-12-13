using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CrossBeam.Core.Models;
using CrossBeam.Core.Network;
using CrossBeam.Core.Security;
using CrossBeam.Core.Storage;
using Xunit;

namespace CrossBeam.Tests;

public sealed class LanTransferServerTests
{
    private sealed class TestFixture : IAsyncDisposable
    {
        public string Root { get; }
        public string DownloadDir { get; }
        public BondManager Bonds { get; }
        public PocketStore Pocket { get; }
        public LanTransferServer Server { get; }
        public HttpClient Client { get; }
        public int Port { get; private set; }

        public TestFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "CrossBeamHttp_" + Guid.NewGuid().ToString("N"));
            DownloadDir = Path.Combine(Root, "Downloads");
            Directory.CreateDirectory(DownloadDir);

            Bonds = new BondManager(Path.Combine(Root, "bonds.dat"), new DpapiSecretProtector());
            Pocket = new PocketStore(Path.Combine(Root, "pocket.json"), Path.Combine(Root, "Staging"));
            var settings = new CrossBeamSettings { DownloadDirectory = DownloadDir };
            Server = new LanTransferServer(Bonds, Pocket, () => settings, IPAddress.Loopback);
            Client = new HttpClient();
        }

        public async Task StartAsync()
        {
            Port = await Server.StartAsync(0);
            Client.BaseAddress = new Uri($"http://127.0.0.1:{Port}");
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Server.StopAsync();
            if (Directory.Exists(Root))
                Directory.Delete(Root, true);
        }
    }

    [Fact]
    public async Task UnauthenticatedApiRequest_Returns401()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var resp = await fx.Client.GetAsync("/api/pocket");
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task PairingWorkflow_PairRequestAndApprovalIssuesWorkingToken()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var session = fx.Bonds.CreatePairingSession();
        var pairBody = JsonSerializer.Serialize(new { code = session.Code, deviceName = "Galaxy S25" });
        var pairResp = await fx.Client.PostAsync("/api/pair/request", new StringContent(pairBody, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, pairResp.StatusCode);

        using var reqDoc = JsonDocument.Parse(await pairResp.Content.ReadAsStringAsync());
        var requestId = reqDoc.RootElement.GetProperty("requestId").GetString()!;

        var approval = await fx.Bonds.ApprovePendingRequestAsync(requestId);
        Assert.True(approval.Success);

        var statusResp = await fx.Client.GetAsync($"/api/pair/status?requestId={Uri.EscapeDataString(requestId)}");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        using var statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync());
        Assert.Equal("Approved", statusDoc.RootElement.GetProperty("status").GetString());
        var secret = statusDoc.RootElement.GetProperty("secret").GetString()!;

        using var authReq = new HttpRequestMessage(HttpMethod.Get, "/api/pocket");
        authReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var pocketResp = await fx.Client.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, pocketResp.StatusCode);
    }

    [Fact]
    public async Task ChunkedBinaryUploadAndDownload_PreservesExactSha256AndSanitizesFilename()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var session = fx.Bonds.CreatePairingSession();
        var req = fx.Bonds.SubmitPairingRequest(session.Code, "Pixel")!;
        var approval = await fx.Bonds.ApprovePendingRequestAsync(req.RequestId);
        var secret = approval.RawSecret!;
        var deviceId = approval.Device!.Id;

        // 3.2 MB random binary payload upload via multipart/form-data with traversal filename
        var payload = new byte[3_200_000];
        RandomNumberGenerator.Fill(payload);
        var expectedHash = Convert.ToHexString(SHA256.HashData(payload));

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(payload);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", "../evil/../../big.bin");

        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/upload") { Content = form };
        uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var uploadResp = await fx.Client.SendAsync(uploadReq);
        Assert.Equal(HttpStatusCode.OK, uploadResp.StatusCode);

        var savedPath = Path.Combine(fx.DownloadDir, "big.bin");
        Assert.True(File.Exists(savedPath));
        var savedHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(savedPath)));
        Assert.Equal(expectedHash, savedHash);

        // Now queue outbound file PC -> Phone and download over chunked GET
        var outbound = await fx.Pocket.AddOutboundFilesAsync([savedPath], [deviceId]);
        using var dlReq = new HttpRequestMessage(HttpMethod.Get, $"/api/pocket/{outbound[0].Id}/download");
        dlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var dlResp = await fx.Client.SendAsync(dlReq);
        Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);

        var downloadedBytes = await dlResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(downloadedBytes)));
    }

    [Fact]
    public async Task InboundTextEndpoint_RejectsEmptyAndRecordsValidText()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var session = fx.Bonds.CreatePairingSession();
        var req = fx.Bonds.SubmitPairingRequest(session.Code, "Phone")!;
        var approval = await fx.Bonds.ApprovePendingRequestAsync(req.RequestId);
        var secret = approval.RawSecret!;

        PocketItem? received = null;
        fx.Server.InboundTransferReceived += item => received = item;

        using var emptyReq = new HttpRequestMessage(HttpMethod.Post, "/api/text")
        {
            Content = new StringContent("{\"text\":\"   \"}", Encoding.UTF8, "application/json")
        };
        emptyReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var emptyResp = await fx.Client.SendAsync(emptyReq);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResp.StatusCode);

        using var validReq = new HttpRequestMessage(HttpMethod.Post, "/api/text")
        {
            Content = new StringContent("{\"text\":\"https://github.com/crossbeam\"}", Encoding.UTF8, "application/json")
        };
        validReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var validResp = await fx.Client.SendAsync(validReq);
        Assert.Equal(HttpStatusCode.OK, validResp.StatusCode);
        Assert.NotNull(received);
        Assert.Equal("https://github.com/crossbeam", received!.TextContent);
        Assert.Equal(PocketItemKind.Url, received.Kind);
    }

    [Fact]
    public async Task ZeroByteUpload_SucceedsAndCreatesEmptyFile()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var session = fx.Bonds.CreatePairingSession();
        var req = fx.Bonds.SubmitPairingRequest(session.Code, "Phone")!;
        var secret = (await fx.Bonds.ApprovePendingRequestAsync(req.RequestId)).RawSecret!;

        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/upload")
        {
            Content = new ByteArrayContent([])
        };
        uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        uploadReq.Headers.Add("X-CrossBeam-Filename", "empty.txt");
        var resp = await fx.Client.SendAsync(uploadReq);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var saved = Path.Combine(fx.DownloadDir, "empty.txt");
        Assert.True(File.Exists(saved));
        Assert.Equal(0, new FileInfo(saved).Length);
    }

    [Fact]
    public async Task InterruptedMultipartUpload_Returns400AndDeletesPartialFile()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var session = fx.Bonds.CreatePairingSession();
        var req = fx.Bonds.SubmitPairingRequest(session.Code, "Phone")!;
        var secret = (await fx.Bonds.ApprovePendingRequestAsync(req.RequestId)).RawSecret!;

        using var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", fx.Port);
        await using var ns = tcp.GetStream();
        var bodyPrefix = "--BOUND\r\nContent-Disposition: form-data; name=\"file\"; filename=\"broken.bin\"\r\nContent-Type: application/octet-stream\r\n\r\nPARTIAL_BYTES_NO_CLOSE";
        var rawHttp =
            "POST /api/upload HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{fx.Port}\r\n" +
            $"Authorization: Bearer {secret}\r\n" +
            "Content-Type: multipart/form-data; boundary=BOUND\r\n" +
            $"Content-Length: {Encoding.ASCII.GetByteCount(bodyPrefix) + 500}\r\n\r\n" +
            bodyPrefix;
        await ns.WriteAsync(Encoding.ASCII.GetBytes(rawHttp));
        await ns.FlushAsync();
        tcp.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send);

        var buf = new byte[1024];
        int read = await ns.ReadAsync(buf);
        var respText = Encoding.ASCII.GetString(buf, 0, Math.Max(0, read));
        Assert.Contains("400", respText);
        Assert.Empty(Directory.GetFiles(fx.DownloadDir));
    }

    [Fact]
    public async Task StagedImagePreview_DoesNotDeleteStagedFileAndSupportsRangeAndUtf8Disposition()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var session = fx.Bonds.CreatePairingSession();
        var req = fx.Bonds.SubmitPairingRequest(session.Code, "Phone")!;
        var approval = await fx.Bonds.ApprovePendingRequestAsync(req.RequestId);
        var secret = approval.RawSecret!;
        var deviceId = approval.Device!.Id;

        var imgBytes = Enumerable.Range(0, 500).Select(i => (byte)(i & 0xFF)).ToArray();
        var item = await fx.Pocket.AddOutboundStagedBytesAsync("clip_फ़ोटो.png", imgBytes, "image/png", [deviceId]);

        using var previewReq = new HttpRequestMessage(HttpMethod.Get, $"/api/pocket/{item.Id}/download?preview=1");
        previewReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var previewResp = await fx.Client.SendAsync(previewReq);
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);

        // Partial Range fetch after preview must still work (206 Partial Content)
        using var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/pocket/{item.Id}/download");
        rangeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        rangeReq.Headers.Range = new RangeHeaderValue(100, 199);
        var rangeResp = await fx.Client.SendAsync(rangeReq);
        Assert.Equal(HttpStatusCode.PartialContent, rangeResp.StatusCode);
        var slice = await rangeResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(imgBytes[100..200], slice);
        Assert.Contains("filename*=", rangeResp.Content.Headers.ContentDisposition?.ToString() ?? string.Empty);

        // Full download after preview must still succeed with exact bytes
        using var dlReq = new HttpRequestMessage(HttpMethod.Get, $"/api/pocket/{item.Id}/download");
        dlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var dlResp = await fx.Client.SendAsync(dlReq);
        Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);
        Assert.Equal(imgBytes, await dlResp.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ExpiredOrReplayedPairRequest_Returns403()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var session = fx.Bonds.CreatePairingSession();
        var body = JsonSerializer.Serialize(new { code = session.Code, deviceName = "Phone 1" });
        var first = await fx.Client.PostAsync("/api/pair/request", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var replay = await fx.Client.PostAsync("/api/pair/request", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);

        var expired = fx.Bonds.CreatePairingSession(TimeSpan.FromSeconds(-5));
        var expBody = JsonSerializer.Serialize(new { code = expired.Code, deviceName = "Late" });
        var expResp = await fx.Client.PostAsync("/api/pair/request", new StringContent(expBody, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, expResp.StatusCode);
    }

    [Fact]
    public async Task DualModeAnyBind_ServesIpv4AndIpv6LoopbackAndFavicon()
    {
        var root = Path.Combine(Path.GetTempPath(), "CrossBeamDual_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var bonds = new BondManager(Path.Combine(root, "bonds.dat"), new DpapiSecretProtector());
        var pocket = new PocketStore(Path.Combine(root, "pocket.json"), Path.Combine(root, "Staging"));
        await using var server = new LanTransferServer(bonds, pocket, () => new CrossBeamSettings(), IPAddress.Any);
        try
        {
            int port = await server.StartAsync(0);
            using var http = new HttpClient();
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://127.0.0.1:{port}/")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://[::1]:{port}/")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://[::1]:{port}/favicon.ico")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"http://[::1]:{port}/icon-512.png")).StatusCode);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task TlsClientHelloOnHttpPort_ClosesImmediatelyWithoutHanging()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        using var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", fx.Port);
        await using var ns = tcp.GetStream();
        ns.ReadTimeout = 1000;
        byte[] tlsHello = [0x16, 0x03, 0x01, 0x00, 0x05, 0x01, 0x00, 0x00, 0x01, 0x00];
        await ns.WriteAsync(tlsHello);
        await ns.FlushAsync();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var buf = new byte[16];
        int read = await ns.ReadAsync(buf);
        sw.Stop();

        Assert.Equal(0, read);
        Assert.True(sw.ElapsedMilliseconds < 500);
    }

    [Fact]
    public async Task PhoneRenameAndCustomPcName_WorkAcrossApi()
    {
        var root = Path.Combine(Path.GetTempPath(), "CrossBeamRename_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var bonds = new BondManager(Path.Combine(root, "bonds.dat"), new DpapiSecretProtector());
        var pocket = new PocketStore(Path.Combine(root, "pocket.json"), Path.Combine(root, "Staging"));
        var settings = new CrossBeamSettings { PcDisplayName = "Neel Studio PC" };
        await using var server = new LanTransferServer(bonds, pocket, () => settings, IPAddress.Loopback);
        try
        {
            int port = await server.StartAsync(0);
            var s = bonds.CreatePairingSession();
            var req = bonds.SubmitPairingRequest(s.Code, "Old Phone")!;
            var secret = (await bonds.ApprovePendingRequestAsync(req.RequestId)).RawSecret!;

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            using var infoReq = new HttpRequestMessage(HttpMethod.Get, "/api/info");
            infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            var infoResp = await http.SendAsync(infoReq);
            var infoJson = await infoResp.Content.ReadAsStringAsync();
            Assert.Contains("Neel Studio PC", infoJson);

            using var renReq = new HttpRequestMessage(HttpMethod.Post, "/api/device/rename")
            {
                Content = new StringContent("{\"name\":\"Neel iPhone 16\"}", Encoding.UTF8, "application/json")
            };
            renReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            var renResp = await http.SendAsync(renReq);
            Assert.Equal(HttpStatusCode.OK, renResp.StatusCode);
            Assert.Equal("Neel iPhone 16", bonds.GetDevices()[0].Name);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InboundSentItemIsVisibleInPhonePocketAndCanBeDeleted()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var s = fx.Bonds.CreatePairingSession();
        var req = fx.Bonds.SubmitPairingRequest(s.Code, "Phone")!;
        var secret = (await fx.Bonds.ApprovePendingRequestAsync(req.RequestId)).RawSecret!;

        using var sendReq = new HttpRequestMessage(HttpMethod.Post, "/api/text")
        {
            Content = new StringContent("{\"text\":\"sent-from-phone\"}", Encoding.UTF8, "application/json")
        };
        sendReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var sendResp = await fx.Client.SendAsync(sendReq);
        Assert.Equal(HttpStatusCode.OK, sendResp.StatusCode);

        using var pocketReq = new HttpRequestMessage(HttpMethod.Get, "/api/pocket");
        pocketReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var pocketJson = await (await fx.Client.SendAsync(pocketReq)).Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(pocketJson);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("PhoneToPc", items[0].GetProperty("direction").GetString());
        var itemId = items[0].GetProperty("id").GetString()!;

        using var delReq = new HttpRequestMessage(HttpMethod.Post, $"/api/pocket/{itemId}/delete");
        delReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var delResp = await fx.Client.SendAsync(delReq);
        Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);

        using var pocketReq2 = new HttpRequestMessage(HttpMethod.Get, "/api/pocket");
        pocketReq2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var pocketJson2 = await (await fx.Client.SendAsync(pocketReq2)).Content.ReadAsStringAsync();
        using var doc2 = JsonDocument.Parse(pocketJson2);
        Assert.Equal(0, doc2.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ManifestEndpoint_WithBondQuery_SetsStartUrlAndScope()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        var plainResp = await fx.Client.GetAsync("/manifest.json");
        Assert.Equal(HttpStatusCode.OK, plainResp.StatusCode);
        using (var plainDoc = JsonDocument.Parse(await plainResp.Content.ReadAsStringAsync()))
        {
            Assert.False(plainDoc.RootElement.TryGetProperty("start_url", out _));
        }

        var bondedResp = await fx.Client.GetAsync("/manifest.json?bond=tok_abc123");
        Assert.Equal(HttpStatusCode.OK, bondedResp.StatusCode);
        using (var bondedDoc = JsonDocument.Parse(await bondedResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("/#bond=tok_abc123", bondedDoc.RootElement.GetProperty("start_url").GetString());
            Assert.Equal("/", bondedDoc.RootElement.GetProperty("scope").GetString());
        }
    }

    [Fact]
    public async Task SameDeviceHttpRePair_SucceedsWhenThreeSlotsFull()
    {
        await using var fx = new TestFixture();
        await fx.StartAsync();

        foreach (var name in new[] { "iPhone", "Pixel", "iPad" })
        {
            var s = fx.Bonds.CreatePairingSession();
            var body = JsonSerializer.Serialize(new { code = s.Code, deviceName = name, clientId = "cid-" + name });
            var resp = await fx.Client.PostAsync("/api/pair/request", new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var d = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var approval = await fx.Bonds.ApprovePendingRequestAsync(d.RootElement.GetProperty("requestId").GetString()!);
            Assert.True(approval.Success);
        }

        // Same device re-pairs (isolated storage -> new clientId, same IP & name)
        var sRe = fx.Bonds.CreatePairingSession();
        var reBody = JsonSerializer.Serialize(new { code = sRe.Code, deviceName = "iPhone", clientId = "cid-ios-standalone" });
        var reResp = await fx.Client.PostAsync("/api/pair/request", new StringContent(reBody, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, reResp.StatusCode);
        using var reDoc = JsonDocument.Parse(await reResp.Content.ReadAsStringAsync());
        var reApproval = await fx.Bonds.ApprovePendingRequestAsync(reDoc.RootElement.GetProperty("requestId").GetString()!);
        Assert.True(reApproval.Success);
        Assert.Equal(3, fx.Bonds.GetDevices().Count);
    }
}
