using CoreSpec.Native;

namespace CoreSpec.Telemetry;

/// <summary>
/// Four reusable counter snapshots smooth quantization at high sample rates.
/// Choose the baseline closest to 300 ms within the 260–600 ms range.
/// </summary>
internal sealed class CpuPerfSlidingWindow
{
    public const int SlotCount = 4;
    public const double MinBaselineAgeMs = 260.0;
    public const double MaxBaselineAgeMs = 600.0;
    public const double TargetBaselineAgeMs = 300.0;
    public const double MinRecordIntervalMs = 70.0;

    private readonly long[] _timestamps = new long[SlotCount];
    private readonly int[] _readCounts = new int[SlotCount];
    private readonly SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[][] _slots;
    private int _head;
    private int _count;

    public CpuPerfSlidingWindow(int coreCapacity)
    {
        int cap = Math.Max(1, coreCapacity);
        _slots = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[SlotCount][];
        for (int i = 0; i < SlotCount; i++)
            _slots[i] = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[cap];
    }

    public int Count => _count;

    public void Clear()
    {
        _head = 0;
        _count = 0;
        Array.Clear(_timestamps, 0, _timestamps.Length);
        Array.Clear(_readCounts, 0, _readCounts.Length);
    }

    public void Record(
        long timestampTicks,
        ReadOnlySpan<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION> currPerf,
        double stopwatchFrequency = 0)
    {
        if (currPerf.IsEmpty) return;

        if (stopwatchFrequency > 0 && _count > 0)
        {
            int lastIdx = (_head - 1 + SlotCount) % SlotCount;
            double elapsedMs = (timestampTicks - _timestamps[lastIdx]) * 1000.0 / stopwatchFrequency;
            if (elapsedMs >= 0 && elapsedMs < MinRecordIntervalMs)
                return;
        }

        int copyLen = Math.Min(currPerf.Length, _slots[_head].Length);
        currPerf.Slice(0, copyLen).CopyTo(_slots[_head]);
        _timestamps[_head] = timestampTicks;
        _readCounts[_head] = copyLen;

        _head = (_head + 1) % SlotCount;
        if (_count < SlotCount) _count++;
    }

    public bool TryGetBaseline(
        long nowTicks,
        double stopwatchFrequency,
        out int readCount,
        out SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] perf)
    {
        readCount = 0;
        perf = Array.Empty<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
        if (_count == 0 || stopwatchFrequency <= 0) return false;

        int bestIdx = -1;
        double bestDist = double.MaxValue;

        for (int i = 0; i < _count; i++)
        {
            int slotIdx = (_head - 1 - i + SlotCount * 2) % SlotCount;
            if (_readCounts[slotIdx] <= 0)
                continue;

            double ageMs = (nowTicks - _timestamps[slotIdx]) * 1000.0 / stopwatchFrequency;
            if (ageMs >= MinBaselineAgeMs && ageMs <= MaxBaselineAgeMs)
            {
                double dist = Math.Abs(ageMs - TargetBaselineAgeMs);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = slotIdx;
                }
            }
        }

        if (bestIdx < 0) return false;

        readCount = _readCounts[bestIdx];
        perf = _slots[bestIdx];
        return true;
    }

    public static void ComputeDeltaBreakdown(
        in SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION curr,
        in SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION prev,
        out double totalPct,
        out double userPct,
        out double kernelPurePct,
        out double dpcPct,
        out double isrPct,
        out long dTotal,
        out long dActive,
        out long dUser,
        out long dKernelPure,
        out long dDpc,
        out long dIsr)
    {
        long dIdle = Math.Max(0, curr.IdleTime - prev.IdleTime);
        long dKernel = Math.Max(0, curr.KernelTime - prev.KernelTime);
        dUser = Math.Max(0, curr.UserTime - prev.UserTime);
        dDpc = Math.Max(0, curr.DpcTime - prev.DpcTime);
        dIsr = Math.Max(0, curr.InterruptTime - prev.InterruptTime);

        dTotal = Math.Max(1, dKernel + dUser);
        dActive = Math.Max(0, (dKernel - dIdle) + dUser);
        dKernelPure = Math.Max(0, dKernel - dIdle - dDpc - dIsr);

        long sumParts = dUser + dKernelPure + dDpc + dIsr;
        if (sumParts > dTotal)
        {
            double scale = dTotal / (double)sumParts;
            dUser = (long)(dUser * scale);
            dKernelPure = (long)(dKernelPure * scale);
            dDpc = (long)(dDpc * scale);
            dIsr = (long)(dIsr * scale);
            dActive = Math.Min(dTotal, dUser + dKernelPure + dDpc + dIsr);
        }

        totalPct = Math.Clamp((dActive * 100.0) / dTotal, 0.0, 100.0);
        userPct = Math.Clamp((dUser * 100.0) / dTotal, 0.0, 100.0);
        kernelPurePct = Math.Clamp((dKernelPure * 100.0) / dTotal, 0.0, 100.0);
        dpcPct = Math.Clamp((dDpc * 100.0) / dTotal, 0.0, 100.0);
        isrPct = Math.Clamp((dIsr * 100.0) / dTotal, 0.0, 100.0);

        double partsSum = userPct + kernelPurePct + dpcPct + isrPct;
        if (partsSum > 100.0)
        {
            double s = 100.0 / partsSum;
            userPct *= s;
            kernelPurePct *= s;
            dpcPct *= s;
            isrPct *= s;
        }
    }
}
