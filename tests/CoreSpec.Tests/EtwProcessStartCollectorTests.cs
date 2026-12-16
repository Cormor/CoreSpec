using System.Diagnostics;
using CoreSpec.Control;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class EtwProcessStartCollectorTests
{
    [Fact]
    public void ParsesPidAndParentFromProcessStartPayload()
    {
        var data = new byte[24];
        BitConverter.GetBytes(0xFFFF800012345678UL).CopyTo(data, 0);
        BitConverter.GetBytes(4242u).CopyTo(data, 8);
        BitConverter.GetBytes(77u).CopyTo(data, 12);
        Assert.True(EtwProcessStartCollector.TryParseProcessStart(1, data, out uint pid, out uint parent));
        Assert.Equal((4242u, 77u), (pid, parent));
        Assert.False(EtwProcessStartCollector.TryParseProcessStart(2, data, out _, out _));
        Assert.False(EtwProcessStartCollector.TryParseProcessStart(1, data.AsSpan(0, 12), out _, out _));
    }

    // Real kernel events with a harmless child of the test process (no user process touched).
    [Fact]
    public void DeliversStartOfAHarmlessChildWhenElevated()
    {
        if (!TokenPrivilegeHelper.IsCurrentProcessElevated()) return;
        using var collector = new EtwProcessStartCollector("CoreSpec_GovProcStart_Test");
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<uint, uint>();
        collector.ProcessStarted += (pid, parent) => seen[pid] = parent;
        Assert.True(collector.Start(), collector.LastError);
        Thread.Sleep(500);
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PING.EXE"), "-n 2 127.0.0.1")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
        })!;
        bool got = SpinWait.SpinUntil(() => seen.ContainsKey((uint)child.Id), 5000);
        child.WaitForExit(5000);
        Assert.True(got, $"events={collector.EventsSeen} last={collector.LastProvider}/{collector.LastEventId} seen={seen.Count} trace={collector.TraceStatus} active={collector.IsActive} err={collector.LastError}");
        Assert.Equal((uint)Environment.ProcessId, seen[(uint)child.Id]);
        collector.Stop();
        Assert.False(collector.IsActive);
    }
}
