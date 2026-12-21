using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("核鉴 · CoreSpec 系统资源与进程监视器（轻量启动器）")]
[assembly: AssemblyDescription("核鉴 (CoreSpec) 轻量启动器：检测 .NET 10 Desktop Runtime (x64) 并提供一键跳转下载")]
[assembly: AssemblyCompany("Lixing 砺行")]
[assembly: AssemblyProduct("CoreSpec 核鉴系统资源与进程监视器")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Cormor")]
[assembly: AssemblyVersion("2.7.1.0")]
[assembly: AssemblyFileVersion("2.7.1.0")]

namespace CoreSpec.LiteLauncher
{
    internal static class Program
    {
        internal const int RequiredMajor = 10;
        internal const string DirectDownloadUrl = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";
        internal const string DownloadPageUrl = "https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0";
        internal const string FullEditionUrl = "https://github.com/Cormor/CoreSpec/releases/latest";

        private static readonly HashSet<string> AllowedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            DirectDownloadUrl,
            DownloadPageUrl,
            FullEditionUrl
        };

        private static readonly string[] SyncCliPrefixes = new string[]
        {
            "--uninstall",
            "--verify-offscreen",
            "--self-bench",
            "--verify-dummy-target",
            "--task-op",
            "--apply-update",
            "--nvml-worker",
            "--observe-",
            "--residency-cycles",
            "--console-interval",
            "--warm-exit"
        };

        [STAThread]
        private static int Main(string[] args)
        {
            string launcherPath = Assembly.GetExecutingAssembly().Location;
            string launcherDir = Path.GetDirectoryName(launcherPath);
            if (string.IsNullOrEmpty(launcherDir))
            {
                launcherDir = AppDomain.CurrentDomain.BaseDirectory;
            }
            string payloadPath = Path.Combine(launcherDir, "app", "CoreSpec.exe");

            bool checkJson = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--check-runtime-json", StringComparison.OrdinalIgnoreCase))
                    {
                        checkJson = true;
                        break;
                    }
                }
            }

            DetectionResult detection = DotNetDesktopDetector.Detect();

            if (checkJson)
            {
                bool payloadExists = File.Exists(payloadPath);
                WriteStdoutUtf8(detection.ToJson(payloadPath, payloadExists) + Environment.NewLine);
                return (detection.Ready && payloadExists) ? 0 : 2;
            }

            if (!detection.Ready)
            {
                if (!Environment.UserInteractive)
                {
                    WriteStderrUtf8(BuildMissingSummary(detection) + Environment.NewLine +
                        "官方一键下载：" + DirectDownloadUrl + Environment.NewLine +
                        "完整单文件版：" + FullEditionUrl);
                    return 2;
                }

                DetectionResult retryResult = MissingRuntimeDialog.Show(detection, launcherPath);
                if (retryResult == null || !retryResult.Ready)
                {
                    return 2;
                }
                detection = retryResult;
            }

            if (!File.Exists(payloadPath))
            {
                string missingMsg = "未找到轻量版核心程序文件：" + Environment.NewLine + payloadPath +
                    Environment.NewLine + Environment.NewLine +
                    "请确保已完整解压轻量包并保留 app\\CoreSpec.exe 目录结构。";
                if (!Environment.UserInteractive)
                {
                    WriteStderrUtf8(missingMsg);
                }
                else
                {
                    MessageBox.Show(missingMsg, "核鉴 CoreSpec — 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return 3;
            }

            return LaunchPayload(payloadPath, launcherPath, args ?? new string[0], detection);
        }

        private static void WriteStdoutUtf8(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            try
            {
                using (Stream stdout = Console.OpenStandardOutput())
                {
                    if (stdout != Stream.Null)
                    {
                        stdout.Write(bytes, 0, bytes.Length);
                        stdout.Flush();
                        return;
                    }
                }
            }
            catch
            {
                // Fall back to Console.Out below.
            }
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            Console.Out.Write(text);
        }

        private static void WriteStderrUtf8(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text + Environment.NewLine);
            try
            {
                using (Stream stderr = Console.OpenStandardError())
                {
                    if (stderr != Stream.Null)
                    {
                        stderr.Write(bytes, 0, bytes.Length);
                        stderr.Flush();
                        return;
                    }
                }
            }
            catch
            {
                // Fall back to Console.Error below.
            }
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            Console.Error.WriteLine(text);
        }

        internal static bool OpenAllowedUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || !AllowedUrls.Contains(url))
            {
                return false;
            }
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = url;
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static string BuildMissingSummary(DetectionResult detection)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("未检测到兼容的 .NET ");
            sb.Append(RequiredMajor);
            sb.Append(" Desktop Runtime (x64)，无法启动核鉴 CoreSpec 轻量版。");
            if (detection.OtherDesktopVersions.Count > 0)
            {
                sb.AppendLine();
                sb.Append("本机已检测到的不兼容桌面运行时：");
                sb.Append(string.Join("、", detection.OtherDesktopVersions.ToArray()));
            }
            if (!string.IsNullOrEmpty(detection.Reason))
            {
                sb.AppendLine();
                sb.Append("检测详情：");
                sb.Append(detection.Reason);
            }
            return sb.ToString();
        }

        private static int LaunchPayload(string payloadPath, string launcherPath, string[] args, DetectionResult detection)
        {
            bool waitSync = ShouldWaitSynchronously(args);
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = payloadPath;
            psi.Arguments = JoinQuotedArgs(args);
            psi.WorkingDirectory = Environment.CurrentDirectory;
            psi.UseShellExecute = false;

            string overrideRoot = Environment.GetEnvironmentVariable("CORESPEC_LITE_DOTNET_ROOT");
            string inheritedX64 = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64");
            string inheritedRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");

            bool needPinRoot = !string.IsNullOrWhiteSpace(overrideRoot) ||
                (!string.IsNullOrWhiteSpace(inheritedX64) && !PathsEqual(inheritedX64, detection.ResolvedRoot)) ||
                (!string.IsNullOrWhiteSpace(inheritedRoot) && !PathsEqual(inheritedRoot, detection.ResolvedRoot));

            if (needPinRoot && !string.IsNullOrEmpty(detection.ResolvedRoot))
            {
                psi.EnvironmentVariables["DOTNET_ROOT_X64"] = detection.ResolvedRoot;
                psi.EnvironmentVariables["DOTNET_ROOT"] = detection.ResolvedRoot;
            }
            psi.EnvironmentVariables["CORESPEC_LITE_LAUNCHER"] = launcherPath;

            try
            {
                Process proc = Process.Start(psi);
                if (proc == null)
                {
                    return 4;
                }
                if (waitSync)
                {
                    proc.WaitForExit();
                    return proc.ExitCode;
                }
                proc.Dispose();
                return 0;
            }
            catch (Exception ex)
            {
                string msg = "启动核鉴核心程序失败：" + ex.Message;
                if (!Environment.UserInteractive)
                {
                    WriteStderrUtf8(msg);
                }
                else
                {
                    MessageBox.Show(msg, "核鉴 CoreSpec — 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return 4;
            }
        }

        private static bool ShouldWaitSynchronously(string[] args)
        {
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.IsNullOrEmpty(a)) continue;
                for (int j = 0; j < SyncCliPrefixes.Length; j++)
                {
                    if (a.StartsWith(SyncCliPrefixes[j], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal static bool PathsEqual(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                string na = Path.GetFullPath(a.Trim()).TrimEnd('\\', '/');
                string nb = Path.GetFullPath(b.Trim()).TrimEnd('\\', '/');
                return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        // Exact Win32 CommandLineToArgvW quoting rules.
        internal static string QuoteWindowsArg(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length == 0) return "\"\"";

            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }
            if (!needsQuotes) return arg;

            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string JoinQuotedArgs(string[] args)
        {
            if (args == null || args.Length == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(QuoteWindowsArg(args[i]));
            }
            return sb.ToString();
        }
    }

    internal sealed class SemVer : IComparable<SemVer>
    {
        public readonly int Major;
        public readonly int Minor;
        public readonly int Patch;
        public readonly string Text;

        public SemVer(int major, int minor, int patch, string text)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            Text = text;
        }

        public static bool TryParseStable(string raw, out SemVer version)
        {
            version = null;
            if (string.IsNullOrEmpty(raw)) return false;
            if (raw.IndexOf('-') >= 0 || raw.IndexOf('+') >= 0) return false;
            string[] parts = raw.Split('.');
            if (parts.Length != 3) return false;
            int maj, min, pat;
            if (!int.TryParse(parts[0], out maj) || maj < 0) return false;
            if (!int.TryParse(parts[1], out min) || min < 0) return false;
            if (!int.TryParse(parts[2], out pat) || pat < 0) return false;
            version = new SemVer(maj, min, pat, raw);
            return true;
        }

        public int CompareTo(SemVer other)
        {
            if (other == null) return 1;
            int c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            return Patch.CompareTo(other.Patch);
        }
    }

    internal sealed class DetectionResult
    {
        public bool Ready;
        public string ResolvedRoot = "";
        public string DesktopVersion = "";
        public string NetCoreVersion = "";
        public string HostFxrVersion = "";
        public string Reason = "";
        public List<string> ScannedRoots = new List<string>();
        public List<string> OtherDesktopVersions = new List<string>();

        public string ToJson(string payloadPath, bool payloadExists)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('{');
            sb.Append("\"ready\":").Append(Ready ? "true" : "false");
            sb.Append(",\"requiredMajor\":").Append(Program.RequiredMajor);
            sb.Append(",\"resolvedRoot\":\"").Append(EscapeJson(ResolvedRoot)).Append('"');
            sb.Append(",\"desktopVersion\":\"").Append(EscapeJson(DesktopVersion)).Append('"');
            sb.Append(",\"netCoreVersion\":\"").Append(EscapeJson(NetCoreVersion)).Append('"');
            sb.Append(",\"hostFxrVersion\":\"").Append(EscapeJson(HostFxrVersion)).Append('"');
            sb.Append(",\"otherDesktopVersions\":").Append(JsonStringArray(OtherDesktopVersions));
            sb.Append(",\"scannedRoots\":").Append(JsonStringArray(ScannedRoots));
            sb.Append(",\"reason\":\"").Append(EscapeJson(Reason)).Append('"');
            sb.Append(",\"directDownloadUrl\":\"").Append(EscapeJson(Program.DirectDownloadUrl)).Append('"');
            sb.Append(",\"downloadPageUrl\":\"").Append(EscapeJson(Program.DownloadPageUrl)).Append('"');
            sb.Append(",\"fullEditionUrl\":\"").Append(EscapeJson(Program.FullEditionUrl)).Append('"');
            sb.Append(",\"payloadPath\":\"").Append(EscapeJson(payloadPath)).Append('"');
            sb.Append(",\"payloadExists\":").Append(payloadExists ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }

        private static string JsonStringArray(List<string> items)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(EscapeJson(items[i])).Append('"');
            }
            sb.Append(']');
            return sb.ToString();
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            StringBuilder sb = new StringBuilder(value.Length + 8);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }
    }

    internal static class DotNetDesktopDetector
    {
        public static DetectionResult Detect()
        {
            DetectionResult result = new DetectionResult();

            if (string.Equals(Environment.GetEnvironmentVariable("CORESPEC_LITE_SIMULATE_MISSING_DOTNET"), "1", StringComparison.Ordinal))
            {
                result.Reason = "已通过环境变量模拟缺失 .NET 10 Desktop Runtime。";
                return result;
            }

            List<string> roots = new List<string>();
            string overrideRoot = Environment.GetEnvironmentVariable("CORESPEC_LITE_DOTNET_ROOT");
            if (!string.IsNullOrWhiteSpace(overrideRoot))
            {
                // Strict isolated test mode: probe ONLY this directory.
                AddCandidate(roots, overrideRoot);
            }
            else
            {
                AddCandidate(roots, Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"));
                AddCandidate(roots, Environment.GetEnvironmentVariable("DOTNET_ROOT"));
                AddCandidate(roots, ReadRegistryString(RegistryView.Registry32, @"SOFTWARE\dotnet\Setup\InstalledVersions\x64", "InstallLocation"));
                AddCandidate(roots, ReadRegistryString(RegistryView.Registry64, @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedhost", "Path"));
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(pf))
                {
                    AddCandidate(roots, Path.Combine(pf, "dotnet"));
                }
            }

            result.ScannedRoots = roots;
            HashSet<string> otherSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool sawDesktop10MissingPair = false;
            bool sawDesktop10MissingFxr = false;

            for (int i = 0; i < roots.Count; i++)
            {
                string root = roots[i];
                if (!Directory.Exists(root)) continue;

                SemVer bestFxr = FindBestHostFxr(root);
                List<SemVer> desktopVersions = FindDesktopVersions(root);
                List<SemVer> netCoreVersions = FindNetCoreVersions(root);

                for (int d = 0; d < desktopVersions.Count; d++)
                {
                    SemVer dv = desktopVersions[d];
                    if (dv.Major != Program.RequiredMajor && otherSeen.Add(dv.Text))
                    {
                        result.OtherDesktopVersions.Add(dv.Text);
                    }
                }

                // Prefer highest compatible Desktop 10.x that has a matching NetCore 10.<minor>.<patch2>=patch in the SAME root.
                for (int d = desktopVersions.Count - 1; d >= 0; d--)
                {
                    SemVer dv = desktopVersions[d];
                    if (dv.Major != Program.RequiredMajor) continue;

                    SemVer pairedCore = FindMatchingNetCore(netCoreVersions, dv);
                    if (pairedCore == null)
                    {
                        sawDesktop10MissingPair = true;
                        continue;
                    }
                    if (bestFxr == null || bestFxr.Major < Program.RequiredMajor)
                    {
                        sawDesktop10MissingFxr = true;
                        continue;
                    }

                    result.Ready = true;
                    result.ResolvedRoot = root;
                    result.DesktopVersion = dv.Text;
                    result.NetCoreVersion = pairedCore.Text;
                    result.HostFxrVersion = bestFxr.Text;
                    result.Reason = "已检测到兼容的 .NET " + dv.Text + " Desktop Runtime (x64)。";
                    return result;
                }
            }

            if (sawDesktop10MissingPair)
            {
                result.Reason = "检测到 .NET 10 Desktop Runtime 目录，但同一根目录下缺少补丁版本匹配的 Microsoft.NETCore.App。";
            }
            else if (sawDesktop10MissingFxr)
            {
                result.Reason = "检测到 .NET 10 Desktop Runtime，但同一根目录下缺少 hostfxr (>= 10)。";
            }
            else if (result.OtherDesktopVersions.Count > 0)
            {
                result.Reason = "本机仅找到其他主版本的 .NET Desktop Runtime，缺少 .NET 10 (x64)。";
            }
            else
            {
                result.Reason = "在常规 x64 安装路径及注册表中未找到 .NET 10 Desktop Runtime。";
            }

            return result;
        }

        private static void AddCandidate(List<string> list, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string cleaned;
            try
            {
                cleaned = Path.GetFullPath(raw.Trim()).TrimEnd('\\', '/');
            }
            catch
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], cleaned, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            list.Add(cleaned);
        }

        private static string ReadRegistryString(RegistryView view, string subKey, string valueName)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey key = baseKey.OpenSubKey(subKey, false))
                {
                    if (key == null) return null;
                    object val = key.GetValue(valueName);
                    return val as string;
                }
            }
            catch
            {
                return null;
            }
        }

        private static SemVer FindBestHostFxr(string root)
        {
            string fxrDir = Path.Combine(root, "host", "fxr");
            if (!Directory.Exists(fxrDir)) return null;
            SemVer best = null;
            string[] dirs;
            try { dirs = Directory.GetDirectories(fxrDir); }
            catch { return null; }

            for (int i = 0; i < dirs.Length; i++)
            {
                string name = Path.GetFileName(dirs[i]);
                SemVer v;
                if (!SemVer.TryParseStable(name, out v)) continue;
                if (!File.Exists(Path.Combine(dirs[i], "hostfxr.dll"))) continue;
                if (best == null || v.CompareTo(best) > 0)
                {
                    best = v;
                }
            }
            return best;
        }

        private static List<SemVer> FindDesktopVersions(string root)
        {
            List<SemVer> list = new List<SemVer>();
            string dir = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(dir)) return list;
            string[] dirs;
            try { dirs = Directory.GetDirectories(dir); }
            catch { return list; }

            for (int i = 0; i < dirs.Length; i++)
            {
                string name = Path.GetFileName(dirs[i]);
                SemVer v;
                if (!SemVer.TryParseStable(name, out v)) continue;
                if (!File.Exists(Path.Combine(dirs[i], "System.Windows.Forms.dll"))) continue;
                list.Add(v);
            }
            list.Sort();
            return list;
        }

        private static List<SemVer> FindNetCoreVersions(string root)
        {
            List<SemVer> list = new List<SemVer>();
            string dir = Path.Combine(root, "shared", "Microsoft.NETCore.App");
            if (!Directory.Exists(dir)) return list;
            string[] dirs;
            try { dirs = Directory.GetDirectories(dir); }
            catch { return list; }

            for (int i = 0; i < dirs.Length; i++)
            {
                string name = Path.GetFileName(dirs[i]);
                SemVer v;
                if (!SemVer.TryParseStable(name, out v)) continue;
                list.Add(v);
            }
            list.Sort();
            return list;
        }

        private static SemVer FindMatchingNetCore(List<SemVer> netCoreVersions, SemVer desktop)
        {
            SemVer best = null;
            for (int i = 0; i < netCoreVersions.Count; i++)
            {
                SemVer c = netCoreVersions[i];
                if (c.Major == desktop.Major && c.Minor == desktop.Minor && c.Patch >= desktop.Patch)
                {
                    if (best == null || c.CompareTo(best) > 0)
                    {
                        best = c;
                    }
                }
            }
            return best;
        }
    }

    internal static class MissingRuntimeDialog
    {
        private const int BtnDownload = 101;
        private const int BtnRetry = 102;
        private const int BtnFullEdition = 103;

        private const uint TDF_ENABLE_HYPERLINKS = 0x0001;
        private const uint TDF_USE_HICON_MAIN = 0x0002;
        private const uint TDF_ALLOW_DIALOG_CANCELLATION = 0x0008;
        private const uint TDF_USE_COMMAND_LINKS = 0x0010;

        private const int TDCBF_CLOSE_BUTTON = 0x0020;

        private const uint TDN_BUTTON_CLICKED = 2;
        private const uint TDN_HYPERLINK_CLICKED = 3;

        private const uint WM_USER = 0x0400;
        private const uint TDM_SET_ELEMENT_TEXT = WM_USER + 108;
        private const int TDE_CONTENT = 0;

        private delegate IntPtr TaskDialogCallbackProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr lpRefData);

        // Windows SDK CommCtrl.h wraps both structs in <pshpack1.h> on x86 and x64.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct TASKDIALOG_BUTTON
        {
            public int nButtonID;
            public IntPtr pszButtonText;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct TASKDIALOGCONFIG
        {
            public uint cbSize;
            public IntPtr hwndParent;
            public IntPtr hInstance;
            public uint dwFlags;
            public uint dwCommonButtons;
            public IntPtr pszWindowTitle;
            public IntPtr hMainIcon;
            public IntPtr pszMainInstruction;
            public IntPtr pszContent;
            public uint cButtons;
            public IntPtr pButtons;
            public int nDefaultButton;
            public uint cRadioButtons;
            public IntPtr pRadioButtons;
            public int nDefaultRadioButton;
            public IntPtr pszVerificationText;
            public IntPtr pszExpandedInformation;
            public IntPtr pszExpandedControlText;
            public IntPtr pszCollapsedControlText;
            public IntPtr hFooterIcon;
            public IntPtr pszFooter;
            public TaskDialogCallbackProc pfCallback;
            public IntPtr lpCallbackData;
            public uint cxWidth;
        }

        [DllImport("comctl32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int TaskDialogIndirect(
            ref TASKDIALOGCONFIG pTaskConfig,
            out int pnButton,
            out int pnRadioButton,
            out bool pfVerificationFlagChecked);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam);

        private static DetectionResult _latestReady;

        public static DetectionResult Show(DetectionResult initial, string launcherPath)
        {
            _latestReady = null;
            List<IntPtr> allocated = new List<IntPtr>();
            Icon exeIcon = null;
            try
            {
                string t1 = "一键跳转下载 .NET 10 Desktop Runtime (x64)\n使用默认浏览器直接下载微软官方 x64 安装程序（推荐）";
                string t2 = "我已安装完成，立即重新检测并启动\n重新扫描本机 .NET 10 桌面运行时并启动核鉴";
                string t3 = "不想安装运行时？前往下载内置 .NET 的完整单文件版\n打开 GitHub Releases 下载独立运行版（约 20 MiB，双击即用）";

                TASKDIALOG_BUTTON[] buttons = new TASKDIALOG_BUTTON[3];
                buttons[0].nButtonID = BtnDownload;
                buttons[0].pszButtonText = Alloc(t1, allocated);
                buttons[1].nButtonID = BtnRetry;
                buttons[1].pszButtonText = Alloc(t2, allocated);
                buttons[2].nButtonID = BtnFullEdition;
                buttons[2].pszButtonText = Alloc(t3, allocated);

                int btnSize = Marshal.SizeOf(typeof(TASKDIALOG_BUTTON));
                IntPtr pButtons = Marshal.AllocHGlobal(btnSize * buttons.Length);
                allocated.Add(pButtons);
                for (int i = 0; i < buttons.Length; i++)
                {
                    IntPtr slot = new IntPtr(pButtons.ToInt64() + i * btnSize);
                    Marshal.StructureToPtr(buttons[i], slot, false);
                }

                try
                {
                    exeIcon = Icon.ExtractAssociatedIcon(launcherPath);
                }
                catch
                {
                    exeIcon = null;
                }

                TASKDIALOGCONFIG cfg = new TASKDIALOGCONFIG();
                cfg.cbSize = (uint)Marshal.SizeOf(typeof(TASKDIALOGCONFIG));
                cfg.hwndParent = IntPtr.Zero;
                cfg.dwFlags = TDF_ENABLE_HYPERLINKS | TDF_ALLOW_DIALOG_CANCELLATION | TDF_USE_COMMAND_LINKS;
                if (exeIcon != null)
                {
                    cfg.dwFlags |= TDF_USE_HICON_MAIN;
                    cfg.hMainIcon = exeIcon.Handle;
                }
                cfg.dwCommonButtons = TDCBF_CLOSE_BUTTON;
                cfg.pszWindowTitle = Alloc("核鉴 CoreSpec — 缺少运行环境", allocated);
                cfg.pszMainInstruction = Alloc("需要 .NET 10 Desktop Runtime (x64)", allocated);
                cfg.pszContent = Alloc(Program.BuildMissingSummary(initial), allocated);
                cfg.cButtons = (uint)buttons.Length;
                cfg.pButtons = pButtons;
                cfg.nDefaultButton = BtnDownload;
                cfg.pszFooter = Alloc(
                    "也可访问 <a href=\"" + Program.DownloadPageUrl + "\">微软官方 .NET 10 中文下载页</a> 手动选择安装包",
                    allocated);
                TaskDialogCallbackProc callback = new TaskDialogCallbackProc(OnCallback);
                cfg.pfCallback = callback;

                int selectedButton;
                int selectedRadio;
                bool verified;
                int hr = TaskDialogIndirect(ref cfg, out selectedButton, out selectedRadio, out verified);
                GC.KeepAlive(callback);
                if (hr == 0)
                {
                    return _latestReady;
                }
            }
            catch
            {
                // Fall back to standard MessageBox below.
            }
            finally
            {
                if (exeIcon != null)
                {
                    exeIcon.Dispose();
                }
                for (int i = 0; i < allocated.Count; i++)
                {
                    Marshal.FreeHGlobal(allocated[i]);
                }
            }

            DialogResult fallback = MessageBox.Show(
                Program.BuildMissingSummary(initial) + Environment.NewLine + Environment.NewLine +
                "是否立即打开浏览器下载微软官方 .NET 10 Desktop Runtime (x64)？",
                "核鉴 CoreSpec — 缺少 .NET 10 运行环境",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (fallback == DialogResult.Yes)
            {
                Program.OpenAllowedUrl(Program.DirectDownloadUrl);
            }
            return null;
        }

        private static IntPtr Alloc(string text, List<IntPtr> list)
        {
            IntPtr ptr = Marshal.StringToHGlobalUni(text ?? "");
            list.Add(ptr);
            return ptr;
        }

        private static IntPtr OnCallback(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr lpRefData)
        {
            if (msg == TDN_HYPERLINK_CLICKED)
            {
                string href = Marshal.PtrToStringUni(lParam);
                Program.OpenAllowedUrl(href);
                return IntPtr.Zero;
            }
            if (msg == TDN_BUTTON_CLICKED)
            {
                int id = wParam.ToInt32();
                if (id == BtnDownload)
                {
                    bool opened = Program.OpenAllowedUrl(Program.DirectDownloadUrl);
                    string msgText = opened
                        ? "已通过默认浏览器打开微软官方下载链接。安装完成后，请点击下方「我已安装完成，立即重新检测并启动」。"
                        : "无法自动打开浏览器，请手动访问：" + Program.DirectDownloadUrl;
                    SendMessage(hwnd, TDM_SET_ELEMENT_TEXT, new IntPtr(TDE_CONTENT), msgText);
                    return new IntPtr(1); // S_FALSE: keep dialog open
                }
                if (id == BtnFullEdition)
                {
                    Program.OpenAllowedUrl(Program.FullEditionUrl);
                    return new IntPtr(1);
                }
                if (id == BtnRetry)
                {
                    DetectionResult retry = DotNetDesktopDetector.Detect();
                    if (retry.Ready)
                    {
                        _latestReady = retry;
                        return IntPtr.Zero; // S_OK: close dialog and launch
                    }
                    string retryText = "[" + DateTime.Now.ToString("HH:mm:ss") + "] 仍未检测到兼容的 .NET 10 Desktop Runtime (x64)。\n" +
                        Program.BuildMissingSummary(retry);
                    SendMessage(hwnd, TDM_SET_ELEMENT_TEXT, new IntPtr(TDE_CONTENT), retryText);
                    return new IntPtr(1);
                }
            }
            return IntPtr.Zero;
        }
    }
}
