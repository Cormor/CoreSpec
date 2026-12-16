using System.Text.RegularExpressions;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class EtwOwnershipContractTests
{
    [Fact]
    public void OnlyNameConflictRetries_OnDemandWithBoundedBackoff()
    {
        var gate = new EtwStartGate();
        long now = (long)int.MaxValue + 12345;
        Assert.False(gate.Allows("elevation_required", now));
        Assert.False(gate.Allows("error", now));
        Assert.True(gate.Allows("paused_tier0", now));
        foreach (var delay in new[] { 5000, 15000, 60000, 60000 })
        {
            gate.RecordStart(183, now);
            Assert.False(gate.Allows("error", now));
            Assert.False(gate.Allows("error", now + delay - 1));
            now += delay;
            Assert.True(gate.Allows("error", now));
        }
        gate.RecordStart(0, now);
        Assert.False(gate.Allows("active", now + 90000));
        Assert.False(gate.Allows("error", now + 90000)); // later provider failure
        gate.RecordStart(183, now);
        Assert.True(gate.Allows("error", now + 5000)); // success reset the sequence
        gate.RecordStart(5, now);
        Assert.False(gate.Allows("elevation_required", now + 90000));
        gate.RecordStart(183, now);
        gate.RecordStart(87, now + 5000);
        Assert.False(gate.Allows("error", now + 90000));
    }

    [Fact]
    public void DisposedCollectorRejectsConcurrentStarts()
    {
        var collector = new EtwNetworkTraceCollector();
        collector.Dispose();
        Parallel.For(0, 32, _ => Assert.False(collector.Start()));
    }

    [Fact]
    public void OnlyStopByOwnedNonzeroSessionHandle()
    {
        // Never start a real system-wide session just to exercise a name conflict.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "CoreSpec.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "CoreSpec.Telemetry", "EtwNetworkTraceCollector.cs"));
        var compact = Regex.Replace(source, @"\s+", "");
        Assert.Single(Regex.Matches(compact, @"EtwApi\.StartTraceW\("));
        Assert.Single(Regex.Matches(compact, @"EtwApi\.ControlTraceW\("));
        Assert.Contains("if(_sessionHandle==0)return;", compact);
        Assert.Contains("EtwApi.ControlTraceW(_sessionHandle,null,propsPtr,EtwApi.EVENT_TRACE_CONTROL_STOP)", compact);
    }
}
