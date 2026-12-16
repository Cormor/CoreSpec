// Exercise the real dashboard with a private WebView transport, no process controls.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const path = require('node:path');

(async () => {
  const browser = await chromium.launch({ args: ['--disable-gpu'] });
  const errors = [];
  try {
    for (const supported of [true, false]) {
      const page = await browser.newPage({ viewport: { width: 647, height: 453 } });
      page.setDefaultTimeout(3000);
      page.on('pageerror', error => errors.push(error.stack));
      await require('./ui-fixture.cjs')(page, true, supported);
      const press = key => page.keyboard.press(key);
      const badge = page.locator('#btnCoreFilterBadge');
      const latestQuery = () => page.evaluate(() => sent.filter(r => r.cmd === 'view.state').at(-1)?.payload);
      await page.focus('#canvasCore3D');
      await press('End');
      assert.match(await page.getAttribute('#canvasCore3D', 'aria-valuetext'), /CPU 3/);
      assert.equal((await page.getAttribute('#canvasCore3D', 'aria-label')).includes('回车'), supported);
      await page.evaluate(() => {
        sample.cpu.cores[3].totalPct = 96;
        pushFrame(structuredClone(sample));
      });
      await page.waitForFunction(() => canvasCore3D.getAttribute('aria-valuetext').includes('96.0%'));
      assert.match(await page.textContent('.core-cursor-hint'), /96.0%/);
      assert.equal(await badge.isVisible(), false);
      await press('ArrowLeft');
      await press('Enter');
      assert.equal(await badge.isVisible(), supported);
      if (supported) {
        assert.equal((await latestQuery()).coreFilterIndex, 2);
        assert.match(await badge.textContent(), /CPU 2 候选/);
        assert.match(await badge.getAttribute('title'), /不能证明/);
        await press('Space');
        assert.equal(await badge.isVisible(), false);
        assert.equal(await page.evaluate(() => sent.some(m => m.cmd === 'telemetry.pause')), false);
      }
      await page.locator('#coreClusterSeg [data-cluster=E]').click();
      assert.equal((await latestQuery()).clusterFilter, supported ? 'E' : null);
      assert.equal(await badge.isVisible(), supported);
      if (!supported) {
        assert.equal(await page.evaluate(() => sent.some(m => m.payload?.coreFilterIndex != null)), false);
        await page.close();
        continue;
      }
      await page.locator('#btnMoreFilters').click();
      await page.locator('.portal-menu').getByText('图形/AI', {exact:true}).click();
      assert.equal((await latestQuery()).category, 'gpu');
      for (const width of [647, 744, 799, 800, 960, 1121, 1141, 1261, 1361, 1440]) {
        await page.setViewportSize({ width, height: width < 960 ? 453 : 805 });
        await page.waitForTimeout(65);
        const layout = await page.evaluate(() => {
          const bar = document.querySelector('.deck-toolbar');
          return { top: __coreSpecTest.verifyTopbarNoOverflow().ok, deck: bar.scrollWidth <= bar.clientWidth + 1,
            current: (btnMoreFilters.getAttribute('aria-pressed') === 'true' && btnMoreFilters.offsetWidth > 0)
              || document.querySelector('[data-cat=gpu][aria-pressed=true]').offsetWidth > 0 };
        });
        assert.deepEqual(layout, {top:true, deck:true, current:true}, String(width));
      }
      await badge.click();
      assert.equal((await latestQuery()).clusterFilter, null);
      await page.evaluate(() => {
        window.installLeaders = (name, delay) => {
          const data = sample.timeline.map((tick, i) => ({
            timestampMs: tick.timestampMs,
            cpu: {name, pid: 500 + i, value: tick.cpuTimePct / 2},
            mem: {name:'Renderer.exe', pid:91, value: 1600.5},
            commit: {name:'Worker.exe', pid:11, value:3000.1},
            disk: {name:'Reader.exe', pid:96, value:5.5},
            net: i === 0 ? null : {name:'Sync.exe', pid:14, value:1000000}
          }));
          fixture['history.leaders'] = {data, delay};
        };
        installLeaders('OUTDATED.exe', 600);
      });
      await page.locator('#btnReview').click();
      await press('Escape');
      await page.evaluate(() => installLeaders('CoreSpec<1>.exe', 20));
      const dialog = page.locator('#reviewDialog');
      const leaders = dialog.locator('.review-track .review-leader');
      await page.focus('#canvasDiskScope');
      await press('Enter');
      await dialog.waitFor();
      await page.waitForFunction(() => document.querySelector('.review-track .review-leader small')?.textContent.includes('PID '));
      assert.equal(await page.textContent('#reviewClock'), '08:00:45');
      await press('Home');
      assert.equal(await leaders.last().textContent(), '—');
      await press('End');
      await page.waitForTimeout(630);
      assert.equal(await leaders.first().locator('b').textContent(), 'CoreSpec<1>.exe');
      assert.match(await leaders.first().textContent(), /PID 549/);
      assert.match(await leaders.last().textContent(), /1\.0 MB\/s/);
      assert.match(await leaders.nth(1).textContent(), /1\.56 GiB/);
      await page.locator('#reviewPin').click();
      await page.locator('.review-track button').first().click();
      await page.locator('#reviewCopy').click();
      assert.doesNotMatch(await page.evaluate(() => window.copied), /\.exe|PID/);
      assert.equal(await page.evaluate(() => sent.filter(x => x.cmd === 'history.leaders').length), 2);
      if (process.env.CORE_SHOTS)
        await page.screenshot({path: path.join(process.env.CORE_SHOTS, 'review-workbench.png')});
      await page.setViewportSize({width:647, height:453});
      assert.equal(await leaders.first().isVisible(), true);
      assert.equal(await dialog.evaluate(el => el.scrollHeight <= el.clientHeight + 1), true);
      await page.locator('#reviewPeers').click();
      assert.equal(await leaders.first().isVisible(), false);
      assert.equal(await page.locator('#reviewCompare').textContent(), '较基准');
      await press('Escape');
      await page.locator('#reviewDialog').waitFor({state:'hidden'});
      const canvas = page.locator('#canvasNetSpec');
      await canvas.hover();
      const marker = page.locator('#netSpecWrap .scope-marker');
      const first = await marker.textContent();
      const advance = () => page.evaluate(() => {
        for (let i = 0; i < 4; i++) {
          sample.timeline.shift();
          const tick = sample.timeline.at(-1);
          sample.timestampMs += 1000;
          sample.timeline.push({...tick, timestampMs:sample.timestampMs, timeLabel:'08:00:' + (Number(tick.timeLabel.slice(-2)) + 1)});
        }
        pushFrame(structuredClone(sample));
      });
      await advance();
      await page.waitForFunction(old => document.querySelector('#netSpecWrap .scope-marker').textContent !== old, first);
      const readout = await marker.textContent();
      assert.equal(Number(readout.slice(6,8)), Number(first.slice(6,8)) + 4);
      await page.mouse.down();
      await advance();
      await page.waitForTimeout(250);
      assert.equal(await marker.textContent(), readout);
      await page.mouse.up();
      await dialog.waitFor();
      assert.equal(await page.textContent('#reviewClock'), readout.slice(0,8));
      await press('Escape');
      const grid = await page.locator('#canvasCore3D').boundingBox();
      const tip = page.locator('#core3dTooltip');
      for (const x of [.35, .65, .25, .75, .4, .6]) {
        for (const y of [.62, .42, .75]) {
          await page.mouse.move(grid.x + grid.width * x, grid.y + grid.height * y);
          if (await tip.isVisible()) break;
        }
        if (await tip.isVisible()) break;
      }
      await tip.waitFor();
      await page.evaluate(() => {
        sample.cpu.cores.forEach(c => { c.totalPct = 88; });
        pushFrame(structuredClone(sample));
      });
      await page.waitForFunction(() => document.getElementById('core3dTooltip').textContent.includes('总 88.0%'));
      assert.equal(await tip.isVisible(), true);
      await page.close();
    }
    assert.deepEqual(errors, []);
    console.log('Core candidate scope, breakpoints, anchored rate review, peers, delayed IPC and clipboard privacy passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
