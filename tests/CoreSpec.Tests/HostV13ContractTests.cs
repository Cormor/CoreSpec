using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class HostV13ContractTests
{
    private sealed class IsolatedTargetHarness : IDisposable
    {
        private IntPtr _jobHandle;
        public Process RootProcess { get; }
        public uint RootPid => (uint)RootProcess.Id;
        public long RootCreateTime { get; }

        public IsolatedTargetHarness()
        {
            string targetExe = Path.Combine(AppContext.BaseDirectory, "CoreSpec.TestTarget.exe");
            Assert.True(File.Exists(targetExe), $"TestTarget executable missing at {targetExe}");

            _jobHandle = Kernel32Api.CreateJobObjectW(IntPtr.Zero, null);
            try
            {
                Assert.NotEqual(IntPtr.Zero, _jobHandle);

                var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                bool setOk = Kernel32Api.SetInformationJobObject(
                    _jobHandle,
                    9,
                    ref limits,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
                Assert.True(setOk);

                var psi = new ProcessStartInfo(targetExe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true
                };
                psi.ArgumentList.Add("--children");
                psi.ArgumentList.Add("0");
                psi.ArgumentList.Add("--seconds");
                psi.ArgumentList.Add("30");

                RootProcess = Process.Start(psi)!;
                Assert.NotNull(RootProcess);
                if (!Kernel32Api.AssignProcessToJobObject(_jobHandle, RootProcess.Handle))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                string? readyLine = RootProcess.StandardOutput.ReadLine();
                Assert.NotNull(readyLine);
                Assert.StartsWith("READY ", readyLine);

                using var reader = new NtSystemSnapshotReader();
                var snap = new List<RawProcessRecord>(1024);
                reader.ReadAllProcesses(snap);
                var rec = snap.First(r => r.Pid == RootPid);
                RootCreateTime = rec.CreateTime;
            }
            catch
            {
                try { RootProcess?.Kill(entireProcessTree: true); }
                finally
                {
                    RootProcess?.Dispose();
                    if (_jobHandle != IntPtr.Zero) Kernel32Api.CloseHandle(_jobHandle);
                }
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                if (!RootProcess.HasExited)
                {
                    RootProcess.StandardInput.WriteLine("EXIT");
                    RootProcess.StandardInput.Flush();
                    if (!RootProcess.WaitForExit(1000)) RootProcess.Kill(true);
                }
            }
            catch
            {
            }
            RootProcess.Dispose();
            if (_jobHandle != IntPtr.Zero)
            {
                Kernel32Api.CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
        }
    }

    private sealed class TempHostFixture : IDisposable
    {
        public string TempDir { get; }
        public BoundedLogger Logger { get; }
        public SettingsStore SettingsStore { get; }
        public SuspendedLedgerStore Ledger { get; }
        public SystemTelemetryEngine Engine { get; }
        public ProcessController ProcessCtrl { get; }
        public MainConsoleHost Host { get; }
        public List<JsonDocument> Messages { get; } = new();
        public List<bool> PauseCallbacks { get; } = new();
        private readonly object _msgLock = new();

        public TempHostFixture(
            string? initialView = null,
            ElevatedHandoffSnapshot? handoffSnapshot = null, bool governance = false)
        {
            TempDir = Path.Combine(Path.GetTempPath(), "CoreSpecHostV13Tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TempDir);
            Logger = new BoundedLogger(Path.Combine(TempDir, "logs"));
            SettingsStore = new SettingsStore(Path.Combine(TempDir, "settings.json"));
            Ledger = new SuspendedLedgerStore(Path.Combine(TempDir, "suspended-ledger.json"));
            Engine = new SystemTelemetryEngine();
            ProcessCtrl = new ProcessController(Ledger, Logger);
            var session = governance ? CoreSpec.Host.Program.IsolatedGovernance(Engine, ProcessCtrl, TempDir) : null;
            Host = new MainConsoleHost(
                Engine,
                ProcessCtrl,
                new StartupManager(),
                new ServiceManager(),
                new AutoStartManager("CoreSpec_UnitTest_V13_Unused"),
                SettingsStore,
                new EmbeddedAssetStore(),
                Logger,
                _ => { },
                () => { },
                initialView: initialView,
                handoffSnapshot: handoffSnapshot,
                onPauseChanged: p => PauseCallbacks.Add(p), governanceEngine: session?.Engine) { Governance = session };
            if (session != null) session.Changed += Host.PushGovernanceState;

            Host.OutboundMessageObserverForTest = json =>
            {
                lock (_msgLock)
                {
                    Messages.Add(JsonDocument.Parse(json));
                }
            };
        }

        public async Task<JsonElement> InvokeAsync(string cmd, object? payloadObj = null)
        {
            string reqId = "test_" + Guid.NewGuid().ToString("N");
            JsonElement payload = default;
            if (payloadObj != null)
            {
                string raw = JsonSerializer.Serialize(payloadObj, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var doc = JsonDocument.Parse(raw);
                payload = doc.RootElement.Clone();
            }

            await Host.DispatchCommandForTestAsync(reqId, cmd, payload);

            lock (_msgLock)
            {
                for (int i = Messages.Count - 1; i >= 0; i--)
                {
                    var root = Messages[i].RootElement;
                    if (root.TryGetProperty("type", out var t) && t.GetString() == "reply" &&
                        root.TryGetProperty("reqId", out var r) && r.GetString() == reqId)
                    {
                        return root.Clone();
                    }
                }
            }

            throw new InvalidOperationException($"No reply captured for command {cmd}");
        }

        public IReadOnlyList<JsonElement> GetEventsByType(string type)
        {
            lock (_msgLock)
            {
                return Messages
                    .Select(d => d.RootElement)
                    .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == type)
                    .Select(e => e.Clone())
                    .ToList();
            }
        }

        public void Dispose()
        {
            lock (_msgLock)
            {
                foreach (var d in Messages) d.Dispose();
                Messages.Clear();
            }
            Host.Governance?.Engine.Dispose();
            Engine.Dispose();
            try { Directory.Delete(TempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task GovernanceIpc_UsesIsolatedConfigAndAuditsOnlyJobTarget()
    {
        using var fx = new TempHostFixture(initialView: "governance", governance: true);
        var initial = (await fx.InvokeAsync("ui.ready")).GetProperty("data").GetProperty("governance");
        Assert.False(initial.GetProperty("config").GetProperty("masterEnabled").GetBoolean());
        Assert.Equal("governance", fx.Host.ActiveView);
        Assert.Equal("ruleBadge", ElevatedHandoffArgs.NormalizeSortBy("ruleBadge"));
        var store = new GovernanceStore(Path.Combine(fx.TempDir, "verify-governance.json"));
        var saved = await fx.InvokeAsync("governance.saveConfig", new
        {
            config = new GovernanceConfig { MasterEnabled = false, ProBalance = new() { Enabled = true } }
        });
        Assert.True(saved.GetProperty("ok").GetBoolean(), saved.ToString());
        Assert.True(store.Load().ProBalance.Enabled);
        Assert.True((await fx.InvokeAsync("governance.getState")).GetProperty("data")
            .GetProperty("summary").GetProperty("proBalanceEnabled").GetBoolean());
        Assert.False((await fx.InvokeAsync("governance.setPowerPlan", new { guid = Guid.Empty })).GetProperty("ok").GetBoolean());
        foreach (var kind in new[] { "Rule", "Limiter", "Watchdog" })
        {
            var added = await fx.InvokeAsync("governance.upsert" + kind,
                new { rule = new { id = "test", pattern = "CoreSpec.TestTarget.exe", enabled = false } });
            Assert.True(added.GetProperty("ok").GetBoolean(), added.ToString());
            var cfg = store.Load();
            Assert.Equal(1, cfg.Rules.Count + cfg.CpuLimiterRules.Count + cfg.WatchdogRules.Count);
            Assert.True((await fx.InvokeAsync("governance.delete" + kind, new { id = "test" })).GetProperty("ok").GetBoolean());
        }
        Assert.Contains(fx.Messages, doc => doc.RootElement.GetProperty("type").GetString() == "governance.changed");
        using var target = new IsolatedTargetHarness();
        var args = new { pid = target.RootPid, createTime = target.RootCreateTime.ToString(),
            name = "CoreSpec.TestTarget.exe", level = 2, disableBoost = true, logicalIndices = Array.Empty<int>() };
        foreach (var cmd in new[] { "setCpuSets", "setIoPriority", "setMemoryPriority", "setPriorityBoost", "trimWorkingSet" })
        {
            var reply = await fx.InvokeAsync("process." + cmd, args);
            if (cmd is "setMemoryPriority" or "setPriorityBoost" or "trimWorkingSet")
                Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
            else Assert.NotEqual("INTERNAL_ERROR", reply.GetProperty("errorCode").GetString());
        }
        var log = await fx.InvokeAsync("governance.getActionLog", new { category = "Manual", limit = 5 });
        Assert.Equal(5, log.GetProperty("data").GetArrayLength());
        Assert.Contains("trimWorkingSet", (await fx.InvokeAsync("governance.exportActionLog")).GetProperty("data").GetString());
        await fx.InvokeAsync("governance.clearActionLog");
        Assert.Empty((await fx.InvokeAsync("governance.getActionLog")).GetProperty("data").EnumerateArray());
    }

    [Fact]
    public void HostAssemblyVersion_Is_2_0_1_And_LogPathMatches()
    {
        var asm = typeof(MainConsoleHost).Assembly;
        Assert.Equal(new Version(2, 0, 1, 0), asm.GetName().Version);

        var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Assert.NotNull(infoAttr);
        Assert.StartsWith("2.0.1", infoAttr!.InformationalVersion);

        Assert.Equal(CoreSpecPaths.LogsDir, AppPaths.LogDirectory);
    }

    [Fact]
    public void StartupManager_SafePathExtractionAndLocationResolution_RejectsArgsAndFallbackCleanly()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecStartupLocTests_" + Guid.NewGuid().ToString("N"));
        string spaceDir = Path.Combine(tmpDir, "My App Folder");
        Directory.CreateDirectory(spaceDir);
        try
        {
            string exeA = Path.Combine(spaceDir, "helper tool.exe");
            File.WriteAllText(exeA, "stub");

            // 1. Quoted path with injected shell command arguments -> strips everything after closing quote
            Assert.True(StartupManager.TryExtractExecutablePath($"\"{exeA}\" --minimized & calc.exe", out string? qPath));
            Assert.Equal(Path.GetFullPath(exeA), qPath);

            // 2. Unquoted path containing spaces + CLI flags -> matches exact file via extension boundary
            Assert.True(StartupManager.TryExtractExecutablePath($"{exeA} --silent -mode=1", out string? uqPath));
            Assert.Equal(Path.GetFullPath(exeA), uqPath);

            // 3. Environment variable expansion
            string sysNotepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            if (File.Exists(sysNotepad))
            {
                Assert.True(StartupManager.TryExtractExecutablePath("%SystemRoot%\\System32\\notepad.exe /A foo.txt", out string? envPath));
                Assert.Equal(Path.GetFullPath(sysNotepad), envPath, StringComparer.OrdinalIgnoreCase);
            }

            // 4. Control characters rejected
            Assert.False(StartupManager.TryExtractExecutablePath($"\"{exeA}\"\r\ncalc.exe", out _));

            // 5. OpenLocation on existing file calls explorer launcher with selectFile=true and NO arguments
            var mgr = new StartupManager();
            string? capturedTarget = null;
            bool? capturedSelect = null;
            var resHit = mgr.OpenLocation(
                $"\"{exeA}\" --evil-arg",
                "HKCU_RUN",
                "TestApp",
                null,
                null,
                (path, selectFile) =>
                {
                    capturedTarget = path;
                    capturedSelect = selectFile;
                    return ControlActionResult.Success("mock ok", new { path, selectFile });
                });
            Assert.True(resHit.Ok);
            Assert.Equal(Path.GetFullPath(exeA), capturedTarget);
            Assert.True(capturedSelect);

            // 6. Missing file with existing parent directory -> opens parent directory instead of failing
            string missingInExistingDir = Path.Combine(spaceDir, "removed.exe");
            string? capturedDir = null;
            bool? capturedDirSelect = null;
            var resParent = mgr.OpenLocation(
                $"\"{missingInExistingDir}\" --flag",
                "HKCU_RUN",
                "RemovedApp",
                null,
                null,
                (path, selectFile) =>
                {
                    capturedDir = path;
                    capturedDirSelect = selectFile;
                    return ControlActionResult.Success("mock dir", new { path, selectFile });
                });
            Assert.True(resParent.Ok);
            Assert.Equal(Path.GetFullPath(spaceDir), capturedDir);
            Assert.False(capturedDirSelect);

            // 7. Missing file and missing parent directory -> sanitized FILE_NOT_FOUND without registry acronyms
            string totallyMissing = Path.Combine(tmpDir, "NoSuchSubdir", "gone.exe");
            var resMissing = mgr.OpenLocation($"\"{totallyMissing}\"", "HKLM_RUN", "GoneApp", null, null, null);
            Assert.False(resMissing.Ok);
            Assert.Equal("FILE_NOT_FOUND", resMissing.ErrorCode);
            Assert.DoesNotContain("HKLM_RUN", resMissing.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("HKCU_RUN", resMissing.Message, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ServiceManager_RestartService_EnforcesCriticalGuardrailAndValidation()
    {
        var svc = new ServiceManager();

        var emptyRes = svc.RestartService("  ");
        Assert.False(emptyRes.Ok);
        Assert.Equal("INVALID_NAME", emptyRes.ErrorCode);

        foreach (string crit in new[] { "RpcSs", "WinDefend", "EventLog", "BFE" })
        {
            var critRes = svc.RestartService(crit);
            Assert.False(critRes.Ok);
            Assert.Equal("BLOCKED_CRITICAL_SERVICE", critRes.ErrorCode);
            Assert.DoesNotContain("NTSTATUS", critRes.Message, StringComparison.OrdinalIgnoreCase);
        }

        var missingRes = svc.RestartService("CoreSpec_NonExistent_Service_XYZ_9999", timeoutMs: 2000);
        Assert.False(missingRes.Ok);
        Assert.True(missingRes.ErrorCode is "SERVICE_NOT_FOUND" or "ELEVATION_REQUIRED",
            $"Unexpected ErrorCode={missingRes.ErrorCode} msg={missingRes.Message}");
    }

    [Fact]
    public void FlyoutHudForm_PausedBadgeLayoutZeroOverlap_And_4HzThrottling()
    {
        foreach (int dpi in new[] { 96, 120, 144, 168, 192 })
        {
            var mon = new Rectangle(0, 0, 1920, 1080);
            var work = new Rectangle(0, 0, 1920, 1020);
            var spec = FlyoutLayoutSpec.Compute(dpi, work, mon, new Point(1820, 1020));

            var badge = spec.HeaderHealthBadgeRect();
            var paused = spec.HeaderPausedBadgeRect();
            var pin = spec.HeaderPinButtonRect();
            var close = spec.HeaderCloseButtonRect();

            Assert.False(paused.IntersectsWith(badge));
            Assert.False(paused.IntersectsWith(pin));
            Assert.False(paused.IntersectsWith(close));
            foreach (bool elevated in new[] { false, true })
            {
                var elev = spec.HeaderElevationPillRect(elevated);
                Assert.False(paused.IntersectsWith(elev), $"Paused badge overlapped elevation({elevated}) at DPI={dpi}");
            }
        }

        var assets = new EmbeddedAssetStore();
        var pal = DesignTokenPaletteLoader.Load(assets, "telemetry", "dark", "standard");
        using var engine = new SystemTelemetryEngine();
        var frame = engine.SampleOnce(forceProcessScan: true);

        using var flyout = new FlyoutHudForm(pal, isElevated: false);
        Assert.False(flyout.IsPaused);
        flyout.SetPaused(true);
        Assert.True(flyout.IsPaused);

        var vScreen = SystemInformation.VirtualScreen;
        var offscreen = new Point(vScreen.Right + 400, vScreen.Top + 100);
        flyout.ShowAtOffscreenForVerification(offscreen);
        Application.DoEvents();

        using (var bmp = flyout.CaptureToBitmap())
        {
            Assert.True(bmp.Width > 0 && bmp.Height > 0);
        }

        int beforeCount = flyout.RepaintRequestCountForTest;
        for (int i = 0; i < 20; i++)
        {
            flyout.UpdateTelemetry(frame, Array.Empty<ProcessEntry>());
        }
        int afterBurst = flyout.RepaintRequestCountForTest - beforeCount;
        Assert.True(afterBurst <= 1, $"Expected <= 1 immediate repaint inside 250ms throttle window, got {afterBurst}");

        flyout.HideHud();
    }

    [Fact]
    public async Task MainConsoleHost_V13IpcContracts_HardwarePreSample_Select_PauseControl_Ledger_Settings_Work()
    {
        using var target = new IsolatedTargetHarness();
        using var fx = new TempHostFixture();

        fx.Engine.SampleOnce(forceProcessScan: true);
        await Task.Delay(250);
        fx.Engine.SampleOnce(forceProcessScan: true);

        // 1. ui.ready returns appVersion 2.0.1 and MinimizeToTrayOnClose=true
        var readyReply = await fx.InvokeAsync("ui.ready");
        Assert.True(readyReply.GetProperty("ok").GetBoolean());
        var readyData = readyReply.GetProperty("data");
        Assert.Equal("2.0.1", readyData.GetProperty("appVersion").GetString());
        Assert.Equal("NOT_INITIALIZED", (await fx.InvokeAsync("governance.getState")).GetProperty("errorCode").GetString());
        Assert.True(readyData.GetProperty("settings").GetProperty("minimizeToTrayOnClose").GetBoolean());

        // 2. settings.get & settings.set roundtrip MinimizeToTrayOnClose + spark column -> IncludeCpuHist (O-01)
        var getSettings1 = await fx.InvokeAsync("settings.get");
        Assert.True(getSettings1.GetProperty("data").GetProperty("minimizeToTrayOnClose").GetBoolean());

        var setSettings = await fx.InvokeAsync("settings.set", new
        {
            minimizeToTrayOnClose = false,
            tablePrefsVersion = 2,
            tablePrefs = new
            {
                process = new
                {
                    sortBy = "cpu",
                    sortDesc = true,
                    widthsCustomized = false,
                    columns = new[]
                    {
                        new { id = "name", visible = true, widthPx = 220, order = 0 },
                        new { id = "spark", visible = true, widthPx = 72, order = 1 }
                    }
                }
            }
        });
        Assert.True(setSettings.GetProperty("ok").GetBoolean());
        Assert.False(setSettings.GetProperty("data").GetProperty("minimizeToTrayOnClose").GetBoolean());
        Assert.False(fx.SettingsStore.Load().MinimizeToTrayOnClose);

        // 3. view.setActive -> hardware primes sensors; leaving -> clears GPU
        var hwReply = await fx.InvokeAsync("view.setActive", new { view = "hardware" });
        Assert.True(hwReply.GetProperty("ok").GetBoolean());
        Assert.Equal("hardware", fx.Host.ActiveView);

        var ovReply = await fx.InvokeAsync("view.setActive", new { view = "overview" });
        Assert.True(ovReply.GetProperty("ok").GetBoolean());
        Assert.Equal("overview", fx.Host.ActiveView);
        Assert.False(ovReply.GetProperty("data").GetProperty("gpu").GetProperty("enabled").GetBoolean());
        Assert.Equal("unavailable", ovReply.GetProperty("data").GetProperty("cpu").GetProperty("tempSource").GetString());

        var histQuery = await fx.InvokeAsync("process.setQuery", new { search = "CoreSpec.TestTarget", includeCpuHist = true, resetStabilizer = true });
        Assert.True(histQuery.GetProperty("ok").GetBoolean());
        var histMatch = histQuery.GetProperty("data").GetProperty("processes").EnumerateArray()
            .FirstOrDefault(p => p.GetProperty("pid").GetUInt32() == target.RootPid);
        Assert.Equal(JsonValueKind.Object, histMatch.ValueKind);
        Assert.True(histMatch.GetProperty("cpuHist").GetArrayLength() >= 1);

        // 4. process.select preserves SelectedProcess even when excluded by search filter (F-01), and pid:null clears it
        await fx.InvokeAsync("view.state", new { search = "__NO_SUCH_PROCESS_XYZ_V13__", resetStabilizer = true });
        var selReply = await fx.InvokeAsync("process.select", new
        {
            pid = target.RootPid,
            createTime = target.RootCreateTime.ToString(CultureInfo.InvariantCulture),
            drawerTab = "affinity"
        });
        Assert.True(selReply.GetProperty("ok").GetBoolean());
        var selSnap = selReply.GetProperty("data");
        Assert.Empty(selSnap.GetProperty("processes").EnumerateArray());
        var selProc = selSnap.GetProperty("selectedProcess");
        Assert.Equal(JsonValueKind.Object, selProc.ValueKind);
        Assert.Equal(target.RootPid, selProc.GetProperty("pid").GetUInt32());
        Assert.Equal(target.RootCreateTime.ToString(CultureInfo.InvariantCulture), selProc.GetProperty("createTime").GetString());

        // 5. telemetry.pause=true + control actions while paused -> RefreshProcessControlState + forced snapshot + ledger (D-02 / G-04)
        var pauseReply = await fx.InvokeAsync("telemetry.pause", new { paused = true });
        Assert.True(pauseReply.GetProperty("ok").GetBoolean());
        Assert.True(fx.Engine.IsPaused);
        Assert.Contains(true, fx.PauseCallbacks);

        int teleCountBeforeCtrl = fx.GetEventsByType("telemetry").Count;
        string targetCtStr = target.RootCreateTime.ToString(CultureInfo.InvariantCulture);

        var suspReply = await fx.InvokeAsync("process.suspend", new { pid = target.RootPid, createTime = targetCtStr, name = "CoreSpec.TestTarget.exe" });
        Assert.True(suspReply.GetProperty("ok").GetBoolean());

        await Task.Delay(180);
        Assert.True(fx.GetEventsByType("telemetry").Count > teleCountBeforeCtrl,
            "Paused state should still receive forced telemetry refresh after process control");

        // Verify SelectedProcess in forced snapshot reflects IsSuspended == true immediately while paused
        var latestTele = fx.GetEventsByType("telemetry")[^1].GetProperty("data");
        Assert.True(latestTele.GetProperty("selectedProcess").GetProperty("isSuspended").GetBoolean());

        // Verify process.suspendedLedger returns alive entry with string createTime & UTC/ISO timestamps
        var ledgerReply = await fx.InvokeAsync("process.suspendedLedger");
        Assert.True(ledgerReply.GetProperty("ok").GetBoolean());
        var ledgerItems = ledgerReply.GetProperty("items");
        Assert.Equal(JsonValueKind.Array, ledgerItems.ValueKind);
        Assert.Single(ledgerItems.EnumerateArray());
        var firstItem = ledgerItems[0];
        Assert.Equal(target.RootPid, firstItem.GetProperty("pid").GetUInt32());
        Assert.Equal(targetCtStr, firstItem.GetProperty("createTime").GetString());
        Assert.True(firstItem.GetProperty("alive").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(firstItem.GetProperty("suspendedAtUtc").GetString()));
        Assert.Equal(1, ledgerReply.GetProperty("data").GetArrayLength());

        // Resume & verify state flips back while paused
        var resReply = await fx.InvokeAsync("process.resume", new { pid = target.RootPid, createTime = targetCtStr, name = "CoreSpec.TestTarget.exe" });
        Assert.True(resReply.GetProperty("ok").GetBoolean());
        var afterResumeQuery = await fx.InvokeAsync("process.setQuery", new { search = "__NO_SUCH_PROCESS_XYZ_V13__" });
        Assert.False(afterResumeQuery.GetProperty("data").GetProperty("selectedProcess").GetProperty("isSuspended").GetBoolean());

        // SetAffinity / SetPriority / SetEcoMode while paused -> SelectedProcess updates immediately
        // Run SetAffinity before EcoMode so host E-core schedulers reacting to IDLE/EcoQoS cannot race with mask="1".
        var affReply = await fx.InvokeAsync("process.setAffinity", new { pid = target.RootPid, createTime = targetCtStr, mask = "1", name = "CoreSpec.TestTarget.exe" });
        Assert.True(affReply.GetProperty("ok").GetBoolean());
        Assert.Equal("1", affReply.GetProperty("data").GetProperty("affinityMask").GetString());
        var afterAffQuery = await fx.InvokeAsync("process.setQuery", new { search = "__NO_SUCH_PROCESS_XYZ_V13__" });
        Assert.Equal("1", afterAffQuery.GetProperty("data").GetProperty("selectedProcess").GetProperty("affinityMask").GetString());

        var priReply = await fx.InvokeAsync("process.setPriority", new { pid = target.RootPid, createTime = targetCtStr, level = "below_normal", name = "CoreSpec.TestTarget.exe" });
        Assert.True(priReply.GetProperty("ok").GetBoolean());
        var afterPriQuery = await fx.InvokeAsync("process.setQuery", new { search = "__NO_SUCH_PROCESS_XYZ_V13__" });
        Assert.Equal(6, afterPriQuery.GetProperty("data").GetProperty("selectedProcess").GetProperty("basePriority").GetInt32());

        var ecoReply = await fx.InvokeAsync("process.setEcoMode", new { pid = target.RootPid, createTime = targetCtStr, enable = true, name = "CoreSpec.TestTarget.exe" });
        Assert.True(ecoReply.GetProperty("ok").GetBoolean());
        var afterEcoQuery = await fx.InvokeAsync("process.setQuery", new { search = "__NO_SUCH_PROCESS_XYZ_V13__" });
        Assert.True(afterEcoQuery.GetProperty("data").GetProperty("selectedProcess").GetProperty("isEcoMode").GetBoolean());

        var ecoOffReply = await fx.InvokeAsync("process.setEcoMode", new { pid = target.RootPid, createTime = targetCtStr, enable = false, name = "CoreSpec.TestTarget.exe" });
        Assert.True(ecoOffReply.GetProperty("ok").GetBoolean());
        var afterEcoOffQuery = await fx.InvokeAsync("process.setQuery", new { search = "__NO_SUCH_PROCESS_XYZ_V13__" });
        Assert.False(afterEcoOffQuery.GetProperty("data").GetProperty("selectedProcess").GetProperty("isEcoMode").GetBoolean());

        // Clear selection with pid:null
        var clearSelReply = await fx.InvokeAsync("process.select", new { pid = (uint?)null });
        Assert.True(clearSelReply.GetProperty("ok").GetBoolean());
        var afterClearQuery = await fx.InvokeAsync("query.update", new { search = "" });
        Assert.Equal(JsonValueKind.Null, afterClearQuery.GetProperty("data").GetProperty("selectedProcess").ValueKind);

        // 6. BuildCurrentHandoffSnapshot preserves full state (F-02)
        await fx.InvokeAsync("process.select", new
        {
            pid = target.RootPid,
            createTime = targetCtStr,
            drawerTab = "files"
        });
        await fx.InvokeAsync("view.state", new
        {
            activeView = "network",
            sortBy = "mem",
            sortDesc = false,
            search = "testTarget",
            category = "app",
            netDomain = "WAN",
            netSearch = ":443",
            serviceSearch = "bits"
        });
        var handoff = fx.Host.BuildCurrentHandoffSnapshot();
        Assert.Equal("network", handoff.ActiveView);
        Assert.Equal("mem", handoff.SortBy);
        Assert.False(handoff.SortDesc);
        Assert.Equal("testTarget", handoff.Search);
        Assert.Equal("app", handoff.Category);
        Assert.Equal("WAN", handoff.NetDomain);
        Assert.Equal(":443", handoff.NetSearch);
        Assert.Equal("bits", handoff.ServiceSearch);
        Assert.Equal(target.RootPid, handoff.SelectedPid);
        Assert.Equal(target.RootCreateTime, handoff.SelectedCreateTime);
        Assert.Equal("files", handoff.DrawerTab);
        Assert.True(handoff.WasPaused);

        // 7. service.restart, startup.openLocation, app.openLogDir
        var svcRestartReply = await fx.InvokeAsync("service.restart", new { name = "RpcSs" });
        Assert.False(svcRestartReply.GetProperty("ok").GetBoolean());
        Assert.Equal("BLOCKED_CRITICAL_SERVICE", svcRestartReply.GetProperty("errorCode").GetString());

        string? hookCmd = null;
        fx.Host.StartupOpenLocationHookForTest = (cmd, scope, name) =>
        {
            hookCmd = cmd;
            return ControlActionResult.Success("hooked", new { cmd, scope, name });
        };
        var startupLocReply = await fx.InvokeAsync("startup.openLocation", new { name = "Demo", command = "\"C:\\App\\demo.exe\" --flag" });
        Assert.True(startupLocReply.GetProperty("ok").GetBoolean());
        Assert.Equal("\"C:\\App\\demo.exe\" --flag", hookCmd);

        var startupLocByLocationField = await fx.InvokeAsync("startup.openLocation", new { name = "Demo2", location = "C:\\Tools\\demo2.exe --silent" });
        Assert.True(startupLocByLocationField.GetProperty("ok").GetBoolean());
        Assert.Equal("C:\\Tools\\demo2.exe --silent", hookCmd);

        // Terminate while paused removes target from SelectedProcess
        await fx.InvokeAsync("process.select", new { pid = target.RootPid, createTime = targetCtStr });
        var termReply = await fx.InvokeAsync("process.terminate", new { pid = target.RootPid, createTime = targetCtStr, name = "CoreSpec.TestTarget.exe" });
        Assert.True(termReply.GetProperty("ok").GetBoolean());
        await Task.Delay(120);
        var afterTermQuery = await fx.InvokeAsync("query.update", new { search = "" });
        Assert.Equal(JsonValueKind.Null, afterTermQuery.GetProperty("data").GetProperty("selectedProcess").ValueKind);

        string? openedLogsDir = null;
        fx.Host.OpenLogDirLauncherForTest = dir =>
        {
            openedLogsDir = dir;
            return ControlActionResult.Success("mock logs", new { path = dir });
        };
        var logDirReply = await fx.InvokeAsync("app.openLogDir");
        Assert.True(logDirReply.GetProperty("ok").GetBoolean());
        Assert.Equal(CoreSpecPaths.LogsDir, openedLogsDir);

        // 8. Broadcast notifications: settings.externalChanged & autostart.changed (T-02)
        var settingsNow = fx.SettingsStore.Load();
        fx.Host.NotifyExternalSettingsChanged(settingsNow, true);
        var extEv = fx.GetEventsByType("settings.externalChanged").Last();
        Assert.True(extEv.GetProperty("isPaused").GetBoolean());
        Assert.True(extEv.GetProperty("paused").GetBoolean());
        Assert.False(extEv.GetProperty("settings").GetProperty("minimizeToTrayOnClose").GetBoolean());

        var autoDto = new AutoStartStatusDto("standard", true, true, true, "", false, "C:\\CoreSpec.exe", false, false, true);
        fx.Host.NotifyAutoStartChanged(autoDto);
        var autoEv = fx.GetEventsByType("autostart.changed").Last();
        Assert.True(autoEv.GetProperty("enabled").GetBoolean());
        Assert.Equal("standard", autoEv.GetProperty("mode").GetString());
        Assert.Equal("standard", autoEv.GetProperty("autoStart").GetProperty("mode").GetString());
        Assert.True(autoEv.GetProperty("autoStartStatus").GetProperty("enabled").GetBoolean());
    }

    private sealed class InlineSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    [Fact]
    public async Task MainConsoleHost_SettingsSaveNonVisualField_AlwaysNotifiesHost_And_PushPauseDoesNotEmitExternalSettings()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecSettingsSyncTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
        var settingsStore = new SettingsStore(Path.Combine(tmpDir, "settings.json"));
        var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
        using var engine = new SystemTelemetryEngine();
        var procCtrl = new ProcessController(ledger, logger);
        var notified = new List<AppSettings>();
        var outbound = new List<string>();
        var msgLock = new object();

        var prevCtx = SynchronizationContext.Current;
        MainConsoleHost host;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new InlineSyncContext());
            host = new MainConsoleHost(
                engine,
                procCtrl,
                new StartupManager(),
                new ServiceManager(),
                new AutoStartManager("CoreSpec_UnitTest_V13_Sync"),
                settingsStore,
                new EmbeddedAssetStore(),
                logger,
                s => { lock (msgLock) notified.Add(s); },
                () => { });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }

        host.OutboundMessageObserverForTest = json => { lock (msgLock) outbound.Add(json); };

        try
        {
            // Non-visual, non-sampling field change (overviewHeaderMode) must STILL invoke onSettingsChanged
            using var doc = JsonDocument.Parse("{\"overviewHeaderMode\":\"compact\"}");
            await host.DispatchCommandForTestAsync("req_settings_1", "settings.set", doc.RootElement);

            lock (msgLock)
            {
                Assert.NotEmpty(notified);
                Assert.Equal("compact", notified[^1].OverviewHeaderMode);
                outbound.Clear();
            }

            // Pure pause toggle push emits telemetry.paused ONLY and NEVER settings.externalChanged
            host.PushPauseState(true);
            lock (msgLock)
            {
                Assert.Single(outbound);
                using var evDoc = JsonDocument.Parse(outbound[0]);
                Assert.Equal("telemetry.paused", evDoc.RootElement.GetProperty("type").GetString());
                Assert.True(evDoc.RootElement.GetProperty("isPaused").GetBoolean());
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void HardwareView_SubTabs_Persistence_And_9ColDiskBudget_MeetContract()
    {
        Assert.True(ElevatedHandoffArgs.IsAllowedView("governance"));
        var workspace = SettingsStore.NormalizeWorkspaceState(new WorkspaceState { ActiveView = "governance", GovernanceSubTab = "RULES" });
        Assert.Equal("governance", workspace.ActiveView);
        Assert.Equal("rules", workspace.GovernanceSubTab);
        Assert.Equal("overview", SettingsStore.NormalizeGovernanceSubTab("invalid"));
        // 1. SettingsStore normalization for WorkspaceState.HardwareSubTab
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecHwTabNorm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var store = new SettingsStore(Path.Combine(tmpDir, "settings.json"));
            var updated = store.Update(s => s.Workspace.HardwareSubTab = "GPU");
            Assert.Equal("gpu", updated.Workspace.HardwareSubTab);

            var invalid = store.Update(s => s.Workspace.HardwareSubTab = "invalid_tab");
            Assert.Equal("all", invalid.Workspace.HardwareSubTab);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }

        // 2. ElevatedHandoffSnapshot carries HardwareSubTab through NormalizeSnapshot & ToUiHandoffContextDto
        var snap = HandoffStateStore.NormalizeSnapshot(
            new ElevatedHandoffSnapshot(ActiveView: "hardware", HardwareSubTab: "disk", GovernanceSubTab: "logs"),
            1700000000000L);
        Assert.Equal("disk", snap.HardwareSubTab);
        string dtoJson = JsonSerializer.Serialize(snap.ToUiHandoffContextDto());
        using var dtoDoc = JsonDocument.Parse(dtoJson);
        Assert.Equal("logs", dtoDoc.RootElement.GetProperty("governanceSubTab").GetString());
        Assert.Equal("disk", dtoDoc.RootElement.GetProperty("hardwareSubTab").GetString());

        // 3. UI DOM contract: subnav tabs, activePct column, <=710px 9-col disk budget, GPU meter bars
        string repoRoot = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repoRoot, "ui", "index.html")))
        {
            string? parent = Path.GetDirectoryName(repoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(parent)) break;
            repoRoot = parent;
        }
        string html = File.ReadAllText(Path.Combine(repoRoot, "ui", "index.html"));
        string appJs = File.ReadAllText(Path.Combine(repoRoot, "ui", "app.js"));
        Assert.Contains("id=\"hwSubTabSeg\"", html);
        Assert.Contains("id=\"hwCpuCoreMatrix\"", html);
        Assert.Contains("id=\"hwDiskOverviewTable\"", html);
        Assert.Contains("id=\"btnToggleNetAdapters\"", html);
        Assert.Contains("data-hw-tab=\"disk\"", html);
        Assert.Contains("data-col-id=\"activePct\"", html);
        Assert.Contains("id=\"hwMemStackedBar\"", html);
        Assert.Contains("#hwSubTabSeg", appJs);
        Assert.Contains("renderHardwareCpuMatrix", appJs);
        Assert.Contains("renderHardwareDiskQuickList", appJs);
        Assert.Contains("id: 'activePct'", appJs);
        Assert.Contains("hardwareSubTab", appJs);
        Assert.Contains("state.govSubTab === 'overview') govRead('governance.getState')", appJs);
    }

    [Fact]
    public async Task PausedTelemetry_SuspendedLedger_UsesLiveNtSnapshotWithoutPurging()
    {
        using var target = new IsolatedTargetHarness();
        using var fx = new TempHostFixture();

        // Prime cached frame while target is NOT suspended, then pause telemetry
        fx.Engine.SampleOnce(forceProcessScan: true);
        var pauseReply = await fx.InvokeAsync("telemetry.pause", new { paused = true });
        Assert.True(pauseReply.GetProperty("ok").GetBoolean());
        Assert.True(fx.Engine.IsPaused);

        // Simulate background governance / Watchdog suspending the target while UI telemetry stays paused
        // (cached raw frame still reports IsSuspended == false)
        var suspendRes = fx.ProcessCtrl.SuspendProcess(
            target.RootPid,
            target.RootCreateTime,
            "CoreSpec.TestTarget.exe",
            failClosed: true,
            requireSameUserMediumIl: false);
        Assert.True(suspendRes.Ok, suspendRes.Message);

        // Querying suspendedLedger while paused must NOT purge the entry based on stale paused frame
        var ledgerReply = await fx.InvokeAsync("process.suspendedLedger");
        Assert.True(ledgerReply.GetProperty("ok").GetBoolean());
        var items = ledgerReply.GetProperty("items");
        Assert.Single(items.EnumerateArray());
        Assert.Equal(target.RootPid, items[0].GetProperty("pid").GetUInt32());

        // Resume sampling WITHOUT running a new process scan yet (reproduces pause->resume pre-first-frame window):
        // stale cached frame still has ProcessScanStartTicks <= _lastRecordTimestampTicks, so ledger MUST NOT be purged!
        var unpauseReply = await fx.InvokeAsync("telemetry.pause", new { paused = false });
        Assert.True(unpauseReply.GetProperty("ok").GetBoolean());
        Assert.False(fx.Engine.IsPaused);

        var postResumeLedgerReply = await fx.InvokeAsync("process.suspendedLedger");
        Assert.True(postResumeLedgerReply.GetProperty("ok").GetBoolean());
        var postItems = postResumeLedgerReply.GetProperty("items");
        Assert.Single(postItems.EnumerateArray());
        Assert.Equal(target.RootPid, postItems[0].GetProperty("pid").GetUInt32());

        // Safe auto-exit resume path with strict cross-IL guardrails:
        // - under Medium IL: resumes same-user Medium-IL target and clears ledger
        // - under High IL: blocks High-IL target across the cross-IL trust boundary (B-02)
        var strictResume = fx.ProcessCtrl.ResumeAllFromLedger(failClosed: true, requireSameUserMediumIl: true);
        if (TokenPrivilegeHelper.IsCurrentProcessElevated())
        {
            Assert.False(strictResume.Ok);
            Assert.Equal("PARTIAL_RESUME", strictResume.ErrorCode);
            var manualResume = fx.ProcessCtrl.ResumeAllFromLedger();
            Assert.True(manualResume.Ok, manualResume.Message);
        }
        else
        {
            Assert.True(strictResume.Ok, strictResume.Message);
        }
        Assert.Empty(fx.ProcessCtrl.GetAliveSuspendedLedger(null));
    }

    [Fact]
    public void TrayStartup_InstallsRealWinFormsStaSyncContext_EvenAfterToolStripItemPollution_AndDeliversLiveUiData()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecTrayStaReg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        Exception? capturedEx = null;
        int mainTid = -1, postTid = -1, procRows = 0;
        string? uiSyncType = null;
        string? postApt = null;
        bool uiReady = false;
        string? logDump = null;

        var sta = new Thread(() =>
        {
            try
            {
                // Deliberately reproduce the .NET 6 WinForms pitfall where a ToolStripMenuItem
                // created before any Control installs base System.Threading.SynchronizationContext.
                SynchronizationContext.SetSynchronizationContext(null);
                using var poison = new ToolStripMenuItem("pre-control-poison");
                Assert.Equal(typeof(SynchronizationContext), SynchronizationContext.Current?.GetType());

                var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
                var settingsStore = new SettingsStore(Path.Combine(tmpDir, "settings.json"));
                settingsStore.Save(new AppSettings
                {
                    Palette = "telemetry",
                    Theme = "dark",
                    HardwareGpuAccel = false,
                    L2IdleDisposeSec = 0
                });
                var assets = new EmbeddedAssetStore();
                var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
                var autoStart = new AutoStartManager("CoreSpec_StaReg_Unused");
                var startupMgr = new StartupManager();
                var serviceMgr = new ServiceManager();
                using var engine = new SystemTelemetryEngine();
                var processCtrl = new ProcessController(ledger, logger);
                var gov = Program.IsolatedGovernance(engine, processCtrl, tmpDir);
                using var govEngine = gov.Engine;
                engine.Start();

                using var si = new SingleInstanceManager(logger);
                mainTid = Environment.CurrentManagedThreadId;
                using var ctx = new TrayApplicationContext(
                    engine, processCtrl, startupMgr, serviceMgr, autoStart,
                    settingsStore, assets, logger, si,
                    startMinimized: true,
                    governanceEngine: govEngine);

                var uiSyncField = typeof(TrayApplicationContext).GetField("_uiSync",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                var uiSync = (SynchronizationContext)uiSyncField!.GetValue(ctx)!;
                uiSyncType = uiSync.GetType().Name;

                var vScreen = SystemInformation.VirtualScreen;
                var offscreen = new Point(vScreen.Right + 400, vScreen.Top + 100);

                uiSync.Post(async _ =>
                {
                    try
                    {
                        postTid = Environment.CurrentManagedThreadId;
                        postApt = Thread.CurrentThread.GetApartmentState().ToString();

                        var host = new MainConsoleHost(
                            engine, processCtrl, startupMgr, serviceMgr, autoStart,
                            settingsStore, assets, logger,
                            onSettingsChanged: _ => { },
                            onRequestExit: () => { },
                            governanceEngine: govEngine) { Governance = gov };
                        host.ConfigureOffscreenVerification(offscreen, Path.Combine(tmpDir, "wv-udf"));

                        await host.ShowOrActivateAsync();
                        uiReady = await host.WaitUiReadyAsync(15000);
                        var frame = engine.SampleOnce(forceProcessScan: true);
                        host.PushLiveFrame(frame);
                        await Task.Delay(600);
                        string rowsJson = await host.EvaluateScriptAsync("String(document.querySelectorAll('#procTableBody tr[data-key]').length)");
                        int.TryParse(rowsJson.Trim('"'), out procRows);
                        await host.DisposeWebViewAsync();
                    }
                    catch (Exception ex)
                    {
                        capturedEx = ex;
                    }
                    finally
                    {
                        ctx.ExitThread();
                    }
                }, null);

                Application.Run(ctx);

                string logFile = Path.Combine(tmpDir, "logs", "corespec.log");
                if (File.Exists(logFile)) logDump = File.ReadAllText(logFile);
            }
            catch (Exception ex)
            {
                capturedEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        Assert.True(sta.Join(30000), "STA startup regression thread timed out");

        try { Directory.Delete(tmpDir, true); } catch { }

        Assert.Null(capturedEx);
        Assert.Equal(nameof(WindowsFormsSynchronizationContext), uiSyncType);
        Assert.Equal(mainTid, postTid);
        Assert.Equal("STA", postApt);
        Assert.True(uiReady, $"ui.ready did not complete. log={logDump}");
        Assert.True(procRows > 0, $"Process table stayed empty after live frame push (procRows={procRows}). log={logDump}");
        Assert.DoesNotContain("RPC_E_CHANGED_MODE", logDump ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0x80010106", logDump ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HostV2Contracts_PartialSaveConfig_WatchdogIdentity_PickExecutable_And_ZeroGpuFailClosed()
    {
        using var fx = new TempHostFixture(governance: true);
        // 1. governance.saveConfig rejects empty {} / { config: {} } and merges partial payloads atomically
        var emptyReply = await fx.InvokeAsync("governance.saveConfig", new { });
        Assert.False(emptyReply.GetProperty("ok").GetBoolean());
        var emptyNested = await fx.InvokeAsync("governance.saveConfig", new { config = new { } });
        Assert.False(emptyNested.GetProperty("ok").GetBoolean());

        var setPb = await fx.InvokeAsync("governance.saveConfig", new { proBalance = new { enabled = true, excludeForeground = false } });
        Assert.True(setPb.GetProperty("ok").GetBoolean());
        var setMaster = await fx.InvokeAsync("governance.saveConfig", new { masterEnabled = true });
        Assert.True(setMaster.GetProperty("ok").GetBoolean());
        var cfgEl = setMaster.GetProperty("data").GetProperty("config");
        Assert.True(cfgEl.GetProperty("masterEnabled").GetBoolean());
        Assert.True(cfgEl.GetProperty("proBalance").GetProperty("enabled").GetBoolean());
        Assert.False(cfgEl.GetProperty("proBalance").GetProperty("excludeForeground").GetBoolean());

        // 2. governance.restoreProBalanceNow with owner=Watchdog requires full (pid, createTime)
        var badWd = await fx.InvokeAsync("governance.restoreProBalanceNow", new { owner = "Watchdog", pid = 101 });
        Assert.False(badWd.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_IDENTITY", badWd.GetProperty("errorCode").GetString());

        // 3. dialog.pickExecutable via PickExecutableHookForTest: valid exe, cancel, BUSY guard, offscreen cancel
        string validExe = Path.Combine(AppContext.BaseDirectory, "CoreSpec.TestTarget.exe");
        fx.Host.PickExecutableHookForTest = () => validExe;
        var picked = await fx.InvokeAsync("dialog.pickExecutable", new { });
        Assert.True(picked.GetProperty("ok").GetBoolean());
        Assert.False(picked.GetProperty("data").GetProperty("canceled").GetBoolean());
        Assert.Equal(Path.GetFullPath(validExe), picked.GetProperty("data").GetProperty("path").GetString());

        fx.Host.PickExecutableHookForTest = () => null;
        var canceled = await fx.InvokeAsync("dialog.pickExecutable", new { });
        Assert.True(canceled.GetProperty("data").GetProperty("canceled").GetBoolean());

        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        fx.Host.PickExecutableHookForTest = () => { entered.Set(); gate.Wait(2000); return null; };
        var firstTask = Task.Run(() => fx.InvokeAsync("dialog.pickExecutable", new { }));
        Assert.True(entered.Wait(2000));
        var busyReply = await fx.InvokeAsync("dialog.pickExecutable", new { });
        gate.Set();
        await firstTask;
        Assert.False(busyReply.GetProperty("ok").GetBoolean());
        Assert.Equal("DIALOG_BUSY", busyReply.GetProperty("errorCode").GetString());

        // 4. 4-state Fail-Closed 0-GPU switch token & no-webview guard
        Assert.True(Program.HasExactSwitchToken("msedgewebview2.exe --disable-gpu --disable-gpu-compositing", "--disable-gpu"));
        Assert.False(Program.HasExactSwitchToken("msedgewebview2.exe --disable-gpu-compositing", "--disable-gpu"));
        var noWv = Program.AuditWebView2ZeroGpu(requireWebView: true);
        Assert.False(noWv.Ok);
        Assert.Equal("no_webview", noWv.Mode);
    }
}
