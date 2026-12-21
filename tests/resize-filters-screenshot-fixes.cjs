// Verifies Items 3, 5, 6, 7 & UI rounding integration across viewports and mode transitions.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');
const { studio } = require('../scripts/capture-previews.cjs');

(async () => {
  const browser = await chromium.launch({ args: ['--disable-gpu'] });
  const errors = [];
  try {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    page.setDefaultTimeout(6000);
    page.on('pageerror', e => errors.push(e.stack));

    const demo = studio('dark');
    demo.ready.settings.overviewHeaderMode = 'standard';
    demo.ready.settings.workspace = { railCollapsed: false, activeView: 'overview' };
    demo.sample.memory.inversionCount = 8;
    demo.sample.memory.topInversionRatio = 120.7;
    demo.sample.cpu.isrPct = 0.7;
    await loadUI(page, false, true, false, demo);
    await page.waitForFunction(() => document.getElementById('canvasCore3D')?.dataset.renderMode === '3d');

    // 1. Item 5: Filter pills stay expanded when horizontal space genuinely exists; no huge empty gap before collapsing.
    for (const width of [1920, 1600, 1440, 1280, 1200, 1140, 1120, 1024]) {
      await page.setViewportSize({ width, height: 820 });
      await page.waitForTimeout(110);
      const pillInfo = await page.evaluate(() => {
        const toolbar = document.querySelector('.deck-toolbar');
        const pills = [...document.querySelectorAll('#categoryPills .pill-chip[data-cat]')];
        const visible = pills.filter(b => !b.hidden && b.offsetWidth > 0).map(b => b.dataset.cat);
        const hidden = pills.filter(b => b.hidden).map(b => b.dataset.cat);
        const moreBtn = document.getElementById('btnMoreFilters');
        const searchW = document.querySelector('.deck-search-wrap')?.getBoundingClientRect().width || 0;
        const rightW = document.querySelector('.deck-toolbar-right')?.getBoundingClientRect().width || 0;
        const pillsRight = document.getElementById('categoryPills')?.getBoundingClientRect().right || 0;
        const rightLeft = document.querySelector('.deck-toolbar-right')?.getBoundingClientRect().left || 0;
        const emptyGap = Math.max(0, rightLeft - pillsRight);
        return {
          width: window.innerWidth,
          overflow: toolbar.scrollWidth > toolbar.clientWidth + 1,
          visible,
          hidden,
          moreHidden: moreBtn.hidden,
          emptyGap: Math.round(emptyGap),
          searchW: Math.round(searchW),
          rightW: Math.round(rightW)
        };
      });
      assert.equal(pillInfo.overflow, false, `toolbar overflow at ${width}: ${JSON.stringify(pillInfo)}`);
      assert.equal(pillInfo.hidden.length > 0, !pillInfo.moreHidden, `moreBtn mismatch at ${width}`);
      if (width >= 1120) {
        assert.equal(pillInfo.hidden.length, 0, `expected all pills visible at ${width}: ${JSON.stringify(pillInfo)}`);
      } else if (pillInfo.hidden.length > 0) {
        // Must never leave a huge (>120px) empty gap while collapsing pills.
        assert.ok(pillInfo.emptyGap < 120, `premature collapse at ${width}, emptyGap=${pillInfo.emptyGap}, hidden=${pillInfo.hidden}`);
      }
      console.log(`Item5 ${width}px: vis=${pillInfo.visible.length} hid=[${pillInfo.hidden}] gap=${pillInfo.emptyGap}px`);
    }

    // 2. Item 6: Drag-resize sweep + explicit mode switches always return cleanly to 3D lattice.
    const sweepWidths = [1920, 1440, 1280, 1120, 1024, 800, 600, 800, 1024, 1120, 1280, 1440, 1920];
    for (const width of sweepWidths) {
      await page.setViewportSize({ width, height: width <= 600 ? 520 : 820 });
      await page.waitForTimeout(130);
      const state3D = await page.evaluate(() => {
        const cvs = document.getElementById('canvasCore3D');
        const rect = cvs.getBoundingClientRect();
        return {
          renderMode: cvs.dataset.renderMode,
          w: Math.round(rect.width),
          h: Math.round(rect.height),
          resetHidden: document.getElementById('btnReset3D').hidden
        };
      });
      if (width >= 1000 && state3D.w >= 220 && state3D.h >= 130) {
        assert.equal(state3D.renderMode, '3d', `expected 3D at ${width}px (${state3D.w}x${state3D.h}), got ${state3D.renderMode}`);
        assert.equal(state3D.resetHidden, false, `btnReset3D should be visible in 3D at ${width}px`);
      }
    }

    // Explicit mode cycling: standard -> compact -> collapsed -> standard -> collapsed -> compact -> standard
    for (const mode of ['compact', 'collapsed', 'standard', 'collapsed', 'compact', 'standard']) {
      await page.evaluate(m => {
        const btn = document.querySelector(`#overviewHeaderModeSeg [data-header-mode="${m}"], #overviewCollapsedModeSeg [data-header-mode="${m}"]`);
        btn?.click();
      }, mode);
      await page.waitForTimeout(130);
      const info = await page.evaluate(() => {
        const view = document.getElementById('view-overview');
        const cvs = document.getElementById('canvasCore3D');
        return {
          headerMode: view.dataset.headerMode,
          renderMode: cvs.dataset.renderMode,
          resetHidden: document.getElementById('btnReset3D').hidden
        };
      });
      assert.equal(info.headerMode, mode);
      if (mode === 'standard') {
        assert.equal(info.renderMode, '3d', `failed to return to 3D after cycle to standard`);
        assert.equal(info.resetHidden, false);
      } else if (mode === 'compact') {
        assert.equal(info.renderMode, '2d');
        assert.equal(info.resetHidden, true);
      } else {
        assert.equal(info.resetHidden, true);
      }
    }
    console.log('Item6 resize sweep + mode cycles passed');

    // 3. Item 7: High virtual commit count (8) stays visible at 1000px+; no orphaned trailing · on wrapped #kpiCpuSub.
    await page.setViewportSize({ width: 1000, height: 820 });
    await page.waitForTimeout(130);
    const invText = await page.locator('#btnFilterInversion').textContent();
    assert.equal(invText, '高虚拟提交 (8)', `expected count intact at 1000px, got "${invText}"`);

    const cpuWrap = await page.evaluate(() => {
      const el = document.getElementById('kpiCpuSub');
      const items = [...el.querySelectorAll('.metric-item')];
      return {
        text: el.textContent,
        itemCount: items.length,
        hasOrphanSep: [...el.children].some(ch => ch.classList.contains('metric-sep')),
        overflowX: getComputedStyle(el).overflowX
      };
    });
    assert.equal(cpuWrap.hasOrphanSep, false, 'metric-sep must live inside .metric-item, never standalone flex item');
    assert.match(cpuWrap.text, / · 中断 0\.7%/, `spaced separator missing: ${cpuWrap.text}`);
    assert.equal(cpuWrap.overflowX, 'clip');
    console.log('Item7 high-commit badge + wrapped separator structure passed');

    // 4. Item 7: Empty state for core filter + category shows hint and quick-keep-core action.
    await page.locator('#categoryPills [data-cat="dev"]').click({ force: true });
    await page.focus('#canvasCore3D');
    await page.keyboard.press('Home');
    await page.keyboard.press('Enter');
    await page.evaluate(() => {
      pushFrame({ ...sample, processes: [], tail: { filteredMatchedCount: 0, processCount: 0 }, totalProcessCount: 585 });
    });
    await page.waitForSelector('#procEmptyHint:not([hidden])');
    const emptyInfo = await page.evaluate(() => ({
      msg: document.getElementById('procEmptyMessage').textContent,
      hint: document.getElementById('procEmptyHint').textContent,
      keepHidden: document.getElementById('btnKeepCoreOnly').hidden,
      keepText: document.getElementById('btnKeepCoreOnly').textContent
    }));
    assert.equal(emptyInfo.msg, '没有匹配的进程');
    assert.match(emptyInfo.hint, /开发/);
    assert.match(emptyInfo.hint, /候选/);
    assert.equal(emptyInfo.keepHidden, false);
    assert.match(emptyInfo.keepText, /仅看 .* 候选/);
    await page.locator('#btnKeepCoreOnly').click();
    await page.waitForFunction(() => {
      const last = sent.filter(x => x.cmd === 'view.state').at(-1)?.payload;
      return last && last.category === 'all' && last.coreFilterIndex === 0;
    });
    await page.evaluate(() => {
      pushFrame({ ...sample, processes: [], tail: { filteredMatchedCount: 0, processCount: 0 }, totalProcessCount: 585 });
    });
    await page.waitForFunction(() => document.getElementById('btnKeepCoreOnly').hidden);
    console.log('Item7 empty-state explanation + quick action passed');

    // 5. Item 3: Rapid open->close reversal of .gov-inst-panel continues smoothly from mid-expand progress (no snap to 1).
    await page.setViewportSize({ width: 1280, height: 820 });
    await page.locator('.nav-item[data-view="governance"]').click();
    await page.locator('button[data-gov-tab="rules"]').click();
    await page.evaluate(() => {
      const ctLive = '133700000000000001';
      const rule = {
        id: 'r-rev', enabled: true, matchMode: 'name', pattern: 'demo.exe', label: 'demo.exe',
        priorityClass: 'AboveNormal', priority: 'AboveNormal', actions: { priorityClass: 'AboveNormal' },
        createdAtMs: 1000, updatedAtMs: 1000
      };
      const stateData = {
        revision: 1, enabled: true, engineStatus: 'active', isElevated: true,
        config: { enabled: true, rules: [rule], limiters: [], watchdogs: [], proBalance: { enabled: false }, trimRules: [] },
        rules: [rule], limiters: [], watchdogs: [], backups: [], stats: {}
      };
      const obs = {
        seq: 10, revision: 1, timestampMs: Date.now(), isElevated: true,
        byRule: {
          'r-rev': {
            ruleId: 'r-rev', kind: 'Rule', rank: 1, enabled: true, quarantined: false, invalidReason: null, regexTimeoutTripped: false,
            totalMatchedCount: 1, effectiveCount: 1, skippedCount: 0, shadowedCount: 0, truncatedCount: 0,
            hollowShadowWarning: null, liveShadowedBy: [],
            instances: [{
              pid: 200, createTime: ctLive, name: 'demo.exe', exePath: 'C:\\Demo\\demo.exe', normalizedPath: 'C:/Demo/demo.exe',
              matchSpan: null, status: 'applied', statusLabel: '已生效', detail: '主调度生效',
              isProtected: false, scopeCode: null, deniedActions: [], winnerRuleId: null, winnerRank: null, winnerPattern: null,
              passThroughCut: false, conflictRuleId: null, conflictRank: null, metricText: 'CPU 50.0%', activeProgressBucket: 0
            }]
          }
        },
        byProcess: {}
      };
      fixture['governance.getState'] = { data: stateData };
      fixture['governance.getObservation'] = { data: obs };
      pushFrame(stateData, 'governance.changed');
      pushFrame(obs, 'governance.observationChanged');
    });
    await page.waitForSelector('#govRulesBody .gov-hit-toggle');
    // Spy on Disclosure.prototype.setExpanded to verify close reuses the live instance (no fresh instance starting at value=1).
    await page.evaluate(() => {
      window.__govCloseInstances = [];
      const proto = window.LixingComponents?.Disclosure?.prototype;
      if (proto && !proto.__spyWrapped) {
        proto.__spyWrapped = true;
        const orig = proto.setExpanded;
        proto.setExpanded = function (expanded, opts) {
          if (!expanded && this.content?.classList?.contains('gov-inst-panel')) {
            window.__govCloseInstances.push({
              reused: this === window.__govOpenInstance,
              startVal: this.fold?.value ?? null
            });
          } else if (expanded && this.content?.classList?.contains('gov-inst-panel')) {
            window.__govOpenInstance = this;
          }
          return orig.call(this, expanded, opts);
        };
      }
    });
    await page.locator('#govRulesBody .gov-hit-toggle').first().click();
    await page.waitForTimeout(25);
    await page.locator('#govRulesBody .gov-hit-toggle').first().click();
    const revInfo = await page.evaluate(() => window.__govCloseInstances);
    assert.ok(revInfo.length >= 1, 'expected close call on Disclosure');
    assert.equal(revInfo[0].reused, true, `expected live Disclosure reused on mid-expand reversal: ${JSON.stringify(revInfo)}`);
    if (revInfo[0].startVal !== null) {
      assert.ok(revInfo[0].startVal < 1, `expected collapse to start mid-expand (< 1), got ${revInfo[0].startVal}`);
    }
    await page.waitForFunction(() => document.querySelectorAll('#govRulesBody .gov-inst-panel').length === 0, null, { timeout: 1500 });
    console.log('Item3 gov-inst-panel mid-expand reversal passed:', JSON.stringify(revInfo[0]));

    assert.deepEqual(errors, []);
    console.log('ALL resize-filters-screenshot-fixes checks passed!');
  } finally {
    await browser.close();
  }
})().catch(err => {
  console.error(err);
  process.exitCode = 1;
});
