// Production CSS, table engine and app; synthetic telemetry on the isolated bridge.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

const longName = 'StudioRenderWorkerWithAnExceptionallyLongExecutableNameToInspect.exe';
const processes = [61.9, 4096.5, 999.9].map((ioReadMbSec, i) => {
  const pid = 6512 + i;
  const name = ['FrameEncoder.exe', longName, 'RenderStudio.exe'][i];
  const netTotalBytesSec = [1_250_000_000, 999_900_000, 45_000][i];
  return {name, pid, createTime:'123', key:pid + ':123', category:'app', riskLevel:'L0', rowState:'normal',
    privateWsMb:750, commitMb:2960, commitRatio:3.95, isCommitInversion:true, cpuPct:25.3, equivCores:5.1,
    ioReadMbSec, ioWriteMbSec:0, netTotalBytesSec, netDownBytesSec:netTotalBytesSec, netUpBytesSec:0};
});
const sample = {processes, totalProcessCount:processes.length, network:{perProcessNetStatus:'active', adapters:[], connections:[]}};
const ready = {isElevated:true, perProcessNetStatus:'active', workspace:{railCollapsed:false, activeView:'overview'}};
const measure = page => page.evaluate(async () => {
  await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve())));
  const headers = [...procHeadRow.querySelectorAll('th[data-col-id]')];
  const rows = [...procTableBody.querySelectorAll('tr[data-key]')];
  const clips = els => els.filter(el => el.scrollWidth > el.clientWidth + 1).map(el => el.textContent);
  return {
    available:procTableScroll.clientWidth, overflow:procTableScroll.scrollWidth - procTableScroll.clientWidth,
    widths:headers.map(h => h.offsetWidth), filler:procHeadRow.lastElementChild.offsetWidth,
    labels:headers.filter(h => {
      const label = h.querySelector('.th-label').getBoundingClientRect();
      const box = h.getBoundingClientRect();
      return label.left < box.left || label.right > box.right - 3;
    }).map(h => h.textContent),
    values:clips([...procTableBody.querySelectorAll('.lx-meter-readout [data-proc-tip-col]')]),
    names:clips(rows.map(row => row.querySelector('.proc-name-main'))),
    trackWidths:rows.map(row => row.querySelector('.proc-rate .lx-meter-track').offsetWidth),
    rates:rows.map(row => [...row.querySelectorAll('.proc-rate [data-proc-tip-col]')].map(el => el.textContent))
  };
});

async function run(browser, deviceScaleFactor) {
  const page = await browser.newPage({viewport:{width:1440,height:900}, deviceScaleFactor});
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  try {
    await loadUI(page, false, true, false, {sample,ready});
    // Second sample activates hysteresis-gated heat glyphs alongside the numbers.
    await page.waitForTimeout(650);
    await page.evaluate(() => pushFrame(sample));
    await page.waitForSelector('.proc-rate[data-heat="3"] .heat-glyph:not([hidden])',{timeout:3000});
    for (const width of [647,768,960,1060,1280,1440,1920]) {
      await page.setViewportSize({width,height:900});
      const m = await measure(page);
      assert.deepEqual(m.labels, []);
      assert.deepEqual(m.values, []);
      assert.deepEqual(m.rates, [['61.9 MiB/s','1.25 GB/s'], ['4096.5 MiB/s','999.9 MB/s'], ['999.9 MiB/s','45.0 KB/s']]);
      assert.equal(new Set(m.trackWidths).size, 1);
      assert.equal(m.overflow, Math.max(0,734 - m.available));
      assert.ok(m.names.includes(longName));
      assert.deepEqual(m.names,[longName]);
      if (width === 1440) assert.ok(m.widths[0] >= 300 && m.widths[5] >= 128 && m.widths[6] >= 118);
      if (width === 1920) assert.ok(m.widths[0] === 390 && m.filler > 100);
      console.log(width, deviceScaleFactor, m.widths.join('/'), 'overflow:',m.overflow);
    }
    await page.locator('#procTableBody .proc-name-main').filter({hasText:longName}).hover();
    await page.waitForFunction(name => portalTooltip.offsetWidth && portalTooltip.textContent === name, longName, {timeout:2500});
    const disk = page.locator('#procHeadRow [data-col-id="disk"]');
    await disk.click();
    assert.equal(await disk.getAttribute('aria-sort'), 'descending');
    await page.waitForFunction(() => sent.some(x => x.payload?.tablePrefs?.process?.sortBy === 'disk'), null, {timeout:2500});
    const saved = () => page.evaluate(() => sent.filter(x => x.payload?.tablePrefs?.process).at(-1).payload.tablePrefs.process);
    const sorted = await saved();
    assert.equal(sorted.widthsCustomized, false);
    assert.equal(sorted.columns.find(c => c.id === 'disk').widthPx, 96);

    // First drag freezes rendered sizes, not the defaults. Filler absorbs the delta.
    const before = await measure(page);
    const grip = await disk.locator('.col-resizer').boundingBox();
    await page.mouse.move(grip.x + 2, grip.y + 6);
    await page.mouse.down();
    await page.mouse.move(grip.x + 26, grip.y + 6);
    await page.mouse.up();
    const after = await measure(page);
    assert.deepEqual(after.widths, before.widths.map((w,i) => i === 5 ? w + 24 : w));
    assert.equal(after.filler, before.filler - 24);
    assert.equal(await disk.getAttribute('aria-sort'), 'descending');
    await page.waitForFunction(() => sent.some(x => x.payload?.tablePrefs?.process?.widthsCustomized), null, {timeout:2500});
    const customized = await saved();
    assert.deepEqual(customized.columns.filter(c => c.visible).map(c => c.widthPx), after.widths);
    await page.setViewportSize({width:960, height:640});
    const resized = await measure(page);
    assert.deepEqual(resized.widths, after.widths);
    assert.ok(resized.overflow > 0);
    assert.deepEqual(errors, []);

    // New session: custom widths, including one unusually short optional rate.
    const reopened = await browser.newPage({viewport:{width:1920,height:900},deviceScaleFactor});
    try {
      const read = customized.columns.find(c => c.id === 'ioRead');
      Object.assign(read, {visible:true, widthPx:76});
      const settings = {workspace:ready.workspace,tablePrefsVersion:2,tablePrefs:{process:customized}};
      await loadUI(reopened,false,true,false,{sample, ready:{...ready,settings}});
      const actual = await measure(reopened);
      assert.deepEqual(actual.widths,[...after.widths,76]);
      const clipped = reopened.locator('[data-proc-tip-col="ioRead"]').filter({hasText:'4096.5 MiB/s'});
      assert.ok(await clipped.evaluate(el => el.scrollWidth > el.clientWidth + 1));
      await clipped.hover();
      await reopened.waitForFunction(() => portalTooltip.offsetWidth && portalTooltip.textContent === '4096.5 MiB/s', null, {timeout:2500});
    } finally { await reopened.close(); }
  } finally { await page.close(); }
}
(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try { for (const scale of [1,1.25]) await run(browser,scale); }
  finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
