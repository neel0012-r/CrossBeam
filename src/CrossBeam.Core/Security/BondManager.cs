using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CrossBeam.Core.Models;

namespace CrossBeam.Core.Security;

/// <summary>Manages QR pairing, max-3 lifetime bonded devices, DPAPI storage, and constant-time bearer auth.</summary>
public sealed class BondManager
{
    public const int MaxBondedDevices = 3;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _bondsFilePath;
    private readonly ISecretProtector _protector;
    private readonly object _sync = new();
    private readonly List<BondedDevice> _devices = new();
    private readonly Dictionary<string, PairingSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingPairRequest> _pendingRequests = new(StringComparer.Ordinal);

    public event Action? StateChanged;

    public BondManager(string? bondsFilePath = null, ISecretProtector? protector = null)
    {
        _bondsFilePath = string.IsNullOrWhiteSpace(bondsFilePath) ? AppPaths.BondsFilePath : bondsFilePath;
        _protector = protector ?? new DpapiSecretProtector();
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_bondsFilePath))
            return;

        byte[] cipher = await File.ReadAllBytesAsync(_bondsFilePath, ct).ConfigureAwait(false);
        if (cipher.Length == 0)
            return;

        try
        {
            var plain = _protector.Unprotect(cipher);
            var loaded = JsonSerializer.Deserialize<List<BondedDevice>>(plain, JsonOptions);
            if (loaded is null)
                return;

            lock (_sync)
            {
                _devices.Clear();
                foreach (var dev in loaded.Take(MaxBondedDevices))
                    _devices.Add(dev);
                EnsureOneDefaultLocked();
            }
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or System.ComponentModel.Win32Exception)
        {
            // Do not crash on corrupted/foreign DPAPI store; start cleanly.
        }
    }

    public PairingSession CreatePairingSession(TimeSpan? ttl = null)
    {
        var lifetime = ttl ?? TimeSpan.FromMinutes(5);
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var session = new PairingSession
        {
            Code = code,
            CreatedUtc = DateTimeOffset.UtcNow,
            ExpiresUtc = DateTimeOffset.UtcNow.Add(lifetime),
            Consumed = false
        };

        lock (_sync)
        {
            PruneExpiredSessionsLocked();
            _sessions[code] = session;
        }
        StateChanged?.Invoke();
        return session;
    }

    public PendingPairRequest? SubmitPairingRequest(
        string? code,
        string? deviceName,
        string? clientId = null,
        string? clientIp = null,
        string? existingSecret = null)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;

        var cleanName = NormalizeDeviceName(deviceName);
        var cleanClientId = NormalizeOptionalTag(clientId, 64);
        var cleanIp = NormalizeOptionalTag(clientIp, 64);

        PendingPairRequest? created = null;
        lock (_sync)
        {
            PruneExpiredSessionsLocked();
            if (!_sessions.TryGetValue(code.Trim(), out var session))
                return null;
            if (session.Consumed || session.ExpiresUtc <= DateTimeOffset.UtcNow)
                return null;

            var existingMatch = FindMatchingDeviceLocked(cleanName, cleanClientId, cleanIp, existingSecret);
            if (existingMatch is null && _devices.Count >= MaxBondedDevices)
                return null;

            session.Consumed = true;

            // Supersede any stale pending request from the same device so the UI never shows duplicate prompts.
            foreach (var old in _pendingRequests.Values.Where(r =>
                         r.Status == "Pending" &&
                         ((!string.IsNullOrEmpty(cleanClientId) && string.Equals(r.ClientId, cleanClientId, StringComparison.Ordinal)) ||
                          (existingMatch is not null && string.Equals(r.ReplaceDeviceId, existingMatch.Id, StringComparison.Ordinal)))))
            {
                old.Status = "Rejected";
            }

            created = new PendingPairRequest
            {
                RequestId = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)),
                DeviceName = cleanName,
                ClientId = cleanClientId,
                ClientIp = cleanIp,
                ReplaceDeviceId = existingMatch?.Id,
                RequestedUtc = DateTimeOffset.UtcNow,
                Status = "Pending"
            };
            _pendingRequests[created.RequestId] = created;
        }
        StateChanged?.Invoke();
        return created;
    }

    public IReadOnlyList<PendingPairRequest> GetPendingRequests()
    {
        lock (_sync)
        {
            return _pendingRequests.Values
                .Where(r => r.Status == "Pending")
                .Select(r => new PendingPairRequest
                {
                    RequestId = r.RequestId,
                    DeviceName = r.DeviceName,
                    RequestedUtc = r.RequestedUtc,
                    Status = r.Status
                })
                .ToList();
        }
    }

    public PendingPairRequest? GetPairRequestStatus(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId))
            return null;

        lock (_sync)
        {
            PruneExpiredPendingRequestsLocked();
            if (!_pendingRequests.TryGetValue(requestId, out var req))
                return null;

            var snapshot = new PendingPairRequest
            {
                RequestId = req.RequestId,
                DeviceName = req.DeviceName,
                RequestedUtc = req.RequestedUtc,
                Status = req.Status,
                IssuedDeviceId = req.IssuedDeviceId,
                IssuedSecret = req.IssuedSecret
            };

            // One-time retrieval: clear plaintext secret from Worker memory once picked up.
            if (req.Status == "Approved" && req.IssuedSecret is not null)
                req.IssuedSecret = null;

            return snapshot;
        }
    }

    public async Task<BondApprovalResult> ApprovePendingRequestAsync(string requestId, CancellationToken ct = default)
    {
        BondedDevice createdDevice;
        string rawSecret;

        lock (_sync)
        {
            if (!_pendingRequests.TryGetValue(requestId, out var req) || req.Status != "Pending")
                return new BondApprovalResult { Success = false, Error = "Pairing request not found or already handled." };

            BondedDevice? existingTarget = null;
            if (!string.IsNullOrEmpty(req.ReplaceDeviceId))
                existingTarget = _devices.FirstOrDefault(d => d.Id == req.ReplaceDeviceId);

            if (existingTarget is null && _devices.Count >= MaxBondedDevices)
                return new BondApprovalResult { Success = false, Error = $"Maximum {MaxBondedDevices} paired devices reached." };

            var secretBytes = RandomNumberGenerator.GetBytes(32);
            rawSecret = Base64UrlEncode(secretBytes);
            var tokenHash = ComputeTokenHashBase64(rawSecret);

            if (existingTarget is not null)
            {
                existingTarget.Name = req.DeviceName;
                existingTarget.TokenHashBase64 = tokenHash;
                if (!string.IsNullOrEmpty(req.ClientId))
                    existingTarget.ClientId = req.ClientId;
                if (!string.IsNullOrEmpty(req.ClientIp))
                    existingTarget.LastIp = req.ClientIp;
                existingTarget.LastSeenUtc = DateTimeOffset.UtcNow;
                createdDevice = existingTarget;
            }
            else
            {
                createdDevice = new BondedDevice
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Name = req.DeviceName,
                    TokenHashBase64 = tokenHash,
                    ClientId = req.ClientId,
                    LastIp = req.ClientIp,
                    CreatedUtc = DateTimeOffset.UtcNow,
                    LastSeenUtc = DateTimeOffset.UtcNow,
                    IsDefault = _devices.Count == 0
                };

                _devices.Add(createdDevice);
            }

            req.Status = "Approved";
            req.IssuedDeviceId = createdDevice.Id;
            req.IssuedSecret = rawSecret;
        }

        await PersistLockedSnapshotAsync(ct).ConfigureAwait(false);
        StateChanged?.Invoke();

        return new BondApprovalResult
        {
            Success = true,
            Device = CloneDevice(createdDevice),
            RawSecret = rawSecret
        };
    }

    public void RejectPendingRequest(string requestId)
    {
        lock (_sync)
        {
            if (_pendingRequests.TryGetValue(requestId, out var req) && req.Status == "Pending")
                req.Status = "Rejected";
        }
        StateChanged?.Invoke();
    }

    public BondedDevice? ValidateBearerToken(string? rawSecret, string? clientIp = null)
    {
        if (string.IsNullOrWhiteSpace(rawSecret))
            return null;

        byte[] candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(rawSecret.Trim()));

        lock (_sync)
        {
            var dev = FindDeviceByTokenHashLocked(candidateHash);
            if (dev is not null)
            {
                dev.LastSeenUtc = DateTimeOffset.UtcNow;
                if (!string.IsNullOrWhiteSpace(clientIp))
                    dev.LastIp = clientIp.Trim();
                return CloneDevice(dev);
            }
        }

        return null;
    }

    public IReadOnlyList<BondedDevice> GetDevices()
    {
        lock (_sync)
        {
            return _devices.Select(CloneDevice).ToList();
        }
    }

    public async Task<bool> SetDefaultDeviceAsync(string deviceId, CancellationToken ct = default)
    {
        bool found = false;
        lock (_sync)
        {
            if (_devices.Any(d => d.Id == deviceId))
            {
                foreach (var d in _devices)
                    d.IsDefault = d.Id == deviceId;
                found = true;
            }
        }

        if (!found)
            return false;

        await PersistLockedSnapshotAsync(ct).ConfigureAwait(false);
        StateChanged?.Invoke();
        return true;
    }

    public async Task<bool> RenameDeviceAsync(string deviceId, string newName, CancellationToken ct = default)
    {
        var cleanName = NormalizeDeviceName(newName);
        bool found = false;

        lock (_sync)
        {
            var dev = _devices.FirstOrDefault(d => d.Id == deviceId);
            if (dev is not null)
            {
                dev.Name = cleanName;
                found = true;
            }
        }

        if (!found)
            return false;

        await PersistLockedSnapshotAsync(ct).ConfigureAwait(false);
        StateChanged?.Invoke();
        return true;
    }

    public async Task<bool> RevokeDeviceAsync(string deviceId, CancellationToken ct = default)
    {
        bool removed;
        lock (_sync)
        {
            removed = _devices.RemoveAll(d => d.Id == deviceId) > 0;
            if (removed)
                EnsureOneDefaultLocked();
        }

        if (!removed)
            return false;

        await PersistLockedSnapshotAsync(ct).ConfigureAwait(false);
        StateChanged?.Invoke();
        return true;
    }

    public async Task RevokeAllAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            _devices.Clear();
            _sessions.Clear();
            _pendingRequests.Clear();
        }

        await PersistLockedSnapshotAsync(ct).ConfigureAwait(false);
        StateChanged?.Invoke();
    }

    private async Task PersistLockedSnapshotAsync(CancellationToken ct)
    {
        List<BondedDevice> snapshot;
        lock (_sync)
        {
            snapshot = _devices.Select(CloneDevice).ToList();
        }

        var dir = Path.GetDirectoryName(_bondsFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var plain = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
        var cipher = _protector.Protect(plain);
        var tmp = _bondsFilePath + ".tmp." + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(tmp, cipher, ct).ConfigureAwait(false);
        File.Move(tmp, _bondsFilePath, overwrite: true);
    }

    private void PruneExpiredSessionsLocked()
    {
        var now = DateTimeOffset.UtcNow;
        var expired = _sessions.Where(kv => kv.Value.ExpiresUtc <= now || kv.Value.Consumed).Select(kv => kv.Key).ToList();
        foreach (var k in expired)
            _sessions.Remove(k);
    }

    private void PruneExpiredPendingRequestsLocked()
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-10);
        var stale = _pendingRequests.Where(kv => kv.Value.RequestedUtc < cutoff).Select(kv => kv.Key).ToList();
        foreach (var k in stale)
            _pendingRequests.Remove(k);
    }

    private void EnsureOneDefaultLocked()
    {
        if (_devices.Count > 0 && !_devices.Any(d => d.IsDefault))
            _devices[0].IsDefault = true;
    }

    private static string ComputeTokenHashBase64(string rawSecret) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(rawSecret)));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string NormalizeDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "My Phone";
        var trimmed = name.Trim();
        return trimmed.Length > 40 ? trimmed[..40] : trimmed;
    }

    private BondedDevice? FindMatchingDeviceLocked(string cleanName, string? clientId, string? clientIp, string? existingSecret)
    {
        if (!string.IsNullOrWhiteSpace(existingSecret))
        {
            var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(existingSecret.Trim()));
            var bySecret = FindDeviceByTokenHashLocked(candidateHash);
            if (bySecret is not null)
                return bySecret;
        }

        if (!string.IsNullOrEmpty(clientId))
        {
            var byClient = _devices.FirstOrDefault(d => string.Equals(d.ClientId, clientId, StringComparison.Ordinal));
            if (byClient is not null)
                return byClient;
        }

        if (!string.IsNullOrEmpty(clientIp))
        {
            var byIpAndName = _devices.FirstOrDefault(d =>
                string.Equals(d.LastIp, clientIp, StringComparison.Ordinal) &&
                string.Equals(d.Name, cleanName, StringComparison.OrdinalIgnoreCase));
            if (byIpAndName is not null)
                return byIpAndName;
        }

        return null;
    }

    private BondedDevice? FindDeviceByTokenHashLocked(byte[] candidateHash)
    {
        foreach (var dev in _devices)
        {
            byte[] storedHash;
            try
            {
                storedHash = Convert.FromBase64String(dev.TokenHashBase64);
            }
            catch (FormatException)
            {
                continue;
            }

            if (storedHash.Length == candidateHash.Length &&
                CryptographicOperations.FixedTimeEquals(storedHash, candidateHash))
            {
                return dev;
            }
        }
        return null;
    }

    private static string? NormalizeOptionalTag(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    private static BondedDevice CloneDevice(BondedDevice d) => new()
    {
        Id = d.Id,
        Name = d.Name,
        TokenHashBase64 = d.TokenHashBase64,
        ClientId = d.ClientId,
        LastIp = d.LastIp,
        CreatedUtc = d.CreatedUtc,
        LastSeenUtc = d.LastSeenUtc,
        IsDefault = d.IsDefault
    };
}
