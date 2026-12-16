using System.Text.Json;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class ConnectionIdentityTests
{
    private const long Start = 133_456_789_012_345_679;
    private static readonly ProcessEntry Owner = new($"73:{Start}", 73, 5, Start, "old.exe",
        "old", "app", "L0", false, false, false, false, 1, 1, 0.1, 4, 5, 6, 1.5, false,
        0, 0, 1, 2, 8, 0, "-", "-", "", "", "", "", Array.Empty<double>());

    [Theory]
    [InlineData("TCP")]
    [InlineData("TCP6")]
    [InlineData("UDP")]
    [InlineData("UDP6")]
    public void ExistingRowCannotMoveToDifferentInstanceOfSamePid(string protocol)
    {
        using var collector = new NetworkTelemetryCollector();
        var processes = new[] { Owner };
        var index = CapturedProcessIdentity.IndexOwners(processes);
        processes[0] = Owner with { Key = $"73:{Start + 1}", CreateTime = Start + 1, Name = "new.exe" };
        var row = NetworkTelemetryCollector.DescribeConnection(index, 73, protocol, "LISTEN",
            protocol.EndsWith('6') ? "::1" : "127.0.0.1", 443, "*", 0, "LISTEN", 0, 0);
        Assert.Equal("old.exe", row.ProcessName);
        Assert.Equal(Start, row.CreateTime);
        var json = JsonSerializer.SerializeToElement(row, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("133456789012345679", json.GetProperty("createTime").GetString());

        bool tcp = protocol.StartsWith("TCP", StringComparison.Ordinal);
        collector.PublishConnections(new() { row }, tcp ? 1 : 0, tcp ? 0 : 1, 0, 0, 0);
        Assert.Same(row, Assert.Single(collector.GetProcessConnections(73, Start)));
        Assert.Equal(":443", collector.GetProcessAggregate(73, Start)?.PortsSummary);
        Assert.Empty(collector.GetProcessConnections(73, Start + 1));
        Assert.Null(collector.GetProcessAggregate(73, Start + 1));
        Assert.Empty(collector.GetProcessConnections(73, 0));
    }

    [Fact]
    public void AmbiguousIdentitiesStayUnboundEvenWithMoreRows()
    {
        var replacement = Owner with { Key = $"73:{Start + 1}", CreateTime = Start + 1 };
        var index = CapturedProcessIdentity.IndexOwners(new[] { Owner, replacement, Owner, Owner with { Pid = 0 } });
        Assert.False(index.ContainsKey(0));
        Assert.Equal(0, index[73].CreateTime);
    }

    [Fact]
    public void MissingIdentityPreservesEndpointWithoutClaimingAProcess()
    {
        using var collector = new NetworkTelemetryCollector();
        var index = CapturedProcessIdentity.IndexOwners(Array.Empty<ProcessEntry>());
        var row = NetworkTelemetryCollector.DescribeConnection(index, 73, "TCP", "ESTAB",
            "127.0.0.1", 3210, "127.0.0.1", 80, "LOOPBACK", 10, 20);
        collector.PublishConnections(new() { row }, 1, 0, 1, 0, 0);
        var visible = Assert.Single(collector.CurrentConnections);
        Assert.Equal("PID 73", visible.ProcessName);
        Assert.Equal(0, visible.CreateTime);
        Assert.Equal(80, visible.RemotePort);
        Assert.Empty(collector.GetProcessConnections(73, Start));
        Assert.Null(collector.GetProcessAggregate(73, Start));
    }
}
