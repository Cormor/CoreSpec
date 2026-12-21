using System.Diagnostics;
using CoreSpec.Control;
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
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100, Group: 0, LogicalProcessorIndex: 0),
            new CoreTopologyInfo(1, 0, 1, CoreClusterType.Performance, "P1", 3500, 101, Group: 0, LogicalProcessorIndex: 1),
            new CoreTopologyInfo(2, 1, 0, CoreClusterType.Efficiency, "E0", 2400, 200, Group: 0, LogicalProcessorIndex: 2),
            new CoreTopologyInfo(3, 2, 0, CoreClusterType.Efficiency, "E1", 2400, 201, Group: 0, LogicalProcessorIndex: 3),
            new CoreTopologyInfo(4, 3, 0, CoreClusterType.Efficiency, "E2", 2400, 202, Group: 0, LogicalProcessorIndex: 4),
            new CoreTopologyInfo(5, 4, 0, CoreClusterType.Efficiency, "E3", 2400, 203, Group: 0, LogicalProcessorIndex: 5),
        });

    private static CpuTopology BuildInterleavedArrowLakeTopology()
    {
        var cores = new List<CoreTopologyInfo>(20);
        var eBits = new HashSet<int> { 2, 3, 4, 5, 10, 11, 12, 13, 14, 15, 16, 17 };
        int p = 0, e = 0;
        for (int i = 0; i < 20; i++)
        {
            bool isE = eBits.Contains(i);
            cores.Add(new CoreTopologyInfo(
                i, i, isE ? (byte)0 : (byte)1,
                isE ? CoreClusterType.Efficiency : CoreClusterType.Performance,
                isE ? $"E{e++}" : $"P{p++}",
                isE ? 2400u : 3900u,
                (uint)(256 + i),
                Group: 0,
                LogicalProcessorIndex: i));
        }
        return new CpuTopology("Core Ultra 7 265K Fixture", 20, 20, true, 8, 12, 3.9, cores);
    }

    private static readonly CpuTopology UniformTopology = new(
        "Uniform Test CPU", 4, 4, false, 0, 0, 3.0,
        new[]
        {
            new CoreTopologyInfo(0, 0, 0, CoreClusterType.Unified, "C0", 3000, 100, Group: 0, LogicalProcessorIndex: 0),
            new CoreTopologyInfo(1, 1, 0, CoreClusterType.Unified, "C1", 3000, 101, Group: 0, LogicalProcessorIndex: 1),
            new CoreTopologyInfo(2, 2, 0, CoreClusterType.Unified, "C2", 3000, 102, Group: 0, LogicalProcessorIndex: 2),
            new CoreTopologyInfo(3, 3, 0, CoreClusterType.Unified, "C3", 3000, 103, Group: 0, LogicalProcessorIndex: 3),
        });

    [Fact]
    public void BuildAffinityPlan_SingleGroupHybrid_ReturnsExactHardAffinityMask()
    {
        var plan = SelfSchedulerPolicy.BuildAffinityPlan(HybridTopology);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, plan.Mode);
        Assert.True(plan.IsSupported);
        Assert.Equal((ushort)0, plan.Group);
        Assert.Equal(0b111100UL, plan.HardMask);
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, plan.CpuSetIds);

        var arrow = SelfSchedulerPolicy.BuildAffinityPlan(BuildInterleavedArrowLakeTopology());
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, arrow.Mode);
        Assert.Equal((ushort)0, arrow.Group);
        Assert.Equal(0x3FC3CUL, arrow.HardMask);
        Assert.Equal(12, arrow.CpuSetIds.Length);
    }

    [Fact]
    public void BuildAffinityPlan_NonHybridAndMalformedAndDegraded_ReturnNone()
    {
        // Uniform CPU (no P/E)
        var uniform = SelfSchedulerPolicy.BuildAffinityPlan(UniformTopology);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.None, uniform.Mode);
        Assert.False(uniform.IsSupported);
        Assert.Equal(0UL, uniform.HardMask);
        Assert.Empty(uniform.CpuSetIds);

        // Null
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.None, SelfSchedulerPolicy.BuildAffinityPlan(null).Mode);

        // Malformed: claims heterogeneous but 0 E-cores
        var noECores = new CpuTopology("Bad0E", 2, 2, true, 2, 0, 3.0, new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100, 0, 0),
            new CoreTopologyInfo(1, 1, 1, CoreClusterType.Performance, "P1", 3500, 101, 0, 1),
        });
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.None, SelfSchedulerPolicy.BuildAffinityPlan(noECores).Mode);

        // Malformed: claims heterogeneous but 0 P-cores
        var noPCores = new CpuTopology("Bad0P", 2, 2, true, 0, 2, 2.4, new[]
        {
            new CoreTopologyInfo(0, 0, 0, CoreClusterType.Efficiency, "E0", 2400, 200, 0, 0),
            new CoreTopologyInfo(1, 1, 0, CoreClusterType.Efficiency, "E1", 2400, 201, 0, 1),
        });
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.None, SelfSchedulerPolicy.BuildAffinityPlan(noPCores).Mode);

        // Degraded fallback: CpuSetId == 0
        var degraded = new CpuTopology("Degraded", 4, 4, true, 2, 2, 3.0, new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 0, 0, 0),
            new CoreTopologyInfo(1, 1, 1, CoreClusterType.Performance, "P1", 3500, 0, 0, 1),
            new CoreTopologyInfo(2, 2, 0, CoreClusterType.Efficiency, "E0", 2400, 0, 0, 2),
            new CoreTopologyInfo(3, 3, 0, CoreClusterType.Efficiency, "E1", 2400, 0, 0, 3),
        });
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.None, SelfSchedulerPolicy.BuildAffinityPlan(degraded).Mode);
    }

    [Fact]
    public void BuildAffinityPlan_MultiGroupTopologies_HandledAccurately()
    {
        // Multi-group uniform (e.g. dual-socket EPYC/Xeon, 128 threads, no E/P) -> None
        var uniformCores = new List<CoreTopologyInfo>(128);
        for (int i = 0; i < 128; i++)
        {
            ushort g = (ushort)(i / 64);
            int lp = i % 64;
            uniformCores.Add(new CoreTopologyInfo(i, i, 0, CoreClusterType.Unified, $"C{i}", 3000, (uint)(1000 + i), g, lp));
        }
        var multiUniform = new CpuTopology("Dual Socket Uniform", 128, 128, false, 0, 0, 3.0, uniformCores);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.None, SelfSchedulerPolicy.BuildAffinityPlan(multiUniform).Mode);

        // Multi-group hybrid with E-cores split across group 0 and group 1 -> CpuSetsFallback
        var splitCores = new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100, 0, 0),
            new CoreTopologyInfo(1, 1, 0, CoreClusterType.Efficiency, "E0", 2400, 200, 0, 1),
            new CoreTopologyInfo(64, 64, 1, CoreClusterType.Performance, "P1", 3500, 300, 1, 0),
            new CoreTopologyInfo(65, 65, 0, CoreClusterType.Efficiency, "E1", 2400, 400, 1, 1),
        };
        var splitHybrid = new CpuTopology("Split Multi-Group Hybrid", 4, 4, true, 2, 2, 3.5, splitCores);
        var splitPlan = SelfSchedulerPolicy.BuildAffinityPlan(splitHybrid);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.CpuSetsFallback, splitPlan.Mode);
        Assert.Equal(0UL, splitPlan.HardMask);
        Assert.Equal(new uint[] { 200, 400 }, splitPlan.CpuSetIds);

        // Multi-group hybrid with ALL E-cores in Group 1 -> HardAffinity on Group 1
        var group1ECores = new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100, 0, 0),
            new CoreTopologyInfo(64, 64, 0, CoreClusterType.Efficiency, "E0", 2400, 400, 1, 0),
            new CoreTopologyInfo(65, 65, 0, CoreClusterType.Efficiency, "E1", 2400, 401, 1, 1),
        };
        var g1Hybrid = new CpuTopology("Group1 E-Cores Hybrid", 3, 3, true, 1, 2, 3.5, group1ECores);
        var g1Plan = SelfSchedulerPolicy.BuildAffinityPlan(g1Hybrid);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, g1Plan.Mode);
        Assert.Equal((ushort)1, g1Plan.Group);
        Assert.Equal(0b11UL, g1Plan.HardMask);
        Assert.Equal(new uint[] { 400, 401 }, g1Plan.CpuSetIds);

        // Multi-group hybrid with one invalid CpuSetId == 0 -> None (reject partial set)
        var partialInvalid = new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100, 0, 0),
            new CoreTopologyInfo(1, 1, 0, CoreClusterType.Efficiency, "E0", 2400, 200, 0, 1),
            new CoreTopologyInfo(65, 65, 0, CoreClusterType.Efficiency, "E1", 2400, 0, 1, 1),
        };
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.None,
            SelfSchedulerPolicy.BuildAffinityPlan(new CpuTopology("PartialInvalid", 3, 3, true, 1, 2, 3.5, partialInvalid)).Mode);
    }

    [Fact]
    public void ResolveEffectiveHardMask_IntersectsAndDetectsZeroIntersection()
    {
        Assert.Equal(0x3FC3CUL, SelfSchedulerPolicy.ResolveEffectiveHardMask(0x3FC3CUL, 0xFFFFFUL));
        Assert.Equal(0x0003CUL, SelfSchedulerPolicy.ResolveEffectiveHardMask(0x3FC3CUL, 0x000FFUL));
        Assert.Equal(0UL, SelfSchedulerPolicy.ResolveEffectiveHardMask(0x3FC3CUL, 0xC03C3UL));
    }

    [Fact]
    public void ExtractEfficiencyCpuSetIds_HybridVsUniform()
    {
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, SelfSchedulerPolicy.ExtractEfficiencyCpuSetIds(HybridTopology));
        Assert.Empty(SelfSchedulerPolicy.ExtractEfficiencyCpuSetIds(UniformTopology));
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
        Assert.Equal(expectedUseECores, actual.ApplyEfficiencyAffinity);
        Assert.Equal(expectedPriority, actual.PriorityClass);
        Assert.Equal(expectedEcoQoS, actual.EcoQoS);
    }

    [Fact]
    public void LiveHost_HardAffinityPinUnlockAndUniformNoOp_WorkEndToEnd()
    {
        if (!OperatingSystem.IsWindows()) return;
        IntPtr self = Kernel32Api.GetCurrentProcess();
        Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint origProcMask, out nuint sysMask));
        uint origPriority = Kernel32Api.GetPriorityClass(self);

        var live = CpuTopologyDetector.Detect();
        var plan = SelfSchedulerPolicy.BuildAffinityPlan(live);

        try
        {
            // 1. Uniform/non-hybrid policy must perform ZERO hard-affinity mutation even when prefer=true.
            using (var uniformPolicy = new SelfSchedulerPolicy(UniformTopology, preferEfficiencyCores: true))
            {
                Assert.False(uniformPolicy.HasEfficiencyCores);
                uniformPolicy.ApplyInitialSelfPolicy();
                uniformPolicy.ApplyToNewChildHandle(self);
                Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint afterUniform, out _));
                Assert.Equal(origProcMask, afterUniform);
            }

            if (plan.Mode == SelfSchedulerPolicy.SelfAffinityMode.HardAffinity)
            {
                ulong expectedEMask = SelfSchedulerPolicy.ResolveEffectiveHardMask(plan.HardMask, (ulong)sysMask);
                if (expectedEMask != 0)
                {
                    // 2. Pin self via SelfSchedulerPolicy -> hard affinity mask must equal E-core mask exactly.
                    using (var policy = new SelfSchedulerPolicy(live, preferEfficiencyCores: true))
                    {
                        policy.ApplyInitialSelfPolicy();
                        Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint pinnedMask, out _));
                        Assert.Equal(expectedEMask, (ulong)pinnedMask);

                        // 3. Toggle OFF -> restores full sysMask.
                        policy.SetPreferEfficiencyCores(false);
                        Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint unlockedMask, out _));
                        Assert.Equal((ulong)sysMask, (ulong)unlockedMask);

                        // 4. Toggle back ON -> re-pins E-core mask.
                        policy.SetPreferEfficiencyCores(true);
                        Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint repinnedMask, out _));
                        Assert.Equal(expectedEMask, (ulong)repinnedMask);
                    }

                    // 5. onlyUnlockIfMatchesECoreMask: unlocks inherited E-core mask...
                    var unlockInherited = SelfSchedulerPolicy.ApplyAffinityToHandle(
                        self, plan, pinToECores: false, onlyUnlockIfMatchesECoreMask: true);
                    Assert.Equal(SelfSchedulerPolicy.AffinityApplyStatus.Applied, unlockInherited.Status);
                    Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint afterInheritUnlock, out _));
                    Assert.Equal((ulong)sysMask, (ulong)afterInheritUnlock);

                    // 6. ...but preserves user custom mask (e.g. start /affinity) untouched.
                    ulong customMask = (ulong)sysMask & ~expectedEMask;
                    if (customMask == 0) customMask = 1UL;
                    ulong singleBit = customMask & (0UL - customMask);
                    Assert.True(Kernel32Api.SetProcessAffinityMask(self, (nuint)singleBit));
                    var preserveCustom = SelfSchedulerPolicy.ApplyAffinityToHandle(
                        self, plan, pinToECores: false, onlyUnlockIfMatchesECoreMask: true);
                    Assert.Equal(SelfSchedulerPolicy.AffinityApplyStatus.NoOpTerminal, preserveCustom.Status);
                    Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint afterCustom, out _));
                    Assert.Equal(singleBit, (ulong)afterCustom);

                    // 7. ResetProcessAffinityToSystemMask restores full sysMask.
                    Assert.True(ProcessController.ResetProcessAffinityToSystemMask(self));
                    Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint afterReset, out _));
                    Assert.Equal((ulong)sysMask, (ulong)afterReset);
                }
            }
        }
        finally
        {
            Kernel32Api.SetProcessAffinityMask(self, origProcMask);
            SelfSchedulerPolicy.ApplyCpuSetsToHandle(self, null);
            if (origPriority != 0) Kernel32Api.SetPriorityClass(self, origPriority);
            var power = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeConstants.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = NativeConstants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = 0
            };
            Kernel32Api.SetProcessInformation(self, NativeConstants.ProcessPowerThrottling, ref power,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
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
