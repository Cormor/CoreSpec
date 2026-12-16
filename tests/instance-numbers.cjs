// Real columns and defaults in a narrow window. The fixture supplies only
// synthetic process identities, including values above signed 32-bit range.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const { studio } = require('../scripts/capture-previews.cjs');
const loadUI = require('./ui-fixture.cjs');

async function check(browser, scale, ids) {
  const page = await browser.newPage({viewport:{width:744,height:520}, deviceScaleFactor:scale, reducedMotion:'reduce'});
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  page.setDefaultTimeout(4000);
  const largest = String(ids.at(-1));
  const data = studio('light');
  const rows = ids.map(pid => ({...data.sample.processes[0], pid, parentPid:pid-4, key:pid + ':12345', createTime:'12345'}));
  data.sample.processes = rows;
  data.sample.network.connections = rows.map((p, i) => ({
    pid:p.pid, processName:p.name, createTime:p.createTime, protocol:'TCP', domain:'WAN',
    state:'Established', localAddress:'127.0.0.1', remoteAddress:'192.0.2.8', remotePort:443, localPort:4870 + i
  }));
  try {
    await loadUI(page, false, true, false, data);
    await page.evaluate(ids => {
      fixture['service.list'] = {data:ids.map((pid,i) => ({
        name:'Service'+i, processName:'Demo'+i+'.exe', createTime:'12345', pid, status:'Running'
      }))};
    },ids);
    for (const [tab,body] of [['overview','procTableBody'], ['network','netConnTableBody'], ['startup','serviceTableBody']]) {
      if (tab !== 'overview') await page.click('[data-view='+tab+']');
      if (tab === 'startup') await page.click('[data-startup-tab=services]');
      const expected = [...ids];
      if (tab === 'overview') {
        await page.click('#btnColumnConfig');
        await page.click('.portal-check-row[data-col-id="ppid"] [role=checkbox]');
        await page.keyboard.press('Escape');
        expected.push(...rows.map(p => p.parentPid));
        expected.sort((a,b) => a-b);
      }
      const cells = page.locator('#'+body+' td.instance-number');
      await cells.first().waitFor();
      if (tab === 'startup') {
        const target = cells.getByRole('button',{name:new RegExp(largest)});
        await target.focus();
        assert.ok((await target.getAttribute('title')).includes(largest));
      }
      for (const width of [744,1280,647]) {
        await page.setViewportSize({width,height:520});
        await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
        const metrics = await cells.evaluateAll(group => group.map(td => {
          const el = td.firstElementChild || td;
          const digits = new Range();
          digits.selectNodeContents(el);
          const bounds = digits.getBoundingClientRect();
          const box = el.getBoundingClientRect();
          return {pid:Number(el.innerText), fits:el.scrollWidth <= el.clientWidth &&
            bounds.left >= box.left + 2 && bounds.right <= box.right - 2};
        }));
        assert.deepEqual(metrics.map(m => m.pid).sort((a,b) => a-b),expected);
        assert.ok(metrics.every(m => m.fits), tab + ' ' + width + ' @' + scale + ': ' + JSON.stringify(metrics));
      }
      if (ids.length === 1) continue;
      const long = cells.filter({hasText:'4294967294'});
      const header = page.locator('#'+body+' >> xpath=..').locator('th[data-col-id="pid"]');
      for (let i=0; i<6; i++) await header.press('Shift+ArrowLeft');
      const target = tab === 'startup' ? long.locator('button') : long;
      assert.ok(await target.evaluate(el => el.scrollWidth > el.clientWidth));
      if (tab !== 'startup') {
        await target.hover();
        await page.waitForFunction(() => portalTooltip.offsetWidth && portalTooltip.textContent === '4294967294');
      } else assert.match(await target.getAttribute('aria-label'), /4294967294/);
    }
    assert.deepEqual(errors,[]);
    console.log('PID / parent / network / service, up to',largest.length,'digits at DPR',scale);
  } finally { await page.close(); }
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    // A mixed table adopts its largest ID's floor. Exercise the tighter
    // six- and seven-digit layouts on their own, before testing overrides.
    for (const scale of [1,1.25]) {
      for (const ids of [[157304],[1234567],[157304,1234567,4294967294]]) await check(browser,scale,ids);
    }
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
