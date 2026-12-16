using System.Diagnostics;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

internal static partial class Program
{
    private sealed record RateAudit(bool Ok, int FirstRows, int Waiting, int FirstCpuLeaders,
        int FirstIoLeaders, int MemoryLeaders, int MeasuredRows, int TrendLeaders,
        bool NetworkPriming, bool NetworkReady, int MeasuredAdapters, int DiskRows, int MeasuredDisks);

    private static bool HasMeasuredRates(FullCapturedFrame frame) =>
        frame.AllProcesses.Any(row => !row.RatesPending);

    private static async Task<FullCapturedFrame?> WaitForProcessRatesAsync(SystemTelemetryEngine engine)
    {
        // The preceding UI test resumes sampling. Wait for a real interval
        // without creating one by querying the system from the verification UI.
        long checkpoint = Stopwatch.GetTimestamp();
        long end = Environment.TickCount64 + 6500;
        while (Environment.TickCount64 < end)
        {
            if (engine.GetLatestRawFrame() is { } frame && frame.ProcessScanStartTicks >= checkpoint &&
                HasMeasuredRates(frame)) return frame;
            await Task.Delay(30);
        }
        return null;
    }

    private static RateAudit CheckProcessRates(FullCapturedFrame first, FullCapturedFrame second,
        FullCapturedFrame? latest)
    {
        int waiting = first.AllProcesses.Count(p => p.RatesPending && p.CpuUtilityPct == null);
        int cpu = SystemTelemetryEngine.GetTopProcessesForFlyout(first, "cpu").Count;
        int io = SystemTelemetryEngine.GetTopProcessesForFlyout(first, "disk").Count;
        int memory = SystemTelemetryEngine.GetTopProcessesForFlyout(first, "mem").Count;
        int measured = second.AllProcesses.Count(p => !p.RatesPending);
        var ranked = latest == null ? null : SystemTelemetryEngine.GetTopProcessesForFlyout(latest, "cpu");
        // No table interval exists on the first call. Hardware support and
        // online adapter count are observations, not a requirement to launch.
        bool priming = first.Network is { PhysicalDownMbps: null, PhysicalUpMbps: null,
            LoopbackDownMbps: null, LoopbackUpMbps: null };
        bool netReady = latest?.Network is { PhysicalDownMbps: not null, PhysicalUpMbps: not null };
        int adapters = latest?.Network.Adapters.Count(a => a.DownMbps.HasValue && a.UpMbps.HasValue) ?? 0;
        int disks = latest?.Disk.Drives.Count(d => d.ReadMbSec.HasValue && d.WriteMbSec.HasValue) ?? 0;
        bool ok = priming && waiting > 0 && waiting == first.AllProcesses.Count && first.Self.CpuPending &&
            cpu == 0 && io == 0 && memory > 0 && measured > 0 &&
            ranked is { Count: > 0 } && ranked.All(p => !p.RatesPending);
        return new RateAudit(ok, first.AllProcesses.Count, waiting, cpu, io, memory, measured, ranked?.Count ?? 0,
            priming, netReady, adapters, latest?.Disk.Drives.Count ?? 0, disks);
    }
}
