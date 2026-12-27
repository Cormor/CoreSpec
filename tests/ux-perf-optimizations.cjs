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

    await page.addInitScript(() => {
      window.__installCoreSpecChecks = live => { window.__liveChecks = live; };
    });
    await loadUI(page, true, true, false);

    // 1. Verify CoreSpec disables dynamic SVG cursors (data-lx-custom-cursors="off") for theme-switch responsiveness
    const cursorInfo = await page.evaluate(() => {
      const cs = getComputedStyle(document.documentElement);
      const btn = document.querySelector('button:not(:disabled)');
      return {
        version: window.LixingComponents?.version,
        attr: document.documentElement.dataset.lxCustomCursors,
        pointerVar: cs.getPropertyValue('--lx-cursor-pointer'),
        defaultCursor: cs.cursor,
        btnCursor: btn ? getComputedStyle(btn).cursor : ''
      };
    });
    assert.equal(cursorInfo.version, '0.3.8');
    assert.equal(cursorInfo.attr, 'off');
    assert.doesNotMatch(cursorInfo.pointerVar, /data:image\/svg\+xml/);
    assert.equal(cursorInfo.defaultCursor, 'auto');
    assert.doesNotMatch(cursorInfo.btnCursor, /data:image\/svg\+xml/);

    // 2. Verify [i] info-tip tooltip avoids mouse cursor body (strict vertical stacking)
    const tipCheck = await page.evaluate(async () => {
      const btn = document.querySelector('.info-tip');
      if (!btn) return null;
      const r = btn.getBoundingClientRect();
      btn.dispatchEvent(new PointerEvent('pointerenter', { pointerType: 'mouse', clientX: r.left + r.width / 2, clientY: r.top + r.height / 2 }));
      await new Promise(res => setTimeout(res, 600));
      const tip = document.querySelector('.lx-tooltip:not([hidden])');
      if (!tip) return null;
      const tr = tip.getBoundingClientRect();
      return { placement: tip.dataset.lxPlacement, btnTop: r.top, btnBottom: r.bottom, tipTop: tr.top, tipBottom: tr.bottom };
    });
    assert.ok(tipCheck, 'Info tip tooltip must appear on hover');
    if (tipCheck.placement === 'above') {
      assert.ok(tipCheck.tipBottom <= tipCheck.btnTop - 6, 'Above tooltip must sit cleanly above icon');
    } else {
      assert.equal(tipCheck.placement, 'below');
      assert.ok(tipCheck.tipTop >= tipCheck.btnBottom + 24, `Below tooltip must clear cursor (>=24px), got ${tipCheck.tipTop - tipCheck.btnBottom}`);
    }

    // 3. Seed governance rules (with shadow + quarantined + 500 logs) & test perf, pagination, confirmations, context menus, rename & presets
    await page.evaluate(() => {
      const now = Date.now();
      const logs = Array.from({ length: 500 }, (_, i) => ({
        id: 'log-' + i, timestampMs: now - i * 1000,
        timeLabel: '2026-12-19 23:41:11.' + String(i % 1000).padStart(3, '0'),
        category: i === 0 ? 'Always' : 'Always',
        processName: i === 0 ? 'GameApp.exe' : (i === 1 ? 'Reused.exe' : 'svchost.exe'),
        pid: i === 0 ? 1000 : (i === 1 ? 2000 : 3000 + i),
        ruleId: i === 0 ? 'r-top' : 'r-low',
        action: 'affinity', outcome: i % 2 ? 'SKIPPED' : 'SUCCESS',
        detail: '测试日志 ' + i
      }));
      const cfg = {
        version: 1, masterEnabled: true, recalibrateAffinity: false,
        proBalance: { enabled: false }, smartTrim: { enabled: false }, performanceMode: { enabled: false, targetPlanGuid: '22222222-2222-2222-2222-222222222222' },
        rules: [
          { id: 'r-top', enabled: true, matchMode: 'wildcard', pattern: '*', affinityMask: '0x3fc3c', affinityGroup: 0, note: '旧兜底名' },
          { id: 'r-low', enabled: true, matchMode: 'name', pattern: 'GameApp.exe', affinityMask: '0xc03c3', affinityGroup: 0, note: '游戏名' },
          { id: 'r-bad', enabled: false, matchMode: 'wildcard', pattern: '**', forceScope: true, isQuarantined: true, invalidReason: '已隔离' }
        ],
        cpuLimiterRules: [], watchdogRules: []
      };
      const gState = {
        config: cfg, summary: { masterEnabled: true, actionLogCount: 500 },
        activeRestraints: [{ pid: 9999, createTime: '123', processName: 'Bg.exe', owner: 'ProBalance' }],
        powerPlans: [
          { guid: '11111111-1111-1111-1111-111111111111', name: '平衡', isActive: true },
          { guid: '22222222-2222-2222-2222-222222222222', name: '高性能', isActive: false }
        ],
        actionLog: logs, loadIssues: [{ ruleId: 'r-bad', kind: 'Rule', pattern: '**', matchMode: 'wildcard', reason: '已隔离' }],
        readOnlyReason: null, backupCount: 2
      };
      window.__calls = [];
      const toFiletime = ms => String((BigInt(Math.round(ms)) + 11644473600000n) * 10000n);
      fixture['process.ruleTargets'] = {
        data: [
          { pid: 1000, createTime: toFiletime(now - 60000), name: 'GameApp.exe', exePath: 'C:\\Games\\GameApp.exe', riskLevel: 'L0' },
          { pid: 2000, createTime: toFiletime(now + 60000), name: 'Reused.exe', exePath: 'C:\\Fake\\Reused.exe', riskLevel: 'L0' }
        ]
      };
      fixture['governance.reorderRules'] = { data: gState };
      fixture['governance.upsertRule'] = { data: gState };
      fixture['governance.saveConfig'] = { data: gState };
      fixture['governance.triggerSmartTrimNow'] = { data: { count: 0 } };
      fixture['governance.restoreProBalanceNow'] = { data: gState };
      fixture['governance.setPowerPlan'] = { data: gState };
      const origSend = window.chrome.webview.postMessage.bind(window.chrome.webview);
      window.chrome.webview.postMessage = raw => {
        const msg = typeof raw === 'string' ? JSON.parse(raw) : raw;
        if (String(msg.cmd || '').startsWith('governance.')) {
          window.__calls.push({ cmd: msg.cmd, payload: msg.payload });
        }
        return origSend(raw);
      };
      window.__gState = gState;
      pushFrame(gState, 'governance.changed');
    });

    await page.click('.nav-item[data-view=governance]');

    // 3A. Overview engine confirmation dialogs (SmartTrim / Restore / PowerPlan)
    await page.click('#govRunTrim');
    await page.locator('.portal-menu.gov-menu').getByRole('menuitem', { name: '取消' }).click();
    assert.equal(await page.evaluate(() => window.__calls.filter(c => c.cmd === 'governance.triggerSmartTrimNow').length), 0);

    await page.click('#govRestore');
    await page.locator('.portal-menu.gov-menu').getByRole('menuitem', { name: '取消' }).click();
    assert.equal(await page.evaluate(() => window.__calls.filter(c => c.cmd === 'governance.restoreProBalanceNow').length), 0);

    await page.click('#govApplyPlan');
    await page.locator('.portal-menu.gov-menu').getByRole('menuitem', { name: '取消' }).click();
    assert.equal(await page.evaluate(() => window.__calls.filter(c => c.cmd === 'governance.setPowerPlan').length), 0);

    // 3B. Rules tab: "移至其上方" MUST ask for confirmation!
    await page.click('[data-gov-tab=rules]');
    await page.waitForSelector('#govRulesBody tr[data-rule-id="r-low"] .gov-shadow-btn');
    await page.locator('#govRulesBody tr[data-rule-id="r-low"] .gov-shadow-btn').click();
    const moveMenu = page.locator('.portal-menu.gov-menu');
    await moveMenu.waitFor();
    assert.match(await moveMenu.textContent(), /确认移动/);
    await moveMenu.getByRole('menuitem', { name: '取消' }).click();
    assert.equal(await page.evaluate(() => window.__calls.filter(c => c.cmd === 'governance.reorderRules').length), 0);

    // 3C. Rule right-click context menu: rename (enabled for normal, disabled for quarantined)
    await page.locator('#govRulesBody tr[data-rule-id="r-bad"]').click({ button: 'right' });
    const badMenu = page.locator('.portal-menu.gov-menu');
    await badMenu.waitFor();
    assert.equal(await badMenu.getByRole('menuitem', { name: /重命名/ }).isDisabled(), true);
    await page.keyboard.press('Escape');

    const ruleRowBox = await page.locator('#govRulesBody tr[data-rule-id="r-low"]').boundingBox();
    const ruleClickX = ruleRowBox.x + Math.min(ruleRowBox.width - 40, 520);
    await page.mouse.click(ruleClickX, ruleRowBox.y + ruleRowBox.height / 2, { button: 'right' });
    const ruleMenu = page.locator('.portal-menu.gov-menu');
    await ruleMenu.waitFor();
    const ruleMenuBox = await ruleMenu.boundingBox();
    assert.ok(Math.abs(ruleMenuBox.x - ruleClickX) < 160 || ruleMenuBox.x > ruleRowBox.x + 200,
      `Rule context menu must anchor near cursor (clickX=${ruleClickX}, menuX=${ruleMenuBox.x}, rowX=${ruleRowBox.x})`);
    await ruleMenu.getByRole('menuitem', { name: /重命名/ }).click();
    const renameDlg = page.locator('dialog[aria-label="重命名规则"]');
    await renameDlg.waitFor();
    await renameDlg.locator('input').fill('主力游戏A');
    await renameDlg.locator('[data-rename-save]').click();
    await page.waitForFunction(() => window.__calls.some(c => c.cmd === 'governance.upsertRule' && c.payload?.rule?.note === '主力游戏A'));

    // 3D. Recommended presets library: dynamic masks, dedup, in-dialog two-step confirm & single atomic saveConfig
    await page.click('#govPresetsBtn');
    const pDlg = page.locator('dialog[aria-label="推荐规则库"]');
    await pDlg.waitFor();
    const pText = await pDlg.textContent();
    assert.match(pText, /Windows 系统目录排除/);
    assert.match(pText, /Steam 通用游戏目录/);
    assert.match(pText, /\/steamapps\/common\//);
    assert.match(pText, /\/AntiCheatExpert\/SGuard\//);
    assert.match(pText, /已存在同目标规则/); // '*' already exists in r-top
    await pDlg.getByRole('button', { name: '加入所选规则' }).click();
    const confirmInDlg = pDlg.getByRole('button', { name: '确认加入' });
    await confirmInDlg.waitFor();
    await confirmInDlg.click();
    await page.waitForFunction(() => window.__calls.some(c => c.cmd === 'governance.saveConfig' && Array.isArray(c.payload?.rules)));
    const savedRules = await page.evaluate(() => {
      const c = window.__calls.find(x => x.cmd === 'governance.saveConfig' && Array.isArray(x.payload?.rules));
      return c ? c.payload.rules.map(r => `${r.matchMode}:${r.pattern}`) : [];
    });
    assert.equal(savedRules[0], 'dir:C:\\Windows', 'Windows system exclusion must be placed at top');
    assert.ok(savedRules.some(s => s.includes('/steamapps/common/')), 'Steam generic rule must be saved');
    await pDlg.waitFor({ state: 'detached' });
    assert.equal(await pDlg.count(), 0, 'Presets dialog must close after atomic save');

    // 3E. Audit logs: default 100-row cap, 0-ms unchanged skip preserving selection, right-click anti-PID-reuse
    await page.click('[data-gov-tab=logs]');
    await page.waitForSelector('#govLogsBody tr');
    assert.equal(await page.locator('#govLogsBody tr').count(), 100, 'Should cap initial DOM rows at 100');
    assert.match(await page.locator('#govLogMoreBtn').textContent(), /其余 400 条/);

    const perfCheck = await page.evaluate(() => {
      const firstCell = document.querySelector('#govLogsBody tr td');
      const range = document.createRange();
      range.selectNodeContents(firstCell);
      const sel = window.getSelection();
      sel.removeAllRanges();
      sel.addRange(range);
      const t0 = performance.now();
      for (let i = 0; i < 5; i++) pushFrame(window.__gState, 'governance.changed');
      const afterCell = document.querySelector('#govLogsBody tr td');
      return {
        elapsedMs: +(performance.now() - t0).toFixed(2),
        sameNode: firstCell === afterCell,
        keptCellText: firstCell.textContent === afterCell.textContent && firstCell.isConnected
      };
    });
    assert.ok(perfCheck.elapsedMs < 30, `5x unchanged governance.changed must be fast (<30ms), got ${perfCheck.elapsedMs}ms`);
    assert.equal(perfCheck.sameNode, true, 'Audit log DOM nodes must NOT be rebuilt by unchanged pushes');
    assert.equal(perfCheck.keptCellText, true, 'Audit log cell must remain connected and intact');

    // Right-click live matching process near right side (GameApp.exe, ct <= timestampMs)
    const logRowBox = await page.locator('#govLogsBody tr[data-log-id="log-0"]').boundingBox();
    const logClickX = logRowBox.x + Math.min(logRowBox.width - 40, 520);
    await page.mouse.click(logClickX, logRowBox.y + logRowBox.height / 2, { button: 'right' });
    const logMenu1 = page.locator('.portal-menu.gov-menu');
    await logMenu1.waitFor();
    const logMenuBox = await logMenu1.boundingBox();
    assert.ok(Math.abs(logMenuBox.x - logClickX) < 160 || logMenuBox.x > logRowBox.x + 200,
      `Log context menu must anchor near cursor (clickX=${logClickX}, menuX=${logMenuBox.x}, rowX=${logRowBox.x})`);
    assert.match(await logMenu1.textContent(), /查看进程详情 \/ 调度/);
    assert.match(await logMenu1.textContent(), /按路径/);
    await page.keyboard.press('Escape');

    // Right-click PID-reused process (Reused.exe, ct > timestampMs + 2000)
    await page.locator('#govLogsBody tr[data-log-id="log-1"]').click({ button: 'right' });
    const logMenu2 = page.locator('.portal-menu.gov-menu');
    await logMenu2.waitFor();
    assert.match(await logMenu2.textContent(), /PID 已被同名新进程复用/);
    assert.doesNotMatch(await logMenu2.textContent(), /查看进程详情 \/ 调度/);
    assert.match(await logMenu2.textContent(), /按名称/);
    await page.keyboard.press('Escape');

    // 4. Verify applyTheme idempotent early-return, themeSwitchSeq rapid toggle debounce, and sync+force cleanup
    const themeCheck = await page.evaluate(async () => {
      const live = window.__liveChecks;
      const root = document.documentElement;
      const waitRaf = () => new Promise(res => requestAnimationFrame(res));

      // Establish steady dark state first
      live.applyTheme('telemetry', 'dark', 'standard', false, { sync: true, force: true });
      await waitRaf();
      await waitRaf();

      let invalidations = 0;
      const origInvalidate = live.Viz.invalidatePaletteCache;
      live.Viz.invalidatePaletteCache = (...args) => {
        invalidations++;
        return origInvalidate ? origInvalidate.apply(live.Viz, args) : undefined;
      };
      try {
        // 4A. Idempotent call with identical parameters must early-return without palette invalidation
        live.applyTheme('telemetry', 'dark', 'standard', false);
        const idempotentInvalidations = invalidations;
        const idempotentSwitching = root.classList.contains('theme-switching');

        // 4B. 5x rapid alternating dark <-> light switches: intermediate double-rAFs cancelled by themeSwitchSeq
        const seqThemes = ['light', 'dark', 'light', 'dark', 'light'];
        for (const t of seqThemes) {
          live.applyTheme('telemetry', t, 'standard', false);
        }
        const duringSwitching = root.classList.contains('theme-switching');
        const immediateTheme = root.getAttribute('data-theme');
        await waitRaf();
        const afterOneRafSwitching = root.classList.contains('theme-switching');
        await waitRaf();
        await waitRaf();
        const afterDoubleRafSwitching = root.classList.contains('theme-switching');
        const finalRapidTheme = root.getAttribute('data-theme');

        // 4C. manual -> system with identical effectiveTheme + host systemThemeChanged does not double-invalidate;
        //     sync:true + force:true immediately clears residual .theme-switching
        live.state.settings.themeFollowMode = 'system';
        live.state.settings.theme = 'system';
        live.state.effectiveTheme = 'dark';
        live.applyTheme('telemetry', 'system', 'standard', false);
        const beforeHostMsg = invalidations;
        window.pushMessage({ type: 'systemThemeChanged', effectiveTheme: 'dark' });
        const afterHostMsg = invalidations;
        const stillSwitchingBeforeSync = root.classList.contains('theme-switching');
        live.applyTheme('telemetry', 'system', 'standard', false, { sync: true, force: true });
        const clearedAfterSyncForce = !root.classList.contains('theme-switching');

        return {
          idempotentInvalidations,
          idempotentSwitching,
          duringSwitching,
          immediateTheme,
          afterOneRafSwitching,
          afterDoubleRafSwitching,
          finalRapidTheme,
          hostMsgExtraInvalidations: afterHostMsg - beforeHostMsg,
          stillSwitchingBeforeSync,
          clearedAfterSyncForce
        };
      } finally {
        live.Viz.invalidatePaletteCache = origInvalidate;
        live.state.settings.themeFollowMode = 'manual';
        live.state.settings.theme = 'dark';
        live.applyTheme('telemetry', 'dark', 'standard', false, { sync: true, force: true });
      }
    });
    assert.equal(themeCheck.idempotentInvalidations, 0, 'Identical applyTheme call must early-return');
    assert.equal(themeCheck.idempotentSwitching, false, 'Identical applyTheme call must not add .theme-switching');
    assert.equal(themeCheck.duringSwitching, true, 'Non-sync rapid switch must enter .theme-switching');
    assert.equal(themeCheck.immediateTheme, 'light', 'Final rapid switch theme must apply immediately');
    assert.equal(themeCheck.afterOneRafSwitching, true, 'First rAF must not prematurely remove .theme-switching');
    assert.equal(themeCheck.afterDoubleRafSwitching, false, 'Double rAF must remove .theme-switching');
    assert.equal(themeCheck.finalRapidTheme, 'light', 'Final rapid switch theme must persist after double rAF');
    assert.equal(themeCheck.hostMsgExtraInvalidations, 0, 'Same-theme systemThemeChanged must hit idempotent early-return');
    assert.equal(themeCheck.stillSwitchingBeforeSync, true, 'Residual .theme-switching present before sync+force');
    assert.equal(themeCheck.clearedAfterSyncForce, true, 'sync:true + force:true must synchronously clear .theme-switching');

    assert.equal(errors.length, 0, 'Unexpected page errors: ' + errors.join('\n'));
    console.log('PASS ux-perf-optimizations.cjs', perfCheck, themeCheck);
  } finally {
    await browser.close();
  }
})().catch(err => {
  console.error(err);
  process.exit(1);
});
