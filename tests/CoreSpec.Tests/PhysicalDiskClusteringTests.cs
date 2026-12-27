using System.Buffers.Binary;
using System.Text;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class PhysicalDiskClusteringTests
{
    [Theory]
    [InlineData("0 C: F: W:", 0, new[] { "C:", "F:", "W:" })]
    [InlineData("1 D:", 1, new[] { "D:" })]
    [InlineData("12 e: g:", 12, new[] { "E:", "G:" })]
    public void ParsesValidPhysicalDiskInstances(string raw, int expectedIndex, string[] expectedLetters)
    {
        Assert.True(PdhTelemetryCollector.TryParsePhysicalDiskInstance(raw, out int idx, out var letters));
        Assert.Equal(expectedIndex, idx);
        Assert.Equal(expectedLetters, letters);
    }

    [Theory]
    [InlineData("_Total")]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0 C:\\Mount")]
    [InlineData("abc C:")]
    [InlineData("0 C: _Total")]
    public void RejectsNonMountedOrTotalPhysicalDiskInstances(string raw)
    {
        Assert.False(PdhTelemetryCollector.TryParsePhysicalDiskInstance(raw, out _, out _));
    }

    [Fact]
    public void DiskRateProjectionCachesBySingleBatchAndPreservesRawPhysicalMetrics()
    {
        var logical = new[]
        {
            new PdhLogicalDiskSample("C:", 10 * 1048576.0, 5 * 1048576.0, 100, 50, 0.004, 0.5, 40),
            new PdhLogicalDiskSample("F:", 20 * 1048576.0, 15 * 1048576.0, 200, 150, 0.008, 1.2, 60)
        };
        var physical = new[]
        {
            // Deliberately distinct from sum/average of C: and F: to prove no synthetic aggregation
            new PdhPhysicalDiskSample(0, "0 C: F:", new[] { "C:", "F:" },
                28 * 1048576.0, 18 * 1048576.0, 290, 190, 0.0055, 0.9, 52.4)
        };

        var batch1 = new PdhDiskBatch(logical, physical);
        var proj = new DiskRateProjection();

        var first = proj.Read(batch1);
        var second = proj.Read(batch1);
        Assert.Same(first, second);

        Assert.NotNull(first.PhysicalDisks);
        var p0 = Assert.Single(first.PhysicalDisks!);
        Assert.Equal(0, p0.DiskIndex);
        Assert.Equal("0 C: F:", p0.InstanceName);
        Assert.Equal(new[] { "C:", "F:" }, p0.DriveLetters);
        Assert.Equal(28.0, p0.ReadMbSec);
        Assert.Equal(18.0, p0.WriteMbSec);
        Assert.Equal(290.0, p0.ReadIops);
        Assert.Equal(190.0, p0.WriteIops);
        Assert.Equal(5.5, p0.AvgLatencyMs);
        Assert.Equal(0.9, p0.QueueDepth);
        Assert.Equal(52.4, p0.ActivePct);

        var batch2 = new PdhDiskBatch(logical, physical);
        Assert.NotSame(first, proj.Read(batch2));
    }

    [Fact]
    public void DiskDetailsMergesAndEmptyApplyStripsPhysicalDiskMetadata()
    {
        var batch = new PdhDiskBatch(
            new[]
            {
                new PdhLogicalDiskSample("C:", 1048576, 0, 10, 0, 0.002, 0.1, 10),
                new PdhLogicalDiskSample("F:", 2097152, 0, 20, 0, 0.003, 0.2, 15)
            },
            new[]
            {
                new PdhPhysicalDiskSample(0, "0 C: F:", new[] { "C:", "F:" },
                    3145728, 0, 30, 0, 0.0025, 0.25, 22)
            });

        var raw = new DiskRateProjection().Read(batch);
        var cap = new DriveCapacityCache(() => new Dictionary<string, DriveCapacity>(StringComparer.OrdinalIgnoreCase)
        {
            ["C:"] = new("System", 500.2, 200.1),
            ["F:"] = new("Games", 1500.3, 400.4)
        }).Read(0);

        var temps = new Dictionary<string, StorageDriveTempReading>(StringComparer.OrdinalIgnoreCase)
        {
            ["C:"] = new("C:", null, "unsupported", null, null, 0u, "WDS400T3X0C-00SJG0"),
            ["F:"] = new("F:", 46.0, "ok", 70.0, 82.0, 0u, "WDS400T3X0C-00SJG0")
        };

        var details = new DiskDetails(cap, temps);
        var warm = details.Apply(raw);

        Assert.Equal(0, warm.Drives[0].PhysicalDiskIndex);
        Assert.Equal("WDS400T3X0C-00SJG0", warm.Drives[0].PhysicalDiskName);

        var p0 = Assert.Single(warm.PhysicalDisks!);
        Assert.Equal("WDS400T3X0C-00SJG0", p0.Model);
        Assert.Equal(2000.5, p0.TotalGb);
        Assert.Equal(600.5, p0.FreeGb);
        Assert.Equal(46.0, p0.TempC);
        Assert.Equal("ok", p0.TempStatus);
        Assert.Equal(70.0, p0.TempWarningC);
        Assert.Equal(82.0, p0.TempCriticalC);

        // Idempotent reuse when unchanged
        Assert.Same(warm, details.Apply(warm));

        // Leaving hardware view strips both logical and physical metadata
        var stripped = DiskDetails.Empty.Apply(warm);
        Assert.Null(stripped.Drives[0].PhysicalDiskIndex);
        Assert.Equal("", stripped.Drives[0].PhysicalDiskName);
        var ps = Assert.Single(stripped.PhysicalDisks!);
        Assert.Equal("", ps.Model);
        Assert.Equal(0, ps.TotalGb);
        Assert.Equal(0, ps.FreeGb);
        Assert.Null(ps.TempC);
        Assert.Equal("unsupported", ps.TempStatus);
        Assert.Null(ps.TempWarningC);
        Assert.Null(ps.TempCriticalC);
        // Raw physical PDH rate remains untouched
        Assert.Equal(22, ps.ActivePct);
    }

    [Fact]
    public void CapacityOnlyFallbackGroupsByPhysicalDiskIndex()
    {
        var empty = new DiskTelemetry(null, null, null, null, null, Array.Empty<DiskDriveTelemetry>());
        var cap = new DriveCapacityCache(() => new Dictionary<string, DriveCapacity>(StringComparer.OrdinalIgnoreCase)
        {
            ["C:"] = new("OS", 200.0, 50.0),
            ["F:"] = new("Data", 300.0, 100.0),
            ["X:"] = new("Span", 400.0, 120.0)
        }).Read(0);

        var temps = new Dictionary<string, StorageDriveTempReading>(StringComparer.OrdinalIgnoreCase)
        {
            ["C:"] = new("C:", 41.0, "ok", 70, 80, 0u, "NVMe Model A"),
            ["F:"] = new("F:", 41.0, "ok", 70, 80, 0u, "NVMe Model A"),
            ["X:"] = new("X:", null, "unsupported", null, null, null, "")
        };

        var applied = new DiskDetails(cap, temps).Apply(empty);
        Assert.True(applied.CapacityOnly);
        Assert.Equal(3, applied.Drives.Count);
        var p = Assert.Single(applied.PhysicalDisks!);
        Assert.Equal(0, p.DiskIndex);
        Assert.Equal("NVMe Model A", p.Model);
        Assert.Equal(new[] { "C:", "F:" }, p.DriveLetters);
        Assert.Equal(500.0, p.TotalGb);
        Assert.Equal(150.0, p.FreeGb);
        Assert.Equal(41.0, p.TempC);
        Assert.Null(p.ActivePct);

        var cleared = DiskDetails.Empty.Apply(applied);
        Assert.False(cleared.CapacityOnly);
        Assert.Empty(cleared.Drives);
        Assert.Null(cleared.PhysicalDisks);
    }

    [Theory]
    [InlineData(null, "physical")]
    [InlineData("", "physical")]
    [InlineData("invalid", "physical")]
    [InlineData("PHYSICAL", "physical")]
    [InlineData("logical", "logical")]
    [InlineData(" Logical ", "logical")]
    public void WorkspaceDiskViewModeNormalizesCorrectly(string? input, string expected)
    {
        var ws = SettingsStore.NormalizeWorkspaceState(new WorkspaceState { DiskViewMode = input! });
        Assert.Equal(expected, ws.DiskViewMode);
    }

    [Fact]
    public void SingleDiskExtentRejectsMultiExtentDynamicVolumes()
    {
        byte[] buf = new byte[64];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), 4u);
        Assert.True(StorageTemperatureReader.TryParseSingleDiskExtent(buf, 32, out uint diskNum, out bool multi));
        Assert.Equal(4u, diskNum);
        Assert.False(multi);

        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), 4u);
        Assert.False(StorageTemperatureReader.TryParseSingleDiskExtent(buf, 56, out diskNum, out multi));
        Assert.Equal(0u, diskNum);
        Assert.True(multi);

        // Zero extent / truncated buffer
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 0u);
        Assert.False(StorageTemperatureReader.TryParseSingleDiskExtent(buf, 32, out _, out multi));
        Assert.False(multi);
        Assert.False(StorageTemperatureReader.TryParseSingleDiskExtent(buf, 16, out _, out multi));
        Assert.False(multi);
    }

    [Fact]
    public void ParsesStorageDeviceDescriptorModelSafely()
    {
        byte[] buf = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 40u); // Version
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 120u); // Size
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), 48u); // VendorIdOffset
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 64u); // ProductIdOffset

        Encoding.ASCII.GetBytes("WD  \0").CopyTo(buf, 48);
        Encoding.ASCII.GetBytes("WDS400T3X0C-00SJG0   \0").CopyTo(buf, 64);

        Assert.Equal("WD WDS400T3X0C-00SJG0", StorageTemperatureReader.TryParseDeviceDescriptorModel(buf, 128));

        // Out-of-bounds product offset is ignored gracefully
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 999u);
        Assert.Equal("WD", StorageTemperatureReader.TryParseDeviceDescriptorModel(buf, 128));

        // Truncated buffer returns empty string
        Assert.Equal("", StorageTemperatureReader.TryParseDeviceDescriptorModel(buf, 20));
    }

    [Fact]
    public void ReadDrives_ElevationRequired_Enters5MinCooldown_EvenOnForceRefresh()
    {
        long now = 10_000;
        int tempCalls = 0;
        var reader = new StorageTemperatureReader(
            clockMs: () => now,
            volumeResolver: _ => (true, 0u, false),
            tempQuery: _ =>
            {
                tempCalls++;
                return (null, "elevation_required", null, null, false);
            },
            modelQuery: _ => "NVMe Test");

        var r1 = reader.ReadDrives(new[] { "C:" }, forceRefresh: true);
        Assert.Equal("elevation_required", r1["C:"].TempStatus);
        Assert.Equal(1, tempCalls);

        // Within 5-minute cooldown (300_000ms), even forceRefresh=true MUST NOT re-issue IOCTL
        now += 10_000;
        var r2 = reader.ReadDrives(new[] { "C:" }, forceRefresh: true);
        Assert.Equal("elevation_required", r2["C:"].TempStatus);
        Assert.Equal(1, tempCalls);

        // After 300_000ms cooldown expires, probing resumes
        now = 10_000 + 300_001;
        var r3 = reader.ReadDrives(new[] { "C:" }, forceRefresh: true);
        Assert.Equal("elevation_required", r3["C:"].TempStatus);
        Assert.Equal(2, tempCalls);
    }

    [Fact]
    public void ReadDrives_TransientUnsupported_BacksOffExponentially_5s_30s_120s_300s()
    {
        long now = 100_000;
        int calls = 0;
        bool succeed = false;
        var reader = new StorageTemperatureReader(
            clockMs: () => now,
            volumeResolver: _ => (true, 0u, false),
            tempQuery: _ =>
            {
                calls++;
                return succeed
                    ? (42.0, "ok", 70.0, 80.0, false)
                    : (null, "unsupported", null, null, false);
            },
            modelQuery: _ => "USB-NVMe");

        long[] expectedBackoffs = { 5_000, 30_000, 120_000, 300_000 };
        for (int i = 0; i < expectedBackoffs.Length; i++)
        {
            reader.ReadDrives(new[] { "E:" }, forceRefresh: true);
            Assert.Equal(i + 1, calls);

            // 1ms before backoff expires -> skipped
            now += expectedBackoffs[i] - 1;
            reader.ReadDrives(new[] { "E:" }, forceRefresh: true);
            Assert.Equal(i + 1, calls);

            // At backoff expiry -> next probe allowed
            now += 1;
        }

        // One success immediately resets exponential backoff back to 5s on a subsequent failure
        succeed = true;
        var ok = reader.ReadDrives(new[] { "E:" }, forceRefresh: true);
        Assert.Equal("ok", ok["E:"].TempStatus);
        Assert.Equal(42.0, ok["E:"].TempC);
        Assert.Equal(5, calls);

        succeed = false;
        reader.ReadDrives(new[] { "E:" }, forceRefresh: true);
        Assert.Equal(6, calls);
        now += 5_000;
        reader.ReadDrives(new[] { "E:" }, forceRefresh: true);
        Assert.Equal(7, calls);
    }

    [Fact]
    public void ReadDrives_MultiPartitionSameDisk_SharesBackoffEntryAndClearCacheResets()
    {
        long now = 50_000;
        int tempCalls = 0;
        var reader = new StorageTemperatureReader(
            clockMs: () => now,
            volumeResolver: _ => (true, 0u, false),
            tempQuery: _ =>
            {
                tempCalls++;
                return (null, "unsupported", null, null, false);
            },
            modelQuery: _ => "SharedNVMe");

        var first = reader.ReadDrives(new[] { "C:", "D:" }, forceRefresh: true);
        Assert.Equal(1, tempCalls);
        Assert.Equal("unsupported", first["C:"].TempStatus);
        Assert.Equal("unsupported", first["D:"].TempStatus);
        Assert.Equal(0u, first["D:"].PhysicalDiskIndex);

        // Next call during 5s backoff skips probing for BOTH C: and D:
        now += 1_000;
        reader.ReadDrives(new[] { "D:" }, forceRefresh: true);
        Assert.Equal(1, tempCalls);

        // ClearCache clears all backoff state so probing resumes immediately
        reader.ClearCache();
        reader.ReadDrives(new[] { "C:" }, forceRefresh: true);
        Assert.Equal(2, tempCalls);
    }
}
