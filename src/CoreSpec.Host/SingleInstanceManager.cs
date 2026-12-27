using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using CoreSpec.Control;
using CoreSpec.Native;

namespace CoreSpec.Host;

/// <summary>
/// Single-instance guard using Local\CoreSpec_SingleInstance_v1 Mutex and current-user-only NamedPipe.
/// Supports cross-IL (Medium IL <-> High IL) communication by lowering the server pipe's Mandatory Label
/// to Medium IL (S:(ML;;NW;;;ME)) while keeping the DACL strictly scoped to the current user SID (never Everyone).
/// Enforces a strict command whitelist: SHOW_L2, QUIT, QUIT_HANDOFF, QUIT_HANDOFF_AUTOSTART.
/// </summary>
public sealed class SingleInstanceManager : IDisposable
{
    public const string CmdShowL2 = "SHOW_L2";
    public const string CmdQuit = "QUIT";
    public const string CmdQuitHandoff = "QUIT_HANDOFF";
    public const string CmdQuitHandoffAutostart = "QUIT_HANDOFF_AUTOSTART";
    public const string CmdPing = "PING";

    private const string MutexName = @"Local\CoreSpec_SingleInstance_v1";
    private const string MediumIntegritySddl = "S:(ML;;NW;;;ME)";

    private static readonly HashSet<string> AllowedCommands = new(StringComparer.Ordinal)
    {
        CmdShowL2,
        CmdQuit,
        CmdQuitHandoff,
        CmdQuitHandoffAutostart,
        CmdPing
    };

    private readonly string _pipeName;
    private readonly bool _isolated;
    private readonly BoundedLogger? _logger;
    private Mutex? _mutex;
    private readonly bool _isPrimary;
    private readonly CancellationTokenSource _cts = new();
    private Task? _serverTask;
    private bool _disposed;

    public bool IsPrimary => _isPrimary;
    public uint LastLabelSecurityWin32Error { get; private set; }

    public SingleInstanceManager(BoundedLogger? logger = null) : this(logger, "") { }

    // The test host shares the user's session even on a non-input desktop.
    internal static SingleInstanceManager CreateIsolatedForTest(Guid scope, BoundedLogger? logger = null) =>
        new(logger, $"_Test_{scope:N}");

    internal string PipeNameForTest => _pipeName;

    private SingleInstanceManager(BoundedLogger? logger, string suffix)
    {
        _logger = logger;
        _isolated = suffix.Length > 0;
        _pipeName = GetCurrentUserPipeName() + suffix;
        string mutexName = MutexName + suffix;
        try
        {
            var userSid = WindowsIdentity.GetCurrent().User;
            if (userSid != null)
            {
                var mutexSec = new MutexSecurity();
                mutexSec.AddAccessRule(new MutexAccessRule(userSid, MutexRights.FullControl, AccessControlType.Allow));
                var candidate = MutexAcl.Create(initiallyOwned: true, mutexName, out bool createdNew, mutexSec);
                if (createdNew)
                {
                    _mutex = candidate;
                    _isPrimary = true;
                }
                else
                {
                    // Never keep an open kernel handle to another primary's mutex; otherwise
                    // a subsequent takeover after killing a stale primary would self-lock.
                    try { candidate.Dispose(); } catch { }
                    _mutex = null;
                    _isPrimary = false;
                }
            }
            else
            {
                var candidate = new Mutex(true, mutexName, out bool createdNew);
                if (createdNew)
                {
                    _mutex = candidate;
                    _isPrimary = true;
                }
                else
                {
                    try { candidate.Dispose(); } catch { }
                    _mutex = null;
                    _isPrimary = false;
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Existing primary instance is likely running at High IL (elevated).
            // Safely treat this instance as secondary and let caller wake primary via NamedPipe.
            _mutex = null;
            _isPrimary = false;
        }
    }

    public static string GetCurrentUserPipeName()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        return $"CoreSpec_Wakeup_v1_{sid}";
    }

    public static bool IsAllowedCommand(string? command) =>
        !string.IsNullOrWhiteSpace(command) && AllowedCommands.Contains(command.Trim());

    public void StartListening(Action<string> onCommand)
    {
        if (!_isPrimary || _serverTask != null) return;
        _serverTask = Task.Run(() => ListenLoopAsync(onCommand, _cts.Token));
    }

    public bool SendCommandToPrimary(string command, int timeoutMs = 1500) =>
        SendToPipe(_isolated ? _pipeName : null, command, timeoutMs);

    /// <summary>
    /// Sends a whitelisted command directly to the running primary instance's NamedPipe
    /// without acquiring the single-instance Mutex first (required for --elevated-handoff).
    /// </summary>
    public static bool SendCommandToRunningPrimary(string command, int timeoutMs = 1500) =>
        SendToPipe(null, command, timeoutMs);

    private static bool SendToPipe(string? isolatedPipeName, string command, int timeoutMs)
    {
        if (!IsAllowedCommand(command)) return false;

        try
        {
            if (isolatedPipeName == null && string.Equals(command.Trim(), CmdShowL2, StringComparison.Ordinal))
            {
                try { User32Api.AllowSetForegroundWindow(NativeConstants.ASFW_ANY); } catch { }
            }

            string pipeName = isolatedPipeName ?? GetCurrentUserPipeName();
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(timeoutMs);
            byte[] bytes = Encoding.UTF8.GetBytes(command.Trim() + "\n");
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
                string cmd = line?.Trim() ?? "";
                if (IsAllowedCommand(cmd))
                {
                    onCommand(cmd);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(150, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private NamedPipeServerStream CreateUserOnlyServerStream()
    {
        var server = CreateUserOnlyServerStream(_pipeName, out uint labelWin32Error, _logger);
        LastLabelSecurityWin32Error = labelWin32Error;
        return server;
    }

    public static NamedPipeServerStream CreateUserOnlyServerStream(
        string pipeName,
        out uint labelWin32Error,
        BoundedLogger? logger = null)
    {
        var security = new PipeSecurity();
        var userSid = WindowsIdentity.GetCurrent().User;
        if (userSid != null)
        {
            // Strictly current user SID only — NEVER Everyone.
            // Server needs FullControl (including WRITE_OWNER/SACL adjustment); clients connect with PipeDirection.Out.
            security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        // Explicitly pass PipeAccessRights.TakeOwnership (WRITE_OWNER) so SetSecurityInfo(LABEL_SECURITY_INFORMATION)
        // succeeds on the server pipe handle without ERROR_ACCESS_DENIED (5).
        var server = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.In,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 512,
            outBufferSize: 512,
            security,
            HandleInheritability.None,
            PipeAccessRights.TakeOwnership);

        labelWin32Error = TryApplyMediumIntegrityLabel(server, logger);
        return server;
    }

    public static uint TryApplyMediumIntegrityLabel(NamedPipeServerStream server, BoundedLogger? logger = null)
    {
        IntPtr pSecurityDescriptor = IntPtr.Zero;
        bool addedRef = false;
        try
        {
            if (!Advapi32Api.ConvertStringSecurityDescriptorToSecurityDescriptorW(
                    MediumIntegritySddl,
                    NativeConstants.SDDL_REVISION_1,
                    out pSecurityDescriptor,
                    out _))
            {
                uint err = (uint)Marshal.GetLastWin32Error();
                (logger ?? new BoundedLogger()).Warn("IPC", $"ConvertStringSecurityDescriptorToSecurityDescriptorW failed win32={err}");
                return err != 0 ? err : 1u;
            }

            if (!Advapi32Api.GetSecurityDescriptorSacl(
                    pSecurityDescriptor,
                    out bool saclPresent,
                    out IntPtr pSacl,
                    out _) ||
                !saclPresent ||
                pSacl == IntPtr.Zero)
            {
                uint err = (uint)Marshal.GetLastWin32Error();
                (logger ?? new BoundedLogger()).Warn("IPC", $"GetSecurityDescriptorSacl failed win32={err} saclPresent={saclPresent}");
                return err != 0 ? err : 1u;
            }

            var safeHandle = server.SafePipeHandle;
            safeHandle.DangerousAddRef(ref addedRef);
            IntPtr rawHandle = safeHandle.DangerousGetHandle();
            uint win32Err = Advapi32Api.SetSecurityInfo(
                rawHandle,
                NativeConstants.SE_KERNEL_OBJECT,
                NativeConstants.LABEL_SECURITY_INFORMATION,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                pSacl);
            if (win32Err != 0)
            {
                (logger ?? new BoundedLogger()).Warn("IPC", $"SetSecurityInfo(LABEL_SECURITY_INFORMATION) failed with Win32 error {win32Err}.");
            }
            return win32Err;
        }
        catch (Exception ex)
        {
            // Best-effort mandatory label lowering; pipe still functions at current IL.
            (logger ?? new BoundedLogger()).Warn("IPC", $"TryApplyMediumIntegrityLabel exception: {ex.Message}");
            return 1u;
        }
        finally
        {
            if (addedRef)
            {
                try { server.SafePipeHandle.DangerousRelease(); } catch { }
            }
            if (pSecurityDescriptor != IntPtr.Zero)
            {
                Kernel32Api.LocalFree(pSecurityDescriptor);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _serverTask?.Wait(400); } catch { }
        _cts.Dispose();
        if (_mutex != null)
        {
            if (_isPrimary)
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }
            try { _mutex.Dispose(); } catch { }
            _mutex = null;
        }
    }
}
