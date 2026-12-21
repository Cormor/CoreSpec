using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class SelfSchedulerPolicyTests
{
    private static readonly CpuTopology HybridTopology = new(
        "Hybrid Test CPU", 6, 4, true, 2, 4, 3.0,
        new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100),
            new CoreTopologyInfo(1, 0, 1, CoreClusterType.Performance, "P1", 3500, 101),
            new CoreTopologyInfo(2, 1, 0, CoreClusterType.Efficiency, "E0", 2400, 200),
            new CoreTopologyInfo(3, 2, 0, CoreClusterType.Efficiency, "E1", 2400, 201),
            new CoreTopologyInfo(4, 3, 0, CoreClusterType.Efficiency, "E2", 2400, 202),
            new CoreTopologyInfo(5, 4, 0, CoreClusterType.Efficiency, "E3", 2400, 203),
        });

    private static readonly CpuTopology UniformTopology = new(
        "Uniform Test CPU", 4, 4, false, 0, 0, 3.0,
        new[]
        {
            new CoreTopologyInfo(0, 0, 0, CoreClusterType.Unified, "C0", 3000, 100),
            new CoreTopologyInfo(1, 1, 0, CoreClusterType.Unified, "C1", 3000, 101),
            new CoreTopologyInfo(2, 2, 0, CoreClusterType.Unified, "C2", 3000, 102),
            new CoreTopologyInfo(3, 3, 0, CoreClusterType.Unified, "C3", 3000, 103),
        });

    [Fact]
    public void ExtractEfficiencyCpuSetIds_HybridVsUniform()
    {
        var hybridIds = SelfSchedulerPolicy.ExtractEfficiencyCpuSetIds(HybridTopology);
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, hybridIds);

        var uniformIds = SelfSchedulerPolicy.ExtractEfficiencyCpuSetIds(UniformTopology);
        Assert.Empty(uniformIds);
    }

    [Theory]
    [InlineData(true, true, true, false, true, NativeConstants.NORMAL_PRIORITY_CLASS, false)]
    [InlineData(true, true, true, true, true, NativeConstants.NORMAL_PRIORITY_CLASS, false)]
    [InlineData(true, true, false, true, true, NativeConstants.BELOW_NORMAL_PRIORITY_CLASS, false)]
    [InlineData(true, true, false, false, true, NativeConstants.BELOW_NORMAL_PRIORITY_CLASS, true)]
    [InlineData(true, false, false, false, false, NativeConstants.BELOW_NORMAL_PRIORITY_CLASS, true)]
    [InlineData(false, true, false, false, false, NativeConstants.BELOW_NORMAL_PRIORITY_CLASS, true)]
    [InlineData(false, true, true, true, false, NativeConstants.NORMAL_PRIORITY_CLASS, false)]
    public void DecideSelfState_MatchesTierAndPreferenceMatrix(
        bool hasECores, bool preferECores, bool interactive, bool probeActive,
        bool expectedUseECores, uint expectedPriority, bool expectedEcoQoS)
    {
        var actual = SelfSchedulerPolicy.DecideSelfState(hasECores, preferECores, interactive, probeActive);
        Assert.Equal(expectedUseECores, actual.ApplyEfficiencyCpuSets);
        Assert.Equal(expectedPriority, actual.PriorityClass);
        Assert.Equal(expectedEcoQoS, actual.EcoQoS);
    }

    [Fact]
    public void ApplyCpuSetsToCurrentProcess_AndClear_SucceedsSafelyOnLiveHost()
    {
        if (!OperatingSystem.IsWindows()) return;
        var live = CpuTopologyDetector.Detect();
        var eCoreIds = SelfSchedulerPolicy.ExtractEfficiencyCpuSetIds(live);
        IntPtr self = Kernel32Api.GetCurrentProcess();
        try
        {
            if (eCoreIds.Length > 0)
            {
                Assert.True(SelfSchedulerPolicy.ApplyCpuSetsToHandle(self, eCoreIds));
                Assert.True(Kernel32Api.GetProcessDefaultCpuSets(self, eCoreIds, (uint)eCoreIds.Length, out uint required));
                Assert.Equal((uint)eCoreIds.Length, required);
            }
        }
        finally
        {
            Assert.True(SelfSchedulerPolicy.ApplyCpuSetsToHandle(self, null));
        }
    }

    [Fact]
    public void ActiveChildCpuSetIds_FollowsPreferEfficiencyCoresSetting()
    {
        using var policy = new SelfSchedulerPolicy(HybridTopology, preferEfficiencyCores: true);
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, policy.GetActiveChildCpuSetIds());
        policy.SetPreferEfficiencyCores(false);
        Assert.Null(policy.GetActiveChildCpuSetIds());
        policy.SetPreferEfficiencyCores(true);
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, policy.GetActiveChildCpuSetIds());
    }
}
