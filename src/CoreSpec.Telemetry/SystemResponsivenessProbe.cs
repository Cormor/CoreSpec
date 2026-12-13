using System.Diagnostics;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

public sealed class SystemResponsivenessProbe : IDisposable
{
    private const uint Probe = NativeConstants.WM_APP + 1;
    private readonly object _lifecycle = new();
    private Run? _run;
    private bool _disposed;

    // Separate generations keep delayed timer callbacks out of a restarted probe.
    private sealed class Run
    {
        internal readonly double[] Samples = new double[30];
        internal int Count, Next;
        internal uint Tid;
        internal long Sent;
        internal bool Stopping;
        internal Thread Worker = null!;
        internal Timer? Timer;
    }

    public void Start()
    {
        lock (_lifecycle)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SystemResponsivenessProbe));
            if (_run != null) return;
            using var ready = new ManualResetEventSlim();
            var run = new Run();
            run.Worker = new Thread(() => Receive(run, ready))
            {
                IsBackground = true, Priority = ThreadPriority.Normal, Name = "CoreSpec.Responsiveness"
            };
            run.Worker.Start();
            ready.Wait();
            // Wait for Set itself to return before disposing the readiness event.
            lock (run) _run = run;
            try { run.Timer = new Timer(Send, run, 1000, 1000); }
            catch { Stop(); throw; }
        }
    }

    private static void Send(object? state)
    {
        var run = (Run)state!;
        lock (run)
        {
            if (run.Stopping || run.Tid == 0 || run.Sent != 0) return;
            run.Sent = Stopwatch.GetTimestamp();
            if (!User32Api.PostThreadMessageW(run.Tid, Probe, IntPtr.Zero, IntPtr.Zero))
                run.Sent = 0;
        }
    }

    private static void Receive(Run run, ManualResetEventSlim ready)
    {
        User32Api.PeekMessageW(out _, IntPtr.Zero, 0, 0, NativeConstants.PM_NOREMOVE);
        run.Tid = Kernel32Api.GetCurrentThreadId();
        lock (run) ready.Set();
        try
        {
            while (User32Api.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                long now = Stopwatch.GetTimestamp();
                lock (run)
                {
                    if (run.Stopping) break;
                    if (msg.message != Probe || run.Sent == 0) continue;
                    if (now < run.Sent) { run.Sent = 0; continue; }
                    double ms = (now - run.Sent) * 1000.0 / Stopwatch.Frequency;
                    run.Sent = 0;
                    if (ms > 10000) { run.Count = run.Next = 0; continue; }
                    run.Samples[run.Next] = ms;
                    run.Next = (run.Next + 1) % run.Samples.Length;
                    run.Count = Math.Min(run.Count + 1, run.Samples.Length);
                }
            }
        }
        finally { lock (run) run.Tid = 0; }
    }

    public (double? ResponsivenessPct, double? P95LatencyMs) GetSnapshot()
    {
        lock (_lifecycle)
        {
            if (_run is not Run run) return (null, null);
            lock (run)
            {
                if (run.Count < 3 || run.Tid == 0) return (null, null);
                var sorted = run.Samples[..run.Count];
                Array.Sort(sorted);
                double p95 = sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];
                return (Math.Clamp(100.0 * Math.Exp(-Math.Max(0.0, p95 - 5.0) / 50.0), 0.0, 100.0), p95);
            }
        }
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            if (_run is not Run run) return;
            _run = null;
            run.Timer?.Dispose();
            lock (run)
            {
                run.Stopping = true;
                if (run.Tid != 0)
                    User32Api.PostThreadMessageW(run.Tid, NativeConstants.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            run.Worker.Join(500);
        }
    }

    public void Dispose()
    {
        lock (_lifecycle) { _disposed = true; Stop(); }
    }
}
