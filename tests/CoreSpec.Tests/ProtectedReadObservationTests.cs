using System.Runtime.InteropServices;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[Collection("Native control")]
public sealed class ProtectedReadObservationTests
{
    private const string Output = "CORESPEC_READ_TRACE";

    public sealed class ObservationAttribute : FactAttribute
    {
        public ObservationAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Output)))
                Skip = "Opt-in self inspection: set " + Output;
            // Static TOKEN_QUERY check only. No session or device is opened.
            else if (!OperatingSystem.IsWindows() || !NvmlSession.IsStandardProcess())
                Skip = "Requires a verified non-elevated Windows test host.";
        }
    }

    // Compare the two query masks independently of the self-only getter.
    private static object ProbeSelf(bool limited, long expected)
    {
        uint pid = (uint)Environment.ProcessId;
        uint access = limited ? NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION : NativeConstants.PROCESS_QUERY_INFORMATION;
        var handle = Kernel32Api.OpenProcess(access, false, pid);
        if (handle == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            return new { stage = "open", reason = error == NativeConstants.ERROR_ACCESS_DENIED ? "access_denied" : "unknown", nativeStatus = error };
        }
        try
        {
            if (!Kernel32Api.GetProcessTimes(handle, out var ct, out _, out _, out _))
                return new { stage = "identity", reason = "unverified", nativeStatus = Marshal.GetLastWin32Error() };
            Assert.True(expected == ct.ToInt64());
            return GpuReading(ProcessController.ReadGpuPriority(handle, pid, true, ProcessMetadataCache.QueryCritical(handle),
                null, D3dKmtApi.D3DKMTGetProcessSchedulingPriorityClass));
        }
        finally { Kernel32Api.CloseHandle(handle); }
    }

    private static object GpuReading(GpuPriorityCapability reading, string stage = "getter") => new
    {
        stage, readable = reading.Supported, level = reading.GpuPriority, reading.Reason,
        nativeStatus = reading.NtStatus, reading.ReadOnly
    };

    [Observation]
    public void ObserveProtectedSelf()
    {
        Assert.True(NvmlSession.IsStandardProcess());
        string path = Environment.GetEnvironmentVariable(Output)!;
        Assert.True(Path.IsPathFullyQualified(path) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        uint pid = (uint)Environment.ProcessId;
        Assert.True(Kernel32Api.GetProcessTimes(Kernel32Api.GetCurrentProcess(), out var ct, out _, out _, out _));
        long created = ct.ToInt64();
        Assert.True(created > 0);

        using var cache = new ProcessMetadataCache();
        string risk = ProcessClassifier.GetRiskLevel(pid, "testhost.exe", false, isSelfOrOwned: true);
        var detail = cache.InspectProcessDetail(pid, created, "testhost.exe", risk, false, Array.Empty<NetworkConnectionEntry>());
        int getterCalls = 0;
        var controller = new ProcessController(new SuspendedLedgerStore(path + ".unused"), new BoundedLogger(Path.GetDirectoryName(path)),
            null, (IntPtr handle, out D3DKMT_SCHEDULINGPRIORITYCLASS priority) =>
            {
                getterCalls++;
                return D3dKmtApi.D3DKMTGetProcessSchedulingPriorityClass(handle, out priority);
            }, (_, _) => throw new InvalidOperationException("No GPU writes in a read observation."));
        var gpu = controller.InspectGpuPriorityCapability(pid, created);
        IntPtr self = Kernel32Api.GetCurrentProcess(); // borrowed: never close
        Assert.True(Kernel32Api.GetProcessTimes(self, out var same, out _, out _, out _));
        Assert.Equal(created, same.ToInt64());
        var current = ProcessController.ReadGpuPriority(self, pid, true, detail.IsCritical,
            null, D3dKmtApi.D3DKMTGetProcessSchedulingPriorityClass);
        Assert.True(current.ReadOnly);
        var query = ProbeSelf(limited: false, created);
        var limited = ProbeSelf(limited: true, created);
        var job = ObserveJob(path);

        // Do not serialize the detail DTO: it contains the image and command line.
        JsonSerializer.Serialize(output, new
        {
            detail.ReadReason, detail.RiskLevel, detail.IsCritical, detail.IsEcoMode,
            cpuPriorityReadable = detail.PriorityName != "未知",
            detail.IoPriority, detail.MemoryPriority, detail.PriorityBoostDisabled,
            affinityReadable = detail.AffinityMask != 0 && detail.SystemAffinityMask != 0,
            cpuSetCount = detail.DefaultCpuSetIds?.Count,
            imageReadable = !string.IsNullOrEmpty(detail.ExePath),
            commandLineReadable = !detail.CommandLineAccessDenied,
            detail.CommandLineDenyReason, detail.ReadFailures,
            gpu = new { getterCalls, production = GpuReading(gpu, getterCalls == 0 ? "precheck" : "getter"), query, limited, self = GpuReading(current) },
            job
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true });

        Assert.Equal("L3", detail.RiskLevel);
        Assert.Equal("ok", detail.ReadReason);
        Assert.InRange(getterCalls, 1, 2);
        if (current.Supported) Assert.Equal(current.GpuPriority, gpu.GpuPriority);
        Assert.True(gpu.ReadOnly);
        Assert.Equal(gpu.Supported, gpu.GpuPriority.HasValue);
    }

    private static object ObserveJob(string path)
    {
        var owned = new HashSet<uint>();
        int reads = 0;
        var controller = new ProcessController(new SuspendedLedgerStore(path + ".unused"),
            new BoundedLogger(Path.GetDirectoryName(path)), () => owned,
            (IntPtr h, out D3DKMT_SCHEDULINGPRIORITYCLASS p) =>
            {
                reads++;
                return D3dKmtApi.D3DKMTGetProcessSchedulingPriorityClass(h, out p);
            }, (_, _) => throw new InvalidOperationException("No GPU writes in a read observation."));
        using var target = new ProcessControlTests.IsolatedTargetHarness(children: 0);
        using var child = new ProcessControlTests.IsolatedTargetHarness(children: 0);
        owned.Add(child.RootPid);
        var blocked = controller.InspectGpuPriorityCapability(child.RootPid, child.RootCreateTime);
        Assert.True(blocked.ReadOnly);
        Assert.Equal(1, reads);
        var stale = controller.InspectGpuPriorityCapability(target.RootPid, target.RootCreateTime + 1);
        Assert.Equal("exited", stale.Reason);
        Assert.Equal(1, reads);
        reads = 0;
        var narrow = controller.InspectGpuPriorityCapability(target.RootPid, target.RootCreateTime, false);
        Assert.Equal(1, reads);
        reads = 0;
        var first = controller.InspectGpuPriorityCapability(target.RootPid, target.RootCreateTime, allowLegacyGet: true);
        int firstReads = reads;
        Assert.InRange(firstReads, 1, 2);
        Assert.True(Kernel32Api.GetProcessHandleCount(Kernel32Api.GetCurrentProcess(), out uint before));
        for (int i = 0; i < 16; i++)
        {
            var again = controller.InspectGpuPriorityCapability(target.RootPid, target.RootCreateTime, allowLegacyGet: true);
            Assert.Equal(first, again);
        }
        Assert.True(Kernel32Api.GetProcessHandleCount(Kernel32Api.GetCurrentProcess(), out uint after));
        Assert.Equal(17 * firstReads, reads);
        Assert.False(target.RootProcess.HasExited);
        Assert.False(child.RootProcess.HasExited);
        return new { firstReads, reads, handleDelta = (long)after - before, narrow = GpuReading(narrow),
            ordinary = GpuReading(first), owned = GpuReading(blocked), stale = stale.Reason };
    }
}
