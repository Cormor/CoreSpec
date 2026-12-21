using System.Diagnostics;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class GovernancePerfOptimizationTests
{
    [Fact]
    public void NeedsForegroundHook_OnlyEnabledWhenProBalanceOrSmartTrimExcludesForeground()
    {
        var cfg = new GovernanceConfig { MasterEnabled = false };
        Assert.False(ProcessGovernanceEngine.NeedsForegroundHook(cfg));

        cfg.MasterEnabled = true;
        cfg.ProBalance.Enabled = false;
        cfg.SmartTrim.Enabled = false;
        Assert.False(ProcessGovernanceEngine.NeedsForegroundHook(cfg));

        cfg.ProBalance.Enabled = true;
        cfg.ProBalance.ExcludeForeground = false;
        Assert.False(ProcessGovernanceEngine.NeedsForegroundHook(cfg));

        cfg.ProBalance.ExcludeForeground = true;
        Assert.True(ProcessGovernanceEngine.NeedsForegroundHook(cfg));

        cfg.ProBalance.Enabled = false;
        cfg.SmartTrim.Enabled = true;
        cfg.SmartTrim.ExcludeForeground = true;
        Assert.True(ProcessGovernanceEngine.NeedsForegroundHook(cfg));
    }

    [Fact]
    public void ComputeScanIntervalMs_SlowsTo3000OnlyForPurePermanentRulesWithActiveProcStart()
    {
        var cfg = new GovernanceConfig { MasterEnabled = true };
        cfg.ProBalance.Enabled = false;
        cfg.SmartTrim.Enabled = false;
        cfg.Rules.Add(new ProcessRule { Id = "static-1", Enabled = true, MatchMode = "name", Pattern = "foo.exe", CpuPriority = "below_normal" });

        Assert.Equal(2000, GovernanceSession.ComputeScanIntervalMs(cfg, procStartActive: false));
        Assert.Equal(3000, GovernanceSession.ComputeScanIntervalMs(cfg, procStartActive: true));

        // Disallowed requires polling because StartFast() does not enforce Disallowed.
        cfg.Rules[0] = cfg.Rules[0] with { Disallowed = true };
        Assert.Equal(2000, GovernanceSession.ComputeScanIntervalMs(cfg, procStartActive: true));
        cfg.Rules[0] = cfg.Rules[0] with { Disallowed = false };

        cfg.Rules[0] = cfg.Rules[0] with { KeepRunning = true };
        Assert.Equal(2000, GovernanceSession.ComputeScanIntervalMs(cfg, procStartActive: true));
        cfg.Rules[0] = cfg.Rules[0] with { KeepRunning = false };

        cfg.ProBalance.Enabled = true;
        Assert.Equal(2000, GovernanceSession.ComputeScanIntervalMs(cfg, procStartActive: true));
        cfg.ProBalance.Enabled = false;

        cfg.CpuLimiterRules.Add(new CpuLimiterRule { Id = "l1", Enabled = true, MatchMode = "name", Pattern = "bar.exe" });
        Assert.Equal(2000, GovernanceSession.ComputeScanIntervalMs(cfg, procStartActive: true));
    }

    [Fact]
    public void CompiledGovernanceRuleSet_PrecomputesAggregateOrInstanceCountFlag()
    {
        var cfg = new GovernanceConfig { MasterEnabled = true };
        cfg.Rules.Add(new ProcessRule { Id = "r1", Enabled = true, MatchMode = "name", Pattern = "a.exe", CpuPriority = "idle" });
        Assert.False(new CompiledGovernanceRuleSet(cfg).HasAggregateOrInstanceCountRules);

        cfg.Rules.Add(new ProcessRule { Id = "r2", Enabled = true, MatchMode = "name", Pattern = "b.exe", MaxInstances = 2 });
        Assert.True(new CompiledGovernanceRuleSet(cfg).HasAggregateOrInstanceCountRules);
    }

    [Fact]
    public void GovernanceControlAdapter_CachesVerifiedPath_WithPruneAndInvalidate()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 10 127.0.0.1 >nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        });
        Assert.NotNull(child);
        try
        {
            long ct = 0;
            IntPtr h = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)child!.Id);
            Assert.NotEqual(IntPtr.Zero, h);
            try
            {
                Assert.True(Kernel32Api.GetProcessTimes(h, out var ft, out _, out _, out _));
                ct = ft.ToInt64();
            }
            finally { Kernel32Api.CloseHandle(h); }

            var ctrl = new ProcessController(new SuspendedLedgerStore(), new BoundedLogger());
            var adapter = new GovernanceControlAdapter(ctrl);
            string? path1 = adapter.TryQueryVerifiedExePath((uint)child.Id, ct, allowCrossScope: false);
            Assert.NotNull(path1);
            Assert.EndsWith("cmd.exe", path1!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, adapter.VerifiedPathCacheCountForTest);

            // Second lookup hits cache cleanly.
            string? path2 = adapter.TryQueryVerifiedExePath((uint)child.Id, ct, allowCrossScope: false);
            Assert.Equal(path1, path2);

            // Prune keeps alive entry, drops dead entry.
            adapter.PruneVerifiedPathCache(new HashSet<(uint, long)> { ((uint)child.Id, ct) });
            Assert.Equal(1, adapter.VerifiedPathCacheCountForTest);

            adapter.PruneVerifiedPathCache(new HashSet<(uint, long)>());
            Assert.Equal(0, adapter.VerifiedPathCacheCountForTest);

            // Re-query & invalidate.
            Assert.NotNull(adapter.TryQueryVerifiedExePath((uint)child.Id, ct, allowCrossScope: false));
            Assert.Equal(1, adapter.VerifiedPathCacheCountForTest);
            adapter.InvalidateVerifiedPathCache();
            Assert.Equal(0, adapter.VerifiedPathCacheCountForTest);
        }
        finally
        {
            try { if (!child!.HasExited) child.Kill(); } catch { }
        }
    }
}
