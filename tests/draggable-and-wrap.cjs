// Draggable temporary popovers & tool dialogs (column config, suspended list, review/shortcut dialogs)
// plus semantic metric wrapping (no mid-token splits like "物理\n71%").
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
    page.setDefaultTimeout(6000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));

    await loadUI(page, false, true, false);
    const railToggle = page.locator('#btnToggleRail');
    if (await page.evaluate(() => document.querySelector('.app-shell')?.classList.contains('rail-collapsed'))) {
      await railToggle.click();
      await page.waitForFunction(() => !document.querySelector('.app-shell')?.classList.contains('rail-collapsed'));
    }
    await page.evaluate(() => {
      pushFrame({ ...sample, healthLevel: 'healthy', healthReason: '运行平稳（CPU 59% · 物理 71%）' });
    });

    // 1. Rail footer semantic wrapping: no duplicate "运行平稳", each metric chunk stays single-line.
    const railCheck = await page.evaluate(() => {
      const desc = document.getElementById('railHealthDesc');
      const chunks = [...desc.querySelectorAll('.metric-chunk')];
      return {
        text: desc.textContent,
        title: desc.title,
        chunks: chunks.map(c => ({
          text: c.textContent,
          lines: c.getClientRects().length
        }))
      };
    });
    assert.doesNotMatch(railCheck.text, /运行平稳/, 'railHealthDesc should not repeat title label');
    assert.equal(railCheck.title, '运行平稳（CPU 59% · 物理 71%）');
    assert.deepEqual(railCheck.chunks.map(c => c.text), ['CPU 59%', '物理 71%']);
    for (const c of railCheck.chunks) {
      assert.equal(c.lines, 1, `metric chunk "${c.text}" must not split across lines`);
    }

    // 2. Column config popover: draggable via header, stays open when scrolling table, clamps on resize, resets on dblclick.
    await page.locator('#btnColumnConfig').click();
    const popup = page.locator('.portal-popover[aria-label="列配置"]');
    await popup.waitFor();
    const handle = popup.locator('.portal-drag-handle');
    await handle.waitFor();
    const before = await popup.boundingBox();
    const hb = await handle.boundingBox();

    await page.mouse.move(hb.x + hb.width / 2, hb.y + hb.height / 2);
    await page.mouse.down();
    await page.mouse.move(hb.x + hb.width / 2 - 220, hb.y + hb.height / 2 - 120, { steps: 6 });
    await page.mouse.up();

    const moved = await popup.boundingBox();
    assert.ok(before.x - moved.x > 150, `expected popover moved left: before=${before.x}, moved=${moved.x}`);
    assert.ok(before.y - moved.y > 80, `expected popover moved up: before=${before.y}, moved=${moved.y}`);
    assert.equal(await popup.getAttribute('data-portal-dragged'), 'true');

    // Scrolling the process table must NOT close the draggable column config popover.
    await page.evaluate(() => {
      const scroll = document.getElementById('procTableScroll');
      if (scroll) { scroll.scrollTop = 120; scroll.dispatchEvent(new Event('scroll')); }
    });
    assert.equal(await popup.count(), 1, 'draggable column config must survive table scroll');

    // Resizing the viewport keeps it open and clamps it inside viewport.
    await page.setViewportSize({ width: 900, height: 600 });
    await page.waitForTimeout(80);
    assert.equal(await popup.count(), 1, 'draggable column config must survive window resize');
    const clamped = await popup.boundingBox();
    assert.ok(clamped.x >= 0 && clamped.x + clamped.width <= 901, 'clamped horizontally');
    assert.ok(clamped.y >= 0 && clamped.y + clamped.height <= 601, 'clamped vertically');

    // Double-click title bar resets position.
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.waitForTimeout(60);
    const hb2 = await handle.boundingBox();
    await page.mouse.dblclick(hb2.x + hb2.width / 2, hb2.y + hb2.height / 2);
    assert.equal(await popup.getAttribute('data-portal-dragged'), null);
    await page.keyboard.press('Escape');
    assert.equal(await popup.count(), 0);

    // 3. Tool dialog (#shortcutDialog) is draggable via header and resets on reopen.
    await page.keyboard.press('?');
    const dlg = page.locator('#shortcutDialog');
    await dlg.waitFor({ state: 'visible' });
    await page.waitForTimeout(260);
    const dBefore = await dlg.boundingBox();
    const dHead = await dlg.locator('header').boundingBox();
    await page.mouse.move(dHead.x + 60, dHead.y + dHead.height / 2);
    await page.mouse.down();
    await page.mouse.move(dHead.x + 180, dHead.y + dHead.height / 2 + 60, { steps: 5 });
    await page.mouse.up();
    const dMoved = await dlg.boundingBox();
    assert.ok(dMoved.x - dBefore.x > 80 && dMoved.y - dBefore.y > 30, 'shortcutDialog should move on header drag');
    await page.keyboard.press('Escape');
    await dlg.waitFor({ state: 'hidden' });
    await page.keyboard.press('?');
    await dlg.waitFor({ state: 'visible' });
    await page.waitForTimeout(260);
    const dReopen = await dlg.boundingBox();
    assert.equal(await dlg.getAttribute('data-portal-dragged'), null);
    assert.ok(Math.abs(dReopen.x - dBefore.x) < 6 && Math.abs(dReopen.y - dBefore.y) < 6,
      `shortcutDialog resets to centered position on reopen (before=${dBefore.x},${dBefore.y} reopen=${dReopen.x},${dReopen.y})`);
    await page.keyboard.press('Escape');

    assert.deepEqual(errors, []);
    console.log('Draggable popovers/dialogs and semantic metric wrapping passed.');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
