// Run with Node + Playwright. Observe Canvas commands, not just the input model.
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    const page = await browser.newPage({ deviceScaleFactor: 2 });
    await page.setContent('<canvas style="width:622px;height:100px"></canvas>');
    await page.addScriptTag({ path: path.join(__dirname, '../ui/viz-renderers.js') });
    await page.evaluate(() => {
      const { DiskOscilloscopeViz, NetworkSpectrumViz, TimelineScrubberViz } = CoreSpecViz;
      const canvas = document.querySelector('canvas');
      const ctx = canvas.getContext('2d', { alpha: false });
      const labels = [], strokes = [], arcs = [];
      let commands;
      for (const method of ['beginPath', 'moveTo', 'lineTo', 'bezierCurveTo', 'stroke', 'arc', 'fillText']) {
        const draw = ctx[method].bind(ctx);
        ctx[method] = (...args) => {
          if (method === 'beginPath') commands = [];
          else if (method === 'stroke') {
            if (ctx.lineWidth >= 1.49 && ctx.lineWidth <= 1.61) strokes.push(commands.slice());
          } else if (method === 'arc') arcs.push(args);
          else if (method === 'fillText') labels.push(args[0]);
          else commands.push(method[0]);
          draw(...args);
        };
      }
      const clear = () => { labels.length = strokes.length = arcs.length = 0; };
      const paths = () => strokes.map(row => row.join('')).join('/');
      const ticks = [[1000,2],[null,3],[0,4],[2,null],[null,null]].map(([a,b],i) => ({
        timestampMs: 1000 + i * 1000, diskReadMbSec:a, diskWriteMbSec:b,
        netDownMbps:a, netUpMbps:b, netLoopbackMbps: i === 4 ? 2 : null
      }));
      for (const metric of ['disk','net']) {
        const check = (ok, msg) => {
          if (!ok) throw Error(metric + ': ' + msg + ' · ' + labels.join(' | ') + ' · ' + paths());
        };
        const net = metric === 'net';
        const Scope = net ? NetworkSpectrumViz : DiskOscilloscopeViz;
        const scope = new Scope(canvas);
        const push = (a,b,t,loop = null) => net ? scope.pushSample(a,b,loop,t) : scope.pushSample(a,b,t);
        const opts = { timestampMs:5000, updateText:false, sampleIntervalMs:100, netRateUnit:'bits' };
        const frame = (data, extra) => { clear(); return scope.render(data, null, {...opts,...extra}); };
        const missingA = net ? '↓ —' : '▲ 读 —', missingB = net ? '↑ —' : '▼ 写 —';
        const zeroA = net ? '↓ 0 bps' : '▲ 读 0.0 MiB/s';
        const data = { totalIops:0, maxLatencyMs:null, wanConnCount:3, lanConnCount:4 };
        push(1000,2,0);
        push(9,4,250,3);
        frame(data,{sync:true});
        check(paths() === 'mb/mb', 'two real segments');
        push(null,4,350,0);
        frame(data);
        check(labels.includes(missingA) && !labels.includes(missingB) && paths() === 'mb/mbl', 'one direction missing');
        check(labels.some(s => s.includes(net ? '环回 0 bps' : 'IOPS 0 · 延迟 —')), 'independent zero');
        push(0,4,450);
        frame(data);
        check(labels.includes(zeroA) && paths() === 'mb/mbll', 'sub-second gap bridged');
        check(scope._live.at(-1).a === 0 && scope._pts[2].a === null && scope._pts[3].a === 0,
          'old values leaked through averaging or smoothing');
        if (net) check(labels.some(s => s.startsWith('环回 —')) && scope._live.at(-1).loop === null, 'old loopback');
        else {
          frame({totalIops:null,maxLatencyMs:0});
          check(labels.some(s => s.includes('IOPS — · 0.0ms')), 'independent latency availability');
        }
        push(2,null,800);
        frame(data);
        check(labels.includes(missingB) && paths() === 'mb/mb/mbll', 'recovered channel must resume alone');
        const before = JSON.stringify(scope._live);
        const frozen = v => net
          ? {physicalDownMbps:v, physicalUpMbps:v, loopbackDownMbps:v, loopbackUpMbps:v}
          : {totalReadMbSec:v, totalWriteMbSec:v, totalIops:v, maxLatencyMs:v};
        for (const v of [null, 0, null]) {
          frame(frozen(v), { timestampMs:5100 });
          check(labels.includes(v === 0 ? zeroA : missingA), 'frozen force refresh kept the old label');
          check(!paths() && !arcs.length, 'frozen force refresh relabelled an old curve');
          if (net) check(labels.some(s => s.startsWith(v === 0 ? '环回 0 bps' : '环回 —')), 'frozen loopback');
        }
        frame(frozen(null), {timestampMs:5100,timeline:ticks});
        check(paths() === 'mb/mbb' && scope.scopeBounds.endTimestampMs === 5100, 'frozen curve did not use recorded ticks');
        check(before === JSON.stringify(scope._live), 'a forced projection must not add samples');
        frame(data,{replayTimeline:ticks,replayTimestampMs:5000});
        check(labels.includes(missingA) && labels.includes(missingB) && paths() === 'mb/mbb', 'replay gaps');
        check(scope.scopeBounds.endTimestampMs === 5000, 'missing rates must not erase time');
        if (net) check(labels.includes('环回 2.0 Mbps'), 'loopback with missing physical rates');
        frame(data,{replayTimeline:ticks,replayTimestampMs:3000});
        check(labels.includes(zeroA) && paths() === 'mbb', 'real zero or future leak');
        check(before === JSON.stringify(scope._live), 'replay changed live history');
        push(null,null,32000);
        check(!frame(data,{timestampMs:37000}) && !paths() && !arcs.length &&
          labels.includes(missingA) && labels.includes(missingB), 'stale marks or animation on empty live window');
        clear();
        const cold = new Scope(canvas);
        cold.render({totalReadMbSec:null,totalWriteMbSec:null,physicalDownMbps:null,physicalUpMbps:null,
          loopbackDownMbps:1,loopbackUpMbps:null},null,{...opts,timeline:ticks});
        check(paths() === 'mb/mbb' && labels.includes(missingA) && labels.includes(missingB), 'history seed');
        if (net) check(labels.some(s => s.startsWith('环回 —')), 'partial loopback sum');
        const timeline = new TimelineScrubberViz(canvas);
        clear();
        timeline.render(ticks,0,null,{metric,sync:true});
        check(paths() === 'mml/mll' && !arcs.length, 'timeline skipped a gap or invented marker');
        clear();
        timeline.render(ticks,2,null,{metric,sync:true});
        // Dominant active direction (write/up = 4 vs read/down = 0) lifts marker above baseline (96).
        check(arcs.length === 1 && arcs[0][1] < 96, 'dominant direction marker missing');
        const zeroTicks = ticks.map((t, idx) => idx === 2
          ? {...t, diskReadMbSec:0, diskWriteMbSec:0, netDownMbps:0, netUpMbps:0, rateSamples:[]}
          : t);
        clear();
        timeline.render(zeroTicks,2,null,{metric,sync:true});
        check(arcs.length === 1 && arcs[0][1] === 96, 'true-both-zero marker missing');
        const pair = [ticks[2],{...ticks[2], timestampMs:4000, rateSamples:[{
          timestampMs:3500, diskReadMbSec:null, netDownMbps:null, diskWriteMbSec:2, netUpMbps:2
        }]}];
        clear();
        timeline.render(pair,0,null,{metric,sync:true});
        check(paths() === 'mm/ml' && CoreSpecViz.hasHistoryGap(pair,1,metric) &&
          !CoreSpecViz.hasHistoryGap(pair,1,'cpu'), 'sub-second missing direction not isolated');
        pair[1].rateSamples[0][net?'netSampled':'diskSampled'] = false;
        clear();
        timeline.render(pair,0,null,{metric,sync:true});
        check(paths() === 'ml/ml' && !CoreSpecViz.hasHistoryGap(pair,1,metric), 'other source broke this trace');
        clear();
        const blank = ticks.map(({timestampMs}) => ({timestampMs}));
        check(!timeline.render(blank,0,null,{metric}) && paths() === '/' && !arcs.length, 'blank timeline kept drawing');
      }
    });
    console.log('PASS disk + net: live / subsecond samples / gaps / replay / cold start / timeline');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
