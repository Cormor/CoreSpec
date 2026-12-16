using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using Xunit;

namespace CoreSpec.Tests;

// Synthetic identities only. No native handles, control calls or live processes.
public sealed class ProcessTreeGuardTests
{
    private const long Created = 133712345678901234;
    private const uint Root = 101;

    private static RawProcessRecord Row(uint pid, uint parent, long created) =>
        new() { Pid = pid, ParentPid = parent, Name = "ordinary.exe", CreateTime = created };

    private static List<RawProcessRecord> Snapshot() => new()
    {
        Row(103, 102, Created + 2), Row(102, Root, Created + 1), Row(Root, 1, Created),
        Row(104, Root, Created - 1), Row(105, 104, Created + 3), Row(106, Root, 0)
    };

    [Theory]
    [InlineData("BLOCKED_L3")]
    [InlineData("BLOCKED_SELF")]
    [InlineData("CRITICAL_CHECK_FAILED")]
    [InlineData("IDENTITY_UNVERIFIED")]
    [InlineData("ACCESS_DENIED")]
    [InlineData("PROCESS_NOT_FOUND")]
    [InlineData("BLOCKED_CROSS_IL_BOUNDARY")]
    public void RefusedRootNeverTouchesDescendants(string reason)
    {
        var denial = ControlActionResult.Fail(reason, 5, "拒绝");
        var result = ProcessController.ExecuteVerifiedTree(Snapshot(), true, Root, Created,
            root =>
            {
                Assert.Equal(Root, root.Pid);
                Assert.Equal(Created, root.CreateTime);
                return denial;
            },
            _ => throw new InvalidOperationException("Child action must not run"),
            () => throw new InvalidOperationException("Root action must not run"));
        Assert.Same(denial, result);
    }

    [Theory]
    [InlineData(false, 0, "INCOMPLETE_SNAPSHOT")]
    [InlineData(true, 1, "PID_REUSED")]
    public void InvalidSnapshotOrMismatchedLifetimeStopsBeforeOpeningRoot(bool complete, int offset, string reason)
    {
        var result = ProcessController.ExecuteVerifiedTree(Snapshot(), complete, Root, Created + offset,
            _ => throw new InvalidOperationException("Unexpected open"),
            _ => throw new InvalidOperationException("Unexpected child action"),
            () => throw new InvalidOperationException("Unexpected root action"));
        Assert.Equal(reason, result.ErrorCode);
    }

    [Fact]
    public void OrdinaryTreeUsesLeafFirstOrderBetweenTwoRootChecks()
    {
        var order = new List<uint>();
        var result = ProcessController.ExecuteVerifiedTree(Snapshot(), true, Root, Created,
            _ => { order.Add(0); return null; },
            node => { order.Add(node.Pid); return ControlActionResult.Success("ok"); },
            () => { order.Add(Root); return ControlActionResult.Success("ok"); });
        Assert.True(result.Ok);
        Assert.Equal(new uint[] { 0, 103, 102, 0, Root }, order);
    }

    [Fact]
    public void NewlyProtectedRootAndUnverifiedChildAreNotReportedAsSuccess()
    {
        int checks = 0;
        var result = ProcessController.ExecuteVerifiedTree(Snapshot(), true, Root, Created,
            _ => ++checks == 1 ? null : ControlActionResult.Fail("BLOCKED_L3", 0, "根进程已受保护"),
            node => node.Pid == 102
                ? ControlActionResult.Fail("CRITICAL_CHECK_FAILED", 5, "关键状态未知")
                : ControlActionResult.Success("ok"),
            () => throw new InvalidOperationException("Protected root must not run"));
        Assert.Equal("PARTIAL_TREE_KILL", result.ErrorCode);
        var data = JsonSerializer.SerializeToElement(result.Data);
        Assert.Equal(1, data.GetProperty("okCount").GetInt32());
        Assert.Equal(2, data.GetProperty("failCount").GetInt32());
        var nodes = data.GetProperty("nodes");
        Assert.Equal("OK", nodes[0].GetProperty("ErrorCode").GetString());
        Assert.Equal("CRITICAL_CHECK_FAILED", nodes[1].GetProperty("ErrorCode").GetString());
        Assert.Equal("BLOCKED_L3", nodes[2].GetProperty("ErrorCode").GetString());
    }
}
