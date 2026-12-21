using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class HostMemoryOptimizationTests
{
    private static GovernanceObservationSnapshot MakeObs(int instanceCount)
    {
        var items = Enumerable.Range(1, instanceCount)
            .Select(i => new MatchedInstanceItem(
                Pid: (uint)(1000 + i),
                CreateTime: i.ToString(),
                Name: $"proc{i}.exe",
                ExePath: $@"C:\Program Files\App\proc{i}.exe",
                NormalizedPath: $@"c:\program files\app\proc{i}.exe",
                MatchSpan: null,
                Status: "applied",
                StatusLabel: "已应用",
                Detail: "ok",
                IsProtected: false,
                ScopeCode: null,
                DeniedActions: Array.Empty<string>(),
                WinnerRuleId: "r1",
                WinnerRank: 0,
                WinnerPattern: "*",
                PassThroughCut: false,
                ConflictRuleId: null,
                ConflictRank: null,
                MetricText: null,
                ActiveProgressBucket: null))
            .ToArray();

        var ruleObs = new RuleObservation(
            RuleId: "r1",
            Kind: "Rule",
            Rank: 0,
            Enabled: true,
            Quarantined: false,
            InvalidReason: null,
            RegexTimeoutTripped: false,
            TotalMatchedCount: instanceCount,
            EffectiveCount: instanceCount,
            SkippedCount: 0,
            ShadowedCount: 0,
            TruncatedCount: 0,
            HollowShadowWarning: null,
            LiveShadowedBy: Array.Empty<LiveShadowSource>(),
            Instances: items);

        return new GovernanceObservationSnapshot(
            ConfigRevision: 1,
            SampleSeq: 1,
            TimestampMs: 1000,
            Live: true,
            Reason: "",
            MasterEnabled: true,
            SummaryCounts: new GovernanceSummaryCounts(instanceCount, instanceCount, 0),
            PerformanceTriggers: Array.Empty<PerformanceTriggerItem>(),
            ByRule: new Dictionary<string, RuleObservation>(StringComparer.OrdinalIgnoreCase) { ["r1"] = ruleObs },
            ByProcess: new Dictionary<string, ProcessObservation>(StringComparer.Ordinal),
            ByProcessComplete: true);
    }

    [Fact]
    public void SlimObservationForView_StripsRuleInstancesOutsideGovernance_PreservesCounts_AndDropsBelowLoh()
    {
        var full = MakeObs(200);

        var govView = MainConsoleHost.SlimObservationForView(full, "governance");
        Assert.Same(full, govView);
        Assert.Equal(200, govView.ByRule["r1"].Instances.Length);
        Assert.Equal(0, govView.ByRule["r1"].TruncatedCount);

        var overview = MainConsoleHost.SlimObservationForView(full, "overview");
        Assert.Empty(overview.ByRule["r1"].Instances);
        Assert.Equal(200, overview.ByRule["r1"].TotalMatchedCount);
        Assert.Equal(200, overview.ByRule["r1"].EffectiveCount);
        Assert.Equal(200, overview.ByRule["r1"].TruncatedCount);
        Assert.Equal(200, overview.SummaryCounts.MatchedInstances);
        Assert.Equal(200, full.ByRule["r1"].Instances.Length); // non-mutating

        string fullJson = JsonSerializer.Serialize(full);
        string overviewJson = JsonSerializer.Serialize(overview);
        Assert.True(fullJson.Length * 2 > 50_000, $"Expected full observation payload to be large; got {fullJson.Length * 2} UTF-16 bytes");
        Assert.True(overviewJson.Length * 2 < 2_000, $"Expected slimmed overview observation payload < 2 KB; got {overviewJson.Length * 2} UTF-16 bytes");
    }

    [Fact]
    public void SlimLiveSnapshot_StripsGlobalConnectionsOnOverview_WhenNoSelectionOrFocusPresent()
    {
        var conns = new[]
        {
            new NetworkConnectionEntry(100, "test.exe", "TCP", "ESTABLISHED", "127.0.0.1", 1234, "8.8.8.8", 443, "WAN")
        };
        using var engine = new SystemTelemetryEngine();
        var frame = FlyoutTestFrames.Frame(FlyoutTestFrames.Entry(100, false) with { Key = "100:1", CreateTime = 1 });
        engine.InjectProcessFrameForTest(frame);
        var noSelFilter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 80, "overview", Array.Empty<string>(), false, SelectedKey: null);
        var baseSnap = engine.BuildSnapshot(noSelFilter);
        var snap = baseSnap with { Network = baseSnap.Network with { Connections = conns } };

        var slimNoSel = MainConsoleHost.SlimLiveSnapshot(snap, noSelFilter, new HashSet<string>(), timelineUnchanged: true);
        Assert.Empty(slimNoSel.Network.Connections);

        // With selected process and NO Focus connections yet, preserve fallback Connections so inspector can read them.
        var selFilter = noSelFilter with { SelectedKey = "100:1" };
        var slimSelNoFocus = MainConsoleHost.SlimLiveSnapshot(snap, selFilter, new HashSet<string>(), timelineUnchanged: true);
        Assert.Single(slimSelNoFocus.Network.Connections);

        var focusWithoutConns = new NetworkFocusTelemetry(100, 1, true, 10, 5, ConnectionCount: null, Connections: null);
        var snapFocusNoConns = snap with { Network = snap.Network with { Focus = focusWithoutConns } };
        var slimFocusNoConns = MainConsoleHost.SlimLiveSnapshot(snapFocusNoConns, selFilter, new HashSet<string>(), timelineUnchanged: true);
        Assert.Single(slimFocusNoConns.Network.Connections);

        // With Focus carrying its own Connections, strip redundant global Connections.
        var focus = new NetworkFocusTelemetry(100, 1, false, null, null, ConnectionCount: 0, Connections: Array.Empty<NetworkConnectionEntry>());
        var snapWithFocus = snap with { Network = snap.Network with { Focus = focus } };
        var slimSelWithFocus = MainConsoleHost.SlimLiveSnapshot(snapWithFocus, selFilter, new HashSet<string>(), timelineUnchanged: true);
        Assert.Empty(slimSelWithFocus.Network.Connections);
    }
}
