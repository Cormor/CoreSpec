using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Microsoft.Win32.SafeHandles;

namespace CoreSpec.Control;

public sealed partial class ProcessController
{
    // Query eligibility and write authorization are deliberately independent.
    // Only SetGpuPriority can change a class, after its own identity checks.
    public GpuPriorityCapability InspectGpuPriorityCapability(uint pid, long expectedCreateTime,
        bool allowLegacyGet = false)
    {
        if (pid == _selfPid)
        {
            if (expectedCreateTime <= 0) return new(null, false, "unverified");
            var self = Kernel32Api.GetCurrentProcess(); // Borrowed pseudo-handle, never close.
            if (!Kernel32Api.GetProcessTimes(self, out var time, out _, out _, out _))
                return new(null, false, "unverified", Marshal.GetLastWin32Error());
            if (time.ToInt64() != expectedCreateTime) return new(null, false, "exited");
            var current = ReadGpuPriority(self, pid, true, null, null, _d3dGetGpuPriority);
            if (current.Supported || current.NtStatus != NativeConstants.STATUS_ACCESS_DENIED) return current;
        }

        var process = ProcessMetadataCache.OpenForInspection(pid, expectedCreateTime, out string reason,
            out int error, out bool fullQuery);
        if (process is null) return new(null, false, reason, error);
        return InspectGpuOnQuery(process, fullQuery && allowLegacyGet,
            h => new(pid, IsSelfOrOwned(pid), ProcessMetadataCache.QueryCritical(h), Path.GetFileName(ReadImage(h))),
            _d3dGetGpuPriority, h => IsAllowedTarget(h, pid),
            name => InspectCompatibleGpuLevel(pid, expectedCreateTime, name));
    }

    internal readonly record struct GpuTarget(uint Pid, bool Owned, bool? Critical, string? Name);

    // This method takes ownership of the first handle. No fallback (not even a
    // second OpenProcess) is permitted for a protected or unidentified instance.
    internal static GpuPriorityCapability InspectGpuOnQuery(SafeProcessHandle process, bool allowLegacyGet,
        Func<IntPtr, GpuTarget> identify,
        D3dGetPriorityDelegate query, Func<IntPtr, bool> sameUser, Func<string, GpuPriorityCapability> compatibleGet)
    {
        string? name;
        using (process)
        {
            var handle = process.DangerousGetHandle();
            var target = identify(handle);
            name = target.Name;
            var result = ReadGpuPriority(handle, target.Pid, target.Owned, target.Critical, name, query);
            if (!allowLegacyGet || result.ReadOnly || result.NtStatus != NativeConstants.STATUS_ACCESS_DENIED ||
                string.IsNullOrWhiteSpace(name) || target.Pid <= 4 ||
                ProcessClassifier.GetRiskLevel(target.Pid, name, false, false) != "L0" ||
                !sameUser(handle)) return result;
        }
        return compatibleGet(name);
    }

    // On some WDDM versions an ordinary application's GET requires both
    // QUERY_INFORMATION and SET_INFORMATION. Reuse the original exact mask
    // only after a positive same-user L0 preflight. No SET or privilege changes.
    private GpuPriorityCapability InspectCompatibleGpuLevel(uint pid, long expectedCreateTime, string verifiedName)
    {
        const uint access = NativeConstants.PROCESS_SET_INFORMATION | NativeConstants.PROCESS_QUERY_INFORMATION;
        var error = OpenVerifiedProcess(pid, expectedCreateTime, verifiedName, access, out var handle, out string name,
            failClosedOnUnknownCritical: true, requireAutoGovernanceScope: true, protectGpu: true, useExactAccessMask: true);
        if (error != null)
        {
            var reason = error.ErrorCode switch
            {
                "PROCESS_NOT_FOUND" or "PID_REUSED" => "exited",
                "ACCESS_DENIED" => "access_denied",
                "BLOCKED_SELF" or "BLOCKED_L3" or "BLOCKED_PROTECTED" or "BLOCKED_CROSS_IL_BOUNDARY" => "protected",
                _ => "unverified"
            };
            return new(null, false, reason, error.Win32Error, reason != "access_denied");
        }
        try
        {
            if (!verifiedName.Equals(name, StringComparison.OrdinalIgnoreCase) || IsSelfOrOwned(pid))
                return new(null, false, "unverified");
            if (!Kernel32Api.GetExitCodeProcess(handle, out uint code))
                return new(null, false, "unverified", Marshal.GetLastWin32Error());
            if (code != 259 /* STILL_ACTIVE */) return new(null, false, "exited");
            return ReadGpuPriority(handle, pid, false, false, name, _d3dGetGpuPriority);
        }
        finally { Kernel32Api.CloseHandle(handle); }
    }

    internal static GpuPriorityCapability ReadGpuPriority(IntPtr handle, uint pid, bool owned,
        bool? critical, string? actualName, D3dGetPriorityDelegate query)
    {
        bool readOnly = owned || critical != false || ProcessClassifier.IsGpuPriorityProtected(pid, actualName);
        try
        {
            int nt = query(handle, out var current);
            if (nt == NativeConstants.STATUS_SUCCESS && (int)current is >= 0 and <= 5)
                return new((int)current, true, "ok", nt, readOnly);
            string reason = ProcessMetadataCache.NtReadFailure(nt);
            return new(null, false, reason, nt, readOnly || reason != "access_denied");
        }
        catch (EntryPointNotFoundException) { return new(null, false, "unsupported", 127); }
        catch (DllNotFoundException) { return new(null, false, "unsupported", 126); }
    }
}
