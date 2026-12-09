using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace CoreSpec.Host;

/// <summary>
/// Single-instance guard using Local\CoreSpec_SingleInstance_v1 Mutex and current-user-only NamedPipe.
/// Supports waking L2 main console on second launch and cleanly shutting down primary instance on --uninstall.
/// </summary>
public sealed class SingleInstanceManager : IDisposable
{
    private const string MutexName = @"Local\CoreSpec_SingleInstance_v1";
    private readonly string _pipeName;
    private readonly Mutex _mutex;
    private readonly bool _isPrimary;
    private readonly CancellationTokenSource _cts = new();
    private Task? _serverTask;
    private bool _disposed;

    public bool IsPrimary => _isPrimary;

    public SingleInstanceManager()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        _pipeName = $"CoreSpec_Wakeup_v1_{sid}";
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        _isPrimary = createdNew;
    }

    public void StartListening(Action<string> onCommand)
    {
        if (!_isPrimary || _serverTask != null) return;
        _serverTask = Task.Run(() => ListenLoopAsync(onCommand, _cts.Token));
    }

    public bool SendCommandToPrimary(string command, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(timeoutMs);
            byte[] bytes = Encoding.UTF8.GetBytes(command + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(Action<string> onCommand, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = CreateUserOnlyServerStream();
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 256, leaveOpen: true);
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    onCommand(line.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }
    }

    private NamedPipeServerStream CreateUserOnlyServerStream()
    {
        var security = new PipeSecurity();
        var userSid = WindowsIdentity.GetCurrent().User;
        if (userSid != null)
        {
            security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.In,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 512,
            outBufferSize: 512,
            security);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _serverTask?.Wait(400); } catch { }
        _cts.Dispose();
        if (_isPrimary)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
