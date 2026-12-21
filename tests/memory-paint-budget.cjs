// Canvas-level checks: don't use elapsed-time assertions on shared CI hardware.
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    for (const dpr of [1, 1.5]) {
      const page = await browser.newPage({deviceScaleFactor:dpr});
      await page.setContent('<canvas></canvas>');
      await page.addScriptTag({path:path.join(__dirname, '../ui/viz-renderers.js')});
      await page.evaluate(() => {
        const canvas = document.querySelector('canvas');
        const ctx = canvas.getContext('2d', {alpha:false});
        const viz = new CoreSpecViz.MemoryDualChamberViz(canvas);
        const base = { physicalTotalGb:32, physicalUsedGb:16, workingActiveGb:14, compressedGb:1, modifiedGb:1,
          standbyGb:12, freeGb:4, hasDetailedStandbySplit:true, kernelPagedGb:1, kernelNonPagedGb:.5,
          commitChargeGb:24, commitLimitGb:48, inversionCount:0 };
        const labels = [];
        const text = ctx.fillText.bind(ctx);
        ctx.fillText = (value,...args) => { labels.push([value,ctx.fillStyle]); text(value,...args); };
        const draw = (patch={}, opts={}) => {
          labels.length = 0;
          return viz.render({...base,...patch}, null, {dt:.05,...opts});
        };
        const check = (ok,msg) => {
          if (!ok) throw Error([canvas.style.cssText,devicePixelRatio,msg,JSON.stringify(labels)].join(' '));
        };
        for (const [w,h] of [[302,178],[220,139],[302,121],[164,78]]) {
          canvas.style.cssText = 'width:'+w+'px;height:'+h+'px';
          draw({}, {sync:true});
          check(labels.length, 'resize lost');
          const rails = canvas.dataset.layout === 'rails';
          const slide = i => ({workingActiveGb:14+i/128, modifiedGb:1-i/128});
          // Equal used/total and percentages; one internal boundary drifts.
          // A single increment is subpixel, the cumulative change is not.
          draw(slide(1));
          check(!labels.length, 'redrew subpixel jitter');
          let paints = 0;
          for (let i=2; i<=24; ++i) {
            check(!draw(slide(i)), 'tiny steps unexpectedly started an animation');
            if (labels.length) paints++;
          }
          check(paints > 0 && paints < 23, 'cumulative drift lost or every sample painted');
          draw({}, {sync:true});
          draw(slide(1));
          draw(slide(1), {reducedMotion:true});
          check(labels.length, 'reduced motion did not snap to the true boundary');
          draw(slide(1), {sync:true});
          check(!labels.length, 'unchanged sync repainted');
          draw({}, {sync:true});
          draw({physicalUsedGb:16.0001, commitChargeGb:24.0001});
          check(!labels.length, 'redrew indistinguishable readings');
          draw({commitChargeGb:24.06,commitPct:50});
          check(labels.some(([s])=>s.includes('24.1')), 'capacity text stale');
          draw({commitPct:81.99});
          draw({commitPct:82.01});
          check(labels.some(([,ink])=>ink.toLowerCase()===CoreSpecViz.getPalette().danger.toLowerCase()),
            'identically rounded pressure threshold lost');
          draw({compressedGb:null},{updateText:false});
          check(labels.some(([s])=>s.includes('压缩 —')), 'unavailable compression');
          draw({compressedGb:0},{updateText:false});
          check(labels.some(([s])=>/压缩 0\.0( GiB|G)/.test(s)), 'true zero compression');
          draw({}, {sync:true});
          document.documentElement.dataset.theme = rails ? 'light' : 'dark';
          CoreSpecViz.invalidatePaletteCache();
          draw();
          check(labels.length, 'new palette with unchanged readings');
          check(draw({commitChargeGb:32}), 'large change did not animate');
          check(draw({commitChargeGb:32}) && labels.length, 'animation frame skipped');
          check(!draw({commitChargeGb:32},{sync:true}) && labels.length, 'final paint after motion skipped');
          if (!rails) {
            draw({commitChargeGb:0,commitPct:0}, {sync:true});
            draw({commitChargeGb:.0001,commitPct:0});
            check(labels.length, 'zero-to-positive pointer lost');
          }
        }
      });
      await page.close();
    }
    console.log('PASS memory paint budget: dials, rails, drift, labels, pressure, palette, motion');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode=1; });
