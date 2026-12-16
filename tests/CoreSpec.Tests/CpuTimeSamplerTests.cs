using System.Diagnostics;
using System.Text.Json;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;
using Counter = CoreSpec.Native.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION;

namespace CoreSpec.Tests;

public sealed class CpuTimeSamplerTests
{
    private static PdhSampleResult Pdh(double? utility = null, params double[] cores) =>
        new(utility, cores.Select((v, i) => (v, i)).ToDictionary(x => x.i, x => x.v),
            null, null, null, Array.Empty<PdhLogicalDiskSample>());

    private static CpuTimeSampler Sampler(params int[] groups)
    {
        var plan = ProcessorGroupPlan.FromCounts(groups, (uint)groups.Sum());
        var nominal = Enumerable.Range(0, groups.Sum())
            .Select(i => new PROCESSOR_POWER_INFORMATION { Number = (uint)i, MaxMhz = 4000 }).ToArray();
        return new(CpuTopologyDetector.Build("Demo", plan, Array.Empty<byte>(), nominal, 1));
    }

    [Theory]
    [InlineData(48, 48, 50)]
    [InlineData(64, 32, 33.3)]
    [InlineData(32, 32, 50)]
    [InlineData(64, 1, 1.5)]
    public void FullSecondGroupContributesToWholeMachine(int first, int second, double expected)
    {
        var sample = Sampler(first, second);
        int count = first + second;
        sample.Prime(count);
        Array.Fill(sample.Buffer, new Counter { IdleTime = 100, KernelTime = 100 }, 0, first);
        Array.Fill(sample.Buffer, new Counter { UserTime = 100 }, first, second);
        var cpu = sample.Measure(count, Pdh(75), true, 1);
        Assert.True(cpu.TimeAvailable);
        Assert.Equal(expected, cpu.TimePct);
        Assert.Equal(second, cpu.EquivCores);
        Assert.Equal(75, cpu.UtilityPct);
        Assert.Null(cpu.CurrentFreqGhz);
        Assert.Equal(0, cpu.Cores[first - 1].TotalPct);
        Assert.Equal(64, cpu.Cores[first].Index);
        Assert.Equal(100, cpu.Cores[first].TotalPct);
        Assert.Equal(count, cpu.Cores.Count);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(5, true)]
    [InlineData(2, false)]
    public void GapInvalidatesBothBaselinesAndDoesNotLeakAStalePrefix(int returned, bool smooth)
    {
        var sample = Sampler(2, 2);
        long step = Stopwatch.Frequency / 10;
        sample.Prime(4);
        Array.Fill(sample.Buffer, new Counter { UserTime = 100 });
        Assert.Equal(100, sample.Measure(4, Pdh(), smooth, step).TimePct);
        Assert.Equal(smooth ? 1 : 0, sample.WindowCount);

        Array.Fill(sample.Buffer, new Counter { UserTime = 200 }, 0, 2);
        var gap = sample.Measure(returned, Pdh(64), smooth, 2 * step);
        Assert.False(gap.TimeAvailable);
        Assert.Empty(gap.Cores);
        Assert.Equal(64, gap.UtilityPct);
        Assert.Null(CpuTimeSampler.ProcessUtilityScale(gap));
        Assert.Equal(0, sample.WindowCount);
        Array.Fill(sample.Buffer, new Counter { UserTime = 400 });
        var priming = sample.Measure(4, Pdh(), smooth, step * 3);
        Assert.False(priming.TimeAvailable);
        Assert.Empty(priming.Cores);
        Array.Fill(sample.Buffer, new Counter { UserTime = 400, KernelTime = 100, IdleTime = 100 });
        var idle = sample.Measure(4, Pdh(), smooth, step * 4);
        Assert.True(idle.TimeAvailable);
        Assert.Equal(0, idle.TimePct);
        Assert.Equal(4, idle.Cores.Count);
        Assert.Null(idle.UtilityPct);
        Assert.Null(CpuTimeSampler.ProcessUtilityScale(idle));
    }

    [Fact]
    public void PartialPrimeAndRepeatedCountersDoNotLookIdle()
    {
        var sample = Sampler(2);
        sample.Prime(1);
        Array.Fill(sample.Buffer, new Counter { UserTime = 100 });
        Assert.False(sample.Measure(2, Pdh(), false, 1).TimeAvailable);
        Assert.False(sample.Measure(2, Pdh(), false, 2).TimeAvailable);
        Array.Fill(sample.Buffer, new Counter { UserTime = 200 });
        Assert.True(sample.Measure(2, Pdh(), false, 3).TimeAvailable);
    }

    [Fact]
    public void FrequencyEstimateRequiresNominalAndAPositivePerformanceReading()
    {
        var sample = Sampler(2);
        sample.Prime(2);
        Array.Fill(sample.Buffer, new Counter { UserTime = 50, KernelTime = 50, IdleTime = 50 });
        var cpu = sample.Measure(2, Pdh(60, 1, 135), false, 1);
        Assert.Equal(0.04, cpu.Cores[0].FreqGhz);
        Assert.Equal(5.4, cpu.Cores[1].FreqGhz);
        Assert.Equal(2.72, cpu.CurrentFreqGhz);
        Assert.Equal(1.2, CpuTimeSampler.ProcessUtilityScale(cpu));
        Array.Fill(sample.Buffer, new Counter { UserTime = 100, KernelTime = 100, IdleTime = 100 });
        var partial = sample.Measure(2, Pdh(double.NaN, 50, 0), false, 2);
        Assert.Equal(2, partial.Cores[0].FreqGhz);
        Assert.Null(partial.Cores[1].FreqGhz);
        Assert.Null(partial.CurrentFreqGhz);
        Assert.Null(partial.UtilityPct);
        Assert.Null(CpuTimeSampler.ProcessUtilityScale(partial));
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.SerializeToElement(partial, options);
        Assert.True(json.GetProperty("timeAvailable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("utilityPct").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("currentFreqGhz").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("cores")[1].GetProperty("freqGhz").ValueKind);
    }

    [Fact]
    public void PdhInstancesRejectOverlappingIdentities()
    {
        var values = new Dictionary<int, double>();
        bool Add(string name, double value) => PdhTelemetryCollector.AddCorePerformance(values, name, value);
        Assert.True(Add("_Total", 4));
        Assert.True(Add("0,_Total", 30));
        Assert.True(Add("0,1", -1));
        Assert.Empty(values);
        Assert.True(Add("0,1", 1));
        Assert.Equal(1, values[1]);
        Assert.False(Add("1,0", 100));
        Assert.False(Add("-1", 100));
        Assert.False(Add("64", 100));
        Assert.False(Add("1", 80));
    }
}
