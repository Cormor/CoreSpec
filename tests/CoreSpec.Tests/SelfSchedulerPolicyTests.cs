using System.Buffers.Binary;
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

        // Multi-group hybrid with ALL E-cores in Group 1 (>= 4 E-cores) -> HardAffinity on Group 1
        var group1ECores = new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100, 0, 0),
            new CoreTopologyInfo(64, 64, 0, CoreClusterType.Efficiency, "E0", 2400, 400, 1, 0),
            new CoreTopologyInfo(65, 65, 0, CoreClusterType.Efficiency, "E1", 2400, 401, 1, 1),
            new CoreTopologyInfo(66, 66, 0, CoreClusterType.Efficiency, "E2", 2400, 402, 1, 2),
            new CoreTopologyInfo(67, 67, 0, CoreClusterType.Efficiency, "E3", 2400, 403, 1, 3),
        };
        var g1Hybrid = new CpuTopology("Group1 E-Cores Hybrid", 5, 5, true, 1, 4, 3.5, group1ECores);
        var g1Plan = SelfSchedulerPolicy.BuildAffinityPlan(g1Hybrid);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, g1Plan.Mode);
        Assert.Equal((ushort)1, g1Plan.Group);
        Assert.Equal(0b1111UL, g1Plan.HardMask);
        Assert.Equal(new uint[] { 400, 401, 402, 403 }, g1Plan.CpuSetIds);

        // Small E-core island (< 4 E-cores) -> auto-downgrade to soft CpuSetsFallback (zero hard lock)
        var tinyECores = new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3500, 100, 0, 0),
            new CoreTopologyInfo(1, 1, 1, CoreClusterType.Performance, "P1", 3500, 101, 0, 1),
            new CoreTopologyInfo(2, 2, 0, CoreClusterType.Efficiency, "E0", 2400, 200, 0, 2),
            new CoreTopologyInfo(3, 3, 0, CoreClusterType.Efficiency, "E1", 2400, 201, 0, 3),
        };
        var tinyPlan = SelfSchedulerPolicy.BuildAffinityPlan(new CpuTopology("Tiny E-Core Island", 4, 4, true, 2, 2, 3.5, tinyECores));
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.CpuSetsFallback, tinyPlan.Mode);
        Assert.Equal(0UL, tinyPlan.HardMask);
        Assert.Equal(new uint[] { 200, 201 }, tinyPlan.CpuSetIds);

        // 3-tier hybrid (P + E + LP-E): exclude lowest LP-E tier and keep regular E-cores only
        var threeTierCores = new[]
        {
            new CoreTopologyInfo(0, 0, 2, CoreClusterType.Performance, "P0", 4000, 100, 0, 0),
            new CoreTopologyInfo(1, 1, 2, CoreClusterType.Performance, "P1", 4000, 101, 0, 1),
            new CoreTopologyInfo(2, 2, 1, CoreClusterType.Efficiency, "E0", 2800, 200, 0, 2),
            new CoreTopologyInfo(3, 3, 1, CoreClusterType.Efficiency, "E1", 2800, 201, 0, 3),
            new CoreTopologyInfo(4, 4, 1, CoreClusterType.Efficiency, "E2", 2800, 202, 0, 4),
            new CoreTopologyInfo(5, 5, 1, CoreClusterType.Efficiency, "E3", 2800, 203, 0, 5),
            new CoreTopologyInfo(6, 6, 0, CoreClusterType.Efficiency, "E4", 1500, 300, 0, 6),
            new CoreTopologyInfo(7, 7, 0, CoreClusterType.Efficiency, "E5", 1500, 301, 0, 7),
        };
        var threeTierPlan = SelfSchedulerPolicy.BuildAffinityPlan(new CpuTopology("3-Tier P+E+LPE", 8, 8, true, 2, 6, 4.0, threeTierCores));
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, threeTierPlan.Mode);
        Assert.Equal((ushort)0, threeTierPlan.Group);
        Assert.Equal(0b111100UL, threeTierPlan.HardMask);
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, threeTierPlan.CpuSetIds);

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

                    // 8. Child/WebView2 handle pinning via ApplyAffinityToHandle (preferECores=true) locks to E-core hard mask
                    //    even if the process currently holds full sysMask (and returns EffectiveHardMask for cache sync).
                    var pinFromFull = SelfSchedulerPolicy.ApplyAffinityToHandle(self, plan, pinToECores: true);
                    Assert.Equal(SelfSchedulerPolicy.AffinityApplyStatus.Applied, pinFromFull.Status);
                    Assert.Equal(expectedEMask, pinFromFull.EffectiveHardMask);
                    Assert.True(Kernel32Api.GetProcessAffinityMask(self, out nuint afterPinFromFull, out _));
                    Assert.Equal(expectedEMask, (ulong)afterPinFromFull);

                    // 9. Re-applying when already pinned to E-cores is a terminal no-op that still reports EffectiveHardMask.
                    var pinAlreadyLocked = SelfSchedulerPolicy.ApplyAffinityToHandle(self, plan, pinToECores: true);
                    Assert.Equal(SelfSchedulerPolicy.AffinityApplyStatus.NoOpTerminal, pinAlreadyLocked.Status);
                    Assert.Equal(expectedEMask, pinAlreadyLocked.EffectiveHardMask);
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

    [Fact]
    public void BuildAffinityPlan_LunarLakeDisjointLlcDowngradesToCpuSetsFallback_WhileSharedLlcKeepsHardAffinity()
    {
        // 2-tier 4P + 4 LP-E sharing NO LLC with P-cores -> CpuSetsFallback
        var lunarSharedL2 = new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 4000, 100, 0, 0, LastLevelCacheIndex: 0),
            new CoreTopologyInfo(1, 1, 1, CoreClusterType.Performance, "P1", 4000, 101, 0, 1, LastLevelCacheIndex: 0),
            new CoreTopologyInfo(2, 2, 1, CoreClusterType.Performance, "P2", 4000, 102, 0, 2, LastLevelCacheIndex: 0),
            new CoreTopologyInfo(3, 3, 1, CoreClusterType.Performance, "P3", 4000, 103, 0, 3, LastLevelCacheIndex: 0),
            new CoreTopologyInfo(4, 4, 0, CoreClusterType.Efficiency, "E0", 2200, 200, 0, 4, LastLevelCacheIndex: 1),
            new CoreTopologyInfo(5, 5, 0, CoreClusterType.Efficiency, "E1", 2200, 201, 0, 5, LastLevelCacheIndex: 1),
            new CoreTopologyInfo(6, 6, 0, CoreClusterType.Efficiency, "E2", 2200, 202, 0, 6, LastLevelCacheIndex: 1),
            new CoreTopologyInfo(7, 7, 0, CoreClusterType.Efficiency, "E3", 2200, 203, 0, 7, LastLevelCacheIndex: 1),
        };
        var lunarPlan = SelfSchedulerPolicy.BuildAffinityPlan(new CpuTopology("Lunar Lake 4P+4LPE", 8, 8, true, 4, 4, 4.0, lunarSharedL2));
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.CpuSetsFallback, lunarPlan.Mode);
        Assert.Equal(0UL, lunarPlan.HardMask);
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, lunarPlan.CpuSetIds);

        // 2-tier 4P + 4 LP-E with per-core disjoint LLC indices -> CpuSetsFallback
        var lunarPerCoreLlc = lunarSharedL2.Select((c, idx) =>
            idx < 4 ? c : c with { LastLevelCacheIndex = (byte)(idx - 3) }).ToArray();
        var lunarPerCorePlan = SelfSchedulerPolicy.BuildAffinityPlan(new CpuTopology("Lunar Lake PerCore LLC", 8, 8, true, 4, 4, 4.0, lunarPerCoreLlc));
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.CpuSetsFallback, lunarPerCorePlan.Mode);
        Assert.Equal(0UL, lunarPerCorePlan.HardMask);

        // 2-tier 4P + 4E sharing LLC 0 (Alder/Raptor/Arrow Lake style) -> HardAffinity preserved
        var sharedLlc = lunarSharedL2.Select(c => c with { LastLevelCacheIndex = 0 }).ToArray();
        var sharedPlan = SelfSchedulerPolicy.BuildAffinityPlan(new CpuTopology("Shared LLC 4P+4E", 8, 8, true, 4, 4, 4.0, sharedLlc));
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, sharedPlan.Mode);
        Assert.Equal(0b11110000UL, sharedPlan.HardMask);
    }

    [Fact]
    public void BuildAffinityPlan_RetainsTransientlyParkedECores_ExcludesOnlyStaticRealTime()
    {
        static byte[] MakeCpuSetRecords(params (uint Id, byte EffClass, byte Flags)[] rows)
        {
            var buf = new byte[rows.Length * 32];
            for (int i = 0; i < rows.Length; i++)
            {
                var span = buf.AsSpan(i * 32, 32);
                BinaryPrimitives.WriteUInt32LittleEndian(span, 32);
                BinaryPrimitives.WriteUInt32LittleEndian(span[8..], rows[i].Id);
                BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 0);
                span[14] = (byte)i;
                span[15] = (byte)i;
                span[16] = 0;
                span[18] = rows[i].EffClass;
                span[19] = rows[i].Flags;
            }
            return buf;
        }

        // CS-01: 2P + 6E where 4 E-cores are dynamically Parked (0x01) at idle boot and 1 E-core is static RealTime (0x08).
        // Parked cores MUST remain in the affinity plan (5 usable E-cores >= 4 -> HardAffinity);
        // only static RealTime (id=205) is excluded.
        var plan8 = ProcessorGroupPlan.FromCounts(new[] { 8 }, 8);
        var idleBoot = CpuTopologyDetector.Build(
            "IdleBootParked",
            plan8,
            MakeCpuSetRecords(
                (100, 1, 0x00),
                (101, 1, 0x00),
                (200, 0, 0x01), // Dynamically Parked
                (201, 0, 0x01), // Dynamically Parked
                (202, 0, 0x01), // Dynamically Parked
                (203, 0, 0x01), // Dynamically Parked
                (204, 0, 0x00), // Active E
                (205, 0, 0x08)), // Static RealTime
            Array.Empty<PROCESSOR_POWER_INFORMATION>(),
            8);
        var excludedIds = CpuTopologyDetector.GetUnavailableAffinityCpuSetIds(idleBoot);
        Assert.Equal(new uint[] { 205 }, excludedIds.OrderBy(x => x));
        Assert.True(idleBoot.AffinityFilterSupported);

        var affPlan = SelfSchedulerPolicy.BuildAffinityPlan(idleBoot);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, affPlan.Mode);
        Assert.Equal(new uint[] { 200, 201, 202, 203, 204 }, affPlan.CpuSetIds);
        Assert.Equal(0b0111_1100UL, affPlan.HardMask);

        // If ALL E-cores are statically flagged RealTime, retain all E-cores safely (never empty set).
        var plan6 = ProcessorGroupPlan.FromCounts(new[] { 6 }, 6);
        var allRealTime = CpuTopologyDetector.Build(
            "AllRealTime",
            plan6,
            MakeCpuSetRecords(
                (100, 1, 0x00),
                (101, 1, 0x00),
                (200, 0, 0x08),
                (201, 0, 0x08),
                (202, 0, 0x08),
                (203, 0, 0x08)),
            Array.Empty<PROCESSOR_POWER_INFORMATION>(),
            6);
        var fallbackPlan = SelfSchedulerPolicy.BuildAffinityPlan(allRealTime);
        Assert.Equal(SelfSchedulerPolicy.SelfAffinityMode.HardAffinity, fallbackPlan.Mode);
        Assert.Equal(new uint[] { 200, 201, 202, 203 }, fallbackPlan.CpuSetIds);
    }

    [Fact]
    public void SetPreferEfficiencyCores_WhilePaused_RefreshesWebViewTreeAndCancelsPriorDelay()
    {
        using var engine = new SystemTelemetryEngine();
        using var policy = new SelfSchedulerPolicy(HybridTopology, preferEfficiencyCores: true);
        var dispatches = new List<(uint Pid, long Epoch, CancellationToken Token)>();
        policy.WebViewTreeDispatcherForTest = (pid, epoch, ct) => dispatches.Add((pid, epoch, ct));
        policy.AttachEngine(engine);

        engine.SetPaused(true);
        engine.SetOwnedWebViewBrowserPid(9876);
        Assert.Single(dispatches);
        Assert.Equal(9876u, dispatches[0].Pid);
        Assert.False(dispatches[0].Token.IsCancellationRequested);

        // Toggling preference while paused MUST dispatch a fresh WebView2 tree pass and cancel the prior pass token.
        policy.SetPreferEfficiencyCores(false);
        Assert.Equal(2, dispatches.Count);
        Assert.Equal(9876u, dispatches[1].Pid);
        Assert.True(dispatches[1].Epoch > dispatches[0].Epoch);
        Assert.True(dispatches[0].Token.IsCancellationRequested);
        Assert.False(dispatches[1].Token.IsCancellationRequested);

        // Dispose cancels the active WebView2 pass token immediately (releasing 2 MiB snapshot buffer).
        policy.Dispose();
        Assert.True(dispatches[1].Token.IsCancellationRequested);
    }

    [Fact]
    public void PruneOwnedEntries_StaleScanBeforeChildRecorded_DoesNotEvictNewChild()
    {
        using var policy = new SelfSchedulerPolicy(HybridTopology, preferEfficiencyCores: true);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        long tRecorded = t0 + 1000;
        var applied = new SelfSchedulerPolicy.AffinityApplyOutcome(
            SelfSchedulerPolicy.AffinityApplyStatus.Applied,
            EffectiveHardMask: 0b111111UL);
        var failed = new SelfSchedulerPolicy.AffinityApplyOutcome(
            SelfSchedulerPolicy.AffinityApplyStatus.Failed);

        Assert.True(policy.RecordChildOutcomeForTest(7001, 555001, isNvmlWorker: false, applied, recordedAtTicks: tRecorded));
        Assert.False(policy.RecordChildOutcomeForTest(7002, 555002, isNvmlWorker: false, failed, recordedAtTicks: tRecorded));

        // Older scan started before children were recorded (t0 < tRecorded) must NOT evict them.
        policy.PruneOwnedEntriesForTest(Array.Empty<ProcessEntry>(), scanStartTicks: t0);
        Assert.True(policy.IsChildAppliedForTest(7001, 555001));
        Assert.Equal(1, policy.GetChildFailureCountForTest(7002, 555002));

        // Newer scan started after children were recorded (tRecorded + 1) evicts exited children.
        policy.PruneOwnedEntriesForTest(Array.Empty<ProcessEntry>(), scanStartTicks: tRecorded + 1);
        Assert.False(policy.IsChildAppliedForTest(7001, 555001));
        Assert.Equal(0, policy.GetChildFailureCountForTest(7002, 555002));
    }

    [Fact]
    public void RecordChildOutcome_BoundedRetriesAndUnlockFailureLogging_ConvergeTerminally()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"corespec-sched-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var logger = new BoundedLogger(tempDir);
            using var policy = new SelfSchedulerPolicy(HybridTopology, preferEfficiencyCores: true, logger);
            var unlockFail = new SelfSchedulerPolicy.AffinityApplyOutcome(
                SelfSchedulerPolicy.AffinityApplyStatus.Failed,
                EffectiveHardMask: 0,
                UsedCpuSetsFallback: true,
                HardUnlockFailed: true,
                UnlockWin32Error: 5);

            Assert.False(policy.RecordChildOutcomeForTest(4242, 123456, isNvmlWorker: false, unlockFail));
            Assert.False(policy.RecordChildOutcomeForTest(4242, 123456, isNvmlWorker: false, unlockFail));
            Assert.True(policy.RecordChildOutcomeForTest(4242, 123456, isNvmlWorker: false, unlockFail));

            // Subsequent success on a different child converges immediately in 1 step.
            var success = new SelfSchedulerPolicy.AffinityApplyOutcome(
                SelfSchedulerPolicy.AffinityApplyStatus.Applied,
                EffectiveHardMask: 0b111111UL);
            Assert.True(policy.RecordChildOutcomeForTest(5252, 789012, isNvmlWorker: true, success));

            string logText = string.Join("\n", Directory.GetFiles(tempDir).Select(File.ReadAllText));
            Assert.Contains("hard-affinity unlock failed", logText);
            Assert.Contains("win32=5", logText);
            Assert.Contains("Giving up on child/WebView2 pid=4242", logText);
            Assert.Contains("Attempt 1/3", logText);
            Assert.DoesNotContain("Attempt 2/3", logText);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ExplorerQuoting_EscapesTrailingBackslashesAndRejectsUnsafePaths()
    {
        Assert.Equal("\"C:\\\\\"", ProcessController.QuoteWin32Argument(@"C:\"));
        Assert.Equal("\"C:\\Foo\\\\\"", ProcessController.QuoteWin32Argument(@"C:\Foo\"));
        Assert.Equal("\"C:\\Foo\\\\\\\\\"", ProcessController.QuoteWin32Argument(@"C:\Foo\\"));
        Assert.Equal("\"C:\\Program Files\\App\"", ProcessController.QuoteWin32Argument(@"C:\Program Files\App"));

        Assert.False(ProcessController.StartExplorerWithFullAffinity("", false, out int errEmpty));
        Assert.Equal(87, errEmpty);
        Assert.False(ProcessController.StartExplorerWithFullAffinity("C:\\Bad\"Path", false, out int errQuote));
        Assert.Equal(87, errQuote);
        Assert.False(ProcessController.StartExplorerWithFullAffinity("C:\\Bad\nPath", true, out int errCtrl));
        Assert.Equal(87, errCtrl);
    }

    [Fact]
    public void LogPlanSummary_ReportsUnifiedWebViewModeMatchingHostPlan()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"corespec-sched-planlog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var logger = new BoundedLogger(tempDir);
            using (var hybrid = new SelfSchedulerPolicy(BuildInterleavedArrowLakeTopology(), preferEfficiencyCores: true, logger))
            {
                using var engine = new SystemTelemetryEngine();
                hybrid.AttachEngine(engine);
            }
            using (var uniform = new SelfSchedulerPolicy(UniformTopology, preferEfficiencyCores: true, logger))
            {
                uniform.ApplyInitialSelfPolicy();
            }

            string logText = string.Join("\n", Directory.GetFiles(tempDir).Select(File.ReadAllText));
            Assert.Contains("hostMode=HardAffinity webViewMode=HardAffinity", logText);
            Assert.Contains("hostMode=None webViewMode=Default", logText);
            Assert.DoesNotContain("webViewMode=SoftCpuSets", logText);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
