using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

// Run alone under a standard token. CORESPEC_RATE_TRACE must name a new JSON
// file in an existing test directory. No window, process control or forced samples.
public sealed class RateCadenceObservationTests
{
    private const string Output = "CORESPEC_RATE_TRACE";

    public sealed class ObservationAttribute : FactAttribute
    {
        public ObservationAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Output)))
                Skip = "Opt-in real sampling loop: set " + Output;
        }
    }

    // Allow-list even the nested objects. Never serialize a process, adapter,
    // drive, spike description, exception message or user configuration.
    private static object Reading(long timestampMs, DiskTelemetry d, NetworkTelemetry n) => new
    {
        timestampMs,
        disk = new { d.RateTimestampMs, d.TotalReadMbSec, d.TotalWriteMbSec },
        network = new { n.RateTimestampMs, n.PhysicalDownMbps, n.PhysicalUpMbps, n.LoopbackDownMbps, n.LoopbackUpMbps }
    };

    private static object Tick(HistoryTickSummary t) => new
    {
        t.TimestampMs, t.DiskTimestampMs, t.NetTimestampMs, t.DiskReadMbSec, t.DiskWriteMbSec,
        t.NetDownMbps, t.NetUpMbps, t.NetLoopbackMbps, t.BreakBefore, t.RateSamples, t.PriorRateSamples,
        t.CpuTimePct, t.PhysicalUsedPct, t.CommitPct, t.DiskTotalMbSec, t.NetPhysicalMbps
    };

    private static long[] Gaps(IEnumerable<long> stamps)
    {
        var times = stamps.ToArray();
        return times.Skip(1).Zip(times, (b, a) => b - a).ToArray();
    }

    // Count source batches, not deliveries. A measured zero is a reading;
    // a missing direction and an absent source timestamp are different facts.
    private static object Source(HistoryTickSummary[] ticks, bool disk)
    {
        var times = new SortedSet<long>();
        int unstamped = 0, incomplete = 0, extra = 0;
        void Add(long? time, double? first, double? second, bool loopMissing)
        {
            if (time == null) { unstamped++; return; }
            if (times.Add(time.Value) && (first == null || second == null || loopMissing)) incomplete++;
        }
        foreach (var t in ticks)
        {
            foreach (var batch in new[] { t.PriorRateSamples, t.RateSamples })
                foreach (var s in batch ?? Array.Empty<HistoryRateSample>())
                {
                    if (!(disk ? s.DiskSampled : s.NetSampled)) continue;
                    extra++;
                    if (disk) Add(s.TimestampMs, s.DiskReadMbSec, s.DiskWriteMbSec, false);
                    else Add(s.TimestampMs, s.NetDownMbps, s.NetUpMbps, s.NetLoopbackMbps == null);
                }
            if (disk) Add(t.DiskTimestampMs, t.DiskReadMbSec, t.DiskWriteMbSec, false);
            else Add(t.NetTimestampMs, t.NetDownMbps, t.NetUpMbps, t.NetLoopbackMbps == null);
        }
        return new { batches = times.Count, unstamped, incomplete, extra, gapsMs = Gaps(times) };
    }

    [Observation]
    public async Task ObserveTrayFlyoutReopenAndResume()
    {
        string path = Environment.GetEnvironmentVariable(Output)!;
        Assert.True(Path.IsPathFullyQualified(path) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        using var identity = WindowsIdentity.GetCurrent();
        Assert.False(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var clock = Stopwatch.StartNew();
        var frames = new ConcurrentQueue<object>();
        var phases = new List<object>();
        var projections = new List<object>();
        var failures = new List<string>();
        string phase = "start";
        try
        {
            using var engine = new SystemTelemetryEngine();
            Assert.False(engine.IsElevated);
            engine.SetTrayFollowUp(false);
            engine.SetActiveView("overview");
            engine.SetSampleIntervalMs(800);
            engine.FrameCaptured += f => frames.Enqueue(new
            {
                elapsedMs = clock.ElapsedMilliseconds, lane = "full", f.FrameSeq,
                data = Reading(f.TimestampMs, f.Disk, f.Network)
            });
            engine.FastFrameCaptured += f => frames.Enqueue(new
            {
                elapsedMs = clock.ElapsedMilliseconds, lane = "fast", f.FrameSeq,
                data = Reading(f.TimestampMs, f.Disk, f.Network)
            });

            var filter = new TelemetryViewFilter { ActiveView = "overview" }.ToSnapshot();
            void Project(string label, long target = 0)
            {
                var snap = engine.BuildSnapshot(filter, target == 0 ? 0 : 1, replayTimestampMs: target);
                projections.Add(new
                {
                    label, elapsedMs = clock.ElapsedMilliseconds, target, snap.IsReplay, snap.ReplayOffsetSec,
                    data = Reading(snap.TimestampMs, snap.Disk, snap.Network),
                    timeline = snap.Timeline.Select(Tick).ToArray()
                });
                if (target != 0 && (!snap.IsReplay || snap.TimestampMs != target)) failures.Add(label + ": wrong replay");
            }

            long previous = 0;
            async Task Observe(string name, int durationMs, Action change, bool opening = false)
            {
                phase = name;
                long startMs = clock.ElapsedMilliseconds;
                change();
                // A tick can commit between the preceding read and SetPaused.
                // Test against the state after the transition, not before it.
                long? pausedAt = engine.IsPaused ? engine.ReadFlyoutHistory(-1).Ticks?.LastOrDefault()?.TimestampMs : null;
                if (opening) Project(name + "-immediate");
                await Task.Delay(durationMs);
                var (version, ring) = engine.ReadFlyoutHistory(-1);
                var history = ring ?? throw new InvalidOperationException("No ring");
                var ticks = history.Where(t => t.TimestampMs > previous).ToArray();
                var gaps = Gaps((previous == 0 ? Array.Empty<long>() : new[] { previous })
                    .Concat(ticks.Select(t => t.TimestampMs)));
                phases.Add(new
                {
                    name, startMs, endMs = clock.ElapsedMilliseconds, engine.SampleIntervalMs, engine.IsPaused, pausedAt,
                    version, tickGapsMs = gaps, disk = Source(ticks, true), network = Source(ticks, false),
                    timeline = ticks.Select(Tick).ToArray()
                });
                if (engine.IsPaused ? history.LastOrDefault()?.TimestampMs != pausedAt : ticks.Length == 0)
                    failures.Add(name + ": history did not follow pause state");
                if (!engine.IsPaused && (ticks.All(t => t.DiskTimestampMs == null) || ticks.All(t => t.NetTimestampMs == null)))
                    failures.Add(name + ": no source timestamps");
                if (name == "tray-fast" && !ticks.Any(t => t.RateSamples?.Any(s => s.NetSampled) == true))
                    failures.Add("no network batches between fast tray ticks");
                if (name == "resume" && ticks.FirstOrDefault()?.BreakBefore != true) failures.Add("missing resume break");
                foreach (var t in ticks)
                {
                    if (t.RateSamples is { } samples && (samples.Count > 8 ||
                        samples.Any(s => s.TimestampMs <= previous || s.TimestampMs >= t.TimestampMs ||
                            (!s.DiskSampled && !s.NetSampled)) || Gaps(samples.Select(s => s.TimestampMs)).Any(g => g <= 0)))
                        failures.Add(name + ": invalid extra sample ordering or bounds");
                    previous = t.TimestampMs;
                }
                if (!opening) return;
                Project(name + "-settled");
                if (history.Count >= 4) Project(name + "-replay", history[^4].TimestampMs);
                else failures.Add(name + ": insufficient replay history");
            }

            await Observe("tray", 8500, engine.Start);
            await Observe("flyout", 5200, () => engine.SetFlyoutVisible(true));
            await Observe("open", 6300, () =>
            {
                engine.SetFlyoutVisible(false);
                engine.SetTier1Active(true);
            }, opening: true);
            await Observe("500", 7100, () => engine.SetSampleIntervalMs(500));
            await Observe("100", 7100, () => engine.SetSampleIntervalMs(100));
            await Observe("tray-fast", 8300, () => engine.SetTier1Active(false));
            await Observe("reopen-fast", 4600, () => engine.SetTier1Active(true), opening: true);
            foreach (int ms in new[] { 750, 900, 1100, 5000 })
                await Observe(ms.ToString(), ms == 5000 ? 11500 : 7400, () => engine.SetSampleIntervalMs(ms));
            await Observe("tray-slow", 7300, () => engine.SetTier1Active(false));
            await Observe("reopen-slow", 5700, () => engine.SetTier1Active(true), opening: true);
            await Observe("paused", 3200, () => engine.SetPaused(true));
            await Observe("resume", 7200, () =>
            {
                engine.SetSampleIntervalMs(800);
                engine.SetPaused(false);
            }, opening: true);
            if (!engine.IsGpuSamplerReleased || engine.GpuSampledFrames != 0 || engine.PerProcessNetStatus == "active")
                failures.Add("unexpected hardware or ETW activity");
        }
        catch (Exception ex)
        {
            failures.Add(phase + ": " + ex.GetType().Name);
            throw;
        }
        finally
        {
            JsonSerializer.Serialize(output, new { elapsedMs = clock.ElapsedMilliseconds, phases, frames, projections, failures },
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        }
        Assert.Empty(failures);
    }
}
