namespace CoreSpec.Telemetry;

/// <summary>
/// The first signal driving the tray colour. The history ring stores the
/// measurement and matching threshold, not a formatted string or a process.
/// </summary>
public readonly record struct LoadPressure(string Metric, double Value, double Threshold, string Level)
{
    internal const double PhysicalCritical = 95;
    internal const double CpuSpike = 85;
    internal const double TrayCommitSpike = 88;
    internal const double DiskSpike = 400;

    public static LoadPressure? Evaluate(CpuTelemetry cpu, MemoryTelemetry memory, DiskTelemetry disk)
    {
        if (memory.PhysicalTotalGb > 0 && memory.PhysicalUsedPct >= PhysicalCritical) return new("mem", memory.PhysicalUsedPct, PhysicalCritical, "crit");
        if (memory.CommitPct is double critical && critical >= 92) return new("commit", critical, 92, "crit");
        if (cpu.TimeAvailable && cpu.TimePct >= 90) return new("cpu", cpu.TimePct, 90, "crit");
        if (disk.MaxLatencyMs is double latency && latency >= 100) return new("latency", latency, 100, "crit");
        if (memory.PhysicalTotalGb > 0 && memory.PhysicalUsedPct >= 82) return new("mem", memory.PhysicalUsedPct, 82, "warn");
        if (memory.CommitPct is double warning && warning >= 75) return new("commit", warning, 75, "warn");
        if (cpu.TimeAvailable && cpu.DpcPct >= 8) return new("dpc", cpu.DpcPct, 8, "warn");
        if (cpu.TimeAvailable && cpu.TimePct >= 65) return new("cpu", cpu.TimePct, 65, "warn");
        if (disk.TotalQueueDepth is double queue && queue >= 4) return new("queue", queue, 4, "warn");
        return null;
    }

    public string ShortLabel() => Metric switch
    {
        "mem" => $"内存 {Value:0}%",
        "commit" => $"提交 {Value:0}%",
        "cpu" => $"CPU {Value:0}%",
        "dpc" => $"DPC {Value:0.#}%",
        "latency" => $"延迟 {Value:0}ms",
        "queue" => $"队列 {Value:0.#}",
        _ => "负载偏高"
    };

    internal string Describe() => Metric switch
    {
        "latency" => $"磁盘响应 {Value:0.#} ms · 提示线 {Threshold} ms",
        "queue" => $"磁盘队列 {Value:0.#} · 提示线 {Threshold}",
        _ => $"{ShortLabel()} · 提示线 {Threshold}%"
    };
}
