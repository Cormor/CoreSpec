// Exercise the actual density buttons, real text metrics, and a horizontally scrolled table.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');
const { studio } = require('../scripts/capture-previews.cjs');

async function verify(browser, deviceScaleFactor) {
  const page = await browser.newPage({ viewport: { width:744, height:520 }, deviceScaleFactor });
  const errors = [];
  page.setDefaultTimeout(4000);
  page.on('pageerror', e => errors.push(e.stack));
  const demo = studio('dark');
  demo.ready.settings.overviewHeaderMode = 'auto';
  await loadUI(page, false, true, false, demo);
  const widths = [647, 744, 768, 804, 835, 940, 960, 1050, 1249, 1440];
  const key = k => page.keyboard.press(k);
  const mode = () => page.locator('#view-overview').getAttribute('data-header-mode');
  const densityWrites = () => page.evaluate(() => sent.filter(x =>
    x.cmd === 'settings.save' && x.payload.overviewHeaderMode).map(x => x.payload.overviewHeaderMode));
  await page.locator('#procSearch').click();
  await page.locator('#btnFreeze').click();
  await page.locator('#btnFreeze').click();
  assert.deepEqual(await densityWrites(), [], 'ordinary clicks overwrote auto');
  assert.equal(await mode(), 'compact');
  await page.setViewportSize({ width:1440, height:900 });
  await page.waitForSelector('#view-overview[data-header-mode="standard"]');
  assert.deepEqual(await densityWrites(), []);
  const chosen = '#overviewCollapsedModeSeg button[aria-pressed="true"]';
  await page.locator('#overviewHeaderModeSeg [data-header-mode=collapsed]').focus();
  await key('Enter');
  assert.equal(await mode(), 'collapsed');
  assert.ok(await page.locator(chosen).evaluate(n => n === document.activeElement));
  await key('Space');
  assert.deepEqual(await densityWrites(), ['collapsed']);
  for (const width of widths) {
    await page.setViewportSize({width, height:Math.max(453, Math.round(width*.62))});
    const problems = await page.evaluate(async () => {
      await document.fonts.ready;
      await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
      // Intentionally stress long unit-bearing text without altering telemetry.
      collapsedDiskVal.textContent = '4096.5 MiB/s';
      collapsedNetVal.textContent = '999.9 Mbit/s';
      collapsedMemVal.textContent = '100.0%';
      collapsedCpuVal.textContent = '100.0%';
      return Array.from(document.querySelectorAll('.collapsed-metric-label')).flatMap(label => {
        const a = label.lastElementChild.getBoundingClientRect();
        const b = label.nextElementSibling.getBoundingClientRect();
        const btn = label.closest('button'), c = btn.getBoundingClientRect();
        const inside = r => r.width && r.x >= c.x && r.y >= c.y && r.right <= c.right && r.bottom <= c.bottom;
        if (a.right > b.left + .5 && a.bottom > b.top + .5 ||
          !inside(a) || !inside(b) || !btn.contains(document.elementFromPoint(b.x + b.width/2, b.y + b.height/2)))
          return [btn.id];
        return [];
      });
    });
    assert.deepEqual(problems, [], String(width));
  }
  await page.locator('#overviewCollapsedModeSeg [data-header-mode=standard]').click();
  assert.ok(await page.locator('#overviewHeaderModeSeg button[aria-pressed=true]:focus').count());
  assert.deepEqual(await densityWrites(), ['collapsed','standard']);
  await page.locator('#canvasMemChamber[data-layout=dials]').waitFor();
  const card = page.locator('#memChamberWrap');
  assert.match(await card.getAttribute('aria-label'), /物理内存 .+%.*虚拟提交 .+%/);
  for (const id of ['#kpiMemAvailable','#kpiMemRemaining']) {
    assert.ok(await page.locator(id).isVisible());
    assert.match(await page.locator(id).textContent(), /GiB/);
  }
  await card.focus();
  await key('Space');
  await page.waitForSelector('#view-hardware.active[data-hw-tab=memory]');
  assert.equal(await page.locator('#appShell').getAttribute('data-stream-mode'), 'live');
  await page.locator('.nav-item[data-view=overview]').click();
  await page.setViewportSize({width:744,height:520});
  await page.locator('#procTableBody tr').first().focus();
  await page.evaluate(() => { procTableScroll.scrollLeft = procTableScroll.scrollWidth; });
  const verifyLocator = async () => page.evaluate(() => {
    const tr = document.activeElement, p = tr._lastProc;
    return procTableScroll.scrollLeft > 0 && p && !procRowLocator.hidden &&
      procRowLocator.firstElementChild.textContent === 'PID ' + p.pid &&
      procRowLocator.lastElementChild.textContent === p.name &&
      procRowLocator.dataset.key === tr.dataset.key;
  });
  assert.ok(await verifyLocator());
  await key('ArrowDown');
  assert.ok(await verifyLocator());
  await page.mouse.move(2,2);
  await page.locator('#procSearch').focus();
  assert.ok(await page.locator('#procRowLocator').isHidden());
  assert.deepEqual(await densityWrites(), ['collapsed','standard']);
  assert.deepEqual(errors, []);
  await page.close();
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,
    ignoreDefaultArgs:['--hide-scrollbars'], args:['--disable-gpu']});
  try {
    for (const dpr of [1,1.5]) await verify(browser,dpr);
    console.log('Auto preference, focus transfer, 10 folded widths, dials and horizontal identity passed');
  } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode = 1;});
