// Run with Node and Playwright; CHROMIUM may point to a local headless shell.
const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    for (const dpr of [1, 1.5]) {
      const page = await browser.newPage({ deviceScaleFactor: dpr });
      await page.setContent('<canvas style="width:500px;height:260px"></canvas><canvas style="width:240px;height:28px"></canvas>');
      await page.addScriptTag({ path: path.join(__dirname, '../ui/viz-renderers.js') });
      // Check actual path vertices before clipping: hitItems alone exclude the base plates.
      await page.evaluate(() => {
        const canvas = document.querySelector('canvas');
        const ctx = canvas.getContext('2d', { alpha: false });
        const grid = new CoreSpecViz.CoreMatrix3D(canvas);
        const cores = Array.from({ length: 20 }, (_, index) => ({
          index, label: String(index), cluster: index < 8 ? 'P' : 'E', totalPct: 100, userPct: 100
        }));
        let vertices, labels;
        for (const name of ['moveTo', 'lineTo']) {
          const original = ctx[name].bind(ctx);
          ctx[name] = (x, y) => { vertices.push([x, y]); original(x, y); };
        }
        const fillText = ctx.fillText.bind(ctx);
        ctx.fillText = (text, x, y, limit) => {
          if (y <= 20) labels.push([x, x + Math.min(limit ?? Infinity, ctx.measureText(text).width)]);
          fillText(text, x, y, limit);
        };
        for (const [w, h] of [[554, 205], [220, 130], [380, 199], [380, 200], [554, 205]]) {
          canvas.style.width = w + 'px';
          canvas.style.height = h + 'px';
          for (const pitch of [.24, .5, 1.18]) {
            for (const yaw of [-.44, 0, .7, Math.PI / 2, Math.PI, 4.1]) {
              vertices = [];
              labels = [];
              grid.setCamera(yaw, pitch, 1, true);
              grid.hoverCore = 7;
              grid.render(cores, null, { sync: true });
              // Last stroke is the small horizontal peak key in the header.
              vertices.splice(-2);
              const detail = [w, h, yaw, pitch].join('/');
              if (grid.hitItems.length !== cores.length || vertices.some(([x,y]) =>
                !(x >= 3 && y >= 23 && x <= w - 3 && y <= h - 3))) throw Error('Clipped lattice ' + detail);
              const xs = vertices.map(v => v[0]), ys = vertices.map(v => v[1]);
              const usedX = (Math.max(...xs) - Math.min(...xs)) / (w - 8);
              const usedY = (Math.max(...ys) - Math.min(...ys)) / (h - 28);
              if (Math.max(usedX, usedY) < .95) throw Error('Underfilled ' + detail);
              labels.sort((a,b) => a[0] - b[0]);
              if (labels.length !== 5 || labels.some(([a,b],i) => a < 0 || b > w || (i && a <= labels[i-1][1]))) {
                throw Error('Overlapping header ' + detail);
              }
            }
          }
        }
        grid.resetView();
        grid.render(cores, null, { reducedMotion: true });
        if (grid.yaw !== -.44 || grid.pitch !== .5 || grid.zoom !== 1) throw Error('Camera reset failed');
        for (const compact of [false,true]) {
          const run = (pct, sampleIntervalMs = 1000, sync = false) => grid.render(
            cores.map(c => ({...c,totalPct:pct,userPct:pct})), null, {compact, dt:1/15,sampleIntervalMs,sync});
          run(70,1000,true);
          let count = 0;
          while (run(69) && count++ < 12) {}
          if (count > 4) throw Error('An invisible peak kept the canvas awake');
          if (!run(30) || !grid.smoothCores[0].peakAlpha) throw Error('Visible peak lost');
          const expected = 30 + 39 * Math.exp(-1/15/.11);
          if (Math.abs(grid.smoothCores[0].total - expected) > .01) throw Error('Low FPS changed time constant');
          run(70,100,true);
          if (!run(69,100) || !run(68,100) || !run(67,100) || !grid.smoothCores[0].peakAlpha)
            throw Error('Fast small drops failed to combine into a peak');
        }
        canvas.replaceWith(canvas.cloneNode());
      });
      await page.addStyleTag({ path: path.join(__dirname, '../ui/corespec-theme-overrides.css') });
      await page.evaluate(() => {
        const { DiskOscilloscopeViz, NetworkSpectrumViz, MemoryDualChamberViz } = CoreSpecViz;
        const check = (ok, message) => { if (!ok) throw Error(message); };
        const canvas = document.body.appendChild(document.createElement('canvas'));
        canvas.style.cssText = 'width:321px;height:78px';
        const ctx = canvas.getContext('2d', {alpha: false});
        const labels = [];
        const fillText = ctx.fillText.bind(ctx);
        ctx.fillText = (text, x, y, w) => {
          labels.push(text);
          check(y >= 0 && y <= canvas.offsetHeight, 'text clipped: ' + text);
          fillText(text, x, y, w);
        };
        let curves = 0;
        const curve = ctx.bezierCurveTo.bind(ctx);
        ctx.bezierCurveTo = (...args) => { curves++; curve(...args); };
        const ticks = [10000, 24000, 25000, 28000, 29000, 30000, 31000, 55000].map((timestampMs, i) => ({
          timestampMs, diskReadMbSec: i, diskWriteMbSec: i + 1, netDownMbps: i, netUpMbps: i + 1, netLoopbackMbps: 2
        }));
        for (const Type of [DiskOscilloscopeViz, NetworkSpectrumViz]) {
          const v = new Type(canvas);
          const push = (a,b,t) => Type === DiskOscilloscopeViz ? v.pushSample(a,b,t) : v.pushSample(a,b,0,t);
          const live = {timestampMs: 55000, timeline: ticks, sync: true, sampleIntervalMs: 1000};
          push(100, 200, 55000);
          curves = 0;
          v.render(null, null, { sync: true });
          check(curves === 0 && v._count === 1, 'single sample created an invented interval');
          v.render(null, null, live);
          check(v._count === 6 && v._pts[0].age === 30000, 'real history not seeded at 30s boundary');
          check(v.scopeBounds.x === 10 && v.scopeBounds.width === 299 && v.scopeBounds.endTimestampMs === 55000, 'live bounds');
          const before = JSON.stringify(v._live);
          labels.length = curves = 0;
          const replay = {...live, replayTimeline: ticks, replayTimestampMs: 30000, replayOffsetSec: 1, netRateUnit:'bits'};
          check(!v.render(null, null, replay), 'replay must not animate');
          check(v._count === 6 && v._pts[0].age === 20000 && v._pts[5].age === 0 && v._pts[3].gap, 'future or missing entries');
          check(curves === 6, 'drew across a gap');
          check(v.scopeBounds.endTimestampMs === 30000, 'replay anchor');
          check(labels.some(s => s.includes(Type === DiskOscilloscopeViz ? '5.0 MiB/s' : '5.0 Mbps')), 'live reading leaked into replay');
          labels.length = 0;
          v.render(null, null, {...replay,replayTimestampMs:25001});
          check(v.scopeBounds === null && labels.includes('该时刻未记录'), 'expired tick replaced with recent data');
          check(JSON.stringify(v._live) === before, 'replay mutated live samples');
          push(1, 2, 56000);
          check(v._live.length === 2 && v._live[1].a === 1, 'empty slots populated');
          push(3, 4, 58000);
          v.render(null, null, {sync:true, sampleIntervalMs:5000});
          check(v._pts[2].gap, 'missing live sample concealed');
          push(4, 5, 63000);
          v.render(null, null, {sync:true, sampleIntervalMs:5000, timestampMs:63000,
            timeline:ticks.slice(0,4).map((t,i) => ({...t,timestampMs:59000+i*1000}))});
          check(v._count === 8 && v._pts.slice(3,8).every(p => !p.gap), 'normal slow sample shown as missing');
          push(6, 7, 95000);
          v.render(null, null, {reducedMotion:true});
          check(v._count === 1 && v._live.length === 1, 'stale values retained');
        }
        const memory = new MemoryDualChamberViz(canvas);
        const capAngles = [];
        const rotate = ctx.rotate.bind(ctx);
        ctx.rotate = angle => { capAngles.push(angle); rotate(angle); };
        const drawLabel = ctx.fillText;
        ctx.fillText = (text,x,y,limit) => {
          if (text.includes('×')) {
            check(ctx.measureText(text).width <= (limit ?? canvas.offsetWidth), 'squeezed high-commit ratio');
          }
          drawLabel(text,x,y,limit);
        };
        const sample = { physicalUsedGb: 6.4, physicalTotalGb: 16, workingActiveGb: 6.4, standbyGb:9.6,
          commitChargeGb:8, commitLimitGb:18, commitPct:44.5, kernelPagedGb:.8, kernelNonPagedGb:1,
          compressedGb:0, inversionCount:0 };
        for (const [palette,theme,a11y] of [['telemetry','dark',''], ['gold','dark',''], ['gold','light',''], ['telemetry','dark','color-vision']]) {
          Object.assign(document.documentElement.dataset, {palette,theme,a11y});
          for (const [w,h] of [[188,88],[264,88],[321,177]]) {
            canvas.style.cssText = 'width:'+w+'px;height:'+h+'px';
            labels.length = 0;
            check(!memory.render(sample,null,{sync:true}), 'memory did not settle');
            const small = {...sample, commitChargeGb:8.01};
            check(!memory.render(small,null,{dt:1/15}) && memory.smoothMem.commitChargeGb === 8.01,
              'Unobservable memory delta should land immediately');
            check(memory.render({...sample,commitChargeGb:10},null,{dt:1/15}), 'Visible motion must not jump');
            memory.render(sample,null,{sync:true});
            if (h > 120) {
              check(labels.includes('44.5%') && labels.includes('40.0%') && labels.includes('8.0 / 18 GiB'), 'capacity metrics');
              check(Math.abs(capAngles.at(-1) - Math.PI * (.79 + 1.42 * 16 / 18)) < 1e-6, 'physical capacity reference missing or misaligned');
            }
            const after = labels.length;
            memory.render(sample,null,{sync:true});
            check(labels.length === after, 'unchanged memory redrawn');
            const change = patch => {
              labels.length = 0;
              check(!memory.render({...sample,...patch}, null, {updateText:false}), 'animated missing memory');
            };
            change({compressedGb:null});
            check(labels.some(t => t.startsWith('压缩 —')) && labels.includes('高提交 0 项'), 'missing compression shown as zero');
            change({compressedGb:null, inversionCount:null});
            check(labels.includes('高提交 —'), 'missing process snapshot shown as zero');
            change({inversionCount:null});
            check(labels.some(t => t.startsWith(w === 321 ? '压缩 0.0 GiB' : '压缩 0.0G')) && labels.includes('高提交 —'), 'compression zero not restored');
            change({});
            check(labels.includes('高提交 0 项'), 'zero count not restored');
            change({inversionCount:1,topInversionRatio:10000000});
            check(labels.some(t => t.includes('高提交') && t.includes('1')), 'lost count at extreme ratio');
            if (w === 188) check(!labels.some(t => t.includes('×')), 'oversized ratio not omitted');
            if (w === 321) check(labels.some(t => t.includes('10000000×')), 'valid ratio hidden');
            change({inversionCount:1,topInversionRatio:0});
            check(labels.some(t => t.includes('高提交')) && !labels.some(t => t.includes('×')), 'invented zero-denominator ratio');
            memory.render({...sample,workingActiveGb:4.4,compressedGb:2},null,{sync:true});
            change({compressedGb:null});
            check(memory.smoothMem.compressedGb === null && memory.smoothMem.workingActiveGb === 6.4,
              'unknown compression split out of active memory');
            check(memory.render({...sample,compressedGb:null,commitChargeGb:12},null,{dt:1/15}) &&
              memory.smoothMem.compressedGb === null, 'motion fabricated a compression measurement');
          }
        }
        labels.length = 0;
        memory.render({...sample, kernelPagedGb:1.3},null,{sync:true});
        check(labels.some(t => t.includes('2.3 GiB') || t.includes('2.3G')), 'stale kernel reading');
        labels.length = 0;
        capAngles.length = 0;
        memory.render({...sample, commitLimitGb:0, commitPct:0},null,{sync:true});
        check(labels.includes('提交 —') && !capAngles.length, 'unavailable capacity displayed as a measurement');
        labels.length = 0;
        memory.render({...sample, commitChargeGb:17, commitPct:94.4},null,{sync:true});
        check(labels.includes('高提交 0 项') && !labels.some(t => t.includes('健康')), 'high pressure reported as healthy');
        canvas.remove();
      });
      const result = await page.evaluate(() => {
        const [lattice, timeline] = document.querySelectorAll('canvas');
        const { CoreMatrix3D, TimelineScrubberViz } = window.CoreSpecViz;
        const pointer = (canvas, type, x, id = 1, button = 0) => canvas.dispatchEvent(new PointerEvent(type, {
          pointerId: id, pointerType: 'mouse', button, clientX: canvas.getBoundingClientRect().left + x, clientY: 20
        }));
        let selections = 0;
        const grid = new CoreMatrix3D(lattice, { onSelect() { selections++; } });
        const cores = Array.from({ length: 16 }, (_, index) => ({
          index, cluster: index < 8 ? 'P' : 'E', totalPct: 50, userPct: 50
        }));
        grid.render(cores, null, { sync: true });
        pointer(lattice, 'pointerdown', 30);
        const heldNeedsFrames = grid.render(cores, null, { dt: .016 });
        pointer(lattice, 'pointercancel', 30);
        grid.render(cores, null, { compact: true, sync: true });
        pointer(lattice, 'pointerdown', 30);
        pointer(lattice, 'pointermove', 90);
        pointer(lattice, 'pointerup', 90);
        cores[0].index = 77;
        grid.render(cores, null, { sync: true });
        const topologyUpdated = grid.hitItems.some(item => item.coreIndex === 77);
        grid.render([], null, { sync: true });
        const emptyTargets = grid.hitItems.length;
        lattice.style.width = '192px';
        lattice.style.height = '90px';
        const many = Array.from({ length: 128 }, (_, index) => ({ index, totalPct: index % 100 }));
        grid.render(many, null, { sync: true });
        const allVisible = grid.hitItems.length === 128 && grid.hitItems.every(item => {
          const [a,,b] = item.polys[0];
          return b[0] <= 192 && b[1] <= 90 && grid._hitTest((a[0]+b[0])/2, (a[1]+b[1])/2) === item.coreIndex;
        });
        const samples = Array.from({ length: 60 }, (_, i) => ({ cpuTimePct: i, physicalUsedPct: 40 }));
        const hits = [];
        const scrub = new TimelineScrubberViz(timeline, off => hits.push(off));
        scrub.render(samples, 0);
        pointer(timeline, 'pointerdown', 6, 1, 2);
        pointer(timeline, 'pointerup', 6, 1, 2);
        pointer(timeline, 'pointerdown', 6);
        for (let i = 0; i < 100; i++) pointer(timeline, 'pointermove', 6 + i / 100);
        pointer(timeline, 'pointermove', 145, 2);
        pointer(timeline, 'pointercancel', 145, 2);
        pointer(timeline, 'pointermove', 234);
        pointer(timeline, 'pointerup', 234);
        const changes = [];
        for (const [metric, field] of [['mem', 'commitPct'], ['disk', 'diskWriteMbSec'], ['net', 'netUpMbps'], ['net', 'perProcessNetRecorded'], ['cpu', 'hasSpike']]) {
          const before = scrub.getStateSignature(samples, 0, metric);
          samples[21][field] = field === 'perProcessNetRecorded' ? false : 80;
          changes.push(scrub.getStateSignature(samples, 0, metric) !== before);
        }
        samples.forEach((t, i) => t.timestampMs = 10000 + 1000 * i);
        const continuous = scrub.getStateSignature(samples, 0, 'cpu');
        samples[0].timestampMs -= 7000;
        changes.push(scrub.getStateSignature(samples, 0, 'cpu') !== continuous);
        let fallback = true;
        CanvasRenderingContext2D.prototype.roundRect = undefined;
        try {
          for (const metric of ['cpu', 'mem', 'disk', 'net']) scrub.render(samples, 22, null, { sync: true, metric });
          grid.render(cores, null, { compact: true, reducedMotion: true });
        } catch { fallback = false; }
        return { heldNeedsFrames, selections, topologyUpdated, emptyTargets, allVisible, hits, changes, fallback };
      });
      console.log({ dpr, ...result, hits: result.hits.length });
      assert.deepEqual(result, { heldNeedsFrames: false, selections: 0, topologyUpdated: true, emptyTargets: 0, allVisible: true,
        hits: [59, 0], changes: Array(6).fill(true), fallback: true });
      await page.close();
    }
    // Exercise the actual view.state response shape. Tick summaries and the
    // nested historical disk/network readings are captured from the same sample.
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await require('./ui-fixture.cjs')(page, true);
    await page.evaluate(() => {
      const tick = sample.timeline.at(-2);
      Object.assign(tick, {
        diskReadMbSec: 4, diskWriteMbSec: 2, diskTotalMbSec: 6,
        netDownMbps: 0, netUpMbps: 0, netLoopbackMbps: .33, netPhysicalMbps: 0
      });
      sample.timestampMs = sample.timeline.at(-1).timestampMs;
      pushFrame({ ...sample, frameSeq:25 });
      fixture['view.state'] = { data: {
        ...sample, timestampMs: tick.timestampMs, timeLabel: tick.timeLabel, isReplay: true,
        replayOffsetSec: 1, frameSeq: 0,
        disk: { ...sample.disk, totalReadMbSec: tick.diskReadMbSec, totalWriteMbSec: tick.diskWriteMbSec },
        network: { ...sample.network, physicalDownMbps: tick.netDownMbps, physicalUpMbps: tick.netUpMbps,
          loopbackDownMbps: tick.netLoopbackMbps, loopbackUpMbps: 0 }
      } };
      window.captions = [];
      for (const canvas of [canvasDiskScope, canvasNetSpec]) {
        const ctx = canvas.getContext('2d');
        const draw = ctx.fillText.bind(ctx);
        ctx.fillText = (...args) => { captions.push(args[0]); draw(...args); };
      }
    });
    await page.locator('#timelineCanvas').press('ArrowLeft');
    await page.waitForFunction(() => captions.includes('回放 · 30s'), null, { timeout: 3000 });
    const values = await page.evaluate(() => ({ captions, mini: kpiNetMini.textContent }));
    assert.ok(values.captions.includes('▲ 读 4.0 MiB/s') && values.captions.includes('▼ 写 2.0 MiB/s'));
    assert.ok(values.captions.includes('↓ 0 B/s') && values.captions.includes('↑ 0 B/s'));
    assert.match(values.mini, /^0 B\/s/);
    assert.deepEqual(errors, []);
    await page.close();
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
