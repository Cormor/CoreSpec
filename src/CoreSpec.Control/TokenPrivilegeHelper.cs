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
}

/// <summary>
/// Pure-logic loop prevention gate for AppSettings.AutoElevateOnManualLaunch.
/// </summary>
public static class AutoElevateEvaluator
{
    private static readonly string[] ExemptExactFlags =
    {
        "--minimized",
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
