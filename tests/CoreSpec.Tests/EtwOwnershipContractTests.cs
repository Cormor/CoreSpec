using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public unsafe class EtwOwnershipContractTests
{
    private sealed class FakeEtwSessionOps : IEtwSessionOps
    {
        public readonly List<(string Op, ulong Handle, string? Name, uint Code)> Calls = new();
        public Queue<uint> StartResults { get; } = new();
        public uint NextSessionHandle { get; set; } = 0x1001;
        public uint QueryStatus { get; set; } = EtwApi.ERROR_SUCCESS;
        public uint QueryNeededSizeOnMoreData { get; set; }
        public bool ReturnedMoreDataOnce { get; private set; }
        public Action<IntPtr, int, string?>? FillQueryBuffer { get; set; }
        public uint StopByNameStatus { get; set; } = EtwApi.ERROR_SUCCESS;
        public ulong OpenTraceHandle { get; set; } = 0x2002;
        public int StopByNameCount { get; private set; }

        public uint StartTrace(out ulong handle, string sessionName, IntPtr props)
        {
            Calls.Add(("StartTrace", 0, sessionName, 0));
            uint st = StartResults.Count > 0 ? StartResults.Dequeue() : EtwApi.ERROR_SUCCESS;
            handle = st == EtwApi.ERROR_SUCCESS ? NextSessionHandle++ : 0;
            return st;
        }

        public uint ControlTrace(ulong handle, string? sessionName, IntPtr props, uint controlCode)
        {
            Calls.Add(("ControlTrace", handle, sessionName, controlCode));
            if (controlCode == EtwApi.EVENT_TRACE_CONTROL_QUERY)
            {
                var p = (EVENT_TRACE_PROPERTIES*)props;
                int bufSize = (int)p->Wnode.BufferSize;
                if (QueryStatus == EtwApi.ERROR_MORE_DATA && !ReturnedMoreDataOnce)
                {
                    ReturnedMoreDataOnce = true;
                    p->Wnode.BufferSize = QueryNeededSizeOnMoreData;
                    return EtwApi.ERROR_MORE_DATA;
                }
                if (QueryStatus != EtwApi.ERROR_SUCCESS && QueryStatus != EtwApi.ERROR_MORE_DATA)
                    return QueryStatus;
                FillQueryBuffer?.Invoke(props, bufSize, sessionName);
                return EtwApi.ERROR_SUCCESS;
            }
            if (controlCode == EtwApi.EVENT_TRACE_CONTROL_STOP && handle == 0 && !string.IsNullOrEmpty(sessionName))
            {
                StopByNameCount++;
                return StopByNameStatus;
            }
            return EtwApi.ERROR_SUCCESS;
        }

        public uint EnableTrace(ulong handle, ref Guid providerId, uint controlCode, byte level, ulong matchAnyKeyword)
        {
            Calls.Add(("EnableTrace", handle, null, controlCode));
            return EtwApi.ERROR_SUCCESS;
        }

        public ulong OpenTrace(ref EVENT_TRACE_LOGFILEW logfile)
        {
            Calls.Add(("OpenTrace", 0, null, 0));
            return OpenTraceHandle;
        }

        public uint CloseTrace(ulong traceHandle)
        {
            Calls.Add(("CloseTrace", traceHandle, null, 0));
            return EtwApi.ERROR_SUCCESS;
        }

        public int GetLastWin32Error() => 0;
    }

    [Fact]
    public void OnlyNameConflictRetries_OnDemandWithBoundedBackoff()
    {
        var gate = new EtwStartGate();
        long now = (long)int.MaxValue + 12345;
        Assert.False(gate.Allows("elevation_required", now));
        Assert.False(gate.Allows("error", now));
        Assert.True(gate.Allows("paused_tier0", now));
        foreach (var delay in new[] { 5000, 15000, 60000, 60000 })
        {
            gate.RecordStart(183, now);
            Assert.False(gate.Allows("error", now));
            Assert.False(gate.Allows("error", now + delay - 1));
            now += delay;
            Assert.True(gate.Allows("error", now));
        }
        gate.RecordStart(0, now);
        Assert.False(gate.Allows("active", now + 90000));
        Assert.False(gate.Allows("error", now + 90000)); // later provider failure
        gate.RecordStart(183, now);
        Assert.True(gate.Allows("error", now + 5000)); // success reset the sequence
        gate.RecordStart(5, now);
        Assert.False(gate.Allows("elevation_required", now + 90000));
        gate.RecordStart(183, now);
        gate.RecordStart(87, now + 5000);
        Assert.False(gate.Allows("error", now + 90000));
    }

    [Fact]
    public void DisposedCollectorRejectsConcurrentStarts()
    {
        var collector = new EtwNetworkTraceCollector();
        collector.Dispose();
        Parallel.For(0, 32, _ => Assert.False(collector.Start()));
    }

    [Fact]
    public void ReclaimsOwnedSessionByGuid_AndStartsSuccessfully()
    {
        var ops = new FakeEtwSessionOps();
        ops.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        ops.StartResults.Enqueue(EtwApi.ERROR_SUCCESS);
        ops.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = EtwNetworkTraceCollector.SessionGuid;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | EtwApi.EVENT_TRACE_USE_PAGED_MEMORY;
            p->LogFileNameOffset = 0;
        };

        using var collector = new EtwNetworkTraceCollector(
            "CoreSpec_NetTrace_v1_S-1-5-21-TEST",
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => false,
            cleanupLegacySession: false,
            hasOtherLiveAnyInstance: null,
            ops: ops,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.True(collector.Start());
        Assert.True(collector.IsActive);
        Assert.Equal("active", collector.Status);
        Assert.Equal(1, ops.StopByNameCount);
    }

    [Fact]
    public void ReclaimsLegacyMultiCoreSession_WithAutoRaisedBuffersAndPagedMemory()
    {
        var ops = new FakeEtwSessionOps();
        ops.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        ops.StartResults.Enqueue(EtwApi.ERROR_SUCCESS);
        ops.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = Guid.NewGuid(); // Legacy v2.7.2 had random kernel-assigned GUID
            p->Wnode.ClientContext = 1;
            p->BufferSize = 64;
            p->MinimumBuffers = 32; // Multi-core kernel auto-raised above 4
            p->MaximumBuffers = 54; // Auto-raised above 32
            p->FlushTimer = 1;
            p->EnableFlags = 0;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | EtwApi.EVENT_TRACE_USE_PAGED_MEMORY;
            p->LogFileNameOffset = 0;
        };

        using var collector = new EtwNetworkTraceCollector(
            EtwNetworkTraceCollector.DefaultSessionName,
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => false,
            cleanupLegacySession: false,
            hasOtherLiveAnyInstance: null,
            ops: ops,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.True(collector.Start());
        Assert.Equal(1, ops.StopByNameCount);
    }

    [Fact]
    public void RefusesToStopForeignSession_WithLogFileOrWrongModeOrWrongParams()
    {
        // Case 1: Foreign session with log file path
        var opsFile = new FakeEtwSessionOps();
        opsFile.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        opsFile.FillQueryBuffer = (ptr, total, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            int structSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
            p->Wnode.Guid = Guid.NewGuid();
            p->Wnode.ClientContext = 1;
            p->BufferSize = 64;
            p->MinimumBuffers = 4;
            p->MaximumBuffers = 32;
            p->FlushTimer = 1;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE;
            p->LogFileNameOffset = (uint)(structSize + 256);
            string fakePath = @"C:\temp\foreign.etl";
            char* dst = (char*)((byte*)ptr + p->LogFileNameOffset);
            for (int i = 0; i < fakePath.Length; i++) dst[i] = fakePath[i];
            dst[fakePath.Length] = '\0';
        };

        using var c1 = new EtwNetworkTraceCollector(
            "CoreSpec_NetTrace_v1_S-1-5-21-TEST",
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => false,
            cleanupLegacySession: false,
            hasOtherLiveAnyInstance: null,
            ops: opsFile,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.False(c1.Start());
        Assert.Equal("error", c1.Status);
        Assert.Equal(0, opsFile.StopByNameCount);

        // Case 2: Foreign session with FILE_MODE_SEQUENTIAL even if GUID somehow differed
        var opsMode = new FakeEtwSessionOps();
        opsMode.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        opsMode.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = EtwNetworkTraceCollector.SessionGuid;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | EtwApi.EVENT_TRACE_FILE_MODE_SEQUENTIAL;
        };

        using var c2 = new EtwNetworkTraceCollector(
            "CoreSpec_NetTrace_v1_S-1-5-21-TEST",
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => false,
            cleanupLegacySession: false,
            hasOtherLiveAnyInstance: null,
            ops: opsMode,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.False(c2.Start());
        Assert.Equal(0, opsMode.StopByNameCount);
    }

    [Fact]
    public void RefusesToReclaim_WhenAnotherLiveSameUserCoreSpecExists()
    {
        var ops = new FakeEtwSessionOps();
        ops.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        ops.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = EtwNetworkTraceCollector.SessionGuid;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE;
        };

        using var collector = new EtwNetworkTraceCollector(
            "CoreSpec_NetTrace_v1_S-1-5-21-TEST",
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => true,
            cleanupLegacySession: false,
            hasOtherLiveAnyInstance: null,
            ops: ops,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.False(collector.Start());
        Assert.Equal(0, ops.StopByNameCount);
        Assert.DoesNotContain(ops.Calls, c => c.Op == "ControlTrace" && c.Code == EtwApi.EVENT_TRACE_CONTROL_QUERY);
    }

    [Fact]
    public void QueryHandlesErrorMoreData_ExpandsOnceWithinCap_AndRejectsOutOfBoundsOffsets()
    {
        // Expand once within 64 KiB cap
        var ops = new FakeEtwSessionOps
        {
            QueryStatus = EtwApi.ERROR_MORE_DATA,
            QueryNeededSizeOnMoreData = 8192
        };
        ops.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = EtwNetworkTraceCollector.SessionGuid;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE;
        };

        Assert.True(EtwNetworkTraceCollector.TryCleanupOrphanSession("CoreSpec_NetTrace_v1_S-1-5-21-X", false, ops));
        Assert.True(ops.ReturnedMoreDataOnce);
        Assert.Equal(1, ops.StopByNameCount);

        // Over-cap ERROR_MORE_DATA -> Fail-Closed
        var opsHuge = new FakeEtwSessionOps
        {
            QueryStatus = EtwApi.ERROR_MORE_DATA,
            QueryNeededSizeOnMoreData = 1024 * 1024
        };
        Assert.False(EtwNetworkTraceCollector.TryCleanupOrphanSession("CoreSpec_NetTrace_v1_S-1-5-21-X", false, opsHuge));
        Assert.Equal(0, opsHuge.StopByNameCount);

        // Out-of-bounds LogFileNameOffset -> Fail-Closed
        var opsOob = new FakeEtwSessionOps();
        opsOob.FillQueryBuffer = (ptr, total, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = EtwNetworkTraceCollector.SessionGuid;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE;
            p->LogFileNameOffset = (uint)total + 16;
        };
        Assert.False(EtwNetworkTraceCollector.TryCleanupOrphanSession("CoreSpec_NetTrace_v1_S-1-5-21-X", false, opsOob));
        Assert.Equal(0, opsOob.StopByNameCount);
    }

    [Fact]
    public void LegacySessionCleanupRunsOnceOnlyWhenNoOtherCoreSpecExists()
    {
        var ops = new FakeEtwSessionOps();
        ops.StartResults.Enqueue(EtwApi.ERROR_SUCCESS);
        ops.FillQueryBuffer = (ptr, _, name) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.ClientContext = 1;
            p->BufferSize = 64;
            p->MinimumBuffers = 16;
            p->MaximumBuffers = 36;
            p->FlushTimer = 1;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | EtwApi.EVENT_TRACE_USE_PAGED_MEMORY;
        };

        using var collector = new EtwNetworkTraceCollector(
            "CoreSpec_NetTrace_v1_S-1-5-21-TEST",
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => false,
            cleanupLegacySession: true,
            hasOtherLiveAnyInstance: () => false,
            ops: ops,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.True(collector.Start());
        Assert.Equal(1, ops.StopByNameCount);
        Assert.Contains(ops.Calls, c => c.Op == "ControlTrace" && c.Name == EtwNetworkTraceCollector.DefaultSessionName && c.Code == EtwApi.EVENT_TRACE_CONTROL_STOP);

        // When another instance exists, legacy cleanup must NOT touch DefaultSessionName
        var opsOther = new FakeEtwSessionOps();
        opsOther.StartResults.Enqueue(EtwApi.ERROR_SUCCESS);
        using var collector2 = new EtwNetworkTraceCollector(
            "CoreSpec_NetTrace_v1_S-1-5-21-TEST",
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => false,
            cleanupLegacySession: true,
            hasOtherLiveAnyInstance: () => true,
            ops: opsOther,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.True(collector2.Start());
        Assert.Equal(0, opsOther.StopByNameCount);
    }

    [Fact]
    public void SecondConflictAfterReclaim_FallsBackToBackoffWithoutLooping()
    {
        var ops = new FakeEtwSessionOps();
        ops.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        ops.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        ops.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = EtwNetworkTraceCollector.SessionGuid;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE;
        };

        using var collector = new EtwNetworkTraceCollector(
            "CoreSpec_NetTrace_v1_S-1-5-21-TEST",
            allowOrphanReclaim: true,
            hasOtherLiveSameUserInstance: () => false,
            cleanupLegacySession: false,
            hasOtherLiveAnyInstance: null,
            ops: ops,
            isElevatedOverride: true,
            startConsumerThread: false);

        Assert.False(collector.Start());
        Assert.Equal("error", collector.Status);
        Assert.Equal(1, ops.StopByNameCount);
        Assert.Equal(2, ops.Calls.Count(c => c.Op == "StartTrace"));
    }

    [Fact]
    public void ProcStartCollector_VerifiesOwnershipBeforeStopping()
    {
        // Owned session -> stops once and succeeds
        var opsOwned = new FakeEtwSessionOps();
        opsOwned.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        opsOwned.StartResults.Enqueue(EtwApi.ERROR_SUCCESS);
        opsOwned.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = EtwProcessStartCollector.SessionGuid;
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | EtwApi.EVENT_TRACE_SYSTEM_LOGGER_MODE | EtwApi.EVENT_TRACE_USE_MS_FLUSH_TIMER;
            p->EnableFlags = 0x1;
            p->BufferSize = 16;
            p->FlushTimer = 100;
            p->Wnode.ClientContext = 1;
        };

        using var p1 = new EtwProcessStartCollector("CoreSpec_GovProcStart_v1_TEST", opsOwned, startConsumerThread: false);
        Assert.True(p1.Start());
        Assert.Equal(1, opsOwned.StopByNameCount);

        // Foreign session -> refuses to stop
        var opsForeign = new FakeEtwSessionOps();
        opsForeign.StartResults.Enqueue(EtwApi.ERROR_ALREADY_EXISTS);
        opsForeign.FillQueryBuffer = (ptr, _, _) =>
        {
            var p = (EVENT_TRACE_PROPERTIES*)ptr;
            p->Wnode.Guid = Guid.NewGuid();
            p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | EtwApi.EVENT_TRACE_FILE_MODE_CIRCULAR;
            p->BufferSize = 128;
        };

        using var p2 = new EtwProcessStartCollector("CoreSpec_GovProcStart_v1_TEST", opsForeign, startConsumerThread: false);
        Assert.False(p2.Start());
        Assert.Equal(0, opsForeign.StopByNameCount);
    }

    [Fact]
    public void ComputeSessionGuid_IsolatesPerSessionNameAndSupportsOwnershipMatch()
    {
        Assert.Equal(EtwNetworkTraceCollector.SessionGuid, EtwNetworkTraceCollector.ComputeSessionGuid(EtwNetworkTraceCollector.DefaultSessionName));
        Assert.Equal(EtwProcessStartCollector.SessionGuid, EtwProcessStartCollector.ComputeSessionGuid(EtwProcessStartCollector.DefaultSessionName));

        Guid netA = EtwNetworkTraceCollector.ComputeSessionGuid("CoreSpec_NetTrace_v1_S-1-5-21-1001");
        Guid netB = EtwNetworkTraceCollector.ComputeSessionGuid("CoreSpec_NetTrace_v1_S-1-5-21-1002");
        Assert.NotEqual(Guid.Empty, netA);
        Assert.NotEqual(EtwNetworkTraceCollector.SessionGuid, netA);
        Assert.NotEqual(netA, netB);
        Assert.Equal(netA, EtwNetworkTraceCollector.ComputeSessionGuid("corespec_nettrace_v1_s-1-5-21-1001"));

        Guid procA = EtwProcessStartCollector.ComputeSessionGuid("CoreSpec_GovProcStart_v1_S-1-5-21-1001");
        Guid procB = EtwProcessStartCollector.ComputeSessionGuid("CoreSpec_GovProcStart_v1_S-1-5-21-1002");
        Assert.NotEqual(Guid.Empty, procA);
        Assert.NotEqual(EtwProcessStartCollector.SessionGuid, procA);
        Assert.NotEqual(procA, procB);
        Assert.NotEqual(netA, procA);

        var netProps = new EVENT_TRACE_PROPERTIES
        {
            LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE
        };
        netProps.Wnode.Guid = netA;
        Assert.True(EtwNetworkTraceCollector.IsOwnedNetworkSession(in netProps, null, allowLegacySignature: false, "CoreSpec_NetTrace_v1_S-1-5-21-1001"));
        Assert.False(EtwNetworkTraceCollector.IsOwnedNetworkSession(in netProps, null, allowLegacySignature: false, "CoreSpec_NetTrace_v1_S-1-5-21-1002"));

        var procProps = new EVENT_TRACE_PROPERTIES
        {
            LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | EtwApi.EVENT_TRACE_SYSTEM_LOGGER_MODE
        };
        procProps.Wnode.Guid = procA;
        Assert.True(EtwProcessStartCollector.IsOwnedProcStartSession(in procProps, null, "CoreSpec_GovProcStart_v1_S-1-5-21-1001"));
        Assert.False(EtwProcessStartCollector.IsOwnedProcStartSession(in procProps, null, "CoreSpec_GovProcStart_v1_S-1-5-21-1002"));
    }
}
