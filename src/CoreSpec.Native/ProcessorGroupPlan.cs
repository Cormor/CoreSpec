using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("CoreSpec.Tests")]

namespace CoreSpec.Native;

/// <summary>
/// Active processor groups in OS order. Offsets are dense array positions,
/// not the externally visible group * 64 + bit identifiers.
/// </summary>
public sealed class ProcessorGroupPlan
{
    public readonly record struct Segment(ushort Group, int Offset, int Count);

    private readonly Segment[] _segments;
    public int GroupCount => _segments.Length;
    public int LogicalProcessorCount { get; }
    public ReadOnlySpan<Segment> Segments => _segments;
    public static ProcessorGroupPlan Unavailable { get; } = new(Array.Empty<Segment>(), 0);

    private ProcessorGroupPlan(Segment[] segments, int total)
    {
        _segments = segments;
        LogicalProcessorCount = total;
    }

    public static ProcessorGroupPlan Detect()
    {
        try
        {
            int groups = Kernel32Api.GetActiveProcessorGroupCount();
            if (groups == 0) return Unavailable;
            var counts = new int[groups];
            for (int i = 0; i < groups; i++)
                counts[i] = (int)Kernel32Api.GetActiveProcessorCount((ushort)i);
            // ALL_PROCESSOR_GROUPS catches a changed topology during enumeration.
            return FromCounts(counts, Kernel32Api.GetActiveProcessorCount(ushort.MaxValue));
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return Unavailable;
        }
    }

    internal static ProcessorGroupPlan FromCounts(ReadOnlySpan<int> counts, uint expectedTotal)
    {
        if (counts.Length is 0 or > ushort.MaxValue || expectedTotal == 0) return Unavailable;
        int offset = 0;
        var segments = new Segment[counts.Length];
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] is < 1 or > 64) return Unavailable;
            segments[i] = new Segment((ushort)i, offset, counts[i]);
            offset += counts[i];
        }
        return offset == expectedTotal ? new ProcessorGroupPlan(segments, offset) : Unavailable;
    }
}
