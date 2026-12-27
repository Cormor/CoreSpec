using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[Collection("Native control")]
public class TelemetryEngineTests
{
    [Fact]
    public void ProcessorSamples_UseOnlyTheProvidedStorage()
    {
        using var reader = new NtSystemSnapshotReader();
        Assert.Equal(0, reader.ReadProcessorPerformance(Array.Empty<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>()));
        // Exercise concurrent reads with different buffer lengths and sentinels on both sides.
        Parallel.For(0, 16, i =>
        {
            var buffer = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[1026 + i];
            buffer[0].IdleTime = buffer[^1].IdleTime = -1;
            int read = reader.ReadProcessorPerformance(buffer.AsSpan(1, buffer.Length - 2));
            Assert.InRange(read, 1, buffer.Length - 2);
            Assert.True(buffer[1].KernelTime >= buffer[1].IdleTime);
            Assert.Equal(-1, buffer[0].IdleTime);
            Assert.Equal(-1, buffer[^1].IdleTime);
        });
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            reader.ReadProcessorPerformance(Array.Empty<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>()));
    }

    [Fact]
    public unsafe void NativeStructSizes_MatchWindowsX64Abi()
    {
        Assert.Equal(48, sizeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION));
        Assert.Equal(24, sizeof(PDH_FMT_COUNTERVALUE_ITEM_DOUBLE));
        Assert.Equal(56, sizeof(ENUM_SERVICE_STATUS_PROCESS));
        Assert.Equal(1352, sizeof(MIB_IF_ROW2));
        Assert.Equal(80, sizeof(PROCESS_MEMORY_COUNTERS_EX));
        Assert.Equal(24, sizeof(MIB_TCPROW_OWNER_PID));
        Assert.Equal(56, sizeof(MIB_TCP6ROW_OWNER_PID));
        Assert.Equal(12, sizeof(MIB_UDPROW_OWNER_PID));
        Assert.Equal(28, sizeof(MIB_UDP6ROW_OWNER_PID));
        Assert.Equal(12, sizeof(STORAGE_PROPERTY_QUERY));
        Assert.Equal(24, sizeof(DISK_EXTENT));
        Assert.Equal(32, sizeof(VOLUME_DISK_EXTENTS));
        Assert.Equal(16, sizeof(STORAGE_TEMPERATURE_INFO));
        Assert.Equal(40, sizeof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR));
        Assert.Equal(48, sizeof(MEMORY_BASIC_INFORMATION));
        Assert.Equal(44, sizeof(HWiNFO_SENSORS_SHARED_MEM2));
        Assert.Equal(264, sizeof(HWiNFO_SENSORS_SENSOR_ELEMENT));
        Assert.Equal(316, sizeof(HWiNFO_SENSORS_READING_ELEMENT));

        Assert.Equal(8, (int)Marshal.OffsetOf<DISK_EXTENT>(nameof(DISK_EXTENT.StartingOffset)));
        Assert.Equal(8, (int)Marshal.OffsetOf<VOLUME_DISK_EXTENTS>(nameof(VOLUME_DISK_EXTENTS.Extents)));
        Assert.Equal(8, (int)Marshal.OffsetOf<STORAGE_TEMPERATURE_DATA_DESCRIPTOR>(nameof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR.CriticalTemperature)));
        Assert.Equal(10, (int)Marshal.OffsetOf<STORAGE_TEMPERATURE_DATA_DESCRIPTOR>(nameof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR.WarningTemperature)));
        Assert.Equal(12, (int)Marshal.OffsetOf<STORAGE_TEMPERATURE_DATA_DESCRIPTOR>(nameof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR.InfoCount)));
        Assert.Equal(24, (int)Marshal.OffsetOf<STORAGE_TEMPERATURE_DATA_DESCRIPTOR>(nameof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR.TemperatureInfo)));

        // HWiNFO Pack=1 critical offsets (prevents 4B misalignment bugs)
        Assert.Equal(0x0C, (int)Marshal.OffsetOf<HWiNFO_SENSORS_SHARED_MEM2>(nameof(HWiNFO_SENSORS_SHARED_MEM2.poll_time)));
        Assert.Equal(0x14, (int)Marshal.OffsetOf<HWiNFO_SENSORS_SHARED_MEM2>(nameof(HWiNFO_SENSORS_SHARED_MEM2.dwOffsetOfSensorSection)));
        Assert.Equal(0x20, (int)Marshal.OffsetOf<HWiNFO_SENSORS_SHARED_MEM2>(nameof(HWiNFO_SENSORS_SHARED_MEM2.dwOffsetOfReadingSection)));
        Assert.Equal(0x24, (int)Marshal.OffsetOf<HWiNFO_SENSORS_SHARED_MEM2>(nameof(HWiNFO_SENSORS_SHARED_MEM2.dwSizeOfReadingElement)));
        Assert.Equal(0x0C, (int)Marshal.OffsetOf<HWiNFO_SENSORS_READING_ELEMENT>(nameof(HWiNFO_SENSORS_READING_ELEMENT.szLabelOrig)));
        Assert.Equal(0x10C, (int)Marshal.OffsetOf<HWiNFO_SENSORS_READING_ELEMENT>(nameof(HWiNFO_SENSORS_READING_ELEMENT.szUnit)));
        Assert.Equal(0x11C, (int)Marshal.OffsetOf<HWiNFO_SENSORS_READING_ELEMENT>(nameof(HWiNFO_SENSORS_READING_ELEMENT.Value)));
    }

    [Fact]
    public void NtProcessSnapshot_OwnProcessOffsets_MatchDotNetProcess()
    {
        using var reader = new NtSystemSnapshotReader();
        var list = new List<RawProcessRecord>(1024);
        int count = reader.ReadAllProcesses(list);
        Assert.True(count > 20, $"Expected >20 OS processes, got {count}");

        uint myPid = (uint)Environment.ProcessId;
        var selfRec = list.FirstOrDefault(r => r.Pid == myPid);
        Assert.Equal(myPid, selfRec.Pid);
        Assert.True(selfRec.CreateTime > 0);
        Assert.True(selfRec.ThreadCount > 0);
        Assert.False(selfRec.IsSuspended);

        using var proc = Process.GetCurrentProcess();
        long expectedPrivate = proc.PrivateMemorySize64;
        long expectedWs = proc.WorkingSet64;

        // PrivateCommitBytes MUST already be in bytes (never multiplied by 4096).
        double commitRatio = selfRec.PrivateCommitBytes / (double)Math.Max(1, expectedPrivate);
        Assert.InRange(commitRatio, 0.5, 2.0);

        double wsRatio = selfRec.WorkingSetBytes / (double)Math.Max(1, expectedWs);
        Assert.InRange(wsRatio, 0.5, 2.0);

        // Zero-thread kernel pseudo-processes must NEVER be reported as suspended.
        foreach (var p in list.Where(r => r.ThreadCount == 0 || r.Pid == 0 || r.Pid == 4))
        {
            Assert.False(p.IsSuspended, $"Process {p.Name} (PID {p.Pid}, threads={p.ThreadCount}) falsely marked suspended");
        }
    }

    [Fact]
    public void CpuTopology_And_PerCoreFormula_InvariantsHold()
    {
        var topo = CpuTopologyDetector.Detect();
        // True machine logical core count >= process-affinity-scoped Environment.ProcessorCount
        Assert.True(topo.LogicalCoreCount >= Environment.ProcessorCount,
            $"LogicalCoreCount ({topo.LogicalCoreCount}) < Environment.ProcessorCount ({Environment.ProcessorCount})");
        Assert.Equal(topo.LogicalCoreCount, topo.Cores.Count);
        Assert.Equal(topo.LogicalCoreCount, topo.Cores.Select(c => c.LogicalIndex).Distinct().Count());
        Assert.All(topo.Cores, c => Assert.Equal(c.Group * 64 + c.LogicalProcessorIndex, c.LogicalIndex));
        if (topo.BaseClockGhz == 0)
            Assert.All(topo.Cores, c => Assert.Equal(0u, c.NominalMaxMhz));
        else
        {
            Assert.All(topo.Cores, c => Assert.True(c.NominalMaxMhz > 0));
            Assert.Equal(Math.Round(topo.Cores.Max(c => c.NominalMaxMhz) / 1000.0, 2), topo.BaseClockGhz);
        }

        using var engine = new SystemTelemetryEngine();
        // Verify Tier-0 low-overhead sample skips full process scan
        var tier0Frame = engine.SampleOnce(forceProcessScan: false);
        Assert.Empty(tier0Frame.AllProcesses);
        Assert.True(tier0Frame.TotalProcessCount > 20);

        // Verify Tier-1 full process scan collects real processes & enforces L3
        engine.SampleOnce(forceProcessScan: true);
        Thread.Sleep(250);
        var frame = engine.SampleOnce(forceProcessScan: true);

        Assert.True(frame.Cpu.TimeAvailable);
        Assert.Equal(topo.LogicalCoreCount, frame.Cpu.Cores.Count);
        if (topo.BaseClockGhz == 0) Assert.Null(frame.Cpu.CurrentFreqGhz);
        Assert.InRange(frame.Cpu.TimePct, 0.0, 100.0);
        Assert.InRange(frame.Cpu.EquivCores, 0.0, topo.LogicalCoreCount + 0.01);

        foreach (var c in frame.Cpu.Cores)
        {
            Assert.InRange(c.TotalPct, 0.0, 100.0);
            Assert.True(c.UserPct >= 0 && c.KernelPurePct >= 0 && c.DpcPct >= 0 && c.IsrPct >= 0);
            double parts = c.UserPct + c.KernelPurePct + c.DpcPct + c.IsrPct;
            Assert.True(parts <= 100.2, $"Core {c.Label} breakdown exceeded 100%: {parts}");
            Assert.Null(c.TempC); // Honest N/A without Ring0 driver
        }

        // Memory ledger sanity (pages * PageSize)
        Assert.True(frame.Memory.PhysicalTotalGb >= 4.0, $"Unexpected PhysicalTotalGb={frame.Memory.PhysicalTotalGb}");
        Assert.True(frame.Memory.CommitLimitGb >= frame.Memory.PhysicalTotalGb * 0.95);
        Assert.InRange(frame.Memory.PhysicalUsedPct, 0.0, 100.0);

        // DWM & System must be L3 locked
        var dwm = frame.AllProcesses.FirstOrDefault(p => p.Name.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase));
        if (dwm != null) Assert.Equal("L3", dwm.RiskLevel);
        var sys = frame.AllProcesses.FirstOrDefault(p => p.Pid == 4);
        Assert.NotNull(sys);
        Assert.Equal("L3", sys!.RiskLevel);
    }

    [Fact]
    public void Network_DualStackClassification_And_IfTable2_Work()
    {
        Assert.Equal(80, NetworkTelemetryCollector.Ntohs(0x5000));
        Assert.Equal(443, NetworkTelemetryCollector.Ntohs(0xBB01));
        Assert.Equal(8080, NetworkTelemetryCollector.Ntohs(0x901F));

        Assert.Equal("LOOPBACK", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:127.0.0.1")));
        Assert.Equal("LAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:192.168.1.42")));
        Assert.Equal("LAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:10.0.0.5")));
        Assert.Equal("WAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:8.8.8.8")));
        Assert.Equal("LOOPBACK", NetworkTelemetryCollector.ClassifyIp(IPAddress.IPv6Loopback));
        Assert.Equal("LAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("fe80::1")));

        using var net = new NetworkTelemetryCollector();
        var t1 = net.CollectAdapters(1.0);
        Assert.NotEmpty(t1.Adapters);
        Assert.Contains(t1.Adapters, a => a.IsLoopback);

        net.RefreshConnections(new Dictionary<uint, string>());
        Assert.True(net.CurrentConnections.Count > 0, "Expected active TCP/UDP endpoints on Windows host");
    }

    [Fact]
    public void ServiceMap_And_ReplaySnapshot_Work()
    {
        var svcMap = ProcessMetadataCache.ReadActiveServicesByPid();
        Assert.NotEmpty(svcMap);

        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true); // Automatically captures initial Tier-1 frame #1

        // Single-frame boundary regression check: must NOT throw ArgumentException when _ringCount == 1
        var singleFrameReplay = engine.BuildSnapshot(new TelemetryViewFilter { MaxRows = 40 }, replayOffsetSec: 1);
        Assert.False(singleFrameReplay.IsReplay);

        Thread.Sleep(200);
        engine.SampleOnce();

        var live = engine.BuildSnapshot(new TelemetryViewFilter { MaxRows = 40 });
        Assert.False(live.IsReplay);
        Assert.True(live.Processes.Count > 0);
        Assert.True(live.Timeline.Count >= 2);
        Assert.True(live.Self.HostPrivateWsMb > 0);

        var replay = engine.BuildSnapshot(new TelemetryViewFilter { MaxRows = 40 }, replayOffsetSec: 1);
        Assert.True(replay.IsReplay);
        Assert.Equal(1, replay.ReplayOffsetSec);
        Assert.True(replay.Processes.Count > 0);
    }

    [Fact]
    public async Task Tier0_RunLoop_RemainsLockedAt1000ms_EvenWhenSampleIntervalIs100ms()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSampleIntervalMs(100);
        Assert.Equal(100, engine.SampleIntervalMs);

        int count = 0;
        engine.FrameCaptured += _ => Interlocked.Increment(ref count);

        engine.Start();
        await Task.Delay(2200);
        int observed = Volatile.Read(ref count);

        Assert.InRange(observed, 1, 3);
    }

    [Fact]
    public async Task Tier1_HighFrequency100ms_FrameSeqMonotonic_And_Layer2UsesIndependentProcScanDt()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSampleIntervalMs(100);
        engine.SetTier1Active(true);

        var fastSeqs = new List<long>();
        var fullSeqs = new List<long>();
        var scanDts = new List<double>();
        var sync = new object();

        engine.FastFrameCaptured += fast =>
        {
            lock (sync) fastSeqs.Add(fast.FrameSeq);
        };
        engine.FrameCaptured += frame =>
        {
            lock (sync)
            {
                fullSeqs.Add(frame.FrameSeq);
                scanDts.Add(engine.LastProcessScanDtSec);
            }
        };

        engine.Start();
        await Task.Delay(1500);
        engine.SetTier1Active(false);

        long[] fastArr;
        long[] fullArr;
        double[] dtArr;
        lock (sync)
        {
            fastArr = fastSeqs.ToArray();
            fullArr = fullSeqs.ToArray();
            dtArr = scanDts.ToArray();
        }

        Assert.True(fastArr.Length >= 6, $"Expected >=6 fast frames at 100ms, got {fastArr.Length}");
        for (int i = 1; i < fastArr.Length; i++)
            Assert.True(fastArr[i] > fastArr[i - 1], $"Fast FrameSeq not strictly monotonic at {i}: {fastArr[i - 1]} -> {fastArr[i]}");

        Assert.True(fullArr.Length >= 3, $"Expected >=3 full Layer 2 frames, got {fullArr.Length}");
        for (int i = 1; i < fullArr.Length; i++)
            Assert.True(fullArr[i] > fullArr[i - 1], $"Full FrameSeq not strictly monotonic at {i}: {fullArr[i - 1]} -> {fullArr[i]}");

        // Layer 2 T_proc >= 200ms: scans after the initial warmup scan must reflect >= 160ms independent step, NOT Layer 1's 50ms tick
        for (int i = 1; i < dtArr.Length; i++)
            Assert.True(dtArr[i] >= 0.16, $"Layer 2 procDtSec[{i}] = {dtArr[i]:F3}s must use independent _prevProcScanTicks (>=0.16s)");

        await Task.Delay(150);
        var finalFull = engine.SampleOnce(forceProcessScan: true);
        Assert.True(finalFull.FrameSeq > fastArr[^1] && finalFull.FrameSeq > fullArr[^1]);
        Assert.All(finalFull.AllProcesses, p => Assert.InRange(p.CpuPct, 0.0, 100.0));
    }

    [Fact]
    public async Task FastFrameSubscriberThrows_DoesNotDeadlockLayer2OrStopRefresh()
    {
        using var engine = new SystemTelemetryEngine();
        int fastThrows = 0;
        var fullSeqs = new List<long>();
        var sync = new object();

        engine.FastFrameCaptured += _ =>
        {
            Interlocked.Increment(ref fastThrows);
            throw new InvalidOperationException("Simulated cross-thread WebView2 COM exception");
        };
        engine.FrameCaptured += frame =>
        {
            lock (sync) fullSeqs.Add(frame.FrameSeq);
        };

        engine.SetSampleIntervalMs(100);
        engine.SetTier1Active(true);
        engine.Start();

        await Task.Delay(1200);

        int countAfter100ms;
        long lastSeqAfter100ms;
        lock (sync)
        {
            countAfter100ms = fullSeqs.Count;
            lastSeqAfter100ms = fullSeqs.Count > 0 ? fullSeqs[^1] : 0;
        }

        Assert.True(Volatile.Read(ref fastThrows) >= 2,
            $"Expected throwing FastFrameCaptured subscriber >=2 times at 100ms, got {Volatile.Read(ref fastThrows)}");
        Assert.True(countAfter100ms >= 2,
            $"Expected >=2 full Layer 2 FrameCaptured frames despite FastFrameCaptured throwing, got {countAfter100ms}");

        engine.SetSampleIntervalMs(500);
        await Task.Delay(1300);

        int countAfter500ms;
        long[] allSeqs;
        lock (sync)
        {
            allSeqs = fullSeqs.ToArray();
            countAfter500ms = allSeqs.Length - countAfter100ms;
        }

        Assert.True(countAfter500ms >= 1,
            $"Expected >=1 additional FrameCaptured frame after switching to 500ms, got {countAfter500ms}");
        Assert.True(allSeqs[^1] > lastSeqAfter100ms);
        for (int i = 1; i < allSeqs.Length; i++)
        {
            Assert.True(allSeqs[i] > allSeqs[i - 1],
                $"FrameSeq not monotonic at {i}: {allSeqs[i - 1]} -> {allSeqs[i]}");
        }
    }

    [Fact]
    public void StorageTemperatureReader_ConstantsExtentsAndDescriptorBounds_AreSafe()
    {
        Assert.Equal(52u, StorageTemperatureReader.StorageDeviceTemperatureProperty);
        Assert.Equal(51u, StorageTemperatureReader.StorageAdapterTemperatureProperty);
        Assert.NotEqual(53u, StorageTemperatureReader.StorageDeviceTemperatureProperty);
        Assert.NotEqual(53u, StorageTemperatureReader.StorageAdapterTemperatureProperty);

        // x64 VOLUME_DISK_EXTENTS parsing (offset 0 = count, 4B pad, offset 8 = DiskNumber)
        byte[] extBuf = new byte[64];
        BinaryPrimitives.WriteUInt32LittleEndian(extBuf.AsSpan(0, 4), 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(extBuf.AsSpan(8, 4), 3u);
        Assert.True(StorageTemperatureReader.TryParseVolumeDiskExtents(extBuf, 56, out uint diskNum, out uint extCount));
        Assert.Equal(3u, diskNum);
        Assert.Equal(2u, extCount);

        // Reject truncated, zero-extent, or oversized bytesReturned
        Assert.False(StorageTemperatureReader.TryParseVolumeDiskExtents(extBuf, 20, out _, out _));
        Assert.False(StorageTemperatureReader.TryParseVolumeDiskExtents(extBuf, 128, out _, out _));
        BinaryPrimitives.WriteUInt32LittleEndian(extBuf.AsSpan(0, 4), 0u);
        Assert.False(StorageTemperatureReader.TryParseVolumeDiskExtents(extBuf, 32, out _, out _));

        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR valid parse (42°C, warn=70, crit=80)
        byte[] tempBuf = new byte[64];
        BinaryPrimitives.WriteUInt32LittleEndian(tempBuf.AsSpan(0, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(tempBuf.AsSpan(4, 4), 40u);
        BinaryPrimitives.WriteInt16LittleEndian(tempBuf.AsSpan(8, 2), 80);   // CriticalTemperature
        BinaryPrimitives.WriteInt16LittleEndian(tempBuf.AsSpan(10, 2), 70);  // WarningTemperature
        BinaryPrimitives.WriteUInt16LittleEndian(tempBuf.AsSpan(12, 2), 1);  // InfoCount
        BinaryPrimitives.WriteInt16LittleEndian(tempBuf.AsSpan(24 + 2, 2), 42); // Temperature
        Assert.True(StorageTemperatureReader.TryParseTemperatureDescriptor(tempBuf, 40, out double tC, out double? wC, out double? cC));
        Assert.Equal(42.0, tC);
        Assert.Equal(70.0, wC);
        Assert.Equal(80.0, cC);

        // Reject truncated header, insufficient bytesReturned for InfoCount, out-of-range temperature, or huge InfoCount
        Assert.False(StorageTemperatureReader.TryParseTemperatureDescriptor(tempBuf, 20, out _, out _, out _));
        Assert.False(StorageTemperatureReader.TryParseTemperatureDescriptor(tempBuf, 128, out _, out _, out _));
        BinaryPrimitives.WriteUInt16LittleEndian(tempBuf.AsSpan(12, 2), 2); // needs 24 + 32 = 56 bytes
        Assert.False(StorageTemperatureReader.TryParseTemperatureDescriptor(tempBuf, 40, out _, out _, out _));
        BinaryPrimitives.WriteUInt16LittleEndian(tempBuf.AsSpan(12, 2), ushort.MaxValue);
        Assert.False(StorageTemperatureReader.TryParseTemperatureDescriptor(tempBuf, 40, out _, out _, out _));

        BinaryPrimitives.WriteUInt16LittleEndian(tempBuf.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(tempBuf.AsSpan(24 + 2, 2), 190); // > 120°C invalid
        Assert.False(StorageTemperatureReader.TryParseTemperatureDescriptor(tempBuf, 40, out _, out _, out _));
        BinaryPrimitives.WriteInt16LittleEndian(tempBuf.AsSpan(24 + 2, 2), -35); // < -20°C invalid
        Assert.False(StorageTemperatureReader.TryParseTemperatureDescriptor(tempBuf, 40, out _, out _, out _));

        // Live OS smoke call (must never throw even without admin rights)
        var reader = new StorageTemperatureReader();
        var liveRes = reader.ReadDrives(new[] { "C:" }, forceRefresh: true);
        Assert.True(liveRes.ContainsKey("C:"));
        Assert.Contains(liveRes["C:"].TempStatus, new[] { "ok", "elevation_required", "unsupported" });
        reader.ClearCache();
    }

    [Fact]
    public void CpuThermalBridgeReader_HWiNfoBoundsDynamicStride_And_AcpiStaticFilter_Work()
    {
        // Build synthetic HWiNFO v2 buffer with EXTENDED reading stride (348 bytes > 316 bytes)
        const int headerSize = 44;
        const int sensorStride = 264;
        const int sensorCount = 2;
        const int readingStride = 348; // Simulates v7+ extended reading struct
        const int readingCount = 5;
        int sensorOffset = headerSize;
        int readingOffset = sensorOffset + sensorStride * sensorCount;
        byte[] buf = new byte[readingOffset + readingStride * readingCount];

        // Header
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x00, 4), CpuThermalBridgeReader.HWiNfoSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x04, 4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x08, 4), 1);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(0x0C, 8), 1_700_000_000);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x14, 4), (uint)sensorOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x18, 4), (uint)sensorStride);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x1C, 4), (uint)sensorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x20, 4), (uint)readingOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x24, 4), (uint)readingStride);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x28, 4), (uint)readingCount);

        // Sensor 0: CPU, Sensor 1: NVIDIA GPU
        Encoding.UTF8.GetBytes("Intel Core CPU: Enhanced").CopyTo(buf, sensorOffset + 8);
        Encoding.UTF8.GetBytes("NVIDIA GeForce GPU").CopyTo(buf, sensorOffset + sensorStride + 8);

        void WriteReading(int idx, uint type, uint sensorIdx, string label, string unit, double val)
        {
            int off = readingOffset + idx * readingStride;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 0x00, 4), type);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 0x04, 4), sensorIdx);
            Encoding.UTF8.GetBytes(label).CopyTo(buf, off + 0x0C);
            Encoding.UTF8.GetBytes(unit).CopyTo(buf, off + 0x10C);
            BitConverter.TryWriteBytes(buf.AsSpan(off + 0x11C, 8), val);
        }

        WriteReading(0, 1, 0, "CPU Package", "°C", 64.5);
        WriteReading(1, 1, 0, "P-core 0", "°C", 61.2);
        WriteReading(2, 1, 0, "E-core 0", "°C", 55.4);
        WriteReading(3, 1, 0, "Distance to TjMAX", "°C", 35.0); // Must be excluded
        WriteReading(4, 1, 1, "GPU Temperature", "°C", 77.0);   // Must be excluded (GPU sensor)

        Assert.True(CpuThermalBridgeReader.TryParseHWiNfoSharedMemory(
            buf, out double? pkgTemp, out var coreTemps, out var clusterTemps));
        Assert.Equal(64.5, pkgTemp);
        Assert.Equal(61.2, clusterTemps["P0"]);
        Assert.Equal(55.4, clusterTemps["E0"]);
        Assert.DoesNotContain(35.0, coreTemps.Values);
        Assert.DoesNotContain(77.0, coreTemps.Values);
        Assert.Empty(coreTemps); // P0 and E0 are not an unqualified Core 0.
        Array.Clear(buf, readingOffset, readingStride);
        Assert.True(CpuThermalBridgeReader.TryParseHWiNfoSharedMemory(
            buf, out var missingPackage, out var plain, out var tagged));
        Assert.Null(missingPackage);
        Assert.Empty(plain);
        Assert.Equal(2, tagged.Count);
        WriteReading(0, 1, 0, "Core #0", "°C", 59.3);
        Assert.True(CpuThermalBridgeReader.TryParseHWiNfoSharedMemory(buf, out missingPackage, out plain));
        Assert.Null(missingPackage);
        Assert.Equal(59.3, plain[0]);

        // Security / bounds checks:
        // 1. Bad signature rejected
        byte[] badSig = (byte[])buf.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badSig.AsSpan(0, 4), 0x12345678u);
        Assert.False(CpuThermalBridgeReader.TryParseHWiNfoSharedMemory(badSig, out _, out _));

        // 2. Malicious huge dwSizeOfReadingElement (0xFFFFFFFF) rejected without overflow
        byte[] hugeStride = (byte[])buf.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(hugeStride.AsSpan(0x24, 4), uint.MaxValue);
        Assert.False(CpuThermalBridgeReader.TryParseHWiNfoSharedMemory(hugeStride, out _, out _));

        // 3. Malicious huge dwNumReadingElements rejected
        byte[] hugeCount = (byte[])buf.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(hugeCount.AsSpan(0x28, 4), 0x10000000u);
        Assert.False(CpuThermalBridgeReader.TryParseHWiNfoSharedMemory(hugeCount, out _, out _));

        // 4. Truncated regionSize rejected
        Assert.False(CpuThermalBridgeReader.TryParseHWiNfoSharedMemory(buf.AsSpan(0, buf.Length - 10), out _, out _));

        // 5. ACPI static placeholder filter (301.0K = 27.85°C, 300.0K, 273.2K):
        // 5 consecutive frozen samples MUST be rejected to prevent fake 27.8°C
        var acpiFilter = new AcpiStaticThermalFilter();
        Assert.True(AcpiStaticThermalFilter.IsSuspectStaticKelvin(301.0));
        Assert.True(AcpiStaticThermalFilter.IsSuspectStaticKelvin(300.0));
        Assert.True(AcpiStaticThermalFilter.IsSuspectStaticKelvin(273.2));
        Assert.False(AcpiStaticThermalFilter.IsSuspectStaticKelvin(318.0));

        for (int s = 0; s < 4; s++)
            Assert.True(acpiFilter.AcceptSample("TZ00", 301.0));
        Assert.False(acpiFilter.AcceptSample("TZ00", 301.0)); // 5th frozen sample discarded!
        Assert.False(acpiFilter.AcceptSample("TZ00", 301.0)); // Stays blacklisted

        // Dynamic real temperature (e.g. 318.0K = 44.85°C) stays accepted
        for (int s = 0; s < 8; s++)
            Assert.True(acpiFilter.AcceptSample("TZ01", 318.0));
    }

    [Fact]
    public void CpuPerfSlidingWindow_260To600msSelection_Conservation_And_ClearOnStateTransitions()
    {
        double freq = 10_000_000.0; // 10MHz synthetic stopwatch (10,000 ticks = 1ms)
        var win = new CpuPerfSlidingWindow(2);

        static SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] MakeSnap(long idle, long kernel, long user, long dpc, long isr) =>
            new[]
            {
                new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
                {
                    IdleTime = idle,
                    KernelTime = kernel,
                    UserTime = user,
                    DpcTime = dpc,
                    InterruptTime = isr
                }
            };

        win.Record(0, MakeSnap(0, 0, 0, 0, 0));
        win.Record(100 * 10_000, MakeSnap(500_000, 700_000, 300_000, 50_000, 50_000));
        win.Record(200 * 10_000, MakeSnap(1_000_000, 1_400_000, 600_000, 100_000, 100_000));

        // At t=250ms (<260ms): no baseline meets [260ms, 600ms]
        Assert.False(win.TryGetBaseline(250 * 10_000, freq, out _, out _));

        // At t=305ms: t=0ms (age 305ms) is inside [260, 600] closest to 300ms
        Assert.True(win.TryGetBaseline(305 * 10_000, freq, out int rc1, out var base1));
        Assert.Equal(1, rc1);
        Assert.Equal(0, base1[0].KernelTime);

        // Add t=305ms (overwriting oldest) -> slots have 100ms, 200ms, 305ms; at t=580ms:
        // 100ms has age 480ms, 200ms has age 380ms, 305ms has age 275ms -> closest to 300ms is 275ms (t=305ms)
        win.Record(305 * 10_000, MakeSnap(1_500_000, 2_100_000, 900_000, 150_000, 150_000));
        Assert.True(win.TryGetBaseline(580 * 10_000, freq, out _, out var base2));
        Assert.Equal(2_100_000, base2[0].KernelTime);

        // At t=1500ms (>600ms for all slots): returns false (fallback to prev frame)
        Assert.False(win.TryGetBaseline(1500 * 10_000, freq, out _, out _));

        // Conservation invariant: (User + KernelPure + Dpc + Isr) <= 100.0% even with aggressive DPC/ISR
        var prev = MakeSnap(100, 1000, 500, 100, 100)[0];
        var curr = MakeSnap(200, 2000, 1500, 600, 600)[0];
        CpuPerfSlidingWindow.ComputeDeltaBreakdown(
            in curr, in prev,
            out double totalPct, out double userPct, out double kernPct, out double dpcPct, out double isrPct,
            out _, out _, out _, out _, out _, out _);
        Assert.InRange(totalPct, 0.0, 100.0);
        Assert.True(userPct + kernPct + dpcPct + isrPct <= 100.0001);

        // Verify Clear() resets count & engine state transitions clear the window cleanly
        win.Clear();
        Assert.Equal(0, win.Count);

        // Verify >= 70ms write-slot gate prevents SignalWake() bursts from evicting [260, 600]ms slots
        win.Record(0, MakeSnap(0, 0, 0, 0, 0), freq);
        win.Record(20 * 10_000, MakeSnap(100, 100, 0, 0, 0), freq); // <70ms: skipped
        win.Record(50 * 10_000, MakeSnap(200, 200, 0, 0, 0), freq); // <70ms: skipped
        Assert.Equal(1, win.Count);
        win.Record(100 * 10_000, MakeSnap(500_000, 700_000, 300_000, 50_000, 50_000), freq);
        win.Record(200 * 10_000, MakeSnap(1_000_000, 1_400_000, 600_000, 100_000, 100_000), freq);
        Assert.Equal(3, win.Count);
        Assert.True(win.TryGetBaseline(300 * 10_000, freq, out _, out var gatedBase));
        Assert.Equal(0, gatedBase[0].KernelTime);

        win.Clear();
        using var engine = new SystemTelemetryEngine();
        engine.SetSampleIntervalMs(100);
        // Tier-0 must bypass sliding window completely
        engine.SampleOnce();
        Assert.Equal(0, engine.CpuSlidingWindowCountForTest);

        engine.SetTier1Active(true);
        Assert.Equal(0, engine.CpuSlidingWindowCountForTest);
        engine.SampleOnce();
        Assert.True(engine.CpuSlidingWindowCountForTest >= 1);

        // Returning to Tier-0 and re-entering Tier-1 via SetFlyoutVisible(true) must clear sliding window
        engine.SetTier1Active(false);
        Assert.True(engine.CpuSlidingWindowCountForTest >= 1);
        engine.SetFlyoutVisible(true);
        Assert.Equal(0, engine.CpuSlidingWindowCountForTest);
        engine.SetFlyoutVisible(false);

        engine.SetTier1Active(true);
        engine.SampleOnce();
        Assert.True(engine.CpuSlidingWindowCountForTest >= 1);

        // SetPaused(false) clears window
        engine.SetPaused(true);
        engine.SetPaused(false);
        Assert.Equal(0, engine.CpuSlidingWindowCountForTest);

        engine.SampleOnce();
        Assert.True(engine.CpuSlidingWindowCountForTest >= 1);

        // SetSampleIntervalMs clears window
        engine.SetSampleIntervalMs(500);
        Assert.Equal(0, engine.CpuSlidingWindowCountForTest);

        // SetTier1Active(true) clears window even after samples collected
        engine.SetSampleIntervalMs(100);
        engine.SampleOnce();
        Assert.True(engine.CpuSlidingWindowCountForTest >= 1);
        engine.SetTier1Active(true);
        Assert.Equal(0, engine.CpuSlidingWindowCountForTest);
    }

    [Fact]
    public void AcpiThermalZone_NeverSpoofsPerCoreTemps()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        engine.SetHardwareViewActive(true);
        engine.SampleOnce(forceProcessScan: true);

        engine.InjectCpuThermalForTest(new CpuThermalSnapshot(46.2, new Dictionary<int, double>(), "acpi_zone"));
        var snap = engine.BuildSnapshot(new TelemetryViewFilter { ActiveView = "hardware", MaxRows = 20 });
        Assert.Equal(46.2, snap.Cpu.PackageTempC);
        Assert.Equal("acpi_zone", snap.Cpu.TempSource);
        Assert.All(snap.Cpu.Cores, c => Assert.Null(c.TempC));
    }

    [Fact]
    public void HardwareViewActiveFalse_ClearsAllTemperatureCachesAndResetsSnapshot()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SampleOnce(forceProcessScan: true);

        engine.SetPaused(true);
        engine.SetHardwareViewActive(true);
        engine.EnsureHardwareSensorsSampledNow();

        var hwSnap = engine.BuildSnapshot(new TelemetryViewFilter { ActiveView = "hardware", MaxRows = 20 });
        Assert.True(hwSnap.Gpu.Enabled);

        // Leaving hardware view must immediately wipe GPU, Disk, and CPU temperature caches (even while paused)
        engine.SetHardwareViewActive(false);
        var afterLeave = engine.BuildSnapshot(new TelemetryViewFilter { ActiveView = "overview", MaxRows = 20 });

        Assert.False(afterLeave.Gpu.Enabled);
        Assert.Empty(afterLeave.Gpu.Devices);
        Assert.Null(afterLeave.Cpu.PackageTempC);
        Assert.Equal("unavailable", afterLeave.Cpu.TempSource);
        Assert.All(afterLeave.Cpu.Cores, c => Assert.Null(c.TempC));
        Assert.All(afterLeave.Disk.Drives, d =>
        {
            Assert.Null(d.TempC);
            Assert.Equal("unsupported", d.TempStatus);
            Assert.Null(d.TempWarningC);
            Assert.Null(d.TempCriticalC);
        });
    }

    [Fact]
    public void SelectedProcess_TracksFilteredOutAliveProcess_FallsBackByPid_And_ClearsOnReplayOrExit()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        var frame = engine.SampleOnce(forceProcessScan: true);
        var self = frame.AllProcesses.First(p => p.Pid == (uint)Environment.ProcessId);

        // 1. Selected via SetSelectedProcess when search excludes it from snap.Processes
        engine.SetSelectedProcess(self.Pid, self.CreateTime);
        var filteredOut = new TelemetryViewFilterSnapshot(
            Category: "all", Search: "___never_match_any_process_xyz___", SortBy: "cpu", SortDesc: true,
            ClusterFilter: "", CoreFilterIndex: -1, MaxRows: 40, ActiveView: "overview",
            PinnedKeys: Array.Empty<string>(), ResetStabilizer: false, SelectedKey: null);
        var snap1 = engine.BuildSnapshot(filteredOut);
        Assert.Empty(snap1.Processes);
        Assert.NotNull(snap1.SelectedProcess);
        Assert.Equal(self.Pid, snap1.SelectedProcess!.Pid);
        Assert.Equal(self.CreateTime, snap1.SelectedProcess.CreateTime);

        // 2. Fallback by Pid when createTime <= 0 or null (and SelectedKey without colon / ":0")
        engine.SetSelectedProcess(self.Pid, null);
        var snap2 = engine.BuildSnapshot(filteredOut);
        Assert.NotNull(snap2.SelectedProcess);
        Assert.Equal(self.Pid, snap2.SelectedProcess!.Pid);

        var keyNoCt = filteredOut with { SelectedKey = $"{self.Pid}:0" };
        var snap3 = engine.BuildSnapshot(keyNoCt);
        Assert.NotNull(snap3.SelectedProcess);
        Assert.Equal(self.Pid, snap3.SelectedProcess!.Pid);

        // 3. Wrong positive CreateTime (PID reuse / exited) MUST return null
        var wrongCt = filteredOut with { SelectedKey = $"{self.Pid}:{self.CreateTime + 999999}" };
        var snapWrong = engine.BuildSnapshot(wrongCt);
        Assert.Null(snapWrong.SelectedProcess);

        // 4. REPLAY mode MUST return SelectedProcess == null
        engine.InjectHistoryFrameForTest(new HistoryFrame(
            new HistoryTickSummary(1_700_000_000_000, "12:00:00", 10, 12, 1.0, 50, 50, 0, 0, false, null),
            new[] { 10.0 },
            Array.Empty<HistoryTopProcess>()));
        var snapReplay = engine.BuildSnapshot(filteredOut with { SelectedKey = self.Key }, replayOffsetSec: 1);
        Assert.True(snapReplay.IsReplay);
        Assert.Null(snapReplay.SelectedProcess);
    }

    [Fact]
    public void RefreshProcessControlState_UpdatesPausedSnapshotAndInspectDetailInRealTime()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecRefreshState_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);

        try
        {
            using var target = new ProcessControlTests.IsolatedTargetHarness();
            uint pid = target.RootPid;
            using var engine = new SystemTelemetryEngine();
            engine.SetTier1Active(true);
            var frame = engine.SampleOnce(forceProcessScan: true);
            var procEntry = frame.AllProcesses.First(p => p.Pid == pid);
            long ct = procEntry.CreateTime;
            Assert.Equal(target.RootCreateTime, ct);

            // Freeze telemetry sampling so background scans do not run
            engine.SetPaused(true);
            engine.SetSelectedProcess(pid, ct);

            var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
            var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
            var ctrl = new ProcessController(ledger, logger);

            // 1. Suspend while paused -> RefreshProcessControlState immediately updates SelectedProcess & InspectProcess
            Assert.True(ctrl.SuspendProcess(pid, ct, "CoreSpec.TestTarget.exe").Ok);
            engine.RefreshProcessControlState(pid, ct);
            var snapSusp = engine.BuildSnapshot(new TelemetryViewFilterSnapshot("all", "___miss___", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false));
            Assert.NotNull(snapSusp.SelectedProcess);
            Assert.True(snapSusp.SelectedProcess!.IsSuspended);
            Assert.True(engine.InspectProcess(pid, ct)!.IsSuspended);

            // 2. Resume while paused
            Assert.True(ctrl.ResumeProcess(pid, ct, "CoreSpec.TestTarget.exe").Ok);
            engine.RefreshProcessControlState(pid, ct);
            var snapRes = engine.BuildSnapshot(new TelemetryViewFilterSnapshot("all", "___miss___", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false));
            Assert.False(snapRes.SelectedProcess!.IsSuspended);

            // 3. EcoMode enable & disable while paused
            Assert.True(ctrl.SetEcoMode(pid, ct, true, "CoreSpec.TestTarget.exe").Ok);
            engine.RefreshProcessControlState(pid, ct);
            var snapEcoOn = engine.BuildSnapshot(new TelemetryViewFilterSnapshot("all", "___miss___", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false));
            Assert.True(snapEcoOn.SelectedProcess!.IsEcoMode);
            Assert.True(engine.InspectProcess(pid, ct)!.IsEcoMode);

            Assert.True(ctrl.SetEcoMode(pid, ct, false, "CoreSpec.TestTarget.exe").Ok);
            engine.RefreshProcessControlState(pid, ct);
            var snapEcoOff = engine.BuildSnapshot(new TelemetryViewFilterSnapshot("all", "___miss___", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false));
            Assert.False(snapEcoOff.SelectedProcess!.IsEcoMode);

            Assert.True(ctrl.TerminateProcess(pid, ct, "CoreSpec.TestTarget.exe").Ok);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void NvmlReader_SafetyChecks_And_LoopbackNetTotalSeparation_Hold()
    {
        Assert.False(NvmlReader.IsSafeNonReparsePath(""));
        Assert.False(NvmlReader.IsSafeNonReparsePath("nvml.dll")); // Must be rooted absolute path
        Assert.False(NvmlReader.IsSafeNonReparsePath(@"C:\NonExistent_12345\nvml.dll"));

        string fallback = NvmlReader.GetFallbackNvmlPath();
        Assert.EndsWith(Path.Combine("NVIDIA Corporation", "NVSMI", "nvml.dll"), fallback, StringComparison.OrdinalIgnoreCase);

        // Loopback traffic must NEVER leak into PhysTotalBytesSec
        using var etw = new EtwNetworkTraceCollector("CoreSpec_LoopbackIsolation_v1");
        etw.AccumulateParsedPacket(new ParsedNetPacket(
            Pid: 5555, SizeBytes: 5_000_000, IsSend: false, IsUdp: false, IsIpv6: false, IsLoopback: true, LocalPort: 1234, RemotePort: 5678));
        etw.AccumulateParsedPacket(new ParsedNetPacket(
            Pid: 5555, SizeBytes: 1_000_000, IsSend: false, IsUdp: false, IsIpv6: false, IsLoopback: false, LocalPort: 50000, RemotePort: 443));

        var batch = etw.HarvestPidDeltaBytes();
        var win = new EtwRollingByteWindow();
        win.Push(batch, 1000, 1000);
        var smoothed = win.GetSmoothedRates(1000, out _);
        Assert.True(smoothed.TryGetValue(5555u, out var rate));
        Assert.Equal(1_000_000.0, rate.PhysDownBytesSec);
        Assert.Equal(0.0, rate.PhysUpBytesSec);
        Assert.Equal(1_000_000.0, rate.PhysTotalBytesSec);
        Assert.Equal(5_000_000.0, rate.LoopbackBytesSec);
    }

    [Fact]
    public async Task SetHardwareViewActive_ConcurrentInterleaveWithAsyncRefresh_AlwaysResetsAndNeverLeaks()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSampleIntervalMs(100);
        engine.SetTier1Active(true);
        engine.SampleOnce(forceProcessScan: true);
        engine.Start();

        var tasks = new List<Task>();
        for (int iter = 0; iter < 8; iter++)
        {
            engine.SetHardwareViewActive(true);
            tasks.Add(Task.Run(() => engine.EnsureHardwareSensorsSampledNow()));
            engine.InjectCpuThermalForTest(new CpuThermalSnapshot(55.0, new Dictionary<int, double>(), "acpi_zone"));
            await Task.Delay(15);
            engine.SetHardwareViewActive(false);

            // Synchronous BuildSnapshot immediately after SetHardwareViewActive(false) must already be zeroed
            var immediate = engine.BuildSnapshot(new TelemetryViewFilter { ActiveView = "overview", MaxRows = 10 });
            Assert.False(immediate.Gpu.Enabled);
            Assert.Empty(immediate.Gpu.Devices);
            Assert.Null(immediate.Cpu.PackageTempC);
            Assert.Equal("unavailable", immediate.Cpu.TempSource);
            Assert.All(immediate.Cpu.Cores, c => Assert.Null(c.TempC));
            Assert.All(immediate.Disk.Drives, d =>
            {
                Assert.Null(d.TempC);
                Assert.Equal("unsupported", d.TempStatus);
            });
        }

        await Task.WhenAll(tasks);
        engine.SetTier1Active(false);
        await Task.Delay(150);

        // After all async refreshes settle in Tier-0, temperatures & GPU must remain completely cleared (no late writeback leak)
        var settled = engine.BuildSnapshot(new TelemetryViewFilter { ActiveView = "overview", MaxRows = 10 });
        Assert.False(settled.Gpu.Enabled);
        Assert.Empty(settled.Gpu.Devices);
        Assert.Null(settled.Cpu.PackageTempC);
        Assert.Equal("unavailable", settled.Cpu.TempSource);
        Assert.All(settled.Cpu.Cores, c => Assert.Null(c.TempC));
        Assert.All(settled.Disk.Drives, d =>
        {
            Assert.Null(d.TempC);
            Assert.Equal("unsupported", d.TempStatus);
            Assert.Null(d.TempWarningC);
            Assert.Null(d.TempCriticalC);
        });
    }

    [Fact]
    public async Task PdhTelemetryCollector_And_CpuThermalBridge_ConcurrentDisposeAndRepeatSample_AreSafe()
    {
        var pdh = new PdhTelemetryCollector();
        using var cts = new CancellationTokenSource();
        var workers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                var sample = pdh.CollectFast();
                Assert.NotNull(sample);
            }
        })).ToArray();

        await Task.Delay(80);
        pdh.Dispose();
        await Task.Delay(40);
        cts.Cancel();
        await Task.WhenAll(workers);

        var afterDispose = pdh.CollectFast();
        Assert.Null(afterDispose.CpuUtilityPct);
        Assert.Empty(afterDispose.CorePerfPct);

        using var cpuThermal = new CpuThermalBridgeReader();
        var first = cpuThermal.Sample(forceRefresh: true);
        var second = cpuThermal.Sample(forceRefresh: true);
        Assert.NotNull(first);
        Assert.NotNull(second);
        cpuThermal.Reset();
        var afterReset = cpuThermal.Sample(forceRefresh: true);
        Assert.NotNull(afterReset);
    }

    [Fact]
    public async Task GpuTelemetrySampler_StaleBlockedSample_NeverOverwritesClearedOrReenteredState()
    {
        using var entered = new ManualResetEventSlim(false);
        using var releaseOld = new ManualResetEventSlim(false);
        int stepCalls = 0;
        using var sampler = new GpuTelemetrySampler(null, ct =>
        {
            int n = Interlocked.Increment(ref stepCalls);
            if (n == 1)
            {
                entered.Set();
                releaseOld.Wait(3000); // Simulate slow 641ms PDH call ignoring cancellation
                return new GpuTelemetry(true, new[] { new GpuDeviceTelemetry("id", "0x0_1", Array.Empty<string>(), "STALE", 0x10DE, 1, null, false, 99, "3D", 0, 0, 0, 0, Array.Empty<GpuEngineTelemetry>(), new GpuSensorsTelemetry("none", false, null, null, null, null, null, null, null, null, null)) });
            }
            return new GpuTelemetry(true, new[] { new GpuDeviceTelemetry("id", "0x0_1", Array.Empty<string>(), "FRESH", 0x10DE, 1, null, false, 12, "3D", 0, 0, 0, 0, Array.Empty<GpuEngineTelemetry>(), new GpuSensorsTelemetry("none", false, null, null, null, null, null, null, null, null, null)) });
        });

        sampler.SetActive(true);
        Assert.True(entered.Wait(2000));
        sampler.SetActive(false); // Must synchronously zero Latest even while old call is blocked
        Assert.False(sampler.Latest.Enabled);
        Assert.Empty(sampler.Latest.Devices);

        sampler.SetActive(true); // Rapid re-entry before old sample completes
        releaseOld.Set();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000 && sampler.Latest.Devices.FirstOrDefault()?.Name != "FRESH")
            await Task.Delay(25);
        Assert.Equal("FRESH", sampler.Latest.Devices.FirstOrDefault()?.Name);

        sampler.SetActive(false);
        Assert.False(sampler.Latest.Enabled);
        Assert.True(await sampler.WaitForResourcesReleasedAsync(3000));
        Assert.False(sampler.IsLoopRunning);
        Assert.False(sampler.HasActiveHandles);

        // PDH driver counter underflow/overflow guard (e.g. parsecd.exe reporting 24.8 TiB on 32 GiB GPU -> null)
        Assert.Null(GpuTelemetrySampler.SanitizeGpuMemMb(26_702_058_336_256.0 / (1024.0 * 1024.0), 32607.0, 131072.0));
        Assert.Null(GpuTelemetrySampler.SanitizeGpuMemMb(-5.0, 32607.0, 131072.0));
        Assert.Equal(4120.5, GpuTelemetrySampler.SanitizeGpuMemMb(4120.54, 32607.0, 131072.0));
        Assert.Equal(180000.0, GpuTelemetrySampler.SanitizeGpuMemMb(180000.0, 196608.0, 131072.0));
    }

    [Fact]
    public void SystemTelemetryEngine_NetworkFocus_PreservesNonNetworkEmptyConnectionsWhenUnfocused()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        engine.SetActiveView("overview");
        engine.SetNetworkFocus(null, 0);
        var unfocused = engine.BuildSnapshot(new TelemetryViewFilter { ActiveView = "overview", MaxRows = 10 });
        Assert.Empty(unfocused.Network.Connections);

        uint selfPid = (uint)Environment.ProcessId;
        engine.SetNetworkFocus(selfPid, 1001L);
        engine.SetNetworkFocus(selfPid, 1002L); // PID reuse identity change must clear focus history cleanly
        engine.SetNetworkFocus(null, 0);
        var cleared = engine.BuildSnapshot(new TelemetryViewFilter { ActiveView = "overview", MaxRows = 10 });
        Assert.Empty(cleared.Network.Connections);
    }

    [Fact]
    public async Task CleanupHardwareResourcesNonBlocking_SingleFlightAndTimedLock_PreventsThreadPoolPileup()
    {
        using var engine = new SystemTelemetryEngine();
        engine.HwCleanupTimeoutMsForTest = 150;

        using var lockHeld = new ManualResetEventSlim(false);
        using var releaseLock = new ManualResetEventSlim(false);

        // Hold _hwSyncLock on a DIFFERENT thread to simulate a stalled storage IOCTL
        var holder = Task.Run(() =>
        {
            lock (engine.HwSyncLockForTest)
            {
                lockHeld.Set();
                releaseLock.Wait(5000);
            }
        });

        try
        {
            Assert.True(lockHeld.Wait(2000));
            for (int i = 0; i < 10; i++)
            {
                engine.SetHardwareViewActive(true);
                engine.SetHardwareViewActive(false);
            }

            // CS-03: single-flight guard MUST dispatch at most 1 deferred cleanup task while lock is contended
            Assert.Equal(1, engine.HwCleanupDispatchedCountForTest);

            // Wait for the bounded TryEnter timeout to expire while lock is still held
            var sw = Stopwatch.StartNew();
            while (engine.HwCleanupInFlightForTest != 0 && sw.ElapsedMilliseconds < 2000)
                await Task.Delay(20);
            Assert.Equal(0, engine.HwCleanupInFlightForTest);
        }
        finally
        {
            releaseLock.Set();
            await holder;
        }

        // Once _hwSyncLock is released, a subsequent deactivation cleans up inline without dispatching a background task
        engine.SetHardwareViewActive(true);
        engine.SetHardwareViewActive(false);
        Assert.Equal(1, engine.HwCleanupDispatchedCountForTest);
    }

    [Fact]
    public async Task ProcessMetadataCache_AffinityOverride_SurvivesInFlightResolveAndPreResolveUpdate()
    {
        using var resolveEntered = new ManualResetEventSlim(false);
        using var releaseResolve = new ManualResetEventSlim(false);
        long nowMs = 1000;
        using var cache = new ProcessMetadataCache(
            capacity: 64,
            resolve: (pid, ct) =>
            {
                if (pid == 4001)
                {
                    resolveEntered.Set();
                    releaseResolve.Wait(3000);
                    // Simulate stale 0xFFFFF read before governance pinned it to 0x3FC3C.
                    return new ProcessMeta(@"C:\app\demo.exe", "Pub", "Desc", false, AffinityMask: 0xFFFFFUL);
                }
                return new ProcessMeta(@"C:\app\fast.exe", "Pub", "Desc", false, AffinityMask: 0x0UL);
            },
            now: () => nowMs,
            idleTimeoutMs: 200);

        // Case 1: Resolve starts with stale 0xFFFFF, governance updates to 0x3FC3C mid-flight -> MUST NOT revert to 0xFFFFF.
        Assert.Null(cache.GetOrSchedule(4001, 9001L));
        Assert.True(resolveEntered.Wait(2000));
        cache.UpdateCachedAffinityMask(4001, 9001L, 0x3FC3CUL);
        Assert.Equal(0x3FC3CUL, cache.TryGetKnownAffinityMask(4001, 9001L));
        releaseResolve.Set();

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000 && cache.TryGetCached(4001, 9001L) == null)
            await Task.Delay(15);
        var resolved1 = cache.TryGetCached(4001, 9001L);
        Assert.NotNull(resolved1);
        Assert.Equal(0x3FC3CUL, resolved1!.AffinityMask);
        Assert.Equal(0x3FC3CUL, cache.TryGetKnownAffinityMask(4001, 9001L));

        // Case 2: Update arrives BEFORE metadata is ever enqueued (e.g. ETW StartFast) -> immediately visible & preserved when resolved with 0.
        cache.UpdateCachedAffinityMask(4002, 9002L, 0x3FC3CUL);
        Assert.Equal(0x3FC3CUL, cache.TryGetKnownAffinityMask(4002, 9002L));
        Assert.Null(cache.GetOrSchedule(4002, 9002L));
        sw.Restart();
        while (sw.ElapsedMilliseconds < 2000 && cache.TryGetCached(4002, 9002L) == null)
            await Task.Delay(15);
        var resolved2 = cache.TryGetCached(4002, 9002L);
        Assert.NotNull(resolved2);
        Assert.Equal(0x3FC3CUL, resolved2!.AffinityMask);

        // Case 3: Subsequent update after cache hit updates _procCache immediately.
        cache.UpdateCachedAffinityMask(4001, 9001L, 0xC03C3UL);
        Assert.Equal(0xC03C3UL, cache.TryGetCached(4001, 9001L)!.AffinityMask);
    }

    [Fact]
    public void SystemTelemetryEngine_InspectProcess_WritesBackLiveAffinityToCacheAndLatestFrame()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        var frame = engine.SampleOnce(forceProcessScan: true);
        uint selfPid = (uint)Environment.ProcessId;
        var selfRow = frame.AllProcesses.FirstOrDefault(p => p.Pid == selfPid);
        Assert.NotNull(selfRow);

        Assert.True(Kernel32Api.GetProcessAffinityMask(Kernel32Api.GetCurrentProcess(), out nuint realMask, out _));
        // Poison cached affinity with a fake distinct mask, then verify InspectProcess heals it from live OS read.
        ulong fakeStaleMask = (ulong)realMask == 0x1UL ? 0x3UL : 0x1UL;
        engine.UpdateCachedProcessAffinity(selfPid, selfRow!.CreateTime, fakeStaleMask);
        Assert.Equal(fakeStaleMask, engine.GetLatestRawFrame()!.AllProcesses.First(p => p.Pid == selfPid).AffinityMask);

        var detail = engine.InspectProcess(selfPid, selfRow.CreateTime);
        Assert.NotNull(detail);
        Assert.Equal("ok", detail!.ReadReason);
        Assert.Equal((ulong)realMask, detail.AffinityMask);
        Assert.Equal((ulong)realMask, engine.GetLatestRawFrame()!.AllProcesses.First(p => p.Pid == selfPid).AffinityMask);
    }
}
