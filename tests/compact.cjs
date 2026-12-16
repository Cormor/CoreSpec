// Standalone Playwright check of the actual UI, with a synthetic WebView bridge.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const path = require('node:path');

async function check(browser) {
  const page = await browser.newPage({viewport: {width: 1440, height: 900}, deviceScaleFactor: 1.25});
  const errors = [];
  page.on('pageerror', error => errors.push(error.stack));
  await require('./ui-fixture.cjs')(page);
  const toggle = page.locator('#btnToggleRail');
  for (const [width, height] of [[744,520], [768,860], [960,640], [1440,900]]) {
    await page.setViewportSize({width,height});
    await page.waitForTimeout(120);
    const top = await page.evaluate(() => window.__coreSpecTest.verifyTopbarNoOverflow());
    assert.ok(top.ok, JSON.stringify(top));
    if (width < 960) {
      assert.equal(await toggle.getAttribute('aria-expanded'), 'false');
      const bounds = await page.locator('#mainArea').boundingBox();
      await toggle.click();
      assert.equal(await toggle.getAttribute('aria-expanded'), 'true');
      assert.deepEqual(await page.locator('#mainArea').boundingBox(), bounds);
      await page.keyboard.press('Escape');
      assert.equal(await toggle.getAttribute('aria-expanded'), 'false');
      await toggle.click();
      await page.locator('#procSearch').click();
      assert.equal(await toggle.getAttribute('aria-expanded'), 'false');
      await toggle.click();
    }
    for (const view of ['network','hardware','governance','settings','startup','about','overview']) {
      await page.locator('[data-view="'+view+'"]').click();
      if (width < 960) assert.equal(await toggle.getAttribute('aria-expanded'), 'false');
      assert.ok(await page.evaluate(() => mainArea.scrollWidth <= mainArea.clientWidth + 1), view);
      if (process.env.COMPACT_SHOTS && width === 744) {
        await page.waitForTimeout(175);
        await page.screenshot({path: path.join(process.env.COMPACT_SHOTS, view + '.png')});
      }
      if (view === 'network') {
        const metrics = await page.evaluate(() => [netAdaptersGrid.childElementCount, netAdaptersGrid.scrollHeight > netAdaptersGrid.clientHeight, netConnTableScroll.clientHeight]);
        assert.ok(metrics[0] === 12 && metrics[1] && metrics[2] > 82, JSON.stringify(metrics));
      }
    }
    if (width === 1440) assert.equal(await toggle.getAttribute('aria-expanded'), 'true');
    assert.ok(await page.evaluate(() => {
      const grid = document.querySelector('.overview-top-grid');
      return grid.scrollWidth <= grid.clientWidth && procTableScroll.clientHeight > 96;
    }));
    if (width === 744) {
      const first = page.locator('#procTable th[data-col-id]').first();
      await first.focus();
      for (let n = 0; n < 22; ++n) await first.press('Shift+ArrowRight');
      const offset = await page.evaluate(() => {
        procTableScroll.scrollLeft = 200;
        return procTableScroll.scrollLeft;
      });
      assert.ok(offset > 0, 'a widened table should scroll locally');
    }
    if (width === 1440) {
      assert.equal(await page.evaluate(() => procTableScroll.scrollLeft), 0);
      assert.equal(await page.evaluate(() => procTableScroll.dataset.xOverflow), 'false');
    }
    assert.ok(await page.evaluate(() => window.__coreSpecTest.openFirstDrawer()));
    await page.waitForSelector('#inspectorDrawer.open');
    assert.ok(await page.evaluate(() => inspectorDrawer.getBoundingClientRect().bottom <= innerHeight));
    if (process.env.COMPACT_SHOTS && width === 744) {
      await page.screenshot({path: path.join(process.env.COMPACT_SHOTS, 'drawer.png')});
    }
    await page.keyboard.press('Escape');
    console.log(width, height, 'OK');
  }
  assert.deepEqual(errors, []);
}
(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try { await check(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
