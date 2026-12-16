// Production UI and isolated bridge, with Chromium's real scrollbars.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

async function verify(browser, width, height, deviceScaleFactor) {
  const page = await browser.newPage({ viewport: { width, height }, deviceScaleFactor });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await loadUI(page, false, true, false);
  const key = k => page.keyboard.press(k);
  const open = page.locator('#btnColumnConfig');
  const popup = page.locator('.portal-popover[aria-label="列配置"]');
  const search = popup.locator('.col-config-search');
  const rows = popup.locator('.portal-check-row');
  const pid = popup.getByRole('checkbox', { name: 'PID', exact: true });
  const headers = page.locator('#procHeadRow th[data-col-id]');
  const ids = () => headers.evaluateAll(nodes => nodes.map(th => th.dataset.colId));
  const active = selector => page.evaluate(s => document.activeElement.matches(s), selector);
  const current = () => page.evaluate(() => {
    const el = document.activeElement;
    const row = el.closest('.portal-check-row');
    const box = row.parentElement.getBoundingClientRect();
    const r = row.getBoundingClientRect();
    const t = el.getBoundingClientRect();
    const hit = document.elementFromPoint(t.x + t.width / 2, t.y + t.height / 2);
    if (r.top < box.top - 1 || r.bottom > box.bottom + 1 || !el.contains(hit)) {
      throw new Error('Column focus is clipped or covered: ' + row.dataset.colId);
    }
    return row.dataset.colId;
  });

  await open.click();
  await search.waitFor();
  assert.ok(await active('.col-config-search'));
  assert.ok(await popup.evaluate(el => el.clientHeight === el.scrollHeight && el.clientWidth === el.scrollWidth));
  assert.ok(await rows.first().evaluate(row => row.parentElement.scrollHeight > row.parentElement.clientHeight));
  const original = await ids();
  assert.equal(original[1], 'pid');
  for (let i = 0; i < 3; i++) await key('Tab');
  for (const [k, index] of [['Enter', 2], ['Space', 3]]) {
    assert.ok(await active('[data-col-action="down"]'));
    await key(k);
    assert.equal(await current(), 'pid');
    assert.equal((await ids())[index], 'pid');
    assert.equal(await pid.getAttribute('aria-checked'), 'true');
  }
  await page.waitForFunction(() => sent.some(m => m.payload?.tablePrefs?.process?.columns
    ?.some(c => c.id === 'pid' && c.order === 3 && c.visible)));
  await popup.getByRole('button', {name:'上移 PID'}).click();
  assert.equal((await ids())[2], 'pid');
  await key('Space');
  await key('Enter'); // At the upper limit, do not reverse or hide the column.
  assert.deepEqual(await ids(), original);
  await pid.click();
  assert.ok(!(await ids()).includes('pid'));
  await key('Enter');
  assert.deepEqual(await ids(), original);

  const last = await rows.last().getAttribute('data-col-id');
  await key('End');
  assert.equal(await current(), last);
  await key('Space');
  assert.ok((await ids()).includes(last));
  assert.equal(await current(), last);
  await key('PageUp');
  assert.notEqual(await current(), last);
  await key('PageDown');
  assert.equal(await current(), last);
  await key('Home');
  assert.equal(await current(), original[0]);
  await key('Space');
  await key('ArrowDown');
  assert.equal(await current(), 'pid');
  await pid.hover();
  await page.mouse.wheel(0, 900);
  await page.waitForFunction(() => document.querySelector('.portal-check-row').parentElement.scrollTop > 200);
  await key('Space');
  assert.equal(await current(), 'pid');
  assert.equal(await pid.getAttribute('aria-checked'), 'true');
  await key('Tab');
  for (let i = 0; i < 13; i++) {
    await key('Enter');
    assert.equal(await current(), 'pid');
  }
  await search.fill('no-such-column');
  assert.ok(await popup.getByRole('status').isVisible());
  await search.fill('PID');
  await key('ArrowDown');
  assert.equal(await current(), 'pid');
  await key('Control+f');
  assert.ok(await active('#procSearch'));
  assert.equal(await popup.count(), 0);
  await open.click();
  await popup.getByText('恢复默认').click();
  assert.deepEqual(await ids(), original);
  await key('Escape');
  assert.ok(await active('#btnColumnConfig'));
  await open.click();
  await popup.getByText('恢复默认').focus();
  await key('Tab');
  assert.equal(await popup.count(), 0);
  assert.ok(!await active('body'));

  // Headers are replaced by reordering; Esc must focus the new header.
  await headers.nth(1).focus();
  await key('Shift+F10');
  await page.getByText('打开列配置面板...', {exact:true}).click();
  await key('ArrowDown');
  await key('ArrowDown');
  await key('Tab');
  await key('Enter');
  assert.equal((await ids())[2], 'pid');
  await key('Escape');
  assert.ok(await active('#procHeadRow th[data-col-id="pid"]'));

  await key('4');
  await page.locator('#btnStartupColConfig').click();
  assert.ok(await active('.portal-check-row [role="checkbox"]'));
  await key('End');
  assert.equal(await current(), await rows.last().getAttribute('data-col-id'));
  await key('Escape');
  assert.ok(await active('#btnStartupColConfig'));
  assert.deepEqual(errors, []);
  await page.close();
}

(async () => {
  const browser = await chromium.launch({ignoreDefaultArgs: ['--hide-scrollbars']});
  try {
    await verify(browser, 647, 453, 1.25);
    await verify(browser, 960, 640, 1);
    console.log('Column controls, scrolling, persisted order and focus passed.');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
