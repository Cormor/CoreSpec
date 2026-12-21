using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSpec.Control;
using CoreSpec.Native;

namespace CoreSpec.Host;

/// <summary>
/// Verification can inspect the same surfaces as the console but cannot
/// perform system actions. The settings, layout and ledger stores are local
/// to the verification directory. Only the full probe owns a control target.
/// </summary>
internal static class OffscreenVerification
{
    internal static readonly AutoStartStatusDto AutoStartDisabled = new("off", false, true, true,
        "CoreSpecVerify", false, "", true, false, false);

    internal static string ReadScript()
    {
        using var stream = typeof(OffscreenVerification).Assembly
            .GetManifestResourceStream("verification/console-verification.js")
            ?? throw new InvalidDataException("未找到离屏验收脚本。");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static bool Allows(string command, OffscreenTargetProcess? target, uint pid, long createTime) =>
        command switch
        {
            "ui.ready" or "ui.firstPaint" or "ui.suspending" or "ui.closeDecision" or "view.state" or "view.setActive" or "process.setQuery" or "query.update" or
            "history.leaders" or "process.ruleTargets" or "process.search" or "process.select" or
            "process.inspect" or "process.suspendedLedger" or "telemetry.pause" or
            "settings.get" or "settings.save" or "settings.set" or "workspace.save" or
            "governance.getState" or "governance.getActionLog" or "governance.listPowerPlans" or
            "governance.getObservation" or "governance.testPattern" or "governance.dryRun" or "governance.listBackups" or
            "startup.list" or "service.list" or "autostart.status" => true,
            "process.setPriority" or "process.setAffinity" or "process.setEcoMode" or
            "process.suspend" or "process.resume" => target?.Owns(pid, createTime) == true,
            _ => false
        };
}

/// <summary>Never resolve an executable from an argument or a sibling file.</summary>
internal sealed class OffscreenTargetProcess : IDisposable
{
    private IntPtr _job;
    private Process? _child;
    internal uint Pid { get; }
    internal long CreateTime { get; }
    internal bool Exited { get; private set; }

    internal OffscreenTargetProcess()
    {
        if (!NvmlSession.IsStandardProcess())
            throw new InvalidOperationException("完整离屏控制验收仅允许使用普通权限。");
        string image = Environment.ProcessPath ?? throw new InvalidOperationException("无法定位当前核鉴程序。");
        using var imageLock = File.OpenRead(image);
        if (!SelfUpdateApplier.VerifyTargetCoreSpecIdentity(image))
            throw new InvalidOperationException("请从核鉴可执行文件而非外部宿主运行离屏验收。");

        _job = Kernel32Api.CreateJobObjectW(IntPtr.Zero, null);
        if (_job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!Kernel32Api.SetInformationJobObject(_job, 9, ref limits,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            // Until job assignment succeeds the dummy waits for its owner.
            // A failed launch or assignment closes stdin without an ACK.
            _child = Process.Start(new ProcessStartInfo(image)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                ArgumentList = { "--verify-dummy-target", "--wait-owner", "--seconds=120" }
            }) ?? throw new InvalidOperationException("未能启动验收替身。");
            if (!Kernel32Api.AssignProcessToJobObject(_job, _child.Handle) ||
                !Kernel32Api.GetProcessTimes(_child.Handle, out var ct, out _, out _, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            _child.StandardInput.BaseStream.WriteByte(1);
            _child.StandardInput.Close();
            Pid = (uint)_child.Id;
            CreateTime = ct.ToInt64();
            if (!Owns(Pid, CreateTime)) throw new InvalidOperationException("验收替身未就绪。");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal bool Owns(uint pid, long createTime) =>
        pid != 0 && createTime > 0 && pid == Pid && createTime == CreateTime &&
        _job != IntPtr.Zero && _child is { HasExited: false };

    public void Dispose()
    {
        if (_job != IntPtr.Zero)
        {
            Kernel32Api.CloseHandle(_job);
            _job = IntPtr.Zero;
        }
        if (_child == null) return;
        try
        {
            try { _child.StandardInput.Close(); } catch (IOException) { }
            Exited = _child.WaitForExit(3000);
        }
        finally
        {
            _child.Dispose();
            _child = null;
        }
    }
}
