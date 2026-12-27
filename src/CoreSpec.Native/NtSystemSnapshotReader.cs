using System.Runtime.InteropServices;

namespace CoreSpec.Native;

public readonly record struct RawProcessRecord(
    uint Pid,
    uint ParentPid,
    string Name,
    long CreateTime,
    long UserTime,
    long KernelTime,
    long WorkingSetPrivateBytes,
    ulong WorkingSetBytes,
    ulong PagefileUsageBytes,
    ulong PrivateCommitBytes,
    long ReadTransferBytes,
    long WriteTransferBytes,
    uint HandleCount,
    uint ThreadCount,
    int BasePriority,
    bool IsSuspended,
    uint SessionId = 0);

public readonly record struct SystemPerformanceFastSample(
    uint AvailablePages,
    uint CommittedPages,
    uint CommitLimit,
    uint PeakCommitment,
    uint PagedPoolPages,
    uint NonPagedPoolPages);

/// <summary>
/// Reuses the process list buffer (class 5). CPU samples (class 8) use caller-owned spans.
/// Follows exact Windows x64 SYSTEM_PROCESS_INFORMATION offsets with strict bounds validation.
/// </summary>
public sealed unsafe class NtSystemSnapshotReader : IDisposable
{
    private const uint InitialProcBufSize = 2 * 1024 * 1024; // 2 MB covers ~600+ processes in 1 call
    private const uint MaxProcBufSize = 64 * 1024 * 1024;    // 64 MB safety cap
    private const int ProcessHeaderSize = 0x100;             // 256 bytes on x64
    private const int ThreadStructSize = 0x50;               // 80 bytes on x64

    private readonly object _procBufLock = new();
    private IntPtr _procBuf;
    private uint _procBufSize;
    private int _lowWaterReads;
    private const int ShrinkAfterLowWaterReads = 10;
    private readonly Dictionary<(uint Pid, long CreateTime), string> _nameCache = new();
    private readonly HashSet<(uint Pid, long CreateTime)> _aliveNameKeysScratch = new();
    private readonly List<(uint Pid, long CreateTime)> _pruneNameKeysScratch = new();
    private volatile bool _disposed;

    public NtSystemSnapshotReader()
    {
    }

    public bool HasProcessBuffer
    {
        get { lock (_procBufLock) return _procBuf != IntPtr.Zero; }
    }

    public uint ProcessBufferSizeBytes
    {
        get { lock (_procBufLock) return _procBufSize; }
    }

    public void ReleaseProcessBuffer()
    {
        lock (_procBufLock)
        {
            if (_procBuf != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_procBuf);
                _procBuf = IntPtr.Zero;
            }
            _procBufSize = 0;
            _lowWaterReads = 0;
            _nameCache.Clear();
            _nameCache.TrimExcess();
            _aliveNameKeysScratch.Clear();
            _aliveNameKeysScratch.TrimExcess();
            _pruneNameKeysScratch.Clear();
            _pruneNameKeysScratch.TrimExcess();
        }
    }

    // The original overload accepts oversized caller storage. Engine callers
    // already own a verified startup plan and do not need another enumeration.
    private ProcessorGroupPlan? _compatibilityGroups;
    private volatile bool _processorQueryUnavailable;
    private static readonly ProcessorQuery QueryCounters = QueryNativeCounters;

    internal delegate int ProcessorQuery(int informationClass, ushort? group, uint groupBytes,
        IntPtr output, uint outputBytes, out uint returnedBytes);

    public int ReadProcessorPerformance(Span<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION> destination)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NtSystemSnapshotReader));
        if (destination.IsEmpty) return 0;
        var plan = LazyInitializer.EnsureInitialized(ref _compatibilityGroups, ProcessorGroupPlan.Detect);
        return destination.Length < plan.LogicalProcessorCount ? 0 :
            ReadProcessorPerformance(destination[..plan.LogicalProcessorCount], plan);
    }

    public int ReadProcessorPerformance(Span<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION> destination,
        ProcessorGroupPlan plan) => ReadProcessorPerformance(destination, plan, QueryCounters);

    internal int ReadProcessorPerformance(Span<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION> destination,
        ProcessorGroupPlan plan, ProcessorQuery query)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NtSystemSnapshotReader));
        if (_processorQueryUnavailable || plan.GroupCount == 0 || destination.Length != plan.LogicalProcessorCount)
            return 0;
        const int stride = 48;
        if (sizeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION) != stride)
            throw new InvalidOperationException("Unexpected processor performance record size.");

        // Pin only for the synchronous query. A failed read invalidates the
        // entire sample, including any already-filled prefix of this scratch span.
        bool multi = plan.GroupCount > 1;
        try
        {
            foreach (var segment in plan.Segments)
            {
                var slice = destination.Slice(segment.Offset, segment.Count);
                uint bytes = (uint)(slice.Length * stride);
                fixed (SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION* output = slice)
                {
                    int status = query(NativeConstants.SystemProcessorPerformanceInformation,
                        multi ? segment.Group : null, multi ? sizeof(ushort) : 0u,
                        (IntPtr)output, bytes, out uint returned);
                    if (status != NativeConstants.STATUS_SUCCESS || returned != bytes) return 0;
                }
            }
            return destination.Length;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            _processorQueryUnavailable = true;
            return 0;
        }
    }

    private static int QueryNativeCounters(int informationClass, ushort? group, uint groupBytes,
        IntPtr output, uint outputBytes, out uint returnedBytes)
    {
        if (group is ushort number)
            return NtApi.QueryProcessorGroup(informationClass, ref number, groupBytes, output, outputBytes, out returnedBytes);
        return NtApi.NtQuerySystemInformation(informationClass, output, outputBytes, out returnedBytes);
    }

    public int ReadAllProcesses(List<RawProcessRecord> output) =>
        ReadAllProcesses(output, reuseNameCache: true);

    public int ReadAllProcesses(List<RawProcessRecord> output, bool reuseNameCache) =>
        ReadAllProcesses(output, reuseNameCache, out _);

    public int ReadAllProcesses(List<RawProcessRecord> output, out bool isComplete)
    {
        isComplete = false;
        try { return ReadAllProcesses(output, true, out isComplete); }
        catch (InvalidOperationException ex) when (ex is not ObjectDisposedException)
        {
            // Existing overloads still throw on failed native queries. A consumer of
            // this overload must distinguish query failure from a verified empty set.
            output.Clear();
            return 0;
        }
    }

    private int ReadAllProcesses(List<RawProcessRecord> output, bool reuseNameCache, out bool isComplete)
    {
        isComplete = false;
        if (_disposed) throw new ObjectDisposedException(nameof(NtSystemSnapshotReader));
        output.Clear();

        lock (_procBufLock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(NtSystemSnapshotReader));

            if (_procBuf == IntPtr.Zero)
            {
                IntPtr allocated = Marshal.AllocHGlobal((int)InitialProcBufSize);
                _procBuf = allocated;
                _procBufSize = InitialProcBufSize;
            }

            uint returnedLength = 0;
            int status = NativeConstants.STATUS_INFO_LENGTH_MISMATCH;

            for (int attempt = 0; attempt < 8; attempt++)
            {
                status = NtApi.NtQuerySystemInformation(
                    NativeConstants.SystemProcessInformation,
                    _procBuf,
                    _procBufSize,
                    out returnedLength);

                if (status == NativeConstants.STATUS_SUCCESS)
                    break;

                if (status == NativeConstants.STATUS_INFO_LENGTH_MISMATCH)
                {
                    ulong grown = Math.Max((ulong)returnedLength + 256 * 1024, (ulong)(_procBufSize * 1.5));
                    if (grown > MaxProcBufSize)
                        throw new InvalidOperationException($"SystemProcessInformation buffer exceeded safety cap ({MaxProcBufSize} bytes).");

                    uint nextSize = (uint)grown;
                    IntPtr newBuf = Marshal.ReAllocHGlobal(_procBuf, (IntPtr)nextSize);
                    _procBuf = newBuf;
                    _procBufSize = nextSize;
                    continue;
                }

                throw new InvalidOperationException($"NtQuerySystemInformation(SystemProcessInformation) failed with NTSTATUS 0x{status:X8}.");
            }

            if (status != NativeConstants.STATUS_SUCCESS)
                throw new InvalidOperationException($"NtQuerySystemInformation(SystemProcessInformation) exhausted retries: 0x{status:X8}.");

            if (returnedLength < ProcessHeaderSize || returnedLength > _procBufSize)
                return 0;

            byte* basePtr = (byte*)_procBuf;
            long totalLen = returnedLength;
            long offset = 0;
            int safetyEntries = 0;
            bool terminalEntry = false;

            while (offset >= 0 && offset + ProcessHeaderSize <= totalLen && safetyEntries < 65536)
            {
                safetyEntries++;
                byte* entry = basePtr + offset;

                uint nextEntryOffset = *(uint*)(entry + 0x00);
                uint numberOfThreads = *(uint*)(entry + 0x04);

                // Strict bounds check before reading threads (using long to prevent integer overflow)
                long threadsEnd = offset + ProcessHeaderSize + (long)numberOfThreads * ThreadStructSize;
                if (threadsEnd > totalLen || (nextEntryOffset != 0 && offset + nextEntryOffset < threadsEnd))
                    break;

                long workingSetPrivate = *(long*)(entry + 0x08);
                long createTime = *(long*)(entry + 0x20);
                long userTime = *(long*)(entry + 0x28);
                long kernelTime = *(long*)(entry + 0x30);

                ushort nameLenBytes = *(ushort*)(entry + 0x38);
                IntPtr nameBufPtr = *(IntPtr*)(entry + 0x40);
                if (nameLenBytes > 0 && ((nameLenBytes & 1) != 0 || nameLenBytes > totalLen ||
                    (byte*)nameBufPtr < basePtr || (byte*)nameBufPtr > basePtr + totalLen - nameLenBytes))
                    break;
                int basePriority = *(int*)(entry + 0x48);
                uint pid = unchecked((uint)(*(nuint*)(entry + 0x50)));
                uint parentPid = unchecked((uint)(*(nuint*)(entry + 0x58)));
                uint handleCount = *(uint*)(entry + 0x60);
                uint sessionId = *(uint*)(entry + 0x64);
                ulong workingSetSize = *(ulong*)(entry + 0x90);
                ulong pagefileUsage = *(ulong*)(entry + 0xB8);
                ulong privatePageCount = *(ulong*)(entry + 0xC8); // Exact bytes on Windows x64 (never multiply by 4096)
                long readTransfer = *(long*)(entry + 0xE8);
                long writeTransfer = *(long*)(entry + 0xF0);

                string imageName;
                if (pid == 0)
                {
                    imageName = "System Idle Process";
                }
                else if (nameBufPtr != IntPtr.Zero && nameLenBytes > 0)
                {
                    int charCount = Math.Min(nameLenBytes / 2, 512);
                    if (reuseNameCache && pid > 4 && createTime > 0)
                    {
                        var cacheKey = (pid, createTime);
                        if (_nameCache.TryGetValue(cacheKey, out string? cachedName) && cachedName.Length == charCount)
                        {
                            imageName = cachedName;
                        }
                        else
                        {
                            imageName = Marshal.PtrToStringUni(nameBufPtr, charCount) ?? $"PID {pid}";
                            _nameCache[cacheKey] = imageName;
                        }
                    }
                    else
                    {
                        imageName = Marshal.PtrToStringUni(nameBufPtr, charCount) ?? $"PID {pid}";
                    }
                }
                else
                {
                    imageName = pid == 4 ? "System" : $"PID {pid}";
                }

                // Clamp negative counters defensively
                bool isSuspended = EvaluateThreadsSuspended(entry, pid, numberOfThreads);
                if (workingSetPrivate < 0) workingSetPrivate = 0;
                if (readTransfer < 0) readTransfer = 0;
                if (writeTransfer < 0) writeTransfer = 0;

                output.Add(new RawProcessRecord(
                    Pid: pid,
                    ParentPid: parentPid,
                    Name: imageName,
                    CreateTime: createTime,
                    UserTime: userTime,
                    KernelTime: kernelTime,
                    WorkingSetPrivateBytes: workingSetPrivate,
                    WorkingSetBytes: workingSetSize,
                    PagefileUsageBytes: pagefileUsage,
                    PrivateCommitBytes: privatePageCount > 0 ? privatePageCount : pagefileUsage,
                    ReadTransferBytes: readTransfer,
                    WriteTransferBytes: writeTransfer,
                    HandleCount: handleCount,
                    ThreadCount: numberOfThreads,
                    BasePriority: basePriority,
                    IsSuspended: isSuspended,
                    SessionId: sessionId));

                if (nextEntryOffset == 0)
                {
                    terminalEntry = true;
                    break;
                }

                long nextOffset = offset + nextEntryOffset;
                if (nextOffset <= offset || nextOffset + ProcessHeaderSize > totalLen)
                    break;

                offset = nextOffset;
            }

            if (terminalEntry && reuseNameCache && _nameCache.Count > output.Count + 64)
            {
                PruneNameCacheLocked(output);
            }

            if (terminalEntry && _procBufSize > InitialProcBufSize * 2 && returnedLength < InitialProcBufSize)
            {
                if (++_lowWaterReads >= ShrinkAfterLowWaterReads)
                {
                    Marshal.FreeHGlobal(_procBuf);
                    _procBuf = IntPtr.Zero;
                    _procBufSize = 0;
                    _lowWaterReads = 0;
                    IntPtr shrunk = Marshal.AllocHGlobal((int)InitialProcBufSize);
                    _procBuf = shrunk;
                    _procBufSize = InitialProcBufSize;
                }
            }
            else
            {
                _lowWaterReads = 0;
            }

            isComplete = terminalEntry;
            return output.Count;
        }
    }

    private void PruneNameCacheLocked(List<RawProcessRecord> aliveRecords)
    {
        _aliveNameKeysScratch.Clear();
        for (int i = 0; i < aliveRecords.Count; i++)
        {
            var r = aliveRecords[i];
            if (r.Pid > 4 && r.CreateTime > 0)
                _aliveNameKeysScratch.Add((r.Pid, r.CreateTime));
        }

        _pruneNameKeysScratch.Clear();
        foreach (var k in _nameCache.Keys)
        {
            if (!_aliveNameKeysScratch.Contains(k))
                _pruneNameKeysScratch.Add(k);
        }

        for (int i = 0; i < _pruneNameKeysScratch.Count; i++)
        {
            _nameCache.Remove(_pruneNameKeysScratch[i]);
        }

        _aliveNameKeysScratch.Clear();
        _pruneNameKeysScratch.Clear();
    }

    internal static unsafe bool EvaluateThreadsSuspended(byte* entry, uint pid, uint numberOfThreads)
    {
        // - Never true for 0-thread pseudo-processes (Idle, Registry, Memory Compression) or PID 0/4.
        // - Every thread must be in Waiting state (ThreadState == 5).
        // - Normal NtSuspendProcess moves all user/alertable threads to WaitReason 5 (Suspended) or 12 (WrSuspended);
        //   threads blocked in uninterruptible synchronous kernel I/O (e.g., ReadFile on pipe) remain in WaitReason 0 (Executive)
        //   while their process freeze count is incremented. Accept either 100% Suspended/WrSuspended, or >=50% Suspended/WrSuspended
        //   with remaining threads strictly blocked in WaitReason 0 (Executive).
        if (numberOfThreads == 0 || pid == 0 || pid == 4)
            return false;

        uint suspendedThreads = 0;
        uint executiveIoWaitThreads = 0;
        byte* threadPtr = entry + ProcessHeaderSize;
        for (uint t = 0; t < numberOfThreads; t++)
        {
            uint threadState = *(uint*)(threadPtr + 0x44);
            uint waitReason = *(uint*)(threadPtr + 0x48);
            if (threadState != 5)
                return false;

            if (waitReason == 5 || waitReason == 12)
                suspendedThreads++;
            else if (waitReason == 0)
                executiveIoWaitThreads++;
            else
                return false;

            threadPtr += ThreadStructSize;
        }

        return suspendedThreads > 0 &&
               (executiveIoWaitThreads == 0 || suspendedThreads * 2 >= numberOfThreads);
    }

    /// <summary>
    /// Thread-safe, on-demand single-process kernel state probe using SystemProcessInformation.
    /// Returns true if OS process snapshot was successfully read; processFound indicates whether
    /// the target (pid, expectedCreateTime) is currently alive.
    /// </summary>
    public static bool TryReadSingleProcessState(
        uint pid,
        long expectedCreateTime,
        out bool isSuspended,
        out int basePriority,
        out long actualCreateTime,
        out bool processFound) =>
        TryReadSingleProcessState(pid, expectedCreateTime, out isSuspended, out basePriority,
            out actualCreateTime, out processFound, out _);

    public long? TryReadSelfPrivateWorkingSetBytes()
    {
        if (_disposed) return null;
        return TryReadSingleProcessState((uint)Environment.ProcessId, 0, out _, out _, out _,
            out bool found, out long bytes) && found && bytes >= 0 ? bytes : null;
    }

    private static bool TryReadSingleProcessState(uint pid, long expectedCreateTime,
        out bool isSuspended, out int basePriority, out long actualCreateTime,
        out bool processFound, out long privateWorkingSetBytes)
    {
        privateWorkingSetBytes = 0;
        isSuspended = false;
        basePriority = 8;
        actualCreateTime = 0;
        processFound = false;

        if (pid == 0)
            return true;

        uint bufSize = InitialProcBufSize;
        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            uint returnedLength = 0;
            int status = NativeConstants.STATUS_INFO_LENGTH_MISMATCH;

            for (int attempt = 0; attempt < 8; attempt++)
            {
                status = NtApi.NtQuerySystemInformation(
                    NativeConstants.SystemProcessInformation,
                    buf,
                    bufSize,
                    out returnedLength);

                if (status == NativeConstants.STATUS_SUCCESS)
                    break;

                if (status == NativeConstants.STATUS_INFO_LENGTH_MISMATCH)
                {
                    ulong grown = Math.Max((ulong)returnedLength + 256 * 1024, (ulong)(bufSize * 1.5));
                    if (grown > MaxProcBufSize)
                        return false;

                    uint nextSize = (uint)grown;
                    buf = Marshal.ReAllocHGlobal(buf, (IntPtr)nextSize);
                    bufSize = nextSize;
                    continue;
                }

                return false;
            }

            if (status != NativeConstants.STATUS_SUCCESS || returnedLength < ProcessHeaderSize || returnedLength > bufSize)
                return false;

            byte* basePtr = (byte*)buf;
            long totalLen = returnedLength;
            long offset = 0;
            int safetyEntries = 0;

            while (offset >= 0 && offset + ProcessHeaderSize <= totalLen && safetyEntries < 65536)
            {
                safetyEntries++;
                byte* entry = basePtr + offset;

                uint nextEntryOffset = *(uint*)(entry + 0x00);
                uint numberOfThreads = *(uint*)(entry + 0x04);
                long threadsEnd = offset + ProcessHeaderSize + (long)numberOfThreads * ThreadStructSize;
                if (threadsEnd > totalLen || (nextEntryOffset != 0 && offset + nextEntryOffset < threadsEnd))
                    return false;

                uint entryPid = unchecked((uint)(*(nuint*)(entry + 0x50)));
                if (entryPid == pid)
                {
                    long createTime = *(long*)(entry + 0x20);
                    if (expectedCreateTime <= 0 || createTime == expectedCreateTime)
                    {
                        actualCreateTime = createTime;
                        privateWorkingSetBytes = *(long*)(entry + 0x08);
                        basePriority = *(int*)(entry + 0x48);
                        isSuspended = EvaluateThreadsSuspended(entry, entryPid, numberOfThreads);
                        processFound = true;
                        return true;
                    }
                }

                if (nextEntryOffset == 0)
                    return true;

                long nextOffset = offset + nextEntryOffset;
                if (nextOffset <= offset || nextOffset + ProcessHeaderSize > totalLen)
                    break;

                offset = nextOffset;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (buf != IntPtr.Zero)
                Marshal.FreeHGlobal(buf);
        }
    }

    public bool TryReadSystemPerformance(out SystemPerformanceFastSample sample)
    {
        sample = default;
        if (_disposed) return false;

        byte* buf = stackalloc byte[512];
        int status = NtApi.NtQuerySystemInformation(
            NativeConstants.SystemPerformanceInformation,
            (IntPtr)buf,
            512,
            out uint retLen);
        if (status != NativeConstants.STATUS_SUCCESS || retLen < 0x78)
            return false;

        sample = new SystemPerformanceFastSample(
            AvailablePages: *(uint*)(buf + 0x2C),
            CommittedPages: *(uint*)(buf + 0x30),
            CommitLimit: *(uint*)(buf + 0x34),
            PeakCommitment: *(uint*)(buf + 0x38),
            PagedPoolPages: *(uint*)(buf + 0x70),
            NonPagedPoolPages: *(uint*)(buf + 0x74));
        return true;
    }

    public void Dispose()
    {
        lock (_procBufLock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_procBuf != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_procBuf);
                _procBuf = IntPtr.Zero;
            }
            _procBufSize = 0;
            _lowWaterReads = 0;
            _nameCache.Clear();
            _nameCache.TrimExcess();
            _aliveNameKeysScratch.Clear();
            _aliveNameKeysScratch.TrimExcess();
            _pruneNameKeysScratch.Clear();
            _pruneNameKeysScratch.TrimExcess();
        }
    }
}
