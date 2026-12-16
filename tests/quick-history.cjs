// Browser integration tests: command and history interactions with synthetic IPC.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const path = require('node:path');

(async () => {
  const browser = await chromium.launch({args: ['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width: 1040, height: 700}});
    page.setDefaultTimeout(2800);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(page, true);
    const input = page.locator('#cmdInput');
    const press = key => page.keyboard.press(key);
    const history = page.locator('#reviewDialog');
    const mode = value => page.locator('#appShell[data-stream-mode="' + value + '"]').waitFor();
    await page.locator('#procSearch').focus();
    await press('Control+k');
    await input.fill('GPU');
    await input.dispatchEvent('compositionstart');
    await press('Enter');
    assert.ok(await input.isVisible(), 'IME Enter executed a command');
    await input.dispatchEvent('compositionend');
    await press('Control+k');
    assert.equal(await input.inputValue(), 'GPU');
    await press('Escape');
    assert.equal(await page.evaluate(() => document.activeElement.id), 'procSearch');
    await press('Control+k');
    await input.fill('slow');
    await page.waitForFunction(() => window.sent.some(m => m.payload.query === 'slow'));
    await input.fill('fast');
    await page.waitForTimeout(460);
    const matches = page.locator('#cmdList');
    assert.match(await matches.innerText(), /fast<Test>/);
    assert.equal(await matches.locator('test').count(), 0);
    assert.doesNotMatch(await matches.innerText(), /slow/);
    await press('Enter');
    await page.locator('#inspectorDrawer.open').waitFor();
    assert.equal(await page.evaluate(() => window.sent.find(m => m.cmd === 'process.inspect').payload.createTime), '133456789012345679');
    assert.equal(await page.locator('#drawerProcName').innerText(), 'fast<Test>.exe');
    await press('Escape');
    await page.locator('#btnCmdPalette').click();
    await input.fill('GPU');
    const choice = page.locator('#cmdList .lx-option').first();
    await choice.hover();
    await page.mouse.down();
    await page.waitForTimeout(200);
    await page.mouse.up();
    await page.locator('#view-hardware.active[data-hw-tab="gpu"]').waitFor();
    assert.ok(!await page.evaluate(() => window.sent.some(m => ['startup.list','service.list'].includes(m.cmd))));
    await page.locator('[data-view="overview"]').click();
    await page.locator('#historyPeak').click();
    await mode('replay');
    const anchor = () => page.evaluate(() => window.sent.filter(m => m.cmd === 'view.state').at(-1).payload.replayTimestampMs);
    assert.equal(await anchor(), 133000);
    await page.locator('#timelineCanvas').focus();
    await press('ArrowLeft');
    assert.equal(await anchor(), 132000);
    await press('Home');
    assert.equal(await anchor(), 100000);
    const countInspect = () => page.evaluate(() => window.sent.filter(m => m.cmd === 'process.inspect').length);
    const before = await countInspect();
    await page.locator('#procTableBody tr[data-key]').first().click();
    await page.locator('#drawerBody').getByText(/历史快照/).waitFor();
    assert.equal(await countInspect(), before);
    assert.equal(await page.locator('#drawerBody button').count(), 0);
    await press('Escape');
    await press('Escape');
    await mode('live');
    // The live projection may omit a row; only an independently returned exact
    // identity may restore this read-only drawer. Never inspect a new PID owner.
    const baseInspections = await countInspect();
    for (const owner of ['absent', 'reused', 'same']) {
      await page.locator('#historyPeak').click();
      await mode('replay');
      await page.locator('#procTableBody tr[data-key]').first().click();
      await page.locator('#drawerBody').getByText(/历史快照/).waitFor();
      await page.evaluate(owner => {
        const active = sample.processes[0];
        const selectedProcess = owner === 'absent' ? null : owner === 'reused'
          ? {...active, createTime:'456', key:active.pid+':456'} : active;
        fixture['view.state'] = { delay:160, data:{...sample, processes:[], selectedProcess} };
      },owner);
      await page.locator('#btnFreeze').click();
      assert.equal(await page.locator('#drawerBody button').count(),0);
      if (owner !== 'same') {
        await page.locator('#inspectorDrawer.open').waitFor({state:'hidden'});
        assert.equal(await countInspect(),baseInspections);
      } else {
        await page.locator('#actSuspend').waitFor();
        assert.equal(await countInspect(),baseInspections + 1);
        await press('Escape');
      }
      await page.evaluate(() => { delete fixture['view.state']; pushFrame(sample); });
      await mode('live');
    }
    // Hit an actual sample center. Entering replay must not resize the plot
    // under a captured pointer or dispatch a second seek for a 1px wobble.
    const canvas = page.locator('#timelineCanvas');
    for (const [width,height] of [[647,453],[744,520],[768,860],[960,640],[1440,900]]) {
      await page.setViewportSize({width,height});
      // Window resize restores the saved navigation width. Take the sample
      // centre from the first rendered layout, not the pre-resize DOM.
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
      const bounds = await canvas.boundingBox();
      const x = bounds.x + 6 + (bounds.width - 12) * 39 / 49;
      const y = bounds.y + bounds.height * .65;
      await page.mouse.move(x,y);
      await page.mouse.down();
      await mode('replay');
      assert.equal(await anchor(), 139000, 'sample centre at width ' + width);
      assert.deepEqual(await canvas.boundingBox(), bounds, 'plot shifted at width ' + width);
      await page.mouse.move(x + 1,y);
      await page.mouse.up();
      assert.equal(await anchor(), 139000, 'seek jumped at width ' + width);
      assert.ok(await page.locator('#timelineCard').evaluate(el => el.scrollWidth <= el.clientWidth + 1));
      await press('Escape');
      await mode('live');
    }
    await page.locator('#procSearch').focus();
    await press('Control+k');
    await input.fill('负载对照');
    await press('Enter');
    await history.waitFor();
    await press('Escape');
    await history.waitFor({state:'hidden'});
    assert.equal(await page.evaluate(() => document.activeElement.id), 'procSearch');
    await page.locator('#btnFreeze').click();
    await mode('paused');
    await page.locator('#btnReview').click();
    assert.equal(await history.locator('.review-track').count(), 5);
    await history.locator('.review-track button').first().click();
    assert.equal(await page.locator('#reviewClock').textContent(), '08:00:33');
    await press('ArrowLeft');
    assert.equal(await page.locator('#reviewClock').textContent(), '08:00:32');
    await history.locator('.review-graph').first().click();
    const point = await page.locator('#reviewCursor').evaluate(el => el.valueAsNumber);
    await press('ArrowRight');
    assert.equal(await page.locator('#reviewCursor').evaluate(el => el.valueAsNumber), point + 1);
    // A drag keeps one shared cursor even when crossing another metric.
    const spark = await history.locator('.review-graph').first().boundingBox();
    await page.mouse.move(spark.x + 1, spark.y + 5);
    await page.mouse.down();
    await page.mouse.move(spark.x + spark.width * .8, spark.y + 130);
    assert.equal(await page.locator('#reviewClock').textContent(), '08:00:39');
    await page.mouse.move(spark.x + spark.width + 22, spark.y + spark.height);
    await page.mouse.up();
    assert.equal(await page.locator('#reviewClock').textContent(), '08:00:49');
    const pin = page.locator('#reviewPin');
    const change = history.locator('.review-track').first().locator('span.mono');
    await pin.click();
    assert.equal(await change.textContent(), '基准');
    await press('ArrowLeft');
    assert.match(await page.locator('#reviewReference').textContent(), /08:00:49 · −1 s/);
    assert.match(await change.textContent(), /百分点/);
    await pin.click();
    assert.equal(await page.locator('#reviewCompare').textContent(), '平均');
    await pin.click();
    await press('Escape');
    await history.waitFor({state:'hidden'});
    assert.equal(await page.evaluate(() => document.activeElement.id), 'btnReview');
    await mode('paused');
    await page.locator('#btnReview').click();
    assert.equal(await pin.getAttribute('aria-pressed'), 'false');
    assert.equal(await page.locator('#reviewReference').isVisible(), false);
    await history.locator('.review-track button').first().click();
    await page.locator('#reviewCopy').click();
    const copy = await page.evaluate(() => window.copied);
    assert.match(copy, /99.0%/);
    assert.doesNotMatch(copy, /exe|PID|Example/);
    assert.doesNotMatch(copy, /基准/);
    await page.locator('#reviewCursor').focus();
    await press('Home');
    await pin.click();
    await history.locator('.review-track button').first().click();
    assert.equal(await change.textContent(), '+67.0个百分点');
    assert.equal(await page.locator('#reviewReference').textContent(), '基准 08:00:00 · +33 s');
    await page.locator('#reviewCopy').click();
    const compared = await page.evaluate(() => window.copied);
    assert.match(compared, /基准 08:00:00\t较基准\t平均\t峰值/);
    assert.match(compared, /99.0%\t32.0%\t\+67.0个百分点/);
    assert.match(compared, /−738.0 MiB\/s/);
    assert.doesNotMatch(compared, /exe|PID|Example/);
    await page.locator('#reviewCursor').focus();
    await press('ArrowLeft');
    await press('ArrowRight');
    for (const [width, height] of [[647,453],[960,640],[1440,900]]) {
      await page.setViewportSize({width,height});
      assert.ok(await history.evaluate(d => d.scrollWidth <= d.clientWidth + 1 && d.scrollHeight <= d.clientHeight + 1));
      assert.ok(await history.locator('.review-track .mono').evaluateAll(els => els.every(el => el.scrollWidth <= el.clientWidth + 1)));
      if (process.env.CORE_SHOTS) await page.screenshot({path: path.join(process.env.CORE_SHOTS, 'review-' + width + '.png')});
    }
    await page.locator('#reviewGo').click();
    await mode('replay');
    assert.equal(await anchor(), 133000);
    await press('Escape');
    await mode('paused');
    await page.evaluate(() => {
      // Pauses or an idle PC can introduce a gap: sample count is not duration.
      sample.timeline[0].timestampMs -= 16000;
      sample.timeline[0].commitPct = null;
      delete sample.timeline[0].timeLabel;
      delete sample.timeline.at(-1).timeLabel;
      pushFrame(sample);
    });
    await page.locator('#btnReview').click();
    await press('Home');
    await pin.click();
    await press('End');
    assert.match(await page.locator('#reviewReference').textContent(), /\+65 s/);
    assert.match(await page.locator('#reviewPeriod').textContent(), /有间断/);
    const period = await page.locator('#reviewPeriod').textContent();
    const expectedTime = await page.evaluate(() => new Date(sample.timeline[0].timestampMs).toTimeString().slice(0,8));
    assert.ok(period.startsWith(expectedTime + ' – '),period);
    assert.doesNotMatch(period,/undefined|null|Invalid/);
    assert.equal(await page.evaluate(() => CoreSpecHistory.timeLabel({})), '—');
    assert.equal((await history.locator('.review-track path').first().getAttribute('d')).match(/M/g).length, 2);
    assert.equal(await history.locator('.review-track').nth(2).locator('span.mono').textContent(), '—');
    await press('Escape');
    await history.waitFor({state:'hidden'});
    await page.evaluate(() => {window.expired = true;});
    await page.locator('#historyPeak').click();
    await mode('paused');
    assert.equal(await anchor(), 0);
    assert.deepEqual(errors, []);
    console.log('C40, IME, asynchronous order, identity, history, comparison, clipboard substitute and expiry passed');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
