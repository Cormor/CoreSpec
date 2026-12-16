using System.Runtime.InteropServices;

namespace CoreSpec.Host;

/// <summary>Finite, reversible interaction cues. No clock, controls or telemetry are owned here.</summary>
internal sealed class FlyoutMotion
{
    internal const int DurationMs = 120;

    // Keep the linear position, not the eased intensity, so reversing never applies easing twice.
    internal readonly record struct Track(int Offset, long Start, bool Entering)
    {
        internal int Position(long now) =>
            (int)Math.Clamp(Offset + (Entering ? 1 : -1) * (now - Start), 0, DurationMs);

        internal float Intensity(long now)
        {
            float t = Position(now) / (float)DurationMs;
            return t * t * (3 - 2 * t);
        }
    }

    internal readonly Dictionary<string, Track> Tracks = new(StringComparer.Ordinal);

    internal void Target(string key, bool entering, long now)
    {
        int start = entering ? 0 : DurationMs;
        if (Tracks.TryGetValue(key, out var current))
        {
            if (current.Entering == entering) return;
            start = current.Position(now);
        }
        Tracks[key] = new Track(start, now, entering);
    }

    internal bool Complete(long now)
    {
        foreach (var track in Tracks.Values)
            if (track.Position(now) != (track.Entering ? DurationMs : 0)) return false;
        return true;
    }

    // SPI_GETCLIENTAREAANIMATION is read-only. A failed query is not permission to animate.
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);

    internal static bool SystemAllowsMotion() =>
        !SystemInformation.HighContrast && SystemParametersInfoW(0x1042, 0, out int enabled, 0) && enabled != 0;
}
