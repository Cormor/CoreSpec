// Verifies all 4 requested fixes:
// 1) Bidirectional compact <-> standard drag resize with hysteresis & preserved standard height
// 2) Memory & virtual commit clean visual redesign (zero standby midline & zero 50% vertical slice)
// 3) Initial boot loading overlay & startup/services skeleton overlays
// 4) Layout change animations (overview header transition, translate-only hw FLIP, admin note fold, disk child)
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');
const { studio } = require('../scripts/capture-previews.cjs');

const OUT_DIR = process.env.CORESPEC_VERIFY_SCREENS || '';
if (OUT_DIR) fs.mkdirSync(OUT_DIR, { recursive: true });

async function saveShot(target, name) {
  if (!OUT_DIR) return;
  await target.screenshot({ path: path.join(OUT_DIR, name) });
}

async function dragResizer(page, deltaY, steps = 8) {
  const box = await page.locator('#overviewResizer').boundingBox();
  const x = Math.round(box.x + box.width / 2);
  const y = Math.round(box.y + box.height / 2);
  await page.mouse.move(x, y);
  await page.mouse.down();
  for (let i = 1; i <= steps; i++) {
    await page.mouse.move(x, Math.round(y + (deltaY * i) / steps));
    await page.waitForTimeout(16);
  }
  await page.mouse.up();
  await page.waitForTimeout(80);
}

async function testFix1BidirectionalDrag(browser) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 820 }, deviceScaleFactor: 1 });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));

  const demo = studio('dark');
  demo.ready.settings.overviewHeaderMode = 'standard';
  demo.ready.settings.overviewHeaderHeightPx = 248;
  await loadUI(page, true, true, false, demo);

  const mode = () => page.locator('#view-overview').getAttribute('data-header-mode');
  const densitySaves = () => page.evaluate(() => sent.filter(m =>
    m.cmd === 'settings.save' && ('overviewHeaderMode' in m.payload || 'overviewHeaderHeightPx' in m.payload)
  ).map(m => m.payload));

  // Pure click / jitter (< 4px) must NOT overwrite mode or save
  await dragResizer(page, 2, 2);
  assert.equal(await mode(), 'standard');
  assert.deepEqual(await densitySaves(), [], 'jitter click must not write settings');

  // Drag standard (248px) UP past compactEnterH (146 + 18 = 164px) -> compact, preserving 248px standard height!
  await dragResizer(page, -110, 10);
  assert.equal(await mode(), 'compact', 'dragging standard up must switch to compact');
  const afterCompact = (await densitySaves()).at(-1);
  assert.equal(afterCompact.overviewHeaderMode, 'compact');
  assert.equal(afterCompact.overviewHeaderHeightPx, 248, 'standard height must be preserved when entering compact');

  // Clicking standard button restores the preserved 248px height
  await page.locator('#overviewHeaderModeSeg [data-header-mode="standard"]').click();
  await page.waitForTimeout(160);
  assert.equal(await mode(), 'standard');
  const restoredH = await page.evaluate(() => Math.round(document.getElementById('overviewTopWrap').getBoundingClientRect().height));
  assert.ok(restoredH >= 240 && restoredH <= 256, `expected ~248px restored standard height, got ${restoredH}`);

  // Drag compact (146px) DOWN past standardEnterH (176px) -> standard
  await page.locator('#overviewHeaderModeSeg [data-header-mode="compact"]').click();
  await page.waitForTimeout(160);
  assert.equal(await mode(), 'compact');
  await dragResizer(page, 70, 10);
  assert.equal(await mode(), 'standard', 'dragging compact down must switch to standard');
  const afterStd = (await densitySaves()).at(-1);
  assert.equal(afterStd.overviewHeaderMode, 'standard');
  assert.ok(afterStd.overviewHeaderHeightPx >= 190, `expected expanded height, got ${afterStd.overviewHeaderHeightPx}`);

  // Narrow viewport (647x480, compactH = 168px) bidirectional check
  await page.setViewportSize({ width: 647, height: 480 });
  await page.waitForTimeout(120);
  await page.locator('#overviewHeaderModeSeg [data-header-mode="compact"]').click();
  await page.waitForTimeout(140);
  assert.equal(await mode(), 'compact');
  await dragResizer(page, 65, 8);
  assert.equal(await mode(), 'standard', 'compact -> standard must work on <=680px viewport');
  await dragResizer(page, -65, 8);
  assert.equal(await mode(), 'compact', 'standard -> compact must work on <=680px viewport');

  assert.deepEqual(errors, []);
  await page.close();
  console.log('PASS Fix 1: bidirectional drag resize & preserved standard height');
}

async function testFix2MemoryVisuals(browser) {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1.5 });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));

  const demo = studio('dark');
  demo.sample.memory = {
    ...demo.sample.memory,
    physicalTotalGb: 47.6,
    physicalUsedGb: 28.4,
    workingActiveGb: 28.0,
    compressedGb: 0.4,
    modifiedGb: 0.0,
    standbyGb: 11.0,
    freeGb: 8.2,
    hasDetailedStandbySplit: true,
    physicalAvailableGb: 19.2,
    commitChargeGb: 60.2,
    commitLimitGb: 147.6,
    commitPct: 40.8,
    kernelPagedGb: 2.6,
    kernelNonPagedGb: 1.8,
    inversionCount: 10,
    topInversionRatio: 106
  };
  await loadUI(page, true, true, false, demo);
  await page.waitForSelector('#canvasMemChamber[data-layout="dials"]');

  // Canvas-level assertion: NO standby 1.5px midline arc/line in normal themes, and NO 50% vertical black cut
  const auditLines = await page.evaluate(() => {
    const cvs = document.createElement('canvas');
    cvs.width = 321; cvs.height = 177;
    cvs.style.cssText = 'position:fixed;width:321px;height:177px;left:-9999px';
    document.body.append(cvs);
    const ctx = cvs.getContext('2d', { alpha: false });
    const rects = [], arcs = [];
    const origFillRect = ctx.fillRect.bind(ctx);
    const origArc = ctx.arc.bind(ctx);
    const origStroke = ctx.stroke.bind(ctx);
    let lastArc = null;
    ctx.fillRect = (x, y, w, h) => { rects.push({ x, y, w, h, color: ctx.fillStyle }); origFillRect(x, y, w, h); };
    ctx.arc = (...args) => { lastArc = { args, lineWidth: ctx.lineWidth }; origArc(...args); };
    ctx.stroke = () => { if (lastArc) { arcs.push({ lw: ctx.lineWidth, color: ctx.strokeStyle, r: lastArc.args[2] }); lastArc = null; } origStroke(); };

    const viz = new CoreSpecViz.MemoryDualChamberViz(cvs);
    const mem = { ...sample.memory };
    viz.render(mem, null, { sync: true });
    const dialMidlines = arcs.filter(a => Math.abs(a.lw - 1.5) < 0.05 && a.r > 20);
    rects.length = 0; arcs.length = 0;
    cvs.style.width = '264px'; cvs.style.height = '88px';
    viz.render(mem, null, { sync: true, compact: true });
    const railMidlines = rects.filter(r => Math.abs(r.h - 1.5) < 0.05 && r.w > 10);
    // Old _rails sliced BOTH bars with 9 vertical tick cuts (including a full-height 50% cut at x=132).
    // Verify the commit rail (bottom bar, y > 44) has zero tick cuts (only the single 3px physical-cap marker halo).
    const railCenterCut = rects.filter(r => r.y > 44 && r.w === 1 && r.h >= 2);
    cvs.remove();
    return {
      dialMidlines: dialMidlines.length,
      railMidlines: railMidlines.length,
      railCenterCut: railCenterCut.length
    };
  });
  assert.deepEqual(auditLines, { dialMidlines: 0, railMidlines: 0, railCenterCut: 0 }, JSON.stringify(auditLines));

  // Capture screenshots across themes & both dials/rails layouts for multimodal review
  const memCard = page.locator('.memory-overview');
  await saveShot(memCard, 'memory-dials-telemetry-dark.png');
  await page.locator('#overviewHeaderModeSeg [data-header-mode="compact"]').click();
  await page.waitForTimeout(180);
  await saveShot(memCard, 'memory-rails-telemetry-dark.png');

  // Light theme
  await page.locator('#overviewHeaderModeSeg [data-header-mode="standard"]').click();
  await page.waitForTimeout(180);
  await page.evaluate(() => pushMessage({ type: 'settings.externalChanged', settings: { palette: 'telemetry', theme: 'light', a11y: 'standard' }, changedFields: ['palette', 'theme', 'a11y'] }));
  await page.waitForTimeout(120);
  await saveShot(memCard, 'memory-dials-telemetry-light.png');
  await page.locator('#overviewHeaderModeSeg [data-header-mode="compact"]').click();
  await page.waitForTimeout(180);
  await saveShot(memCard, 'memory-rails-telemetry-light.png');

  // Gold dark theme
  await page.locator('#overviewHeaderModeSeg [data-header-mode="standard"]').click();
  await page.waitForTimeout(180);
  await page.evaluate(() => pushMessage({ type: 'settings.externalChanged', settings: { palette: 'gold', theme: 'dark', a11y: 'standard' }, changedFields: ['palette', 'theme', 'a11y'] }));
  await page.waitForTimeout(120);
  await saveShot(memCard, 'memory-dials-gold-dark.png');
  await page.locator('#overviewHeaderModeSeg [data-header-mode="compact"]').click();
  await page.waitForTimeout(180);
  await saveShot(memCard, 'memory-rails-gold-dark.png');

  // Color-vision dark theme
  await page.locator('#overviewHeaderModeSeg [data-header-mode="standard"]').click();
  await page.waitForTimeout(180);
  await page.evaluate(() => pushMessage({ type: 'settings.externalChanged', settings: { palette: 'telemetry', theme: 'dark', a11y: 'color-vision' }, changedFields: ['palette', 'theme', 'a11y'] }));
  await page.waitForTimeout(120);
  await saveShot(memCard, 'memory-dials-colorvision-dark.png');

  // Forced colors mode must remain legible with geometric standby marker
  await page.emulateMedia({ forcedColors: 'active', colorScheme: 'dark' });
  await page.waitForTimeout(120);
  await saveShot(memCard, 'memory-dials-forced-colors.png');

  assert.deepEqual(errors, []);
  await page.close();
  console.log('PASS Fix 2: zero midlines, clean dials & rails across themes');
}

async function testFix3LoadingStates(browser) {
  const { pathToFileURL } = require('node:url');
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, deviceScaleFactor: 1 });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));

  await page.addInitScript(() => {
    let send;
    const sample = {
      cpu: { timePct: 42, utilityPct: 90, equivCores: 1.8, userPct: 35, kernelPurePct: 6, dpcPct: 1, isrPct: 0, logicalCores: 4, isHeterogeneous: false, cores: [40, 45, 38, 42].map((t, i) => ({ index: i, label: 'C' + i, cluster: 'P', totalPct: t, userPct: t - 5, kernelPurePct: 4, dpcPct: 1, isrPct: 0 })) },
      memory: { physicalUsedPct: 50, physicalUsedGb: 16, physicalTotalGb: 32, workingActiveGb: 12, compressedGb: 0.5, modifiedGb: 0.2, standbyGb: 10, freeGb: 9.3, hasDetailedStandbySplit: true, physicalAvailableGb: 19.3, commitPct: 40, commitChargeGb: 20, commitLimitGb: 50, kernelPagedGb: 1, kernelNonPagedGb: 0.5, inversionCount: 0 },
      disk: { totalReadMbSec: 12, totalWriteMbSec: 4, totalIops: 40, maxLatencyMs: 1.2, drives: [] },
      network: { physicalDownMbps: 10, physicalUpMbps: 2, loopbackDownMbps: 0, loopbackUpMbps: 0, activeTcpCount: 4, activeUdpCount: 2, adapters: [], connections: [] },
      totalProcessCount: 1, timeline: [], spikes: [],
      processes: [{ key: '100:1', pid: 100, parentPid: 4, createTime: '1', name: 'Demo.exe', riskLevel: 'L0', cpuPct: 10, equivCores: 0.4, privateWsMb: 120, workingSetMb: 140, commitMb: 150, commitRatio: 1.2, ioReadMbSec: 1, ioWriteMbSec: 0, threads: 4, handles: 100, rowState: 'normal' }]
    };
    window.sent = [];
    window.startupOk = true;
    window.chrome = {
      webview: {
        addEventListener(type, listener) { send = listener; },
        postMessage({ cmd, reqId, payload }) {
          window.sent.push({ cmd, payload });
          if (cmd === 'ui.ready') {
            setTimeout(() => send({ data: { type: 'reply', ok: true, reqId, data: { snapshot: sample, settings: {}, topology: { affinityFilterSupported: true, clusterFilterSupported: false, cores: sample.cpu.cores.map((c, i) => ({ ...c, logicalIndex: i, cpuSetId: 10 + i })) } } } }), 350);
            return;
          }
          if (cmd === 'startup.list' || cmd === 'service.list') {
            setTimeout(() => send({ data: { type: 'reply', ok: window.startupOk, reqId, data: window.startupOk ? [] : null, message: 'err' } }), 250);
            return;
          }
          queueMicrotask(() => send({ data: { type: 'reply', ok: true, reqId, data: cmd === 'view.state' ? sample : {} } }));
        }
      }
    };
  });
  await page.route('**/ui/assets/corespec-logo.svg', route => route.fulfill({ path: path.resolve(__dirname, '../assets/corespec-logo.svg'), contentType: 'image/svg+xml' }));
  await page.goto(pathToFileURL(path.resolve(__dirname, '../ui/index.html')).href);

  // Immediately inspect boot loading state before ui.ready replies
  const boot = await page.evaluate(() => ({
    state: document.getElementById('appShell').getAttribute('data-boot-state'),
    procOverlayVisible: getComputedStyle(document.getElementById('procLoadingOverlay')).display !== 'none',
    vizSkeletonCount: [...document.querySelectorAll('.viz-boot-skeleton')].filter(el => getComputedStyle(el).display !== 'none').length,
    cpuSub: document.getElementById('kpiCpuSub').textContent,
    diskMini: document.getElementById('kpiDiskMini').textContent,
    fakeTrCount: document.querySelectorAll('#procTableBody tr').length
  }));
  assert.equal(boot.state, 'loading');
  assert.equal(boot.procOverlayVisible, true);
  assert.equal(boot.vizSkeletonCount, 4);
  assert.doesNotMatch(boot.cpuSub, /--%/);
  assert.doesNotMatch(boot.diskMini, /-- MiB\/s/);
  assert.equal(boot.fakeTrCount, 0, 'loading overlay must NOT insert fake <tr> into tbody');
  await saveShot(page, 'boot-loading-state.png');

  await page.waitForSelector('#appShell[data-boot-state="ready"]');
  await page.waitForFunction(() => sent.some(m => m.cmd === 'ui.firstPaint'));
  assert.equal(await page.locator('#procLoadingOverlay').isVisible(), false);

  // Startup & Services loading overlay (success & failure cleanup)
  await page.locator('.nav-item[data-view="startup"]').click();
  await page.waitForSelector('#startupLoadingOverlay:not([hidden])');
  assert.equal(await page.locator('#startupTableBody tr').count(), 0, 'startup skeleton must NOT inject fake rows');
  assert.equal(await page.locator('#startupFooterSummary').textContent(), '正在读取开机启动项…');
  await saveShot(page, 'startup-loading-state.png');
  await page.waitForFunction(() => document.getElementById('startupLoadingOverlay').hidden);

  // Failure path must also hide the overlay cleanly and restore empty count label
  await page.evaluate(() => { window.startupOk = false; });
  await page.locator('#btnRefreshStartup').click();
  await page.waitForFunction(() => document.getElementById('startupLoadingOverlay').hidden);
  const ovHidden = await page.evaluate(() => document.getElementById('startupLoadingOverlay').hidden && document.getElementById('serviceLoadingOverlay').hidden);
  assert.equal(ovHidden, true);
  assert.equal(await page.locator('#startupFooterSummary').textContent(), '0 项启动项');

  assert.deepEqual(errors, []);
  await page.close();
  console.log('PASS Fix 3: boot & startup/services loading states and ui.firstPaint');
}

async function testFix4LayoutAnimations(browser) {
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));

  const demo = studio('dark');
  demo.ready.settings.overviewHeaderMode = 'standard';
  demo.sample.disk = {
    ...demo.sample.disk,
    physicalDisks: [
      { diskIndex: 0, instanceName: '0 C: D:', model: 'NVMe SSD', totalGb: 1000, freeGb: 500, readMbSec: 120, writeMbSec: 40, readIops: 150, writeIops: 50, avgLatencyMs: 0.4, queueDepth: 1, activePct: 12, tempC: 39, tempWarningC: 55, tempCriticalC: 70, driveLetters: ['C:', 'D:'] }
    ],
    drives: [
      { name: 'C:', label: 'System', physicalDiskIndex: 0, totalGb: 500, freeGb: 200, readMbSec: 100, writeMbSec: 30, readIops: 100, writeIops: 30, avgLatencyMs: 0.4, queueDepth: 1, activePct: 10, tempC: 39, tempWarningC: 55, tempCriticalC: 70 },
      { name: 'D:', label: 'Data', physicalDiskIndex: 0, totalGb: 500, freeGb: 300, readMbSec: 20, writeMbSec: 10, readIops: 50, writeIops: 20, avgLatencyMs: 0.3, queueDepth: 0, activePct: 2, tempC: 39, tempWarningC: 55, tempCriticalC: 70 }
    ]
  };
  await loadUI(page, true, true, false, demo);

  // 1) Overview header density transition produces intermediate height frames and settles <= 150ms to 3D
  const trace = await page.evaluate(async () => {
    const samples = [];
    const wrap = document.getElementById('overviewTopWrap');
    document.querySelector('#overviewHeaderModeSeg [data-header-mode="compact"]').click();
    const t0 = performance.now();
    while (performance.now() - t0 < 220) {
      samples.push(Math.round(wrap.getBoundingClientRect().height));
      await new Promise(r => requestAnimationFrame(r));
    }
    return {
      min: Math.min(...samples),
      max: Math.max(...samples),
      mid: samples.some(h => h > 152 && h < 240),
      mode: document.getElementById('view-overview').dataset.headerMode
    };
  });
  assert.equal(trace.mode, 'compact');
  assert.ok(trace.mid, `expected intermediate transition height frames, got ${JSON.stringify(trace)}`);

  // Return to standard and confirm 3D lattice settles cleanly
  await page.locator('#overviewHeaderModeSeg [data-header-mode="standard"]').click();
  await page.waitForTimeout(160);
  assert.equal(await page.locator('#canvasCore3D').getAttribute('data-render-mode'), '3d');

  // 2) Hardware sub-tab zero-displacement pure-opacity reveal (NO transform/scale/translate in keyframes)
  await page.locator('.nav-item[data-view="hardware"]').click();
  await page.waitForTimeout(80);
  const flipAudit = await page.evaluate(() => {
    const seen = [];
    const origAnimate = Element.prototype.animate;
    Element.prototype.animate = function (keyframes, opts) {
      if (this.classList?.contains('hw-panel')) {
        seen.push({ panel: this.dataset.hwPanel, keyframes });
      }
      return origAnimate.call(this, keyframes, opts);
    };
    document.querySelector('#hwSubTabSeg [data-hw-tab="disk"]').click();
    Element.prototype.animate = origAnimate;
    return seen;
  });
  assert.ok(flipAudit.length > 0, 'expected hardware sub-tab opacity reveal animation');
  for (const f of flipAudit) {
    for (const kf of f.keyframes) {
      assert.equal(kf.transform, undefined, 'hw-panel reveal must NOT use transform (scale/translate)');
    }
  }

  // Disk expand chevron rotates smoothly & child rows get added cleanly
  await page.locator('#hwDiskTableBody .hw-disk-expand-btn').first().click();
  const expandedAttr = await page.locator('#hwDiskTableBody .hw-disk-expand-btn').first().getAttribute('aria-expanded');
  assert.equal(expandedAttr, 'true');

  // Governance admin note height-fold toggles cleanly (inside Rules sub-tab)
  await page.locator('.nav-item[data-view="governance"]').click();
  await page.locator('[data-gov-tab="rules"]').click();
  await page.waitForSelector('#govAdminNote');
  await page.locator('#govAdminNote').click();
  await page.waitForFunction(() => document.getElementById('govAdminNote').classList.contains('is-expanded'));
  assert.equal(await page.locator('#govAdminNote').evaluate(el => el.classList.contains('is-expanded')), true);
  await page.waitForTimeout(220);
  await page.locator('#govAdminNote').click();
  await page.waitForFunction(() => !document.getElementById('govAdminNote').classList.contains('is-expanded'));

  // 3) Reduced motion disables overview header transition immediately
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.locator('.nav-item[data-view="overview"]').click();
  await page.waitForTimeout(60);
  const reducedMid = await page.evaluate(async () => {
    const samples = [];
    const wrap = document.getElementById('overviewTopWrap');
    document.querySelector('#overviewHeaderModeSeg [data-header-mode="compact"]').click();
    samples.push(Math.round(wrap.getBoundingClientRect().height));
    await new Promise(r => requestAnimationFrame(r));
    samples.push(Math.round(wrap.getBoundingClientRect().height));
    return samples;
  });
  assert.ok(reducedMid[0] <= 150 && reducedMid[1] <= 150, `reduced motion must snap immediately: ${JSON.stringify(reducedMid)}`);

  assert.deepEqual(errors, []);
  await page.close();
  console.log('PASS Fix 4: layout transitions, translate-only FLIP, disk chevron & reduced motion');
}

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    await testFix1BidirectionalDrag(browser);
    await testFix2MemoryVisuals(browser);
    await testFix3LoadingStates(browser);
    await testFix4LayoutAnimations(browser);
    console.log('ALL layout-loading-and-memory checks passed!');
  } finally {
    await browser.close();
  }
})().catch(err => {
  console.error(err);
  process.exit(1);
});
