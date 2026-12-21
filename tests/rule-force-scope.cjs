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

    // 1. Verify catch-all parity & FORCEABLE_SCOPES
    const checks = await page.evaluate(() => {
      const OBS = window.CoreSpecGovObservation;
      return {
        wcStar: OBS.isCatchAllRule({ matchMode: 'wildcard', pattern: '*' }),
        wcDouble: OBS.isCatchAllRule({ matchMode: 'wildcard', pattern: '**' }),
        wcDoubleDot: OBS.isCatchAllRule({ matchMode: 'wildcard', pattern: '**.*' }),
        pgSlash: OBS.isCatchAllRule({ matchMode: 'path_glob', pattern: '**/*' }),
        pgDot: OBS.isCatchAllRule({ matchMode: 'path_glob', pattern: '*.*' }),
        pgSpecific: OBS.isCatchAllRule({ matchMode: 'path_glob', pattern: '/AntiCheatExpert/SGuard/' }),
        forceOtherUser: OBS.FORCEABLE_SCOPES.has('SCOPE_OTHER_USER'),
        forceElevated: OBS.FORCEABLE_SCOPES.has('SCOPE_ELEVATED'),
        forceOtherSession: OBS.FORCEABLE_SCOPES.has('SCOPE_OTHER_SESSION'),
        forceDenied: OBS.FORCEABLE_SCOPES.has('SCOPE_DENIED'),
        forceNeedsAdmin: OBS.FORCEABLE_SCOPES.has('SCOPE_NEEDS_ADMIN'),
        forceCritical: OBS.FORCEABLE_SCOPES.has('SCOPE_CRITICAL')
      };
    });
    assert.deepEqual(checks, {
      wcStar: true, wcDouble: true, wcDoubleDot: true, pgSlash: true, pgDot: true, pgSpecific: false,
      forceOtherUser: true, forceElevated: true, forceOtherSession: true, forceDenied: true,
      forceNeedsAdmin: false, forceCritical: false
    });

    // 2. Unit checks on renderExpandedInstances button visibility & states
    const renderChecks = await page.evaluate(() => {
      const OBS = window.CoreSpecGovObservation;
      const run = (rule, inst, extra = {}) => {
        const host = document.createElement('div');
        let clicked = false;
        OBS.renderExpandedInstances(host, {
          rule,
          kind: 'Rule',
          obs: { instances: [inst], totalMatchedCount: 1, truncatedCount: 0 },
          live: true,
          onForceEnable: extra.onForceEnable === null ? null : () => { clicked = true; },
          ...extra
        });
        const btn = host.querySelector('.gov-inst-force');
        const didClick = (() => { if (btn && !btn.disabled) { btn.click(); return clicked; } return false; })();
        return { text: btn?.textContent || null, disabled: Boolean(btn?.disabled), clicked: didClick };
      };
      const baseRule = { id: 'r1', matchMode: 'path_glob', pattern: '/AntiCheatExpert/SGuard/', forceScope: false, passThrough: false };
      const otherUserInst = { pid: 103400, createTime: '1', name: 'SGuard64.exe', exePath: 'C:/Program Files/AntiCheatExpert/SGuard/x64/SGuard64.exe', status: 'skipped_scope', scopeCode: 'SCOPE_OTHER_USER', isProtected: false };
      return {
        forceable: run(baseRule, otherUserInst),
        alreadyForced: run({ ...baseRule, forceScope: true }, { ...otherUserInst, scopeCode: 'SCOPE_DENIED' }),
        needsAdmin: run(baseRule, { ...otherUserInst, scopeCode: 'SCOPE_NEEDS_ADMIN' }),
        protectedInst: run(baseRule, { ...otherUserInst, isProtected: true }),
        readOnly: run(baseRule, otherUserInst, { onForceEnable: null }),
        replay: run(baseRule, otherUserInst, { isReplay: true })
      };
    });
    assert.deepEqual(renderChecks.forceable, { text: '强制启用', disabled: false, clicked: true });
    assert.deepEqual(renderChecks.alreadyForced, { text: '已强制启用', disabled: true, clicked: false });
    assert.equal(renderChecks.needsAdmin.text, null);
    assert.equal(renderChecks.protectedInst.text, null);
    assert.equal(renderChecks.readOnly.text, null);
    assert.equal(renderChecks.replay.text, null);

    // 3. Full UI E2E via fixture pushFrame
    await page.evaluate(() => {
      const cfg = {
        version: 1, masterEnabled: true, recalibrateAffinity: false,
        proBalance: { enabled: false }, smartTrim: { enabled: false }, performanceMode: { enabled: false },
        rules: [
          {
            id: 'r-ace', enabled: true, matchMode: 'path_glob', pattern: '/AntiCheatExpert/SGuard/',
            cpuPriority: 'below_normal', gpuPriority: 1, keepRunning: true, keepRunningPath: 'C:/Other/keep.exe',
            forceScope: false, passThrough: false, note: 'ACE'
          },
          {
            id: 'r-catchall', enabled: true, matchMode: 'wildcard', pattern: '*',
            cpuPriority: 'normal', gpuPriority: 2, forceScope: false, passThrough: false, note: '兜底'
          }
        ],
        cpuLimiterRules: [], watchdogRules: []
      };
      const obs = {
        configRevision: 1, sampleSeq: 10, timestampMs: Date.now(), live: true, reason: '', masterEnabled: true,
        summaryCounts: { matchedInstances: 2, appliedInstances: 0, skippedInstances: 2 },
        performanceTriggers: [],
        byRule: {
          'r-ace': {
            ruleId: 'r-ace', kind: 'Rule', rank: 1, enabled: true, quarantined: false, regexTimeoutTripped: false,
            totalMatchedCount: 1, effectiveCount: 0, skippedCount: 1, shadowedCount: 0, truncatedCount: 0,
            liveShadowedBy: [],
            instances: [{
              pid: 103400, createTime: '900', name: 'SGuard64.exe',
              exePath: 'C:\\Program Files\\AntiCheatExpert\\SGuard\\x64\\SGuard64.exe',
              normalizedPath: 'C:/Program Files/AntiCheatExpert/SGuard/x64/SGuard64.exe',
              matchSpan: [16, 24], status: 'skipped_scope', statusLabel: '范围跳过',
              detail: '目标属于其他用户或系统账户，超出自动治理范围；此实例不再重试',
              isProtected: false, scopeCode: 'SCOPE_OTHER_USER', deniedActions: []
            }]
          },
          'r-catchall': {
            ruleId: 'r-catchall', kind: 'Rule', rank: 2, enabled: true, quarantined: false, regexTimeoutTripped: false,
            totalMatchedCount: 1, effectiveCount: 0, skippedCount: 1, shadowedCount: 0, truncatedCount: 0,
            liveShadowedBy: [],
            instances: [{
              pid: 200100, createTime: '901', name: 'audiodg.exe',
              exePath: 'C:\\Windows\\System32\\audiodg.exe',
              normalizedPath: 'C:/Windows/System32/audiodg.exe',
              matchSpan: [0, 31], status: 'skipped_scope', statusLabel: '范围跳过',
              detail: '目标属于其他用户或系统账户，超出自动治理范围；此实例不再重试',
              isProtected: false, scopeCode: 'SCOPE_OTHER_USER', deniedActions: []
            }]
          }
        },
        byProcess: {}
      };
      const stateData = {
        config: cfg, summary: { masterEnabled: true, matchedInstances: 2, appliedInstances: 0, skippedInstances: 2 },
        loadIssues: [], readOnlyReason: null, backupCount: 0, powerPlans: [], logs: []
      };
      window.__forceUpserts = [];
      const origSend = window.chrome.webview.postMessage.bind(window.chrome.webview);
      window.chrome.webview.postMessage = raw => {
        const msg = typeof raw === 'string' ? JSON.parse(raw) : raw;
        if (msg.cmd === 'governance.upsertRule') {
          window.__forceUpserts.push(msg.payload);
          pushFrame(obs, 'governance.observationChanged');
          window.dispatchEvent(new MessageEvent('message', { data: null }));
        }
        return origSend(raw);
      };
      fixture['governance.getObservation'] = { data: obs };
      fixture['governance.upsertRule'] = { data: stateData };
      window.__obsForce = obs;
      pushFrame(stateData, 'governance.changed');
      pushFrame(obs, 'governance.observationChanged');
    });

    await page.click('.nav-item[data-view=governance]');
    await page.click('[data-gov-tab=rules]');
    await page.waitForSelector('#govRulesBody tr[data-rule-id="r-ace"]');

    // Expand broad rule r-ace and click Force Enable
    await page.locator('#govRulesBody tr[data-rule-id="r-ace"] .gov-hit-toggle').click();
    await page.locator('#govRulesBody tr[data-rule-id="r-ace"] .gov-inst-force').click();
    const menu = page.locator('.portal-menu.gov-menu');
    await menu.waitFor();
    const menuText = await menu.textContent();
    assert.match(menuText, /仅为此路径置顶强制规则/);
    assert.match(menuText, /对整条规则强制启用/);

    // Push a fresh observation update while menu is open -> menu MUST survive without tearing down
    await page.evaluate(() => {
      pushFrame({ ...window.__obsForce, sampleSeq: 11 }, 'governance.observationChanged');
    });
    assert.equal(await menu.isVisible(), true, 'Popup menu must survive live observation updates');

    // Click Cancel first -> zero upsertRule calls
    await menu.getByRole('menuitem', { name: '取消' }).click();
    assert.equal(await page.evaluate(() => window.__forceUpserts.length), 0);

    // Re-open and pick pinned path rule -> strips keepRunning mismatch & generates new id
    await page.locator('#govRulesBody tr[data-rule-id="r-ace"] .gov-inst-force').click();
    await page.locator('.portal-menu.gov-menu').getByRole('menuitem', { name: /仅为此路径置顶强制规则/ }).click();
    await page.waitForFunction(() => window.__forceUpserts.length === 1);
    const aceDerived = await page.evaluate(() => window.__forceUpserts[0]);
    assert.equal(aceDerived.insertBeforeRuleId, 'r-ace');
    assert.notEqual(aceDerived.rule.id, 'r-ace');
    assert.equal(aceDerived.rule.matchMode, 'path');
    assert.equal(aceDerived.rule.forceScope, true);
    assert.equal(aceDerived.rule.passThrough, false);
    assert.equal(aceDerived.rule.keepRunning, false);
    assert.equal(aceDerived.rule.keepRunningPath, '');
    assert.equal(aceDerived.rule.gpuPriority, 1);

    // Catch-all rule r-catchall with audiodg.exe -> MUST NOT show "对整条规则强制启用" and MUST clear gpuPriority
    await page.locator('#govRulesBody tr[data-rule-id="r-catchall"] .gov-hit-toggle').click();
    await page.locator('#govRulesBody tr[data-rule-id="r-catchall"] .gov-inst-force').click();
    const menu2 = page.locator('.portal-menu.gov-menu');
    await menu2.waitFor();
    assert.doesNotMatch(await menu2.textContent(), /对整条规则强制启用/);
    await menu2.getByRole('menuitem', { name: /仅为此路径置顶强制规则/ }).click();
    await page.waitForFunction(() => window.__forceUpserts.length === 2);
    const audioDerived = await page.evaluate(() => window.__forceUpserts[1]);
    assert.equal(audioDerived.insertBeforeRuleId, 'r-catchall');
    assert.equal(audioDerived.rule.forceScope, true);
    assert.equal(audioDerived.rule.gpuPriority, null, 'audiodg.exe derived rule must clear gpuPriority');

    // 4. Rule editor: forceScope switch disabled & cleared for catch-all and passThrough
    await page.locator('#govRulesBody tr[data-rule-id="r-catchall"]').getByRole('button', { name: '编辑' }).click();
    await page.waitForSelector('#govEditor .gov-switch-bar');
    const forceSwitch = page.locator('#govEditor button', { hasText: '强制启用' });
    assert.equal(await forceSwitch.isDisabled(), true, 'Catch-all rule editor must disable ForceScope');
    await page.click('#govCancel');

    await page.locator('#govRulesBody tr[data-rule-id="r-ace"]').getByRole('button', { name: '编辑' }).click();
    await page.waitForSelector('#govEditor .gov-switch-bar');
    const forceSwitch2 = page.locator('#govEditor button', { hasText: '强制启用' });
    assert.equal(await forceSwitch2.isDisabled(), false);
    await forceSwitch2.click();
    assert.equal(await forceSwitch2.getAttribute('aria-checked'), 'true');
    assert.match(await page.locator('#govEditor .gov-force-warn').textContent(), /强制启用/);
    // Retired passThrough toggle must no longer exist in the editor
    assert.equal(await page.locator('#govEditor button', { hasText: '不干预放行' }).count(), 0);

    assert.equal(errors.length, 0, 'Unexpected page errors: ' + errors.join('\n'));
    console.log('PASS rule-force-scope.cjs');
  } finally {
    await browser.close();
  }
})().catch(err => {
  console.error(err);
  process.exit(1);
});
