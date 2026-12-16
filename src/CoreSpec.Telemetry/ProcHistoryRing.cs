namespace CoreSpec.Telemetry;

// Per-process CPU peaks, indexed by committed history intervals. The current
// peak remains provisional so a pause can discard it without losing older points.
internal sealed class ProcHistoryRing
{
    private readonly double[] _cpu;
    private int _head;
    private int _count;
    private long _lastEpoch;
    private double _currentEpochPeak;

    public ProcHistoryRing(int capacity)
    {
        _cpu = new double[capacity];
    }

    internal void DiscardPending()
    {
        _lastEpoch = 0;
        _currentEpochPeak = 0;
    }

    public void AccumulateSample(double cpu, long epochSec, bool forceCommit)
    {
        double rounded = Math.Round(cpu, 2);
        if (forceCommit)
        {
            CommitValue(rounded);
            DiscardPending();
            return;
        }

        if (_lastEpoch == 0)
        {
            _lastEpoch = epochSec;
            _currentEpochPeak = rounded;
            return;
        }

        if (epochSec > _lastEpoch)
        {
            CommitValue(_currentEpochPeak);
            _lastEpoch = epochSec;
            _currentEpochPeak = rounded;
        }
        else if (rounded > _currentEpochPeak)
        {
            _currentEpochPeak = rounded;
        }
    }

    private void CommitValue(double val)
    {
        _cpu[_head] = val;
        _head = (_head + 1) % _cpu.Length;
        if (_count < _cpu.Length) _count++;
    }

    public double PeakCpu()
    {
        double peak = _currentEpochPeak;
        for (int i = 0; i < _count; i++)
        {
            if (_cpu[i] > peak) peak = _cpu[i];
        }
        return peak;
    }

    public double[] CopyCpu()
    {
        var res = new double[_count];
        int start = (_head - _count + _cpu.Length) % _cpu.Length;
        for (int i = 0; i < _count; i++)
            res[i] = _cpu[(start + i) % _cpu.Length];
        return res;
    }
}
