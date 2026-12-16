// Fictional Studio workstation, rendered through the shipping page and test bridge.
// NODE_PATH=<Playwright node_modules> node scripts/capture-hardware.cjs <output>
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const loadUI = require('../tests/ui-fixture.cjs');
const { studio } = require('./capture-previews.cjs');

function workstation() {
  const demo = studio('dark');
  const { cpu, disk, processes, timeline } = demo.sample;
  Object.assign(cpu, {tempSource:'hwinfo', packageTempC:66});
  cpu.cores.forEach(c => { c.tempC = 42 + Math.round(c.totalPct / 4); });
  disk.drives = [
    ['C:', '系统', 7.2, 2.1, 108, 46, .7, .12, 11, 954, 372, 46],
    ['D:', '素材', 57.8, 1.6, 251, 32, 1.8, .36, 47, 1908, 619, 51],
    ['E:', '渲染', 2.1, 20.2, 42, 218, .9, .21, 26, 1908, 828, 44],
    ['F:', '归档', 1.3, .3, 22, 9, 1.1, .03, 5, 3816, 954, 38]
  ].map(([name,label,readMbSec,writeMbSec,readIops,writeIops,avgLatencyMs,queueDepth,activePct,totalGb,freeGb,tempC]) =>
    ({name,label,readMbSec,writeMbSec,readIops,writeIops,avgLatencyMs,queueDepth,activePct,totalGb,freeGb,tempC,tempStatus:'ok'}));

  const id = 'studio-gpu';
  const tasks = [
    [4820, '3D', 5940, 336], [6532, 'Video Encode', 940, 108],
    [7164, 'Video Decode', 528, 84], [5112, '3D', 312, 62],
    [7864, 'Copy', 158, 12], [9328, '3D', 114, 26], [1588, '3D', 46, 8]
  ];
  const frames = timeline.map(({timestampMs, cpuTimePct}, i) => {
    const render = Math.min(98, Math.round(18 + cpuTimePct * .82 + 8*Math.sin(i*.7) + (i > 40 ? 25 : 0)));
    const encode = Math.round(render * (.52 + .13*Math.cos(i*.95)));
    const decode = Math.round(11 + 4*Math.sin(i*.43));
    const copy = Math.round(7 + i*5%11);
    const engines = [['3D',render],['Video Encode',encode],['Video Decode',decode],['Copy',copy]]
      .map(([type,utilPct]) => ({type,utilPct}));
    const loads = [render-7,encode,decode,4.5,copy,1.8,.7];
    const device = {id,name:'Studio Graphics 16G',pciLocation:'01:00.0',isIntegrated:false,
      utilizationPct:render,busiestEngine:'3D',engines,
      dedicatedUsedMb:8576,dedicatedTotalMb:16384,sharedUsedMb:694,sharedLimitMb:16384,
      sensors:{source:'nvml',pciBound:true,tempC:68,hotspotTempC:null,powerW:212.6,powerLimitW:285,
        coreClockMhz:2415,memClockMhz:10500,fanPct:47,pcieLink:'PCIe Gen4 ×16'}};
    return {enabled:true,available:true,sampledAtMs:timestampMs,devices:[device],
      processes:tasks.map(([pid,primaryEngine,dedicatedMb,sharedMb],j) => {
        const {name,createTime} = processes.find(p => p.pid === pid);
        return {deviceId:id,pid,name,createTime,primaryEngine,utilPct:loads[j],dedicatedMb,sharedMb};
      })};
  });
  return { demo, frames };
}

module.exports = { workstation };
if (require.main === module) (async () => {
  assert.ok(process.argv[2], 'Pass an output directory');
  const out = path.resolve(process.argv[2]);
  fs.mkdirSync(out, {recursive:true});
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1440,height:900},deviceScaleFactor:1.25});
    const errors = [];
    page.setDefaultTimeout(5000);
    page.on('pageerror', error => errors.push(String(error)));
    await page.route(/^https?:/, route => route.abort());
    const {demo, frames} = workstation();
    await loadUI(page, false, true, false, demo);
    await page.evaluate(() => document.fonts.ready);
    await page.locator('.nav-item[data-view="hardware"]').click();
    await page.locator('#view-hardware.active[data-hw-tab="all"]').waitFor();
    await page.evaluate(frames => {
      for (const gpu of frames) {
        sample.gpu = gpu;
        pushFrame({...sample, timestampMs:gpu.sampledAtMs});
      }
    }, frames);
    const save = async name => {
      await page.mouse.move(1,1);
      await page.waitForTimeout(650);
      assert.deepEqual(errors, []);
      const png = await page.screenshot();
      fs.writeFileSync(path.join(out, name + '-22.png'), png, {flag:'wx'});
    };
    await page.locator('.gpu-ov-proc-row').first().waitFor();
    assert.equal(await page.locator('#hwDiskOverviewBody tr').count(), 4);
    await save('hardware-overview');
    await page.locator('button[data-hw-tab="gpu"]').click();
    await page.locator('.gpu-sched-btn').first().waitFor();
    assert.equal(await page.locator('.gpu-sched-btn').count(), frames.at(-1).processes.length);
    assert.ok((await page.locator('.gpu-main-spark path').getAttribute('d')).length > 200);
    await save('gpu-cockpit');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
