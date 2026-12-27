// Comprehensive offscreen Playwright verification for Governance & UX Optimization Wave (UI-1 ~ UI-9).
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

const SHOT_DIR = process.env.CORESPEC_QA_SHOT_DIR || '';

async function saveShot(page, filename, settleMs = 0) {
  if (!SHOT_DIR) return;
  if (settleMs > 0) await page.waitForTimeout(settleMs);
  fs.mkdirSync(SHOT_DIR, { recursive: true });
  await page.screenshot({ path: path.join(SHOT_DIR, filename), fullPage: false });
}

function parseRgb(str) {
  const m = String(str || '').match(/rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)/i);
  if (!m) return null;
  return { r: Number(m[1]), g: Number(m[2]), b: Number(m[3]), a: m[4] == null ? 1 : Number(m[4]) };
}

function luminance({ r, g, b }) {
  const f = v => {
    const s = v / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  };
  return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
}

function contrastRatio(fg, bg) {
  const l1 = luminance(fg);
  const l2 = luminance(bg);
  return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
}

function blendOver(fg, bg) {
  const a = fg.a;
  return {
    r: fg.r * a + bg.r * (1 - a),
    g: fg.g * a + bg.g * (1 - a),
    b: fg.b * a + bg.b * (1 - a),
    a: 1
  };
}

async function effectiveBg(locator) {
  return locator.evaluate(el => {
    let cur = el;
    const layers = [];
    while (cur && cur.nodeType === 1) {
      const bg = getComputedStyle(cur).backgroundColor;
      if (bg && bg !== 'rgba(0, 0, 0, 0)' && bg !== 'transparent') layers.push(bg);
      cur = cur.parentElement;
    }
    return { fg: getComputedStyle(el).color, layers };
  });
}

async function computeContrast(locator) {
  const { fg, layers } = await effectiveBg(locator);
  let bg = { r: 10, g: 16, b: 22, a: 1 };
  for (let i = layers.length - 1; i >= 0; i--) {
    const c = parseRgb(layers[i]);
    if (c) bg = blendOver(c, bg);
  }
  const fgRgb = parseRgb(fg);
  assert.ok(fgRgb, `Unable to parse foreground color: ${fg}`);
  return contrastRatio(blendOver(fgRgb, bg), bg);
}

function buildRichGovFixture() {
  const rules = [
    {
      id: 'r-wv',
      enabled: true,
      matchMode: 'name',
      pattern: 'msedgewebview2.exe',
      note: '降级 WebView2 后台',
      ecoMode: true,
      cpuPriority: 'idle',
      forceScope: false
    },
    {
      id: 'r-game',
      enabled: true,
      matchMode: 'name',
      pattern: 'GameMain.exe',
      note: '主力游戏优先',
      cpuPriority: 'high',
      performanceMode: true
    },
    {
      id: 'r-shadowed',
      enabled: true,
      matchMode: 'name',
      pattern: 'GameMain.exe',
      note: '备选游戏低优',
      cpuPriority: 'below_normal'
    },
    {
      id: 'r-unnamed',
      enabled: true,
      matchMode: 'name',
      pattern: 'PlainApp.exe',
      note: '',
      cpuPriority: 'normal'
    }
  ];

  const state = {
    config: {
      masterEnabled: true,
      recalibrateAffinity: false,
      proBalance: {
        enabled: false, excludeForeground: true, cpuTotalThresholdPct: 80, processCpuThresholdPct: 10,
        triggerHoldSec: 3, restoreTotalThresholdPct: 60, restoreHoldSec: 5, cooldownSec: 15,
        excludeServices: true, action: 'below_normal'
      },
      smartTrim: { enabled: false, excludeForeground: true, ramThresholdPct: 85, minWorkingSetMb: 512, cooldownMin: 10 },
      performanceMode: { enabled: true, targetPlanGuid: null },
      rules,
      cpuLimiterRules: [
        { id: 'lim-1', enabled: true, matchMode: 'name', pattern: 'Render.exe', note: '渲染防爆核', cpuThresholdPct: 75, triggerSeconds: 5 }
      ],
      watchdogRules: [
        { id: 'wd-1', enabled: true, matchMode: 'name', pattern: 'Leaky.exe', note: '泄漏看门狗', metric: 'private_ws_mb', threshold: 2048, durationSeconds: 5, action: 'log' }
      ]
    },
    summary: { masterEnabled: true },
    powerPlans: [],
    actionLog: [
      {
        id: 'log-1', timestampMs: 149000, timeLabel: '08:00:49', category: 'Always',
        ruleId: 'r-game', processName: 'GameMain.exe', pid: 2101, action: 'priority',
        outcome: 'APPLIED', detail: '应用高优先级'
      }
    ]
  };

  const observation = {
    configRevision: 1,
    sampleSeq: 42,
    sampleTimestampMs: 149000,
    live: true,
    reason: '',
    masterEnabled: true,
    masterOffReason: '',
    summaryCounts: { matchedInstances: 4, appliedInstances: 3, skippedInstances: 2 },
    performanceTriggers: [{ ruleId: 'r-game', ruleNote: '主力游戏优先', pattern: 'GameMain.exe', matchCount: 1 }],
    byRule: {
      'r-wv': {
        ruleId: 'r-wv', kind: 'Rule', rank: 1, enabled: true, isWhitelist: false,
        totalMatchedCount: 4, effectiveCount: 2, shadowedCount: 0, skippedCount: 2,
        pendingCount: 0, conflictCount: 0, protectedSkippedCount: 1, selfSkippedCount: 1,
        instancesTruncated: false, liveShadowSources: [], hollowShadowWarning: null,
        instances: [
          {
            pid: 2001, createTime: '133456789012340001', name: 'msedgewebview2.exe',
            exePath: 'C:\\Program Files\\External\\msedgewebview2.exe',
            status: 'effective', statusLabel: '已生效', detail: '已应用效率模式与空闲优先级',
            isProtected: false, scopeCode: null, winnerRuleId: null, winnerRank: null, winnerPattern: null, winnerNote: null
          },
          {
            pid: 2002, createTime: '133456789012340002', name: 'msedgewebview2.exe',
            exePath: 'C:\\Program Files\\CoreSpec\\msedgewebview2.exe',
            status: 'skipped_scope', statusLabel: '自身保护',
            detail: '核鉴自身及内嵌界面进程（防界面死锁 · 永久锁定，强制启用不生效）',
            isProtected: true, scopeCode: 'SCOPE_SELF', winnerRuleId: null, winnerRank: null, winnerPattern: null, winnerNote: null
          },
          {
            pid: 2003, createTime: '133456789012340003', name: 'msedgewebview2.exe',
            exePath: 'C:\\Program Files\\Service\\msedgewebview2.exe',
            status: 'skipped_scope', statusLabel: '范围跳过',
            detail: '目标属于其他会话',
            isProtected: false, scopeCode: 'SCOPE_OTHER_SESSION', winnerRuleId: null, winnerRank: null, winnerPattern: null, winnerNote: null
          }
        ]
      },
      'r-game': {
        ruleId: 'r-game', kind: 'Rule', rank: 2, enabled: true, isWhitelist: false,
        totalMatchedCount: 1, effectiveCount: 1, shadowedCount: 0, skippedCount: 0,
        pendingCount: 0, conflictCount: 0, protectedSkippedCount: 0, selfSkippedCount: 0,
        instancesTruncated: false, liveShadowSources: [], hollowShadowWarning: null,
        instances: [
          {
            pid: 2101, createTime: '133456789012340101', name: 'GameMain.exe',
            exePath: 'D:\\Games\\GameMain.exe',
            status: 'effective', statusLabel: '已生效', detail: '已应用高优先级',
            isProtected: false, scopeCode: null, winnerRuleId: null, winnerRank: null, winnerPattern: null, winnerNote: null
          }
        ]
      },
      'r-shadowed': {
        ruleId: 'r-shadowed', kind: 'Rule', rank: 3, enabled: true, isWhitelist: false,
        totalMatchedCount: 1, effectiveCount: 0, shadowedCount: 1, skippedCount: 0,
        pendingCount: 0, conflictCount: 0, protectedSkippedCount: 0, selfSkippedCount: 0,
        instancesTruncated: false,
        liveShadowedBy: [{ ruleId: 'r-game', rank: 2, pattern: 'GameMain.exe', note: '主力游戏优先', count: 1 }],
        hollowShadowWarning: null,
        instances: [
          {
            pid: 2101, createTime: '133456789012340101', name: 'GameMain.exe',
            exePath: 'D:\\Games\\GameMain.exe',
            status: 'shadowed', statusLabel: '被 #2 遮蔽',
            detail: '已被 #2「主力游戏优先」优先接管',
            isProtected: false, scopeCode: null,
            winnerRuleId: 'r-game', winnerRank: 2, winnerPattern: 'GameMain.exe', winnerNote: '主力游戏优先'
          }
        ]
      },
      'r-unnamed': {
        ruleId: 'r-unnamed', kind: 'Rule', rank: 4, enabled: true, isWhitelist: false,
        totalMatchedCount: 0, effectiveCount: 0, shadowedCount: 0, skippedCount: 0,
        pendingCount: 0, conflictCount: 0, protectedSkippedCount: 0, selfSkippedCount: 0,
        instancesTruncated: false, liveShadowSources: [], hollowShadowWarning: null,
        instances: []
      }
    },
    byProcess: {
      '2101:133456789012340101': {
        key: '2101:133456789012340101',
        effectiveSummary: '主规则 #2「主力游戏优先」（已生效）',
        entries: [
          { ruleId: 'r-game', kind: 'Rule', rank: 2, pattern: 'GameMain.exe', note: '主力游戏优先', status: 'effective', statusLabel: '已生效', detail: '已应用高优先级', scopeCode: null },
          { ruleId: 'r-shadowed', kind: 'Rule', rank: 3, pattern: 'GameMain.exe', note: '备选游戏低优', status: 'shadowed', statusLabel: '被 #2 遮蔽', detail: '已被 #2「主力游戏优先」优先接管', scopeCode: null }
        ]
      },
      '2003:133456789012340003': {
        key: '2003:133456789012340003',
        effectiveSummary: '主规则 #1「降级 WebView2 后台」（范围跳过）',
        entries: [
          { ruleId: 'r-wv', kind: 'Rule', rank: 1, pattern: 'msedgewebview2.exe', note: '降级 WebView2 后台', status: 'skipped_scope', statusLabel: '范围跳过', detail: '目标属于其他会话', scopeCode: 'SCOPE_OTHER_SESSION' }
        ]
      }
    }
  };

  return { state, observation };
}

async function setupRichPage(browser, viewport = { width: 1280, height: 800 }, contextOpts = {}) {
  const context = await browser.newContext({ viewport, ...contextOpts });
  const page = await context.newPage();
  page.setDefaultTimeout(6000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack || e.message));

  await loadUI(page, true, true, false);
  const govData = buildRichGovFixture();

  await page.evaluate(({ govData }) => {
    window.__govState = govData.state;
    window.__govObs = govData.observation;

    const procs = [
      { key: '2101:133456789012340101', pid: 2101, parentPid: 4, createTime: '133456789012340101', name: 'GameMain.exe', category: 'game', riskLevel: 'L0', sessionId: 1, cpuPct: 38.4, equivCores: 1.5, privateWsMb: 1200, workingSetMb: 1400, commitMb: 1500, commitRatio: 1.07, ioReadMbSec: 4, ioWriteMbSec: 1, threads: 32, handles: 420, rowState: 'normal', exePath: 'D:\\Games\\GameMain.exe' },
      { key: '2002:133456789012340002', pid: 2002, parentPid: 100, createTime: '133456789012340002', name: 'msedgewebview2.exe', category: 'browser', riskLevel: 'L0', sessionId: 1, isSelfOrOwned: true, cpuPct: 2.1, equivCores: 0.1, privateWsMb: 90, workingSetMb: 100, commitMb: 110, commitRatio: 1.1, ioReadMbSec: 0, ioWriteMbSec: 0, threads: 14, handles: 220, rowState: 'normal', exePath: 'C:\\Program Files\\CoreSpec\\msedgewebview2.exe' },
      { key: '2003:133456789012340003', pid: 2003, parentPid: 800, createTime: '133456789012340003', name: 'msedgewebview2.exe', category: 'browser', riskLevel: 'L0', sessionId: 0, isSelfOrOwned: false, cpuPct: 4.5, equivCores: 0.2, privateWsMb: 140, workingSetMb: 160, commitMb: 170, commitRatio: 1.1, ioReadMbSec: 0.5, ioWriteMbSec: 0.2, threads: 18, handles: 260, rowState: 'normal', exePath: 'C:\\Program Files\\Service\\msedgewebview2.exe' },
      { key: '3001:133456789012340301', pid: 3001, parentPid: 500, createTime: '133456789012340301', name: 'DefenderPPL.exe', category: 'system', riskLevel: 'L1', sessionId: 0, isSelfOrOwned: false, cpuPct: 3.0, equivCores: 0.1, privateWsMb: 180, workingSetMb: 200, commitMb: 220, commitRatio: 1.1, ioReadMbSec: 0, ioWriteMbSec: 0, threads: 12, handles: 310, rowState: 'normal', exePath: '' },
      { key: '3002:133456789012340302', pid: 3002, parentPid: 600, createTime: '133456789012340302', name: 'AdminService.exe', category: 'system', riskLevel: 'L0', sessionId: 0, isSelfOrOwned: false, cpuPct: 1.8, equivCores: 0.1, privateWsMb: 64, workingSetMb: 72, commitMb: 80, commitRatio: 1.1, ioReadMbSec: 0, ioWriteMbSec: 0, threads: 8, handles: 150, rowState: 'normal', exePath: '' },
      { key: '567:133456789012340567', pid: 567, parentPid: 4, createTime: '133456789012340567', name: 'Example.exe', category: 'app', riskLevel: 'L0', sessionId: 1, cpuPct: 5.0, equivCores: 0.2, privateWsMb: 40, workingSetMb: 48, commitMb: 55, commitRatio: 1.1, ioReadMbSec: 1, ioWriteMbSec: 0, threads: 4, handles: 40, rowState: 'normal', exePath: 'C:\\Apps\\Example.exe' },
      { key: '4001:133456789012340401', pid: 4001, parentPid: 4, createTime: '133456789012340401', name: 'ExitedApp.exe', category: 'app', riskLevel: 'L0', sessionId: 1, cpuPct: 0, equivCores: 0, privateWsMb: 0, workingSetMb: 0, commitMb: 0, commitRatio: 0, ioReadMbSec: 0, ioWriteMbSec: 0, threads: 0, handles: 0, rowState: 'grace_exited', exePath: 'C:\\Apps\\ExitedApp.exe' }
    ];

    sample.selfSessionId = 1;
    sample.totalProcessCount = procs.length;
    sample.processes = procs;
    window.__detailByKey = {
      '2101:133456789012340101': { pid: 2101, createTime: '133456789012340101', name: 'GameMain.exe', exePath: 'D:\\Games\\GameMain.exe', readReason: 'ok', isSelfOrOwned: false, isCritical: false, isWindowsProtected: false, sessionId: 1, priorityName: '高', ioPriority: 2, memoryPriority: 5, gpuPriority: 2, gpuPrioritySupported: true, gpuPriorityReason: 'ok', affinityMask: '15', systemAffinityMask: '15', defaultCpuSetIds: [], services: [] },
      '2002:133456789012340002': { pid: 2002, createTime: '133456789012340002', name: 'msedgewebview2.exe', exePath: 'C:\\Program Files\\CoreSpec\\msedgewebview2.exe', readReason: 'ok', isSelfOrOwned: true, isCritical: false, isWindowsProtected: false, sessionId: 1, priorityName: '正常', ioPriority: 2, memoryPriority: 5, services: [] },
      '2003:133456789012340003': { pid: 2003, createTime: '133456789012340003', name: 'msedgewebview2.exe', exePath: 'C:\\Program Files\\Service\\msedgewebview2.exe', readReason: 'ok', isSelfOrOwned: false, isCritical: false, isWindowsProtected: false, sessionId: 0, isCrossScopeCandidate: true, priorityName: '正常', ioPriority: 2, memoryPriority: 5, services: [] },
      '3001:133456789012340301': { pid: 3001, createTime: '133456789012340301', name: 'DefenderPPL.exe', exePath: '', readReason: 'access_denied', isSelfOrOwned: false, isCritical: false, isWindowsProtected: true, sessionId: 0, services: [] },
      '3002:133456789012340302': { pid: 3002, createTime: '133456789012340302', name: 'AdminService.exe', exePath: '', readReason: 'access_denied', isSelfOrOwned: false, isCritical: false, isWindowsProtected: false, sessionId: 0, isCrossScopeCandidate: true, services: [] },
      '567:133456789012340567': { pid: 567, createTime: '133456789012340567', name: 'Example.exe', exePath: 'C:\\Apps\\Example.exe', readReason: 'ok', isSelfOrOwned: false, isCritical: false, isWindowsProtected: false, sessionId: 1, priorityName: '正常', ioPriority: 2, memoryPriority: 5, gpuPriority: 2, gpuPrioritySupported: true, gpuPriorityReason: 'ok', affinityMask: '15', systemAffinityMask: '15', defaultCpuSetIds: [], services: [] },
      '4001:133456789012340401': { pid: 4001, createTime: '133456789012340401', name: 'ExitedApp.exe', exePath: 'C:\\Apps\\ExitedApp.exe', readReason: 'exited', isSelfOrOwned: false, isCritical: false, services: [] }
    };

    const origPost = chrome.webview.postMessage.bind(chrome.webview);
    window.__replayAliveFlag = true;
    chrome.webview.postMessage = message => {
      const { cmd, reqId, payload } = message;
      if (cmd === 'history.leaders') {
        sent.push({ cmd, payload });
        const list = (payload?.timestamps || []).map(ts => ({
          timestampMs: ts,
          cpu: { name: 'GameMain.exe', pid: 2101, value: 38.4, createTime: '133456789012340101' },
          mem: { name: 'GameMain.exe', pid: 2101, value: 1200, createTime: '133456789012340101' },
          commit: { name: 'GameMain.exe', pid: 2101, value: 1500, createTime: '133456789012340101' },
          disk: { name: 'Example.exe', pid: 567, value: 12.5, createTime: '133456789012340567' },
          net: null
        }));
        queueMicrotask(() => pushMessage({ type: 'reply', ok: true, reqId, data: list }));
        return;
      }
      if (cmd === 'process.inspect') {
        sent.push({ cmd, payload });
        const key = `${payload.pid}:${payload.createTime}`;
        const data = window.__detailByKey[key] || { pid: payload.pid, createTime: payload.createTime, name: payload.name || 'Unknown.exe', readReason: 'ok', isSelfOrOwned: false, isCritical: false, isWindowsProtected: false, sessionId: 1, services: [] };
        queueMicrotask(() => pushMessage({ type: 'reply', ok: true, reqId, data }));
        return;
      }
      if (cmd === 'view.state') {
        sent.push({ cmd, payload });
        const isRep = Boolean(payload.replayOffsetSec > 0 || payload.replayTimestampMs > 0);
        if (isRep) {
          const idx = sample.timeline.findIndex(t => t.timestampMs === payload.replayTimestampMs);
          const tick = sample.timeline[idx >= 0 ? idx : 18];
          const selKey = payload.selectedKey || '';
          const selProc = selKey ? sample.processes.find(p => p.key === selKey) || null : null;
          const data = {
            ...sample,
            timestampMs: tick.timestampMs,
            isReplay: true,
            replayOffsetSec: Math.max(1, sample.timeline.length - (idx >= 0 ? idx : 18) - 1),
            selectedProcess: selProc,
            selectedLiveAlive: selKey ? window.__replayAliveFlag : null
          };
          queueMicrotask(() => pushMessage({ type: 'reply', ok: true, reqId, data }));
          return;
        }
        let filtered = sample.processes.slice();
        if (payload.category && payload.category !== 'all') {
          filtered = filtered.filter(p => p.category === payload.category);
        }
        if (payload.search) {
          const q = payload.search.toLowerCase();
          filtered = filtered.filter(p => p.name.toLowerCase().includes(q) || String(p.pid).includes(q));
        }
        if (payload.locateKey && !filtered.some(p => p.key === payload.locateKey)) {
          const located = sample.processes.find(p => p.key === payload.locateKey);
          if (located) filtered.push(located);
        }
        const selProc = payload.selectedKey ? (sample.processes.find(p => p.key === payload.selectedKey) || null) : null;
        const data = { ...sample, isReplay: false, replayOffsetSec: 0, processes: filtered, selectedProcess: selProc };
        queueMicrotask(() => pushMessage({ type: 'reply', ok: true, reqId, data }));
        return;
      }
      return origPost(message);
    };

    fixture['governance.getState'] = { data: govData.state };
    fixture['governance.getObservation'] = { data: govData.observation };
    fixture['governance.upsertRule'] = { data: govData.state };
    fixture['governance.dryRun'] = {
      data: {
        valid: true,
        liveAvailable: true,
        addedCount: 0,
        removedCount: 0,
        winnerChangeCount: 1,
        totalAffected: 1,
        winnerChanges: [
          { pid: 2101, createTime: '133456789012340101', name: 'GameMain.exe', fromRuleId: 'r-game', fromRank: 2, fromPattern: 'GameMain.exe', fromNote: '主力游戏优先', toRuleId: 'draft', toRank: 1, toPattern: 'GameMain.exe', toNote: '新插队规则' }
        ],
        newlyMatched: [],
        newlyUnmatched: []
      }
    };
    fixture['process.ruleTargets'] = {
      data: [
        { pid: 2101, createTime: '133456789012340101', name: 'GameMain.exe', exePath: 'D:\\Games\\GameMain.exe', isSelfOrOwned: false, isCritical: false, riskLevel: 'L0' },
        { pid: 2001, createTime: '133456789012340001', name: 'msedgewebview2.exe', exePath: 'C:\\Program Files\\External\\msedgewebview2.exe', isSelfOrOwned: false, isCritical: false, riskLevel: 'L0' }
      ]
    };
    fixture['history.leaders'] = {
      data: [
        {
          timestampMs: sample.timeline[18].timestampMs,
          cpu: { name: 'GameMain.exe', pid: 2101, value: 38.4, createTime: '133456789012340101' },
          mem: { name: 'GameMain.exe', pid: 2101, value: 1200, createTime: '133456789012340101' },
          commit: { name: 'GameMain.exe', pid: 2101, value: 1500, createTime: '133456789012340101' },
          disk: { name: 'Example.exe', pid: 567, value: 12.5, createTime: '133456789012340567' },
          net: null
        }
      ]
    };
    fixture['history.releaseReviewPin'] = { data: { released: true } };

    pushFrame(sample);
    pushFrame(govData.state, 'governance.changed');
    pushFrame(govData.observation, 'governance.observationChanged');
  }, { govData });

  return { context, page, errors };
}

async function testUi1ToUi4(browser) {
  const { context, page, errors } = await setupRichPage(browser, { width: 1280, height: 800 });
  try {
    const $ = s => page.locator(s);

    // Navigate to Governance -> Rules
    await $('.nav-item[data-view=governance]').click();
    await $('[data-gov-tab=rules]').click();
    await $('#govRulesBody tr[data-rule-id="r-wv"]').waitFor();

    // UI-1: Self protection split & compact capsule
    const wvCapsule = $('#govRulesBody tr[data-rule-id="r-wv"] .gov-hit-toggle');
    await wvCapsule.waitFor();
    const capsuleOverflow = await wvCapsule.evaluate(el => el.scrollWidth > el.clientWidth + 2);
    assert.equal(capsuleOverflow, false, 'UI-1: rule capsule must not overflow horizontally');
    assert.match((await wvCapsule.getAttribute('title')) || '', /核鉴自身 1/);

    await wvCapsule.click();
    const breakdown = $('#govRulesBody .gov-inst-breakdown');
    await breakdown.waitFor();
    const breakdownText = await breakdown.textContent();
    assert.match(breakdownText, /已生效 2/);
    assert.match(breakdownText, /核鉴自身永久保护 1/);
    assert.match(breakdownText, /可强制跨边界跳过 1/);

    const instRows = $('#govRulesBody .gov-inst-item');
    const selfRow = instRows.filter({ hasText: '2002' });
    assert.match(await selfRow.textContent(), /自身保护/);
    assert.match(await selfRow.textContent(), /核鉴自身及内嵌界面进程/);
    assert.equal(await selfRow.getByRole('button', { name: /强制启用/ }).count(), 0, 'UI-1: self-protected row must NOT have ForceScope button');

    const crossRow = instRows.filter({ hasText: '2003' });
    assert.equal(await crossRow.getByRole('button', { name: /强制启用/ }).count(), 1, 'UI-1: cross-session row MUST offer ForceScope button');

    await saveShot(page, '01-gov-rules-and-self-split.png');

    // UI-3: Rule name primary column, typography, contrast, zero .gov-note-tag, whole-app named shadowing
    assert.equal(await $('.gov-note-tag').count(), 0, 'UI-3: legacy .gov-note-tag must be completely removed');

    const gameTitle = $('#govRulesBody tr[data-rule-id="r-game"] .gov-rule-title');
    const gameSub = $('#govRulesBody tr[data-rule-id="r-game"] .gov-rule-sub');
    assert.equal((await gameTitle.textContent()).trim(), '主力游戏优先');
    assert.equal((await gameSub.textContent()).trim(), 'GameMain.exe');

    const titleMetrics = await gameTitle.evaluate(el => {
      const cs = getComputedStyle(el);
      return { fontSize: parseFloat(cs.fontSize), fontWeight: Number(cs.fontWeight) };
    });
    const subMetrics = await gameSub.evaluate(el => ({ fontSize: parseFloat(getComputedStyle(el).fontSize) }));
    assert.ok(titleMetrics.fontSize >= 13, `UI-3: rule title fontSize >= 13px, got ${titleMetrics.fontSize}`);
    assert.ok(titleMetrics.fontWeight >= 600, `UI-3: rule title fontWeight >= 600, got ${titleMetrics.fontWeight}`);
    assert.ok(subMetrics.fontSize >= 12, `UI-3: rule sub fontSize >= 12px, got ${subMetrics.fontSize}`);

    const titleContrast = await computeContrast(gameTitle);
    const subContrast = await computeContrast(gameSub);
    assert.ok(titleContrast >= 4.5, `UI-3: rule title contrast >= 4.5, got ${titleContrast.toFixed(2)}`);
    assert.ok(subContrast >= 4.5, `UI-3: rule sub contrast >= 4.5, got ${subContrast.toFixed(2)}`);

    // Unnamed rule fallback
    const unnamedRow = $('#govRulesBody tr[data-rule-id="r-unnamed"]');
    assert.equal((await unnamedRow.locator('.gov-rule-title').textContent()).trim(), 'PlainApp.exe');
    assert.equal(await unnamedRow.locator('.gov-rule-sub').count(), 0);

    // Shadowed rule row inline warning + expanded banner + move-above confirm dialog use rule name
    const shadowedRow = $('#govRulesBody tr[data-rule-id="r-shadowed"]');
    assert.match(await shadowedRow.textContent(), /被第 2 条「主力游戏优先」遮蔽/);
    await shadowedRow.locator('.gov-hit-toggle').click();
    assert.match(await $('#govRulesBody .gov-inst-banner').last().textContent(), /#2「主力游戏优先」/);

    await shadowedRow.locator('.gov-shadow-btn').click();
    const menuText = await $('.portal-menu.gov-menu').textContent();
    assert.match(menuText, /主力游戏优先/);
    await page.keyboard.press('Escape');

    // Audit log references rule name
    await $('[data-gov-tab=logs]').click();
    await $('#govLogsTable tbody tr').first().waitFor();
    assert.match(await $('#govLogsTable tbody').textContent(), /主力游戏优先/);

    // UI-2: Extra matches symmetry across Rule / Limiter / Watchdog, zero native <select>, auto-infer/convert/backslash-fix/inline-error
    await $('[data-gov-tab=rules]').click();
    await $('[data-new-rule=Rule]').click();
    await $('#govExtraMatchesWrap').waitFor({ state: 'visible' });
    assert.match(await $('#govEditor').textContent(), /规则名称/);

    await $('#govAddExtraMatchBtn').click();
    assert.equal(await $('#govExtraMatchesList select').count(), 0, 'UI-2: zero native <select> allowed in extra matches');
    assert.equal(await $('#govExtraMatchesList [data-lx-component="C12"]').count(), 1, 'UI-2: mode must use LixingSelect C12');

    const extraInput = $('#govExtraMatchesList .gov-extra-pattern').first();
    await extraInput.fill('D:\\Games\\Foo.exe');
    assert.equal(await $('#govExtraMatchesList .gov-extra-row').first().getAttribute('data-mode'), 'path', 'UI-2: full path auto-infers path mode');

    // Mode switch conversions: path -> dir -> path_glob -> regex
    await $('#govExtraMatchesList .gov-extra-mode').first().click();
    await page.getByRole('option', { name: '目录下程序' }).click();
    assert.equal(await extraInput.inputValue(), 'D:\\Games', 'UI-2: path -> dir extracts parent directory');

    await $('#govExtraMatchesList .gov-extra-mode').first().click();
    await page.getByRole('option', { name: '部分路径' }).click();
    assert.equal(await extraInput.inputValue(), 'D:/Games', 'UI-2: dir -> path_glob normalizes slashes');

    await $('#govExtraMatchesList .gov-extra-mode').first().click();
    await page.getByRole('option', { name: '路径正则' }).click();
    await extraInput.fill('C:\\Foo\\Bar');
    await $('#govExtraMatchesList .gov-extra-warn').first().waitFor({ state: 'visible' });
    await $('#govExtraMatchesList .gov-extra-fix-slash').first().click();
    assert.equal(await extraInput.inputValue(), 'C:/Foo/Bar', 'UI-2: one-click slash fix converts \\ to /');

    // Inline row error (nested quantifier ReDoS guard) blocks submit and clears when fixed
    await $('.re-target-input').fill('GameMain.exe');
    await extraInput.fill('^(a+)+$');
    const rowErr = $('#govExtraMatchesList .gov-extra-row-err').first();
    await rowErr.waitFor({ state: 'visible' });
    assert.equal(await rowErr.getAttribute('role'), 'alert');
    assert.ok(await $('#govSubmit').isDisabled(), 'UI-2: invalid extra match row must disable save button');
    await extraInput.fill('foo\\.exe');
    await rowErr.waitFor({ state: 'hidden' });
    assert.ok(await $('#govSubmit').isEnabled(), 'UI-2: fixing extra match row re-enables save button');

    // DryRun winner changes display named rules
    await $('#govDryRunBtn').click();
    await $('#govDryRunPanel').waitFor({ state: 'visible' });
    assert.match(await $('#govDryRunPanel').textContent(), /主力游戏优先/);

    await saveShot(page, '02-extra-matches-editor.png', 400);

    // Add up to 5 extra rows and check 647x453 narrow viewport zero overflow
    for (let i = 0; i < 4; i++) await $('#govAddExtraMatchBtn').click();
    assert.equal(await $('#govExtraMatchesList .gov-extra-row').count(), 5);
    await page.setViewportSize({ width: 647, height: 453 });
    await page.waitForTimeout(100);
    const narrowOverflow = await page.evaluate(() => ({
      doc: document.documentElement.scrollWidth - window.innerWidth,
      list: document.getElementById('govExtraMatchesList').scrollWidth - document.getElementById('govExtraMatchesList').clientWidth
    }));
    assert.ok(narrowOverflow.doc <= 2, `UI-2: 647x453 document overflow ${narrowOverflow.doc}px`);
    assert.ok(narrowOverflow.list <= 2, `UI-2: 647x453 extra matches list overflow ${narrowOverflow.list}px`);
    await page.setViewportSize({ width: 1280, height: 800 });

    // Cancel Rule editor, verify Limiter & Watchdog editors also expose extra matches with zero <select>
    await $('#govCancel').click();
    await $('[data-gov-tab=automation]').click();
    for (const kind of ['Limiter', 'Watchdog']) {
      await $(`[data-new-rule=${kind}]`).click();
      await $('#govExtraMatchesWrap').waitFor({ state: 'visible' });
      await $('#govAddExtraMatchBtn').click();
      assert.equal(await $('#govExtraMatchesList select').count(), 0, `UI-2: ${kind} extra match must have 0 native <select>`);
      await $('#govCancel').click();
    }

    // UI-4: Unified 2000ms location highlight via jumpToGovRule (from inspector badge)
    await $('.nav-item[data-view=overview]').click();
    await $('#procTableBody tr[data-key="2101:133456789012340101"]').click();
    await $('#inspectorDrawer.open').waitFor();
    assert.match(await $('#drawerRules').textContent(), /主力游戏优先/);
    await page.locator('#drawerRules button', { hasText: '主力游戏优先' }).first().click();
    await $('#govRulesBody tr[data-rule-id="r-game"]').waitFor();
    const targetRuleRow = $('#govRulesBody tr[data-rule-id="r-game"]');
    await page.waitForTimeout(400);
    assert.ok(await targetRuleRow.evaluate(el => el.classList.contains('lx-locate-flash')), 'UI-4: lx-locate-flash active at t=400ms');
    await saveShot(page, '03-locate-highlight-flash.png');
    await page.waitForTimeout(800);
    assert.ok(await targetRuleRow.evaluate(el => el.classList.contains('lx-locate-flash')), 'UI-4: lx-locate-flash still active at t=1200ms');
    await page.waitForTimeout(1200);
    assert.ok(await targetRuleRow.evaluate(el => !el.classList.contains('lx-locate-flash')), 'UI-4: lx-locate-flash removed by t=2400ms');

    assert.deepEqual(errors, [], `UI-1..UI-4 page errors: ${errors.join('\n')}`);
    console.log('PASS: UI-1, UI-2, UI-3, UI-4');
  } finally {
    await context.close();
  }
}

async function testUi5ToUi8(browser) {
  const { context, page, errors } = await setupRichPage(browser, { width: 1280, height: 800 });
  try {
    const $ = s => page.locator(s);

    // UI-5: 4-tier protection rule creation split (un-elevated, selfSessionId=1)
    // Tier 0: self-owned WebView2 (pid 2002) -> disabled in context menu & inspector
    await $('#procTableBody tr[data-key="2002:133456789012340002"]').click();
    await $('#inspectorDrawer.open #drawerBody[aria-busy="false"]').waitFor();
    assert.ok(await $('#newPathRule').isDisabled(), 'UI-5 Tier 0: self-owned process must disable #newPathRule');
    await page.keyboard.press('Escape');

    // Tier 1: Windows PPL (pid 3001) -> disabled with honest PPL message, no fake force button
    await $('#procTableBody tr[data-key="3001:133456789012340301"]').click();
    await $('#inspectorDrawer.open #drawerBody[aria-busy="false"]').waitFor();
    assert.ok(await $('#newPathRule').isDisabled(), 'UI-5 Tier 1: PPL process must disable #newPathRule');
    assert.match(await $('#inspectorDrawer').textContent(), /内核保护|PPL/);
    await page.keyboard.press('Escape');

    // Tier 2a: Un-elevated access_denied + Session 0 (pid 3002) -> context menu & inspector offer ForceScope creation
    await $('#procTableBody tr[data-key="3002:133456789012340302"]').click({ button: 'right' });
    const ctxMenu = $('.portal-menu');
    await ctxMenu.waitFor({ state: 'visible' });
    assert.match(await ctxMenu.textContent(), /新建强制管理规则/);
    await page.keyboard.press('Escape');

    await $('#procTableBody tr[data-key="3002:133456789012340302"]').click();
    await $('#inspectorDrawer.open #drawerBody[aria-busy="false"]').waitFor();
    assert.ok(await $('#newPathRule').isEnabled(), 'UI-5 Tier 2: un-elevated cross-session access_denied MUST enable #newPathRule');
    assert.match(await $('#newPathRule').textContent(), /强制/);
    await $('#newPathRule').click();
    await $('#govEditor').waitFor({ state: 'visible' });
    const forceSw = $('#govEditor').getByRole('switch', { name: '强制启用' });
    assert.equal(await forceSw.getAttribute('aria-checked'), 'true', 'UI-5 Tier 2: editor pre-checks forceScope');
    assert.ok(await $('#govForceWarn').isVisible(), 'UI-5 Tier 2: #govForceWarn must be visible');
    assert.match(await $('#govForceWarn').textContent(), /管理员/);
    await $('#govCancel').click();

    // Tier 2b: Inspector #drawerRules for cross-session skipped rule (pid 2003) offers inline Force Enable button
    await $('.nav-item[data-view=overview]').click();
    await $('#procTableBody tr[data-key="2003:133456789012340003"]').click();
    await $('#inspectorDrawer.open #drawerBody[aria-busy="false"]').waitFor();
    const forceInlineBtn = page.locator('#drawerRules .gov-drawer-force-btn');
    assert.equal(await forceInlineBtn.count(), 1, 'UI-5 Tier 2: #drawerRules must offer inline 强制启用 for SCOPE_OTHER_SESSION');
    assert.equal((await forceInlineBtn.textContent()).trim(), '强制启用');
    await forceInlineBtn.click();
    await $('.portal-menu.gov-menu').waitFor({ state: 'visible' });
    await page.keyboard.press('Escape');
    await page.keyboard.press('Escape');

    // UI-6: Inspector reverse locate to process list (minimal filter clearing + LocateKey + focus + flash)
    await $('#procSearch').fill('Game');
    await $('#procTableBody tr[data-key="2101:133456789012340101"]').click();
    await $('#inspectorDrawer.open').waitFor();
    // Case A: search already matches target -> must NOT clear search!
    await $('#btnLocateInList').click();
    await page.waitForFunction(() => !document.getElementById('inspectorDrawer').classList.contains('open'));
    assert.equal(await $('#mainArea').evaluate(el => el.inert), false, 'UI-6: #mainArea.inert must be cleared');
    assert.equal(await $('#procSearch').inputValue(), 'Game', 'UI-6: non-obstructing search filter must be preserved');

    // Case B: from Hardware view + obstructing search -> clears only obstructing filters, switches to overview, sends locateKey
    await $('#procSearch').fill('NOMATCH_XYZ');
    await $('.nav-item[data-view=hardware]').click();
    await page.evaluate(() => {
      fixture['process.search'] = {
        data: [{ name: 'Example.exe', pid: 567, createTime: '133456789012340567', cpuPct: 5, privateWsMb: 40 }]
      };
    });
    await page.keyboard.press('Control+k');
    await $('#cmdInput').fill('Example');
    await $('#cmdList [data-process=instance]').first().waitFor();
    await page.keyboard.press('Enter');
    await $('#inspectorDrawer.open').waitFor();
    assert.equal(await $('.nav-item[data-view=hardware]').getAttribute('aria-current'), 'page', 'UI-6: still on hardware before locating');
    await $('#btnLocateInList').click();
    await page.waitForFunction(() => !document.getElementById('inspectorDrawer').classList.contains('open'));
    assert.equal(await $('.nav-item[data-view=overview]').getAttribute('aria-current'), 'page', 'UI-6: switches to overview');
    assert.equal(await $('#procSearch').inputValue(), '', 'UI-6: clears obstructing search filter');
    const locatedRow = $('#procTableBody tr[data-key="567:133456789012340567"]');
    await locatedRow.waitFor({ state: 'visible' });
    await page.waitForTimeout(300);
    assert.ok(await locatedRow.evaluate(el => el.classList.contains('lx-locate-flash')), 'UI-6: target row highlighted with .lx-locate-flash');
    assert.ok(await page.evaluate(() => sent.some(m => m.cmd === 'view.state' && m.payload?.locateKey === '567:133456789012340567')), 'UI-6: sent locateKey to host');

    // Case C: Exited instance disables #btnLocateInList (open live drawer then transition process to grace_exited)
    await locatedRow.click();
    await $('#inspectorDrawer.open').waitFor();
    assert.ok(await $('#btnLocateInList').isEnabled());
    await page.evaluate(() => {
      const exitedSample = structuredClone(sample);
      const target = exitedSample.processes.find(p => p.key === '567:133456789012340567');
      if (target) target.rowState = 'grace_exited';
      exitedSample.selectedProcess = target;
      pushFrame(exitedSample);
    });
    await page.waitForFunction(() => document.getElementById('btnLocateInList').disabled === true);
    await page.keyboard.press('Escape');
    await page.evaluate(() => pushFrame(sample));

    // UI-7: Review leaders click-jump + persistent replay pin + SelectedLiveAlive split + #reviewFollowUp non-interactive
    await page.evaluate(() => pushMessage({ type: 'focusLoad', timestampMs: sample.timeline[18].timestampMs }));
    await $('#reviewDialog[open]').waitFor();
    await $('#reviewDialog .review-leader-btn').first().waitFor({ state: 'visible' });
    assert.equal(
      await $('#reviewFollowUp').locator('a, button, [tabindex], input, select').count(),
      0,
      'UI-7 C1: #reviewFollowUp must remain strictly non-interactive (0 focusable/clickable controls)'
    );
    await saveShot(page, '05-review-dialog-leaders.png', 400);

    await $('#reviewDialog .review-leader-btn').first().click();
    await $('#appShell[data-stream-mode="replay"]').waitFor();
    assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'telemetry.pause').length), 0, 'UI-7: replay must NEVER call telemetry.pause');

    // Push live frames and interact while in replay -> mode MUST stay replay
    await page.evaluate(() => {
      for (let i = 0; i < 5; i++) pushFrame({ ...sample, timestampMs: Date.now() + i * 1000, isReplay: false });
    });
    assert.equal(await $('#appShell').getAttribute('data-stream-mode'), 'replay', 'UI-7: live ticks must not kick user out of pinned replay');

    // Open replay inspector with selectedLiveAlive = true -> shows #btnSwitchToLiveProc -> clicks to live
    await $('#procTableBody tr[data-key="2101:133456789012340101"]').click();
    await $('#inspectorDrawer.open').waitFor();
    await $('#btnSwitchToLiveProc').waitFor({ state: 'visible' });
    await $('#btnSwitchToLiveProc').click();
    await $('#appShell[data-stream-mode="live"]').waitFor();
    await $('#inspectorDrawer.open').waitFor();
    await page.keyboard.press('Escape');

    // Re-enter replay with selectedLiveAlive = false -> hides #btnSwitchToLiveProc and shows exited message
    await page.evaluate(() => {
      window.__replayAliveFlag = false;
      pushMessage({ type: 'focusLoad', timestampMs: sample.timeline[18].timestampMs });
    });
    await $('#reviewDialog[open]').waitFor();
    await $('#reviewDialog .review-leader-btn').first().click();
    await $('#appShell[data-stream-mode="replay"]').waitFor();
    await $('#procTableBody tr[data-key="2101:133456789012340101"]').click();
    await $('#inspectorDrawer.open').waitFor();
    assert.equal(await $('#btnSwitchToLiveProc').count(), 0, 'UI-7: exited/reused instance must hide #btnSwitchToLiveProc');
    assert.match(await $('#inspectorDrawer').textContent(), /已退出/);
    await page.keyboard.press('Escape');
    await $('#btnExitReplay').click();
    await $('#appShell[data-stream-mode="live"]').waitFor();

    // UI-8: Ctrl+K multi-result continuation & zero inert conflict
    await page.evaluate(() => {
      fixture['process.search'] = {
        data: [{ name: 'Worker.exe', count: 3, cpuPct: 24, privateWsMb: 270 }]
      };
    });
    await page.keyboard.press('Control+k');
    await $('#cmdInput').fill('Worker');
    await $('#cmdList [data-process=group]').waitFor();
    await page.evaluate(() => {
      fixture['process.search'] = {
        data: [
          { name: 'Worker.exe', pid: 8001, createTime: '133456789012348001', cpuPct: 12, privateWsMb: 120 },
          { name: 'Worker.exe', pid: 8002, createTime: '133456789012348002', cpuPct: 8, privateWsMb: 90 },
          { name: 'Worker.exe', pid: 8003, createTime: '133456789012348003', cpuPct: 4, privateWsMb: 60 }
        ]
      };
    });
    await page.keyboard.press('Enter');
    await $('#cmdList [data-process=instance]').first().waitFor();
    await page.keyboard.press('Enter');
    await $('#inspectorDrawer.open').waitFor();

    // Verify #drawerQfBar is inside #inspectorDrawer (immune to #mainArea.inert === true)
    assert.equal(await $('#mainArea').evaluate(el => el.inert), true);
    assert.equal(await $('#inspectorDrawer #drawerQfBar').isVisible(), true, 'UI-8 C3: #drawerQfBar must be visible inside #inspectorDrawer');
    assert.match(await $('#drawerQfBar').textContent(), /1\s*\/\s*3/);
    await saveShot(page, '06-inspector-qf-bar-and-locate.png', 450);

    await $('#btnQfNext').click();
    await page.waitForFunction(() => document.getElementById('drawerQfBar').textContent.includes('2 / 3'));
    await page.keyboard.press('Alt+]');
    await page.waitForFunction(() => document.getElementById('drawerQfBar').textContent.includes('3 / 3'));
    await page.keyboard.press('Alt+[');
    await page.waitForFunction(() => document.getElementById('drawerQfBar').textContent.includes('2 / 3'));

    // Close drawer -> non-inert topbar pill visible
    await page.keyboard.press('Escape');
    await $('#topbarQfPill').waitFor({ state: 'visible' });
    assert.match(await $('#topbarQfPill').textContent(), /2\/3/);

    // Reopen Ctrl+K -> restores group, shows visited tags, typing non-numeric exits group seamlessly
    await page.keyboard.press('Control+k');
    await $('.cmd-group').waitFor({ state: 'visible' });
    assert.ok(await $('#cmdList .cmd-visited-tag').count() >= 2, 'UI-8: visited items must show 已看 tag');
    await page.keyboard.type('硬件');
    await page.waitForFunction(() => !document.querySelector('.cmd-group')?.offsetParent);
    // Execute one-shot command clears session
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => document.getElementById('topbarQfPill').hidden);

    assert.deepEqual(errors, [], `UI-5..UI-8 page errors: ${errors.join('\n')}`);
    console.log('PASS: UI-5, UI-6, UI-7, UI-8');
  } finally {
    await context.close();
  }
}

async function testUi9Matrix(browser) {
  // 1. Reduced-motion zero-residual highlight verification via REAL UI path (context menu -> GPU priority -> #drawerGpuPrioGroup)
  {
    const { context, page, errors } = await setupRichPage(browser, { width: 1280, height: 800 }, { reducedMotion: 'reduce' });
    try {
      await page.locator('#procTableBody tr[data-key="567:133456789012340567"]').click({ button: 'right' });
      const gpuMenu = page.locator('.portal-menu [role="menuitem"]', { hasText: 'GPU 优先级' }).first();
      await gpuMenu.hover();
      await gpuMenu.click();
      await page.locator('.portal-menu [role="menuitem"]', { hasText: '5 实时' }).first().click();
      await page.locator('#inspectorDrawer.open #drawerGpuPrioGroup').waitFor();
      await page.waitForTimeout(400);
      assert.ok(await page.locator('#drawerGpuPrioGroup').evaluate(el => el.classList.contains('lx-locate-flash')), 'UI-4/9 reduced-motion: flash present at 400ms');
      await page.waitForTimeout(2100);
      assert.ok(await page.locator('#drawerGpuPrioGroup').evaluate(el => !el.classList.contains('lx-locate-flash')), 'UI-4/9 reduced-motion: zero residual flash on #drawerGpuPrioGroup');
      assert.deepEqual(errors, []);
    } finally {
      await context.close();
    }
  }

  // 2. 4 viewports x 4 themes + forced-colors matrix
  const themes = [
    { name: 'telemetry-dark', palette: 'telemetry', theme: 'dark', a11y: false, shot: null },
    { name: 'gold-dark', palette: 'gold', theme: 'dark', a11y: false, shot: '08-gold-theme-gov-rules.png' },
    { name: 'telemetry-light', palette: 'telemetry', theme: 'light', a11y: false, shot: '04-locate-highlight-light.png' },
    { name: 'color-vision', palette: 'telemetry', theme: 'dark', a11y: true, shot: null }
  ];
  const viewports = [
    { width: 647, height: 453 },
    { width: 960, height: 640 },
    { width: 1280, height: 800 },
    { width: 1440, height: 900 }
  ];

  const { context, page, errors } = await setupRichPage(browser, { width: 1280, height: 800 });
  try {
    await page.locator('.nav-item[data-view=governance]').click();
    await page.locator('[data-gov-tab=rules]').click();
    await page.locator('#govRulesBody tr[data-rule-id="r-game"]').waitFor();

    for (const t of themes) {
      await page.evaluate(({ palette, theme, a11y }) => {
        document.documentElement.dataset.palette = palette;
        document.documentElement.dataset.theme = theme;
        if (a11y) document.documentElement.dataset.a11y = 'color-vision';
        else delete document.documentElement.dataset.a11y;
      }, t);
      await page.waitForTimeout(80);
      const cTitle = await computeContrast(page.locator('#govRulesBody tr[data-rule-id="r-game"] .gov-rule-title'));
      const cSub = await computeContrast(page.locator('#govRulesBody tr[data-rule-id="r-game"] .gov-rule-sub'));
      assert.ok(cTitle >= 4.5, `UI-9 ${t.name}: title contrast ${cTitle.toFixed(2)} < 4.5`);
      assert.ok(cSub >= 4.5, `UI-9 ${t.name}: sub contrast ${cSub.toFixed(2)} < 4.5`);

      if (t.shot === '04-locate-highlight-light.png') {
        await page.locator('.nav-item[data-view=overview]').click();
        await page.locator('#procTableBody tr[data-key="2101:133456789012340101"]').click();
        await page.locator('#inspectorDrawer.open').waitFor();
        await page.locator('#drawerRules button', { hasText: '主力游戏优先' }).first().click();
        await page.locator('#govRulesBody tr[data-rule-id="r-game"]').waitFor();
        await page.waitForTimeout(400);
        await saveShot(page, t.shot);
      } else if (t.shot) {
        await saveShot(page, t.shot);
      }
    }

    // Reset to dark telemetry and check all 4 viewports (with topbarQfPill active at 647x453)
    await page.evaluate(() => {
      document.documentElement.dataset.palette = 'telemetry';
      document.documentElement.dataset.theme = 'dark';
      delete document.documentElement.dataset.a11y;
      const pill = document.getElementById('topbarQfPill');
      if (pill) {
        pill.hidden = false;
        const label = pill.querySelector('.topbar-qf-label') || pill.querySelector('button');
        if (label) label.textContent = '续查 2/12';
      }
    });

    for (const vp of viewports) {
      await page.setViewportSize(vp);
      await page.waitForTimeout(100);
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
      assert.ok(overflow <= 2, `UI-9 viewport ${vp.width}x${vp.height} horizontal overflow: ${overflow}px`);
      if (vp.width === 647) {
        await saveShot(page, '07-narrow-647x453-qf-pill.png');
      }
    }
    assert.deepEqual(errors, []);
  } finally {
    await context.close();
  }

  // 3. Forced-colors active smoke check
  {
    const { context: fcCtx, page: fcPage, errors: fcErrs } = await setupRichPage(
      browser, { width: 1280, height: 800 }, { forcedColors: 'active' }
    );
    try {
      await fcPage.locator('.nav-item[data-view=governance]').click();
      await fcPage.locator('[data-gov-tab=rules]').click();
      await fcPage.locator('#govRulesBody tr[data-rule-id="r-game"]').waitFor();
      const overflow = await fcPage.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
      assert.ok(overflow <= 2, `UI-9 forced-colors overflow: ${overflow}px`);
      assert.deepEqual(fcErrs, []);
    } finally {
      await fcCtx.close();
    }
  }
  console.log('PASS: UI-9 (4 viewports x 4 themes + reduced-motion + forced-colors)');
}

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    await testUi1ToUi4(browser);
    await testUi5ToUi8(browser);
    await testUi9Matrix(browser);
    console.log('ALL GOVERNANCE & UX WAVE CHECKS PASSED (UI-1 ~ UI-9)');
  } finally {
    await browser.close();
  }
})().catch(err => {
  console.error(err);
  process.exitCode = 1;
});
