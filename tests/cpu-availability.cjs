// Production renderer and synthetic IPC only. No host, process or CPU changes.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');

(async () => {
  const browser = await chromium.launch({args: ['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport: {width: 1440, height: 900}});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.stack));
    await require('./ui-fixture.cjs')(page, true, true, false);
    const el = selector => page.locator(selector);
    const text = selector => el(selector).textContent();
    const chart = el('#timelineCanvas');
    const core = el('#canvasCore3D');
    assert.equal(await text('#kpiCpuTime'), '50.0%'); // Older host, no flag
    await core.press('ArrowRight');
    await el('.core-cursor-hint').waitFor();
    await page.evaluate(() => {
      window.healthy = {...structuredClone(sample.cpu), timeAvailable: true};
      window.missing = {...healthy, timeAvailable: false, timePct: 0, userPct: 0,
        kernelPurePct: 0, dpcPct: 0, isrPct: 0, equivCores: 0, utilityPct: null,
        baseClockGhz: 0, currentFreqGhz: null, physicalCores: 0, cores: []};
      pushFrame({cpu: missing, healthLevel: 'unknown', memory: {physicalUsedPct: 55}}, 'telemetry.fast');
    });
    assert.equal(await text('#kpiCpuTime'), '—');
    assert.equal(await text('#collapsedCpuVal'), '—');
    assert.equal(await text('#cpuEquivTag'), '4 逻辑核');
    assert.equal(await text('#kpiMemPhys'), '55.0%');
    assert.equal(await text('#kpiCpuSub'), 'CPU 时间未采集 · 效用 —');
    assert.match(await text('#railHealthTitle'), /数据不全/);
    await el('.core-cursor-hint').waitFor({state:'hidden'});
    assert.match(await core.getAttribute('aria-valuetext'), /暂无/);
    await page.evaluate(() => {
      pushFrame({cpu: healthy, healthLevel:'healthy'}, 'telemetry.fast');
    });
    assert.equal(await text('#kpiCpuTime'), '50.0%');
    await el('.core-cursor-hint').waitFor();
    assert.equal(await core.getAttribute('aria-valuemax'), '3');

    await chart.hover();
    assert.match(await text('#portalTooltip'), /CPU [0-9]/);
    await page.evaluate(() => {
      sample.cpu = missing;
      sample.timeline = sample.timeline.map(t => ({...t, cpuTimePct:null, cpuUtilityPct:null, equivCores:null}));
      pushFrame(structuredClone(sample));
    });
    await el('#historyPeak:disabled').waitFor();
    assert.match(await chart.getAttribute('aria-valuetext'), /CPU 时间未记录/);
    assert.match(await text('#portalTooltip'), /CPU — · 内存 \d/);
    await el('.nav-item[data-view=hardware]').click();
    assert.match(await text('#hwCpuOverviewBars'), /暂无读数/);
    assert.match(await text('#hwCpuOverviewBars'), /— · —/);
    assert.equal(await el('#hwCpuCoreMatrix .hw-core-tile').count(), 0);
    await page.evaluate(() => pushFrame({cpu: {...missing, utilityPct: 112}}, 'telemetry.fast'));
    assert.match(await text('#hwCpuOverviewBars'), /112% · —/);
    await el('button[data-hw-tab=cpu]').click();
    assert.match(await text('#hwCpuSummary'), /基准 — · 估算均值 —/);
    assert.match(await text('#hwCoreTableBody'), /暂无核心采样数据/);
    await page.evaluate(() => {
      const cpu = {...healthy, timePct: 0, equivCores: 0, utilityPct: null,
        currentFreqGhz: null, cores: healthy.cores.map(c => ({...c, freqGhz:null}))};
      pushFrame({cpu}, 'telemetry.fast');
    });
    assert.doesNotMatch(await text('#hwCoreTableBody'), /GHz|暂无核心采样数据/);
    assert.match(await text('#hwCpuSummary'), /估算均值 — · 效用 —/);
    await page.evaluate(() => {
      sample.cpu = healthy;
      sample.timeline[0].cpuTimePct = 0;
      sample.timeline[1].cpuTimePct = 20;
      sample.timeline[46].cpuTimePct = 40;
      sample.timeline[47].cpuTimePct = 60;
      pushFrame(structuredClone(sample));
    });
    assert.match(await text('#hwCoreTableBody'), /3.40 GHz/);
    await el('.nav-item[data-view=overview]').click();
    assert.equal(await text('#kpiCpuTime'), '50.0%');
    await el('#historyPeak:enabled').waitFor();
    await el('#btnReview').click();
    const rows = el('#reviewRows .review-track');
    const cpu = rows.first();
    const comparison = cpu.locator('span.mono');
    assert.equal(await cpu.locator('strong').textContent(), '—');
    assert.equal(await comparison.textContent(), '30.0%');
    assert.equal(await cpu.locator('button').textContent(), '60.0%');
    assert.equal((await cpu.locator('path').getAttribute('d')).match(/M/g).length, 2);
    await el('#reviewPin').click();
    await el('#reviewCursor').press('ArrowLeft');
    await el('#reviewCursor').press('ArrowLeft');
    assert.equal(await cpu.locator('strong').textContent(), '60.0%');
    assert.equal(await comparison.textContent(), '—');
    assert.match(await rows.nth(1).locator('span.mono').textContent(), /百分点/);
    await page.keyboard.press('Escape');

    await page.evaluate(() => {
      fixture['view.state'] = {data: {...sample, isReplay:true, replayOffsetSec:1,
        timestampMs: sample.timeline.at(-2).timestampMs, cpu: missing}};
    });
    await chart.press('ArrowLeft');
    await el('#appShell[data-stream-mode=replay]').waitFor();
    await page.waitForFunction(() => document.querySelector('#kpiCpuTime').textContent === '—');
    await el('#procTableBody tr[data-key]').first().click();
    const historyUtility = el('#drawerBody .kv-box').filter({hasText:'估算效用'});
    await historyUtility.waitFor();
    assert.equal(await historyUtility.locator('.kv-val').textContent(), '—');
    assert.match(await historyUtility.getAttribute('title'), /整机效用率/);
    await page.keyboard.press('Escape');
    await page.evaluate(() => { delete fixture['view.state']; });
    await page.keyboard.press('Escape');
    await el('#appShell[data-stream-mode=live]').waitFor();
    await page.waitForFunction(() => document.querySelector('#kpiCpuTime').textContent === '50.0%');
    await page.evaluate(() => {
      pushFrame({cpu: missing}, 'telemetry.fast');
      pushFrame({cpu: {...healthy, timePct:0, equivCores:0}}, 'telemetry.fast');
    });
    await page.waitForFunction(() => document.querySelector('#kpiCpuTime').textContent === '0.0%');

    // Optional process column and drawer: an unavailable estimate does not
    // invalidate the independent CPU time measurement, nor mean zero.
    await el('#btnColumnConfig').click();
    await page.getByRole('checkbox', {name: /估算效用/}).click();
    await page.keyboard.press('Escape');
    const utility = el('#procTableBody [data-proc-tip-col=cpuUtil]');
    const setUtility = value => page.evaluate(v => {
      sample.processes[0].cpuUtilityPct = v;
      pushFrame(structuredClone(sample));
    }, value);
    await setUtility(9.5);
    assert.equal(await utility.textContent(), '9.5%');
    await utility.hover();
    await page.waitForFunction(() => document.querySelector('#portalTooltip').textContent.includes('整机效用率'));
    await utility.click();
    await el('#dLiveCpuUtil').waitFor();
    assert.equal(await text('#dLiveCpuUtil'), '9.5%');
    await setUtility(null);
    assert.equal(await utility.textContent(), '—');
    assert.equal(await text('#dLiveCpuUtil'), '—');
    assert.match(await text('#dLiveCpu'), /5.00%/);
    await setUtility(0);
    assert.equal(await text('#dLiveCpuUtil'), '0.0%');
    await page.keyboard.press('Escape');
    const grid = await page.evaluate(() => {
      const host = document.createElement('div');
      const topology = [0,1,64,65].map(index => ({index, coreIndex:-1, group:index >> 6,
        logicalProcessorIndex:index % 64, label:'CPU '+index}));
      CoreSpecCorePicker.mountCoreGrid(host, {topology});
      const counts = () => [host.querySelectorAll('.core-check').length,
        host.querySelectorAll('.re-smt-head,[data-preset=phys],[data-preset=no0]').length];
      const unavailable = counts();
      const cores = topology.map(c => ({...c, coreIndex: 0}));
      CoreSpecCorePicker.mountCoreGrid(host, {topology: {cores, physicalCoreCount:0}});
      const unknownCount = counts();
      CoreSpecCorePicker.mountCoreGrid(host, {topology: {cores, physicalCoreCount:2}});
      return [unavailable, unknownCount, counts()];
    });
    assert.deepEqual(grid, [[4, 0], [4, 0], [4, 4]]);
    assert.deepEqual(errors, []);
    console.log('CPU availability, recovery, timeline, review and hardware passed');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
