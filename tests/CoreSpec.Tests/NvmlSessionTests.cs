using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class NvmlSessionTests
{
    private sealed class FakeSource : INvmlSource
    {
        public NvmlProcessIdentity Worker => default;
        public int Calls;
        public bool Closed;
        public IReadOnlyList<NvmlGpuSnapshot> ReadAll() => new[]
        {
            new NvmlGpuSnapshot(0, "独显", ++Calls, null, 1024, null, null, null, 0, 5, 0, 0)
        };
        public void Dispose() => Closed = true;
    }

    [Fact]
    public void BoundedChannelRequiresHandshakeAndExplicitReadBeforeOpeningNvml()
    {
        foreach (var bytes in new byte[][] { Array.Empty<byte>(), new byte[] { 1 }, new byte[] { 0x43 }, new byte[] { 0x43, 4 } })
        {
            bool opened = false;
            NvmlSession.Serve(new MemoryStream(bytes), Stream.Null, () => { opened = true; return null; });
            Assert.False(opened);
        }
        using var input = new MemoryStream(new byte[] { 0x43, 1, 1, 4, 1 });
        using var output = new MemoryStream();
        var source = new FakeSource();
        Assert.Equal(0, NvmlSession.Serve(input, output, () => source));
        Assert.True(source.Closed);
        Assert.Equal(2, source.Calls);
        output.Position = 0;
        using var reader = new BinaryReader(output);
        Assert.Equal(0x43, reader.ReadByte());
        var gpu = Assert.Single(NvmlSession.ReadReply(reader)!);
        Assert.Equal("独显", gpu.Name);
        Assert.Equal((uint)5, gpu.PciBus);
        Assert.Null(gpu.TemperatureC);
        Assert.Equal(2d, Assert.Single(NvmlSession.ReadReply(reader)!).GpuUtilPct);
        Assert.Equal(output.Length, output.Position);
    }

    [Fact]
    public void DriverUnavailableOrTruncatedMessagesNeverProduceAReading()
    {
        using var input = new MemoryStream(new byte[] { 0x43, 1 });
        using var output = new MemoryStream();
        Assert.Equal(0, NvmlSession.Serve(input, output, () => null));
        output.Position = 1;
        using var reader = new BinaryReader(output);
        Assert.Null(NvmlSession.ReadReply(reader));
        static void Decode(int length)
        {
            using var source = new BinaryReader(new MemoryStream(BitConverter.GetBytes(length)));
            NvmlSession.ReadReply(source);
        }
        Assert.Throws<InvalidDataException>(() => Decode(-1));
        Assert.Throws<InvalidDataException>(() => Decode(32769));
        Assert.Throws<EndOfStreamException>(() => Decode(200));
    }

    [Fact]
    public void ChecksFullWorkerIdentityAndDoesNotDependOnAnExecutableName()
    {
        var worker = new NvmlProcessIdentity(41, 130000000000000001);
        Assert.True(worker.Matches(41, 130000000000000001));
        Assert.False(worker.Matches(41, 130000000000000000));
        Assert.False(worker.Matches(42, 130000000000000001));
        Assert.False(default(NvmlProcessIdentity).Matches(0, 0));
        using var a = new MemoryStream(new byte[] { 42, 3 });
        using var b = new MemoryStream(new byte[] { 42, 4 });
        Assert.NotEqual(NvmlSession.Fingerprint(a), NvmlSession.Fingerprint(b));
        var cancelled = new NvmlSession();
        Assert.Null(cancelled.Open(new CancellationToken(true)));
        Assert.True(cancelled.Exited);
    }

    [Fact]
    public async Task ExpiredPreviewDeadlineIsNotASuccessfulGpuFrame()
    {
        using var wait = new ManualResetEventSlim();
        using var sampler = new GpuTelemetrySampler(null, token =>
        {
            wait.Wait(2000);
            return new GpuTelemetry(true, Array.Empty<GpuDeviceTelemetry>());
        });
        sampler.SetActive(true);
        sampler.EnsureSampledNow(50);
        Assert.Equal(0, sampler.SampledFrames);
        Assert.False(sampler.Latest.Enabled);
        sampler.SetActive(false);
        wait.Set();
        Assert.True(await sampler.WaitForResourcesReleasedAsync());
        Assert.Equal(0, sampler.SampledFrames);
    }

    [Fact]
    public void UnprivilegedWorkerCheck_PreservesIsStandardProcessContract()
    {
        if (!OperatingSystem.IsWindows()) return;
        bool standard = NvmlSession.IsStandardProcess();
        bool unprivileged = NvmlSession.IsUnprivilegedWorkerProcess();
        if (standard)
            Assert.True(unprivileged);
        Assert.False(NvmlSession.IsRestrictedMediumToken(IntPtr.Zero));
    }

    [Fact]
    public void RestrictedMediumToken_CreatedFromCurrentToken_PassesAllFourChecks()
    {
        if (!OperatingSystem.IsWindows()) return;
        if (!Advapi32Api.OpenProcessToken(
                Kernel32Api.GetCurrentProcess(),
                NativeConstants.TOKEN_DUPLICATE | NativeConstants.TOKEN_ASSIGN_PRIMARY |
                NativeConstants.TOKEN_QUERY | NativeConstants.TOKEN_ADJUST_DEFAULT |
                NativeConstants.TOKEN_ADJUST_SESSIONID,
                out IntPtr hSelf))
            return;

        IntPtr hRestricted = IntPtr.Zero;
        try
        {
            unsafe
            {
                byte* adminSid = stackalloc byte[68];
                uint adminSize = 68;
                Assert.True(Advapi32Api.CreateWellKnownSid(NativeConstants.WinBuiltinAdministratorsSid, IntPtr.Zero, (IntPtr)adminSid, ref adminSize));
                var disable = new SID_AND_ATTRIBUTES { Sid = (IntPtr)adminSid, Attributes = 0 };
                Assert.True(Advapi32Api.CreateRestrictedToken(
                    hSelf, NativeConstants.DISABLE_MAX_PRIVILEGE, 1, ref disable, 0, IntPtr.Zero, 0, IntPtr.Zero, out hRestricted));

                byte* mediumSid = stackalloc byte[68];
                uint mediumSize = 68;
                Assert.True(Advapi32Api.CreateWellKnownSid(NativeConstants.WinMediumLabelSid, IntPtr.Zero, (IntPtr)mediumSid, ref mediumSize));
                uint tmlLen = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() +
                              Advapi32Api.GetLengthSid((IntPtr)mediumSid);
                byte* tmlBuf = stackalloc byte[(int)tmlLen];
                var tml = (TOKEN_MANDATORY_LABEL*)tmlBuf;
                tml->Label.Sid = (IntPtr)mediumSid;
                tml->Label.Attributes = NativeConstants.SE_GROUP_INTEGRITY;
                Assert.True(Advapi32Api.SetTokenInformation(hRestricted, NativeConstants.TokenIntegrityLevel, (IntPtr)tmlBuf, tmlLen));

                Assert.True(NvmlSession.IsRestrictedMediumToken(hRestricted));
                // Unrestricted original token must NOT pass restricted check when elevated or missing TokenHasRestrictions.
                Assert.False(NvmlSession.IsRestrictedMediumToken(hSelf));
            }
        }
        finally
        {
            if (hRestricted != IntPtr.Zero) Kernel32Api.CloseHandle(hRestricted);
            Kernel32Api.CloseHandle(hSelf);
        }
    }
}
