using Xunit;

namespace CoreSpec.Tests;

// Reuse the synthetic clock, process adapter, action log and isolated ledger.
public sealed partial class GovernanceEngineTests
{
    [Theory]
    [InlineData("cpu_pct")]
    [InlineData("io_mb_sec")]
    public void PendingRatesInterruptWatchdogBreachAndLowRecovery(string metric)
    {
        _config.WatchdogRules.Add(Watch("lower_io", metric));
        var busy = Row() with { IoReadMbSec = 6, IoWriteMbSec = 4 };
        var quiet = Row() with { CpuPct = 0 };
        var pending = quiet with { RatesPending = true };
        Frame(rows: new[] { busy });
        Frame(2000, rows: new[] { busy with { RatesPending = true } });
        Frame(1, rows: new[] { busy });
        Frame(1999, rows: new[] { busy });
        Assert.Empty(_os.Calls);
        Frame(1, rows: new[] { busy });
        Assert.Equal(1, Assert.Single(_os.Calls).Cmd.Value);

        Frame(1, rows: new[] { quiet });
        Frame(4999, rows: new[] { pending });
        Frame(1, rows: new[] { pending });
        Frame(1, rows: new[] { quiet });
        Frame(4999, rows: new[] { quiet });
        Assert.Single(_os.Calls);
        Assert.Single(Disk.Restraints);
        Frame(1, rows: new[] { quiet });
        Assert.Equal(2, _os.Calls.Last().Cmd.Value);
        Assert.Empty(Disk.Restraints);
    }

    [Fact]
    public void PendingRatesDoNotRearmManuallyReleasedIoWatchdog()
    {
        _config.WatchdogRules.Add(Watch("lower_io", "io_mb_sec"));
        var busy = new[] { Row() with { IoWriteMbSec = 10 } };
        Frame(rows: busy);
        Frame(2000, rows: busy);
        Assert.True(Engine.RestoreWatchdog(101, 42));
        Frame(1, rows: new[] { Row() with { RatesPending = true } });
        Frame(1, rows: busy);
        Frame(2000, rows: busy);
        Assert.Empty(Disk.Restraints);
        Frame(1); // Real zero I/O ends the high-load burst.
        Frame(1, rows: busy);
        Frame(2000, rows: busy);
        Assert.Single(Disk.Restraints);
    }

    [Fact]
    public void PendingRatesDoNotHideOtherProcessesOrSnapshotBasedWatches()
    {
        foreach (string metric in new[] { "cpu_pct", "private_ws_mb", "commit_mb", "instance_count" })
            _config.WatchdogRules.Add(Watch("log", metric) with { Id = metric });
        var mixed = new[] { Row() with { RatesPending = true }, Row(102) };
        Frame(rows: mixed);
        Frame(2000, rows: mixed);
        var entries = _log.Query("Watchdog");
        Assert.Equal(102u, Assert.Single(entries, e => e.RuleId == "cpu_pct").Pid);
        Assert.Equal(new[] { "commit_mb", "instance_count", "private_ws_mb" },
            entries.Where(e => e.Pid == 101).Select(e => e.RuleId).OrderBy(id => id));
    }

    [Fact]
    public void PendingRatesBreakLimiterTriggerButNotItsDeadline()
    {
        _config.CpuLimiterRules.Add(new() { Id = "limit", Pattern = Name, CpuThresholdPct = 10,
            TriggerSeconds = 2, RestrictSeconds = 4 });
        var pending = new[] { Row() with { RatesPending = true } };
        Frame();
        Frame(2000, rows: pending);
        Frame(1);
        Frame(1999);
        Assert.Empty(_os.Calls);
        Frame(1);
        Assert.Equal(new uint[] { 22 }, Assert.Single(_os.Calls).Cmd.Sets);
        Frame(3999, rows: pending);
        Assert.Single(Disk.Restraints);
        Frame(1, rows: pending);
        Assert.Empty(Disk.Restraints);
        Assert.Equal(new uint[] { 11 }, _os.Calls.Last().Cmd.Sets);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingRatesBreakProcessBalanceTimersWithoutBlockingTotalRecovery(bool totalFalls)
    {
        _config.ProBalance.Enabled = true;
        Frame();
        Frame(3000, rows: new[] { Row() with { RatesPending = true } });
        Frame(1);
        Frame(2999);
        Assert.Empty(_os.Calls);
        Frame(1);
        Assert.Equal("below_normal", Assert.Single(_os.Calls).Cmd.Priority);

        var quiet = Row() with { CpuPct = 0 };
        var pending = new[] { quiet with { RatesPending = true } };
        Frame(1, rows: new[] { quiet });
        Frame(4999, rows: pending);
        Frame(1, rows: pending);
        Assert.Single(Disk.Restraints);
        var recovery = totalFalls ? pending : new[] { quiet };
        double total = totalFalls ? 59 : 80;
        Frame(1, total, rows: recovery);
        Frame(4999, total, rows: recovery);
        Assert.Single(Disk.Restraints);
        Frame(1, total, rows: recovery);
        Assert.Empty(Disk.Restraints);
        Assert.Equal("normal", _os.Calls.Last().Cmd.Priority);
    }
}
