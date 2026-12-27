// Rule workflow: directory match, expandable match list (C03), shadowing warning + move-above,
// per-rule recalibrate override, passThrough/note, affinity cluster labels, and clone.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    page.setDefaultTimeout(6000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));

    const topo = {
      cores: [
        { logicalIndex: 0, logicalProcessorIndex: 0, group: 0, coreIndex: 0, cluster: 'P', cpuSetId: 101, label: 'P0' },
        { logicalIndex: 1, logicalProcessorIndex: 1, group: 0, coreIndex: 1, cluster: 'P', cpuSetId: 102, label: 'P1' },
        { logicalIndex: 2, logicalProcessorIndex: 2, group: 0, coreIndex: 2, cluster: 'E', cpuSetId: 103, label: 'E0' },
        { logicalIndex: 3, logicalProcessorIndex: 3, group: 0, coreIndex: 3, cluster: 'E', cpuSetId: 104, label: 'E1' }
      ],
      logicalCoreCount: 4, physicalCoreCount: 4, isHeterogeneous: true
    };
    await loadUI(page, true, true, false, { sample: { cpu: topo } });
    await page.evaluate(topology => {
      window.topoForTest = topology;
      pushFrame({ ...sample, cpu: { ...sample.cpu, ...topology }, processes: [
        { ...sample.processes[0], key: '100:1', pid: 100, createTime: '1', name: 'GameA.exe', exePath: 'D:\\Games\\A\\GameA.exe', isCritical: false, isSelfOrOwned: false, riskLevel: 'L0' },
        { ...sample.processes[0], key: '101:2', pid: 101, createTime: '2', name: 'GameB.exe', exePath: 'D:\\Games\\Sub\\GameB.exe', isCritical: false, isSelfOrOwned: false, riskLevel: 'L0' },
        { ...sample.processes[0], key: '102:3', pid: 102, createTime: '3', name: 'GameSibling.exe', exePath: 'D:\\Games2\\GameSibling.exe', isCritical: false, isSelfOrOwned: false, riskLevel: 'L0' },
        { ...sample.processes[0], key: '103:4', pid: 103, createTime: '4', name: 'explorer.exe', exePath: 'C:\\Windows\\explorer.exe', isCritical: false, isSelfOrOwned: false, riskLevel: 'L1' }
      ] });
      const rules = [
        { id: 'r-star', enabled: true, pattern: '*', matchMode: 'wildcard', affinityMask: '0xc', affinityGroup: 0, cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [], note: '全局兜底' },
        { id: 'r-game', enabled: true, pattern: 'GameA.exe', matchMode: 'name', affinityMask: '0x3', affinityGroup: 0, cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [], recalibrateAffinity: true, note: '主力游戏' }
      ];
      const mkState = list => ({
        config: {
          masterEnabled: true, recalibrateAffinity: false,
          proBalance: { enabled: false, excludeForeground: true, cpuTotalThresholdPct: 80, processCpuThresholdPct: 10, triggerHoldSec: 3, restoreTotalThresholdPct: 60, restoreHoldSec: 5, cooldownSec: 15, excludeServices: true, action: 'below_normal' },
          smartTrim: { enabled: false, excludeForeground: true, ramThresholdPct: 85, minWorkingSetMb: 512, cooldownMin: 10 },
          performanceMode: { enabled: false, targetPlanGuid: null },
          rules: list, cpuLimiterRules: [], watchdogRules: []
        },
        summary: { masterEnabled: true }, powerPlans: [], actionLog: []
      });
      window.currentRules = rules;
      fixture['governance.getState'] = { data: mkState(rules) };
      fixture['process.ruleTargets'] = {
        data: [
          { pid: 100, createTime: '1', name: 'GameA.exe', exePath: 'D:\\Games\\A\\GameA.exe', isSelfOrOwned: false, isCritical: false, riskLevel: 'L0' },
          { pid: 101, createTime: '2', name: 'GameB.exe', exePath: 'D:\\Games\\Sub\\GameB.exe', isSelfOrOwned: false, isCritical: false, riskLevel: 'L0' },
          { pid: 102, createTime: '3', name: 'GameSibling.exe', exePath: 'D:\\Games2\\GameSibling.exe', isSelfOrOwned: false, isCritical: false, riskLevel: 'L0' },
          { pid: 103, createTime: '4', name: 'explorer.exe', exePath: 'C:\\Windows\\explorer.exe', isSelfOrOwned: false, isCritical: false, riskLevel: 'L1' }
        ]
      };
      fixture['dialog.pickFolder'] = { data: { canceled: false, path: 'D:\\Games' } };
      fixture['governance.reorderRules'] = { data: mkState([rules[1], rules[0]]) };
      fixture['governance.upsertRule'] = { data: mkState([rules[1], rules[0]]) };
      pushFrame(mkState(rules), 'governance.changed');
    }, topo);

    // 1. Rules table: primary rule name + pure pattern subline, readable affinity cluster label, hit count, named shadowing warning + move-above button.
    await page.locator('.nav-item[data-view=governance]').click();
    await page.locator('[data-gov-tab=rules]').click();
    await page.locator('#govRulesBody tr').first().waitFor();

    const titles = await page.locator('#govRulesBody tr td:nth-child(2) .gov-rule-title').allTextContents();
    const patterns = await page.locator('#govRulesBody tr td:nth-child(2) .gov-rule-sub').allTextContents();
    assert.deepEqual(titles, ['全局兜底', '主力游戏'], 'primary rule title must show rule name');
    assert.deepEqual(patterns, ['*', 'GameA.exe'], 'pattern subline text must stay pure');

    const gameRowText = await page.locator('#govRulesBody tr').nth(1).textContent();
    assert.match(gameRowText, /仅 P 核/);
    assert.match(gameRowText, /运行中校准：开/);
    assert.match(gameRowText, /主力游戏/);
    assert.match(gameRowText, /当前命中 1 实例/);
    assert.match(gameRowText, /被第 1 条「全局兜底」遮蔽（命中即停）/);

    // Click "移至其上方" opens confirmation dialog (explicitly required by user), then confirms moving GameA.exe above *.
    await page.locator('#govRulesBody .gov-shadow-btn').click();
    await page.locator('.portal-menu.gov-menu').getByRole('menuitem', { name: '确认移动' }).click();
    await page.waitForFunction(() => document.querySelectorAll('#govRulesBody .gov-shadow-btn').length === 0);
    const reorderedPatterns = await page.locator('#govRulesBody tr td:nth-child(2) .gov-rule-sub').allTextContents();
    assert.deepEqual(reorderedPatterns, ['GameA.exe', '*']);

    // 2. New rule editor: dir match via pickFolder, expandable match list (C03), boundary excludes D:\Games2, no draft side effect.
    await page.locator('[data-new-rule=Rule]').click();
    await page.locator('.re-target-input').waitFor();
    await page.locator('.re-mode-seg button', { hasText: '目录下程序' }).click();
    const browseBtn = page.locator('.re-browse-btn');
    assert.equal(await browseBtn.textContent(), '浏览文件夹…');
    await browseBtn.click();
    await page.waitForFunction(() => document.querySelector('.re-target-input').value === 'D:\\Games');

    // Preview pill should match 2 instances (GameA + GameB), NOT D:\Games2\GameSibling.exe.
    assert.match(await page.locator('.re-preview-pill').textContent(), /命中 2 个可执行实例/);
    const expandBtn = page.locator('.re-matches-toggle');
    await expandBtn.waitFor();
    assert.equal(await expandBtn.getAttribute('aria-expanded'), 'false');
    await expandBtn.click();
    assert.equal(await expandBtn.getAttribute('aria-expanded'), 'true');
    const panelText = await page.locator('.re-matches-panel').textContent();
    assert.match(panelText, /GameA\.exe/);
    assert.match(panelText, /GameB\.exe/);
    assert.doesNotMatch(panelText, /GameSibling\.exe/);

    // Wildcard "*" shows both actionable and protected groups cleanly.
    await page.locator('.re-target-input').fill('*');
    await page.locator('.re-target-input').dispatchEvent('input');
    await page.waitForFunction(() => document.querySelector('.re-matches-panel').textContent.includes('explorer.exe'));
    const allText = await page.locator('.re-matches-panel').textContent();
    assert.match(allText, /将会生效/);
    assert.match(allText, /受保护将跳过/);
    assert.match(allText, /explorer\.exe/);

    // Switch back to dir, save empty whitelist rule + note (no passThrough toggle exists!).
    await page.locator('.re-mode-seg button', { hasText: '目录下程序' }).click();
    await page.locator('.re-target-input').fill('D:\\Games');
    await page.locator('.re-target-input').dispatchEvent('input');
    assert.equal(await page.locator('#govEditor').getByRole('switch', { name: '不干预放行' }).count(), 0);
    await page.locator('#govEditor input[name="note"]').fill('游戏目录白名单');
    await page.locator('#govSubmit').click();
    await page.waitForFunction(() => document.getElementById('govEditor').hidden);

    const savedRule = await page.evaluate(() => sent.filter(m => m.cmd === 'governance.upsertRule').at(-1)?.payload?.rule);
    assert.equal(savedRule.matchMode, 'dir');
    assert.equal(savedRule.pattern, 'D:\\Games');
    assert.equal('passThrough' in savedRule, false);
    assert.equal(savedRule.note, '游戏目录白名单');

    // 3. Clone button opens new editor with copied settings and blank pattern.
    await page.locator('#govRulesBody .gov-clone').first().click();
    await page.locator('.re-target-input').waitFor();
    assert.equal(await page.locator('.re-target-input').inputValue(), '');
    assert.equal(await page.locator('#govEditor input[name="note"]').inputValue(), '主力游戏');
    await page.locator('#govCancel').click();

    assert.deepEqual(errors, []);
    console.log('Rule workflow: dir match, C03 match list, shadowing move-above, passThrough, note, clone passed.');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
