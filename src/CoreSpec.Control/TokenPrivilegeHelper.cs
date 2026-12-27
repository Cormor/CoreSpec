using System.Runtime.InteropServices;
using System.Security.Principal;
using CoreSpec.Native;

namespace CoreSpec.Control;

public enum ElevationCapability
{
    AlreadyElevated,
    CanElevateSameUser,
    StandardUserCannotAutoElevate
}

public static class TokenPrivilegeHelper
{
    public const string SeDebugPrivilege = "SeDebugPrivilege";
    public const string SeIncreaseBasePriorityPrivilege = "SeIncreaseBasePriorityPrivilege";
    public const string SeImpersonatePrivilege = "SeImpersonatePrivilege";

    public static string ToWireString(this ElevationCapability capability) => capability switch
    {
        ElevationCapability.AlreadyElevated => "already_elevated",
        ElevationCapability.CanElevateSameUser => "can_elevate_same_user",
        _ => "standard_user_no_auto_elevate"
    };

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(id);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string GetCurrentUserSid()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.User?.Value ?? "";
        }
        catch
        {
            return "";
        }
    }

    public static unsafe ElevationCapability GetElevationCapability()
    {
        if (IsCurrentProcessElevated())
            return ElevationCapability.AlreadyElevated;

        IntPtr hToken = IntPtr.Zero;
        try
        {
            if (!Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), NativeConstants.TOKEN_QUERY, out hToken) ||
                hToken == IntPtr.Zero)
            {
                return ElevationCapability.StandardUserCannotAutoElevate;
            }

            int elevationType = 0;
            if (Advapi32Api.GetTokenInformation(
                    hToken,
                    NativeConstants.TokenElevationType,
                    (IntPtr)(&elevationType),
                    sizeof(int),
                    out _))
            {
                return elevationType switch
                {
                    NativeConstants.TokenElevationTypeFull => ElevationCapability.AlreadyElevated,
                    NativeConstants.TokenElevationTypeLimited => ElevationCapability.CanElevateSameUser,
                    _ => ElevationCapability.StandardUserCannotAutoElevate
                };
            }
        }
        catch
        {
        }
        finally
        {
            if (hToken != IntPtr.Zero)
                Kernel32Api.CloseHandle(hToken);
        }

        return ElevationCapability.StandardUserCannotAutoElevate;
    }

    public static string GetElevationCapabilityString() => GetElevationCapability().ToWireString();

    public static bool TryEnablePrivilege(string privilegeName, BoundedLogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(privilegeName)) return false;

        IntPtr hToken = IntPtr.Zero;
        try
        {
            if (!Advapi32Api.OpenProcessToken(
                    Kernel32Api.GetCurrentProcess(),
                    NativeConstants.TOKEN_ADJUST_PRIVILEGES | NativeConstants.TOKEN_QUERY,
                    out hToken) || hToken == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                logger?.Warn("Privilege", $"OpenProcessToken failed for {privilegeName} win32={err}");
                return false;
            }

            if (!Advapi32Api.LookupPrivilegeValueW(null, privilegeName, out LUID luid))
            {
                int err = Marshal.GetLastWin32Error();
                logger?.Warn("Privilege", $"LookupPrivilegeValueW failed for {privilegeName} win32={err}");
                return false;
            }

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new LUID_AND_ATTRIBUTES
                {
                    Luid = luid,
                    Attributes = NativeConstants.SE_PRIVILEGE_ENABLED
                }
            };

            bool ok = Advapi32Api.AdjustTokenPrivileges(
                hToken,
                disableAllPrivileges: false,
                ref tp,
                (uint)Marshal.SizeOf<TOKEN_PRIVILEGES>(),
                IntPtr.Zero,
                IntPtr.Zero);

            int adjustErr = Marshal.GetLastWin32Error();
            if (!ok || adjustErr == NativeConstants.ERROR_NOT_ALL_ASSIGNED)
            {
                logger?.Warn("Privilege", $"AdjustTokenPrivileges({privilegeName}) failed ok={ok} win32={adjustErr}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            logger?.Warn("Privilege", $"Exception enabling {privilegeName}: {ex.Message}");
            return false;
        }
        finally
        {
            if (hToken != IntPtr.Zero)
                Kernel32Api.CloseHandle(hToken);
        }
    }

    public static void EnableHighIlStartupPrivileges(BoundedLogger? logger = null)
    {
        if (!IsCurrentProcessElevated()) return;
        bool dbg = TryEnablePrivilege(SeDebugPrivilege, logger);
        logger?.Info("Privilege", $"High-IL startup SeDebugPrivilege enabled={dbg}");
    }

    /// <summary>
    /// Non-nested thread-impersonation privilege scope (zero primary-token mutation).
    /// Refuses nested impersonation and any probe error other than ERROR_NO_TOKEN (1008);
    /// calls RevertToSelf strictly when ImpersonateSelf succeeded (FailFast on RevertToSelf failure).
    /// </summary>
    public static T RunWithThreadPrivilege<T>(string privilegeName, Func<bool, T> action, BoundedLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (typeof(Task).IsAssignableFrom(typeof(T)) || typeof(T) == typeof(ValueTask) ||
            (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(ValueTask<>)))
            throw new InvalidOperationException("RunWithThreadPrivilege callback must be synchronous.");
        if (string.IsNullOrWhiteSpace(privilegeName)) return action(false);

        IntPtr thread = Kernel32Api.GetCurrentThread();
        if (Advapi32Api.OpenThreadToken(thread, NativeConstants.TOKEN_QUERY, openAsSelf: true, out IntPtr existing))
        {
            if (existing != IntPtr.Zero) Kernel32Api.CloseHandle(existing);
            logger?.Warn("Privilege", $"Refusing nested thread impersonation for {privilegeName} without RevertToSelf.");
            return action(false);
        }
        int probeErr = Marshal.GetLastWin32Error();
        if (probeErr != NativeConstants.ERROR_NO_TOKEN)
        {
            logger?.Warn("Privilege", $"OpenThreadToken probe failed win32={probeErr} for {privilegeName}.");
            return action(false);
        }

        bool impersonated = false;
        IntPtr threadToken = IntPtr.Zero;
        try
        {
            impersonated = Advapi32Api.ImpersonateSelf(NativeConstants.SecurityImpersonation);
            if (!impersonated)
            {
                logger?.Warn("Privilege", $"ImpersonateSelf failed win32={Marshal.GetLastWin32Error()} for {privilegeName}");
                return action(false);
            }

            bool acquired = false;
            if (Advapi32Api.OpenThreadToken(thread, NativeConstants.TOKEN_QUERY | NativeConstants.TOKEN_ADJUST_PRIVILEGES,
                    openAsSelf: true, out threadToken) && threadToken != IntPtr.Zero &&
                Advapi32Api.LookupPrivilegeValueW(null, privilegeName, out LUID luid))
            {
                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Privileges = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = NativeConstants.SE_PRIVILEGE_ENABLED }
                };
                bool ok = Advapi32Api.AdjustTokenPrivileges(
                    threadToken, false, ref tp, (uint)Marshal.SizeOf<TOKEN_PRIVILEGES>(), IntPtr.Zero, IntPtr.Zero);
                int adjErr = Marshal.GetLastWin32Error();
                acquired = ok && adjErr == 0;
                if (!acquired) logger?.Warn("Privilege", $"Thread AdjustTokenPrivileges({privilegeName}) ok={ok} win32={adjErr}");
            }
            return action(acquired);
        }
        finally
        {
            if (threadToken != IntPtr.Zero) Kernel32Api.CloseHandle(threadToken);
            if (impersonated && !Advapi32Api.RevertToSelf())
                Environment.FailFast($"RevertToSelf failed (win32={Marshal.GetLastWin32Error()}) after {privilegeName}.");
        }
    }
}

/// <summary>
/// Pure-logic loop prevention gate for AppSettings.AutoElevateOnManualLaunch.
/// </summary>
public static class AutoElevateEvaluator
{
    private static readonly string[] ExemptExactFlags =
    {
        "--minimized",
        "--replace",
        "--uninstall",
        "--elevated-handoff",
        "--autostart-elevated",
        "--auto-elevate-attempted",
        "--no-uac"
    };

    private static readonly string[] ExemptPrefixFlags =
    {
        "--verify-offscreen=",
        "--self-bench=",
        "--task-op="
    };

    public static bool HasExemptArgument(string[]? args)
    {
        if (args == null || args.Length == 0) return false;
        foreach (string raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string a = raw.Trim();
            foreach (string exact in ExemptExactFlags)
            {
                if (a.Equals(exact, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (a.Equals("--verify-offscreen", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--self-bench", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--task-op", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            foreach (string prefix in ExemptPrefixFlags)
            {
                if (a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    public static bool ShouldAutoElevate(
        bool autoElevateOnManualLaunch,
        ElevationCapability capability,
        bool isUserInteractive,
        string[]? args)
    {
        if (!autoElevateOnManualLaunch) return false;
        if (capability != ElevationCapability.CanElevateSameUser) return false;
        if (!isUserInteractive) return false;
        if (HasExemptArgument(args)) return false;
        return true;
    }
}
