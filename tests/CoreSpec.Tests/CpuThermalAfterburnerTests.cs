using System.Runtime.InteropServices;
using System.Text;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class CpuThermalAfterburnerTests
{
    private static readonly int HeaderSize = Marshal.SizeOf<MAHM_SHARED_MEMORY_HEADER>();
    private static readonly int EntrySize = Marshal.SizeOf<MAHM_SHARED_MEMORY_ENTRY>();

    private static byte[] BuildBuffer(
        uint signature = CpuThermalBridgeReader.AfterburnerSignature,
        uint version = CpuThermalBridgeReader.AfterburnerMinVersion,
        uint? headerSizeOverride = null,
        uint? entrySizeOverride = null,
        uint? numEntriesOverride = null,
        params (string Name, string Units, float Data)[] entries)
    {
        uint hdrSz = headerSizeOverride ?? (uint)HeaderSize;
        uint entSz = entrySizeOverride ?? (uint)EntrySize;
        uint count = numEntriesOverride ?? (uint)entries.Length;

        int totalLen = checked((int)(HeaderSize + entries.Length * EntrySize));
        if (hdrSz >= HeaderSize && hdrSz <= 4096 && entSz >= EntrySize && entSz <= 4096 && entries.Length > 0)
        {
            totalLen = Math.Max(totalLen, checked((int)(hdrSz + entries.Length * entSz)));
        }

        byte[] buf = new byte[Math.Max(totalLen, HeaderSize)];
        var header = new MAHM_SHARED_MEMORY_HEADER
        {
            dwSignature = signature,
            dwVersion = version,
            dwHeaderSize = hdrSz,
            dwNumEntries = count,
            dwEntrySize = entSz,
            time = 1700000000,
            dwNumGpuEntries = 0,
            dwGpuEntrySize = 0
        };
        MemoryMarshal.Write(buf.AsSpan(0, HeaderSize), ref header);

        int stride = (int)Math.Max(entSz, (uint)EntrySize);
        int baseOffset = (int)Math.Max(hdrSz, (uint)HeaderSize);
        for (int i = 0; i < entries.Length; i++)
        {
            int off = baseOffset + i * stride;
            if (off + EntrySize > buf.Length) break;
            WriteAscii(buf, off + 0, 260, entries[i].Name);
            WriteAscii(buf, off + 260, 260, entries[i].Units);
            MemoryMarshal.Write(buf.AsSpan(off + 1300, 4), ref entries[i].Data);
        }

        return buf;
    }

    private static void WriteAscii(byte[] buf, int offset, int maxLen, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        int len = Math.Min(bytes.Length, maxLen - 1);
        bytes.AsSpan(0, len).CopyTo(buf.AsSpan(offset, len));
        buf[offset + len] = 0;
    }

    [Fact]
    public void StructLayoutsMatchAfterburnerV2Abi()
    {
        Assert.Equal(32, HeaderSize);
        Assert.Equal(1324, EntrySize);
    }

    [Fact]
    public void ParsesPackageAndOneBasedCoreTemperatures()
    {
        byte[] buf = BuildBuffer(entries: new[]
        {
            ("GPU temperature", "°C", 55.2f),
            ("CPU temperature", "°C", 41.04f),
            ("CPU1 temperature", "°C", 39.26f),
            ("CPU2 temperature", "°C", 40.75f),
            ("CPU20 temperature", "°C", 43.91f),
            ("CPU1 usage", "%", 18.5f),
            ("CPU0 temperature", "°C", 99.0f) // invalid 0-based index, must be ignored
        });

        Assert.True(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(buf, out double? pkg, out var cores));
        Assert.Equal(41.0, pkg);
        Assert.Equal(3, cores.Count);
        Assert.Equal(39.3, cores[0]);
        Assert.Equal(40.8, cores[1]);
        Assert.Equal(43.9, cores[19]);
        Assert.False(cores.ContainsKey(2));
    }

    [Fact]
    public void ConvertsFahrenheitUnitsToCelsius()
    {
        byte[] buf = BuildBuffer(entries: new[]
        {
            ("CPU temperature", "°F", 104.0f),
            ("CPU1 temperature", "F", 122.0f)
        });

        Assert.True(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(buf, out double? pkg, out var cores));
        Assert.Equal(40.0, pkg);
        Assert.Equal(50.0, cores[0]);
    }

    [Fact]
    public void RejectsSentinelsAndOutOfRangeValues()
    {
        byte[] buf = BuildBuffer(entries: new[]
        {
            ("CPU temperature", "°C", float.MaxValue),
            ("CPU1 temperature", "°C", 1e30f),
            ("CPU2 temperature", "°C", float.NaN),
            ("CPU3 temperature", "°C", float.PositiveInfinity),
            ("CPU4 temperature", "°C", -25.0f),
            ("CPU5 temperature", "°C", 150.0f)
        });

        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(buf, out double? pkg, out var cores));
        Assert.Null(pkg);
        Assert.Empty(cores);
    }

    [Fact]
    public void RejectsBadHeaderOrOverflowBounds()
    {
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(ReadOnlySpan<byte>.Empty, out _, out _));

        // Bad signature
        var badSig = BuildBuffer(signature: 0x12345678u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(badSig, out _, out _));

        // Version < 2.0
        var badVer = BuildBuffer(version: 0x00010000u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(badVer, out _, out _));

        // Header size too small
        var badHdr = BuildBuffer(headerSizeOverride: 16u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(badHdr, out _, out _));

        // Entry size too small / too large
        var smallEntry = BuildBuffer(entrySizeOverride: 1000u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(smallEntry, out _, out _));
        var hugeEntry = BuildBuffer(entrySizeOverride: 70000u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(hugeEntry, out _, out _));

        // Num entries 0 / > 4096 / overflows buffer
        var zeroCount = BuildBuffer(numEntriesOverride: 0u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(zeroCount, out _, out _));
        var tooMany = BuildBuffer(numEntriesOverride: 5000u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(tooMany, out _, out _));
        var truncated = BuildBuffer(numEntriesOverride: 10u, entries: new[] { ("CPU temperature", "°C", 45f) });
        Assert.False(CpuThermalBridgeReader.TryParseAfterburnerSharedMemory(truncated, out _, out _));
    }

    [Fact]
    public void CpuThermalMapGuardsAfterburnerHtMismatchAndMapsFullNonHt()
    {
        var nonHtCores = new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 0),
            new CoreTopologyInfo(1, 1, 1, CoreClusterType.Performance, "P1", 0),
            new CoreTopologyInfo(2, 2, 0, CoreClusterType.Efficiency, "E0", 0),
            new CoreTopologyInfo(3, 3, 0, CoreClusterType.Efficiency, "E1", 0)
        };
        var topology = new CpuTopology("Core Ultra", 4, 4, true, 2, 2, 0, nonHtCores);
        var cpu = new CpuTelemetry("Core Ultra", 4, 4, true, 2, 2, 0, null, 10, null, 0.4,
            8, 2, 0, 0, null, nonHtCores.Select(c => new CoreSample(c.LogicalIndex, c.Label, c.Label[..1],
                10, 8, 2, 0, 0, null, null)).ToArray());

        var map = new CpuThermalMap(topology, 1);

        // Fewer entries than logical slots (e.g. HT/SMT machine): keep PackageTempC only
        var partialAb = new CpuThermalSnapshot(48.0, new Dictionary<int, double> { [0] = 45.0, [1] = 46.0 }, "afterburner");
        var partialApplied = map.Apply(cpu, partialAb);
        Assert.Equal("afterburner", partialApplied.TempSource);
        Assert.Equal(48.0, partialApplied.PackageTempC);
        Assert.All(partialApplied.Cores, c => Assert.Null(c.TempC));

        // Full logical coverage: maps 1:1 by sample.Index
        var fullAb = new CpuThermalSnapshot(48.0, new Dictionary<int, double>
        {
            [0] = 45.0, [1] = 46.0, [2] = 41.0, [3] = 42.0
        }, "afterburner");
        var fullApplied = map.Apply(cpu, fullAb);
        Assert.Equal("afterburner", fullApplied.TempSource);
        Assert.Equal(48.0, fullApplied.PackageTempC);
        Assert.Equal(new double?[] { 45.0, 46.0, 41.0, 42.0 }, fullApplied.Cores.Select(c => c.TempC));

        // Multi-group: never maps per-core temps
        var multiGroup = new CpuThermalMap(topology, 2).Apply(fullApplied, fullAb);
        Assert.Equal(48.0, multiGroup.PackageTempC);
        Assert.All(multiGroup.Cores, c => Assert.Null(c.TempC));
    }

    [Fact]
    public void LiveBridgeSampleDoesNotThrowAndReportsKnownSource()
    {
        using var reader = new CpuThermalBridgeReader();
        var snap = reader.Sample(forceRefresh: true);
        Assert.Contains(snap.TempSource, new[] { "hwinfo", "afterburner", "acpi_zone", "unavailable" });
    }
}
