// Run with Node + Playwright Chromium: node tests/table-engine.cjs
const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require('playwright');
const ui = file => path.resolve(__dirname, '../ui', file);

async function verify(browser) {
  const page = await browser.newPage({ viewport: { width: 960, height: 640 }, deviceScaleFactor: 1.5 });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  await page.setContent(`<html data-theme="dark" data-palette="telemetry"><body>
    <div class="table-scroll" style="width:720px;height:300px;overflow:auto">
      <table class="proc-table lx-table"><colgroup></colgroup><thead><tr></tr></thead><tbody></tbody></table>
    </div><button id="after">After</button></body></html>`);
  for (const file of ['vendor/lixing-components/tokens.css', 'vendor/lixing-components/components.css',
    'corespec-theme-overrides.css', 'styles.css']) await page.addStyleTag({path: ui(file)});
  await page.addScriptTag({ path: ui('table-engine.js') });
  await page.evaluate(() => {
    const tbody = document.querySelector('tbody');
    const columns = Array.from({length: 28}, (_, i) => ({ id: 'c' + i, label: 'Metric ' + i, sortable: i !== 3 }));
    for (let r = 0; r < 120; r++) {
      const row = tbody.insertRow();
      for (let i = 0; i < columns.length; i++) row.insertCell().textContent = 'process-' + r + '-' + i;
      row.insertCell().className = 'col-filler';
    }
    window.stats = { layouts: 0, sort: 0, flush: 0 };
    const observer = new MutationObserver(() => {});
    observer.observe(document.querySelector('thead tr'), {childList:true});
    window.ctrl = new DataTableController({
      initialPref: {sortBy:'c0', sortDesc:false},
      columns, tableEl: document.querySelector('table'), scrollEl: document.querySelector('.table-scroll'),
      onBeforeSort: id => id !== 'c2', onSortChange: () => stats.sort++, onBeforeAutoFit: () => stats.flush++
    });
    if (observer.takeRecords().length !== 1) throw new Error('Restoring preferences must render once');
    observer.disconnect();
    const apply = ctrl.applyColWidths.bind(ctrl);
    ctrl.applyColWidths = () => { stats.layouts++; apply(); };
  });
  assert.deepEqual(await page.evaluate(() => {
    const before = JSON.stringify(ctrl.getPref());
    stats.layouts = 0;
    ctrl.reserveAutoWidth('c1', 130);
    ctrl.reserveAutoWidth('c1', 90);
    const auto = [ctrl._lastRenderedWidths.get('c1'), stats.layouts, JSON.stringify(ctrl.getPref()) === before];
    ctrl.setColumnWidth('c1', 66, {skipPersist:true});
    ctrl.reserveAutoWidth('c1', 150);
    return [...auto, ctrl._lastRenderedWidths.get('c1'), ctrl.getColumn('c1').widthPx];
  }), [130,1,true,66,66], 'a growing hint must not shrink on refresh, change preferences or override a resize');
  const bench = await page.evaluate(() => {
    const times = [];
    for (let i = 0; i < 7; i++) {
      for (const cell of document.querySelector('tbody').rows[0].cells) cell.textContent = i % 2 ? 'x'.repeat(26) : 'x';
      stats.layouts = stats.flush = 0;
      const start = performance.now();
      ctrl.autoFitAllColumns();
      ctrl.tableEl.getBoundingClientRect();
      times.push(performance.now() - start);
    }
    return { ...stats, medianMs: times.sort((a,b) => a-b)[3] };
  });
  console.log('28 columns × 120 rows, first 60 measured:', bench);
  assert.equal(bench.layouts, 1);
  assert.equal(bench.flush, 1);

  const focusId = () => page.evaluate(() => document.activeElement.dataset.colId);
  const key = k => page.keyboard.press(k);
  const width = () => page.evaluate(() => ctrl.getColumn('c1').widthPx);
  await page.locator('th[data-col-id="c0"]').focus();
  await key('ArrowRight');
  assert.equal(await focusId(), 'c1');
  assert.ok(await page.evaluate(() => getComputedStyle(document.activeElement).outlineStyle !== 'none'));
  await key('Enter');
  assert.equal(await page.locator('th[data-col-id="c1"]').getAttribute('aria-sort'), 'descending');
  await key('Space');
  assert.equal(await page.locator('th[data-col-id="c1"]').getAttribute('aria-sort'), 'ascending');
  const before = await width();
  await key('Shift+ArrowRight');
  assert.equal(await width(), before + 8);
  await key('ArrowRight');
  await key('Enter'); // rejected by permission gate
  await key('ArrowRight');
  await key('Space'); // non-sortable
  assert.equal(await page.evaluate(() => stats.sort), 2);
  await key('End');
  assert.equal(await focusId(), 'c27');
  assert.ok(await page.evaluate(() => document.activeElement.getBoundingClientRect().right <= ctrl.scrollEl.getBoundingClientRect().right + 1));
  await key('Home');
  await key('ArrowRight');
  await page.evaluate(() => ctrl.renderHeader());
  assert.equal(await focusId(), 'c1');
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
  await key('Shift+F10');
  assert.deepEqual(await page.evaluate(() => {
    const first = document.activeElement;
    return [first.getAttribute('role'), first.getAttribute('aria-checked'),
      first.nextElementSibling.getAttribute('role'), first.nextElementSibling.getAttribute('aria-checked'),
      first.parentElement.querySelector('[role="menuitem"]')?.textContent];
  }), ['menuitemradio', 'true', 'menuitemradio', 'false', '自动适应此列宽']);
  await key('Escape');
  assert.equal(await focusId(), 'c1');
  await key('Tab');
  assert.equal(await page.evaluate(() => document.activeElement.id), 'after');
  await page.evaluate(() => {
    const trigger = document.getElementById('after');
    CoreSpecPortal.openMenu({anchorEl:trigger, items:[{label:'Cancel'},{label:'Confirm'}]});
    trigger.style.opacity = '0';
  });
  await key('Escape');
  assert.notEqual(await page.evaluate(() => document.activeElement.id),'after');
  await page.evaluate(() => { document.getElementById('after').style.opacity = ''; });

  const result = await page.evaluate(async () => {
    ctrl.scrollEl.scrollLeft = 0;
    const grip = document.querySelector('[data-resizer-for="c1"]');
    const send = (type, x, pointerId = 12) =>
      grip.dispatchEvent(new PointerEvent(type, {clientX:x, pointerId, bubbles:true, button:0}));
    const initial = ctrl.getColumn('c1').widthPx;
    stats.layouts = 0;
    send('pointerdown', 100);
    for (let i = 1; i <= 50; i++) send('pointermove', 100 + i);
    send('pointerup', 600, 18);
    const during = stats.layouts;
    send('pointerup', 155);
    const end = ctrl.getColumn('c1').widthPx;
    await new Promise(resolve => requestAnimationFrame(() => resolve()));
    const layouts = stats.layouts;
    send('pointerdown', 155);
    send('pointermove', 175);
    send('lostpointercapture', 0);
    send('pointermove', 500);
    send('pointerup', 500);
    grip.parentElement.click();
    return { during, layouts, delta:end-initial, lost:ctrl.getColumn('c1').widthPx-end,
      cleaned: !grip.classList.contains('resizing'), sort:stats.sort };
  });
  assert.deepEqual(result, {during:0, layouts:1, delta:55, lost:20, cleaned:true, sort:2});
  // Actual browser pointer capture and hit-testing, not just dispatched events.
  const box = await page.locator('[data-resizer-for="c1"]').boundingBox();
  const x = box.x + 2, y = box.y + box.height / 2;
  const original = await width();
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + 40, y + 50, {steps: 4});
  await page.mouse.up();
  assert.equal(await width(), original + 40);
  const header = id => page.locator('th[data-col-id="' + id + '"]').boundingBox();
  const source = await header('c1');
  const dest = await header('c2');
  await page.mouse.move(source.x + 10, y);
  await page.mouse.down();
  await page.mouse.move(dest.x + dest.width - 10, y, {steps: 4});
  await page.mouse.up();
  assert.deepEqual(await page.evaluate(() => ctrl.orderedIds.slice(0, 3)), ['c0', 'c2', 'c1']);
  assert.equal(await page.evaluate(() => stats.sort), 2);
  assert.deepEqual(errors, []);
  console.log('table interactions passed');
}

(async () => {
  const browser = await chromium.launch();
  try { await verify(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
