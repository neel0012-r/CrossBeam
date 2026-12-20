using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CrossBeam.Core.Models;
using CrossBeam.Core.Security;
using CrossBeam.Core.Storage;

namespace CrossBeam.Core.Network;

/// <summary>User-mode TcpListener HTTP/1.1 + SSE server with 64 KB chunked streaming and LAN isolation.</summary>
public sealed class LanTransferServer : IAsyncDisposable, IDisposable
{
    private const int StreamBufferSize = 256 * 1024;
    private const int MaxHeaderBytes = 32 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly BondManager _bonds;
    private readonly PocketStore _pocket;
    private readonly Func<CrossBeamSettings> _settingsProvider;
    private readonly IPAddress _bindAddress;
    private readonly ConcurrentDictionary<string, SseClient> _sseClients = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private MdnsResponder? _mdns;

    private long _totalConnections;
    private string? _lastRemoteClient;

    public int BoundPort { get; private set; }
    public bool IsRunning => _listener is not null;
    public int ActiveClientCount => _sseClients.Values.Select(c => c.DeviceId).Distinct(StringComparer.Ordinal).Count();
    public long TotalConnections => Interlocked.Read(ref _totalConnections);
    public string? LastRemoteClient => _lastRemoteClient;

    public IReadOnlyList<string> GetActiveDeviceIds() =>
        _sseClients.Values.Select(c => c.DeviceId).Distinct(StringComparer.Ordinal).ToList();

    public event Action<PendingPairRequest>? PairingRequested;
    public event Action<PocketItem>? InboundTransferReceived;
    public event Action<int>? ActiveSseClientsChanged;
    public event Action? ClientTrafficObserved;

    private sealed class SseClient(string id, string deviceId, Stream stream, CancellationTokenSource cts) : IDisposable
    {
        public string Id { get; } = id;
        public string DeviceId { get; } = deviceId;
        public Stream Stream { get; } = stream;
        public CancellationTokenSource Cts { get; } = cts;
        public SemaphoreSlim WriteLock { get; } = new(1, 1);

        public void Dispose()
        {
            try { Cts.Cancel(); } catch { }
            try { Stream.Dispose(); } catch { }
            Cts.Dispose();
            WriteLock.Dispose();
        }
    }

    public LanTransferServer(
        BondManager bonds,
        PocketStore pocket,
        Func<CrossBeamSettings> settingsProvider,
        IPAddress? bindAddress = null)
    {
        _bonds = bonds;
        _pocket = pocket;
        _settingsProvider = settingsProvider;
        _bindAddress = bindAddress ?? IPAddress.Any;
    }

    public async Task<int> StartAsync(int port, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_listener is not null)
                return BoundPort;

            TcpListener listener;
            if (_bindAddress.Equals(IPAddress.Any))
            {
                listener = new TcpListener(IPAddress.IPv6Any, port);
                listener.Server.DualMode = true;
            }
            else
            {
                listener = new TcpListener(_bindAddress, port);
            }
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start(64);
            BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;

            _listener = listener;
            _cts = new CancellationTokenSource();
            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);

            if (!IPAddress.IsLoopback(_bindAddress))
            {
                _mdns = new MdnsResponder(LanAddressResolver.GetMachineSlug(), LanAddressResolver.GetPreferredLanIPv4);
                _mdns.Start();
            }

            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            return BoundPort;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            _mdns?.Dispose();
            _mdns = null;

            _cts?.Cancel();
            try { _listener?.Stop(); } catch { }
            _listener = null;

            foreach (var kv in _sseClients)
            {
                if (_sseClients.TryRemove(kv.Key, out var client))
                    client.Dispose();
            }
            ActiveSseClientsChanged?.Invoke(0);

            if (_acceptTask is not null)
            {
                try { await _acceptTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
                _acceptTask = null;
            }

            _cts?.Dispose();
            _cts = null;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());
    public void Dispose() => StopAsync().GetAwaiter().GetResult();

    public Task NotifyPocketUpdatedAsync() => BroadcastSseEventAsync("pocket_updated", "{}");

    public Task PingBondedClientsAsync() => BroadcastSseEventAsync("ping", JsonSerializer.Serialize(new { pc = _settingsProvider().EffectivePcName }, JsonOptions));

    public Task NotifyDeviceRevokedAsync(string deviceId) => BroadcastSseEventAsync("revoked", "{}", targetDeviceId: deviceId);

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        _ = BroadcastSseEventAsync("network_changed", "{}");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Keep listener alive on transient socket accept error.
            }
        }
    }

    private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken serverCt)
    {
        using (tcpClient)
        {
            try
            {
                tcpClient.NoDelay = true;
                tcpClient.SendBufferSize = StreamBufferSize;
                tcpClient.ReceiveBufferSize = StreamBufferSize;
                string? remoteIp = null;
                if (tcpClient.Client.RemoteEndPoint is IPEndPoint remote)
                {
                    if (!LanAddressResolver.IsPrivateLanOrLoopback(remote.Address))
                        return;
                    remoteIp = remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4().ToString() : remote.Address.ToString();
                    _lastRemoteClient = remoteIp;
                    Interlocked.Increment(ref _totalConnections);
                    ClientTrafficObserved?.Invoke();
                }

                await using var stream = tcpClient.GetStream();
                var headerResult = await ReadHttpHeaderAsync(stream, serverCt).ConfigureAwait(false);
                if (headerResult is null)
                    return;

                var (method, rawTarget, headers, preBufferedBody) = headerResult.Value;
                var (path, query) = SplitPathAndQuery(rawTarget);

                if (method == "OPTIONS")
                {
                    await WriteSimpleResponseAsync(stream, 204, "No Content", "text/plain", [], serverCt).ConfigureAwait(false);
                    return;
                }

                if (method is "GET" or "HEAD" && path is "/" or "/index.html")
                {
                    await ServeEmbeddedAssetAsync(stream, "index.html", "text/html; charset=utf-8", serverCt, headOnly: method == "HEAD", cacheControl: "no-cache").ConfigureAwait(false);
                    return;
                }
                if (method is "GET" or "HEAD" && path == "/app.css")
                {
                    await ServeEmbeddedAssetAsync(stream, "app.css", "text/css; charset=utf-8", serverCt, headOnly: method == "HEAD", cacheControl: "no-cache").ConfigureAwait(false);
                    return;
                }
                if (method is "GET" or "HEAD" && path == "/app.js")
                {
                    await ServeEmbeddedAssetAsync(stream, "app.js", "application/javascript; charset=utf-8", serverCt, headOnly: method == "HEAD", cacheControl: "no-cache").ConfigureAwait(false);
                    return;
                }
                if (method is "GET" or "HEAD" && path == "/sw.js")
                {
                    await ServeEmbeddedAssetAsync(stream, "sw.js", "application/javascript; charset=utf-8", serverCt, headOnly: method == "HEAD", cacheControl: "no-cache").ConfigureAwait(false);
                    return;
                }
                if (method is "GET" or "HEAD" && path == "/manifest.json")
                {
                    await ServeManifestAsync(stream, query, serverCt).ConfigureAwait(false);
                    return;
                }
                if (method is "GET" or "HEAD" && path is "/icon-192.png" or "/icon-512.png" or "/apple-touch-icon.png")
                {
                    await ServeEmbeddedAssetAsync(stream, path.TrimStart('/'), "image/png", serverCt, headOnly: method == "HEAD", cacheControl: "public, max-age=3600").ConfigureAwait(false);
                    return;
                }
                if (method is "GET" or "HEAD" && path == "/favicon.ico")
                {
                    await ServeEmbeddedAssetAsync(stream, "icon-192.png", "image/png", serverCt, headOnly: method == "HEAD", cacheControl: "public, max-age=3600").ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/api/pair/request")
                {
                    await HandlePairRequestAsync(stream, headers, preBufferedBody, remoteIp, serverCt).ConfigureAwait(false);
                    return;
                }
                if (method == "GET" && path == "/api/pair/status")
                {
                    await HandlePairStatusAsync(stream, query, serverCt).ConfigureAwait(false);
                    return;
                }

                // Authenticated routes below
                var token = ExtractBearerToken(headers, query);
                var device = _bonds.ValidateBearerToken(token, remoteIp);
                if (device is null)
                {
                    await WriteJsonAsync(stream, 401, "Unauthorized", new { error = "Invalid or missing bond token" }, serverCt).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && path == "/api/info")
                {
                    await WriteJsonAsync(stream, 200, "OK", new
                    {
                        pcName = _settingsProvider().EffectivePcName,
                        deviceId = device.Id,
                        deviceName = device.Name,
                        pairedCount = _bonds.GetDevices().Count,
                        mdnsUrl = LanAddressResolver.BuildMdnsUrl(BoundPort)
                    }, serverCt).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && path == "/api/events")
                {
                    await HandleSseAsync(stream, device.Id, serverCt).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && path == "/api/pocket")
                {
                    var items = _pocket.GetItemsVisibleToDevice(device.Id).Select(i => new
                    {
                        id = i.Id,
                        kind = i.Kind.ToString(),
                        direction = i.Direction.ToString(),
                        displayName = i.DisplayName,
                        textContent = i.TextContent,
                        sizeBytes = i.SizeBytes,
                        mimeType = i.MimeType,
                        createdUtc = i.CreatedUtc,
                        status = i.Status.ToString(),
                        sharedFromOther = i.Direction == TransferDirection.PhoneToPc && i.ShareToAllDevices && !string.IsNullOrEmpty(i.SourceDeviceId) && i.SourceDeviceId != device.Id,
                        delivered = i.DeliveredDeviceIds.Contains(device.Id, StringComparer.Ordinal)
                    });
                    await WriteJsonAsync(stream, 200, "OK", new { pcName = _settingsProvider().EffectivePcName, deviceName = device.Name, pairedCount = _bonds.GetDevices().Count, items }, serverCt).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path.StartsWith("/api/pocket/", StringComparison.Ordinal) && path.EndsWith("/delete", StringComparison.Ordinal))
                {
                    var itemId = path["/api/pocket/".Length..^"/delete".Length].Trim('/');
                    await HandleDeletePocketItemAsync(stream, itemId, device.Id, serverCt).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/api/device/rename")
                {
                    await HandleDeviceRenameAsync(stream, device.Id, headers, preBufferedBody, serverCt).ConfigureAwait(false);
                    return;
                }

                if (method is "GET" or "HEAD" && path.StartsWith("/api/pocket/", StringComparison.Ordinal) && path.EndsWith("/download", StringComparison.Ordinal))
                {
                    var itemId = path["/api/pocket/".Length..^"/download".Length].Trim('/');
                    await HandleDownloadAsync(stream, itemId, device.Id, headers, query, method == "HEAD", serverCt).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/api/text")
                {
                    await HandleInboundTextAsync(stream, device.Id, headers, preBufferedBody, serverCt).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/api/upload")
                {
                    await HandleUploadAsync(stream, device.Id, headers, preBufferedBody, serverCt).ConfigureAwait(false);
                    return;
                }

                await WriteJsonAsync(stream, 404, "Not Found", new { error = "Not found" }, serverCt).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Client disconnected or server shutting down cleanly.
            }
        }
    }

    private async Task HandlePairRequestAsync(
        Stream stream,
        Dictionary<string, string> headers,
        byte[] preBuffered,
        string? remoteIp,
        CancellationToken ct)
    {
        var bodyBytes = await ReadFixedBodyAsync(stream, headers, preBuffered, 16 * 1024, ct).ConfigureAwait(false);
        if (bodyBytes is null)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Invalid request body" }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            var code = doc.RootElement.TryGetProperty("code", out var cProp) ? cProp.GetString() : null;
            var deviceName = doc.RootElement.TryGetProperty("deviceName", out var nProp) ? nProp.GetString() : null;
            var clientId = doc.RootElement.TryGetProperty("clientId", out var cidProp) ? cidProp.GetString() : null;
            var existingSecret = doc.RootElement.TryGetProperty("existingSecret", out var esProp) ? esProp.GetString() : null;

            var req = _bonds.SubmitPairingRequest(code, deviceName, clientId, remoteIp, existingSecret);
            if (req is null)
            {
                await WriteJsonAsync(stream, 403, "Forbidden", new { error = "Pairing code invalid, expired, or device limit reached (max 3)." }, ct).ConfigureAwait(false);
                return;
            }

            PairingRequested?.Invoke(req);
            await WriteJsonAsync(stream, 200, "OK", new { requestId = req.RequestId, status = req.Status }, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Malformed JSON" }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandlePairStatusAsync(Stream stream, Dictionary<string, string> query, CancellationToken ct)
    {
        query.TryGetValue("requestId", out var requestId);
        var req = string.IsNullOrWhiteSpace(requestId) ? null : _bonds.GetPairRequestStatus(requestId);
        if (req is null)
        {
            await WriteJsonAsync(stream, 404, "Not Found", new { error = "Request not found" }, ct).ConfigureAwait(false);
            return;
        }

        await WriteJsonAsync(stream, 200, "OK", new
        {
            status = req.Status,
            deviceId = req.Status == "Approved" ? req.IssuedDeviceId : null,
            secret = req.Status == "Approved" ? req.IssuedSecret : null,
            pcName = _settingsProvider().EffectivePcName
        }, ct).ConfigureAwait(false);
    }

    private async Task HandleDeviceRenameAsync(
        Stream stream,
        string deviceId,
        Dictionary<string, string> headers,
        byte[] preBuffered,
        CancellationToken ct)
    {
        var bodyBytes = await ReadFixedBodyAsync(stream, headers, preBuffered, 4096, ct).ConfigureAwait(false);
        if (bodyBytes is null)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Missing body" }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            var rawName = doc.RootElement.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(rawName))
            {
                await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Device name cannot be empty" }, ct).ConfigureAwait(false);
                return;
            }

            await _bonds.RenameDeviceAsync(deviceId, rawName, ct).ConfigureAwait(false);
            var updated = _bonds.GetDevices().FirstOrDefault(d => d.Id == deviceId)?.Name ?? rawName.Trim();
            await WriteJsonAsync(stream, 200, "OK", new { ok = true, deviceName = updated }, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Malformed JSON" }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleDeletePocketItemAsync(Stream stream, string itemId, string deviceId, CancellationToken ct)
    {
        var item = _pocket.GetById(itemId);
        if (item is null)
        {
            await WriteJsonAsync(stream, 404, "Not Found", new { error = "Item not found" }, ct).ConfigureAwait(false);
            return;
        }

        bool allowed = item.Direction == TransferDirection.PcToPhone
            ? (item.TargetDeviceIds.Count == 0 || item.TargetDeviceIds.Contains(deviceId, StringComparer.Ordinal))
            : (item.ShareToAllDevices || string.IsNullOrEmpty(item.SourceDeviceId) || item.SourceDeviceId == deviceId);

        if (!allowed)
        {
            await WriteJsonAsync(stream, 403, "Forbidden", new { error = "Access denied" }, ct).ConfigureAwait(false);
            return;
        }

        await _pocket.DeleteItemAsync(itemId, ct).ConfigureAwait(false);
        await NotifyPocketUpdatedAsync().ConfigureAwait(false);
        await WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
    }

    private async Task HandleInboundTextAsync(
        Stream stream,
        string deviceId,
        Dictionary<string, string> headers,
        byte[] preBuffered,
        CancellationToken ct)
    {
        var bodyBytes = await ReadFixedBodyAsync(stream, headers, preBuffered, 1024 * 1024, ct).ConfigureAwait(false);
        if (bodyBytes is null)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Missing body" }, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            var text = doc.RootElement.TryGetProperty("text", out var tProp) ? tProp.GetString() : null;
            bool shareToAll = doc.RootElement.TryGetProperty("shareToAll", out var sProp) && sProp.ValueKind == JsonValueKind.True;
            if (string.IsNullOrWhiteSpace(text))
            {
                await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Text cannot be empty" }, ct).ConfigureAwait(false);
                return;
            }

            var trimmed = text.Trim();
            var isUrl = Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

            var item = new PocketItem
            {
                Kind = isUrl ? PocketItemKind.Url : PocketItemKind.Text,
                Direction = TransferDirection.PhoneToPc,
                DisplayName = trimmed.Length > 80 ? trimmed[..80] + "..." : trimmed,
                TextContent = trimmed,
                SourceDeviceId = deviceId,
                ShareToAllDevices = shareToAll,
                SizeBytes = Encoding.UTF8.GetByteCount(trimmed),
                MimeType = "text/plain"
            };

            await _pocket.RecordInboundItemAsync(item, ct).ConfigureAwait(false);
            InboundTransferReceived?.Invoke(item);
            await NotifyPocketUpdatedAsync().ConfigureAwait(false);
            await WriteJsonAsync(stream, 200, "OK", new { ok = true, id = item.Id }, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Malformed JSON" }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleDownloadAsync(
        Stream stream,
        string itemId,
        string deviceId,
        Dictionary<string, string> reqHeaders,
        Dictionary<string, string> query,
        bool headOnly,
        CancellationToken ct)
    {
        var item = _pocket.GetById(itemId);
        if (item is null)
        {
            await WriteJsonAsync(stream, 404, "Not Found", new { error = "Item not found" }, ct).ConfigureAwait(false);
            return;
        }

        if (!item.ShareToAllDevices && item.TargetDeviceIds.Count > 0 && !item.TargetDeviceIds.Contains(deviceId, StringComparer.Ordinal))
        {
            await WriteJsonAsync(stream, 403, "Forbidden", new { error = "Item not addressed to this device" }, ct).ConfigureAwait(false);
            return;
        }

        var filePath = item.ActiveFilePath;
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            await WriteJsonAsync(stream, 410, "Gone", new { error = "Original file missing on PC" }, ct).ConfigureAwait(false);
            return;
        }

        FileStream? fs = null;
        long totalLen;
        try
        {
            fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, StreamBufferSize, useAsync: true);
            totalLen = fs.Length;
        }
        catch (UnauthorizedAccessException)
        {
            fs?.Dispose();
            await WriteJsonAsync(stream, 403, "Forbidden", new { error = "Permission denied reading file on PC" }, ct).ConfigureAwait(false);
            return;
        }
        catch (IOException)
        {
            fs?.Dispose();
            await WriteJsonAsync(stream, 410, "Gone", new { error = "File is locked or unavailable on PC" }, ct).ConfigureAwait(false);
            return;
        }

        await using (fs)
        {
            long start = 0;
            long end = totalLen > 0 ? totalLen - 1 : -1;
            bool isPartial = false;

            if (totalLen > 0 && reqHeaders.TryGetValue("range", out var rangeHdr) && TryParseRange(rangeHdr, totalLen, out long rStart, out long rEnd))
            {
                start = rStart;
                end = rEnd;
                isPartial = true;
            }

            long sendLen = totalLen == 0 ? 0 : (end - start + 1);
            var safeDownloadName = FilenameSanitizer.SanitizeFileName(item.DisplayName);
            var asciiFallback = new string(safeDownloadName.Select(c => c is >= ' ' and <= '~' and not '"' and not '\\' ? c : '_').ToArray());
            var encodedUtf8 = Uri.EscapeDataString(safeDownloadName);

            var headers = new StringBuilder();
            headers.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
            headers.Append($"Content-Type: {item.MimeType}\r\n");
            headers.Append("Accept-Ranges: bytes\r\n");
            headers.Append($"Content-Length: {sendLen}\r\n");
            if (isPartial)
                headers.Append($"Content-Range: bytes {start}-{end}/{totalLen}\r\n");
            headers.Append($"Content-Disposition: attachment; filename=\"{asciiFallback}\"; filename*=UTF-8''{encodedUtf8}\r\n");
            headers.Append("Cache-Control: no-store\r\n");
            headers.Append("Connection: close\r\n\r\n");

            var hdrBytes = Encoding.ASCII.GetBytes(headers.ToString());
            await stream.WriteAsync(hdrBytes, ct).ConfigureAwait(false);

            if (!headOnly && sendLen > 0)
            {
                if (start > 0)
                    fs.Seek(start, SeekOrigin.Begin);

                var buf = new byte[StreamBufferSize];
                long remaining = sendLen;
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(buf.Length, remaining);
                    int read = await fs.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    await stream.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    remaining -= read;
                }
            }

            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        bool isPreview = query.TryGetValue("preview", out var pv) && pv == "1";
        if (!headOnly && !isPreview && (!reqHeaders.ContainsKey("range") || totalLen == 0 || (reqHeaders.TryGetValue("range", out var rHdr) && TryParseRange(rHdr, totalLen, out _, out long rEndCheck) && rEndCheck == totalLen - 1)))
            await _pocket.MarkDeliveredAsync(item.Id, deviceId, ct).ConfigureAwait(false);
    }

    private static bool TryParseRange(string header, long totalLen, out long start, out long end)
    {
        start = 0;
        end = totalLen - 1;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var spec = header["bytes=".Length..].Split(',')[0].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0) return false;

        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();
        if (string.IsNullOrEmpty(left) && long.TryParse(right, out long suffix) && suffix > 0)
        {
            start = Math.Max(0, totalLen - suffix);
            return true;
        }
        if (long.TryParse(left, out long s) && s >= 0 && s < totalLen)
        {
            start = s;
            if (!string.IsNullOrEmpty(right) && long.TryParse(right, out long e))
                end = Math.Min(totalLen - 1, Math.Max(start, e));
            return true;
        }
        return false;
    }

    private async Task HandleUploadAsync(
        Stream stream,
        string deviceId,
        Dictionary<string, string> headers,
        byte[] preBuffered,
        CancellationToken ct)
    {
        if (!headers.TryGetValue("content-length", out var lenStr) || !long.TryParse(lenStr, out long contentLength) || contentLength < 0)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Valid Content-Length required" }, ct).ConfigureAwait(false);
            return;
        }

        var downloadDir = _settingsProvider().DownloadDirectory;
        headers.TryGetValue("content-type", out var contentType);
        bool shareToAll = headers.TryGetValue("x-crossbeam-shareall", out var saVal) && (saVal == "1" || saVal.Equals("true", StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(contentType) &&
            contentType.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            var boundary = ExtractBoundary(contentType);
            if (string.IsNullOrWhiteSpace(boundary))
            {
                await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Missing multipart boundary" }, ct).ConfigureAwait(false);
                return;
            }

            var savedItem = await StreamMultipartUploadAsync(stream, preBuffered, contentLength, boundary, downloadDir, ct).ConfigureAwait(false);
            if (savedItem is null)
            {
                await WriteJsonAsync(stream, 400, "Bad Request", new { error = "Malformed multipart upload" }, ct).ConfigureAwait(false);
                return;
            }

            savedItem.SourceDeviceId = deviceId;
            savedItem.ShareToAllDevices = shareToAll;
            await _pocket.RecordInboundItemAsync(savedItem, ct).ConfigureAwait(false);
            InboundTransferReceived?.Invoke(savedItem);
            await NotifyPocketUpdatedAsync().ConfigureAwait(false);
            await WriteJsonAsync(stream, 200, "OK", new { ok = true, id = savedItem.Id, fileName = savedItem.DisplayName }, ct).ConfigureAwait(false);
            return;
        }

        headers.TryGetValue("x-crossbeam-filename", out var rawName);
        var decodedName = string.IsNullOrWhiteSpace(rawName) ? "upload.bin" : Uri.UnescapeDataString(rawName);
        var destPath = FilenameSanitizer.ResolveUniqueSafePath(downloadDir, decodedName);

        try
        {
            await StreamRawBodyToFileAsync(stream, preBuffered, contentLength, destPath, ct).ConfigureAwait(false);
        }
        catch
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            throw;
        }
        var info = new FileInfo(destPath);
        var item = new PocketItem
        {
            Kind = FolderArchiver.IsImageExtension(info.Name) ? PocketItemKind.Image : PocketItemKind.File,
            Direction = TransferDirection.PhoneToPc,
            DisplayName = info.Name,
            SavedLocalPath = destPath,
            SourceDeviceId = deviceId,
            ShareToAllDevices = shareToAll,
            SizeBytes = info.Length,
            MimeType = FolderArchiver.GetMimeType(info.Name)
        };

        await _pocket.RecordInboundItemAsync(item, ct).ConfigureAwait(false);
        InboundTransferReceived?.Invoke(item);
        await NotifyPocketUpdatedAsync().ConfigureAwait(false);
        await WriteJsonAsync(stream, 200, "OK", new { ok = true, id = item.Id, fileName = item.DisplayName }, ct).ConfigureAwait(false);
    }

    private static async Task StreamRawBodyToFileAsync(
        Stream stream,
        byte[] preBuffered,
        long contentLength,
        string destPath,
        CancellationToken ct)
    {
        long remaining = contentLength;
        await using var fs = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, StreamBufferSize, useAsync: true);

        if (preBuffered.Length > 0)
        {
            int take = (int)Math.Min(preBuffered.Length, remaining);
            await fs.WriteAsync(preBuffered.AsMemory(0, take), ct).ConfigureAwait(false);
            remaining -= take;
        }

        var buf = new byte[StreamBufferSize];
        while (remaining > 0)
        {
            int toRead = (int)Math.Min(buf.Length, remaining);
            int read = await stream.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read <= 0)
                throw new IOException("Unexpected end of upload stream.");
            await fs.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
            remaining -= read;
        }
    }

    private static async Task<PocketItem?> StreamMultipartUploadAsync(
        Stream stream,
        byte[] preBuffered,
        long contentLength,
        string boundary,
        string downloadDir,
        CancellationToken ct)
    {
        var bounded = new BoundedRequestStream(stream, preBuffered, contentLength);
        var headerBytes = await ReadUntilSequenceAsync(bounded, "\r\n\r\n"u8.ToArray(), 64 * 1024, ct).ConfigureAwait(false);
        if (headerBytes is null)
            return null;

        var partHeaderText = Encoding.UTF8.GetString(headerBytes.Value.Matched);
        var fileName = ExtractMultipartFilename(partHeaderText) ?? "upload.bin";
        var destPath = FilenameSanitizer.ResolveUniqueSafePath(downloadDir, fileName);

        var needle = Encoding.ASCII.GetBytes("\r\n--" + boundary);
        int holdback = needle.Length + 4;
        var buffer = new byte[StreamBufferSize + holdback];
        int buffered = 0;

        if (headerBytes.Value.Remainder.Length > 0)
        {
            Buffer.BlockCopy(headerBytes.Value.Remainder, 0, buffer, 0, headerBytes.Value.Remainder.Length);
            buffered = headerBytes.Value.Remainder.Length;
        }

        bool foundEnd = false;
        try
        {
            await using var fs = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, StreamBufferSize, useAsync: true);
            while (!foundEnd)
            {
                int idx = buffer.AsSpan(0, buffered).IndexOf(needle);
                if (idx >= 0)
                {
                    if (idx > 0)
                        await fs.WriteAsync(buffer.AsMemory(0, idx), ct).ConfigureAwait(false);
                    foundEnd = true;
                    break;
                }

                if (buffered > holdback)
                {
                    int flushLen = buffered - holdback;
                    await fs.WriteAsync(buffer.AsMemory(0, flushLen), ct).ConfigureAwait(false);
                    Buffer.BlockCopy(buffer, flushLen, buffer, 0, holdback);
                    buffered = holdback;
                }

                int read = await bounded.ReadAsync(buffer.AsMemory(buffered, buffer.Length - buffered), ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                buffered += read;
            }
        }
        catch
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            return null;
        }

        if (!foundEnd)
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            return null;
        }

        // Drain any remaining trailing boundary bytes so client receives clean response
        await bounded.DrainAsync(ct).ConfigureAwait(false);

        var info = new FileInfo(destPath);
        return new PocketItem
        {
            Kind = FolderArchiver.IsImageExtension(info.Name) ? PocketItemKind.Image : PocketItemKind.File,
            Direction = TransferDirection.PhoneToPc,
            DisplayName = info.Name,
            SavedLocalPath = destPath,
            SizeBytes = info.Length,
            MimeType = FolderArchiver.GetMimeType(info.Name)
        };
    }

    private sealed class BoundedRequestStream(Stream inner, byte[] preBuffered, long totalLength)
    {
        private long _remaining = totalLength;
        private int _preOffset;

        public async ValueTask<int> ReadAsync(Memory<byte> dest, CancellationToken ct)
        {
            if (_remaining <= 0)
                return 0;

            if (_preOffset < preBuffered.Length)
            {
                int avail = preBuffered.Length - _preOffset;
                int take = (int)Math.Min(Math.Min(avail, dest.Length), _remaining);
                preBuffered.AsSpan(_preOffset, take).CopyTo(dest.Span);
                _preOffset += take;
                _remaining -= take;
                return take;
            }

            int maxRead = (int)Math.Min(dest.Length, _remaining);
            int read = await inner.ReadAsync(dest[..maxRead], ct).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public async Task DrainAsync(CancellationToken ct)
        {
            var trash = new byte[4096];
            while (_remaining > 0)
            {
                int r = await ReadAsync(trash, ct).ConfigureAwait(false);
                if (r == 0) break;
            }
        }
    }

    private static async Task<(byte[] Matched, byte[] Remainder)?> ReadUntilSequenceAsync(
        BoundedRequestStream bounded,
        byte[] delimiter,
        int maxBytes,
        CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var chunk = new byte[4096];
        while (ms.Length < maxBytes)
        {
            int read = await bounded.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
                return null;
            ms.Write(chunk, 0, read);

            var data = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            int idx = data.IndexOf(delimiter);
            if (idx >= 0)
            {
                int remStart = idx + delimiter.Length;
                var matched = data[..idx].ToArray();
                var rem = data[remStart..].ToArray();
                return (matched, rem);
            }
        }
        return null;
    }

    private static string? ExtractMultipartFilename(string headerText)
    {
        foreach (var line in headerText.Split("\r\n"))
        {
            if (!line.Contains("Content-Disposition:", StringComparison.OrdinalIgnoreCase))
                continue;
            int idx = line.IndexOf("filename=\"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            int start = idx + "filename=\"".Length;
            int end = line.IndexOf('"', start);
            if (end > start)
                return line[start..end];
        }
        return null;
    }

    private static string? ExtractBoundary(string contentType)
    {
        foreach (var part in contentType.Split(';'))
        {
            var trimmed = part.Trim();
            if (trimmed.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase))
                return trimmed["boundary=".Length..].Trim('"');
        }
        return null;
    }

    private async Task HandleSseAsync(Stream stream, string deviceId, CancellationToken serverCt)
    {
        var headers = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/event-stream; charset=utf-8\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Connection: keep-alive\r\n\r\n" +
            "event: connected\ndata: {\"ok\":true}\n\n");

        await stream.WriteAsync(headers, serverCt).ConfigureAwait(false);
        await stream.FlushAsync(serverCt).ConfigureAwait(false);

        var id = Guid.NewGuid().ToString("N");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        var client = new SseClient(id, deviceId, stream, linked);
        _sseClients[id] = client;
        ActiveSseClientsChanged?.Invoke(_sseClients.Count);

        try
        {
            while (!linked.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(25), linked.Token).ConfigureAwait(false);
                await client.WriteLock.WaitAsync(linked.Token).ConfigureAwait(false);
                try
                {
                    await stream.WriteAsync(": keepalive\n\n"u8.ToArray(), linked.Token).ConfigureAwait(false);
                    await stream.FlushAsync(linked.Token).ConfigureAwait(false);
                }
                finally
                {
                    client.WriteLock.Release();
                }
            }
        }
        catch
        {
            // Client disconnected or server stopped.
        }
        finally
        {
            _sseClients.TryRemove(id, out _);
            client.Dispose();
            ActiveSseClientsChanged?.Invoke(_sseClients.Count);
        }
    }

    private async Task BroadcastSseEventAsync(string eventName, string jsonData, string? targetDeviceId = null)
    {
        var payload = Encoding.UTF8.GetBytes($"event: {eventName}\ndata: {jsonData}\n\n");
        var targets = _sseClients.ToArray();
        await Task.WhenAll(targets.Select(async kv =>
        {
            var client = kv.Value;
            if (targetDeviceId is not null && client.DeviceId != targetDeviceId)
                return;

            using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(client.Cts.Token);
            writeTimeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await client.WriteLock.WaitAsync(writeTimeout.Token).ConfigureAwait(false);
                try
                {
                    await client.Stream.WriteAsync(payload, writeTimeout.Token).ConfigureAwait(false);
                    await client.Stream.FlushAsync(writeTimeout.Token).ConfigureAwait(false);
                }
                finally
                {
                    client.WriteLock.Release();
                }
            }
            catch
            {
                if (_sseClients.TryRemove(kv.Key, out var dead))
                    dead.Dispose();
            }
        })).ConfigureAwait(false);
    }

    private static async Task ServeManifestAsync(Stream stream, Dictionary<string, string> query, CancellationToken ct)
    {
        if (!query.TryGetValue("bond", out var bondToken) || string.IsNullOrWhiteSpace(bondToken))
        {
            await ServeEmbeddedAssetAsync(stream, "manifest.json", "application/manifest+json; charset=utf-8", ct).ConfigureAwait(false);
            return;
        }

        var asm = Assembly.GetExecutingAssembly();
        var resourceName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase));

        if (resourceName is null)
        {
            await WriteSimpleResponseAsync(stream, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("Asset not found"), ct).ConfigureAwait(false);
            return;
        }

        await using var rs = asm.GetManifestResourceStream(resourceName)!;
        using var doc = await JsonDocument.ParseAsync(rs, cancellationToken: ct).ConfigureAwait(false);

        using var ms = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.NameEquals("start_url") || prop.NameEquals("scope"))
                    continue;
                prop.WriteTo(writer);
            }
            writer.WriteString("scope", "/");
            writer.WriteString("start_url", "/#bond=" + Uri.EscapeDataString(bondToken.Trim()));
            writer.WriteEndObject();
        }

        await WriteSimpleResponseAsync(stream, 200, "OK", "application/manifest+json; charset=utf-8", ms.ToArray(), ct).ConfigureAwait(false);
    }

    private static async Task ServeEmbeddedAssetAsync(
        Stream stream,
        string fileName,
        string contentType,
        CancellationToken ct,
        bool headOnly = false,
        string cacheControl = "no-store")
    {
        var asm = Assembly.GetExecutingAssembly();
        var resourceName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));

        if (resourceName is null)
        {
            await WriteSimpleResponseAsync(stream, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("Asset not found"), ct).ConfigureAwait(false);
            return;
        }

        await using var rs = asm.GetManifestResourceStream(resourceName)!;
        using var ms = new MemoryStream();
        await rs.CopyToAsync(ms, ct).ConfigureAwait(false);
        await WriteSimpleResponseAsync(stream, 200, "OK", contentType, ms.ToArray(), ct, headOnly, cacheControl).ConfigureAwait(false);
    }

    private static async Task<(string Method, string RawTarget, Dictionary<string, string> Headers, byte[] PreBuffered)?> ReadHttpHeaderAsync(
        Stream stream,
        CancellationToken ct)
    {
        var buf = new byte[8192];
        int filled = 0;
        var sep = "\r\n\r\n"u8.ToArray();
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(TimeSpan.FromSeconds(6));

        while (filled < MaxHeaderBytes)
        {
            if (filled == buf.Length)
                Array.Resize(ref buf, Math.Min(buf.Length * 2, MaxHeaderBytes));

            int read = await stream.ReadAsync(buf.AsMemory(filled, buf.Length - filled), headerCts.Token).ConfigureAwait(false);
            if (read <= 0)
                return null;
            filled += read;

            // Immediately reject non-HTTP requests (e.g. TLS ClientHello 0x16 from HTTPS-First mobile browsers)
            if (buf[0] is < (byte)'A' or > (byte)'Z')
                return null;

            int idx = buf.AsSpan(0, filled).IndexOf(sep);
            if (idx >= 0)
            {
                var headerText = Encoding.ASCII.GetString(buf, 0, idx);
                var preBuffered = buf.AsSpan(idx + 4, filled - (idx + 4)).ToArray();

                var lines = headerText.Split("\r\n");
                if (lines.Length == 0) return null;
                var parts = lines[0].Split(' ', 3);
                if (parts.Length < 2) return null;

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    var k = lines[i][..colon].Trim();
                    var v = lines[i][(colon + 1)..].Trim();
                    headers[k] = v;
                }

                return (parts[0].ToUpperInvariant(), parts[1], headers, preBuffered);
            }
        }
        return null;
    }

    private static async Task<byte[]?> ReadFixedBodyAsync(
        Stream stream,
        Dictionary<string, string> headers,
        byte[] preBuffered,
        int maxBytes,
        CancellationToken ct)
    {
        if (!headers.TryGetValue("content-length", out var lenStr) ||
            !int.TryParse(lenStr, out int length) ||
            length < 0 ||
            length > maxBytes)
        {
            return null;
        }

        var result = new byte[length];
        int copied = Math.Min(preBuffered.Length, length);
        if (copied > 0)
            Buffer.BlockCopy(preBuffered, 0, result, 0, copied);

        while (copied < length)
        {
            int read = await stream.ReadAsync(result.AsMemory(copied, length - copied), ct).ConfigureAwait(false);
            if (read <= 0)
                return null;
            copied += read;
        }
        return result;
    }

    private static (string Path, Dictionary<string, string> Query) SplitPathAndQuery(string rawTarget)
    {
        int q = rawTarget.IndexOf('?');
        var path = q >= 0 ? rawTarget[..q] : rawTarget;
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (q >= 0 && q + 1 < rawTarget.Length)
        {
            foreach (var pair in rawTarget[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0)
                    dict[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
        }
        return (path, dict);
    }

    private static string? ExtractBearerToken(Dictionary<string, string> headers, Dictionary<string, string> query)
    {
        if (headers.TryGetValue("authorization", out var auth) &&
            auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return auth["Bearer ".Length..].Trim();
        }
        if (query.TryGetValue("token", out var qToken) && !string.IsNullOrWhiteSpace(qToken))
            return qToken.Trim();
        return null;
    }

    private static Task WriteJsonAsync(Stream stream, int statusCode, string reason, object payload, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        return WriteSimpleResponseAsync(stream, statusCode, reason, "application/json; charset=utf-8", bytes, ct);
    }

    private static async Task WriteSimpleResponseAsync(
        Stream stream,
        int statusCode,
        string reason,
        string contentType,
        byte[] body,
        CancellationToken ct,
        bool headOnly = false,
        string cacheControl = "no-store")
    {
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            $"Cache-Control: {cacheControl}\r\n" +
            "Connection: close\r\n\r\n");

        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        if (!headOnly && body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
