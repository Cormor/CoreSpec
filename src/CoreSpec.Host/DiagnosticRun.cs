namespace CoreSpec.Host;

/// <summary>Decide before dispatching any normal startup or system operation.</summary>
internal sealed record DiagnosticRun(string? Directory, int Cycles, int IdleSeconds, int ConsoleSeconds,
    int IntervalMs, int BenchSeconds, bool WarmExit, string? Output)
{
    internal bool ObserveDefaultClose { get; init; }
    internal bool ObserveTrayRelease { get; init; }

    internal static bool Requested(string[] args) => args.Any(a =>
        a.StartsWith("--verify-offscreen", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--test-target", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--self-bench", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--observe-", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--console-interval", StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("--residency-cycles", StringComparison.OrdinalIgnoreCase) ||
        a.Equals("--warm-exit", StringComparison.OrdinalIgnoreCase));

    internal static DiagnosticRun? Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string arg in args)
        {
            int eq = arg.IndexOf('=');
            string key = eq < 0 ? arg : arg[..eq];
            if (key.Equals("--test-target", StringComparison.OrdinalIgnoreCase)) continue; // retired
            if (key.Equals("--no-uac", StringComparison.OrdinalIgnoreCase)) continue;
            if (!options.TryAdd(key, eq < 0 ? "" : arg[(eq + 1)..])) return null;
            if (eq < 0 && !key.Equals("--warm-exit", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("--observe-default-close", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("--observe-tray-release", StringComparison.OrdinalIgnoreCase)) return null;
        }

        if (options.Remove("--self-bench", out string? bench))
        {
            bool warm = options.Remove("--warm-exit", out string? extra);
            options.Remove("--out", out var output);
            if (options.Count != 0 || !string.IsNullOrEmpty(extra) ||
                !int.TryParse(bench, out int seconds) || seconds <= 0) return null;
            return new(null, 0, 0, 0, 1000, Math.Clamp(seconds, 3, 300), warm, output);
        }

        int Number(string key, int min, int max, int fallback = 0, bool zeroDisables = false)
        {
            if (!options.Remove(key, out string? text)) return fallback;
            if (!int.TryParse(text, out int v)) return -1;
            if (zeroDisables && v == 0) return 0;
            return v > 0 ? Math.Clamp(v, min, max) : -1;
        }
        if (!options.Remove("--verify-offscreen", out var dir) || string.IsNullOrWhiteSpace(dir))
            return null;
        int cycles = Number("--residency-cycles", 1, 20);
        int idle = Number("--observe-idle", 10, 300, zeroDisables: true);
        int console = Number("--observe-console", 10, 120);
        int interval = Number("--console-interval", 100, 5000, 1000);
        bool defaultClose = options.Remove("--observe-default-close", out var closeArg);
        bool trayRelease = options.Remove("--observe-tray-release", out var releaseArg);
        if (trayRelease && (!string.IsNullOrEmpty(releaseArg) || defaultClose || cycles != 1 ||
                            args.Any(a => a.StartsWith("--console-interval=", StringComparison.OrdinalIgnoreCase)))) return null;
        if (options.Count != 0 || cycles < 0 || idle < 0 || console < 0 || interval < 0 ||
            !string.IsNullOrEmpty(closeArg) || (cycles == 0 && (console > 0 || defaultClose))) return null;
        return new(dir.Trim(), cycles, idle, console, trayRelease ? 500 : interval, 0, false, null)
            { ObserveDefaultClose = defaultClose, ObserveTrayRelease = trayRelease };
    }
}
