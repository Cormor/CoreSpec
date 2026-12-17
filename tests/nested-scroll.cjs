// End-to-end Playwright suite for full-app Nested Scroll (Scroll Chaining),
// Continuous Dynamic Resize, Multi-DPI (deviceScaleFactor 1 / 1.25 / 1.5 / 2),
// Short/Narrow Anti-Clipping Fallbacks, and Overlay Background-Scroll Isolation.
// Uses real page.mouse.move + page.mouse.wheel with real Chromium scrollbars.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

async function wheelStep(page, x, y, deltaY, steps = 1) {
  await page.mouse.move(x, y);
  for (let i = 0; i < steps; i++) {
    await page.mouse.wheel(0, deltaY);
    await page.waitForTimeout(24);
  }
  await page.waitForTimeout(36);
}

async function centerOf(page, selector, offsetY = null) {
  return page.evaluate(({ selector, offsetY }) => {
    const el = document.querySelector(selector);
    if (!el) throw new Error('Element not found: ' + selector);
    const r = el.getBoundingClientRect();
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const visLeft = Math.max(0, r.left);
    const visRight = Math.min(vw, r.right);
    const visTop = Math.max(48, r.top);
    const visBottom = Math.min(vh, r.bottom);
    const x = visLeft + Math.max(8, Math.min(visRight - visLeft - 8, (visRight - visLeft) * 0.45));
    const y = offsetY != null
      ? Math.max(visTop + 8, Math.min(visBottom - 8, r.top + offsetY))
      : visTop + Math.max(8, Math.min(visBottom - visTop - 8, (visBottom - visTop) * 0.5));
    return { x, y, width: r.width, height: r.height, top: r.top, bottom: r.bottom, visH: visBottom - visTop };
  }, { selector, offsetY });
}

async function scrollMetrics(page, selector) {
  return page.evaluate(sel => {
    const el = document.querySelector(sel);
    if (!el) throw new Error('Element not found: ' + sel);
    const max = Math.max(0, el.scrollHeight - el.clientHeight);
    return {
      top: Math.round(el.scrollTop),
      max: Math.round(max),
      scrollH: Math.round(el.scrollHeight),
      clientH: Math.round(el.clientHeight),
      atTop: el.scrollTop <= 1,
      atBottom: max === 0 || el.scrollTop >= max - 2
    };
  }, selector);
}

// Wheel inside inner until inner reaches bottom, then keep wheeling and assert outer increases.
// Then wheel up until inner reaches top, then keep wheeling and assert outer decreases.
async function assertNestedChain(page, { label, inner, outer, delta = 220, maxSteps = 28, requireInnerOverflow = true }) {
  const initInner = await scrollMetrics(page, inner);
  const initOuter = await scrollMetrics(page, outer);
  if (requireInnerOverflow) {
    assert.ok(initInner.max > 15, `${label}: expected inner (${inner}) to overflow, got ${JSON.stringify(initInner)}`);
  }
  assert.ok(initOuter.max > 15, `${label}: expected outer (${outer}) to overflow, got ${JSON.stringify(initOuter)}`);

  // Position outer so inner is clearly visible AND outer still has downward headroom to test down-chaining
  await page.evaluate(({ innerSel, outerSel }) => {
    const inEl = document.querySelector(innerSel);
    const outEl = document.querySelector(outerSel);
    inEl.scrollTop = 0;
    const outRect = outEl.getBoundingClientRect();
    const inRect = inEl.getBoundingClientRect();
    const relTop = (inRect.top - outRect.top) + outEl.scrollTop;
    const maxOut = Math.max(0, outEl.scrollHeight - outEl.clientHeight);
    // Place inner's top roughly 75% down inside outer so inner is clickable AND outer keeps downward headroom
    const ideal = Math.max(0, Math.min(maxOut - 1, Math.round(relTop - outEl.clientHeight * 0.75)));
    outEl.scrollTop = ideal;
  }, { innerSel: inner, outerSel: outer });
  await page.waitForTimeout(30);
  const outerBeforeDown = (await scrollMetrics(page, outer)).top;
  const outerMaxVal = (await scrollMetrics(page, outer)).max;
  assert.ok(outerBeforeDown < outerMaxVal - 5, `${label}: test setup left no downward headroom on ${outer} (${outerBeforeDown}/${outerMaxVal})`);

  // Phase 1: wheel down until inner hits bottom
  let innerHitBottom = (await scrollMetrics(page, inner)).atBottom;
  for (let i = 0; i < maxSteps && !innerHitBottom; i++) {
    const pt = await centerOf(page, inner);
    if (pt.visH < 12) {
      await page.locator(inner).scrollIntoViewIfNeeded();
      continue;
    }
    await wheelStep(page, pt.x, pt.y, delta, 1);
    innerHitBottom = (await scrollMetrics(page, inner)).atBottom;
  }
  assert.ok(innerHitBottom, `${label}: inner (${inner}) did not reach bottom`);
  if (requireInnerOverflow) {
    assert.ok((await scrollMetrics(page, inner)).top > 10, `${label}: inner (${inner}) did not scroll down`);
  }

  // Phase 2: continue wheeling down OVER inner -> outer must scroll down!
  let outerMovedDown = false;
  const outerAtInnerBottom = (await scrollMetrics(page, outer)).top;
  for (let i = 0; i < 10; i++) {
    const pt = await centerOf(page, inner);
    if (pt.visH < 12) break;
    await wheelStep(page, pt.x, pt.y, delta, 1);
    const curOuter = await scrollMetrics(page, outer);
    if (curOuter.top > outerAtInnerBottom + 8 || (curOuter.atBottom && curOuter.top > outerBeforeDown + 8)) {
      outerMovedDown = true;
      break;
    }
  }
  const afterDownOuter = await scrollMetrics(page, outer);
  assert.ok(
    outerMovedDown || afterDownOuter.top > outerBeforeDown + 8,
    `${label}: downward wheel did not chain from ${inner} to ${outer} (before=${outerBeforeDown}, atInnerBottom=${outerAtInnerBottom}, after=${afterDownOuter.top}, max=${afterDownOuter.max})`
  );

  // Phase 3: wheel up over inner until inner returns to top, then outer must scroll up!
  await page.locator(inner).scrollIntoViewIfNeeded();
  await page.waitForTimeout(30);
  if ((await scrollMetrics(page, outer)).top < 25) {
    await page.evaluate(sel => {
      const el = document.querySelector(sel);
      el.scrollTop = Math.min(el.scrollHeight - el.clientHeight, 120);
    }, outer);
    await page.waitForTimeout(30);
  }
  const outerBeforeUp = (await scrollMetrics(page, outer)).top;
  let innerHitTop = (await scrollMetrics(page, inner)).atTop;
  for (let i = 0; i < maxSteps && !innerHitTop; i++) {
    const pt = await centerOf(page, inner);
    if (pt.visH < 12) break;
    await wheelStep(page, pt.x, pt.y, -delta, 1);
    innerHitTop = (await scrollMetrics(page, inner)).atTop;
  }
  assert.ok(innerHitTop, `${label}: inner (${inner}) did not return to top`);

  let outerMovedUp = false;
  const outerAtInnerTop = (await scrollMetrics(page, outer)).top;
  for (let i = 0; i < 10; i++) {
    const pt = await centerOf(page, inner);
    if (pt.visH < 12) break;
    await wheelStep(page, pt.x, pt.y, -delta, 1);
    const curOuter = await scrollMetrics(page, outer);
    if (curOuter.top < outerAtInnerTop - 8 || (curOuter.atTop && curOuter.top < outerBeforeUp - 8)) {
      outerMovedUp = true;
      break;
    }
  }
  const afterUpOuter = await scrollMetrics(page, outer);
  assert.ok(
    outerMovedUp || afterUpOuter.top < outerBeforeUp - 8,
    `${label}: upward wheel did not chain from ${inner} to ${outer} (before=${outerBeforeUp}, atInnerTop=${outerAtInnerTop}, after=${afterUpOuter.top})`
  );
}

async function seedRichWorkspace(page) {
  await page.evaluate(() => {
    const baseProc = sample.processes[0];
    const procs = [];
    for (let i = 0; i < 80; i++) {
      const pid = 2000 + i;
      const ct = String(133500000000000000n + BigInt(i));
      procs.push({
        ...baseProc,
        key: `${pid}:${ct}`,
        pid,
        createTime: ct,
        name: `WorkerApp${String(i).padStart(2, '0')}.exe`,
        exePath: `D:\\Apps\\Suite\\WorkerApp${String(i).padStart(2, '0')}.exe`,
        category: 'app',
        cpuPct: Number(((i % 15) + 0.5).toFixed(1)),
        memWorkingSetMb: 40 + i * 2,
        memCommitMb: 80 + i * 3,
        isCritical: false,
        isSelfOrOwned: false,
        riskLevel: 'L0'
      });
    }
    sample.processes = procs;
    sample.disks = Array.from({ length: 12 }, (_, i) => ({
      name: `${String.fromCharCode(67 + i)}:`,
      model: `NVMe Drive ${i}`,
      activePct: 10 + i * 5,
      readMbSec: 12.5 + i,
      writeMbSec: 6.2 + i,
      iops: 300 + i * 50,
      latencyMs: 0.4 + i * 0.2,
      tempC: 36 + i,
      usedGb: 200 + i * 20,
      totalGb: 1000
    }));
    sample.spikes = Array.from({ length: 20 }, (_, i) => ({
      timestampMs: sample.timestampMs - i * 3000,
      timeLabel: `12:00:${String(59 - i).padStart(2, '0')}`,
      type: i % 2 ? 'CPU' : 'DISK',
      summary: `压力尖峰事件 #${i + 1}`,
      processName: `WorkerApp${String(i).padStart(2, '0')}.exe`,
      pid: 2000 + i
    }));
    const owner = { pid: procs[0].pid, createTime: procs[0].createTime };
    sample.network = {
      ...sample.network,
      adapters: Array.from({ length: 10 }, (_, i) => ({
        name: `Ethernet ${i + 1}`,
        description: `Virtual PCIe NIC #${i + 1}`,
        isUp: true,
        isLoopback: false,
        isVirtual: i >= 2,
        linkSpeedMbps: 1000,
        downBytesSec: i < 2 ? 250000 * (i + 1) : 1200 * (i + 1),
        upBytesSec: i < 2 ? 80000 * (i + 1) : 400 * (i + 1)
      })),
      totalConnectionCount: 40,
      filteredConnectionCount: 40,
      connections: Array.from({ length: 40 }, (_, i) => ({
        pid: 2000 + i,
        createTime: procs[i].createTime,
        processName: procs[i].name,
        protocol: 'TCP',
        domain: i % 2 ? 'WAN' : 'LAN',
        state: 'Established',
        localAddress: '192.168.1.10',
        localPort: 50000 + i,
        remoteAddress: `10.0.0.${i + 1}`,
        remotePort: 443,
        downBytesSec: 4096 * (i + 1),
        upBytesSec: 1024 * (i + 1)
      })),
      focusEpoch: 2,
      focus: {
        ...owner,
        etwAvailable: true,
        connectionsPending: false,
        downBytesSec: 12000,
        upBytesSec: 4000,
        loopbackBytesSec: 100,
        history: [
          { t: sample.timestampMs - 2000, downBytesSec: 10000, upBytesSec: 2000 },
          { t: sample.timestampMs, downBytesSec: 12000, upBytesSec: 4000 }
        ],
        connectionCount: 30,
        connections: Array.from({ length: 30 }, (_, i) => ({
          ...owner,
          protocol: 'TCP',
          state: 'Established',
          domain: 'WAN',
          localAddress: '192.168.1.10',
          localPort: 40000 + i,
          remoteAddress: `1.1.1.${i + 1}`,
          remotePort: 443,
          downBytesSec: 1000 + i * 10,
          upBytesSec: 200 + i * 5
        }))
      }
    };
    sample.gpu = {
      sampledAtMs: Date.now(),
      source: 'pdh+nvml',
      devices: [{
        id: 'gpu0',
        name: 'RTX 4090',
        pciLocation: '0:1:0',
        utilizationPct: 68,
        isIntegrated: false,
        dedicatedUsedMb: 8192,
        dedicatedTotalMb: 24576,
        sharedUsedMb: 512,
        sharedTotalMb: 16384,
        engines: [
          { type: '3D', utilPct: 68 },
          { type: 'Copy', utilPct: 12 },
          { type: 'VideoDecode', utilPct: 24 },
          { type: 'VideoEncode', utilPct: 18 },
          { type: 'Compute', utilPct: 5 },
          { type: 'Overlay', utilPct: 1 },
          { type: 'Security', utilPct: 0 }
        ],
        sensors: {
          tempC: 62, hotspotTempC: 74, powerW: 240, powerLimitW: 450,
          coreClockMhz: 2520, memClockMhz: 10501, fanPct: 45, driverVersion: '566.14'
        }
      }],
      processes: Array.from({ length: 24 }, (_, i) => ({
        pid: 2000 + i,
        createTime: procs[i].createTime,
        name: procs[i].name,
        deviceId: 'gpu0',
        primaryEngine: '3D',
        utilPct: 5 + i,
        dedicatedMb: 200 + i * 30,
        sharedMb: 40 + i * 5
      }))
    };
    pushFrame({ ...sample, frameSeq: 12 });

    const rules = Array.from({ length: 16 }, (_, i) => ({
      id: `r-${i + 1}`,
      enabled: true,
      pattern: i === 0 ? 'Apps/Suite/WorkerApp*.exe' : `OtherApp${i}.exe`,
      matchMode: i === 0 ? 'path_glob' : 'name',
      cpuPriority: 'above_normal',
      note: `规则说明 #${i + 1}`
    }));
    const limiters = Array.from({ length: 4 }, (_, i) => ({
      id: `l-${i + 1}`,
      enabled: true,
      pattern: i === 0 ? 'Apps/Suite/WorkerApp*.exe' : `LimiterTarget${i}.exe`,
      matchMode: i === 0 ? 'path_glob' : 'name',
      cpuThresholdPct: 60,
      triggerSeconds: 5,
      restrictSeconds: 15,
      targetMode: 'ecore',
      reduceCoresBy: 1,
      cooldownSeconds: 30
    }));
    const watchdogs = Array.from({ length: 4 }, (_, i) => ({
      id: `w-${i + 1}`,
      enabled: true,
      pattern: `WatchTarget${i}.exe`,
      matchMode: 'name',
      metric: 'cpu_pct',
      threshold: 85,
      durationSeconds: 5,
      action: 'log',
      targetIoPriority: 1,
      cooldownSeconds: 60,
      maxTriggersPerHour: 10
    }));
    const actionLog = Array.from({ length: 60 }, (_, i) => ({
      id: `log-${i + 1}`,
      timestampMs: 1700000000000 + i * 1000,
      timeLabel: `12:${String(Math.floor(i / 60)).padStart(2, '0')}:${String(i % 60).padStart(2, '0')}`,
      category: 'Rule',
      processName: `WorkerApp${String(i % 20).padStart(2, '0')}.exe`,
      pid: 2000 + (i % 20),
      action: 'priority',
      outcome: 'OK',
      detail: `已应用规则调度 #${i + 1}`,
      ruleId: 'r-1'
    }));
    const stateData = {
      config: {
        masterEnabled: true,
        recalibrateAffinity: false,
        proBalance: { enabled: true, excludeForeground: true, cpuTotalThresholdPct: 80, processCpuThresholdPct: 10, triggerHoldSec: 3, restoreTotalThresholdPct: 60, restoreHoldSec: 5, cooldownSec: 15, excludeServices: true, action: 'below_normal' },
        smartTrim: { enabled: false, excludeForeground: true, ramThresholdPct: 85, minWorkingSetMb: 512, cooldownMin: 10 },
        performanceMode: { enabled: true, targetPlanGuid: null },
        rules,
        cpuLimiterRules: limiters,
        watchdogRules: watchdogs
      },
      summary: { masterEnabled: true, activeRestrainedCount: 0, matchedInstanceCount: 25, appliedInstanceCount: 25, skippedInstanceCount: 0 },
      loadIssues: [],
      readOnlyReason: null,
      backupCount: 10,
      powerPlans: [],
      actionLog
    };
    fixture['governance.getState'] = { data: stateData };
    fixture['governance.getActionLog'] = { data: actionLog };
    fixture['process.ruleTargets'] = { data: procs };
    fixture['governance.listBackups'] = {
      data: Array.from({ length: 10 }, (_, i) => ({
        id: `governance.20261217-12000${i}-001.save.json`,
        createdUtcIso: `2026-12-17T12:00:0${i}Z`,
        reason: 'save',
        ruleCount: 16,
        limiterCount: 4,
        watchdogCount: 4,
        sizeBytes: 4096 + i * 256
      }))
    };
    fixture['governance.testPattern'] = {
      data: {
        valid: true, error: null, warnings: [], normalizedPatternHint: null, elapsedMs: 1.0, timedOut: false,
        liveUnavailableReason: '', liveTotalMatched: 16,
        liveMatches: procs.slice(0, 16).map(p => ({
          name: p.name, path: p.exePath, normalizedPath: p.exePath.replace(/\\/g, '/'),
          count: 1, pids: [p.pid], createTimes: [p.createTime], matchSpan: [3, 10],
          status: 'actionable', reason: ''
        })),
        sampleResults: []
      }
    };
    fixture['startup.list'] = {
      data: Array.from({ length: 40 }, (_, i) => ({
        id: `st-${i}`, name: `StartupApp${i}`, command: `C:\\Apps\\StartupApp${i}.exe`,
        targetPath: `C:\\Apps\\StartupApp${i}.exe`, location: 'HKCU\\Run', scope: 'user',
        enabled: true, publisher: 'TestVendor', signatureStatus: 'signed', targetExists: true
      }))
    };
    fixture['service.list'] = {
      data: Array.from({ length: 40 }, (_, i) => ({
        name: `TestSvc${i}`, displayName: `测试服务 ${i}`, startType: 'Manual', status: 'Running',
        pid: 2000 + i, publisher: 'TestVendor', signatureStatus: 'signed', account: 'LocalSystem'
      }))
    };
    fixture['process.suspendedLedger'] = {
      data: Array.from({ length: 15 }, (_, i) => ({
        pid: 2000 + i, createTime: procs[i].createTime, name: procs[i].name,
        suspendedAtUtc: '2026-12-17T12:00:00Z'
      }))
    };

    const insts = procs.slice(0, 25).map(p => ({
      pid: p.pid, createTime: p.createTime, name: p.name,
      exePath: p.exePath, normalizedPath: p.exePath.replace(/\\/g, '/'),
      matchSpan: [3, 10], status: 'applied', statusLabel: '已生效',
      detail: 'CPU 高于标准', metricText: 'CPU 12.0%'
    }));
    window.__makeObs = seq => ({
      configRevision: 1, sampleSeq: seq, timestampMs: Date.now(), live: true, reason: '', masterEnabled: true,
      summaryCounts: { matchedInstances: 25, appliedInstances: 25, skippedInstances: 0 },
      performanceTriggers: [],
      byRule: {
        'r-1': { ruleId: 'r-1', kind: 'Rule', rank: 1, enabled: true, quarantined: false, totalMatchedCount: 25, effectiveCount: 25, skippedCount: 0, shadowedCount: 0, instances: insts },
        'l-1': { ruleId: 'l-1', kind: 'Limiter', rank: 1, enabled: true, quarantined: false, totalMatchedCount: 25, effectiveCount: 25, skippedCount: 0, shadowedCount: 0, instances: insts }
      },
      byProcess: {}
    });
    fixture['governance.getObservation'] = { data: window.__makeObs(10) };
  });
}

async function assertNoClippedHiddenAncestors(page, rootSelector, label) {
  const clipped = await page.evaluate(sel => {
    const root = document.querySelector(sel);
    if (!root) return [];
    const issues = [];
    for (const el of [root, ...root.querySelectorAll('*')]) {
      const cs = getComputedStyle(el);
      if (cs.display === 'none' || cs.visibility === 'hidden') continue;
      if ((cs.overflowY === 'hidden' || cs.overflowY === 'clip') && el.clientHeight > 0 && el.scrollHeight > el.clientHeight + 6) {
        if (['TD', 'TH', 'SPAN', 'STRONG', 'SMALL', 'B', 'A', 'BUTTON', 'INPUT', 'SVG', 'CANVAS'].includes(el.tagName)) continue;
        if (cs.textOverflow === 'ellipsis' || cs.whiteSpace === 'nowrap') continue;
        issues.push({ id: el.id, cls: (el.className || '').toString().slice(0, 60), ch: el.clientHeight, sh: el.scrollHeight });
      }
    }
    return issues;
  }, rootSelector);
  assert.deepEqual(clipped, [], `${label}: clipped overflow:hidden container(s) detected`);
}

// DPI scaling matrix test: verifies real mouse.wheel chaining & zero clipping across 1 / 1.25 / 1.5 / 2
async function runDpiMatrixCheck(browser, scale, viewport) {
  const page = await browser.newPage({ viewport, deviceScaleFactor: scale });
  page.setDefaultTimeout(6000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack || e.message));
  try {
    await loadUI(page, true, true, false);
    await seedRichWorkspace(page);

    // Governance rules 3-level nested scroll under this DPI
    await page.click('button[data-view="governance"]');
    await page.click('button[data-gov-tab="rules"]');
    await page.waitForSelector('#govRulesBody tr');
    await page.locator('#govRulesBody tr').first().locator('.gov-hit-toggle').click();
    await page.waitForSelector('#govRulesScroll .gov-inst-panel');
    await assertNoClippedHiddenAncestors(page, '#view-governance', `DPI ${scale}x gov-rules`);

    // Inner panel -> middle table -> outer #mainArea
    await assertNestedChain(page, {
      label: `DPI ${scale}x ${viewport.width}x${viewport.height} .gov-inst-panel -> #govRulesScroll`,
      inner: '#govRulesScroll .gov-inst-panel',
      outer: '#govRulesScroll'
    });
    await assertNestedChain(page, {
      label: `DPI ${scale}x ${viewport.width}x${viewport.height} #govRulesScroll -> #mainArea`,
      inner: '#govRulesScroll',
      outer: '#mainArea'
    });

    // Hardware all (2x2 overview) under this DPI + viewport: zero clipping & chaining when overflowing
    await page.click('button[data-view="hardware"]');
    await page.click('button[data-hw-tab="all"]');
    await page.waitForSelector('#hwDiskOverviewScroll');
    await assertNoClippedHiddenAncestors(page, '#view-hardware', `DPI ${scale}x hw-all`);
    const hwAllOuterMax = (await scrollMetrics(page, '#mainArea')).max;
    if (hwAllOuterMax > 20) {
      await assertNestedChain(page, {
        label: `DPI ${scale}x ${viewport.width}x${viewport.height} hw-all .hw-mem-body -> #mainArea`,
        inner: '#view-hardware .hw-mem-body',
        outer: '#mainArea',
        requireInnerOverflow: false
      });
    }

    // GPU cockpit under this DPI + viewport (no clipping, nested chain when overflowing)
    await page.click('button[data-hw-tab="gpu"]');
    await page.waitForSelector('#hwGpuDetailHost .gpu-proc-scroll');
    await page.evaluate(() => { pushFrame({ ...sample, frameSeq: 20 }); });
    await page.waitForTimeout(80);
    await assertNoClippedHiddenAncestors(page, '#view-hardware', `DPI ${scale}x hw-gpu`);
    const gpuOuterMax = (await scrollMetrics(page, '#mainArea')).max;
    if (gpuOuterMax > 20) {
      await assertNestedChain(page, {
        label: `DPI ${scale}x ${viewport.width}x${viewport.height} .gpu-proc-scroll -> #mainArea`,
        inner: '#hwGpuDetailHost .gpu-proc-scroll',
        outer: '#mainArea'
      });
    }

    // Network view under this DPI + viewport (expanded adapters, connection table never crushed, chaining when overflowing)
    await page.click('button[data-view="network"]');
    await page.waitForSelector('#netConnTableBody tr');
    const toggleBtn = page.locator('#btnToggleNetAdapters');
    if (await toggleBtn.isVisible() && (await toggleBtn.getAttribute('aria-expanded')) === 'false') {
      await toggleBtn.click();
      await page.waitForTimeout(260);
    }
    await assertNoClippedHiddenAncestors(page, '#view-network', `DPI ${scale}x network`);
    const netM = await scrollMetrics(page, '#netConnTableScroll');
    const minNetH = viewport.height <= 500 ? 150 : 110;
    assert.ok(netM.clientH >= minNetH, `DPI ${scale}x ${viewport.width}x${viewport.height}: #netConnTableScroll crushed to ${netM.clientH}px (min ${minNetH}px)`);
    if ((await scrollMetrics(page, '#mainArea')).max > 20) {
      await assertNestedChain(page, {
        label: `DPI ${scale}x ${viewport.width}x${viewport.height} #netConnTableScroll -> #mainArea`,
        inner: '#netConnTableScroll',
        outer: '#mainArea'
      });
    }

    assert.deepEqual(errors, [], `DPI ${scale}x: zero pageerror expected`);
  } finally {
    await page.close();
  }
}

(async () => {
  const browser = await chromium.launch({
    executablePath: process.env.CHROMIUM,
    ignoreDefaultArgs: ['--hide-scrollbars'],
    args: ['--disable-gpu']
  });
  try {
    // =========================================================================
    // Part A: Full-app 12-scenario suite + Continuous Dynamic Resize at 1x DPI
    // =========================================================================
    const page = await browser.newPage({ viewport: { width: 1280, height: 720 }, deviceScaleFactor: 1 });
    page.setDefaultTimeout(6000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack || e.message));

    await loadUI(page, true, true, false);

    // 1. Computed overscroll-behavior invariants across all static containers
    const obAudit = await page.evaluate(() => {
      const get = sel => [...document.querySelectorAll(sel)].map(el => {
        const cs = getComputedStyle(el);
        return { id: el.id || el.className, y: cs.overscrollBehaviorY, x: cs.overscrollBehaviorX };
      });
      return {
        tables: get('.lx-table-scroll, .table-scroll'),
        roots: get('.main-area, .nav-rail, .drawer-body, .gov-backups-dialog')
      };
    });
    assert.ok(obAudit.tables.length >= 10, `expected >=10 table scroll containers, got ${obAudit.tables.length}`);
    for (const t of obAudit.tables) {
      assert.equal(t.y, 'auto', `table ${t.id} must allow vertical scroll chaining (got ${t.y})`);
      assert.equal(t.x, 'contain', `table ${t.id} must contain horizontal overscroll (got ${t.x})`);
    }
    for (const r of obAudit.roots) {
      assert.equal(r.y, 'contain', `root/overlay ${r.id} must isolate vertical overscroll (got ${r.y})`);
    }

    await seedRichWorkspace(page);

    // 2. Governance Rules 3-level nested scroll chain (.gov-inst-panel -> #govRulesScroll -> #mainArea)
    await page.click('button[data-view="governance"]');
    await page.click('button[data-gov-tab="rules"]');
    await page.waitForSelector('#govRulesBody tr');
    await page.locator('#govRulesBody tr').first().locator('.gov-hit-toggle').click();
    await page.waitForSelector('#govRulesScroll .gov-inst-panel');

    const threeLevel = await page.evaluate(() => ({
      panel: { h: document.querySelector('#govRulesScroll .gov-inst-panel').clientHeight, sh: document.querySelector('#govRulesScroll .gov-inst-panel').scrollHeight },
      table: { h: govRulesScroll.clientHeight, sh: govRulesScroll.scrollHeight },
      main: { h: mainArea.clientHeight, sh: mainArea.scrollHeight }
    }));
    assert.ok(threeLevel.panel.sh > threeLevel.panel.h + 20, 'gov-inst-panel should overflow: ' + JSON.stringify(threeLevel));
    assert.ok(threeLevel.table.sh > threeLevel.table.h + 20, 'govRulesScroll should overflow: ' + JSON.stringify(threeLevel));
    assert.ok(threeLevel.main.sh > threeLevel.main.h + 20, 'mainArea should overflow: ' + JSON.stringify(threeLevel));

    await page.evaluate(() => { mainArea.scrollTop = 0; govRulesScroll.scrollTop = 0; document.querySelector('#govRulesScroll .gov-inst-panel').scrollTop = 0; });
    await page.locator('#govRulesScroll .gov-inst-panel').scrollIntoViewIfNeeded();
    let pHit = false, tHit = false;
    for (let i = 0; i < 30 && !pHit; i++) {
      const pt = await centerOf(page, '#govRulesScroll .gov-inst-panel');
      await wheelStep(page, pt.x, pt.y, 240, 1);
      pHit = (await scrollMetrics(page, '#govRulesScroll .gov-inst-panel')).atBottom;
    }
    assert.ok(pHit, '3-level: .gov-inst-panel must reach bottom');

    const tableBeforeChain = (await scrollMetrics(page, '#govRulesScroll')).top;
    for (let i = 0; i < 30 && !tHit; i++) {
      const pt = await centerOf(page, '#govRulesScroll', 120);
      await wheelStep(page, pt.x, pt.y, 240, 1);
      tHit = (await scrollMetrics(page, '#govRulesScroll')).atBottom;
    }
    assert.ok(tHit, '3-level: #govRulesScroll must reach bottom via chaining');
    assert.ok((await scrollMetrics(page, '#govRulesScroll')).top > tableBeforeChain + 20, '3-level: #govRulesScroll must have scrolled down');

    const mainBeforeChain = (await scrollMetrics(page, '#mainArea')).top;
    for (let i = 0; i < 8; i++) {
      const pt = await centerOf(page, '#govRulesScroll', 140);
      await wheelStep(page, pt.x, pt.y, 240, 1);
    }
    const mainAfterChain = (await scrollMetrics(page, '#mainArea')).top;
    assert.ok(mainAfterChain > mainBeforeChain + 20, `3-level: #mainArea must scroll down via chaining (before=${mainBeforeChain}, after=${mainAfterChain})`);

    // Real-time observation push must preserve all 3 scroll positions
    await page.evaluate(() => {
      mainArea.scrollTop = 90;
      govRulesScroll.scrollTop = 80;
      document.querySelector('#govRulesScroll .gov-inst-panel').scrollTop = 110;
      pushFrame(window.__makeObs(11), 'governance.observation');
    });
    await page.waitForTimeout(80);
    const preserved = await page.evaluate(() => ({
      main: Math.round(mainArea.scrollTop),
      table: Math.round(govRulesScroll.scrollTop),
      panel: Math.round(document.querySelector('#govRulesScroll .gov-inst-panel').scrollTop)
    }));
    assert.equal(preserved.main, 90, 'realtime obs push must preserve #mainArea.scrollTop');
    assert.equal(preserved.table, 80, 'realtime obs push must preserve #govRulesScroll.scrollTop');
    assert.equal(preserved.panel, 110, 'realtime obs push must preserve .gov-inst-panel.scrollTop');

    // Wheel UP across all 3 levels back to top
    for (let i = 0; i < 14; i++) {
      const pt = await centerOf(page, '#govRulesScroll .gov-inst-panel');
      await wheelStep(page, pt.x, pt.y, -240, 1);
    }
    const afterUp3 = await page.evaluate(() => ({
      panel: Math.round(document.querySelector('#govRulesScroll .gov-inst-panel').scrollTop),
      table: Math.round(govRulesScroll.scrollTop),
      main: Math.round(mainArea.scrollTop)
    }));
    assert.equal(afterUp3.panel, 0, '3-level up: .gov-inst-panel should reach 0');
    assert.equal(afterUp3.table, 0, '3-level up: #govRulesScroll should reach 0');
    assert.equal(afterUp3.main, 0, '3-level up: #mainArea should reach 0');

    // 3. Continuous Dynamic Resize across 1440x900 -> 960x600 -> 647x453 -> 520x380 -> 1440x900 on Governance Rules!
    for (const vp of [
      { width: 1440, height: 900 },
      { width: 960, height: 600 },
      { width: 647, height: 453 },
      { width: 520, height: 380 },
      { width: 1440, height: 900 }
    ]) {
      await page.setViewportSize(vp);
      await page.waitForTimeout(60);
      await assertNoClippedHiddenAncestors(page, '#view-governance', `Dynamic resize ${vp.width}x${vp.height} gov-rules`);
      const panelM = await scrollMetrics(page, '#govRulesScroll .gov-inst-panel');
      const tableM = await scrollMetrics(page, '#govRulesScroll');
      assert.ok(panelM.clientH >= 120 && panelM.max > 20, `Dynamic resize ${vp.width}x${vp.height}: .gov-inst-panel scrollbar lost/crushed: ${JSON.stringify(panelM)}`);
      assert.ok(tableM.clientH >= 200 && tableM.max > 20, `Dynamic resize ${vp.width}x${vp.height}: #govRulesScroll scrollbar lost/crushed: ${JSON.stringify(tableM)}`);
      if (vp.width <= 647) {
        await assertNestedChain(page, {
          label: `Dynamic resize ${vp.width}x${vp.height} #govRulesScroll -> #mainArea`,
          inner: '#govRulesScroll',
          outer: '#mainArea'
        });
      }
    }

    // 4. Non-overflowing #govRulesScroll (filtered to 1 unexpanded rule) must STILL chain to #mainArea
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.fill('#govRuleSearch', 'OtherApp1.exe');
    await page.waitForTimeout(80);
    await page.evaluate(() => { mainArea.scrollTop = 0; });
    await assertNestedChain(page, {
      label: 'Non-overflowing #govRulesScroll -> #mainArea',
      inner: '#govRulesScroll',
      outer: '#mainArea',
      requireInnerOverflow: false
    });
    await page.fill('#govRuleSearch', '');
    await page.waitForTimeout(60);

    // 5. Governance Automation (#govLimiters .gov-inst-panel -> #mainArea)
    await page.click('button[data-gov-tab="automation"]');
    await page.waitForSelector('#govLimiters .gov-hit-toggle');
    await page.locator('#govLimiters .gov-hit-toggle').first().click();
    await page.waitForSelector('#govLimiters .gov-inst-panel');
    await assertNestedChain(page, {
      label: 'Automation #govLimiters .gov-inst-panel -> #mainArea',
      inner: '#govLimiters .gov-inst-panel',
      outer: '#mainArea'
    });

    // 6. Governance Action Logs (#govLogsScroll -> #mainArea)
    await page.click('button[data-gov-tab="logs"]');
    await page.waitForSelector('#govLogsBody tr');
    await assertNestedChain(page, {
      label: 'Logs #govLogsScroll -> #mainArea',
      inner: '#govLogsScroll',
      outer: '#mainArea'
    });

    // 7. Rule Editor (.re-matches-panel & .re-sandbox-input -> #mainArea)
    await page.click('button[data-gov-tab="rules"]');
    await page.waitForSelector('#govRulesBody tr');
    await page.locator('#govRulesBody tr').first().getByRole('button', { name: '编辑' }).click();
    await page.waitForSelector('#govEditor:not([hidden])');
    await page.waitForSelector('.re-matches-toggle:not([hidden])');
    await page.click('.re-matches-toggle');
    await page.waitForSelector('.re-matches-panel:not([hidden])');
    await page.waitForTimeout(260);
    await assertNestedChain(page, {
      label: 'RuleEditor .re-matches-panel -> #mainArea',
      inner: '.re-matches-panel',
      outer: '#mainArea'
    });

    await page.click('.re-sandbox-toggle');
    await page.waitForSelector('.re-sandbox-input');
    await page.waitForTimeout(260);
    await page.fill('.re-sandbox-input', Array.from({ length: 14 }, (_, i) => `D:\\Apps\\Suite\\WorkerApp${i}.exe`).join('\n'));
    await assertNestedChain(page, {
      label: 'RuleEditor .re-sandbox-input -> #mainArea',
      inner: '.re-sandbox-input',
      outer: '#mainArea'
    });
    await page.click('#govCancel');
    await page.waitForSelector('#govEditor', { state: 'hidden' });

    // 8. Backups Modal Dialog (#govBackupsDialog section) — scrolls internally & ZERO background leak
    await page.setViewportSize({ width: 960, height: 480 });
    await page.waitForTimeout(80);
    await page.evaluate(() => { mainArea.scrollTop = 100; });
    await page.click('#govBackupsBtn');
    await page.waitForSelector('#govBackupsDialog[open] .gov-backup-row');
    const secPt = await centerOf(page, '#govBackupsDialog section');
    for (let i = 0; i < 12; i++) await wheelStep(page, secPt.x, secPt.y, 240, 1);
    const bkRes = await page.evaluate(() => ({
      secTop: Math.round(document.querySelector('#govBackupsDialog section').scrollTop),
      secMax: Math.round(document.querySelector('#govBackupsDialog section').scrollHeight - document.querySelector('#govBackupsDialog section').clientHeight),
      mainTop: Math.round(mainArea.scrollTop)
    }));
    assert.ok(bkRes.secMax > 20 && bkRes.secTop >= bkRes.secMax - 2, 'backups dialog section must scroll to bottom: ' + JSON.stringify(bkRes));
    assert.equal(bkRes.mainTop, 100, 'modal dialog must NOT leak scroll to background #mainArea');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(180);

    // 9. Settings (#spikeTableScroll -> #mainArea)
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.click('button[data-view="settings"]');
    await page.waitForSelector('#spikeTableBody tr');
    await page.evaluate(() => { mainArea.scrollTop = 0; });
    await assertNestedChain(page, {
      label: 'Settings #spikeTableScroll -> #mainArea',
      inner: '#spikeTableScroll',
      outer: '#mainArea',
      requireInnerOverflow: false
    });

    // 10. Hardware Overview (#hwDiskOverviewScroll & .hw-mem-body at 1280x600 / 1120x520) & GPU Cockpit narrow/short anti-clipping + chaining!
    await page.click('button[data-view="hardware"]');
    await page.waitForSelector('#hwDiskOverviewScroll');
    for (const vp of [{ width: 1280, height: 600 }, { width: 1120, height: 520 }]) {
      await page.setViewportSize(vp);
      await page.waitForTimeout(70);
      await assertNoClippedHiddenAncestors(page, '#view-hardware', `hw-all ${vp.width}x${vp.height}`);
      const memInfo = await page.evaluate(() => {
        const el = document.querySelector('#view-hardware .hw-mem-body');
        const cs = getComputedStyle(el);
        return { ovY: cs.overflowY, obY: cs.overscrollBehaviorY, ch: el.clientHeight, sh: el.scrollHeight };
      });
      assert.equal(memInfo.ovY, 'auto', `hw-all ${vp.width}x${vp.height}: .hw-mem-body must have overflow-y: auto`);
      assert.equal(memInfo.obY, 'auto', `hw-all ${vp.width}x${vp.height}: .hw-mem-body must allow vertical chaining`);
      if ((await scrollMetrics(page, '#mainArea')).max > 20) {
        await assertNestedChain(page, {
          label: `hw-all ${vp.width}x${vp.height} .hw-mem-body -> #mainArea`,
          inner: '#view-hardware .hw-mem-body',
          outer: '#mainArea',
          requireInnerOverflow: false
        });
      }
    }

    await page.setViewportSize({ width: 960, height: 520 });
    await page.waitForTimeout(70);
    await page.evaluate(() => { mainArea.scrollTop = 0; });
    await assertNestedChain(page, {
      label: 'Hardware overview #hwDiskOverviewScroll -> #mainArea',
      inner: '#hwDiskOverviewScroll',
      outer: '#mainArea',
      requireInnerOverflow: false
    });

    await page.click('button[data-hw-tab="gpu"]');
    await page.evaluate(() => { pushFrame({ ...sample, frameSeq: 15 }); });
    await page.waitForSelector('#hwGpuDetailHost .gpu-proc-scroll');
    for (const vp of [{ width: 1440, height: 900 }, { width: 1080, height: 640 }, { width: 647, height: 453 }, { width: 520, height: 380 }]) {
      await page.setViewportSize(vp);
      await page.waitForTimeout(70);
      await assertNoClippedHiddenAncestors(page, '#view-hardware', `GPU cockpit ${vp.width}x${vp.height}`);
      const scrM = await scrollMetrics(page, '#hwGpuDetailHost .gpu-proc-scroll');
      assert.ok(scrM.clientH >= 100, `GPU cockpit ${vp.width}x${vp.height}: .gpu-proc-scroll crushed to ${scrM.clientH}px`);
    }
    // Verify BOTH .gpu-engine-list AND .gpu-proc-scroll chain cleanly to #mainArea at 647x453!
    await page.setViewportSize({ width: 647, height: 453 });
    await page.waitForTimeout(70);
    await assertNestedChain(page, {
      label: 'GPU cockpit 647x453 .gpu-engine-list -> #mainArea',
      inner: '#hwGpuDetailHost .gpu-engine-list',
      outer: '#mainArea'
    });
    await assertNestedChain(page, {
      label: 'GPU cockpit 647x453 .gpu-proc-scroll -> #mainArea',
      inner: '#hwGpuDetailHost .gpu-proc-scroll',
      outer: '#mainArea'
    });

    // 11. Short-window Network (multi-adapter expanded at 647x453 & 520x380) & Startup -> #mainArea
    await page.click('button[data-view="network"]');
    await page.waitForSelector('#netConnTableBody tr');
    const netToggle = page.locator('#btnToggleNetAdapters');
    if (await netToggle.isVisible() && (await netToggle.getAttribute('aria-expanded')) === 'false') {
      await netToggle.click();
      await page.waitForTimeout(260);
    }
    for (const vp of [{ width: 647, height: 453 }, { width: 520, height: 380 }]) {
      await page.setViewportSize(vp);
      await page.waitForTimeout(70);
      await assertNoClippedHiddenAncestors(page, '#view-network', `Network expanded ${vp.width}x${vp.height}`);
      const connM = await scrollMetrics(page, '#netConnTableScroll');
      assert.ok(connM.clientH >= 150, `Network expanded ${vp.width}x${vp.height}: #netConnTableScroll crushed to ${connM.clientH}px`);
      await assertNestedChain(page, {
        label: `Network expanded ${vp.width}x${vp.height} #netAdaptersGrid -> #mainArea`,
        inner: '#netAdaptersGrid',
        outer: '#mainArea'
      });
      await assertNestedChain(page, {
        label: `Network expanded ${vp.width}x${vp.height} #netConnTableScroll -> #mainArea`,
        inner: '#netConnTableScroll',
        outer: '#mainArea'
      });
    }

    await page.setViewportSize({ width: 960, height: 453 });
    await page.click('button[data-view="startup"]');
    await page.waitForSelector('#startupTableBody tr');
    await page.evaluate(() => { mainArea.scrollTop = 0; });
    await assertNestedChain(page, {
      label: 'Short-window Startup #startupTableScroll -> #mainArea',
      inner: '#startupTableScroll',
      outer: '#mainArea'
    });

    // 12. Suspended Ledger popover (.portal-popover + .ledger-items) isolation & Overview virtual scroll + Ultra-short Drawer Network chaining
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.click('button[data-view="settings"]');
    await page.evaluate(() => {
      mainArea.scrollTop = 120;
      pushFrame({ ...sample, frameSeq: 16, suspendedLedgerCount: 15 });
    });
    await page.waitForSelector('#btnSuspendedPill:not([hidden])');
    await page.click('#btnSuspendedPill');
    await page.waitForSelector('.ledger-items .ledger-row');
    const ledgerCheck = await page.evaluate(() => {
      const pop = document.querySelector('.portal-popover');
      const items = document.querySelector('.ledger-items');
      return {
        popY: getComputedStyle(pop).overscrollBehaviorY,
        itemsY: getComputedStyle(items).overscrollBehaviorY
      };
    });
    assert.equal(ledgerCheck.popY, 'contain', 'portal-popover must isolate overscroll');
    assert.equal(ledgerCheck.itemsY, 'auto', 'ledger-items must chain to parent popover');
    const ledgerPt = await centerOf(page, '.ledger-items');
    for (let i = 0; i < 10; i++) await wheelStep(page, ledgerPt.x, ledgerPt.y, 240, 1);
    assert.equal(Math.round(await page.evaluate(() => mainArea.scrollTop)), 120, 'ledger popover must NOT leak scroll to background #mainArea');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(160);

    // Overview virtual list + ultra-short 520x380 anti-crush & nested chain (both standard & compact modes!)
    await page.click('button[data-view="overview"]');
    await page.waitForSelector('#procTableBody tr');
    const procPt = await centerOf(page, '#procTableScroll');
    await wheelStep(page, procPt.x, procPt.y, 320, 4);
    const procScroll = await scrollMetrics(page, '#procTableScroll');
    assert.ok(procScroll.top > 100, 'Overview virtual #procTableScroll must scroll smoothly: ' + JSON.stringify(procScroll));

    await page.setViewportSize({ width: 520, height: 380 });
    await page.waitForTimeout(80);
    for (const hMode of ['standard', 'compact']) {
      await page.evaluate(m => { document.getElementById('view-overview').dataset.headerMode = m; }, hMode);
      await page.waitForTimeout(60);
      await assertNoClippedHiddenAncestors(page, '#view-overview', `Overview 520x380 (${hMode})`);
      const ovProcM = await scrollMetrics(page, '#procTableScroll');
      assert.ok(ovProcM.clientH >= 150, `Overview 520x380 (${hMode}): #procTableScroll crushed to ${ovProcM.clientH}px`);
      await assertNestedChain(page, {
        label: `Overview 520x380 (${hMode}) #procTableScroll -> #mainArea`,
        inner: '#procTableScroll',
        outer: '#mainArea'
      });
    }

    await page.setViewportSize({ width: 1280, height: 720 });
    await page.waitForTimeout(60);
    await page.locator('#procTableBody tr').first().click();
    await page.waitForSelector('#inspectorDrawer.open');
    await page.click('#dtabNet');
    await page.waitForSelector('.drawer-net-scroll');
    await page.setViewportSize({ width: 520, height: 380 });
    await page.waitForTimeout(80);
    const drawerNetM = await scrollMetrics(page, '.drawer-net-scroll');
    assert.ok(drawerNetM.clientH >= 120, `Ultra-short 520x380 drawer-net-scroll must stay usable >=120px, got ${drawerNetM.clientH}px`);
    await assertNestedChain(page, {
      label: 'Ultra-short 520x380 .drawer-net-scroll -> #drawerBody',
      inner: '.drawer-net-scroll',
      outer: '#drawerBody'
    });

    assert.deepEqual(errors, [], 'Zero page errors expected in Part A');
    await page.close();

    // =========================================================================
    // Part B: Multi-DPI Scaling Matrix (deviceScaleFactor: 1 / 1.25 / 1.5 / 2)
    // =========================================================================
    await runDpiMatrixCheck(browser, 1, { width: 1280, height: 720 });
    await runDpiMatrixCheck(browser, 1.25, { width: 1024, height: 640 });
    await runDpiMatrixCheck(browser, 1.5, { width: 854, height: 540 });
    await runDpiMatrixCheck(browser, 2, { width: 647, height: 453 });

    console.log('Nested scroll chaining, dynamic resize, multi-DPI (1/1.25/1.5/2), anti-clipping & overlay isolation passed.');
  } finally {
    await browser.close();
  }
})().catch(error => {
  console.error(error);
  process.exitCode = 1;
});
