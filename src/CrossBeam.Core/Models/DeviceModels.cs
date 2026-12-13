namespace CrossBeam.Core.Models;

/// <summary>Represents a lifetime-paired phone or browser device.</summary>
public sealed class BondedDevice
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = "Phone";
    public string TokenHashBase64 { get; set; } = string.Empty;
    public string? ClientId { get; set; }
    public string? LastIp { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsDefault { get; set; }
}

/// <summary>Short-lived QR pairing token awaiting scan and PC approval.</summary>
public sealed class PairingSession
{
    public string Code { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresUtc { get; set; } = DateTimeOffset.UtcNow.AddMinutes(5);
    public bool Consumed { get; set; }
}

/// <summary>Phone request submitted after scanning QR, awaiting user approval on PC.</summary>
public sealed class PendingPairRequest
{
    public string RequestId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = "My Phone";
    public string? ClientId { get; set; }
    public string? ClientIp { get; set; }
    public string? ReplaceDeviceId { get; set; }
    public DateTimeOffset RequestedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Status { get; set; } = "Pending"; // Pending | Approved | Rejected
    public string? IssuedDeviceId { get; set; }
    public string? IssuedSecret { get; set; }
}

public sealed class BondApprovalResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public BondedDevice? Device { get; set; }
    public string? RawSecret { get; set; }
}
