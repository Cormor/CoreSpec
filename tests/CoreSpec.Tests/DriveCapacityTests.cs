using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class DriveCapacityTests
{
    private static Dictionary<string, DriveCapacity> Sample() =>
        new(StringComparer.OrdinalIgnoreCase) { ["F:"] = new("Data", 100, 22.3) };

    [Fact]
    public void EmptyAndInaccessibleVolumesAreThrottledAndDoNotReusePreviousDrive()
    {
        int calls = 0;
        var cache = new DriveCapacityCache(() => ++calls switch
        {
            1 => Sample(),
            2 => throw new IOException(),
            3 => new Dictionary<string, DriveCapacity>(),
            4 => throw new UnauthorizedAccessException(),
            _ => Sample()
        });
        var first = cache.Read(0);
        Assert.Equal("F:", Assert.Single(first.Names));
        Assert.Same(first, cache.Read(29_999));
        for (int step = 1; step <= 3; step++)
        {
            var unavailable = cache.Read(30_000 * step);
            Assert.Empty(unavailable.Names);
            Assert.Same(unavailable, cache.Read(30_000 * step + 29_999));
            Assert.Equal(step + 1, calls);
        }
        Assert.Single(cache.Read(120_000).Names);
        Assert.Single(first.Drives);
        Assert.Equal(5, calls);
    }

    [Fact]
    public async Task ConcurrentPreviewAndPeriodicRefreshShareOneRead()
    {
        int calls = 0;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var cache = new DriveCapacityCache(() =>
        {
            Interlocked.Increment(ref calls);
            started.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return Sample();
        });
        var preview = Task.Run(() => cache.Read(20));
        Assert.True(started.Wait(TimeSpan.FromSeconds(3)));
        var periodic = Task.Run(() => cache.Read(21));
        release.Set();
        Assert.Same(await preview, await periodic);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void DiskDetailsCanArriveWithoutTemperatureAndLeaveWithoutMutatingTheOriginalOrRates()
    {
        var row = new DiskDriveTelemetry("f:", "", 6, 7, 8, 9, 10, 11, 12, 0, 0, null);
        var disk = new DiskTelemetry(6, 7, 17, 10, 11, new[] { row, row with { Name = "X:" } });
        var details = new DiskDetails(new DriveCapacityCache(Sample).Read(0),
            new Dictionary<string, StorageDriveTempReading>());
        var withCapacity = details.Apply(disk);
        Assert.Equal("Data", withCapacity.Drives[0].Label);
        Assert.Equal(100, withCapacity.Drives[0].TotalGb);
        Assert.Equal(22.3, withCapacity.Drives[0].FreeGb);
        Assert.Null(withCapacity.Drives[0].TempC);
        Assert.Same(disk.Drives[1], withCapacity.Drives[1]);
        Assert.Same(withCapacity, details.Apply(withCapacity));
        var warm = (details with
        {
            Temperatures = new Dictionary<string, StorageDriveTempReading>(StringComparer.OrdinalIgnoreCase)
            {
                ["F:"] = new("F:", 59, "ok", 55, 70)
            }
        }).Apply(withCapacity);
        Assert.Equal(59d, warm.Drives[0].TempC);
        Assert.Equal(row, DiskDetails.Empty.Apply(warm).Drives[0]);
        Assert.Null(withCapacity.Drives[0].TempC);
        Assert.Equal(0, disk.Drives[0].TotalGb);
        Assert.Same(disk, DiskDetails.Empty.Apply(disk));
    }
}
