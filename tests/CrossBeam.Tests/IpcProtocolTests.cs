using CrossBeam.Core.Ipc;
using CrossBeam.Core.Models;
using Xunit;

namespace CrossBeam.Tests;

public sealed class IpcProtocolTests
{
    [Fact]
    public void IpcProtocol_RoundTripSerializesCommandsAndState()
    {
        var req = WorkerIpcRequest.Create(IpcCommand.BeamFiles, new BeamFilesPayload
        {
            Paths = [@"C:\temp\demo.pdf"],
            TargetDeviceIds = ["dev1"]
        });

        var json = WorkerIpcSerializer.Serialize(req);
        var parsed = WorkerIpcSerializer.DeserializeRequest(json);
        Assert.NotNull(parsed);
        Assert.Equal(IpcCommand.BeamFiles, parsed!.Command);

        var files = parsed.ReadPayload<BeamFilesPayload>();
        Assert.NotNull(files);
        Assert.Single(files!.Paths);
        Assert.Equal(@"C:\temp\demo.pdf", files.Paths[0]);

        var state = new WorkerStateSnapshot
        {
            IsRunning = true,
            Port = 58921,
            LanIp = "192.168.1.42",
            MdnsHost = "desktop.local",
            PairUrlMdns = "http://desktop.local:58921/?pair=ABC",
            PairUrlRawIp = "http://192.168.1.42:58921/?pair=ABC",
            Settings = new CrossBeamSettings()
        };

        var resp = WorkerIpcResponse.Ok(state);
        var respJson = WorkerIpcSerializer.Serialize(resp);
        var respParsed = WorkerIpcSerializer.DeserializeResponse(respJson);
        Assert.NotNull(respParsed);
        Assert.True(respParsed!.Success);
        var decodedState = respParsed.ReadData<WorkerStateSnapshot>();
        Assert.NotNull(decodedState);
        Assert.Equal(58921, decodedState!.Port);
    }

    [Fact]
    public void IpcProtocol_RoundTripSerializesSessionWindowSize()
    {
        var req = WorkerIpcRequest.Create(IpcCommand.SetWindowSize, new WindowSizePayload
        {
            WidthPx = 940,
            HeightPx = 580
        });

        var parsed = WorkerIpcSerializer.DeserializeRequest(WorkerIpcSerializer.Serialize(req));
        Assert.NotNull(parsed);
        Assert.Equal(IpcCommand.SetWindowSize, parsed!.Command);

        var payload = parsed.ReadPayload<WindowSizePayload>();
        Assert.NotNull(payload);
        Assert.Equal(940, payload!.WidthPx);
        Assert.Equal(580, payload.HeightPx);

        var state = new WorkerStateSnapshot
        {
            LastWindowWidthPx = 940,
            LastWindowHeightPx = 580
        };
        var decoded = WorkerIpcSerializer.DeserializeResponse(
            WorkerIpcSerializer.Serialize(WorkerIpcResponse.Ok(state)))!.ReadData<WorkerStateSnapshot>();
        Assert.Equal(940, decoded!.LastWindowWidthPx);
        Assert.Equal(580, decoded.LastWindowHeightPx);
    }
}
