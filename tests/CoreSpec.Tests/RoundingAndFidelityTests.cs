using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class RoundingAndFidelityTests
{
    [Theory]
    [InlineData(16.46, 9.24, 6.04, 0.44, 0.74)]
    [InlineData(20.24, 10.06, 10.06, 0.06, 0.06)]
    [InlineData(0.0, 0.0, 0.0, 0.0, 0.0)]
    [InlineData(100.0, 50.05, 49.95, 0.0, 0.0)]
    [InlineData(16.34, 9.2, 6.0, 0.4, 0.74)]
    [InlineData(0.3, 0.14, 0.16, 0.0, 0.0)]
    public void CpuBreakdownReconcilesExactlyToDisplayedTotal(
        double total, double user, double kernel, double dpc, double isr)
    {
        var (t, u, k, d, i) = CpuTimeSampler.ReconcileTenths(total, user, kernel, dpc, isr);
        int totalTenths = (int)Math.Round(t * 10, MidpointRounding.AwayFromZero);
        int sumTenths = (int)Math.Round((u + k + d + i) * 10, MidpointRounding.AwayFromZero);
        Assert.Equal(totalTenths, sumTenths);
        Assert.True(u >= 0 && k >= 0 && d >= 0 && i >= 0);
        if (dpc == 0) Assert.Equal(0, d);
        if (isr == 0) Assert.Equal(0, i);
    }

    [Fact]
    public void MemoryPhysicalUsedReconcilesWithRoundedTotalAndAvailable()
    {
        var pdh = new PdhSampleResult(null, new Dictionary<int, double>(), null, null, null,
            Array.Empty<PdhLogicalDiskSample>());
        // Pick byte counts whose GiB conversions round in a way that would drift under independent rounding.
        ulong totalBytes = (ulong)(47.644 * (1UL << 30));
        ulong availBytes = (ulong)(19.484 * (1UL << 30));
        var status = new MEMORYSTATUSEX { ullTotalPhys = totalBytes, ullAvailPhys = availBytes };
        var mem = SystemTelemetryEngine.ProjectSystemMemory(pdh, null, default, status);
        Assert.Equal(mem.PhysicalTotalGb, Math.Round(mem.PhysicalUsedGb + mem.PhysicalAvailableGb, 2, MidpointRounding.AwayFromZero));
    }

    [Theory]
    [InlineData(0.0, false, "0.0 MiB/s")]
    [InlineData(0.0, true, "0 MiB/s")]
    [InlineData(100.25, false, "100.3 MiB/s")] // AwayFromZero (matches JS .toFixed(1)), not banker's 100.2
    [InlineData(100.35, false, "100.4 MiB/s")]
    [InlineData(1536.0, false, "1536.0 MiB/s")] // Never promotes to GiB/s (matches diskRateLabel & table contract)
    [InlineData(1023.95 / 1024.0, false, "1.0 MiB/s")]
    [InlineData(1023.95 / 1024.0, true, "1 MiB/s")]
    [InlineData(4096.0 / 1048576.0, false, "4.0 KiB/s")]
    [InlineData(500.0 / 1048576.0, true, "500 B/s")]
    [InlineData(0.25 / 1048576.0, false, "<1 B/s")]
    [InlineData(double.NaN, false, "—")]
    [InlineData(-1.0, false, "—")]
    public void FlyoutDiskRateMatchesJsHalfUpAndBinaryMiBStandard(double mibPerSec, bool compact, string expected)
    {
        Assert.Equal(expected, FlyoutHudForm.FormatDiskRate(mibPerSec, compact));
    }

    [Theory]
    [InlineData(0.0, "0.0 MiB")]
    [InlineData(0.02, "<0.1 MiB")]
    [InlineData(0.05, "0.1 MiB")]
    [InlineData(12.34, "12.3 MiB")]
    [InlineData(12.35, "12.4 MiB")]
    [InlineData(100.0, "100 MiB")]
    [InlineData(512.4, "512 MiB")]
    [InlineData(1023.95, "1.00 GiB")]
    [InlineData(1024.0, "1.00 GiB")]
    [InlineData(2048.0, "2.00 GiB")]
    [InlineData(double.NaN, "—")]
    public void FlyoutMemoryMbMatchesFrontendFmtMb(double mb, string expected)
    {
        Assert.Equal(expected, FlyoutHudForm.FormatMemoryMb(mb));
    }

    [Theory]
    [InlineData(0.0, "0.00×")]
    [InlineData(0.004, "<0.01×")]
    [InlineData(0.005, "0.01×")]
    [InlineData(3.455, "3.46×")]
    [InlineData(120.74, "120.74×")]
    [InlineData(1000.4, "1000×")]
    [InlineData(double.NaN, "—")]
    public void FlyoutCommitRatioMatchesFrontendFmtCommitRatio(double ratio, string expected)
    {
        Assert.Equal(expected, FlyoutHudForm.FormatCommitRatio(ratio));
    }

    [Fact]
    public void FlyoutCpuReadoutUsesTwoDecimalEquivCoresMatchingOverview()
    {
        var cpu = new CpuTelemetry("Demo", 20, 14, true, 6, 12, 3.4, 4.2,
            16.3, 21.0, 3.26, 9.2, 6.0, 0.4, 0.7, null, Array.Empty<CoreSample>());
        var (primary, detail) = FlyoutHudForm.CpuReadout(cpu);
        Assert.Equal("16.3%", primary);
        Assert.Equal("3.26/20 核 · 效用 21%", detail);
    }
}
