using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using CrossBeam.Core.Ipc;

namespace CrossBeam.Worker.Ipc;

/// <summary>Current-user-SID restricted Named Pipe IPC server for CrossBeam.UI communication.</summary>
internal sealed class WorkerIpcServer : IDisposable
{
    private readonly Func<WorkerIpcRequest, Task<WorkerIpcResponse>> _handler;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    public WorkerIpcServer(Func<WorkerIpcRequest, Task<WorkerIpcResponse>> handler)
    {
        _handler = handler;
    }

    public void Start()
    {
        _loopTask ??= Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var security = new PipeSecurity();
        var userSid = WindowsIdentity.GetCurrent().User;
        if (userSid is not null)
            security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));

        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(
                    WorkerIpcSerializer.PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    4096,
                    4096,
                    security);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var activePipe = pipe;
                pipe = null;
                _ = Task.Run(() => HandleConnectionAsync(activePipe, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                    return;

                var req = WorkerIpcSerializer.DeserializeRequest(line);
                var resp = req is null
                    ? WorkerIpcResponse.Fail("Invalid IPC request.")
                    : await _handler(req).ConfigureAwait(false);

                await writer.WriteLineAsync(WorkerIpcSerializer.Serialize(resp)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore client disconnect.
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
