using System.Text.Json.Serialization;

namespace CoreSpec.Telemetry;

public readonly record struct HistoryLeader(
    string Name,
    uint Pid,
    double Value,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime = 0);

public sealed record HistoryLeaders(long TimestampMs, HistoryLeader? Cpu, HistoryLeader? Mem,
    HistoryLeader? Commit, HistoryLeader? Disk, HistoryLeader? Net)
{
    internal static HistoryLeaders Project(long timestamp, HistoryFrame? frame)
    {
        HistoryLeader? cpu = null, mem = null, commit = null, disk = null, net = null;
        if (frame != null)
        {
            foreach (var row in frame.TopProcesses)
            {
                if (row.Pid == 0 || string.IsNullOrWhiteSpace(row.Name)) continue;
                if (!row.RatesPending)
                {
                    Pick(ref cpu, row, row.CpuPct);
                    Pick(ref disk, row, row.IoMbSec);
                }
                Pick(ref mem, row, row.PrivateWsMb);
                Pick(ref commit, row, row.CommitMb);
                if (frame.Summary.PerProcessNetRecorded && row.CreateTime > 0 &&
                    row.NetDownBytesSec >= 0 && row.NetUpBytesSec >= 0)
                    Pick(ref net, row, row.NetDownBytesSec + row.NetUpBytesSec);
            }
        }
        return new(timestamp, cpu, mem, commit, disk, net);
    }

    private static void Pick(ref HistoryLeader? best, HistoryTopProcess row, double value)
    {
        if (double.IsFinite(value) && value > (best?.Value ?? 0))
            best = new HistoryLeader(row.Name, row.Pid, value, row.CreateTime);
    }
}
