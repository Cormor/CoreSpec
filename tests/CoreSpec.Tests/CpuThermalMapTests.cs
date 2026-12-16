using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class CpuThermalMapTests
{
    private static readonly CoreTopologyInfo[] Cores =
    {
        new(0, 0, 1, CoreClusterType.Performance, "P0", 0),
        new(1, 0, 1, CoreClusterType.Performance, "P1", 0),
        new(2, 1, 1, CoreClusterType.Performance, "P2", 0),
        new(3, 1, 1, CoreClusterType.Performance, "P3", 0),
        new(4, 2, 0, CoreClusterType.Efficiency, "E0", 0),
        new(5, 3, 0, CoreClusterType.Efficiency, "E1", 0)
    };
    private static readonly CpuTopology Topology = new("CPU", 6, 4, true, 4, 2, 0, Cores);
    private static readonly CpuTelemetry Cpu = new("CPU", 6, 4, true, 4, 2, 0, null, 4, null, 0.24,
        3, 1, 0, 0, null, Cores.Select(c => new CoreSample(c.LogicalIndex, c.Label, c.Label[..1], 4,
            3, 1, 0, 0, null, null)).ToArray());
    private static readonly CpuThermalSnapshot Temperatures = new(61, new Dictionary<int, double> { [0] = 70 },
        "hwinfo", new Dictionary<string, double> { ["P0"] = 50, ["P1"] = 51, ["E0"] = 47, ["E1"] = 46 });

    [Fact]
    public void ClusterAddressesFollowPhysicalCoresAndSmtSiblings()
    {
        var map = new CpuThermalMap(Topology, 1);
        var cpu = map.Apply(Cpu, Temperatures);
        Assert.Equal(new double?[] { 50, 50, 51, 51, 47, 46 }, cpu.Cores.Select(c => c.TempC));
        Assert.Same(cpu, map.Apply(cpu, Temperatures));
        var next = map.Apply(cpu, Temperatures with { ClusterCoreTempsC = new Dictionary<string, double> { ["E1"] = 49 } });
        Assert.Equal(new double?[] { 70, 70, null, null, null, null }, next.Cores.Select(c => c.TempC));
        Assert.Null(Cpu.Cores[0].TempC);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void NoGroupIdentityKeepsPackageOnly(int groups)
    {
        var warm = new CpuThermalMap(Topology, 1).Apply(Cpu, Temperatures);
        var cpu = new CpuThermalMap(Topology, groups).Apply(warm, Temperatures);
        Assert.All(cpu.Cores, c => Assert.Null(c.TempC));
        Assert.Equal(61, cpu.PackageTempC);
        Assert.Equal("hwinfo", cpu.TempSource);
    }

    [Fact]
    public void UnknownCoreMapAndThermalZonesNeverPopulatePerThreadReadings()
    {
        var map = new CpuThermalMap(Topology with { PhysicalCoreCount = 0 }, 1);
        Assert.All(map.Apply(Cpu, Temperatures).Cores, c => Assert.Null(c.TempC));
        var valid = new CpuThermalMap(Topology, 1);
        var warm = valid.Apply(Cpu, Temperatures);
        var zone = valid.Apply(warm, Temperatures with { TempSource = "acpi_zone" });
        Assert.Equal(61, zone.PackageTempC);
        Assert.All(zone.Cores, c => Assert.Null(c.TempC));
    }
}
