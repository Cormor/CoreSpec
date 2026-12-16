// Native history payload and clipboard are synthetic; C29, C38, the timeline
// and both scope hit targets use the production UI.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1440,height:900}});
    page.setDefaultTimeout(3500);
    const errors = [];
    page.on('pageerror', error => errors.push(error.stack));
    await require('./ui-fixture.cjs')(page,true,true,false);
    const click = id => page.locator('#' + id).click();
    const key = k => page.keyboard.press(k);
    const review = page.locator('#reviewDialog');
    const tracks = review.locator('.review-track');
    const disk = tracks.nth(3), net = tracks.nth(4);
    const close = async () => { await key('Escape'); await review.waitFor({state:'hidden'}); };
    const copy = async () => {
      await click('reviewCopy');
      return page.evaluate(() => copied.split('\n').slice(2).map(row => row.split('\t')));
    };
    const rates = (disk,net) => page.evaluate(([d,n]) => {
      const frame = structuredClone(sample);
      frame.timeline = frame.timeline.slice(-d.length).map((tick,i) => ({
        ...tick, diskReadMbSec:d[i], diskWriteMbSec:d[i] === null ? 19 : 0, diskTotalMbSec:d[i],
        netDownMbps:n[i], netUpMbps:n[i] === null ? 27 : 0, netPhysicalMbps:n[i],
        netLoopbackMbps:n[i] === null ? 400 : null
      }));
      fixture['view.state'] = {data:frame};
      pushFrame(frame);
    },[disk,net]);

    // Locate the real 47s and 48s anchors before introducing a hole at 47s.
    // About a quarter of the way to 48s is still nearer the missing tick.
    const canvas = page.locator('#canvasDiskScope');
    const gapPoint = await canvas.evaluate(el => {
      const box = el.getBoundingClientRect(), marker = el.nextElementSibling;
      const byTime = {};
      for (let x = box.right - 1; x > box.left; --x) {
        el.dispatchEvent(new PointerEvent('pointermove',{clientX:x,pointerType:'mouse'}));
        if (!marker.hidden) byTime[marker.textContent.slice(0,8)] = parseFloat(marker.style.left);
        if (byTime['08:00:47'] && byTime['08:00:48']) break;
      }
      return {x:box.x + .7 * byTime['08:00:47'] + .3 * byTime['08:00:48'], y:box.y + box.height/2};
    });
    assert.ok(Number.isFinite(gapPoint.x));
    await rates([0,8,null,null,8,null],[null,0,16,null,8,null]);
    await page.mouse.move(gapPoint.x,gapPoint.y);
    assert.ok(await canvas.evaluate(el => el.nextElementSibling.hidden),'do not snap across a missing rate');
    await page.mouse.click(gapPoint.x,gapPoint.y);
    assert.equal(await review.isVisible(),false);

    await page.locator('[data-metric=disk]').click();
    await page.waitForFunction(() => timelineCanvas.getAttribute('aria-valuetext').includes('磁盘读写合计未记录'));
    assert.match(await page.getAttribute('#historyPeak','aria-label'), /8\.0 MiB\/s.*08:00:48/);
    await canvas.press('Enter');
    assert.equal(await page.textContent('#reviewClock'),'08:00:48');
    await close();
    await page.locator('#canvasNetSpec').press('Enter');
    assert.equal(await page.textContent('#reviewClock'),'08:00:46');
    await close();

    await click('btnReview');
    assert.equal(await tracks.count(),5);
    const segments = await tracks.evaluateAll(rows => rows.map(row =>
      row.querySelector('path').getAttribute('d').split('M').length - 1));
    assert.deepEqual(segments,[1,1,1,1,1]);
    for (const track of [disk,net]) assert.doesNotMatch(await track.locator('path').getAttribute('d'), /H/);
    assert.equal(await tracks.locator('i[hidden]').count(),2);
    const summary = await copy();
    assert.ok(summary.slice(0,3).every(row => row[1].endsWith('%')));
    assert.deepEqual(summary.slice(3),[
      ['磁盘读写','—','5.3 MiB/s','8.0 MiB/s'],
      ['物理网络','—','1.0 MB/s','2.0 MB/s']
    ]);
    await click('reviewPin');
    await key('ArrowLeft');
    assert.deepEqual((await copy()).slice(3).map(row => row.slice(1,4)),
      [['8.0 MiB/s','—','—'],['1.0 MB/s','—','—']]);
    await click('reviewPin');
    await click('reviewPin');
    await page.locator('#reviewCursor').press('ArrowRight');
    assert.deepEqual((await copy()).slice(3).map(row => row.slice(1,4)),
      [['—','8.0 MiB/s','—'],['—','1.0 MB/s','—']]);
    await page.locator('#reviewCursor').press('Home');
    assert.deepEqual((await copy())[3].slice(1,4),['0.0 MiB/s','8.0 MiB/s','−8.0 MiB/s']);
    await page.locator('#reviewCursor').press('ArrowRight');
    assert.deepEqual((await copy())[4].slice(1,4),['0 B/s','1.0 MB/s','−1.0 MB/s']);
    await disk.locator('button').click();
    assert.equal(await page.textContent('#reviewClock'),'08:00:48');
    await net.locator('button').click();
    assert.equal(await page.textContent('#reviewClock'),'08:00:46');
    await close();

    // A completely missing track has neither path nor enabled peak. One
    // measured zero is a real sample and remains navigable, even in bit mode.
    await page.evaluate(() => pushMessage({type:'settings.externalChanged', settings:{netRateUnit:'bits'}}));
    await rates([null,null,null],[null,0,null]);
    await page.waitForFunction(() => historyPeak.disabled);
    await click('btnReview');
    assert.equal(await disk.locator('path').getAttribute('d'),'');
    assert.equal(await net.locator('path').getAttribute('d'),'');
    assert.equal(await disk.locator('button').isDisabled(),true);
    assert.equal(await net.locator('button').isEnabled(),true);
    await net.locator('button').click();
    assert.deepEqual((await copy()).slice(3),[
      ['磁盘读写','—','—','—'], ['物理网络','0 bps','0 bps','0 bps']
    ]);
    await close();
    await page.locator('[data-metric=net]').click();
    await page.waitForFunction(() => !historyPeak.disabled && historyPeak.title.includes('0 bps'));
    await rates([null,0,null],[null,null,null]);
    await page.waitForFunction(() => historyPeak.disabled && historyPeak.title.includes('物理上下行合计未记录'));
    await click('btnReview');
    assert.equal(await net.locator('button').isDisabled(),true);
    await disk.locator('button').click();
    assert.deepEqual((await copy()).slice(3),[
      ['磁盘读写','0.0 MiB/s','0.0 MiB/s','0.0 MiB/s'], ['物理网络','—','—','—']
    ]);
    await close();
    await page.locator('[data-metric=disk]').click();
    await page.waitForFunction(() => !historyPeak.disabled && historyPeak.title.includes('0.0 MiB/s'));
    await page.evaluate(() => {
      const frame = fixture['view.state'].data;
      fixture['view.state'].data = {...frame, ...frame.timeline[1], isReplay:true, replayOffsetSec:1};
    });
    await click('historyPeak');
    await page.waitForFunction(() => appShell.dataset.streamMode === 'replay');
    assert.equal(await page.evaluate(() => sent.find(m => m.cmd === 'view.state' &&
      m.payload.replayOffsetSec > 0)?.payload.replayTimestampMs),148000);
    assert.deepEqual(errors,[]);
    console.log('Load review: five tracks, missing and zero rates, peaks, hit testing, baseline and clipboard passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
