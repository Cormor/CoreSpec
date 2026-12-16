// Production controls on synthetic full/fast IPC; no OS counters or controls.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const fixture = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1600,height:960}});
    const errors = [];
    page.setDefaultTimeout(3500);
    page.on('pageerror', e => errors.push(e.stack));
    await page.addInitScript(() => {
      window.__installCoreSpecChecks = ({Viz}) => {
        for (const [field, type] of [['diskPoint', Viz.DiskOscilloscopeViz], ['netPoint', Viz.NetworkSpectrumViz]]) {
          const push = type.prototype.pushSample;
          type.prototype.pushSample = function(...args) {
            window[field] = args;
            return push.apply(this, args);
          };
        }
      };
    });
    await fixture(page, true, true, false);
    const el = id => page.locator('#' + id);
    const text = id => el(id).textContent();
    const view = id => page.locator('.nav-item[data-view=' + id + ']').click();
    const drive = {name:'F:', label:'Studio', tempC:41, totalGb:200, freeGb:50, readMbSec:2, writeMbSec:3,
      readIops:6, writeIops:4, avgLatencyMs:4, queueDepth:1, activePct:92};
    const blank = {readMbSec:null, writeMbSec:null, readIops:null, writeIops:null,
      avgLatencyMs:null, queueDepth:null, activePct:null};
    const idle = Object.fromEntries(Object.keys(blank).map(key => [key,0]));
    const gap = {totalReadMbSec:null,totalWriteMbSec:null,totalIops:null,totalQueueDepth:null,maxLatencyMs:null};
    const none = {physicalDownMbps:null,physicalUpMbps:null,loopbackDownMbps:null,loopbackUpMbps:null};
    await page.evaluate(d => {
      sample.disk.drives = [d];
      sample.network.adapters.length = 1;
      sample.timeline = sample.timeline.map(t => ({...t,diskReadMbSec:null,diskWriteMbSec:0,diskTotalMbSec:null,
        netDownMbps:null,netUpMbps:0,netPhysicalMbps:null,netLoopbackMbps:null}));
      pushFrame(structuredClone(sample));
    }, drive);
    const full = (disk, net = {}, adapter = {}) => page.evaluate(({disk, net, adapter}) => {
      Object.assign(sample.disk,disk);
      Object.assign(sample.network,net);
      Object.assign(sample.network.adapters[0],adapter);
      pushFrame(structuredClone(sample));
    }, {disk, net, adapter});
    const fast = data => page.evaluate(frame => pushFrame(frame,'telemetry.fast'), data);

    await fast({timestampMs:149100,disk:{...gap,totalWriteMbSec:4},network:{...none,physicalUpMbps:5,loopbackDownMbps:1}});
    assert.deepEqual(await page.evaluate(() => [diskPoint,netPoint]), [[null,4,149100],[null,5,null,149100]]);
    assert.equal(await text('collapsedDiskVal'), '—');
    assert.equal(await text('collapsedNetVal'), '—');
    assert.doesNotMatch(await text('kpiDiskMini'), /0\.0|MiB/);
    assert.doesNotMatch(await text('kpiNetMini'), /B\/s/);
    for (const id of ['collapsedDiskFill','collapsedNetFill']) {
      assert.ok(await el(id).evaluate(node => node.hidden && node.style.transform === 'scaleX(0)'));
    }
    await fast({disk:{totalReadMbSec:0,totalWriteMbSec:0,maxLatencyMs:0},
      network:{physicalDownMbps:0,physicalUpMbps:0,loopbackDownMbps:8,loopbackUpMbps:0}});
    assert.equal(await text('collapsedDiskVal'), '0.0 MiB/s');
    assert.equal(await text('collapsedNetVal'), '0 B/s');
    assert.match(await text('kpiNetMini'), /环回接口 1.0 MB\/s/);
    await el('timelineCanvas').hover();
    assert.match(await text('portalTooltip'), /读 — \/ 写 0.0 MiB\/s.*↓— ↑0 B\/s/);
    assert.match(await page.locator('[data-proc-tip-col=disk]').textContent(), /1.0 MiB\/s/);

    await full({...gap,drives:[{...drive,...blank,writeMbSec:0,readIops:9,queueDepth:0}]}, none);
    await view('hardware');
    const quick = el('hwDiskOverviewBody').locator('tr').first();
    const cells = row => row.locator('td').allTextContents();
    assert.deepEqual((await cells(quick)).slice(1), ['—','0.0 MiB/s','41°C','—','— / 0.0']);
    assert.match((await cells(quick))[0], /Studio —/);
    await page.locator('button[data-hw-tab=disk]').click();
    const row = el('hwDiskTableBody').locator('tr').first();
    assert.match(await text('hwDiskCount'), /读 — \/ 写 — · IOPS —/);
    assert.deepEqual((await cells(row)).slice(1,7), ['—','0.00 MiB/s','—','—','0.00','—']);
    assert.match(await row.textContent(), /41 °C/);
    assert.match(await row.textContent(), /75%/);
    await full({totalReadMbSec:2,totalWriteMbSec:3,totalIops:10,drives:[drive]});
    assert.deepEqual((await cells(row)).slice(1,7), ['2.00 MiB/s','3.00 MiB/s','10','4.00 ms','1.00','92%▲']);
    await row.evaluate(node => {window.diskRow = node;});
    const tickDrive = {...drive};
    await fast({disk:{...gap,drives:[{...tickDrive,...blank}]}});
    assert.deepEqual((await cells(row)).slice(1,7), Array(6).fill('—'));
    assert.ok(await row.evaluate(node => node === diskRow &&
      [...node.cells].slice(1,7).every(td => !td.hasAttribute('data-heat') &&
        [...td.querySelectorAll('.lx-meter-fill')].every(fill => !fill.getBoundingClientRect().width))));
    assert.match(await row.textContent(), /Studio.*41 °C.*75%/);
    await fast({disk:{totalReadMbSec:0,totalWriteMbSec:0,totalIops:0,drives:[{...tickDrive,...idle}]}});
    assert.deepEqual((await cells(row)).slice(1,7), ['0.00 MiB/s','0.00 MiB/s','0','0.00 ms','0.00','0%']);

    await view('network');
    await full({}, {...none,physicalDownMbps:0,loopbackDownMbps:4,loopbackUpMbps:4}, {downMbps:null,upMbps:0});
    assert.match(await text('netAdapterSummary'), /物理 ↓0 B\/s ↑— · 环回接口 1.0 MB\/s · TCP 2 \/ UDP 1/);
    const adapter = page.locator('.net-adapter-card').first();
    assert.match(await adapter.textContent(), /↓下—↑上0 B\/s.*累计 ↓150.0 MiB/);
    assert.ok(await adapter.locator('.lx-meter-fill').first().evaluate(fill => fill.hidden));
    await full({}, {loopbackUpMbps:null}, {downMbps:8,upMbps:null});
    assert.match(await text('netAdapterSummary'), /环回接口 ↓500.0 KB\/s ↑—/);
    assert.match(await adapter.textContent(), /↓下1.0 MB\/s↑上—/);
    await view('overview');
    await page.evaluate(() => {
      const old = structuredClone(sample);
      fixture['view.state'] = {data:{...old, ...old.timeline.at(-2),isReplay:true,replayOffsetSec:1,
        disk:{...old.disk,totalReadMbSec:null,totalWriteMbSec:0,maxLatencyMs:null},
        network:{...old.network,physicalDownMbps:null,physicalUpMbps:0}}};
    });
    await el('timelineCanvas').press('ArrowLeft');
    await page.locator('#appShell[data-stream-mode=replay]').waitFor();
    await page.waitForFunction(() => collapsedDiskVal.textContent === '—' && collapsedNetVal.textContent === '—');
    await page.evaluate(() => {delete fixture['view.state'];});
    await page.keyboard.press('Escape');
    await page.locator('#appShell[data-stream-mode=live]').waitFor();
    await page.waitForFunction(() => collapsedDiskVal.textContent === '5.0 MiB/s');
    // Overview envelopes explicitly omit both detail lists. The first view
    // projection can be one sequence older than the displayed aggregate tick.
    await page.evaluate(() => {
      sample.frameSeq = 70;
      pushFrame({frameSeq:71,detailsOmitted:true,disk:{...sample.disk,drives:[]},
        network:{...sample.network,adapters:[]}}, 'telemetry.fast');
    });
    await view('hardware');
    await row.filter({hasText:'Studio'}).waitFor();
    await view('overview');
    await page.evaluate(() => pushFrame({...sample, frameSeq:72, detailsOmitted:true,
      disk:{...sample.disk,drives:[]}, network:{...sample.network,adapters:[]}}));
    await view('network');
    await adapter.filter({hasText:'Adapter 0'}).waitFor();
    assert.deepEqual(errors, []);
    console.log('Disk and network: missing and partial counters, zero, fast ticks, detail rows, history and recovery passed');
  } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode=1;});
