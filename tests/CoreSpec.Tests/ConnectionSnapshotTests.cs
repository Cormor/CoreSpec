using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class ConnectionSnapshotTests
{
    private static readonly NetworkConnectionEntry Row = new(
        73, "worker.exe", "TCP", "ESTABLISHED", "127.0.0.1", 42000, "127.0.0.1", 443,
        "LOOPBACK", CreateTime: 321);

    [Fact]
    public void TrimInvalidatesQueuedAndAssembledResultsEvenAfterReopen()
    {
        using var net = new NetworkTelemetryCollector();
        net.PublishConnections(new() { Row }, 1, 0, 1, 0, 0);
        var captured = net.Connections;
        long queued = net.BeginRefresh();
        net.TrimConnectionBuffer();
        Assert.False(net.IsCurrentRefresh(queued));
        net.CommitConnections(queued, captured);
        Assert.Empty(net.CurrentConnections);
        Assert.Empty(net.GetProcessConnections(73));
        Assert.Null(net.GetProcessAggregate(73));
        Assert.Equal(0, net.Connections.Tcp);

        var next = Row with { Protocol = "UDP", CreateTime = 322 };
        net.PublishConnections(new() { next }, 0, 1, 1, 0, 0);
        net.CommitConnections(queued, captured);
        var current = net.Connections;
        Assert.Equal(1, current.Udp);
        Assert.Equal(0, current.Tcp);
        Assert.Same(next, Assert.Single(current.Rows));
        Assert.Same(next, Assert.Single(current.GetRows(73, 322)));
        Assert.Null(current.GetAggregate(73, 321));
        Assert.Same(Row, Assert.Single(captured.GetRows(73, 321)));
        Assert.Equal(1, captured.Tcp);
        Assert.Equal(0, captured.Udp);
        Assert.Throws<NotSupportedException>(() => ((IList<NetworkConnectionEntry>)current.Rows).Clear());
    }

    [Fact]
    public void DisposeClearsSnapshotAndRejectsAllLaterPublications()
    {
        using var net = new NetworkTelemetryCollector();
        net.PublishConnections(new() { Row }, 1, 0, 1, 0, 0);
        var ready = net.Connections;
        long ticket = net.BeginRefresh();
        net.Dispose();
        net.CommitConnections(ticket, ready);
        net.CommitConnections(net.BeginRefresh(), ready);
        Assert.Empty(net.CurrentConnections);
        Assert.Empty(net.GetProcessConnections(73, 321));
        Assert.Null(net.GetProcessAggregate(73, 321));
        Assert.Equal(0, net.Connections.Loopback);
    }

    [Fact]
    public void AmbiguousGroupCanBeViewedButNotBoundToEitherInstance()
    {
        using var net = new NetworkTelemetryCollector();
        net.PublishConnections(new() { Row, Row with { CreateTime = 322 } }, 2, 0, 2, 0, 0);
        Assert.Equal(2, net.CurrentConnections.Count);
        Assert.Empty(net.GetProcessConnections(73, 321));
        Assert.Empty(net.GetProcessConnections(73, 322));
        Assert.Null(net.GetProcessAggregate(73, 321));
    }
}
