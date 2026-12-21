// Permanent rule priority: rank column, drag reorder and keyboard-equivalent move buttons; synthetic bridge only.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1100,height:700}});
    page.setDefaultTimeout(3500);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await require('./ui-fixture.cjs')(page, true);
    const rule = (id, pattern) => ({id, pattern, matchMode:'name', enabled:true, cpuPriority:'below_normal'});
    const state = ids => ({config:{masterEnabled:false, proBalance:{}, smartTrim:{}, performanceMode:{},
      rules: ids.map(id => rule(id, id + '.exe'))}, summary:{}});
    await page.evaluate(([data, after, after2]) => {
      fixture['governance.getState'] = {data};
      fixture['governance.reorderRules'] = {data: after};
      pushFrame(data, 'governance.changed');
      window.__after2 = after2;
    }, [state(['a','b','c']), state(['c','a','b']), state(['a','c','b'])]);
    await page.click('[data-view=governance]');
    await page.click('[data-gov-tab=rules]');
    const body = page.locator('#govRulesBody');
    const names = () => body.locator('tr').evaluateAll(rows => rows.map(r => r.querySelector('td.gov-rank')?.nextElementSibling?.textContent));
    const ranks = () => body.locator('td.gov-rank').allTextContents().then(t => t.map(x => x.replace('⠿', '').trim()));
    const lastReorder = () => page.evaluate(() => sent.filter(e => e.cmd === 'governance.reorderRules').at(-1)?.payload);

    assert.deepEqual(await names(), ['a.exe','b.exe','c.exe']);
    assert.deepEqual(await ranks(), ['1','2','3']);
    assert.equal(await body.locator('tr[data-reorderable=true]').count(), 3, 'rows reorderable with default order and no filter');

    // Pointer-based direct manipulation: verify custom theme SVG grabbing cursor stays active while dragging!
    const srcBox = await body.locator('tr').nth(2).boundingBox();
    const dstBox = await body.locator('tr').nth(0).boundingBox();
    await page.mouse.move(srcBox.x + 20, srcBox.y + srcBox.height / 2);
    await page.mouse.down();
    await page.mouse.move(dstBox.x + 20, dstBox.y + 2, { steps: 6 });
    const dragCursor = await page.evaluate(() => ({
      active: document.body.classList.contains('is-reordering-gov-rules'),
      cursor: getComputedStyle(document.body).cursor
    }));
    assert.equal(dragCursor.active, true, 'body must enter reordering state during drag');
    assert.match(dragCursor.cursor, /data:image\/svg\+xml|grabbing/, `expected custom SVG grabbing cursor during drag, got ${dragCursor.cursor}`);
    await page.mouse.up();
    await page.waitForFunction(() => sent.some(e => e.cmd === 'governance.reorderRules'));
    assert.deepEqual(await lastReorder(), {ids:['c','a','b']});
    await page.waitForFunction(() => document.querySelector('#govRulesBody td.gov-rank')?.nextElementSibling?.textContent === 'c.exe');
    assert.deepEqual(await names(), ['c.exe','a.exe','b.exe']);

    // regression: rows must stay reorderable after a write ack re-rendered the table
    assert.equal(await body.locator('tr[data-reorderable=true]').count(), 3, 'reorderable again after reorder');
    assert.match(await body.locator('td.gov-rank').first().textContent(), /⠿/);

    // move buttons: first row has no "up", last row no "down"
    assert.equal(await body.locator('tr').nth(0).locator('[data-move="-1"]').isDisabled(), true);
    assert.equal(await body.locator('tr').nth(2).locator('[data-move="1"]').isDisabled(), true);
    await page.evaluate(() => { fixture['governance.reorderRules'] = {data: window.__after2}; });
    await body.locator('tr').nth(1).locator('[data-move="1"]').click();
    await page.waitForFunction(() => sent.filter(e => e.cmd === 'governance.reorderRules').length === 2);
    assert.deepEqual(await lastReorder(), {ids:['c','b','a']});

    // filtering disables dragging; the number still reflects real priority
    await page.fill('#govRuleSearch', 'b.exe');
    assert.equal(await body.locator('tr[data-reorderable=true]').count(), 0);
    assert.deepEqual(await ranks(), ['3']);
    assert.deepEqual(errors, []);
    console.log('Rule priority: rank column, drag reorder, move buttons and filter lock passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
