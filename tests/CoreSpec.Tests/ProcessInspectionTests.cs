using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class ProcessInspectionTests
{
    [Theory]
    [InlineData(0u, true)]
    [InlineData(3u, true)]
    [InlineData(8u, true)]
    [InlineData(9u, null)]
    [InlineData(0xfffffffeu, false)]
    [InlineData(0xffffffffu, null)]
    public void WindowsProtectionIsNotABooleanFlag(uint level, bool? expected) =>
        Assert.Equal(expected, ProcessMetadataCache.DecodeProtectionLevel(level));

    [Theory]
    [InlineData("PID 567", null, null, null)]
    [InlineData("dwm.exe", false, null, "L3")]
    [InlineData("AUDIODG.EXE", false, null, "L2")]
    [InlineData("msedgewebview2.exe", false, null, null)]
    [InlineData("msedgewebview2.exe", false, true, "L3")]
    [InlineData("standalone.exe", true, null, "L3")]
    [InlineData("standalone.exe", false, null, null)]
    public void MissingRowDoesNotInventLowestRiskOrOwnership(string name, bool? critical, bool? owner, string? expected) =>
        Assert.Equal(expected, ProcessMetadataCache.InspectionRisk(567, name, null, critical, owner));

    [Fact]
    public void GPUCompatibilityNeedsPositiveEvidenceOfAnOrdinaryUnrelatedInstance()
    {
        using var cache = new ProcessMetadataCache();
        var unobserved = cache.InspectProcessDetail(567, 0, "PID 567", null, false, Array.Empty<NetworkConnectionEntry>());
        Assert.Null(unobserved.RiskLevel);
        Assert.Null(unobserved.IsSelfOrOwned);
        var ordinary = unobserved with { CreateTime = 100, RiskLevel = "L0", IsSelfOrOwned = false, IsCritical = false, ReadReason = "ok" };
        Assert.True(ordinary.CanTryLegacyGpuRead);
        Assert.False((ordinary with { CreateTime = 0 }).CanTryLegacyGpuRead);
        Assert.False((ordinary with { IsSelfOrOwned = null }).CanTryLegacyGpuRead);
        Assert.False((ordinary with { IsSelfOrOwned = true }).CanTryLegacyGpuRead);
        Assert.False((ordinary with { IsWindowsProtected = true }).CanTryLegacyGpuRead);
        Assert.False((ordinary with { RiskLevel = null }).CanTryLegacyGpuRead);
        Assert.False((ordinary with { RiskLevel = "L2" }).CanTryLegacyGpuRead);
        Assert.False((ordinary with { IsCritical = null }).CanTryLegacyGpuRead);
        Assert.False((ordinary with { ReadReason = "unverified" }).CanTryLegacyGpuRead);
    }

    [Fact]
    public void BrowserDescendantsIncludeDeepReverseOrderButNotUnrelatedOrReusedParents()
    {
        static RawProcessRecord Row(uint pid, uint parent, long created) =>
            new() { Pid = pid, ParentPid = parent, CreateTime = created, Name = "msedgewebview2.exe" };
        var index = new OwnedProcessIndex();
        var raw = new List<RawProcessRecord>
        {
            Row(50, 40, 50), Row(45, 40, 45), Row(40, 30, 40), Row(30, 20, 30), Row(20, 10, 20),
            Row(10, 1, 10), Row(2, 1, 2), Row(60, 20, 11), Row(70, 71, 60), Row(71, 70, 60),
            Row(80, 10, 0), Row(81, 80, 100)
        };
        Assert.True(index.Refresh(raw, 1, 10).SetEquals(new uint[] { 1, 10, 20, 30, 40, 45, 50 }));
        Assert.True(index.Refresh(raw, 1, 70).SetEquals(new uint[] { 1, 70, 71 }));
        Assert.True(index.Refresh(raw, 1, 0).SetEquals(new uint[] { 1 }));
        raw.RemoveAll(p => p.Pid == 30);
        Assert.True(index.Refresh(raw, 1, 10).SetEquals(new uint[] { 1, 10, 20 }));
        Assert.True(index.Refresh(raw, 1, 80).SetEquals(new uint[] { 1, 80 }));
        raw.RemoveAll(p => p.Pid == 10);
        Assert.True(index.Refresh(raw, 1, 10).SetEquals(new uint[] { 1, 10 }));
    }

    [Theory]
    [InlineData(true, false, "child.exe", true)]
    [InlineData(false, true, "app.exe", true)]
    [InlineData(false, null, "app.exe", true)]
    [InlineData(false, false, null, true)]
    [InlineData(false, false, "dwm.exe", true)]
    [InlineData(false, false, "audiodg.exe", true)]
    [InlineData(false, false, "explorer.exe", false)]
    [InlineData(false, false, "app.exe", false)]
    public void GpuProtectionDoesNotSuppressTheGetter(bool owned, bool? critical, string? name, bool readOnly)
    {
        var handle = new IntPtr(123);
        int reads = 0;
        var result = ProcessController.ReadGpuPriority(handle, 1234, owned, critical, name,
            (IntPtr actual, out D3DKMT_SCHEDULINGPRIORITYCLASS priority) =>
            {
                Assert.Equal(handle, actual);
                reads++;
                priority = (D3DKMT_SCHEDULINGPRIORITYCLASS)0;
                return NativeConstants.STATUS_SUCCESS;
            });
        Assert.Equal(1, reads);
        Assert.Equal(0, result.GpuPriority);
        Assert.True(result.Supported);
        Assert.Equal("ok", result.Reason);
        Assert.Equal(readOnly, result.ReadOnly);
    }

    [Theory]
    [InlineData(NativeConstants.STATUS_ACCESS_DENIED, "audiodg.exe", "access_denied", true)]
    [InlineData(NativeConstants.STATUS_ACCESS_DENIED, "app.exe", "access_denied", false)]
    [InlineData(NativeConstants.STATUS_PRIVILEGE_NOT_HELD, "app.exe", "access_denied", false)]
    [InlineData(NativeConstants.STATUS_NOT_SUPPORTED, "app.exe", "unsupported", true)]
    [InlineData(NativeConstants.STATUS_INVALID_PARAMETER, "app.exe", "unknown", true)]
    [InlineData(NativeConstants.STATUS_SUCCESS, "app.exe", "unknown", true)]
    public void FailedOrInvalidGpuReadCannotInventCurrentLevel(int status, string name, string reason, bool readOnly)
    {
        var result = ProcessController.ReadGpuPriority(new IntPtr(123), 1234, false, false, name,
            (IntPtr _, out D3DKMT_SCHEDULINGPRIORITYCLASS priority) =>
            {
                priority = (D3DKMT_SCHEDULINGPRIORITYCLASS)6;
                return status;
            });
        Assert.Null(result.GpuPriority);
        Assert.False(result.Supported);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(readOnly, result.ReadOnly);
    }

    [Fact]
    public void CreationTimeReadFailureIsNotEvidenceOfExit()
    {
        const long ct = 133712345678901234;
        Assert.Equal("ok", ProcessMetadataCache.InspectionIdentity(ct, true, ct, 0));
        Assert.Equal("exited", ProcessMetadataCache.InspectionIdentity(ct, true, ct + 1, 0));
        Assert.Equal("unverified", ProcessMetadataCache.InspectionIdentity(ct, false, 0, NativeConstants.ERROR_INVALID_PARAMETER));
        Assert.Equal("access_denied", ProcessMetadataCache.InspectionIdentity(ct, false, 0, NativeConstants.ERROR_ACCESS_DENIED));
    }

    [Theory]
    [InlineData(4, "kernel_pseudo")]
    [InlineData(1234, "unverified")]
    public void NoIdentityDoesNotTriggerNativeReadsOrInventDefaults(int pid, string reason)
    {
        using var cache = new ProcessMetadataCache();
        var detail = cache.InspectProcessDetail((uint)pid, 0, "app.exe", "L3", false, Array.Empty<NetworkConnectionEntry>());
        Assert.Equal(reason, detail.ReadReason);
        Assert.Equal(reason, detail.CommandLineDenyReason);
        Assert.Equal("未知", detail.PriorityName);
        Assert.Null(detail.IsCritical);
        Assert.Null(detail.IsEcoMode);
        Assert.Null(detail.PriorityBoostDisabled);
        Assert.Null(detail.DefaultCpuSetIds);
        Assert.True(detail.GpuPriorityReadOnly);
        Assert.Equal(0, cache.EnqueuedCount);
    }

    [Fact]
    public void EfficiencyNeedsPositiveEvidenceOrTwoKnownNegatives()
    {
        Assert.Equal("未知", ProcessMetadataCache.PriorityToLabel(0));
        Assert.True(ProcessMetadataCache.ResolveEcoMode(0, true));
        Assert.True(ProcessMetadataCache.ResolveEcoMode(NativeConstants.IDLE_PRIORITY_CLASS, null));
        Assert.Null(ProcessMetadataCache.ResolveEcoMode(0, false));
        Assert.Null(ProcessMetadataCache.ResolveEcoMode(NativeConstants.NORMAL_PRIORITY_CLASS, null));
        Assert.False(ProcessMetadataCache.ResolveEcoMode(NativeConstants.NORMAL_PRIORITY_CLASS, false));
    }
}
