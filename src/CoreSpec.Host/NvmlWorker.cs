using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using Microsoft.Win32.SafeHandles;

namespace CoreSpec.Host;

/// <summary>
/// Some NVML versions leave a large driver mapping after shutdown. Load it
/// only in a disposable copy of this single file (standard process directly, or
/// a restricted Medium-IL de-elevated child when running elevated).
/// No command line paths, system-wide endpoint or cross-token activation.
/// </summary>
internal sealed class NvmlSession
{
    internal const string Argument = "--nvml-worker";
    private readonly string? _image;
    private readonly byte[]? _initialHash;
    private readonly bool _measure;
    private readonly BoundedLogger? _log;
    private Func<uint[]?>? _childCpuSetsProvider;
    private Action<IntPtr>? _childAffinityApplier;
    internal string Mode { get; private set; } = "unused";
    internal bool Exited { get; private set; } = true;
    internal int Replies { get; private set; }
    internal int SensorCount { get; private set; }
    internal double PeakWorkerPrivateWsMb { get; private set; }

    internal NvmlSession(bool measure = false, BoundedLogger? logger = null)
    {
        _measure = measure;
        _log = logger;
        (_image, _initialHash) = CaptureWorkerIdentity();
    }

    internal void SetPreferredCpuSetIdsProvider(Func<uint[]?>? provider) =>
        Volatile.Write(ref _childCpuSetsProvider, provider);

    internal void SetChildAffinityApplier(Action<IntPtr>? applier) =>
        Volatile.Write(ref _childAffinityApplier, applier);

    private static (string?, byte[]?) CaptureWorkerIdentity()
    {
#if CORESPEC_SINGLE_FILE
        try
        {
            var image = Environment.ProcessPath;
            if (image == null || !Path.IsPathFullyQualified(image)) return (null, null);
            using var file = File.OpenRead(image);
            return (image, Fingerprint(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
#endif
        return (null, null);
    }

    internal INvmlSource? Open(CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return null;
        Mode = "in-process";
#if CORESPEC_SINGLE_FILE
        string fallbackReason = "worker-image-unavailable";
#else
        string fallbackReason = "non-single-file-build";
#endif
        if (_image != null && _initialHash != null)
        {
            Worker? child = null;
            try
            {
                // Keep the verified image locked against writes and replacement
                // until the child confirms its private channel is ready.
                using var file = File.OpenRead(_image);
                if (CryptographicOperations.FixedTimeEquals(_initialHash, Fingerprint(file)))
                {
                    Action<IntPtr>? applier = Volatile.Read(ref _childAffinityApplier);
                    uint[]? cpuSets = applier == null ? Volatile.Read(ref _childCpuSetsProvider)?.Invoke() : null;
                    bool standard = IsStandardProcess();
                    child = new Worker(this, cancellation);
                    if (standard)
                    {
                        child.StartStandard(_image, applier, cpuSets);
                        Mode = "worker";
                    }
                    else
                    {
                        child.StartRestrictedDeElevated(_image, applier, cpuSets);
                        Mode = "worker-restricted";
                    }
                    return child;
                }
                Mode = "image-changed";
                fallbackReason = "image-changed";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                child?.Dispose();
                Mode = cancellation.IsCancellationRequested ? "cancelled" : "launch-unavailable";
                fallbackReason = Mode;
                if (!Exited || cancellation.IsCancellationRequested) return null;
            }
        }
        if (cancellation.IsCancellationRequested) return null;
        _log?.Warn("NVML", $"Falling back to in-process NvmlReader.Open() (reason={fallbackReason}, mode={Mode}).");
        Trace.TraceWarning("NVML falling back to in-process NvmlReader.Open() (reason={0}, mode={1}).", fallbackReason, Mode);
        return NvmlReader.Open();
    }

    internal static byte[] Fingerprint(Stream stream)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(stream);
    }

    // An unavailable token query is NOT evidence of an ordinary token.
    internal static unsafe bool IsStandardProcess()
    {
        if (!Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), NativeConstants.TOKEN_QUERY, out var token))
            return false;
        try
        {
            const int TokenElevation = 20;
            uint elevated = 1;
            return Advapi32Api.GetTokenInformation(token, TokenElevation, (IntPtr)(&elevated), sizeof(uint), out uint size)
                && size == sizeof(uint) && elevated == 0;
        }
        finally { Kernel32Api.CloseHandle(token); }
    }

    internal static bool IsUnprivilegedWorkerProcess()
    {
        if (IsStandardProcess()) return true;
        if (!Advapi32Api.OpenProcessToken(
                Kernel32Api.GetCurrentProcess(),
                NativeConstants.TOKEN_QUERY | NativeConstants.TOKEN_DUPLICATE,
                out var token))
            return false;
        try
        {
            return IsRestrictedMediumToken(token);
        }
        finally { Kernel32Api.CloseHandle(token); }
    }

    internal static unsafe bool IsRestrictedMediumToken(IntPtr token)
    {
        if (token == IntPtr.Zero) return false;

        // 1. Must carry restrictions (DISABLE_MAX_PRIVILEGE / disabled SIDs).
        // Never use IsTokenRestricted(), which returns FALSE when RestrictedSidCount == 0.
        uint hasRestrictions = 0;
        if (!Advapi32Api.GetTokenInformation(token, NativeConstants.TokenHasRestrictions,
                (IntPtr)(&hasRestrictions), sizeof(uint), out uint resSize) ||
            (resSize != 1 && resSize != sizeof(uint)) || hasRestrictions == 0)
            return false;

        // 2. Integrity level must be <= Medium (0x2000).
        byte* ilBuf = stackalloc byte[128];
        if (!Advapi32Api.GetTokenInformation(token, NativeConstants.TokenIntegrityLevel, (IntPtr)ilBuf, 128, out _))
            return false;
        IntPtr labelSid = ((TOKEN_MANDATORY_LABEL*)ilBuf)->Label.Sid;
        if (labelSid == IntPtr.Zero) return false;
        IntPtr subCountPtr = Advapi32Api.GetSidSubAuthorityCount(labelSid);
        if (subCountPtr == IntPtr.Zero || Marshal.ReadByte(subCountPtr) == 0) return false;
        IntPtr ridPtr = Advapi32Api.GetSidSubAuthority(labelSid, (uint)Marshal.ReadByte(subCountPtr) - 1);
        if (ridPtr == IntPtr.Zero) return false;
        uint rid = unchecked((uint)Marshal.ReadInt32(ridPtr));
        if (rid > NativeConstants.SECURITY_MANDATORY_MEDIUM_RID) return false;

        // 3. Must NOT be an enabled member of BUILTIN\Administrators.
        // CheckTokenMembership requires an impersonation token when explicitly supplied.
        byte* adminSid = stackalloc byte[68];
        uint adminSidSize = 68;
        if (!Advapi32Api.CreateWellKnownSid(NativeConstants.WinBuiltinAdministratorsSid, IntPtr.Zero, (IntPtr)adminSid, ref adminSidSize))
            return false;
        if (!Advapi32Api.DuplicateTokenEx(token, NativeConstants.TOKEN_QUERY, IntPtr.Zero,
                NativeConstants.SecurityIdentification, NativeConstants.TokenImpersonation, out IntPtr hImp))
            return false;
        try
        {
            if (!Advapi32Api.CheckTokenMembership(hImp, (IntPtr)adminSid, out bool isAdmin) || isAdmin)
                return false;
        }
        finally { Kernel32Api.CloseHandle(hImp); }

        // 4. TokenPrivileges must contain zero privileges other than SeChangeNotifyPrivilege.
        if (!Advapi32Api.LookupPrivilegeValueW(null, "SeChangeNotifyPrivilege", out LUID changeNotifyLuid))
            return false;

        uint privSize = 0;
        bool privOk = Advapi32Api.GetTokenInformation(token, NativeConstants.TokenPrivileges, IntPtr.Zero, 0, out privSize);
        if (!privOk && Marshal.GetLastWin32Error() != NativeConstants.ERROR_INSUFFICIENT_BUFFER)
            return false;
        if (privSize == 0) return privOk;
        if (privSize < sizeof(uint) || privSize > 64 * 1024) return false;

        IntPtr privBuf = Marshal.AllocHGlobal((int)privSize);
        try
        {
            if (!Advapi32Api.GetTokenInformation(token, NativeConstants.TokenPrivileges, privBuf, privSize, out _))
                return false;
            uint count = *(uint*)privBuf;
            long needed = 4L + count * 12L;
            if (needed > privSize) return false;
            byte* entries = (byte*)privBuf + 4;
            for (uint i = 0; i < count; i++)
            {
                var luid = *(LUID*)(entries + i * 12);
                if (luid.LowPart != changeNotifyLuid.LowPart || luid.HighPart != changeNotifyLuid.HighPart)
                    return false;
            }
        }
        finally { Marshal.FreeHGlobal(privBuf); }

        return true;
    }

    internal static int Run()
    {
        if (!IsUnprivilegedWorkerProcess() || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return Serve(input, output, NvmlReader.Open);
    }

    private const byte Hello = 0x43;
    private const byte Read = 1;
    private const int MaxPayload = 32 * 1024;

    internal static int Serve(Stream input, Stream output, Func<INvmlSource?> open)
    {
        try
        {
            // The parent sends Hello only after it has attached the kill job.
            // If it vanishes before attachment, this process is still bounded.
            var first = Task.Run(input.ReadByte);
            if (!first.Wait(5000) || first.Result != Hello) return 2;
            output.WriteByte(Hello);
            output.Flush();
            if (input.ReadByte() != Read) return 0;
            using var reader = open();
            using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            if (reader == null) { writer.Write(0); return 0; }
            do
            {
                byte[] data = JsonSerializer.SerializeToUtf8Bytes(reader.ReadAll());
                if (data.Length > MaxPayload) return 3;
                writer.Write(data.Length);
                writer.Write(data);
                writer.Flush();
            } while (input.ReadByte() == Read);
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return 3; }
    }

    internal static NvmlGpuSnapshot[]? ReadReply(BinaryReader input)
    {
        int length = input.ReadInt32();
        if (length == 0) return null;
        if (length is < 0 or > MaxPayload) throw new InvalidDataException();
        byte[] bytes = input.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        var reply = JsonSerializer.Deserialize<NvmlGpuSnapshot[]>(bytes);
        if (reply == null || reply.Length > 16 || Array.Exists(reply, r => r == null))
            throw new InvalidDataException();
        return reply;
    }

    internal sealed class PipeChannel : IDisposable
    {
        private readonly Stream _requests;
        private readonly BinaryReader _replies;
        private readonly SafeFileHandle? _replyHandle;
        private readonly TimeSpan _timeout;
        private readonly Action? _cancelPendingReadOverride;
        private readonly object _lock = new();
        private Task? _pendingRead;
        private bool _readActive;
        private bool _disposed;
        private bool _requestsDisposed;
        private bool _repliesDisposeClaimed;
        private volatile bool _repliesDisposed;

        internal PipeChannel(
            Stream requests,
            BinaryReader replies,
            TimeSpan? timeout = null,
            Action? cancelPendingReadOverride = null)
        {
            _requests = requests;
            _replies = replies;
            _replyHandle = replies.BaseStream is FileStream fs ? fs.SafeFileHandle : null;
            _timeout = timeout ?? TimeSpan.FromSeconds(2);
            _cancelPendingReadOverride = cancelPendingReadOverride;
        }

        internal bool HasPendingRead
        {
            get
            {
                lock (_lock)
                {
                    return _readActive || (_pendingRead is { IsCompleted: false });
                }
            }
        }

        internal bool AreRepliesDisposed => _repliesDisposed;

        internal void CloseRequests()
        {
            bool disposeNow;
            lock (_lock)
            {
                disposeNow = !_requestsDisposed;
                _requestsDisposed = true;
            }
            if (disposeNow)
            {
                try { _requests.Dispose(); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }

        internal void CancelPendingRead()
        {
            if (_cancelPendingReadOverride != null)
            {
                bool shouldInvoke;
                lock (_lock) shouldInvoke = !_repliesDisposeClaimed;
                if (shouldInvoke)
                {
                    try { _cancelPendingReadOverride(); } catch { }
                }
                return;
            }

            if (!OperatingSystem.IsWindows()) return;

            SafeFileHandle? handle = null;
            bool addedRef = false;
            lock (_lock)
            {
                if (_repliesDisposeClaimed || _replyHandle == null || _replyHandle.IsInvalid || _replyHandle.IsClosed)
                    return;
                try
                {
                    _replyHandle.DangerousAddRef(ref addedRef);
                    handle = _replyHandle;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }

            try
            {
                if (addedRef && handle != null)
                    Kernel32Api.CancelIoEx(handle.DangerousGetHandle(), IntPtr.Zero);
            }
            finally
            {
                if (addedRef && handle != null)
                    handle.DangerousRelease();
            }
        }

        internal T Request<T>(byte command, Func<BinaryReader, T> receive, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            lock (_lock)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(PipeChannel));
                if (_readActive) throw new InvalidOperationException("Concurrent NVML pipe read is not supported.");
                _readActive = true;
            }

            try
            {
                _requests.WriteByte(command);
                _requests.Flush();
            }
            catch
            {
                ReleaseReadActive(completedTask: null);
                throw;
            }

            Task<T>? readTask = null;
            BinaryReader? disposeNow = null;
            int requestAborted = 0;
            lock (_lock)
            {
                if (_disposed)
                {
                    disposeNow = ReleaseReadActiveLocked(completedTask: null);
                }
                else
                {
                    Task<T>? self = null;
                    self = new Task<T>(() =>
                    {
                        try
                        {
                            if (Volatile.Read(ref requestAborted) != 0)
                                throw new OperationCanceledException();
                            return receive(_replies);
                        }
                        finally
                        {
                            ReleaseReadActive(self);
                        }
                    });
                    readTask = self;
                    _pendingRead = readTask;
                }
            }

            if (readTask == null)
            {
                if (disposeNow != null)
                {
                    try { disposeNow.Dispose(); } catch { }
                    finally { _repliesDisposed = true; }
                }
                throw new ObjectDisposedException(nameof(PipeChannel));
            }

            try
            {
                readTask.Start(TaskScheduler.Default);
            }
            catch
            {
                ReleaseReadActive(readTask);
                throw;
            }

            try
            {
                return readTask.WaitAsync(_timeout, cancellation).GetAwaiter().GetResult();
            }
            catch
            {
                Volatile.Write(ref requestAborted, 1);
                if (readTask.IsCompleted)
                {
                    _ = readTask.Exception;
                }
                else
                {
                    _ = readTask.ContinueWith(
                        static t => _ = t.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    CancelPendingRead();
                    // Close the narrow TOCTOU window where readTask passed the requestAborted check
                    // just before entering Win32 ReadFile and missed the first CancelIoEx.
                    _ = Task.Run(async () =>
                    {
                        for (int i = 0; i < 10 && !readTask.IsCompleted; i++)
                        {
                            await Task.Delay(25).ConfigureAwait(false);
                            if (readTask.IsCompleted) break;
                            CancelPendingRead();
                        }
                    });
                }
                throw;
            }
        }

        private void ReleaseReadActive(Task? completedTask)
        {
            BinaryReader? deferredDispose;
            lock (_lock)
            {
                deferredDispose = ReleaseReadActiveLocked(completedTask);
            }
            if (deferredDispose != null)
            {
                try { deferredDispose.Dispose(); } catch { }
                finally { _repliesDisposed = true; }
            }
        }

        private BinaryReader? ReleaseReadActiveLocked(Task? completedTask)
        {
            _readActive = false;
            if (completedTask != null && ReferenceEquals(_pendingRead, completedTask))
                _pendingRead = null;
            if (_disposed && !_repliesDisposeClaimed)
            {
                _repliesDisposeClaimed = true;
                return _replies;
            }
            return null;
        }

        public void Dispose() => Dispose(waitTimeoutMs: 1000);

        internal void Dispose(int waitTimeoutMs)
        {
            CloseRequests();

            Task? pending;
            lock (_lock)
            {
                _disposed = true;
                pending = _pendingRead;
            }

            if (pending != null && !pending.IsCompleted)
            {
                int remaining = Math.Max(0, waitTimeoutMs);
                long deadline = Environment.TickCount64 + remaining;
                CancelPendingRead();
                while (!pending.IsCompleted)
                {
                    int slice = (int)Math.Min(25, Math.Max(0, deadline - Environment.TickCount64));
                    if (slice <= 0) break;
                    try
                    {
                        if (pending.Wait(slice)) break;
                    }
                    catch (AggregateException)
                    {
                        break;
                    }
                    if (!pending.IsCompleted)
                        CancelPendingRead();
                }
            }
            if (pending != null && pending.IsCompleted)
            {
                _ = pending.Exception;
            }

            BinaryReader? repliesToDispose = null;
            lock (_lock)
            {
                if (pending != null && pending.IsCompleted && ReferenceEquals(_pendingRead, pending))
                    _pendingRead = null;
                if (!_readActive && !_repliesDisposeClaimed)
                {
                    _repliesDisposeClaimed = true;
                    repliesToDispose = _replies;
                }
            }

            if (repliesToDispose != null)
            {
                try { repliesToDispose.Dispose(); } catch { }
                finally { _repliesDisposed = true; }
            }
        }
    }

    private sealed class Worker : INvmlSource
    {
        private readonly NvmlSession _session;
        private readonly CancellationToken _cancellation;
        private readonly SafeFileHandle _job = new(Kernel32Api.CreateJobObjectW(IntPtr.Zero, null), true);
        private Process? _process;
        private SafeProcessHandle? _processHandle;
        private PipeChannel? _channel;
        private int _closed;
        private volatile bool _exited;
        private NvmlProcessIdentity _identity;
        NvmlProcessIdentity INvmlSource.Worker => _exited ? default : _identity;

        internal Worker(NvmlSession session, CancellationToken cancellation)
        {
            _session = session;
            _cancellation = cancellation;
        }

        private void InitKillJob()
        {
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = NativeConstants.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (_job.IsInvalid || !Kernel32Api.SetInformationJobObject(
                    _job.DangerousGetHandle(),
                    NativeConstants.JobObjectExtendedLimitInformation,
                    ref limits,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new InvalidOperationException();
        }

        internal void StartStandard(string image, Action<IntPtr>? affinityApplier, uint[]? preferredCpuSets)
        {
            InitKillJob();
            _cancellation.ThrowIfCancellationRequested();
            bool childAssignedAndVerified = false;
            try
            {
                _process = Process.Start(new ProcessStartInfo(image, Argument)
                {
                    WorkingDirectory = Path.GetDirectoryName(image)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true
                }) ?? throw new InvalidOperationException();
                _session.Exited = false;
                _channel = new PipeChannel(
                    _process.StandardInput.BaseStream,
                    new BinaryReader(_process.StandardOutput.BaseStream));
                if (!Kernel32Api.AssignProcessToJobObject(_job.DangerousGetHandle(), _process.Handle) ||
                    !Kernel32Api.GetProcessTimes(_process.Handle, out var creation, out _, out _, out _) || creation.ToInt64() <= 0)
                    throw new InvalidOperationException("Failed to attach job or read creation time for standard worker.");
                childAssignedAndVerified = true;
                if (affinityApplier != null)
                    affinityApplier(_process.Handle);
                else if (preferredCpuSets is { Length: > 0 })
                    SelfSchedulerPolicy.ApplyCpuSetsToHandle(_process.Handle, preferredCpuSets);
                _identity = new((uint)_process.Id, creation.ToInt64());
                if (_channel.Request(Hello, static r => r.ReadByte(), _cancellation) != Hello) throw new InvalidDataException();
            }
            finally
            {
                if (!childAssignedAndVerified && _process != null)
                {
                    try
                    {
                        Kernel32Api.TerminateProcess(_process.Handle, 1);
                        uint wait = Kernel32Api.WaitForSingleObject(_process.Handle, 1000);
                        _session.Exited = _exited = wait == NativeConstants.WAIT_OBJECT_0;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        try { _session.Exited = _exited = _process.HasExited; } catch { }
                    }
                    _channel?.Dispose(); _channel = null;
                    _process.Dispose(); _process = null;
                }
            }
        }

        internal unsafe void StartRestrictedDeElevated(string image, Action<IntPtr>? affinityApplier, uint[]? preferredCpuSets)
        {
            InitKillJob();
            _cancellation.ThrowIfCancellationRequested();

            IntPtr childStdinRead = IntPtr.Zero, parentStdinWrite = IntPtr.Zero;
            IntPtr parentStdoutRead = IntPtr.Zero, childStdoutWrite = IntPtr.Zero;
            IntPtr hSelf = IntPtr.Zero, hRestricted = IntPtr.Zero;
            IntPtr attrList = IntPtr.Zero;
            bool attrListInitialized = false;
            IntPtr hThread = IntPtr.Zero;
            bool childAssignedAndVerified = false;

            try
            {
                if (!Kernel32Api.CreatePipe(out childStdinRead, out parentStdinWrite, IntPtr.Zero, 0) ||
                    !Kernel32Api.CreatePipe(out parentStdoutRead, out childStdoutWrite, IntPtr.Zero, 0))
                    throw new InvalidOperationException("CreatePipe failed.");

                if (!Kernel32Api.SetHandleInformation(childStdinRead, NativeConstants.HANDLE_FLAG_INHERIT, NativeConstants.HANDLE_FLAG_INHERIT) ||
                    !Kernel32Api.SetHandleInformation(childStdoutWrite, NativeConstants.HANDLE_FLAG_INHERIT, NativeConstants.HANDLE_FLAG_INHERIT))
                    throw new InvalidOperationException("SetHandleInformation failed.");

                uint selfAccess = NativeConstants.TOKEN_DUPLICATE | NativeConstants.TOKEN_ASSIGN_PRIMARY |
                                  NativeConstants.TOKEN_QUERY | NativeConstants.TOKEN_ADJUST_DEFAULT |
                                  NativeConstants.TOKEN_ADJUST_SESSIONID;
                if (!Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), selfAccess, out hSelf))
                    throw new InvalidOperationException("OpenProcessToken failed.");

                // Best-effort SeIncreaseQuotaPrivilege for CreateProcessAsUserW.
                if (Advapi32Api.LookupPrivilegeValueW(null, "SeIncreaseQuotaPrivilege", out var quotaLuid))
                {
                    var tp = new TOKEN_PRIVILEGES
                    {
                        PrivilegeCount = 1,
                        Privileges = new LUID_AND_ATTRIBUTES { Luid = quotaLuid, Attributes = NativeConstants.SE_PRIVILEGE_ENABLED }
                    };
                    Advapi32Api.AdjustTokenPrivileges(hSelf, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                }

                byte* adminSid = stackalloc byte[68];
                uint adminSidSize = 68;
                if (!Advapi32Api.CreateWellKnownSid(NativeConstants.WinBuiltinAdministratorsSid, IntPtr.Zero, (IntPtr)adminSid, ref adminSidSize))
                    throw new InvalidOperationException("CreateWellKnownSid(Admin) failed.");

                var disableAdmin = new SID_AND_ATTRIBUTES { Sid = (IntPtr)adminSid, Attributes = 0 };
                if (!Advapi32Api.CreateRestrictedToken(
                        hSelf, NativeConstants.DISABLE_MAX_PRIVILEGE,
                        1, ref disableAdmin, 0, IntPtr.Zero, 0, IntPtr.Zero, out hRestricted))
                    throw new InvalidOperationException("CreateRestrictedToken failed.");

                byte* mediumSid = stackalloc byte[68];
                uint mediumSidSize = 68;
                if (!Advapi32Api.CreateWellKnownSid(NativeConstants.WinMediumLabelSid, IntPtr.Zero, (IntPtr)mediumSid, ref mediumSidSize))
                    throw new InvalidOperationException("CreateWellKnownSid(Medium) failed.");

                uint sidLen = Advapi32Api.GetLengthSid((IntPtr)mediumSid);
                uint tmlLen = (uint)Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() + sidLen;
                byte* tmlBuf = stackalloc byte[(int)tmlLen];
                var tml = (TOKEN_MANDATORY_LABEL*)tmlBuf;
                tml->Label.Sid = (IntPtr)mediumSid;
                tml->Label.Attributes = NativeConstants.SE_GROUP_INTEGRITY;
                if (!Advapi32Api.SetTokenInformation(hRestricted, NativeConstants.TokenIntegrityLevel, (IntPtr)tmlBuf, tmlLen))
                    throw new InvalidOperationException("SetTokenInformation(Medium) failed.");

                // Fail-closed pre-launch token verification.
                if (!IsRestrictedMediumToken(hRestricted))
                    throw new InvalidOperationException("Restricted token verification failed.");

                // Pin the inherited handle list on stack across CreateProcessAsUserW (Win32 stores pointer, not copy).
                IntPtr* handleList = stackalloc IntPtr[2];
                handleList[0] = childStdinRead;
                handleList[1] = childStdoutWrite;

                nuint attrSize = 0;
                Kernel32Api.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
                if (attrSize == 0)
                    throw new InvalidOperationException("InitializeProcThreadAttributeList size query failed.");
                attrList = Marshal.AllocHGlobal((int)attrSize);
                if (!Kernel32Api.InitializeProcThreadAttributeList(attrList, 1, 0, ref attrSize))
                    throw new InvalidOperationException("InitializeProcThreadAttributeList failed.");
                attrListInitialized = true;

                if (!Kernel32Api.UpdateProcThreadAttribute(
                        attrList, 0, NativeConstants.PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                        (IntPtr)handleList, (nuint)(2 * sizeof(IntPtr)), IntPtr.Zero, IntPtr.Zero))
                    throw new InvalidOperationException("UpdateProcThreadAttribute failed.");

                var siEx = new STARTUPINFOEXW
                {
                    StartupInfo = new STARTUPINFOW
                    {
                        cb = (uint)Marshal.SizeOf<STARTUPINFOEXW>(),
                        dwFlags = NativeConstants.STARTF_USESTDHANDLES,
                        hStdInput = childStdinRead,
                        hStdOutput = childStdoutWrite,
                        hStdError = IntPtr.Zero
                    },
                    lpAttributeList = attrList
                };

                var cmdLine = new StringBuilder($"\"{image}\" {Argument}");
                uint flags = NativeConstants.CREATE_NO_WINDOW | NativeConstants.CREATE_SUSPENDED | NativeConstants.EXTENDED_STARTUPINFO_PRESENT;
                if (!Advapi32Api.CreateProcessAsUserW(
                        hRestricted, image, cmdLine,
                        IntPtr.Zero, IntPtr.Zero,
                        bInheritHandles: true,
                        flags,
                        IntPtr.Zero,
                        Path.GetDirectoryName(image)!,
                        ref siEx,
                        out var pi))
                    throw new InvalidOperationException($"CreateProcessAsUserW failed (win32={Marshal.GetLastWin32Error()}).");

                hThread = pi.hThread;
                _processHandle = new SafeProcessHandle(pi.hProcess, ownsHandle: true);
                _session.Exited = false;

                // Close child pipe ends in parent immediately so pipe EOF behaves cleanly.
                Kernel32Api.CloseHandle(childStdinRead); childStdinRead = IntPtr.Zero;
                Kernel32Api.CloseHandle(childStdoutWrite); childStdoutWrite = IntPtr.Zero;

                if (!Kernel32Api.AssignProcessToJobObject(_job.DangerousGetHandle(), _processHandle.DangerousGetHandle()) ||
                    !Kernel32Api.GetProcessTimes(_processHandle.DangerousGetHandle(), out var creation, out _, out _, out _) ||
                    creation.ToInt64() <= 0)
                    throw new InvalidOperationException("Failed to attach job or read creation time for restricted worker.");

                if (affinityApplier != null)
                    affinityApplier(_processHandle.DangerousGetHandle());
                else if (preferredCpuSets is { Length: > 0 })
                    SelfSchedulerPolicy.ApplyCpuSetsToHandle(_processHandle.DangerousGetHandle(), preferredCpuSets);

                _identity = new(pi.dwProcessId, creation.ToInt64());
                childAssignedAndVerified = true;

                // Transfer ownership of parent pipe ends to managed streams.
                var reqHandle = new SafeFileHandle(parentStdinWrite, ownsHandle: true);
                parentStdinWrite = IntPtr.Zero;
                var repHandle = new SafeFileHandle(parentStdoutRead, ownsHandle: true);
                parentStdoutRead = IntPtr.Zero;
                _channel = new PipeChannel(
                    new FileStream(reqHandle, FileAccess.Write, bufferSize: 256),
                    new BinaryReader(new FileStream(repHandle, FileAccess.Read, bufferSize: 4096)));

                if (Kernel32Api.ResumeThread(hThread) == uint.MaxValue)
                    throw new InvalidOperationException("ResumeThread failed.");

                if (_channel.Request(Hello, static r => r.ReadByte(), _cancellation) != Hello)
                    throw new InvalidDataException("Restricted worker handshake failed.");
            }
            finally
            {
                if (!childAssignedAndVerified && _processHandle is { IsInvalid: false, IsClosed: false })
                {
                    Kernel32Api.TerminateProcess(_processHandle.DangerousGetHandle(), 1);
                    uint wait = Kernel32Api.WaitForSingleObject(_processHandle.DangerousGetHandle(), 1000);
                    _session.Exited = _exited = wait == NativeConstants.WAIT_OBJECT_0;
                }
                if (hThread != IntPtr.Zero) Kernel32Api.CloseHandle(hThread);
                if (attrListInitialized) Kernel32Api.DeleteProcThreadAttributeList(attrList);
                if (attrList != IntPtr.Zero) Marshal.FreeHGlobal(attrList);
                if (hRestricted != IntPtr.Zero) Kernel32Api.CloseHandle(hRestricted);
                if (hSelf != IntPtr.Zero) Kernel32Api.CloseHandle(hSelf);
                if (childStdinRead != IntPtr.Zero) Kernel32Api.CloseHandle(childStdinRead);
                if (childStdoutWrite != IntPtr.Zero) Kernel32Api.CloseHandle(childStdoutWrite);
                if (parentStdinWrite != IntPtr.Zero) Kernel32Api.CloseHandle(parentStdinWrite);
                if (parentStdoutRead != IntPtr.Zero) Kernel32Api.CloseHandle(parentStdoutRead);
            }
        }

        public IReadOnlyList<NvmlGpuSnapshot> ReadAll()
        {
            if (Volatile.Read(ref _closed) != 0) return Array.Empty<NvmlGpuSnapshot>();
            try
            {
                var rows = _channel!.Request(Read, ReadReply, _cancellation);
                if (rows != null)
                {
                    _session.Replies++;
                    _session.SensorCount = rows.Length;
                    if (_session._measure)
                    {
                        IntPtr handle = _process?.Handle ?? (_processHandle is { IsInvalid: false, IsClosed: false }
                            ? _processHandle.DangerousGetHandle()
                            : IntPtr.Zero);
                        if (handle != IntPtr.Zero)
                        {
                            var m = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
                            if (Kernel32Api.K32GetProcessMemoryInfo(handle, ref m, m.cb))
                                _session.PeakWorkerPrivateWsMb = Math.Max(_session.PeakWorkerPrivateWsMb, Math.Round(m.PrivateWorkingSetSize / 1048576d, 2));
                        }
                    }
                    return rows;
                }
                _session.Mode = "driver-unavailable";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!_cancellation.IsCancellationRequested) _session.Mode = "worker-failed";
            }
            Dispose();
            return Array.Empty<NvmlGpuSnapshot>();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            bool hadPendingRead = _channel?.HasPendingRead ?? false;
            _channel?.CloseRequests();
            try
            {
                if (!hadPendingRead)
                {
                    if (_process != null) _process.WaitForExit(350);
                    else if (_processHandle is { IsInvalid: false, IsClosed: false })
                        Kernel32Api.WaitForSingleObject(_processHandle.DangerousGetHandle(), 350);
                }
            }
            finally
            {
                _job.Dispose();
                _channel?.CancelPendingRead();
                if (_process != null)
                {
                    _session.Exited = _exited = _process.WaitForExit(1000);
                    _process.Dispose();
                }
                else if (_processHandle != null)
                {
                    uint wait = _processHandle.IsInvalid || _processHandle.IsClosed
                        ? NativeConstants.WAIT_OBJECT_0
                        : Kernel32Api.WaitForSingleObject(_processHandle.DangerousGetHandle(), 1000);
                    _session.Exited = _exited = wait == NativeConstants.WAIT_OBJECT_0;
                    _processHandle.Dispose();
                }
                _channel?.Dispose(waitTimeoutMs: 1000);
            }
        }
    }
}
