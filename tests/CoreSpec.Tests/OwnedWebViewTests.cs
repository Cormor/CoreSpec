using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class OwnedWebViewTests
{
    private static ProcessEntry Row(uint pid, uint parent, long created) => new(
        $"{pid}:{created}", pid, parent, created, "msedgewebview2.exe", "web", "browser", "L0",
        false, false, false, false, 1, 1, 0.1, 50, 50, 50, 1, false, 0, 0, 1, 10, 8, 0,
        "", "", "", "", "", "", Array.Empty<double>());

    [Fact]
    public void LateRegistrationAdoptsOnlyTheRegisteredTreeWithoutChangingThePausedFrame()
    {
        var before = new[] { Row(50, 40, 50), Row(40, 30, 40), Row(30, 20, 30), Row(20, 1, 20),
            Row(60, 1, 60), Row(70, 30, 1), Row(80, 99, 80) };
        var browser = new WebViewRegistration(20);
        var after = OwnedProcessIndex.Adopt(before, 1, browser);
        Assert.All(before, r => Assert.False(r.IsSelfOrOwned));
        Assert.All(after.Take(4), r =>
        {
            Assert.True(r.IsSelfOrOwned);
            Assert.Equal("L3", r.RiskLevel);
            Assert.Equal("L3", ProcessMetadataCache.InspectionRisk(r.Pid, r.Name, r.RiskLevel, false, r.IsSelfOrOwned));
        });
        for (int i = 4; i < before.Length; i++) Assert.Same(before[i], after[i]);
        Assert.True(OwnedProcessIndex.ControlIds(after, 1, browser, 90).SetEquals(new uint[] { 1, 20, 30, 40, 50, 90 }));
        Assert.Same(after, OwnedProcessIndex.Adopt(after, 1, browser));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReopeningWhilePausedCannotPinAPreviousCreationTime(bool previouslyOwned)
    {
        var before = new[] { Row(20, 1, 20), Row(30, 20, 30) };
        var frozen = previouslyOwned ? OwnedProcessIndex.Adopt(before, 1, new WebViewRegistration(20)) : before;
        var next = new WebViewRegistration(20);
        var adopted = OwnedProcessIndex.Adopt(frozen, 1, next);
        Assert.All(adopted, row => Assert.True(row.IsSelfOrOwned));
        var current = new List<RawProcessRecord>
        {
            new() { Pid = 20, ParentPid = 1, CreateTime = 200, Name = "msedgewebview2.exe" },
            new() { Pid = 40, ParentPid = 20, CreateTime = 210, Name = "msedgewebview2.exe" }
        };
        Assert.True(new OwnedProcessIndex().Refresh(current, 1, next).SetEquals(new uint[] { 1, 20, 40 }));
        Assert.False(next.Matches(20, 20));
    }

    [Fact]
    public void ConcurrentPublicationCannotExtendTheTreeThroughAReusedBrowserPid()
    {
        var browser = new WebViewRegistration(20);
        var index = new OwnedProcessIndex();
        var raw = new List<RawProcessRecord>
        {
            new() { Pid = 20, ParentPid = 1, CreateTime = 10, Name = "msedgewebview2.exe" },
            new() { Pid = 30, ParentPid = 20, CreateTime = 20, Name = "msedgewebview2.exe" }
        };
        Assert.Contains(30u, index.Refresh(raw, 1, browser));
        var reused = new[] { Row(20, 1, 110), Row(30, 20, 120) };
        Assert.Same(reused, OwnedProcessIndex.Adopt(reused, 1, browser));
        Assert.True(OwnedProcessIndex.ControlIds(reused, 1, browser, 0).SetEquals(new uint[] { 1 }));
        raw[0] = raw[0] with { CreateTime = 110 };
        raw[1] = raw[1] with { CreateTime = 120 };
        Assert.True(index.Refresh(raw, 1, browser).SetEquals(new uint[] { 1 }));
        Assert.Contains(30u, index.Refresh(raw, 1, new WebViewRegistration(20)));
    }

    [Fact]
    public void MissingRootProtectsRegisteredPidButCannotProveAncestry()
    {
        var browser = new WebViewRegistration(20);
        var rows = new[] { Row(30, 20, 30), Row(40, 30, 40) };
        Assert.Same(rows, OwnedProcessIndex.Adopt(rows, 1, browser));
        Assert.True(OwnedProcessIndex.ControlIds(rows, 1, browser, 0).SetEquals(new uint[] { 1, 20 }));
        var complete = OwnedProcessIndex.Adopt(rows.Append(Row(20, 1, 20)).ToArray(), 1, browser);
        Assert.All(complete, r => Assert.True(r.IsSelfOrOwned));
        Assert.True(browser.Matches(20, 20));
    }
}
