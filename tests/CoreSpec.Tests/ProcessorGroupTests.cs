using System.Buffers.Binary;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;
using Counter = CoreSpec.Native.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION;
using Power = CoreSpec.Native.PROCESSOR_POWER_INFORMATION;

namespace CoreSpec.Tests;

// No Windows queries: the same slice boundaries and return-length checks as
// production are exercised by writing distinct values to the caller's span.
public sealed class ProcessorGroupTests
{
    private static ProcessorGroupPlan Plan(params int[] counts) =>
        ProcessorGroupPlan.FromCounts(counts, (uint)counts.Sum());

    private static byte[] CpuSets(params int[] counts)
    {
        var records = new byte[counts.Sum() * 32];
        int offset = records.Length;
        for (int group = 0; group < counts.Length; group++)
        {
            for (int bit = 0; bit < counts[group]; bit++)
            {
                // Intentionally place every record in reverse order.
                offset -= 32;
                var row = records.AsSpan(offset, 32);
                BinaryPrimitives.WriteUInt32LittleEndian(row, 32);
                BinaryPrimitives.WriteUInt32LittleEndian(row[8..], (uint)(1000 + group * 64 + bit));
                BinaryPrimitives.WriteUInt16LittleEndian(row[12..], (ushort)group);
                row[14] = (byte)bit;
                row[15] = (byte)(bit / 2);
                row[18] = (byte)(group == 0 ? 1 : 0);
            }
        }
        return records;
    }

    [Theory]
    [InlineData(new int[] { 1 })]
    [InlineData(new int[] { 64 })]
    [InlineData(new int[] { 48, 48 })]
    [InlineData(new int[] { 64, 1 })]
    [InlineData(new int[] { 3, 5, 1 })]
    public void QueryUsesExactGroupSlicesAndTopologyOrder(int[] counts)
    {
        using var reader = new NtSystemSnapshotReader();
        var plan = Plan(counts);
        int total = counts.Sum();
        var topology = CpuTopologyDetector.Build("fixture", plan, CpuSets(counts), Array.Empty<Power>(), 2);
        var storage = new Counter[total + 2];
        storage[0].IdleTime = storage[^1].IdleTime = -1;
        int calls = 0;
        int Query(int info, ushort? group, uint inputBytes, IntPtr output, uint bytes, out uint returned)
        {
            Assert.Equal(8, info);
            Assert.Equal(counts.Length == 1 ? null : (ushort?)calls, group);
            Assert.Equal(counts.Length == 1 ? 0u : 2u, inputBytes);
            Assert.Equal((uint)(counts[calls] * 48), bytes);
            for (int bit = 0; bit < counts[calls]; bit++)
                Marshal.WriteInt64(output, bit * 48, 1000L + calls * 64 + bit);
            calls++;
            returned = bytes;
            return 0;
        }

        Assert.Equal(total, reader.ReadProcessorPerformance(storage.AsSpan(1, total), plan, Query));
        Assert.Equal(counts.Length, calls);
        Assert.Equal(-1, storage[0].IdleTime);
        Assert.Equal(-1, storage[^1].IdleTime);
        Assert.Equal(total, topology.LogicalCoreCount);
        Assert.Equal(counts.Sum(n => (n + 1) / 2), topology.PhysicalCoreCount);
        for (int i = 0; i < total; i++)
        {
            var core = topology.Cores[i];
            Assert.Equal(core.Group * 64 + core.LogicalProcessorIndex, core.LogicalIndex);
            Assert.Equal(1000L + core.LogicalIndex, storage[i + 1].IdleTime);
            Assert.Equal((long)core.CpuSetId, storage[i + 1].IdleTime);
        }
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -48)]
    [InlineData(0, -1)]
    [InlineData(0, 1)]
    [InlineData(0, 48)]
    public void FailedOrMalformedMiddleGroupInvalidatesWholeSample(int status, int difference)
    {
        using var reader = new NtSystemSnapshotReader();
        var plan = Plan(2, 3, 4);
        int calls = 0;
        int Query(int info, ushort? group, uint inputBytes, IntPtr output, uint bytes, out uint returned)
        {
            calls++;
            returned = (uint)(bytes + (group == 1 ? difference : 0));
            return group == 1 ? status : 0;
        }

        Assert.Equal(0, reader.ReadProcessorPerformance(new Counter[9], plan, Query));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void MissingExtendedQueryCannotFallBackToCurrentThreadGroup()
    {
        using var reader = new NtSystemSnapshotReader();
        var plan = Plan(2, 3);
        int calls = 0;
        int Query(int info, ushort? group, uint inputBytes, IntPtr output, uint bytes, out uint returned)
        {
            calls++;
            Assert.NotNull(group);
            throw new EntryPointNotFoundException();
        }

        Assert.Equal(0, reader.ReadProcessorPerformance(new Counter[5], plan, Query));
        Assert.Equal(0, reader.ReadProcessorPerformance(new Counter[5], plan, Query));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void InvalidGroupsAndCapacityNeverReachQuery()
    {
        using var reader = new NtSystemSnapshotReader();
        static int Unexpected(int info, ushort? group, uint inputBytes, IntPtr output, uint bytes, out uint returned) =>
            throw new InvalidOperationException("Unexpected native query");
        Assert.Same(ProcessorGroupPlan.Unavailable, Plan());
        Assert.Same(ProcessorGroupPlan.Unavailable, Plan(1, 0));
        Assert.Same(ProcessorGroupPlan.Unavailable, Plan(65));
        Assert.Same(ProcessorGroupPlan.Unavailable, ProcessorGroupPlan.FromCounts(new[] { 32, 32 }, 63));
        Assert.Equal(0, reader.ReadProcessorPerformance(new Counter[2], ProcessorGroupPlan.Unavailable, Unexpected));
        Assert.Equal(0, reader.ReadProcessorPerformance(new Counter[3], Plan(2), Unexpected));
        Assert.Equal(0, reader.ReadProcessorPerformance(new Counter[1], Plan(1, 1), Unexpected));
    }

    [Fact]
    public void UnverifiedCpuSetRecordsCannotSupplyControlIdentities()
    {
        var duplicateId = CpuSets(2, 3);
        duplicateId.AsSpan(8, 4).CopyTo(duplicateId.AsSpan(40));
        var duplicateBit = CpuSets(2, 3);
        duplicateBit[14] = duplicateBit[46];
        var hole = CpuSets(2, 3);
        hole[14] = 3;
        var overflow = CpuSets(2, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(overflow.AsSpan(32), uint.MaxValue);
        foreach (var raw in new[] { Array.Empty<byte>(), CpuSets(2, 3)[..^1], CpuSets(3, 2),
            CpuSets(2, 0, 3), duplicateId, duplicateBit, hole, overflow })
        {
            var topology = CpuTopologyDetector.Build("fixture", Plan(2, 3), raw, Array.Empty<Power>(), 1);
            Assert.Equal(new[] { 0, 1, 64, 65, 66 }, topology.Cores.Select(c => c.LogicalIndex));
            Assert.Equal(0, topology.PhysicalCoreCount);
            Assert.False(topology.IsHeterogeneous);
            Assert.All(topology.Cores, core =>
            {
                Assert.Equal(-1, core.CoreIndex);
                Assert.Equal(0u, core.CpuSetId);
            });
        }
    }

    [Fact]
    public void UnknownGroupCountsPermitReadOnlyDisplayNotAQueryPlan()
    {
        var sets = CpuTopologyDetector.Build("fixture", ProcessorGroupPlan.Unavailable,
            CpuSets(48, 48), Array.Empty<Power>(), 2);
        Assert.Equal(96, sets.LogicalCoreCount);
        Assert.Equal(64, sets.Cores[48].LogicalIndex);
        Assert.All(sets.Cores, core => Assert.Equal(0u, core.CpuSetId));
        var fallback = CpuTopologyDetector.Build("fixture", ProcessorGroupPlan.Unavailable,
            Array.Empty<byte>(), Array.Empty<Power>(), 2);
        Assert.Equal(2, fallback.LogicalCoreCount);
        Assert.Equal(0, fallback.PhysicalCoreCount);
        Assert.False(fallback.AffinityFilterSupported);
    }

    [Fact]
    public void PowerRequiresUniqueCompleteNumberingAndOneVerifiedGroup()
    {
        var first = new Power { Number = 0, MaxMhz = 4200 };
        var second = new Power { Number = 1, MaxMhz = 3400 };
        static CpuTopology Topology(int[] counts, params Power[] power) =>
            CpuTopologyDetector.Build("fixture", Plan(counts), CpuSets(counts), power, 1);
        var valid = Topology(new[] { 2 }, second, first);
        Assert.Equal(new uint[] { 4200, 3400 }, valid.Cores.Select(c => c.NominalMaxMhz));
        Assert.Equal(4.2, valid.BaseClockGhz);
        foreach (var invalid in new[] {
            Topology(new[] { 2 }, first, first),
            Topology(new[] { 2 }, first, new Power { Number = 3, MaxMhz = 2300 }),
            Topology(new[] { 2 }, first, new Power { Number = 1 }),
            Topology(new[] { 2 }, first),
            Topology(new[] { 1, 1 }, first, second) })
        {
            Assert.Equal(0, invalid.BaseClockGhz);
            Assert.All(invalid.Cores, c => Assert.Equal(0u, c.NominalMaxMhz));
        }
    }
}
