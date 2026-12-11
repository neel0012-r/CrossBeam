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
}
