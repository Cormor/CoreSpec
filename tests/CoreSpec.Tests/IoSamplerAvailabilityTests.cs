using CoreSpec.Telemetry;
using CoreSpec.Native;
using System.Runtime.InteropServices;
using Xunit;

namespace CoreSpec.Tests;

public sealed class IoSamplerAvailabilityTests
{
    private static readonly PdhLogicalDiskSample Idle = new("F:", 0, 0, 0, 0, 0, 0, 0);

    [Fact]
    public void CounterStatusSeparatesExistingDriveWithNoReadingFromRemovedDrive()
    {
        IntPtr name = Marshal.StringToHGlobalUni("F:");
        try
        {
            var values = new List<double>();
            var missing = new List<string>();
            void Visit(uint status, double value) =>
                PdhTelemetryCollector.VisitCounter(new PDH_FMT_COUNTERVALUE_ITEM_DOUBLE
                    { szName = name, CStatus = status, DoubleValue = value },
                    (_, rate) => values.Add(rate), missing.Add);
            Visit(NativeConstants.PDH_CSTATUS_NO_INSTANCE, 999);
            Assert.Empty(missing);
            Visit(NativeConstants.PDH_CSTATUS_INVALID_DATA, 999);
            Visit(NativeConstants.PDH_CALC_NEGATIVE_VALUE, -1);
            Visit(NativeConstants.PDH_CSTATUS_NEW_DATA, double.NaN);
            Assert.Equal(new[] { "F:", "F:", "F:" }, missing);
            Visit(NativeConstants.PDH_CSTATUS_VALID_DATA, 0);
            Visit(NativeConstants.PDH_CSTATUS_NEW_DATA, 1.5);
            Assert.Equal(new[] { 0d, 1.5 }, values);
        }
        finally { Marshal.FreeHGlobal(name); }
    }

    [Fact]
    public void DiskRatesAreCachedByBatchNotByDriveOrTime()
    {
        var counter = new DiskRateProjection();
        var rows = new[] { Idle with { ReadBytesSec = 2 * 1048576 } };
        var busy = counter.Read(rows);
        for (int i = 0; i < 20; i++) Assert.Same(busy, counter.Read(rows));
        var missing = counter.Read(Array.Empty<PdhLogicalDiskSample>());
        Assert.Null(missing.TotalReadMbSec);
        Assert.Null(missing.TotalWriteMbSec);
        Assert.Null(missing.TotalIops);
        Assert.Null(missing.MaxLatencyMs);
        Assert.Null(missing.TotalQueueDepth);
        Assert.Empty(missing.Drives);
        var zero = counter.Read(new[] { Idle });
        Assert.Equal(0d, zero.TotalReadMbSec);
        Assert.Equal(0d, zero.MaxLatencyMs);
        Assert.Equal(0d, zero.TotalIops);
        Assert.Equal(2d, busy.TotalReadMbSec);
        Assert.Equal(2d, Assert.Single(busy.Drives).ReadMbSec);
    }

    [Fact]
    public void IncompleteDiskCountersAffectOnlyTheirOwnSums()
    {
        var incomplete = Idle with { WriteBytesSec = null, ReadIops = null, AvgSecPerTransfer = null, DiskTimePct = null };
        var active = Idle with { DriveName = "G:", ReadBytesSec = 5 * 1048576, WriteBytesSec = 3 * 1048576,
            ReadIops = 11, WriteIops = 14, AvgSecPerTransfer = .125, QueueLength = 1.25 };
        var counter = new DiskRateProjection();
        var disk = counter.Read(new[] { incomplete, active });
        Assert.Equal(5d, disk.TotalReadMbSec);
        Assert.Null(disk.TotalWriteMbSec);
        Assert.Null(disk.TotalIops);
        Assert.Equal(125d, disk.MaxLatencyMs);
        Assert.Equal(1.25d, disk.TotalQueueDepth);
        Assert.Null(disk.Drives[0].ActivePct);
        Assert.Equal(3d, disk.Drives[1].WriteMbSec);
        Assert.Null(counter.Read(new[] { incomplete }).MaxLatencyMs);
    }

    [Fact]
    public void CapacityCanStandAloneWithoutResurrectingAnOldDrive()
    {
        var snapshot = new DriveCapacityCache.Snapshot(new Dictionary<string, DriveCapacity>
            { ["F:"] = new("Data", 100, 42) });
        var details = DiskDetails.Empty with { Capacity = snapshot };
        var counter = new DiskRateProjection();
        var raw = counter.Read(Array.Empty<PdhLogicalDiskSample>());
        var preview = details.Apply(raw);
        var row = Assert.Single(preview.Drives);
        Assert.Equal("Data", row.Label);
        Assert.Equal(42, row.FreeGb);
        Assert.Null(row.ReadMbSec);
        Assert.Null(Assert.Single(details.Apply(preview).Drives).ActivePct);
        Assert.Empty(raw.Drives);
        Assert.Empty(DiskDetails.Empty.Apply(preview).Drives);
        var next = details.Apply(counter.Read(new[] { Idle with { DriveName = "G:" } }));
        Assert.Equal("G:", Assert.Single(next.Drives).Name);
        Assert.Equal(0, next.Drives[0].TotalGb);
    }

    [Fact]
    public void NoInterfaceBecomesZeroOnlyAfterTwoSuccessfulAdjacentTables()
    {
        var counters = new NetworkTelemetryCollector.AdapterCounters();
        var offline = new NetworkTelemetryCollector.RateSum();
        counters.BeginScan(false);
        Assert.Null(offline.Read(counters.CompleteTable()).Down);
        counters.BeginScan(false);
        var zero = offline.Read(counters.CompleteTable());
        Assert.Equal(0d, zero.Down);
        Assert.Equal(0d, zero.Up);
        Assert.False(zero.Measured); // Do not train a physical NIC baseline on offline periods.
        counters.BeginScan(false); // Query failed; no CompleteTable.
        counters.BeginScan(false);
        Assert.Null(offline.Read(counters.CompleteTable()).Down);
        counters.BeginScan(true);
        Assert.Null(offline.Read(counters.CompleteTable()).Down);
        counters.BeginScan(false);
        Assert.Equal(0d, offline.Read(counters.CompleteTable()).Down);
    }

    [Fact]
    public void NewAdapterInvalidatesOnlyItsGroupAndNeverHidesAMeasuredZero()
    {
        var physical = new NetworkTelemetryCollector.RateSum();
        var local = new NetworkTelemetryCollector.RateSum();
        local.Add(true, 0, 0);
        physical.Add(true, 4.5, 1);
        Assert.Equal(4.5, physical.Read(true).Down);
        physical.Add(false, 0, 0);
        Assert.Null(physical.Read(true).Down);
        Assert.Null(physical.Read(true).Up);
        Assert.False(physical.Read(true).Measured);
        Assert.True(local.Read(true).Measured);
        Assert.Equal(0d, local.Read(true).Down);
    }

    [Fact]
    public void InitialInterfaceSnapshotHasTotalsButNoRates()
    {
        using var net = new NetworkTelemetryCollector();
        var fresh = net.CollectAdapters(1);
        Assert.Null(fresh.PhysicalDownMbps);
        Assert.Null(fresh.LoopbackUpMbps);
        Assert.All(fresh.Adapters, a =>
        {
            Assert.Null(a.DownMbps);
            Assert.Null(a.UpMbps);
            Assert.Equal(0, a.TotalDownMb);
        });
        var rebased = net.CollectAdapters(1, false, true, out bool measured);
        Assert.False(measured);
        Assert.Null(rebased.PhysicalUpMbps);
        Assert.Null(rebased.LoopbackDownMbps);
    }
}
