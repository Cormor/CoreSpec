// Same panels as the desktop console; retain real scrollbars and fractional DPI.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const load = require('./ui-fixture.cjs');
const { studio } = require('../scripts/capture-previews.cjs');

async function check(browser, deviceScaleFactor) {
  const page = await browser.newPage({viewport:{width:1440,height:900}, deviceScaleFactor});
  page.setDefaultTimeout(3200);
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  const demo = studio('dark');
  const drive = {name:'F:',label:'Storage',readMbSec:3250.2,writeMbSec:912.6,readIops:124505,writeIops:19224,avgLatencyMs:120.5,queueDepth:10.2,activePct:95.2,totalGb:3815,freeGb:2524,tempC:48,tempStatus:'ok'};
  const long = 'Render studio - cache and projects';
  demo.sample.disk.drives = [drive, {...drive,name:'D:',label:long,readMbSec:0,writeMbSec:0,readIops:0,writeIops:0}];
  await load(page,false,true,false,demo);
  await page.evaluate(() => {
    const data = {config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[]},summary:{}};
    fixture['governance.getState'] = {data};
    pushFrame(data,'governance.changed');
    fixture['startup.list'] = {data:[{id:'1',name:'FrameEncoder',scope:'COMMON_STARTUP',enabled:true,
      fileExists:true,executablePath:'C:\\Studio Tools\\FrameEncoder.exe',publisher:'Studio Tools'}]};
  });
  const key = k => page.keyboard.press(k);
  const click = s => page.click(s);
  const wide = async (id, col, base) => {
    const head = page.locator('#' + id + ' th[data-col-id="' + col + '"]');
    await head.waitFor();
    await page.waitForFunction(([id,col,base]) =>
      document.querySelector('#' + id + ' th[data-col-id="' + col + '"]').offsetWidth > base, [id,col,base]);
    const data = await head.evaluate(th => {
      const table = th.closest('table');
      const scroller = table.closest('.table-scroll');
      return {w:th.offsetWidth, over:scroller.scrollWidth - scroller.clientWidth};
    });
    assert.ok(data.w > base && data.over <= 1, id + ' ' + JSON.stringify(data));
  };
  await key('3');
  await wide('netConnTable','processName',168);
  await key('4');
  await wide('startupTable','name',320);
  await click('[data-startup-tab=services]');
  await wide('serviceTable','startType',128);
  await key('7');
  await click('[data-gov-tab=rules]');
  await wide('govRulesTable','pattern',220);
  await click('[data-gov-tab=logs]');
  await wide('govLogsTable','detail',232);
  await key('5');
  await wide('spikeTable','process',140);
  await key('2');
  await click('[data-hw-tab=cpu]');
  await wide('hwCoreTable','totalPct',82);
  await click('[data-hw-tab=disk]');
  await wide('hwDiskTable','readMbSec',88);
  await page.waitForTimeout(650);
  await page.evaluate(() => pushFrame(sample));
  const iops = page.locator('#hwDiskTableBody td[data-disk-col=iops]').filter({hasText:'143729'});
  await iops.waitFor();
  const resize = async (width, height) => {
    await page.setViewportSize({width,height});
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
  };
  for (const w of [1440,960,744,647]) {
    await resize(w,w > 744 ? 720 : 520);
    const result = await iops.evaluate(cell => {
      const row = cell.closest('tr');
      const bad = [];
      for (const td of row.querySelectorAll('[data-disk-col]')) {
        const text = td.querySelector('.lx-meter-readout .mono') || td;
        if (text.scrollWidth > text.clientWidth) bad.push(td.dataset.diskCol);
      }
      const range = document.createRange();
      range.selectNodeContents(cell);
      const st = getComputedStyle(cell);
      const room = cell.getBoundingClientRect().width - parseFloat(st.paddingLeft) - parseFloat(st.paddingRight);
      return {bad,fits:range.getBoundingClientRect().width <= room,
        heights:Array.from(hwDiskTableBody.rows, tr => tr.offsetHeight),
        rate:row.querySelector('[data-disk-col=readMbSec] .mono').textContent};
    });
    assert.deepEqual(result.bad, [], w + 'px: ' + result.bad);
    assert.ok(result.fits, 'fractional overflow at ' + w);
    assert.equal(result.rate,'3250.20 MiB/s');
    assert.equal(new Set(result.heights).size,1);
  }
  await page.locator('#hwDiskTableBody td span').filter({hasText:long}).hover();
  await page.waitForFunction(text => portalTooltip.offsetWidth && portalTooltip.textContent.includes(text),long);
  // Trigger a real ellipsis without changing either integer DOM width.
  assert.ok(await iops.evaluate(el => {
    const range = document.createRange();
    range.selectNodeContents(el);
    const room = el.getBoundingClientRect().width - range.getBoundingClientRect().width;
    el.style.paddingInline = ((room + .2) / 2) + 'px';
    return el.scrollWidth === el.clientWidth && range.getClientRects().length > 1;
  }));
  await iops.hover();
  await page.waitForFunction(() => portalTooltip.offsetWidth && portalTooltip.textContent === '143729');
  await key('4');
  await click('[data-startup-tab=startup]');
  const scope = page.locator('#startupTableBody .startup-scope');
  await scope.waitFor();
  assert.equal(await scope.textContent(),'公共启动文件夹');
  assert.ok(await scope.evaluate(s => s.scrollWidth <= s.clientWidth &&
    s.lastElementChild.offsetTop > s.firstElementChild.offsetTop &&
    s.lastElementChild.getBoundingClientRect().bottom <= s.closest('td').getBoundingClientRect().bottom));
  assert.deepEqual(errors,[]);
  await page.close();
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    for (const dpr of [1,1.25]) await check(browser,dpr);
    console.log('Eight secondary tables, actual disk readouts, fractional ellipsis and compact startup scope passed');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
