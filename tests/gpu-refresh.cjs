// Isolated DOM + real browser pointer events. No host bridge or process actions.
const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROMIUM, args: ['--disable-gpu'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1200, height: 900 } });
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.setContent('<html data-theme="dark"><body><div id="overview"></div><div id="detail" style="height:600px;display:flex"></div></body></html>');
    const ui = file => path.resolve(__dirname, '../ui', file);
    for (const file of ['vendor/lixing-components/tokens.css', 'vendor/lixing-components/components.css',
      'corespec-theme-overrides.css', 'styles.css']) await page.addStyleTag({ path: ui(file) });
    for (const file of ['vendor/lixing-components/motion.js', 'vendor/lixing-components/components.js', 'modules/rule-editor.js', 'modules/gpu.js'])
      await page.addScriptTag({ path: ui(file) });
    await page.evaluate(() => {
      window.selected = [];
      window.ctrl = CoreSpecGpu.createController({
        overviewHost: document.querySelector('#overview'), detailHost: document.querySelector('#detail'),
        onSelectProcess: item => selected.push(item)
      });
      window.sample = (sampledAtMs, first = 90, createTime = '133712345678901234') => ({
        enabled: true, available: true, sampledAtMs,
        devices: ['A', 'B'].map(id => ({
          name: 'GPU ' + id, id, utilizationPct: first, engines: [{ type: id === 'A' ? '3D' : 'Copy', utilPct: first }]
        })),
        processes: [10, 11, 12, 13].map(pid => ({
          deviceId: 'A', pid, name: 'app-' + pid, createTime: pid === 10 ? createTime : String(pid),
          utilPct: pid === 10 ? first : 80 - pid, primaryEngine: '3D', dedicatedMb: 64, sharedMb: 4
        }))
      });
      window.show = (gpu, extra = {}) => ctrl.update(gpu, { mode: 'detail', ...extra });
      show(sample(1000));
      window.observer = new MutationObserver(() => {});
      observer.observe(document.querySelector('tbody'), {childList: true});
    });
    const button = page.locator('.gpu-sched-btn').first();
    await button.hover();
    await page.mouse.down();
    const churn = await page.evaluate(() => {
      for (let i = 2; i <= 11; i++) show(sample(1000 * i, 10 + i));
      return observer.takeRecords().length;
    });
    await page.mouse.up();
    const hit = await page.evaluate(() => selected);
    assert.equal(churn, 0, 'refresh during pointer press must not replace rows');
    assert.equal(hit.length, 1);
    assert.equal(hit[0].createTime, '133712345678901234');
    assert.equal(hit[0].pid, 10);
    await page.keyboard.press('Tab');
    assert.equal(await page.evaluate(() => {
      const before = document.activeElement;
      show(sample(12000, 15));
      return before.matches('.gpu-sched-btn') && before === document.activeElement;
    }), true);
    await page.evaluate(() => {
      const stale = document.querySelector('tr[data-proc-key^="10:"] button');
      show(sample(13000, 88, '0'));
      stale.click();
    });
    assert.equal(await page.locator('tr[data-proc-key="10:0"] button').count(), 0);
    assert.equal(await page.evaluate(() => selected.length), 1);
    await page.evaluate(() => {
      const protectedSample = sample(13500);
      protectedSample.processes[0].name = 'dwm.exe';
      show(protectedSample);
    });
    assert.match(await page.locator('tr[data-proc-key^="10:"] .gpu-proc-readonly').getAttribute('title'), /受保护/);
    await page.evaluate(() => {
      show(sample(14000, 92, '133712345678901235'));
      ctrl.setEngineFilter('3D');
      ctrl.setSelectedDevice('B');
    });
    assert.equal(await page.evaluate(() => ctrl.getEngineFilter()), null);
    assert.equal(await page.locator('.gpu-sched-btn').count(), 0);
    await page.evaluate(() => {
      ctrl.setSelectedDevice('A');
      show(sample(15000), { replay: true });
    });
    assert.equal(await page.locator('.gpu-sched-btn').count(), 0);
    assert.equal(await page.locator('.gpu-engine-row').first().isDisabled(), true);
    assert.equal(await page.locator('.gpu-main-spark').isVisible(), false);
    assert.match(await page.locator('tbody').textContent(), /不记录显卡进程/);
    await page.evaluate(() => show(null, { replay: true }));
    assert.match(await page.locator('#detail .gpu-empty').textContent(), /未记录/);
    await page.evaluate(() => show(sample(16000)));
    assert.equal(await page.locator('.gpu-main-spark').isVisible(), true);
    assert.equal(await page.evaluate(() => {
      const changes = new MutationObserver(() => {});
      changes.observe(document.querySelector('#detail'), { childList: true, attributes: true, subtree: true });
      show(sample(16000));
      show(sample(17000), { active: false });
      const count = changes.takeRecords().length;
      changes.disconnect();
      return count;
    }), 0);
    await page.evaluate(() => { ctrl.reset(); show(sample(18000), { mode: 'overview' }); });
    const top = page.locator('.gpu-ov-proc-row').first();
    await top.hover();
    await page.mouse.down();
    await page.evaluate(() => show(sample(19000, 1), { mode: 'overview' }));
    await page.mouse.up();
    assert.deepEqual(await page.evaluate(() => selected.map(p => p.pid)), [10, 10]);
    await page.evaluate(() => show(sample(20000), { mode: 'overview', replay: true }));
    assert.equal(await page.locator('.gpu-ov-proc-row').count(), 0);
    // Measure rendered geometry, not just path strings: a letterboxed viewBox
    // can put "now" hundreds of pixels before the right-hand time label.
    await page.evaluate(() => {
      ctrl.reset();
      for (let i = 0; i <= 60; i++) {
        const gpu = sample(30000 + i*1000, 50);
        if (i === 8) gpu.devices[0].engines = [];
        if (i === 12) gpu.devices = [];
        if (i === 17) gpu.devices[0].utilizationPct = null;
        if (i >= 20 && i <= 23) continue;
        show(gpu);
      }
      show(sample(90000, 50), { mode: 'overview' });
    });
    for (const width of [960, 1440]) {
      await page.setViewportSize({ width, height: 900 });
      for (const selector of ['.gpu-ov-spark', '.gpu-main-spark', '.gpu-engine-spark']) {
        const plot = await page.locator(selector).first().evaluate(svg => {
          const path = svg.querySelector('path');
          const box = svg.getBoundingClientRect();
          const d = path.getAttribute('d');
          const xs = Array.from(d.matchAll(/[ML]([\d.]+) ([\d.]+)/g), ([, x, y]) =>
            new DOMPoint(Number(x), Number(y)).matrixTransform(path.getScreenCTM()).x - box.left);
          return { width: box.width, left: xs[0], right: xs.at(-1), middle: xs.at(-31),
            segments: d.split('M').length - 1, effect: getComputedStyle(path).vectorEffect };
        });
        assert.ok(plot.width > 0 && Math.abs(plot.left) < 1 && Math.abs(plot.right - plot.width) < 1 &&
          Math.abs(plot.middle - plot.width / 2) < 1, selector + JSON.stringify(plot));
        assert.equal(plot.effect, 'non-scaling-stroke');
        assert.equal(plot.segments, 4, selector + ' must break across missing data');
      }
    }
    await page.evaluate(() => ctrl.destroy());
    assert.equal(await page.locator('.gpu-page,.gpu-ov,.lx-listbox').count(), 0);
    assert.deepEqual(errors, []);
    console.log('GPU refresh: pointer + keyboard, identity, adapter, replay, hidden, reset and destroy passed');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
