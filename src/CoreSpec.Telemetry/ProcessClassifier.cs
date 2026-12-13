namespace CoreSpec.Telemetry;

/// <summary>
/// Single authoritative risk-tier & category classifier shared by Telemetry and Control.
/// L3 hard-locked processes (including dwm.exe to protect background GPU pipelines) can NEVER be terminated or suspended.
/// Only explorer.exe is L1 restartable shell.
/// </summary>
public static class ProcessClassifier
{
    private static readonly HashSet<string> StaticL3Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "System Idle Process",
        "Idle",
        "Registry",
        "Memory Compression",
        "Secure System",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "winlogon.exe",
        "services.exe",
        "lsass.exe",
        "lsaiso.exe",
        "fontdrvhost.exe",
        "dwm.exe",
        "ntoskrnl.exe"
    };

    private static readonly HashSet<string> StaticL2Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe",
        "MsMpEng.exe",
        "NisSrv.exe",
        "SecurityHealthService.exe",
        "audiodg.exe",
        "spoolsv.exe",
        "SearchIndexer.exe",
        "SearchHost.exe",
        "ctfmon.exe",
        "sihost.exe",
        "RuntimeBroker.exe",
        "taskhostw.exe",
        "WmiPrvSE.exe",
        "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe",
        "TextInputHost.exe",
        "vmmem",
        "vmmemWSL",
        "wslservice.exe",
        "NVDisplay.Container.exe",
        "nvcontainer.exe",
        "dasHost.exe",
        "dllhost.exe",
        "conhost.exe"
    };

    private static readonly HashSet<string> BrowserNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "arc.exe", "msedgewebview2.exe"
    };

    private static readonly HashSet<string> DevNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "code.exe", "devenv.exe", "rider64.exe", "idea64.exe", "pycharm64.exe",
        "node.exe", "python.exe", "python3.exe", "dotnet.exe", "msbuild.exe", "cl.exe", "link.exe",
        "rustc.exe", "cargo.exe", "go.exe", "java.exe", "javaw.exe", "git.exe",
        "pwsh.exe", "powershell.exe", "WindowsTerminal.exe", "wsl.exe", "wslhost.exe", "vmmem", "vmmemWSL", "dockerd.exe"
    };

    private static readonly HashSet<string> GpuWorkloadHints = new(StringComparer.OrdinalIgnoreCase)
    {
        "blender.exe", "unrealEditor.exe", "unity.exe", "obs64.exe", "resolve.exe", "premiere.exe",
        "afterfx.exe", "photoshop.exe", "cuda", "nvcontainer.exe", "NVDisplay.Container.exe",
        "comfyui", "ollama.exe", "llama-server.exe", "parsecd.exe"
    };

    public static bool IsStaticL3(uint pid, string name)
    {
        if (pid == 0 || pid == 4) return true;
        return StaticL3Names.Contains(name);
    }

    public static bool IsGpuPriorityProtected(uint pid, string? name)
    {
        if (pid == 0 || pid == 4 || string.IsNullOrWhiteSpace(name)) return true;
        string trimmed = name.Trim();
        return StaticL3Names.Contains(trimmed) || trimmed.Equals("audiodg.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRestartableShellL1(string name)
    {
        return name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetRiskLevel(uint pid, string name, bool isCritical, bool isSelfOrOwned)
    {
        if (isSelfOrOwned || isCritical || IsStaticL3(pid, name))
            return "L3";
        if (IsRestartableShellL1(name))
            return "L1";
        if (StaticL2Names.Contains(name))
            return "L2";
        return "L0";
    }

    public static string ClassifyCategory(uint pid, string name, string exePath, int serviceCount)
    {
        if (pid == 0 || pid == 4 || IsStaticL3(pid, name))
            return "system";
        if (BrowserNames.Contains(name))
            return "browser";
        if (DevNames.Contains(name))
            return "dev";
        if (GpuWorkloadHints.Contains(name))
            return "gpu";
        if (serviceCount > 0 || name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
            return "service";
        if (!string.IsNullOrEmpty(exePath) &&
            exePath.StartsWith(@"C:\Windows\", StringComparison.OrdinalIgnoreCase))
            return "system";
        return "app";
    }

    public static string GetFamilyKey(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "unknown";
        string trimmed = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : name;
        return trimmed.ToLowerInvariant();
    }
}
