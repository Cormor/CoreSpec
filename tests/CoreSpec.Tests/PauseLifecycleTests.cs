using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class PauseLifecycleTests
{
    [Fact]
    public void PausedConsoleCannotCollectEvenWithAlwaysOnOrNetworkFocus()
    {
        Assert.False(SystemTelemetryEngine.WantsEtw(true, true, "always_on"));
        Assert.False(SystemTelemetryEngine.WantsEtw(true, false, "always_on"));
        Assert.False(SystemTelemetryEngine.WantsEtw(true, true, "tier1_only"));
        Assert.Equal(0, SystemTelemetryEngine.ConnectionScope(true, true, "network", 42));
        Assert.Equal(0, SystemTelemetryEngine.ConnectionScope(true, true, "overview", 42));
        Assert.False(SystemTelemetryEngine.NeedsProbe(true, true, false));
        Assert.True(SystemTelemetryEngine.NeedsProbe(true, false, true));

        Assert.False(SystemTelemetryEngine.WantsEtw(false, false, "tier1_only"));
        Assert.True(SystemTelemetryEngine.WantsEtw(false, true, "tier1_only"));
        Assert.True(SystemTelemetryEngine.WantsEtw(false, false, "always_on"));
        Assert.Equal(0, SystemTelemetryEngine.ConnectionScope(false, false, "network", 42));
        Assert.Equal(-1, SystemTelemetryEngine.ConnectionScope(false, true, "network", 42));
        Assert.Equal(42, SystemTelemetryEngine.ConnectionScope(false, true, "overview", 42));
        Assert.True(SystemTelemetryEngine.NeedsProbe(false, true, false));
        Assert.False(SystemTelemetryEngine.NeedsProbe(false, false, false));
    }

    [Fact]
    public async Task PausedPreviewReleasesSamplerButKeepsFrameUntilExitOrResume()
    {
        var view = new SystemTelemetryEngine.GpuViewSession();
        var preview = new GpuTelemetry(true, Array.Empty<GpuDeviceTelemetry>(), 10);
        using var sampler = new GpuTelemetrySampler(null, _ => preview);
        view.Apply(sampler, visible: true, paused: true);
        Assert.False(sampler.IsLoopRunning);
        int epoch = view.Epoch;
        Assert.True(view.BeginPreview(sampler, epoch));
        sampler.EnsureSampledNow(3000);
        view.EndPreview(sampler, epoch, paused: true);
        Assert.True(await sampler.WaitForResourcesReleasedAsync());
        Assert.Same(preview, view.Frozen);
        Assert.False(sampler.Latest.Enabled);

        view.Apply(sampler, visible: true, paused: false);
        sampler.EnsureSampledNow(3000);
        Assert.Same(preview, sampler.Latest);
        Assert.False(view.Frozen.Enabled);
        view.Apply(sampler, visible: true, paused: true);
        Assert.True(await sampler.WaitForResourcesReleasedAsync());
        Assert.Same(preview, view.Frozen);
        view.Apply(sampler, visible: false, paused: true);
        Assert.False(view.Frozen.Enabled);
        view.Apply(sampler, visible: false, paused: false);
        Assert.False(sampler.IsLoopRunning);
    }

    [Fact]
    public async Task LatePreviewCannotCancelAReopenedViewOrReviveAClosedOne()
    {
        var view = new SystemTelemetryEngine.GpuViewSession();
        var frame = new GpuTelemetry(true, Array.Empty<GpuDeviceTelemetry>(), 20);
        using var sampler = new GpuTelemetrySampler(null, _ => frame);
        view.Apply(sampler, true, false);
        int epoch = view.Epoch;
        Assert.True(view.BeginPreview(sampler, epoch));
        view.Apply(sampler, true, true);
        view.Apply(sampler, false, true);
        view.Apply(sampler, true, false);
        sampler.EnsureSampledNow(3000);
        view.EndPreview(sampler, epoch, paused: true);
        Assert.Same(frame, sampler.Latest);
        Assert.False(view.BeginPreview(sampler, epoch));
        view.Apply(sampler, false, false);
        view.EndPreview(sampler, epoch, paused: false);
        Assert.True(await sampler.WaitForResourcesReleasedAsync());
        Assert.False(view.Frozen.Enabled);
        Assert.False(sampler.Latest.Enabled);
    }
}
