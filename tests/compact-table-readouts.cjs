// Reproduce narrow mixed-text cells using the preview's data and the shipping UI.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const { studio } = require('../scripts/capture-previews.cjs');
const loadUI = require('./ui-fixture.cjs');

async function verify(browser, deviceScaleFactor) {
  const page = await browser.newPage({viewport: { width: 960, height: 640 }, deviceScaleFactor});
  const demo = studio(deviceScaleFactor === 1 ? 'light' : 'dark');
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  page.setDefaultTimeout(3500);
  const resize = async (width, height) => {
    await page.setViewportSize({width, height});
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
  };
  const tooltip = async el => {
    assert.ok(await el.evaluate(t => t.scrollWidth > t.clientWidth));
    await el.hover();
    await page.waitForFunction(text => portalTooltip.offsetWidth && portalTooltip.textContent === text, await el.textContent());
  };
  const heat = async selector => {
    // Real second sample, after the sustained-load threshold.
    await page.waitForTimeout(650);
    await page.evaluate(() => pushFrame(sample));
    const glyphs = page.locator(selector + ' .heat-glyph:not([hidden])');
    await glyphs.first().waitFor();
    assert.ok(await glyphs.evaluateAll(els => els.every(el => {
      const r = el.getBoundingClientRect();
      const cell = el.closest('td');
      const bar = cell.querySelector('.lx-meter-track').getBoundingClientRect();
      return getComputedStyle(el).position === 'absolute' && r.left >= bar.right &&
        r.bottom <= cell.getBoundingClientRect().bottom && r.top <= bar.bottom && r.bottom >= bar.top;
    })));
  };
  const {network,processes} = demo.sample;
  const longName = 'StudioWorkerWithAnExtremelyLongExecutableName.exe';
  processes[5].name = longName;
  processes[6].servicesSummary = 'Vector Editing Helper Service';
  processes[2].portsSummary = ':443, :8443, :12345, :54321, :65432 +2';
  network.connections = ['LOOPBACK','WAN','LAN','LISTEN'].map((domain, i) => ({
    processName:processes[0].name, pid:processes[0].pid, createTime:processes[0].createTime, domain,
    protocol:'TCP', state:['CLOSE_WAIT','ESTAB','ESTAB','LISTEN'][i],
    localAddress:'127.0.0.1', localPort:5500+i, remoteAddress:'127.0.0.1', remotePort:443,
    downBytesSec:999900000, upBytesSec:1500000000
  }));
  await loadUI(page, false, true, false, demo);
  await heat('#procTableBody');
  assert.ok(await page.locator('#procTableBody .heat-glyph').filter({hasText:'▲'}).count());
  const ports = page.locator('#procTableBody [data-proc-tip-col=netConns]');
  const name = page.locator('#procTableBody .proc-name-main').filter({hasText:'FrameEncoder.exe'});
  await tooltip(page.locator('#procTableBody .proc-name-main').filter({hasText:longName}));
  await tooltip(ports.filter({hasText:':8443'}));
  for (const width of [960, 680, 647]) {
    await resize(width, width === 647 ? 520 : 640);
    assert.ok(await name.evaluate(el => {
      const cell = el.parentElement;
      const line = cell.querySelector('.tag');
      return el.clientWidth >= el.scrollWidth && line.offsetWidth > 0 &&
        line.getBoundingClientRect().top >= el.getBoundingClientRect().bottom - .5 &&
        line.innerText.includes('高提交') && cell.offsetHeight <= el.closest('tr').offsetHeight;
    }), 'process name must not compete with commit ratio at ' + width);
    assert.ok(await page.evaluate(() => {
      const rows = [...procTableBody.querySelectorAll('tr[data-key]')];
      const service = procTableBody.querySelector('.proc-svc-inline:not([hidden])');
      return procFooterSummary.scrollWidth <= procFooterSummary.clientWidth &&
        new Set(rows.map(row => row.offsetHeight)).size === 1 && service.offsetWidth > 0 &&
        service.getBoundingClientRect().top >= service.previousElementSibling.getBoundingClientRect().bottom - .5;
    }), 'stable row height and readable summary at ' + width);
  }
  await name.locator('xpath=ancestor::tr').focus();
  for (const width of [1440, 1060, 960, 744, 647]) {
    await resize(width, width > 744 ? 640 : 520);
    for (const text of ['14 · 公网 :443', '2 · 环回 :6144']) {
      const cell = ports.filter({hasText:text});
      assert.ok(await cell.evaluate(t => t.scrollWidth <= t.clientWidth + 1), text);
    }
    assert.ok(await name.evaluate(t => {
      const row = t.closest('tr');
      const badge = row.querySelector('.tag-val');
      return document.activeElement === row && badge.offsetWidth && !procRowLocator.hidden &&
        procRowLocator.textContent.includes(t.textContent);
    }));
  }
  await resize(744, 520);
  await page.keyboard.press('3');
  await page.waitForSelector('#netConnTableBody tr[tabindex]');
  await heat('#netConnTableBody');
  const domain = page.locator('#netConnTableBody td.conn-domain');
  await tooltip(page.locator('#netConnTableBody td').filter({hasText:'CLOSE_WAIT'}));
  await tooltip(page.locator('#netConnTableBody [data-conn-tip]').filter({hasText:'RenderStudio.exe'}).first());
  await page.locator('#netConnTableBody tr[tabindex]').first().focus();
  for (const width of [1440, 960, 744, 647]) {
    await resize(width, 520);
    assert.equal(await domain.count(), 4);
    assert.ok(await domain.evaluateAll(nodes => nodes.every(td => {
      const tag = td.querySelector('.tag').getBoundingClientRect();
      return tag.right <= td.getBoundingClientRect().right && td.scrollWidth <= td.clientWidth;
    })));
    assert.equal(await domain.first().locator('svg').isVisible(), width === 1440);
    assert.ok(await page.locator('#netConnTableBody .conn-rate [data-conn-tip]').evaluateAll(nodes =>
      nodes.length === 8 && nodes.every(t => t.scrollWidth <= t.clientWidth + 1 && t.textContent.endsWith('B/s'))));
    assert.ok(await page.evaluate(() => {
      const r = document.activeElement.getBoundingClientRect();
      const box = netConnTableScroll.getBoundingClientRect();
      return document.activeElement.matches('#netConnTableBody tr') &&
        r.top >= netConnHeadRow.getBoundingClientRect().bottom - 1 && r.bottom <= box.bottom;
    }));
  }
  // A manually sized domain column stays at 64px even on a wide display.
  const head = page.locator('#netConnHeadRow th[data-col-id=domain]');
  await head.focus();
  await page.keyboard.press('Shift+ArrowRight');
  await page.keyboard.press('Shift+ArrowLeft');
  await resize(1440, 900);
  assert.equal(await head.evaluate(el => el.offsetWidth), 64);
  assert.ok(!(await domain.first().locator('svg').isVisible()));
  assert.deepEqual(errors, []);
  console.log('Compact table labels, units, focus, tooltips and markers passed at DPR', deviceScaleFactor);
  await page.close();
}

(async () => {
  const browser = await chromium.launch({ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    for (const dpr of [1, 1.25]) await verify(browser, dpr);
  } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode = 1;});
