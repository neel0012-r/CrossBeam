using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using CrossBeam.Core.Edge;
using CrossBeam.Core.Models;

namespace CrossBeam.Core.Ipc;

public enum IpcCommand
{
    GetState = 0,
    UpdateSettings = 1,
    BeamFiles = 2,
    BeamText = 3,
    StartPairing = 4,
    ApprovePair = 5,
    RejectPair = 6,
    SetDefaultDevice = 7,
    RenameDevice = 8,
    RevokeDevice = 9,
    PingDevices = 10,
    ClearHistory = 11,
    RevokeAll = 12,
    ShutdownWorker = 13,
    DeleteItem = 14,
    SetWindowSize = 15
}

public sealed class WorkerIpcRequest
{
    public IpcCommand Command { get; set; }
    public JsonElement? Payload { get; set; }

    public static WorkerIpcRequest Create<T>(IpcCommand command, T payload) => new()
    {
        Command = command,
        Payload = JsonSerializer.SerializeToElement(payload, WorkerIpcSerializer.Options)
    };

    public static WorkerIpcRequest Create(IpcCommand command) => new() { Command = command };

    public T? ReadPayload<T>() =>
        Payload.HasValue ? Payload.Value.Deserialize<T>(WorkerIpcSerializer.Options) : default;
}

public sealed class WorkerIpcResponse
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public JsonElement? Data { get; set; }

    public static WorkerIpcResponse Ok<T>(T data) => new()
    {
        Success = true,
        Data = JsonSerializer.SerializeToElement(data, WorkerIpcSerializer.Options)
    };

    public static WorkerIpcResponse OkEmpty() => new() { Success = true };
    public static WorkerIpcResponse Fail(string error) => new() { Success = false, Error = error };

    public T? ReadData<T>() =>
        Data.HasValue ? Data.Value.Deserialize<T>(WorkerIpcSerializer.Options) : default;
}

public sealed class BeamFilesPayload
{
    public List<string> Paths { get; set; } = new();
    public List<string>? TargetDeviceIds { get; set; }
}

public sealed class BeamTextPayload
{
    public string Text { get; set; } = string.Empty;
    public List<string>? TargetDeviceIds { get; set; }
}

public sealed class DeviceActionPayload
{
    public string DeviceId { get; set; } = string.Empty;
    public string? NewName { get; set; }
}

public sealed class PairActionPayload
{
    public string RequestId { get; set; } = string.Empty;
}

public sealed class DeleteItemPayload
{
    public string ItemId { get; set; } = string.Empty;
}

public sealed class WindowSizePayload
{
    public int WidthPx { get; set; }
    public int HeightPx { get; set; }
}

public sealed class WorkerStateSnapshot
{
    public long Revision { get; set; }
    public int LastWindowWidthPx { get; set; }
    public int LastWindowHeightPx { get; set; }
    public bool IsRunning { get; set; }
    public int Port { get; set; }
    public string LanIp { get; set; } = string.Empty;
    public string MdnsHost { get; set; } = string.Empty;
    public string? PairCode { get; set; }
    public string? PairUrlMdns { get; set; }
    public string? PairUrlRawIp { get; set; }
    public string? BondUrlMdns { get; set; }
    public string? BondUrlRawIp { get; set; }
    public int ConnectedPhoneCount { get; set; }
    public long TotalHttpConnections { get; set; }
    public string? LastRemoteClient { get; set; }
    public CrossBeamSettings Settings { get; set; } = new();
    public List<MonitorDescriptor> Monitors { get; set; } = new();
    public List<string> OnlineDeviceIds { get; set; } = new();
    public List<BondedDevice> Devices { get; set; } = new();
    public List<PendingPairRequest> PendingPairs { get; set; } = new();
    public List<PocketItem> Items { get; set; } = new();
}

public static class WorkerIpcSerializer
{
    public const string PipeName = "CrossBeam_IPC_v1";

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize(WorkerIpcRequest req) => JsonSerializer.Serialize(req, Options);
    public static string Serialize(WorkerIpcResponse resp) => JsonSerializer.Serialize(resp, Options);
    public static WorkerIpcRequest? DeserializeRequest(string json) => JsonSerializer.Deserialize<WorkerIpcRequest>(json, Options);
    public static WorkerIpcResponse? DeserializeResponse(string json) => JsonSerializer.Deserialize<WorkerIpcResponse>(json, Options);

    public static async Task<WorkerIpcResponse?> SendAsync(WorkerIpcRequest req, int timeoutMs = 2000, CancellationToken ct = default)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);

        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);

        await writer.WriteLineAsync(Serialize(req)).ConfigureAwait(false);
        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(line) ? null : DeserializeResponse(line);
    }
}
