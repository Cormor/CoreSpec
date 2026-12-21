// End-to-end Playwright suite for CoreSpec Governance Evolution (spec-v1.1)
// Covers: path_glob 6-case truth table, real-time observation push + dual-monotonic anti-stale guard,
// out-of-editor expandable instances (Rule/Limiter/Watchdog/PerfMode), 6-state badges + XSS-safe <mark>,
// multi-dim filter + filter sort-lock, 6-mode editor + no wildcard hijack + regex slash helper + testPattern
// + offline sandbox + dryRun (zero hasEdits side effect), Esc/switch C29 draft guard, bidirectional jump
// (with PID-reuse guard & insertBeforeRuleId), A/B fault-tolerant load + backups rollback, viewports & themes.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    page.setDefaultTimeout(6000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack || e.message));

    await loadUI(page, true, true, false);

    // 1. Frozen path_glob 6-case truth table + catch-all check
    const truth = await page.evaluate(() => {
      const OBS = window.CoreSpecGovObservation;
      const cases = [
        ['SteamLibrary\\steamapps\\common', 'E:/SteamLibrary/steamapps/common/Game/g.exe', true],
        ['*.exe', 'D:/Games/app.exe.bak', false],
        ['Games/*/app.exe', 'D:/Steam/Games/V1/app.exe', true],
        ['Games/*/app.exe', 'D:/Steam/Games/V1/app.exe/sub.exe', false],
        ['D:\\Games\\*', 'E:/Games/app.exe', false],
        ['*', 'C:/Tools/a.exe', true]
      ];
      return {
        results: cases.map(([pat, path, expected]) => {
          const r = OBS.matchPathGlob(pat, path);
          return { pat, path, expected, matched: r.matched, span: r.matchSpan };
        }),
        catchAllStar: OBS.isCatchAllRule({ matchMode: 'path_glob', pattern: '*' }),
        catchAllRegex: OBS.isCatchAllRule({ matchMode: 'regex', pattern: '^.*$' }),
        catchAllInlineFlagRegex: OBS.isCatchAllRule({ matchMode: 'regex', pattern: '(?-i)^.*$' }),
        nonCatchAll: OBS.isCatchAllRule({ matchMode: 'path_glob', pattern: 'Games/*/app.exe' }),
        // R02-A: path_glob rejects double quotes
        globWithQuote: OBS.staticValidatePattern('path_glob', 'Games/"bad"/app.exe').valid,
        // R02-B: UNC prefix normalization matches backend GovernanceRuleMatcher
        uncNormalized: OBS.normalizePathForMatch('\\\\?\\UNC\\server\\share\\app.exe'),
        // R01-A: .NET-specific regex constructs not rejected by V8 RegExp preflight
        dotnetInlineN: OBS.staticValidatePattern('regex', '(?n)/games/[^/]+\\.exe$').valid,
        dotnetAtomic: OBS.staticValidatePattern('regex', '(?>/games/)app\\.exe$').valid,
        // R02-C: getRuleObservation is case-insensitive
        caseInsensitiveObs: (() => {
          const st = OBS.createStore();
          st.accept({ configRevision: 1, sampleSeq: 1, live: true, byRule: { 'AbCd-1234': { ruleId: 'AbCd-1234', totalMatchedCount: 7 } } });
          return st.getRuleObservation('abcd-1234')?.totalMatchedCount === 7;
        })()
      };
    });
    for (const c of truth.results) {
      assert.equal(c.matched, c.expected, `path_glob mismatch for "${c.pat}" vs "${c.path}"`);
    }
    assert.deepEqual(truth.results[0].span, [3, 29], 'substring matchSpan exact offset/length');
    assert.equal(truth.catchAllStar, true);
    assert.equal(truth.catchAllRegex, true);
    assert.equal(truth.catchAllInlineFlagRegex, true);
    assert.equal(truth.nonCatchAll, false);
    assert.equal(truth.globWithQuote, false, 'R02-A: path_glob must reject double quotes');
    assert.equal(truth.uncNormalized, '/server/share/app.exe', 'R02-B: \\\\?\\UNC\\ must normalize to /server/share/...');
    assert.equal(truth.dotnetInlineN, true, 'R01-A: (?n) must not be rejected by V8 RegExp');
    assert.equal(truth.dotnetAtomic, true, 'R01-A: atomic group (?>...) must not be rejected by V8 RegExp');
    assert.equal(truth.caseInsensitiveObs, true, 'R02-C: getRuleObservation must be case-insensitive');

    // 2. Seed rich governance state + real-time observation snapshot (including XSS-payload path & 6 statuses)
    const ctLive = '133456789012345679';
    const ctReused = '133456789012345680';
    const ctExited = '133456789012345601';

    await page.evaluate(({ ctLive, ctReused, ctExited }) => {
      window.__xss = 0;
      const procs = [
        { ...sample.processes[0], key: `200:${ctLive}`, pid: 200, createTime: ctLive, name: 'AppGame.exe', exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', isCritical: false, isSelfOrOwned: false, riskLevel: 'L0' },
        { ...sample.processes[0], key: `201:${ctReused}`, pid: 201, createTime: ctReused, name: 'NewProcOnOldPid.exe', exePath: 'D:\\Other\\NewProcOnOldPid.exe', isCritical: false, isSelfOrOwned: false, riskLevel: 'L0' },
        { ...sample.processes[0], key: `202:${ctLive}`, pid: 202, createTime: ctLive, name: 'explorer.exe', exePath: 'C:\\Windows\\explorer.exe', isCritical: false, isSelfOrOwned: false, riskLevel: 'L1' }
      ];
      sample.processes = procs;
      pushFrame({ ...sample, processes: procs });

      const rules = [
        { id: 'r-glob', enabled: true, pattern: 'Games/*/AppGame.exe', matchMode: 'path_glob', cpuPriority: 'above_normal', performanceMode: true, note: '部分路径主力' },
        { id: 'r-regex', enabled: true, pattern: '/Steam/.+\\.exe$', matchMode: 'regex', cpuPriority: 'below_normal', note: 'Steam 正则' },
        { id: 'r-bad', enabled: false, pattern: '(a+)+', matchMode: 'regex', isQuarantined: true, invalidReason: '检测到高回溯嵌套量词，已隔离停用' }
      ];
      const limiters = [
        { id: 'l-1', enabled: true, pattern: 'Games/*/AppGame.exe', matchMode: 'path_glob', cpuThresholdPct: 60, triggerSeconds: 5, restrictSeconds: 15, targetMode: 'ecore', reduceCoresBy: 1, cooldownSeconds: 30 }
      ];
      const watchdogs = [
        { id: 'w-1', enabled: true, pattern: 'AppGame.exe', matchMode: 'name', metric: 'io_mb_sec', threshold: 200, durationSeconds: 5, action: 'lower_io', targetIoPriority: 1, cooldownSeconds: 60, maxTriggersPerHour: 10 }
      ];
      const actionLog = [
        { id: 'log-1', timestampMs: 1700000001000, timeLabel: '12:00:01', category: 'Rule', processName: 'AppGame.exe', pid: 200, action: 'priority', outcome: 'OK', detail: 'CPU 高于标准', ruleId: 'r-glob' },
        { id: 'log-2', timestampMs: 1700000002000, timeLabel: '12:00:02', category: 'Rule', processName: 'Old.exe', pid: 300, action: 'priority', outcome: 'OK', detail: '历史记录', ruleId: 'r-deleted-999' }
      ];
      const stateData = {
        config: {
          masterEnabled: true, recalibrateAffinity: false,
          proBalance: { enabled: true, excludeForeground: true, cpuTotalThresholdPct: 80, processCpuThresholdPct: 10, triggerHoldSec: 3, restoreTotalThresholdPct: 60, restoreHoldSec: 5, cooldownSec: 15, excludeServices: true, action: 'below_normal' },
          smartTrim: { enabled: false, excludeForeground: true, ramThresholdPct: 85, minWorkingSetMb: 512, cooldownMin: 10 },
          performanceMode: { enabled: true, targetPlanGuid: null },
          rules, cpuLimiterRules: limiters, watchdogRules: watchdogs
        },
        summary: { masterEnabled: true, activeRestrainedCount: 0, matchedInstanceCount: 2, appliedInstanceCount: 1, skippedInstanceCount: 1 },
        loadIssues: [{ ruleId: 'r-bad', kind: 'Rule', pattern: '(a+)+', matchMode: 'regex', reason: '检测到高回溯嵌套量词，已隔离停用' }],
        readOnlyReason: null,
        backupCount: 3,
        powerPlans: [],
        actionLog
      };
      window.__govState = stateData;
      fixture['governance.getState'] = { data: stateData };
      fixture['governance.getActionLog'] = { data: actionLog };
      fixture['process.ruleTargets'] = { data: procs };
      fixture['process.inspect'] = { data: { ...procs[0], readReason: 'ok', priorityName: '高于标准', ioPriority: 2, memoryPriority: 5, gpuPriority: 2, isCritical: false } };
      fixture['governance.upsertRule'] = { data: stateData };
      fixture['governance.listBackups'] = {
        data: [
          { id: 'governance.20261216-180000-001.save.json', createdUtcIso: '2026-12-16T18:00:00Z', reason: 'save', ruleCount: 3, limiterCount: 1, watchdogCount: 1, sizeBytes: 4096 }
        ]
      };
      fixture['governance.rollbackBackup'] = { data: { ...stateData, readOnlyReason: null, loadIssues: [] } };
      fixture['governance.testPattern'] = {
        data: {
          valid: true, error: null, warnings: [], normalizedPatternHint: null, elapsedMs: 1.2, timedOut: false,
          liveUnavailableReason: '', liveTotalMatched: 1,
          liveMatches: [{
            name: 'AppGame.exe', path: 'D:\\Steam\\Games\\V1\\AppGame.exe',
            normalizedPath: 'D:/Steam/Games/V1/AppGame.exe', count: 1,
            pids: [200], createTimes: [ctLive], matchSpan: [8, 17],
            status: 'actionable', reason: ''
          }],
          sampleResults: [
            { input: 'D:\\Steam\\Games\\V1\\AppGame.exe', normalized: 'D:/Steam/Games/V1/AppGame.exe', matched: true, matchSpan: [8, 17], timedOut: false, protectedReason: null },
            { input: 'D:\\Other\\Tool.exe', normalized: 'D:/Other/Tool.exe', matched: false, matchSpan: null, timedOut: false, protectedReason: null }
          ]
        }
      };
      fixture['governance.dryRun'] = {
        data: {
          valid: true, error: null, liveAvailable: true, unavailableReason: '',
          addedCount: 1, removedCount: 0, winnerChangeCount: 1,
          addedInstances: [{ pid: 200, createTime: ctLive, name: 'AppGame.exe', exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', status: 'applied' }],
          removedInstances: [],
          winnerChanges: [{ pid: 200, createTime: ctLive, name: 'AppGame.exe', exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', fromRuleId: 'r-regex', fromRank: 2, fromPattern: '/Steam/.+\\.exe$', toRuleId: '__dryrun__', toRank: 1, toPattern: 'Games/*/AppGame.exe' }],
          riskWarnings: ['演练提示：将接管 1 个原由第 2 条规则调度的实例']
        }
      };

      const obs1 = {
        configRevision: 1, sampleSeq: 10, timestampMs: Date.now(), live: true, reason: '', masterEnabled: true,
        summaryCounts: { matchedInstances: 3, appliedInstances: 1, skippedInstances: 1 },
        performanceTriggers: [{ pid: 200, createTime: ctLive, name: 'AppGame.exe', exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', ruleId: 'r-glob', ruleRank: 1 }],
        byRule: {
          'r-glob': {
            ruleId: 'r-glob', kind: 'Rule', rank: 1, enabled: true, quarantined: false, invalidReason: null, regexTimeoutTripped: false,
            totalMatchedCount: 3, effectiveCount: 1, skippedCount: 1, shadowedCount: 0, truncatedCount: 0,
            hollowShadowWarning: null, liveShadowedBy: [],
            instances: [
              {
                pid: 200, createTime: ctLive, name: 'AppGame.exe',
                exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', normalizedPath: 'D:/Steam/Games/V1/AppGame.exe',
                matchSpan: [8, 17], status: 'applied', statusLabel: '已生效', detail: 'CPU 高于标准',
                isProtected: false, scopeCode: null, deniedActions: [], winnerRuleId: 'r-glob', winnerRank: 1, winnerPattern: 'Games/*/AppGame.exe',
                passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: null, activeProgressBucket: null
              },
              {
                pid: 202, createTime: ctLive, name: 'explorer.exe',
                exePath: 'C:\\Windows\\explorer.exe', normalizedPath: 'C:/Windows/<img src=x onerror=window.__xss=1>/explorer.exe',
                matchSpan: [11, 20], status: 'skipped_scope', statusLabel: '范围跳过', detail: '桌面外壳受保护',
                isProtected: true, scopeCode: 'SCOPE_PROTECTED', deniedActions: [], winnerRuleId: null, winnerRank: null, winnerPattern: null,
                passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: null, activeProgressBucket: null
              },
              {
                pid: 201, createTime: ctExited, name: 'GhostProc.exe',
                exePath: 'D:\\Steam\\Games\\V1\\GhostProc.exe', normalizedPath: 'D:/Steam/Games/V1/GhostProc.exe',
                matchSpan: [8, 19], status: 'partial_denied', statusLabel: '部分生效', detail: '部分项拒绝',
                isProtected: false, scopeCode: null, deniedActions: ['gpu_priority'], winnerRuleId: 'r-glob', winnerRank: 1, winnerPattern: 'Games/*/AppGame.exe',
                passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: null, activeProgressBucket: null
              }
            ]
          },
          'r-regex': {
            ruleId: 'r-regex', kind: 'Rule', rank: 2, enabled: true, quarantined: false, invalidReason: null, regexTimeoutTripped: false,
            totalMatchedCount: 1, effectiveCount: 0, skippedCount: 0, shadowedCount: 1, truncatedCount: 0,
            hollowShadowWarning: null,
            liveShadowedBy: [{ ruleId: 'r-glob', rank: 1, pattern: 'Games/*/AppGame.exe', passThrough: false, hollow: false, count: 1 }],
            instances: [
              {
                pid: 200, createTime: ctLive, name: 'AppGame.exe',
                exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', normalizedPath: 'D:/Steam/Games/V1/AppGame.exe',
                matchSpan: [2, 27], status: 'shadowed', statusLabel: '被 #1 遮蔽', detail: '已被 #1 优先接管',
                isProtected: false, scopeCode: null, deniedActions: [], winnerRuleId: 'r-glob', winnerRank: 1, winnerPattern: 'Games/*/AppGame.exe',
                passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: null, activeProgressBucket: null
              }
            ]
          },
          'r-bad': {
            ruleId: 'r-bad', kind: 'Rule', rank: 3, enabled: false, quarantined: true, invalidReason: '检测到高回溯嵌套量词，已隔离停用', regexTimeoutTripped: false,
            totalMatchedCount: 0, effectiveCount: 0, skippedCount: 0, shadowedCount: 0, truncatedCount: 0,
            hollowShadowWarning: null, liveShadowedBy: [], instances: []
          },
          'l-1': {
            ruleId: 'l-1', kind: 'Limiter', rank: 1, enabled: true, quarantined: false, invalidReason: null, regexTimeoutTripped: false,
            totalMatchedCount: 1, effectiveCount: 1, skippedCount: 0, shadowedCount: 0, truncatedCount: 0,
            hollowShadowWarning: null, liveShadowedBy: [],
            instances: [{
              pid: 200, createTime: ctLive, name: 'AppGame.exe',
              exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', normalizedPath: 'D:/Steam/Games/V1/AppGame.exe',
              matchSpan: [8, 17], status: 'temp_or_retry', statusLabel: '限流监测', detail: '触发计时中',
              isProtected: false, scopeCode: null, deniedActions: [], winnerRuleId: null, winnerRank: null, winnerPattern: null,
              passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: 'CPU 62.4% · 持续 3/5s', activeProgressBucket: 3
            }]
          },
          'w-1': {
            ruleId: 'w-1', kind: 'Watchdog', rank: 1, enabled: true, quarantined: false, invalidReason: null, regexTimeoutTripped: false,
            totalMatchedCount: 1, effectiveCount: 1, skippedCount: 0, shadowedCount: 0, truncatedCount: 0,
            hollowShadowWarning: null, liveShadowedBy: [],
            instances: [{
              pid: 200, createTime: ctLive, name: 'AppGame.exe',
              exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', normalizedPath: 'D:/Steam/Games/V1/AppGame.exe',
              matchSpan: null, status: 'temp_or_retry', statusLabel: 'I/O 降档', detail: '自动恢复计时中',
              isProtected: false, scopeCode: null, deniedActions: [], winnerRuleId: null, winnerRank: null, winnerPattern: null,
              passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: 'I/O 降档 · 回落 2/5s', activeProgressBucket: 2
            }]
          }
        },
        byProcess: {
          [`200:${ctLive}`]: {
            key: `200:${ctLive}`, pid: 200, createTime: ctLive, effectiveSummary: 'CPU 高于标准', needsAdminHint: false,
            entries: [
              { ruleId: 'r-glob', kind: 'Rule', rank: 1, pattern: 'Games/*/AppGame.exe', label: 'CPU 高于标准 · Games/*/AppGame.exe', role: 'primary', status: 'applied', statusLabel: '已生效', detail: '主调度生效' },
              { ruleId: 'r-regex', kind: 'Rule', rank: 2, pattern: '/Steam/.+\\.exe$', label: '/Steam/.+\\.exe$', role: 'shadowed', status: 'shadowed', statusLabel: '被 #1 遮蔽', detail: '由第 1 条接管' }
            ]
          }
        }
      };
      window.__obs1 = obs1;
      fixture['governance.getObservation'] = { data: obs1 };
      pushFrame(stateData, 'governance.changed');
      pushFrame(obs1, 'governance.observationChanged');
    }, { ctLive, ctReused, ctExited });

    // Enter governance -> overview: check summary card + perf mode live triggers + B-level quarantine banner + backups button
    await page.click('.nav-item[data-view=governance]');
    await page.waitForSelector('#govMatchedSummary');
    assert.equal(await page.locator('#govMatchedSummary').textContent(), '已生效 1 · 跳过 1');
    assert.match(await page.locator('#govTriggers').textContent(), /当前实时触发中 \(1\)/);
    assert.match(await page.locator('#govTriggers').textContent(), /AppGame\.exe \(200\)/);
    assert.match(await page.locator('#govLoadAlert').textContent(), /1 条规则配置无效，已自动隔离停用/);
    assert.equal(await page.locator('#govBackupsBtn').textContent(), '历史快照 (3)');

    // 3. Rules tab: out-of-editor expandable instances, <mark> XSS safety, stale-frame guard, preserve expanded state on live update
    await page.click('[data-gov-tab=rules]');
    await page.waitForSelector('#govRulesBody tr[data-rule-id="r-glob"]');
    const globRow = page.locator('#govRulesBody tr[data-rule-id="r-glob"]');
    const capBtn = globRow.locator('.gov-hit-toggle');
    assert.match(await capBtn.textContent(), /生效 1 · 跳过 1/);
    await capBtn.click();
    assert.equal(await capBtn.getAttribute('aria-expanded'), 'true');
    const panel = globRow.locator('.gov-inst-panel');
    await panel.waitFor();
    assert.equal(await panel.locator('mark.gov-match-mark').count(), 3);
    assert.equal(await page.evaluate(() => window.__xss), 0, 'XSS payload must be rendered as text only');
    assert.match(await panel.textContent(), /已生效/);
    assert.match(await panel.textContent(), /范围跳过/);
    assert.match(await panel.textContent(), /部分生效/);

    // Quarantine rule row: switch disabled
    assert.ok(await page.locator('#govRulesBody tr[data-rule-id="r-bad"] [role=switch]').isDisabled());

    // Push stale observation (lower seq & lower rev): must be ignored
    await page.evaluate(() => {
      pushFrame({ ...window.__obs1, configRevision: 1, sampleSeq: 5, summaryCounts: { matchedInstances: 99, appliedInstances: 99, skippedInstances: 99 } }, 'governance.observationChanged');
      pushFrame({ ...window.__obs1, configRevision: 0, sampleSeq: 999, summaryCounts: { matchedInstances: 88, appliedInstances: 88, skippedInstances: 88 } }, 'governance.observationChanged');
    });
    assert.equal(await page.locator('#govMatchedSummary').textContent(), '已生效 1 · 跳过 1', 'stale observation frames must be dropped');

    // R08-A: Focus stays on expanded instance Locate button across high-frequency observation pushes (never lost to document.body!)
    const liveLocBtn = panel.locator('.gov-inst-item', { hasText: 'AppGame.exe' }).locator('.gov-inst-btn', { hasText: '定位' });
    await liveLocBtn.focus();
    const focusedKeyBefore = await page.evaluate(() => document.activeElement?.getAttribute('data-gov-focus-key'));
    assert.ok(focusedKeyBefore && focusedKeyBefore.startsWith('inst-loc:Rule:r-glob:200:'));

    // Push fresh observation (higher seq): expanded state AND focus stay intact and updates live!
    await page.evaluate(() => {
      const next = structuredClone(window.__obs1);
      next.sampleSeq = 11;
      next.summaryCounts.appliedInstances = 2;
      next.byRule['r-glob'].effectiveCount = 2;
      pushFrame(next, 'governance.observationChanged');
    });
    assert.equal(await page.locator('#govMatchedSummary').textContent(), '已生效 2 · 跳过 1');
    assert.equal(await globRow.locator('.gov-hit-toggle').getAttribute('aria-expanded'), 'true', 'expanded state survives live push');
    assert.match(await globRow.locator('.gov-hit-toggle').textContent(), /生效 2 · 跳过 1/);
    assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('data-gov-focus-key')), focusedKeyBefore, 'R08-A: focus preserved across observationChanged repaint');

    // R05-B & R08-B: HOLLOW_SHADOW victim row warning + shadowed instance "查看 #1" jump button
    await page.evaluate(() => {
      const next = structuredClone(window.__obs1);
      next.sampleSeq = 12;
      next.byRule['r-regex'].liveShadowedBy = [{ ruleId: 'r-glob', rank: 1, pattern: 'Games/*/AppGame.exe', passThrough: false, hollow: true, count: 1 }];
      pushFrame(next, 'governance.observationChanged');
    });
    const regexRow = page.locator('#govRulesBody tr[data-rule-id="r-regex"]');
    assert.match(await regexRow.textContent(), /空壳占位遮蔽/, 'R05-B: hollow shadow victim wording');
    await regexRow.locator('.gov-hit-toggle').click();
    const viewWinBtn = regexRow.locator('.gov-inst-winner', { hasText: '查看 #1' });
    await viewWinBtn.waitFor();
    await viewWinBtn.click();
    await page.waitForSelector('#govRulesBody tr[data-rule-id="r-glob"].lx-locate-flash');

    // 4. Positive locate PID-reuse guard (GhostProc.exe has PID 201 with old createTime; live PID 201 has different createTime)
    const ghostItem = panel.locator('.gov-inst-item', { hasText: 'GhostProc.exe' });
    await ghostItem.locator('.gov-inst-btn', { hasText: '定位' }).click();
    assert.match(await page.locator('#toastStack').textContent(), /该实例已退出/);
    assert.ok(!(await page.locator('#inspectorDrawer').evaluate(el => el.classList.contains('open'))), 'must not open PID-reused process');

    // R08-B: Protected instance must NOT render redundant '...' button at all
    const protItem = panel.locator('.gov-inst-item', { hasText: 'explorer.exe' });
    assert.equal(await protItem.locator('.gov-inst-more').count(), 0, 'R08-B: protected instance must not render redundant ellipsis button');

    // Actionable instance '...' menu DOES render 3 permanent derive actions -> opens editor with insertBeforeRuleId
    const liveItem = panel.locator('.gov-inst-item', { hasText: 'AppGame.exe' });
    await liveItem.locator('.gov-inst-more').click();
    const deriveMenuText = await page.locator('.portal-menu').textContent();
    assert.match(deriveMenuText, /为此路径新建置顶规则/);
    assert.match(deriveMenuText, /为此路径置顶白名单/);
    assert.match(deriveMenuText, /为此父目录新建规则/);
    await page.locator('.portal-menu button', { hasText: '为此路径新建置顶规则…' }).click();
    await page.waitForSelector('#govInsertBeforeNote:not([hidden])');
    assert.match(await page.locator('#govInsertBeforeNote').textContent(), /第 1 条规则/);
    assert.equal(await page.locator('.re-target-input').inputValue(), 'D:\\Steam\\Games\\V1\\AppGame.exe');
    await page.click('#govSubmit');
    await page.waitForFunction(() => document.getElementById('govEditor').hidden);
    const derivedReq = await page.evaluate(() => sent.filter(m => m.cmd === 'governance.upsertRule').at(-1)?.payload);
    assert.equal(derivedReq.insertBeforeRuleId, 'r-glob', 'insertBeforeRuleId passed on permanent rule derive');

    // 5. Multi-dimensional filter + instance path reverse-search + filter sort lock (drag + ↑/↓ locked)
    await page.fill('#govRuleSearch', 'V1/AppGame.exe');
    await page.waitForSelector('#govRuleFilterStatus:not([hidden])');
    assert.equal(await page.locator('#govRulesBody tr[data-reorderable=true]').count(), 0);
    assert.ok(await page.locator('#govRulesBody tr[data-rule-id="r-glob"] [data-move="1"]').isDisabled(), 'move buttons locked during filter');
    assert.match(await page.locator('#govRulesBody tr[data-rule-id="r-glob"]').textContent(), /经命中实例匹配/);
    await page.locator('#govRuleFilterStatus button', { hasText: '重置筛选与排序' }).click();
    assert.equal(await page.locator('#govRulesBody tr[data-reorderable=true]').count(), 3, 'drag unlocked after reset');

    // 6. 6-mode editor: no wildcard hijack in path_glob/regex, backslash helper, offline sandbox & dryRun do not pollute hasEdits
    await page.click('[data-new-rule=Rule]');
    await page.waitForSelector('.re-mode-seg [data-segment=path_glob]');
    const checkHasEdits = async expected => {
      const actual = await page.evaluate(() => {
        pushMessage({ type: 'lifecycle', state: 'paused', suspensionId: 'evo-draft' });
        const r = sent.filter(m => m.cmd === 'ui.suspending').at(-1)?.payload;
        pushMessage({ type: 'lifecycle', state: 'active', isPaused: false });
        return r?.hasEdits;
      });
      assert.equal(actual, expected);
    };
    await checkHasEdits(false);

    // Open offline sandbox and type test paths -> must NOT set hasEdits!
    await page.click('.re-sandbox-toggle');
    await page.fill('.re-sandbox-input', 'D:\\Steam\\Games\\V1\\AppGame.exe\nD:\\Other\\Tool.exe');
    await checkHasEdits(false);

    // Switch to path_glob and type wildcard -> must NOT hijack to wildcard!
    // R15-B: "转为部分路径" is disabled while in path_glob mode; "转义为正则" is enabled.
    await page.click('.re-mode-seg [data-segment=path_glob]');
    assert.ok(await page.locator('.re-pattern-helpers button', { hasText: '转为部分路径' }).isDisabled(), 'R15-B: toGlob disabled in path_glob mode');
    assert.ok(await page.locator('.re-pattern-helpers button', { hasText: '转义为正则' }).isEnabled());
    await page.fill('.re-target-input', 'Games/*/AppGame.exe');
    await page.locator('.re-target-input').dispatchEvent('input');
    assert.equal(await page.locator('.re-mode-seg [aria-checked=true]').getAttribute('data-segment'), 'path_glob');
    await page.click('#govEditor .re-sandbox-panel button', { hasText: '运行试匹配' });
    await page.waitForSelector('.re-sandbox-row');
    assert.match(await page.locator('.re-sandbox-results').textContent(), /命中/);

    // Switch to regex: R15-B "转义为正则" disabled in regex mode (idempotent, cannot double-escape)
    await page.click('.re-mode-seg [data-segment=regex]');
    assert.ok(await page.locator('.re-pattern-helpers button', { hasText: '转义为正则' }).isDisabled(), 'R15-B: toRegex disabled in regex mode');
    assert.ok(await page.locator('.re-pattern-helpers button', { hasText: '转为部分路径' }).isEnabled());
    await page.fill('.re-target-input', '(?>/Games/)app\\.exe$');
    await page.locator('.re-target-input').dispatchEvent('input');
    assert.ok(await page.locator('#govSubmit').isEnabled(), 'R01-A: .NET atomic group must keep Save enabled');
    await page.fill('.re-target-input', '(?n)/games/[^/]+\\.exe$');
    await page.locator('.re-target-input').dispatchEvent('input');
    assert.ok(await page.locator('#govSubmit').isEnabled(), 'R01-A: .NET (?n) must keep Save enabled');
    await page.fill('.re-target-input', 'D:\\Steam\\Games\\.*\\.exe');
    await page.locator('.re-target-input').dispatchEvent('input');
    await page.waitForSelector('.re-regex-warn:not([hidden])');
    await page.click('.re-regex-warn button', { hasText: '一键转为 /' });
    assert.equal(await page.locator('.re-target-input').inputValue(), 'D:/Steam/Games/.*\\.exe', 'path backslashes converted while preserving regex \\. escape');
    await page.waitForFunction(() => document.querySelector('.re-regex-warn').hidden, 'warning clears after conversion');

    // Dry-run impact preview + R06-C + R17-B: DryRun panel never crushed by flex when open alongside offline sandbox,
    // and sandbox toggle stays compact (not stretched full-width)
    await page.click('#govDryRunBtn');
    await page.waitForSelector('#govDryRunPanel:not([hidden])');
    await page.waitForFunction(() => {
      const panel = document.getElementById('govDryRunPanel');
      if (!panel || !panel.textContent.includes('新增命中 1')) return false;
      return !panel.style.blockSize && panel.getBoundingClientRect().height >= panel.scrollHeight - 2;
    });
    assert.match(await page.locator('#govDryRunPanel').textContent(), /胜出切换 1/);
    const editorFlexCheck = await page.evaluate(() => {
      const panel = document.getElementById('govDryRunPanel');
      const sbToggle = document.querySelector('.re-sandbox-toggle');
      const pr = panel.getBoundingClientRect();
      const sr = sbToggle.getBoundingClientRect();
      return { panelH: pr.height, panelScrollH: panel.scrollHeight, sbW: sr.width };
    });
    assert.ok(editorFlexCheck.panelH >= editorFlexCheck.panelScrollH - 2, `R17-B: DryRun panel must not be crushed (h=${editorFlexCheck.panelH}, scrollH=${editorFlexCheck.panelScrollH})`);
    assert.ok(editorFlexCheck.sbW < 300, `R17-B: sandbox toggle must stay compact, got ${editorFlexCheck.sbW}px`);
    await page.locator('#govEditor input[name="note"]').fill('触发演练过期');
    await page.waitForFunction(() => document.getElementById('govDryRunPanel').textContent.includes('配置已变更'));
    const dryRunCallsBefore = await page.evaluate(() => sent.filter(m => m.cmd === 'governance.dryRun').length);
    await page.locator('#govDryRunPanel .gov-dryrun-rerun').click();
    await page.waitForFunction(n => sent.filter(m => m.cmd === 'governance.dryRun').length > n, dryRunCallsBefore);
    assert.ok(!(await page.locator('#govDryRunPanel').textContent()).includes('配置已变更'));

    // R07-B: While editor is open on non-regex 'name' rule (governance view has empty snapshot.processes),
    // a fresh LIVE observationChanged triggers process.ruleTargets refresh and updates preview count!
    await page.click('.re-mode-seg [data-segment=name]');
    await page.fill('.re-target-input', 'AppGame.exe');
    await page.locator('.re-target-input').dispatchEvent('input');
    const targetsCallsBefore = await page.evaluate(() => {
      // Simulate a second AppGame.exe instance launching while editor is open
      fixture['process.ruleTargets'] = {
        data: [
          ...fixture['process.ruleTargets'].data,
          { pid: 299, createTime: '133456789012345999', name: 'AppGame.exe', exePath: 'D:\\Steam\\Games\\V1\\AppGame.exe', isSelfOrOwned: false, isCritical: false, riskLevel: 'L0' }
        ]
      };
      return sent.filter(m => m.cmd === 'process.ruleTargets').length;
    });
    await page.evaluate(() => {
      const next = structuredClone(window.__obs1);
      next.sampleSeq = 20;
      pushFrame(next, 'governance.observationChanged');
    });
    await page.waitForFunction(n => sent.filter(m => m.cmd === 'process.ruleTargets').length > n, targetsCallsBefore);
    await page.waitForFunction(() => document.querySelector('.re-preview-pill').textContent.includes('命中 2 个'));
    assert.equal(await page.locator('.re-target-input').inputValue(), 'AppGame.exe', 'R07-B: live refresh must not overwrite input');

    // 7. Esc C29 discard guard + cross-tab draft banner
    await page.click('[data-gov-tab=overview]');
    await page.waitForSelector('#govDraftBanner:not([hidden])');
    assert.match(await page.locator('#govDraftBanner').textContent(), /有未保存的永久进程规则草稿/);
    await page.locator('#govDraftBanner button', { hasText: '返回继续编辑' }).click();
    await page.waitForSelector('#govEditor:not([hidden])');

    // Press Esc while dirty -> opens C29 confirm dialog with initial focus on Keep Editing
    await page.locator('#govEditor input[name="note"]').focus();
    await page.keyboard.press('Escape');
    await page.waitForSelector('#govDraftConfirmDialog[open]');
    assert.equal(await page.evaluate(() => document.activeElement?.id), 'govDraftKeepBtn');
    await page.click('#govDraftKeepBtn');
    await page.waitForFunction(() => !document.getElementById('govDraftConfirmDialog').open);
    assert.ok(!(await page.evaluate(() => document.getElementById('govEditor').hidden)), 'Keep Editing keeps editor open');

    // Press Esc again -> Discard closes editor
    await page.locator('#govEditor input[name="note"]').focus();
    await page.keyboard.press('Escape');
    await page.waitForSelector('#govDraftConfirmDialog[open]');
    await page.click('#govDraftDiscardBtn');
    await page.waitForFunction(() => document.getElementById('govEditor').hidden);

    // 8. Automation page: Limiter/Watchdog out-of-editor instances + metricText + R08-B NO redundant '...' button + R10-B dynamic counts & non-live hint
    await page.click('[data-gov-tab=automation]');
    await page.waitForSelector('#govLimiters .gov-hit-toggle');
    assert.match(await page.locator('#govAutoFilterSeg').textContent(), /全部 \(2\).*当前命中 \(2\).*已停用 \(0\)/, 'R10-B: automation dynamic filter counts');
    await page.locator('#govLimiters .gov-hit-toggle').click();
    assert.match(await page.locator('#govLimiters .gov-inst-panel').textContent(), /CPU 62\.4% · 持续 3\/5s/);
    assert.equal(await page.locator('#govLimiters .gov-inst-more').count(), 0, 'R08-B: Limiter must not render redundant ellipsis button');

    // R10-B non-live state indicator in automation page
    await page.evaluate(() => {
      const pausedObs = structuredClone(window.__obs1);
      pausedObs.sampleSeq = 25;
      pausedObs.live = false;
      pausedObs.reason = 'PAUSED';
      pushFrame(pausedObs, 'governance.observationChanged');
    });
    assert.match(await page.locator('#govAutoFilterSeg').textContent(), /无实时采样/, 'R10-B: automation shows non-live indicator when PAUSED');
    // Restore LIVE observation (higher sampleSeq=26)
    await page.evaluate(() => {
      const liveObs = structuredClone(window.__obs1);
      liveObs.sampleSeq = 26;
      liveObs.byProcess[`200:${liveObs.performanceTriggers[0].createTime}`].needsAdminHint = true;
      pushFrame(liveObs, 'governance.observationChanged');
    });

    // 9. Audit logs reverse jump (R10-A case-insensitive ruleId) + deleted rule read-only label
    await page.click('[data-gov-tab=logs]');
    await page.waitForSelector('#govLogsBody .gov-log-rule-link');
    assert.match(await page.locator('#govLogsBody').textContent(), /（规则已删除）/);
    await page.locator('#govLogsBody .gov-log-rule-link').click();
    await page.waitForSelector('#gov-rules:not([hidden])');

    // R12-A: Config-only loadIssues shows "前往引擎总控" (never errors); Rule loadIssues clears conflicting search before jumping
    await page.fill('#govRuleSearch', 'NO_MATCH_XYZ');
    await page.locator('#govLoadAlert button', { hasText: '查看隔离规则' }).click();
    assert.equal(await page.locator('#govRuleSearch').inputValue(), '', 'R12-A: clears conflicting search before jumping to quarantined rules');
    assert.equal(await page.locator('#govRulesBody tr[data-rule-id="r-bad"]').count(), 1, 'R12-A: quarantined rule is visible');
    await page.locator('#govRuleFilterStatus button', { hasText: '重置筛选与排序' }).click();

    await page.evaluate(() => {
      const cfgIssueState = {
        ...window.__govState,
        loadIssues: [{ ruleId: 'proBalance', kind: 'Config', pattern: 'proBalance', matchMode: '', reason: '阈值超界已回退默认' }]
      };
      pushFrame(cfgIssueState, 'governance.changed');
    });
    assert.equal(await page.locator('#govLoadAlert button', { hasText: '前往引擎总控' }).count(), 1, 'R12-A: Config issue offers overview button');
    assert.equal(await page.locator('#govLoadAlert button', { hasText: '查看隔离规则' }).count(), 0);
    await page.locator('#govLoadAlert button', { hasText: '前往引擎总控' }).click();
    await page.waitForSelector('#gov-overview:not([hidden])');
    await page.evaluate(() => pushFrame(window.__govState, 'governance.changed'));

    // R10-C: Authoritative live byProcess overrides stale overview snapshot with same PID different createTime
    await page.evaluate(() => {
      const nextObs = structuredClone(window.__obs1);
      nextObs.sampleSeq = 27;
      nextObs.byProcess[`200:${nextObs.performanceTriggers[0].createTime}`].needsAdminHint = true;
      nextObs.byRule['r-glob'].instances.push({
        pid: 201, createTime: '133456789012345888', name: 'LiveReused.exe',
        exePath: 'D:\\Steam\\Games\\V1\\LiveReused.exe', normalizedPath: 'D:/Steam/Games/V1/LiveReused.exe',
        matchSpan: [8, 22], status: 'applied', statusLabel: '已生效', detail: '权威观测存活',
        isProtected: false, scopeCode: null, deniedActions: [], winnerRuleId: 'r-glob', winnerRank: 1, winnerPattern: 'Games/*/AppGame.exe',
        passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: null, activeProgressBucket: null
      });
      nextObs.byProcess['201:133456789012345888'] = {
        key: '201:133456789012345888', pid: 201, createTime: '133456789012345888', effectiveSummary: 'CPU 高于标准', needsAdminHint: false, entries: []
      };
      pushFrame(nextObs, 'governance.observationChanged');
    });
    await page.click('[data-gov-tab=rules]');
    const liveReusedItem = page.locator('#govRulesBody tr[data-rule-id="r-glob"] .gov-inst-item', { hasText: 'LiveReused.exe' });
    await liveReusedItem.locator('.gov-inst-btn', { hasText: '定位' }).click();
    await page.waitForSelector('#inspectorDrawer.open');
    await page.click('#btnCloseDrawer');

    // 10. Reverse jump from Inspector #drawerRules button (R11-A: effectiveSummary + clickable elevate btn) & Overview context menu
    await page.click('.nav-item[data-view=overview]');
    await page.locator(`#procTableBody tr[data-key="200:${ctLive}"]`).click({ button: 'right' });
    await page.waitForSelector('.portal-menu');
    assert.match(await page.locator('.portal-menu').textContent(), /查看已命中的 2 条规则/);
    await page.keyboard.press('Escape');

    await page.locator(`#procTableBody tr[data-key="200:${ctLive}"]`).click();
    await page.waitForSelector('#drawerRules button.gov-rule-link');
    assert.match(await page.locator('#drawerRules .gov-drawer-summary').textContent(), /当前生效摘要：CPU 高于标准/, 'R11-A: renders effectiveSummary');
    assert.equal(await page.locator('#drawerRules .gov-drawer-elevate-btn').count(), 1, 'R11-A: clickable elevate button when needsAdminHint');
    await page.locator('#drawerRules button.gov-rule-link').first().click();
    await page.waitForSelector('#gov-rules:not([hidden])');
    assert.ok(!(await page.locator('#inspectorDrawer').evaluate(el => el.classList.contains('open'))));

    // 11. Backups rollback C29 dialog (inline 2-step confirm inside Top-Layer modal)
    await page.click('#govBackupsBtn');
    await page.waitForSelector('#govBackupsDialog[open]');
    await page.waitForSelector('#govBackupsList .gov-backup-row');
    await page.locator('#govBackupsList button', { hasText: '回滚至此快照' }).click();
    await page.locator('#govBackupsList button', { hasText: '确认回滚' }).click();
    await page.waitForFunction(() => !document.getElementById('govBackupsDialog').open);
    assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'governance.rollbackBackup').at(-1)?.payload?.backupId), 'governance.20261216-180000-001.save.json');

    // 12. A-level read-only protection disables writes (R18-C: alert has Backups button, ↑/↓ tooltip says read-only, no '...' derive)
    await page.evaluate(() => {
      const roState = { ...window.__govState, readOnlyReason: 'JSON 语法损坏，已开启只读保护' };
      pushFrame(roState, 'governance.changed');
    });
    await page.waitForSelector('#govLoadAlert[data-tone="danger"]:not([hidden])');
    assert.equal(await page.locator('#govLoadAlert button', { hasText: '历史快照' }).count(), 1, 'R18-C: read-only alert has direct Backups button');
    assert.ok(await page.locator('#govMaster').isDisabled());
    assert.ok(await page.locator('[data-new-rule=Rule]').isDisabled());
    assert.match(await page.locator('#govRulesBody tr[data-rule-id="r-glob"] [data-move="1"]').getAttribute('title'), /只读保护/, 'R18-C: move button title says read-only, not filter');
    assert.equal(await page.locator('#govRulesBody tr[data-rule-id="r-glob"] .gov-inst-more').count(), 0, 'R18-C: read-only mode hides derive ellipsis menu');

    // R16-A & R17-A: Verify long process name stays single-row at 1440x900 AND zero horizontal overflow inside .gov-inst-panel across 647/960/1280/1440
    await page.evaluate(() => { pushFrame(window.__govState, 'governance.changed'); });
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.evaluate(() => {
      const obsLong = structuredClone(window.__obs1);
      obsLong.sampleSeq = 30;
      obsLong.byRule['r-glob'].instances[0].name = 'UltraLongProcessExecutableNameThatWouldOtherwiseWrapButtonsOntoSecondLine.exe';
      pushFrame(obsLong, 'governance.observationChanged');
    });
    const headMetrics = await page.locator('#govRulesBody tr[data-rule-id="r-glob"] .gov-inst-item').first().evaluate(item => {
      const nameBox = item.querySelector('.gov-inst-name').getBoundingClientRect();
      const locBox = item.querySelector('.gov-inst-btn').getBoundingClientRect();
      const panelMaxH = parseFloat(getComputedStyle(item.closest('.gov-inst-panel')).maxHeight);
      return { sameRow: Math.abs(nameBox.top - locBox.top) <= 6, panelMaxH };
    });
    assert.equal(headMetrics.sameRow, true, 'R16-A: long process name must keep Locate button on the first line');
    assert.ok(headMetrics.panelMaxH >= 320, `R16-A: wide-screen expanded panel max-height expected >= 320, got ${headMetrics.panelMaxH}`);

    // 13. Multi-viewport & theme zero-overflow checks (647x453, 960x700, 1280x800, 1440x900)
    for (const vp of [{ width: 647, height: 453 }, { width: 960, height: 700 }, { width: 1280, height: 800 }, { width: 1440, height: 900 }]) {
      await page.setViewportSize(vp);
      await page.waitForTimeout(80);
      const overflow = await page.evaluate(() => {
        const el = document.getElementById('mainArea');
        const panels = [...document.querySelectorAll('.gov-inst-panel')];
        const maxPanelOver = panels.reduce((m, p) => Math.max(m, p.scrollWidth - p.clientWidth), 0);
        return { mainOver: el ? (el.scrollWidth - el.clientWidth) : 0, maxPanelOver };
      });
      assert.ok(overflow.mainOver <= 2, `Horizontal overflow ${overflow.mainOver}px on mainArea at ${vp.width}x${vp.height}`);
      assert.ok(overflow.maxPanelOver <= 1, `R17-A: Horizontal overflow ${overflow.maxPanelOver}px inside .gov-inst-panel at ${vp.width}x${vp.height}`);
    }

    assert.deepEqual(errors, [], 'Zero pageerror expected');
    console.log('Rule governance evolution: all 13 sections (path_glob truth table, live observation, 6-state badges, XSS-safe mark, filter lock, 6-mode editor, sandbox, dryRun, C29 Esc guard, bidirectional jump, PID-reuse guard, backups rollback, A/B load, viewports) passed.');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
