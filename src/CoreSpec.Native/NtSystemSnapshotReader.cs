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
    bool IsSuspended);

public readonly record struct SystemPerformanceFastSample(
    uint AvailablePages,
    uint CommittedPages,
    uint CommitLimit,
    uint PeakCommitment,
    uint PagedPoolPages,
    uint NonPagedPoolPages);

/// <summary>
/// Reusable unmanaged-buffer reader for NtQuerySystemInformation(SystemProcessInformation = 5)
/// and SystemProcessorPerformanceInformation = 8.
/// Follows exact Windows x64 SYSTEM_PROCESS_INFORMATION offsets with strict bounds validation.
/// </summary>
public sealed unsafe class NtSystemSnapshotReader : IDisposable
{
    private const uint InitialProcBufSize = 2 * 1024 * 1024; // 2 MB covers ~600+ processes in 1 call
    private const uint MaxProcBufSize = 64 * 1024 * 1024;    // 64 MB safety cap
    private const int ProcessHeaderSize = 0x100;             // 256 bytes on x64
    private const int ThreadStructSize = 0x50;               // 80 bytes on x64

    private IntPtr _procBuf;
    private uint _procBufSize;
    private IntPtr _cpuBuf;
    private uint _cpuBufSize;
    private bool _disposed;

    public NtSystemSnapshotReader()
    {
        _procBufSize = InitialProcBufSize;
        _procBuf = Marshal.AllocHGlobal((int)_procBufSize);
    }

    public int ReadProcessorPerformance(Span<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION> destination)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NtSystemSnapshotReader));
        if (destination.Length == 0) return 0;

        int structSize = sizeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION);
        if (structSize != 48)
            throw new InvalidOperationException($"Unexpected SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION size: {structSize}");

        uint neededBytes = (uint)(destination.Length * structSize);
        if (_cpuBuf == IntPtr.Zero || _cpuBufSize < neededBytes)
        {
            if (_cpuBuf != IntPtr.Zero) Marshal.FreeHGlobal(_cpuBuf);
            _cpuBuf = Marshal.AllocHGlobal((int)neededBytes);
            _cpuBufSize = neededBytes;
        }

        int status = NtApi.NtQuerySystemInformation(
            NativeConstants.SystemProcessorPerformanceInformation,
            _cpuBuf,
            neededBytes,
            out uint retLen);

        if (status != NativeConstants.STATUS_SUCCESS)
            return 0;

        int count = Math.Min(destination.Length, (int)(retLen / (uint)structSize));
        var src = new ReadOnlySpan<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>((void*)_cpuBuf, count);
        src.CopyTo(destination);
        return count;
    }

    public int ReadAllProcesses(List<RawProcessRecord> output)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NtSystemSnapshotReader));
        output.Clear();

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

        if (returnedLength < ProcessHeaderSize)
            return 0;

        byte* basePtr = (byte*)_procBuf;
        long totalLen = returnedLength;
        long offset = 0;
        int safetyEntries = 0;

        while (offset >= 0 && offset + ProcessHeaderSize <= totalLen && safetyEntries < 65536)
        {
            safetyEntries++;
            byte* entry = basePtr + offset;

            uint nextEntryOffset = *(uint*)(entry + 0x00);
            uint numberOfThreads = *(uint*)(entry + 0x04);

            // Strict bounds check before reading threads (using long to prevent integer overflow)
            long threadsEnd = offset + ProcessHeaderSize + (long)numberOfThreads * ThreadStructSize;
            if (threadsEnd > totalLen)
                break;

            long workingSetPrivate = *(long*)(entry + 0x08);
            long createTime = *(long*)(entry + 0x20);
            long userTime = *(long*)(entry + 0x28);
            long kernelTime = *(long*)(entry + 0x30);

            ushort nameLenBytes = *(ushort*)(entry + 0x38);
            IntPtr nameBufPtr = *(IntPtr*)(entry + 0x40);
            int basePriority = *(int*)(entry + 0x48);
            uint pid = unchecked((uint)(*(nuint*)(entry + 0x50)));
            uint parentPid = unchecked((uint)(*(nuint*)(entry + 0x58)));
            uint handleCount = *(uint*)(entry + 0x60);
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
                imageName = Marshal.PtrToStringUni(nameBufPtr, charCount) ?? $"PID {pid}";
            }
            else
            {
                imageName = pid == 4 ? "System" : $"PID {pid}";
            }

            // Suspended check:
            // - Never true for 0-thread pseudo-processes (Idle, Registry, Memory Compression) or PID 0/4.
            // - Every thread must be in Waiting state (ThreadState == 5).
            // - Normal NtSuspendProcess moves all user/alertable threads to WaitReason 5 (Suspended) or 12 (WrSuspended);
            //   threads blocked in uninterruptible synchronous kernel I/O (e.g., ReadFile on pipe) remain in WaitReason 0 (Executive)
            //   while their process freeze count is incremented. Accept either 100% Suspended/WrSuspended, or >=50% Suspended/WrSuspended
            //   with remaining threads strictly blocked in WaitReason 0 (Executive).
            bool isSuspended = false;
            if (numberOfThreads > 0 && pid != 0 && pid != 4)
            {
                uint suspendedThreads = 0;
                uint executiveIoWaitThreads = 0;
                bool allEligible = true;
                byte* threadPtr = entry + ProcessHeaderSize;
                for (uint t = 0; t < numberOfThreads; t++)
                {
                    uint threadState = *(uint*)(threadPtr + 0x44);
                    uint waitReason = *(uint*)(threadPtr + 0x48);
                    if (threadState != 5)
                    {
                        allEligible = false;
                        break;
                    }
                    if (waitReason == 5 || waitReason == 12)
                    {
                        suspendedThreads++;
                    }
                    else if (waitReason == 0)
                    {
                        executiveIoWaitThreads++;
                    }
                    else
                    {
                        allEligible = false;
                        break;
                    }
                    threadPtr += ThreadStructSize;
                }

                isSuspended = allEligible &&
                    suspendedThreads > 0 &&
                    (executiveIoWaitThreads == 0 || suspendedThreads * 2 >= numberOfThreads);
            }

            // Clamp negative counters defensively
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
                IsSuspended: isSuspended));

            if (nextEntryOffset == 0)
                break;

            long nextOffset = offset + nextEntryOffset;
            if (nextOffset <= offset || nextOffset + ProcessHeaderSize > totalLen)
                break;

            offset = nextOffset;
        }

        return output.Count;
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
        if (_disposed) return;
        _disposed = true;
        if (_procBuf != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_procBuf);
            _procBuf = IntPtr.Zero;
        }
        if (_cpuBuf != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_cpuBuf);
            _cpuBuf = IntPtr.Zero;
        }
    }
}
