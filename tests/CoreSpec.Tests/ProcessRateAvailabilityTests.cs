using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class ProcessRateAvailabilityTests
{
    [Fact]
    public void FirstScanAndEachRebaseMustMeasureAgainWithoutSeedingAZeroPeak()
    {
        using var engine = new SystemTelemetryEngine();
        for (int phase = 0; phase < 3; phase++)
        {
            var first = engine.SampleOnce(forceProcessScan: true);
            var host = Assert.Single(first.AllProcesses, p => p.Pid == Environment.ProcessId);
            Assert.True(host.RatesPending);
            Assert.Null(host.CpuUtilityPct);
            Assert.True(first.Self.CpuPending);
            Assert.Empty(SystemTelemetryEngine.GetTopProcessesForFlyout(first, "cpu"));
            Assert.Empty(SystemTelemetryEngine.GetTopProcessesForFlyout(first, "disk"));
            Assert.NotEmpty(SystemTelemetryEngine.GetTopProcessesForFlyout(first, "mem"));
            var next = engine.SampleOnce(forceProcessScan: true);
            var same = Assert.Single(next.AllProcesses, p => p.Pid == host.Pid && p.CreateTime == host.CreateTime);
            Assert.False(same.RatesPending);
            Assert.All(SystemTelemetryEngine.GetTopProcessesForFlyout(next, "cpu"), p => Assert.False(p.RatesPending));
            if (phase == 0)
            {
                engine.SetPaused(true);
                engine.SetPaused(false);
            }
            else if (phase == 1)
            {
                Assert.True(engine.TrimTier1WorkingBuffers());
            }
        }
    }

    [Fact]
    public async Task AColdFlyoutAtFiveSecondsGetsOneEarlySampleWithoutChangingThePreference()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSampleIntervalMs(5000);
        var cold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.FrameCaptured += frame =>
        {
            var self = frame.AllProcesses.FirstOrDefault(p => p.Pid == Environment.ProcessId);
            if (self == null) return;
            if (self.RatesPending) cold.TrySetResult(true);
            else ready.TrySetResult(true);
        };
        engine.Start();
        engine.SetFlyoutVisible(true);
        await cold.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(5000, engine.SampleIntervalMs);
        engine.SetFlyoutVisible(false);
    }
}
