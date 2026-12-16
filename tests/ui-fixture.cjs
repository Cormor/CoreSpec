// Isolated UI fixture. Never loads the native bridge or the user's clipboard.
const { pathToFileURL } = require('node:url');
const path = require('node:path');

module.exports = async function loadUI(page, withHistory = false, affinityFilterSupported = true, enableVerification = true, preview = null) {
  if (enableVerification) {
    await page.addInitScript({path: path.join(__dirname, 'console-verification.js')});
  }
  await page.addInitScript(({withHistory, affinityFilterSupported, preview}) => {
    let send;
    const adapters = Array.from({length: 12}, (_, i) => ({
      name: 'Adapter ' + i, description: 'Ethernet', isUp: true,
      linkSpeedMbps: 1000, downMbps: 30, upMbps: 2, totalDownMb: 150, totalUpMb: 10
    }));
    const sample = {
      cpu: {timePct: 50, utilityPct: 110, equivCores: 2, userPct: 40, kernelPurePct: 9, dpcPct: 1, isrPct: 0, currentFreqGhz: 3.4, baseClockGhz: 3.6, logicalCores: 4, isHeterogeneous:true, pCoreCount:2, eCoreCount:2,
        cores: [45, 65, 60, 30].map((totalPct,index) => ({
          index, totalPct, label: 'CPU ' + index, cluster: index < 2 ? 'P' : 'E', userPct:totalPct - 10, kernelPurePct:9, dpcPct:1, isrPct:0, freqGhz:3.4
        }))},
      memory: {physicalUsedPct: 40, physicalUsedGb: 6.4, physicalTotalGb: 16, commitPct: 45, commitChargeGb: 8, commitLimitGb: 18, compressedGb: .5, workingActiveGb: 5, modifiedGb: .2, standbyGb: 8, freeGb: 1.6, kernelPagedGb:.3, kernelNonPagedGb:.2, pagefileLimitGb:2, commitPeakGb: 9, inversionCount: 0},
      disk: {totalReadMbSec: 1, totalWriteMbSec: 1, totalIops: 10, maxLatencyMs: 1, drives: []},
      network: {physicalDownMbps: 30, physicalUpMbps: 2, loopbackDownMbps: 0, loopbackUpMbps: 0, activeTcpCount: 2, activeUdpCount: 1, adapters, connections: []},
      totalProcessCount: 1, timeline: [], spikes: [], processes: [{key:'567:123', pid:567, parentPid:4, createTime:'123', name:'Example.exe', riskLevel:'L0', cpuPct:5, equivCores:.2, privateWsMb:10, workingSetMb:12, commitMb:15, commitRatio:1.5, ioReadMbSec:1, ioWriteMbSec:0, threads:1, handles:10, rowState:'normal'}]
    };
    if (preview) Object.assign(sample, preview.sample);
    const ticks = preview?.sample.timeline || Array.from({length: 50}, (_, i) => ({
      cpuTimePct: i === 18 || i === 33 ? 99 : Math.round(32 + 18 * Math.sin(i * .5)),
      physicalUsedPct: 40 + i * .5, commitPct: 20 + i, diskTotalMbSec: i % 9 === 0 ? 750 : 12,
      netPhysicalMbps: i % 14 === 3 ? 111 : i, timestampMs: 100000 + i * 1000,
      timeLabel: '08:00:' + String(i).padStart(2, '0')
    }));
    if (withHistory && !preview) {
      for (const t of ticks) {
        t.diskReadMbSec = t.diskTotalMbSec * .75;
        t.diskWriteMbSec = t.diskTotalMbSec * .25;
        t.netDownMbps = t.netPhysicalMbps * .75;
        t.netUpMbps = t.netPhysicalMbps * .25;
        t.netLoopbackMbps = 0;
      }
      sample.timestampMs = ticks[ticks.length - 1].timestampMs;
      sample.timeline = ticks;
    }
    Object.defineProperty(navigator, 'clipboard', {value: {writeText: async text => { window.copied = text; }}});
    window.sent = [];
    window.pushMessage = message => send({data:message});
    window.sample = sample;
    window.fixture = {};
    window.pushFrame = (data, type = 'telemetry') => send({data:{type, data, forceRefresh:true}});
    window.chrome = window.chrome || {};
    window.chrome.webview = {
      addEventListener(type, listener) { send = listener; },
      postMessage({cmd, reqId, payload}) {
        window.sent.push({cmd, payload});
        if (cmd === 'update.download') window.downloadId = reqId;
        if (Object.hasOwn(window.fixture, cmd)) {
          const {data, delay = 0, ok = true, errorCode, message} = window.fixture[cmd];
          setTimeout(() => send({data:{type:'reply', ok, reqId, data, errorCode, message}}), delay);
          return;
        }
        if (cmd === 'process.search') {
          const name = payload.query + '<Test>.exe';
          const data = [{pid: 567, name, createTime: '133456789012345679'}];
          setTimeout(() => send({data:{type:'reply',ok:true,reqId,data}}), payload.query === 'slow' ? 380 : 25);
          return;
        }
        if (cmd === 'view.state' && payload.replayOffsetSec && withHistory && !window.expired) {
          const index = ticks.findIndex(t => t.timestampMs === payload.replayTimestampMs);
          const tick = ticks[index];
          const data = {...sample, ...tick, isReplay:true, replayOffsetSec:ticks.length - index - 1,
            disk:{...sample.disk, totalReadMbSec:tick.diskReadMbSec, totalWriteMbSec:tick.diskWriteMbSec},
            network:{...sample.network, physicalDownMbps:tick.netDownMbps, physicalUpMbps:tick.netUpMbps}};
          queueMicrotask(() => send({data: {type:'reply',ok:true,reqId,data}}));
          return;
        }
        const data = cmd === 'ui.ready' ? {snapshot:sample, settings:{workspace:{railCollapsed:false}}, ...preview?.ready,
          topology:{affinityFilterSupported, clusterFilterSupported:affinityFilterSupported,
            cores:sample.cpu.cores.map((c,i) => ({...c, logicalIndex:i, cpuSetId:200+i}))}}
          : cmd === 'view.state' ? sample : ['settings.save','workspace.save'].includes(cmd) ? {} : null;
        queueMicrotask(() => send({data: {type:'reply', ok:!!data, reqId, data}}));
      }
    };
  }, {withHistory, affinityFilterSupported, preview});
  await page.route('**/ui/assets/corespec-logo.svg', route => route.fulfill({
    path: path.resolve(__dirname, '../assets/corespec-logo.svg'), contentType:'image/svg+xml'
  }));
  await page.goto(pathToFileURL(path.resolve(__dirname, '../ui/index.html')).href);
  await page.waitForSelector('#procTableBody tr[data-key]', {timeout: 3500});
};
