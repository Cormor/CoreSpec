using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Microsoft.Win32;

namespace CoreSpec.Control;

/// <summary>
/// Pure Win32 SCM Windows Services enumerator and safe controller.
/// Uses EnumServicesStatusExW (x64 56-byte stride) and blocks stopping critical OS services.
/// </summary>
public sealed class ServiceManager
{
    private static readonly HashSet<string> CriticalServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "BFE", "WinDefend", "Sense",
        "EventLog", "PlugPlay", "Power", "SamSs", "BrokerInfrastructure",
        "CoreMessagingRegistrar", "ProfSvc", "UserManager", "nsi", "Dhcp",
        "Dnscache", "CryptSvc", "SystemEventsBroker", "StateRepository", "Schedule",
        "SecurityHealthService", "Winmgmt", "Appinfo", "AudioSrv"
    };

    public static bool IsCriticalService(string serviceName) => CriticalServices.Contains(serviceName);

    public unsafe IReadOnlyList<WindowsServiceEntry> ListAll(IReadOnlyList<ProcessEntry>? captured = null)
    {
        var list = new List<WindowsServiceEntry>(256);
        IntPtr scm = Advapi32Api.OpenSCManagerW(null, null, NativeConstants.SC_MANAGER_ENUMERATE_SERVICE);
        if (scm == IntPtr.Zero) return list;

        try
        {
            uint bytesNeeded = 0;
            uint returned = 0;
            uint resumeHandle = 0;

            Advapi32Api.EnumServicesStatusExW(
                scm,
                NativeConstants.SC_ENUM_PROCESS_INFO,
                NativeConstants.SERVICE_WIN32,
                NativeConstants.SERVICE_STATE_ALL,
                IntPtr.Zero,
                0,
                out bytesNeeded,
                out returned,
                ref resumeHandle,
                null);

            if (bytesNeeded == 0 || bytesNeeded > 32 * 1024 * 1024)
                return list;

            IntPtr buf = Marshal.AllocHGlobal((int)bytesNeeded);
            const uint cfgBufCap = 8192;
            IntPtr cfgBuf = Marshal.AllocHGlobal((int)cfgBufCap);
            try
            {
                resumeHandle = 0;
                if (!Advapi32Api.EnumServicesStatusExW(
                    scm,
                    NativeConstants.SC_ENUM_PROCESS_INFO,
                    NativeConstants.SERVICE_WIN32,
                    NativeConstants.SERVICE_STATE_ALL,
                    buf,
                    bytesNeeded,
                    out _,
                    out returned,
                    ref resumeHandle,
                    null))
                {
                    return list;
                }

                // Bind to the original capture, not whichever process has this PID
                // when the user later opens the cached service row.
                var owners = captured == null ? null : CapturedProcessIdentity.IndexOwners(captured);
                var items = (ENUM_SERVICE_STATUS_PROCESS*)buf;
                for (uint i = 0; i < returned; i++)
                {
                    string name = Marshal.PtrToStringUni(items[i].lpServiceName) ?? "";
                    string display = Marshal.PtrToStringUni(items[i].lpDisplayName) ?? name;
                    if (string.IsNullOrEmpty(name)) continue;

                    var ssp = items[i].ServiceStatusProcess;
                    var owner = owners?.GetValueOrDefault(ssp.dwProcessId) ?? default;
                    bool isCrit = IsCriticalService(name);
                    bool acceptsStop = (ssp.dwControlsAccepted & 0x00000001) != 0; // SERVICE_ACCEPT_STOP
                    var meta = ReadServiceMetadata(scm, name, cfgBuf, cfgBufCap);

                    list.Add(new WindowsServiceEntry(
                        Name: name,
                        DisplayName: display,
                        Status: MapState(ssp.dwCurrentState),
                        Pid: ssp.dwProcessId,
                        IsCritical: isCrit,
                        CanStop: !isCrit && acceptsStop && ssp.dwCurrentState == 4,
                        StartType: meta.StartType,
                        Account: meta.Account,
                        Description: meta.Description,
                        ImagePath: meta.ImagePath,
                        ServiceDll: meta.ServiceDll,
                        SignatureStatus: meta.SignatureStatus,
                        SignatureTarget: meta.SignatureTarget,
                        IsMicrosoftSigned: meta.IsMicrosoftSigned,
                        DependentCount: meta.DependentCount,
                        CreateTime: owner.CreateTime,
                        ProcessName: owner.Name ?? ""));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(cfgBuf);
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            Advapi32Api.CloseServiceHandle(scm);
        }

        list.Sort((a, b) =>
        {
            int runCmp = (b.Status == "Running").CompareTo(a.Status == "Running");
            return runCmp != 0 ? runCmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    public ControlActionResult StartService(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return ControlActionResult.Fail("INVALID_NAME", 0, "服务名为空。");

        IntPtr scm = Advapi32Api.OpenSCManagerW(null, null, NativeConstants.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return ControlActionResult.Fail(err == 5 ? "ELEVATION_REQUIRED" : "SCM_ERROR", err, "无法连接 Windows 服务管理器。");
        }

        try
        {
            IntPtr svc = Advapi32Api.OpenServiceW(scm, serviceName, NativeConstants.SERVICE_START | NativeConstants.SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return ControlActionResult.Fail(err == 5 ? "ELEVATION_REQUIRED" : "OPEN_SERVICE_FAILED", err,
                    err == 5 ? $"启动服务「{serviceName}」需要管理员权限。" : $"无法打开服务「{serviceName}」。");
            }

            try
            {
                if (!Advapi32Api.StartServiceW(svc, 0, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 1056) // ERROR_SERVICE_ALREADY_RUNNING
                        return ControlActionResult.Success($"服务「{serviceName}」已在运行中。");
                    return ControlActionResult.Fail(err == 5 ? "ELEVATION_REQUIRED" : "START_SERVICE_FAILED", err,
                        err == 5 ? $"启动服务「{serviceName}」需要管理员权限。" : $"启动服务「{serviceName}」失败，系统未允许该操作。");
                }

                return ControlActionResult.Success($"已向服务「{serviceName}」发送启动指令。");
            }
            finally
            {
                Advapi32Api.CloseServiceHandle(svc);
            }
        }
        finally
        {
            Advapi32Api.CloseServiceHandle(scm);
        }
    }

    public ControlActionResult StopService(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return ControlActionResult.Fail("INVALID_NAME", 0, "服务名为空。");

        if (IsCriticalService(serviceName))
        {
            return ControlActionResult.Fail("BLOCKED_CRITICAL_SERVICE", 0, $"安全护栏拦截：禁止停止关键系统服务「{serviceName}」。");
        }

        IntPtr scm = Advapi32Api.OpenSCManagerW(null, null, NativeConstants.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return ControlActionResult.Fail(err == 5 ? "ELEVATION_REQUIRED" : "SCM_ERROR", err, "无法连接 Windows 服务管理器。");
        }

        try
        {
            IntPtr svc = Advapi32Api.OpenServiceW(scm, serviceName, NativeConstants.SERVICE_STOP | NativeConstants.SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return ControlActionResult.Fail(err == 5 ? "ELEVATION_REQUIRED" : "OPEN_SERVICE_FAILED", err,
                    err == 5 ? $"停止服务「{serviceName}」需要管理员权限。" : $"无法打开服务「{serviceName}」。");
            }

            try
            {
                if (!Advapi32Api.ControlService(svc, NativeConstants.SERVICE_CONTROL_STOP, out _))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 1062) // ERROR_SERVICE_NOT_ACTIVE
                        return ControlActionResult.Success($"服务「{serviceName}」当前已停止。");
                    return ControlActionResult.Fail(err == 5 ? "ELEVATION_REQUIRED" : "STOP_SERVICE_FAILED", err,
                        err == 5 ? $"停止服务「{serviceName}」需要管理员权限。" : $"停止服务「{serviceName}」失败，系统未允许该操作。");
                }

                return ControlActionResult.Success($"已向服务「{serviceName}」发送停止指令。");
            }
            finally
            {
                Advapi32Api.CloseServiceHandle(svc);
            }
        }
        finally
        {
            Advapi32Api.CloseServiceHandle(scm);
        }
    }

    public ControlActionResult RestartService(string serviceName, int timeoutMs = 8000)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return ControlActionResult.Fail("INVALID_NAME", 0, "服务名为空。");

        if (IsCriticalService(serviceName))
        {
            return ControlActionResult.Fail("BLOCKED_CRITICAL_SERVICE", 0, $"安全护栏拦截：禁止重启关键系统服务「{serviceName}」。");
        }

        int clampedTimeoutMs = Math.Clamp(timeoutMs, 1000, 30000);
        IntPtr scm = Advapi32Api.OpenSCManagerW(null, null, NativeConstants.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return ControlActionResult.Fail(err == 5 ? "ELEVATION_REQUIRED" : "SCM_ERROR", err, "无法连接 Windows 服务管理器。");
        }

        try
        {
            uint desiredAccess = NativeConstants.SERVICE_START | NativeConstants.SERVICE_STOP | NativeConstants.SERVICE_QUERY_STATUS;
            IntPtr svc = Advapi32Api.OpenServiceW(scm, serviceName, desiredAccess);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5)
                    return ControlActionResult.Fail("ELEVATION_REQUIRED", err, $"重启服务「{serviceName}」需要管理员权限。");
                if (err == 1060) // ERROR_SERVICE_DOES_NOT_EXIST
                    return ControlActionResult.Fail("SERVICE_NOT_FOUND", err, $"未找到系统服务「{serviceName}」。");
                return ControlActionResult.Fail("OPEN_SERVICE_FAILED", err, $"无法打开服务「{serviceName}」。");
            }

            try
            {
                var sw = Stopwatch.StartNew();
                if (!TryQueryServiceStatus(svc, out var ssp, out int queryErr))
                {
                    return ControlActionResult.Fail(queryErr == 5 ? "ELEVATION_REQUIRED" : "QUERY_STATUS_FAILED", queryErr,
                        $"无法查询服务「{serviceName}」当前状态。");
                }

                // 1. If already transitioning into StartPending / ContinuePending, wait bounded backoff before acting
                if (ssp.dwCurrentState is 2 or 5)
                {
                    int pendingStepMs = 80;
                    long settleCapMs = Math.Min(clampedTimeoutMs / 2L, clampedTimeoutMs - 1000L);
                    while (ssp.dwCurrentState is 2 or 5 && sw.ElapsedMilliseconds < settleCapMs)
                    {
                        int sleepMs = (int)Math.Min(pendingStepMs, Math.Max(10, settleCapMs - sw.ElapsedMilliseconds));
                        Thread.Sleep(sleepMs);
                        pendingStepMs = Math.Min(250, pendingStepMs + 40);
                        if (!TryQueryServiceStatus(svc, out ssp, out queryErr))
                            return ControlActionResult.Fail("QUERY_STATUS_FAILED", queryErr, $"查询服务「{serviceName}」状态失败。");
                    }

                    if (ssp.dwCurrentState is 2 or 5)
                    {
                        return ControlActionResult.Fail(
                            "RESTART_STOP_TIMEOUT",
                            0,
                            $"服务「{serviceName}」正在启动中，等待超时未能执行重启。",
                            new { name = serviceName, status = MapState(ssp.dwCurrentState), pid = ssp.dwProcessId });
                    }
                }

                // 2. Stop service if Running / Paused / PausePending (or wait if already StopPending)
                if (ssp.dwCurrentState is 4 or 6 or 7)
                {
                    bool acceptsStop = (ssp.dwControlsAccepted & 0x00000001u) != 0;
                    if (!acceptsStop)
                    {
                        return ControlActionResult.Fail(
                            "SERVICE_NOT_STOPPABLE",
                            0,
                            $"服务「{serviceName}」当前不支持停止操作，无法重启。",
                            new { name = serviceName, status = MapState(ssp.dwCurrentState), canStop = false });
                    }

                    if (!Advapi32Api.ControlService(svc, NativeConstants.SERVICE_CONTROL_STOP, out _))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != 1062) // ERROR_SERVICE_NOT_ACTIVE
                        {
                            if (err == 5)
                                return ControlActionResult.Fail("ELEVATION_REQUIRED", err, $"停止服务「{serviceName}」需要管理员权限。");
                            if (err == 1051)
                                return ControlActionResult.Fail("DEPENDENT_SERVICES_RUNNING", err, $"无法停止服务「{serviceName}」，仍有其他正在运行的服务依赖它。");
                            if (err == 1052)
                                return ControlActionResult.Fail("SERVICE_NOT_STOPPABLE", err, $"服务「{serviceName}」当前不接受停止控制，无法重启。");
                            return ControlActionResult.Fail("STOP_SERVICE_FAILED", err, $"停止服务「{serviceName}」失败，系统未允许该操作。");
                        }
                    }

                    if (!TryQueryServiceStatus(svc, out ssp, out queryErr))
                    {
                        return ControlActionResult.Fail("QUERY_STATUS_FAILED", queryErr, $"查询服务「{serviceName}」停止进度失败。");
                    }
                }

                // Wait with bounded backoff for Stopped (1)
                if (ssp.dwCurrentState != 1)
                {
                    int stopStepMs = 60;
                    while (ssp.dwCurrentState != 1 && sw.ElapsedMilliseconds < clampedTimeoutMs)
                    {
                        int remaining = (int)Math.Max(1, clampedTimeoutMs - sw.ElapsedMilliseconds);
                        Thread.Sleep(Math.Min(stopStepMs, remaining));
                        stopStepMs = Math.Min(250, stopStepMs + 45);
                        if (!TryQueryServiceStatus(svc, out ssp, out queryErr))
                            return ControlActionResult.Fail("QUERY_STATUS_FAILED", queryErr, $"查询服务「{serviceName}」停止进度失败。");
                    }

                    if (ssp.dwCurrentState != 1)
                    {
                        return ControlActionResult.Fail(
                            "RESTART_STOP_TIMEOUT",
                            0,
                            $"等待服务「{serviceName}」停止超时（当前状态：{MapState(ssp.dwCurrentState)}）。",
                            new { name = serviceName, status = MapState(ssp.dwCurrentState), pid = ssp.dwProcessId });
                    }
                }

                // 3. Start service and wait boundedly for Running (4)
                if (!Advapi32Api.StartServiceW(svc, 0, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 1056) // ERROR_SERVICE_ALREADY_RUNNING
                    {
                        TryQueryServiceStatus(svc, out ssp, out _);
                        return ControlActionResult.Success($"服务「{serviceName}」已在运行中。",
                            new { name = serviceName, status = "Running", pid = ssp.dwProcessId });
                    }
                    if (err == 5)
                        return ControlActionResult.Fail("ELEVATION_REQUIRED", err, $"启动服务「{serviceName}」需要管理员权限。");
                    if (err == 1058)
                        return ControlActionResult.Fail("SERVICE_DISABLED", err, $"服务「{serviceName}」已被禁用，无法重启。");
                    return ControlActionResult.Fail("START_SERVICE_FAILED", err, $"启动服务「{serviceName}」失败，系统未允许该操作。");
                }

                // Always query status at least once after StartServiceW, then poll until Running or bounded timeout
                TryQueryServiceStatus(svc, out ssp, out _);
                int startStepMs = 60;
                while (ssp.dwCurrentState is 2 or 5 && sw.ElapsedMilliseconds < clampedTimeoutMs)
                {
                    int remaining = (int)Math.Max(1, clampedTimeoutMs - sw.ElapsedMilliseconds);
                    Thread.Sleep(Math.Min(startStepMs, remaining));
                    startStepMs = Math.Min(250, startStepMs + 45);
                    if (!TryQueryServiceStatus(svc, out ssp, out _))
                        break;
                }

                if (ssp.dwCurrentState == 4)
                {
                    return ControlActionResult.Success($"已重启服务「{serviceName}」。",
                        new { name = serviceName, status = "Running", pid = ssp.dwProcessId });
                }

                if (ssp.dwCurrentState == 1)
                {
                    return ControlActionResult.Fail(
                        "START_SERVICE_FAILED",
                        (int)ssp.dwWin32ExitCode,
                        $"服务「{serviceName}」在启动后立即停止。",
                        new { name = serviceName, status = "Stopped", pid = 0u });
                }

                return ControlActionResult.Fail(
                    "RESTART_START_TIMEOUT",
                    0,
                    $"已发送启动指令，但服务「{serviceName}」在限时内尚未就绪（当前状态：{MapState(ssp.dwCurrentState)}）。",
                    new { name = serviceName, status = MapState(ssp.dwCurrentState), pid = ssp.dwProcessId });
            }
            finally
            {
                Advapi32Api.CloseServiceHandle(svc);
            }
        }
        finally
        {
            Advapi32Api.CloseServiceHandle(scm);
        }
    }

    private static unsafe bool TryQueryServiceStatus(IntPtr svc, out SERVICE_STATUS_PROCESS ssp, out int win32Err)
    {
        ssp = default;
        SERVICE_STATUS_PROCESS local = default;
        bool ok = Advapi32Api.QueryServiceStatusEx(
            svc,
            0u, // SC_STATUS_PROCESS_INFO
            (IntPtr)(&local),
            (uint)sizeof(SERVICE_STATUS_PROCESS),
            out _);
        win32Err = ok ? 0 : Marshal.GetLastWin32Error();
        if (ok) ssp = local;
        return ok;
    }

    private static string MapState(uint state) => state switch
    {
        1 => "Stopped",
        2 => "StartPending",
        3 => "StopPending",
        4 => "Running",
        5 => "ContinuePending",
        6 => "PausePending",
        7 => "Paused",
        _ => "Unknown"
    };

    /// <summary>
    /// Resolves which binary owns a service's Authenticode trust.
    /// For svchost.exe hosted services, NEVER falls back to svchost.exe when ServiceDll is unreadable/missing.
    /// </summary>
    public static (string TargetLabel, string? TargetPath) ResolveServiceSignatureTarget(string? imagePath, string? serviceDll)
    {
        string? hostExe = StartupManager.TryExtractExecutablePath(imagePath, out string? parsed) ? parsed : null;
        bool isSvchost = !string.IsNullOrEmpty(hostExe) &&
                         Path.GetFileName(hostExe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase);
        if (isSvchost)
        {
            if (string.IsNullOrWhiteSpace(serviceDll)) return ("服务 DLL", null);
            try
            {
                string exp = Environment.ExpandEnvironmentVariables(serviceDll.Trim().Trim('"'));
                return Path.IsPathRooted(exp) ? ("服务 DLL", exp) : ("服务 DLL", null);
            }
            catch { return ("服务 DLL", null); }
        }
        return ("宿主 EXE", hostExe);
    }

    private readonly record struct ServiceMeta(
        string StartType, string Account, string Description, string ImagePath, string? ServiceDll,
        string SignatureStatus, string SignatureTarget, bool IsMicrosoftSigned, int DependentCount);

    private static unsafe ServiceMeta ReadServiceMetadata(IntPtr scm, string serviceName, IntPtr buf, uint bufSize)
    {
        string startType = "未知", account = "", desc = "", imagePath = "";
        int depCount = 0;
        IntPtr svc = Advapi32Api.OpenServiceW(scm, serviceName, NativeConstants.SERVICE_QUERY_CONFIG | NativeConstants.SERVICE_ENUMERATE_DEPENDENTS);
        bool canEnumDep = svc != IntPtr.Zero;
        if (!canEnumDep) svc = Advapi32Api.OpenServiceW(scm, serviceName, NativeConstants.SERVICE_QUERY_CONFIG);
        if (svc != IntPtr.Zero)
        {
            try
            {
                if (Advapi32Api.QueryServiceConfigW(svc, buf, bufSize, out _))
                {
                    var cfg = *(QUERY_SERVICE_CONFIGW*)buf;
                    imagePath = Marshal.PtrToStringUni(cfg.lpBinaryPathName) ?? "";
                    account = Marshal.PtrToStringUni(cfg.lpServiceStartName) ?? "";
                    bool delayed = cfg.dwStartType == NativeConstants.SERVICE_AUTO_START &&
                                   Advapi32Api.QueryServiceConfig2W(svc, NativeConstants.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, buf, bufSize, out _) &&
                                   (*(SERVICE_DELAYED_AUTO_START_INFO*)buf).fDelayedAutostart != 0;
                    startType = cfg.dwStartType switch
                    {
                        NativeConstants.SERVICE_BOOT_START => "引导",
                        NativeConstants.SERVICE_SYSTEM_START => "系统",
                        NativeConstants.SERVICE_AUTO_START => delayed ? "自动（延迟启动）" : "自动",
                        NativeConstants.SERVICE_DEMAND_START => "手动",
                        NativeConstants.SERVICE_DISABLED => "禁用",
                        _ => "未知"
                    };
                }
                if (Advapi32Api.QueryServiceConfig2W(svc, NativeConstants.SERVICE_CONFIG_DESCRIPTION, buf, bufSize, out _))
                {
                    var sd = *(SERVICE_DESCRIPTIONW*)buf;
                    if (sd.lpDescription != IntPtr.Zero)
                        desc = FileTrustReader.ResolveIndirectString(Marshal.PtrToStringUni(sd.lpDescription));
                }
                if (canEnumDep)
                {
                    if (Advapi32Api.EnumDependentServicesW(svc, NativeConstants.SERVICE_STATE_ALL, buf, bufSize, out uint depNeed, out uint depRet))
                        depCount = (int)depRet;
                    else if (Marshal.GetLastWin32Error() == NativeConstants.ERROR_MORE_DATA && depNeed > bufSize && depNeed <= 262_144)
                    {
                        IntPtr depBuf = Marshal.AllocHGlobal((int)depNeed);
                        try { if (Advapi32Api.EnumDependentServicesW(svc, NativeConstants.SERVICE_STATE_ALL, depBuf, depNeed, out _, out depRet)) depCount = (int)depRet; }
                        finally { Marshal.FreeHGlobal(depBuf); }
                    }
                }
            }
            catch { }
            finally { Advapi32Api.CloseServiceHandle(svc); }
        }

        string? serviceDll = null;
        if (imagePath.Contains("svchost.exe", StringComparison.OrdinalIgnoreCase))
            serviceDll = ReadServiceDllFromRegistry(serviceName);

        var (sigTarget, sigPath) = ResolveServiceSignatureTarget(imagePath, serviceDll);
        var trust = string.IsNullOrWhiteSpace(sigPath) ? CachedBinaryMeta.Missing : BinaryMetaCache.Inspect(sigPath);
        if (string.IsNullOrEmpty(desc) && !string.IsNullOrEmpty(trust.Description)) desc = trust.Description;
        return new ServiceMeta(startType, account, desc, imagePath, serviceDll, trust.SignatureStatus, sigTarget, trust.IsMicrosoftSigned, depCount);
    }

    private static string? ReadServiceDllFromRegistry(string serviceName)
    {
        try
        {
            using var pKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}\Parameters", false);
            string? dll = pKey?.GetValue("ServiceDll") as string;
            if (!string.IsNullOrWhiteSpace(dll)) return Environment.ExpandEnvironmentVariables(dll.Trim());
            using var rKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", false);
            dll = rKey?.GetValue("ServiceDll") as string;
            return !string.IsNullOrWhiteSpace(dll) ? Environment.ExpandEnvironmentVariables(dll.Trim()) : null;
        }
        catch { return null; }
    }
}
