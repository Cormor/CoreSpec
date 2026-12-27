// Slice D verification: multi-match rule editor/display, afterburner CPU temp label,
// physical disk clustering & toggle persistence, and compact permanent-rules header.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    page.setDefaultTimeout(5000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));

    await loadUI(page, true, true, false);
    await page.evaluate(() => {
      const gov = {
        config: {
          masterEnabled: true,
          recalibrateAffinity: false,
          proBalance: {
            enabled: false, excludeForeground: true, cpuTotalThresholdPct: 80, processCpuThresholdPct: 10,
            triggerHoldSec: 3, restoreTotalThresholdPct: 60, restoreHoldSec: 5, cooldownSec: 15,
            excludeServices: true, action: 'below_normal'
          },
          smartTrim: { enabled: false, excludeForeground: true, ramThresholdPct: 85, minWorkingSetMb: 512, cooldownMin: 10 },
          performanceMode: { enabled: false, targetPlanGuid: null },
          rules: [
            {
              id: 'r-multi',
              pattern: 'GameMain.exe',
              matchMode: 'name',
              extraMatches: [{ matchMode: 'name', pattern: 'GameLauncher.exe' }],
              enabled: true,
              cpuPriority: 3
            },
            {
              id: 'r-single',
              pattern: 'OtherApp.exe',
              matchMode: 'name',
              enabled: true
            }
          ],
          cpuLimiterRules: [],
          watchdogRules: []
        },
        summary: {},
        powerPlans: []
      };
      window.__gov = gov;
      fixture['governance.getState'] = { data: gov };
      fixture['process.ruleTargets'] = { data: [] };
      fixture['governance.upsertRule'] = { data: gov };
      fixture['workspace.save'] = { data: { saved: true } };
      pushFrame(gov, 'governance.changed');

      const diskSample = {
        ...sample,
        cpu: {
          ...sample.cpu,
          packageTempC: 48,
          tempSource: 'afterburner',
          cores: (sample.cpu?.cores || []).map(c => ({ ...c, tempC: 45 }))
        },
        disk: {
          totalReadMbSec: 120.5,
          totalWriteMbSec: 45.2,
          totalIops: 2450,
          drives: [
            { name: 'C:', label: 'System', physicalDiskIndex: 0, readMbSec: 60, writeMbSec: 20, readIops: 800, writeIops: 300, avgLatencyMs: 0.4, queueDepth: 1.2, activePct: 18, totalGb: 500, freeGb: 200, tempC: 39, tempWarningC: 55, tempCriticalC: 70 },
            { name: 'F:', label: 'Games', physicalDiskIndex: 0, readMbSec: 40, writeMbSec: 10, readIops: 500, writeIops: 150, avgLatencyMs: 0.4, queueDepth: 1.2, activePct: 18, totalGb: 2000, freeGb: 900, tempC: 39, tempWarningC: 55, tempCriticalC: 70 },
            { name: 'W:', label: 'Work', physicalDiskIndex: 0, readMbSec: 0.5, writeMbSec: 0.2, readIops: 10, writeIops: 5, avgLatencyMs: 0.4, queueDepth: 1.2, activePct: 18, totalGb: 1500, freeGb: 1000, tempC: 39, tempWarningC: 55, tempCriticalC: 70 },
            { name: 'D:', label: 'Archive', physicalDiskIndex: 1, readMbSec: 20, writeMbSec: 15, readIops: 400, writeIops: 285, avgLatencyMs: 0.2, queueDepth: 0.5, activePct: 7, totalGb: 1000, freeGb: 600, tempC: 34, tempWarningC: 55, tempCriticalC: 70 }
          ],
          physicalDisks: [
            { diskIndex: 0, instanceName: '0 C: F: W:', model: 'WDS400T3X0C-00SJG0', driveLetters: ['C:', 'F:', 'W:'], readMbSec: 100.5, writeMbSec: 30.2, readIops: 1310, writeIops: 455, avgLatencyMs: 0.42, queueDepth: 1.25, activePct: 18, totalGb: 4000, freeGb: 2100, tempC: 39, tempWarningC: 55, tempCriticalC: 70 },
            { diskIndex: 1, instanceName: '1 D:', model: 'Samsung SSD 990 PRO 1TB', driveLetters: ['D:'], readMbSec: 20, writeMbSec: 15, readIops: 400, writeIops: 285, avgLatencyMs: 0.21, queueDepth: 0.5, activePct: 7, totalGb: 1000, freeGb: 600, tempC: 34, tempWarningC: 55, tempCriticalC: 70 }
          ]
        }
      };
      window.diskSample = diskSample;
      fixture['view.state'] = { data: diskSample };
      pushFrame(diskSample);
    });

    const $ = s => page.locator(s);

    // 1. Governance: compact permanent-rules header + #govAdminNote toggle + multi-match display & search
    await $('.nav-item[data-view=governance]').click();
    await $('[data-gov-tab=rules]').click();
    await $('#govRulesTable').waitFor();

    // Compact admin note single-line by default, expands on click
    const adminNote = $('#govAdminNote');
    const collapsedHeight = await adminNote.evaluate(el => el.getBoundingClientRect().height);
    assert.ok(collapsedHeight <= 34, `expected compact single-line #govAdminNote, got ${collapsedHeight}px`);
    assert.equal(await adminNote.getAttribute('data-tone'), 'info');
    assert.match(await adminNote.innerText(), /管理员身份运行时.*反作弊.*用户目录/s);
    await adminNote.click();
    assert.ok(await adminNote.evaluate(el => el.classList.contains('is-expanded')), 'click expands #govAdminNote');
    await adminNote.click();
    assert.ok(await adminNote.evaluate(el => !el.classList.contains('is-expanded')), 'second click collapses #govAdminNote');

    // Reclaimed vertical height: #govRulesScroll should be tall (> 450px at 900px viewport)
    const rulesScrollHeight = await $('#govRulesScroll').evaluate(el => el.getBoundingClientRect().height);
    assert.ok(rulesScrollHeight >= 450, `expected taller #govRulesScroll, got ${rulesScrollHeight}px`);

    // Rule priority info-tip is visibly mounted
    assert.equal(await $('#govRulePriorityTip .info-tip[data-info="gov.rulePriority"]').count(), 1);

    // +1 badge shown in pattern column for r-multi with tooltip listing extra pattern
    const multiBadge = $('#govRulesBody tr[data-rule-id="r-multi"] .gov-extra-count');
    assert.equal(await multiBadge.textContent(), '+1');
    assert.match((await multiBadge.getAttribute('title')) || '', /GameLauncher\.exe/);

    // Searching by extra match pattern hits the rule
    await $('#govRuleSearch').fill('gamelauncher');
    assert.equal(await $('#govRulesBody tr[data-rule-id="r-multi"]').count(), 1);
    assert.equal(await $('#govRulesBody tr[data-rule-id="r-single"]').count(), 0);
    await $('#govRuleSearch').fill('');

    // Multi-match rule editor: add, duplicate dedup, remove, catch-all blocks forceScope
    await $('[data-new-rule=Rule]').click();
    await $('.re-target-input').waitFor();
    await $('.re-target-input').fill('Alpha.exe');

    await $('#govAddExtraMatchBtn').click();
    await $('#govExtraMatchesList .gov-extra-mode').nth(0).click();
    await page.getByRole('option', { name: '通配符' }).click();
    await $('#govExtraMatchesList .gov-extra-pattern').nth(0).fill('*');

    // forceScope must be blocked when an EXTRA match is catch-all '*'
    const forceSwitch = $('#govEditor').getByRole('switch', { name: '强制启用' });
    assert.ok(await forceSwitch.isDisabled(), 'forceScope must be disabled when extra match is catch-all');

    // Add duplicate & removable row
    await $('#govAddExtraMatchBtn').click();
    await $('#govExtraMatchesList .gov-extra-pattern').nth(1).fill('Alpha.exe');
    await $('#govAddExtraMatchBtn').click();
    await $('#govExtraMatchesList .gov-extra-pattern').nth(2).fill('Helper.exe');
    // Fix row 0 from '*' to valid extra pattern
    await $('#govExtraMatchesList .gov-extra-mode').nth(0).click();
    await page.getByRole('option', { name: '同名程序' }).click();
    await $('#govExtraMatchesList .gov-extra-pattern').nth(0).fill('Beta.exe');
    assert.ok(await forceSwitch.isEnabled(), 'forceScope re-enabled once extra catch-all is removed');
    // Add one extra row then remove it
    await $('#govAddExtraMatchBtn').click();
    await $('#govExtraMatchesList .gov-extra-pattern').nth(3).fill('RemoveMe.exe');
    await $('#govExtraMatchesList .gov-extra-remove').nth(3).click();
    assert.equal(await $('#govExtraMatchesList .gov-extra-row').count(), 3);

    await $('#govSubmit').click();
    await page.waitForFunction(() => sent.some(m => m.cmd === 'governance.upsertRule'));
    const savedRule = await page.evaluate(() => sent.filter(m => m.cmd === 'governance.upsertRule').at(-1).payload.rule);
    assert.deepEqual(savedRule.extraMatches, [
      { matchMode: 'name', pattern: 'Beta.exe' },
      { matchMode: 'name', pattern: 'Helper.exe' }
    ], 'deduplicates exact duplicate matching primary rule');

    // 2. Hardware view: afterburner CPU temp label + physical disk clustering
    await $('.nav-item[data-view=hardware]').click();
    await $('#hwThermalSourceTag').waitFor();
    assert.match(await $('#hwThermalSourceTag').textContent(), /MSI Afterburner 共享内存/);

    // Overview physical disk clustering: 2 rows (Disk 0 collapsed + Disk 1 single)
    await $('#hwDiskOverviewBody tr').first().waitFor();
    assert.equal(await $('#hwDiskOverviewBody tr').count(), 2);
    assert.match(await $('#hwDiskOverviewBody tr').nth(0).textContent(), /Disk 0.*C: F: W:/);
    assert.equal(await $('#hwDiskOverviewBody tr').nth(0).locator('.hw-disk-expand-btn').count(), 1);
    assert.equal(await $('#hwDiskOverviewBody tr').nth(1).locator('.hw-disk-expand-btn').count(), 0, 'single-partition disk has no chevron');

    // Expand Disk 0 -> 2 + 3 = 5 rows with 同盘 label on shared cols
    await $('#hwDiskOverviewBody tr').nth(0).locator('.hw-disk-expand-btn').click();
    assert.equal(await $('#hwDiskOverviewBody tr').count(), 5);
    assert.match(await $('#hwDiskOverviewBody tr.hw-disk-child-row').nth(0).textContent(), /同盘/);

    // Switch to full disk tab: counter + collapsed/expanded sync
    await $('#hwSubTabSeg [data-hw-tab=disk]').click();
    await $('#hwDiskTableBody tr').first().waitFor();
    assert.match(await $('#hwDiskCount').textContent(), /2 块物理盘 · 4 个盘符/);
    assert.equal(await $('#hwDiskTableBody tr').count(), 5, 'expanded state persists between overview and full table');
    assert.match(await $('#hwDiskTableBody tr.hw-disk-child-row').nth(0).textContent(), /同盘/);

    // Toggle to 按盘符: 4 flat rows with 盘0 tag, persists workspace.diskViewMode, AND switcher X coordinate MUST NOT jump!
    const segBoxBefore = await $('#hwDiskViewModeSeg').boundingBox();
    await $('#hwDiskViewModeSeg [data-disk-mode=logical]').click();
    await page.waitForFunction(() => sent.some(m => m.cmd === 'workspace.save' && m.payload?.diskViewMode === 'logical'));
    const segBoxAfter = await $('#hwDiskViewModeSeg').boundingBox();
    assert.ok(Math.abs(segBoxAfter.x - segBoxBefore.x) <= 0.5 && Math.abs(segBoxAfter.width - segBoxBefore.width) <= 0.5,
      `#hwDiskViewModeSeg must stay anchored when #hwDiskCount changes width (before=${JSON.stringify(segBoxBefore)}, after=${JSON.stringify(segBoxAfter)})`);
    assert.equal(await $('#hwDiskTableBody tr').count(), 4);
    assert.match(await $('#hwDiskTableBody tr').nth(0).textContent(), /盘0/);
    assert.equal(await $('#hwDiskTableBody tr.hw-disk-child-row').count(), 0);
    assert.match(await $('#hwDiskCount').textContent(), /4 个活动盘符/);

    // Toggle back to 按物理盘 & verify unmapped logical drive (e.g. dynamic/spanned X:) is still shown
    await $('#hwDiskViewModeSeg [data-disk-mode=physical]').click();
    await page.waitForFunction(() => sent.some(m => m.cmd === 'workspace.save' && m.payload?.diskViewMode === 'physical'));
    assert.match(await $('#hwDiskCount').textContent(), /2 块物理盘 · 4 个盘符/);

    await page.evaluate(() => {
      const next = structuredClone(window.diskSample);
      next.disk.drives.push({
        name: 'X:', label: '动态卷', readMbSec: 3, writeMbSec: 1, readIops: 20, writeIops: 10,
        avgLatencyMs: 0.9, queueDepth: 0.1, activePct: 5, totalGb: 500, freeGb: 250,
        tempC: null, tempStatus: 'unsupported', physicalDiskIndex: null, physicalDiskName: ''
      });
      pushFrame(next);
    });
    await page.waitForFunction(() => document.querySelector('#hwDiskTableBody')?.textContent?.includes('X:'));
    assert.match(await $('#hwDiskCount').textContent(), /2 块物理盘 · 5 个盘符/);

    // Verify force-enable pinned derive clears extraMatches (no silent scope expansion / catch-all failure)
    await page.locator('[data-view=governance]').click();
    await page.locator('[data-gov-tab=rules]').click();
    await page.evaluate(() => {
      const mmRule = {
        id: 'r-mm-force', enabled: true, matchMode: 'path', pattern: 'C:\\Games\\A.exe',
        extraMatches: [{ matchMode: 'wildcard', pattern: '*' }],
        cpuPriority: 'high', affinityMask: '0x3', affinityGroup: 0, forceScope: false
      };
      const g = structuredClone(window.__gov);
      g.config.rules = [mmRule];
      pushFrame(g, 'governance.changed');
      pushFrame({
        sampleSeq: 99, configRevision: 99, live: true, unavailableReason: null,
        byRule: {
          'r-mm-force': {
            ruleId: 'r-mm-force', rank: 1, totalMatchedCount: 1, truncatedCount: 0,
            statusCounts: { skipped_scope: 1 }, liveShadowedBy: [],
            instances: [{
              pid: 5555, createTime: '133000000000000000', name: 'Target.exe',
              exePath: 'C:\\Program Files\\Target\\Target.exe', normalizedPath: 'C:/Program Files/Target/Target.exe',
              status: 'skipped_scope', statusLabel: '范围跳过', detail: '其他账户',
              isProtected: false, scopeCode: 'SCOPE_OTHER_USER', deniedActions: []
            }]
          }
        },
        byProcess: {}, byProcessComplete: false
      }, 'governance.observationChanged');
    });
    const mmRow = page.locator('#govRulesBody tr[data-rule-id="r-mm-force"]');
    await mmRow.locator('.gov-hit-toggle').click();
    await mmRow.locator('.gov-inst-force').click();
    await page.locator('.portal-menu.gov-menu').getByRole('menuitem', { name: /仅为此路径置顶强制规则/ }).click();
    await page.waitForFunction(() => sent.some(m => m.cmd === 'governance.upsertRule' && m.payload?.rule?.pattern === 'C:\\Program Files\\Target\\Target.exe'));
    const derivedPayload = await page.evaluate(() => sent.find(m => m.cmd === 'governance.upsertRule' && m.payload?.rule?.pattern === 'C:\\Program Files\\Target\\Target.exe')?.payload?.rule);
    assert.equal(derivedPayload.forceScope, true);
    assert.deepEqual(derivedPayload.extraMatches, [], 'Pinned force-derived rule must clear extraMatches');

    // Verify stale physicalDisks are never resurrected when current frame clears them to null/[]
    const liveMergeOk = await page.evaluate(() => {
      const LiveSamples = window.CoreSpecLiveSamples;
      if (typeof LiveSamples !== 'function') return false;
      const inst = new LiveSamples();
      const oldFull = { frameSeq: 1, disk: { drives: [{ name: 'C:', totalGb: 100 }], physicalDisks: [{ diskIndex: 0, readMbSec: 99, driveLetters: ['C:'] }] }, detailsOmitted: false };
      const clearedFast = { frameSeq: 2, disk: { drives: [], physicalDisks: null }, detailsOmitted: false };
      const merged = inst.full(clearedFast, oldFull, 1);
      return merged?.disk?.physicalDisks === null;
    });
    assert.equal(liveMergeOk, true, 'Must not resurrect stale physicalDisks from older full frame');

    // Verify no JS runtime errors
    assert.deepEqual(errors, []);
    console.log('Slice D tests passed: multi-match rules, afterburner CPU temp label, physical disk clustering & compact rules header');
  } finally {
    await browser.close();
  }
})().catch(err => {
  console.error(err);
  process.exitCode = 1;
});
