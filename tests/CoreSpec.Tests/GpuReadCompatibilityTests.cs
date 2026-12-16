using CoreSpec.Control;
using CoreSpec.Native;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace CoreSpec.Tests;

public sealed class GpuReadCompatibilityTests
{
    private const int Denied = NativeConstants.STATUS_ACCESS_DENIED;

    [Theory]
    [InlineData("app.exe", false, false, true, true, Denied, true)]
    [InlineData("app.exe", false, false, false, true, Denied)]
    [InlineData("app.exe", false, false, true, false, Denied)]
    [InlineData("app.exe", false, false, true, true, NativeConstants.STATUS_SUCCESS)]
    [InlineData("app.exe", false, false, true, true, NativeConstants.STATUS_PRIVILEGE_NOT_HELD)]
    [InlineData("app.exe", false, false, true, true, NativeConstants.STATUS_NOT_SUPPORTED)]
    [InlineData("app.exe", true, false, true, true, Denied)]
    [InlineData("app.exe", false, true, true, true, Denied)]
    [InlineData("app.exe", false, null, true, true, Denied)]
    [InlineData("explorer.exe", false, false, true, true, Denied)]
    [InlineData("svchost.exe", false, false, true, true, Denied)]
    [InlineData("dwm.exe", false, false, true, true, Denied)]
    [InlineData("audiodg.exe", false, false, true, true, Denied)]
    [InlineData(null, false, false, true, true, Denied)]
    public void LegacyGetFollowsOnlyExactDeniedOnVerifiedOrdinaryQuery(string? name, bool owned, bool? critical,
        bool full, bool sameUser, int status, bool expectedRetry = false)
    {
        using var handle = new SafeProcessHandle(new IntPtr(123), ownsHandle: false);
        int standard = 0, legacy = 0;
        var result = ProcessController.InspectGpuOnQuery(handle, full,
            _ => new(1234, owned, critical, name),
            (IntPtr h, out D3DKMT_SCHEDULINGPRIORITYCLASS level) =>
            {
                Assert.False(handle.IsClosed);
                Assert.Equal(handle.DangerousGetHandle(), h);
                standard++;
                level = 0;
                return status;
            }, _ => sameUser, image =>
            {
                Assert.True(handle.IsClosed);
                Assert.Equal(name, image);
                legacy++;
                return new(2, true, "ok");
            });
        Assert.True(handle.IsClosed);
        Assert.Equal(1, standard);
        Assert.Equal(expectedRetry ? 1 : 0, legacy);
        Assert.Equal(expectedRetry ? 2 : status == NativeConstants.STATUS_SUCCESS ? 0 : (int?)null, result.GpuPriority);
    }
}
