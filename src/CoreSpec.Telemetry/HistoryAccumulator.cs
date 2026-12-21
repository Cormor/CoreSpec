namespace CoreSpec.Telemetry;

// The owner serializes mutations under its state lock. The timestamp precedes
// sensor work, so a scan spanning pause and resume belongs to the old interval.
internal sealed class HistoryAccumulator
{
    private long _boundaryTicks;
    private long _lastSliceEpoch = -1;
    private SpikeEvent? _pending;
    private List<HistoryTopProcess>? _slice;
    public long LastSliceEpoch => Volatile.Read(ref _lastSliceEpoch);
    public bool IsCurrent(long startTicks) => startTicks >= Volatile.Read(ref _boundaryTicks);

    public void Reset(long boundaryTicks)
    {
        Volatile.Write(ref _boundaryTicks, boundaryTicks);
        Volatile.Write(ref _lastSliceEpoch, -1);
        _pending = null;
        _slice = null;
    }

    public void Merge(long startTicks, SpikeEvent candidate)
    {
        if (IsCurrent(startTicks)) _pending = PickStickySpike(_pending, candidate);
    }

    // Return true only when the published timeline needs a new version.
    // A matching timestamp or value is not enough: the exact original must
    // still own its pending slot, or both the ring entry and the event list.
    public bool EnrichSpike(long startTicks, SpikeEvent original, SpikeEvent enriched,
        HistoryFrame?[] ring, List<SpikeEvent> events)
    {
        if (!IsCurrent(startTicks)) return false;
        if (ReferenceEquals(_pending, original))
        {
            _pending = enriched;
            return false;
        }
        for (int i = 0; i < events.Count; i++)
        {
            if (!ReferenceEquals(events[i], original)) continue;
            for (int j = 0; j < ring.Length; j++)
            {
                if (ring[j] is not { } frame || !ReferenceEquals(frame.RecordedSpike, original)) continue;
                ring[j] = frame with
                {
                    RecordedSpike = enriched,
                    Summary = frame.Summary with { SpikeLabel = enriched.Summary }
                };
                events[i] = enriched;
                return true;
            }
            break;
        }
        return false;
    }

    public void Publish(long startTicks, long epoch, List<HistoryTopProcess>? slice,
        HashSet<(uint Pid, long CreateTime)> alive)
    {
        if (!IsCurrent(startTicks)) return;
        if (slice != null)
        {
            _slice = slice;
            // Keep independent gauges, but let the first measured scan refresh
            // this candidate even within the same second. Take returns a copy.
            bool waiting = slice.Count > 0 && slice.TrueForAll(static row => row.RatesPending);
            Volatile.Write(ref _lastSliceEpoch, waiting ? -1 : epoch);
        }
        else if (_slice != null)
        {
            for (int i = _slice.Count - 1; i >= 0; i--)
            {
                var hp = _slice[i];
                if (!alive.Contains((hp.Pid, hp.CreateTime))) _slice.RemoveAt(i);
            }
        }
    }

    public (SpikeEvent? Spike, IReadOnlyList<HistoryTopProcess> Rows) Take(long startTicks,
        bool reuse, IReadOnlyDictionary<uint, PidNetRate> rates)
    {
        if (!IsCurrent(startTicks)) return (null, Array.Empty<HistoryTopProcess>());
        var spike = _pending;
        _pending = null;
        if (!reuse) _slice = null;
        if (_slice == null || _slice.Count == 0)
            return (spike, Array.Empty<HistoryTopProcess>());

        var rows = new HistoryTopProcess[_slice.Count];
        for (int i = 0; i < _slice.Count; i++)
        {
            var hp = _slice[i];
            var nr = hp.Pid != 0 && hp.CreateTime > 0 && rates.TryGetValue(hp.Pid, out var rate)
                ? rate : default;
            double down = Math.Round(nr.PhysDownBytesSec, 1, MidpointRounding.AwayFromZero);
            double up = Math.Round(nr.PhysUpBytesSec, 1, MidpointRounding.AwayFromZero);
            double loop = Math.Round(nr.LoopbackBytesSec, 1, MidpointRounding.AwayFromZero);
            rows[i] = hp.NetDownBytesSec == down && hp.NetUpBytesSec == up && hp.NetLoopbackBytesSec == loop
                ? hp : hp with { NetDownBytesSec = down, NetUpBytesSec = up, NetLoopbackBytesSec = loop };
        }
        return (spike, rows);
    }

    private static int SpikeKindRank(string? kind) => (kind ?? "").ToUpperInvariant() switch
    {
        "CPU" => 3,
        "COMMIT" => 3,
        "MEM" => 3,
        "DISK" => 2,
        "NET" => 1,
        _ => 0
    };

    private static SpikeEvent PickStickySpike(SpikeEvent? existing, SpikeEvent candidate)
    {
        if (existing == null) return candidate;
        int exRank = SpikeKindRank(existing.Kind);
        int caRank = SpikeKindRank(candidate.Kind);
        if (caRank > exRank) return candidate;
        if (caRank == exRank && candidate.Value >= existing.Value) return candidate;
        return existing;
    }
}
