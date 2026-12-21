// Isolated renderer; no native process data, clipboard access or load generation.
const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:647, height:453}});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(page, true, true, false);
    const dialog = page.locator('#reviewDialog'), clock = page.locator('#reviewClock');
    const reading = page.locator('#reviewEventReading'), counter = page.locator('#reviewEventCount');
    const prev = page.locator('#reviewPrev'), next = page.locator('#reviewNext');
    const close = async () => { await page.keyboard.press('Escape'); await dialog.waitFor({state:'hidden'}); };
    const checkTime = async expected => page.waitForFunction(label =>
      reviewDialog.open && reviewClock.textContent === label, expected);
    const focus = async timestampMs => page.evaluate(timestampMs =>
      pushMessage({type:'focusLoad', timestampMs}), timestampMs);
    await page.locator('#btnReview').click();
    assert.equal(await page.locator('#reviewEvents').isVisible(), false);
    await close();

    await page.evaluate(() => {
      const list = sample.timeline;
      Object.assign(list[6], {hasSpike:true, spikeType:'NET', spikeValue:80,
        spikeTimestampMs:list[6].timestampMs-123, spikeLabel:'PrivateName.exe'});
      for (const i of [18, 19, 20]) {
        list[i].cpuTimePct = 95;
        list[i].pressure = {metric:'cpu', level:'crit', value:95, threshold:90};
      }
      list[18].followUp = {metric:'cpu', delayMs:24, windowMs:702,
        leader:{name:'NotTheCulprit<Studio>.exe', value:42.5, pid:99977}};
      Object.assign(list[19], {hasSpike:true, spikeType:'DISK', spikeValue:700});
      list[21].pressure = {metric:'cpu', level:'warn', value:72, threshold:65};
      list[27].pressure = {metric:'queue', level:'warn', value:5, threshold:4};
      list[28].pressure = {metric:'queue', level:'warn', value:4.8, threshold:4};
      for (let i = 28; i < list.length; i++) list[i].timestampMs += 8000;
      for (let i = 33; i < list.length; i++) {
        list[i].physicalUsedPct = 83.7;
        list[i].pressure = {metric:'mem',level:'warn',value:83.7,threshold:82};
      }
      Object.assign(list[34], {hasSpike:true, spikeType:'DISK', spikeValue:540,
        followUp:{metric:'disk', delayMs:124, windowMs:720, leader:{name:'Temporary.exe', value:135.4, pid:23}}});
      sample.timestampMs = list.at(-1).timestampMs;
      sample.healthLevel = 'warn';
      sample.healthReason = '内存 84% · 提示线 82%';
      pushFrame(structuredClone(sample));
      pushMessage({type:'telemetry.paused', isPaused:true});
    });
    await page.locator('#railFooter').focus();
    await page.keyboard.press('Enter');
    await checkTime('08:00:49');
    assert.match(await reading.innerText(), /物理内存 83.7% · 提示线 82%/);
    assert.equal(await counter.innerText(), '第 6/6 段');
    assert.equal(await next.isDisabled(), true);
    assert.equal(await page.locator('#reviewPeers').getAttribute('aria-pressed'), 'true');
    await page.locator('#reviewPin').click();
    await prev.click();
    assert.equal(await clock.innerText(),'08:00:28');
    assert.match(await reading.innerText(), /磁盘队列 4.8/);
    await prev.click();
    assert.equal(await clock.innerText(),'08:00:27');
    await prev.click();
    assert.match(await reading.innerText(), /提示线 65%/);
    await prev.click();
    await checkTime('08:00:18');
    assert.match(await reading.innerText(), /CPU 95\.0%.*90%.*3 点/);
    const later = page.locator('#reviewFollowUp');
    assert.match(await later.innerText(), /CPU 尖峰/);
    assert.match(await later.innerText(), /08:00:18 后 24–726 ms/);
    assert.equal(await later.locator('b').textContent(), 'NotTheCulprit<Studio>.exe');
    assert.equal(await later.locator('a,button,[tabindex]').count(), 0);
    assert.doesNotMatch(await page.locator('#reviewRows').innerText(), /NotTheCulprit/);
    await page.locator('#reviewCopy').click();
    assert.doesNotMatch(await page.evaluate(() => copied), /NotTheCulprit|99977/);
    assert.equal(await page.locator('#appShell').getAttribute('data-stream-mode'), 'paused');
    for (const [width, height] of [[647,453],[744,520],[1060,700]]) {
      await page.setViewportSize({width, height});
      await page.waitForTimeout(180);
      if (process.env.CORE_SHOTS) await page.screenshot({path:path.join(process.env.CORE_SHOTS, 'events-' + width + '.png')});
      const fit = await page.evaluate(() => [reviewDialog, reviewEvents, reviewEventReading, reviewFollowUp].map(el =>
        [el.scrollWidth - el.clientWidth, el.scrollHeight - el.clientHeight]));
      assert.ok(fit.every(([w,h]) => w <= 1 && h <= 1), JSON.stringify({width,height,fit}));
    }
    await prev.click();
    assert.match(await reading.innerText(), /网络尖峰 10.0 MB\/s/);
    assert.equal(await later.isVisible(), false);
    assert.equal(await prev.isDisabled(), true);
    await page.locator('#reviewCopy').click();
    assert.doesNotMatch(await page.evaluate(() => copied), /PrivateName/);
    await next.click();
    await checkTime('08:00:18');
    await close();
    assert.equal(await page.evaluate(() => document.activeElement.id), 'railFooter');
    await focus(119000);
    await checkTime('08:00:19');
    assert.match(await reading.innerText(), /CPU 95\.0%/);
    assert.match(await later.innerText(), /08:00:18 后 24–726 ms/);
    await focus(142000);
    await checkTime('08:00:34');
    assert.match(await reading.innerText(), /物理内存/);
    assert.match(await later.innerText(), /磁盘尖峰.*08:00:34/);
    await focus(143000);
    await checkTime('08:00:35');
    assert.equal(await later.isVisible(), false);
    await focus(157000);
    await checkTime('08:00:49');
    assert.equal(await later.isVisible(), false);
    await page.locator('#reviewGo').click();
    await page.waitForSelector('#appShell[data-stream-mode=replay]');
    assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'view.state').at(-1).payload.replayTimestampMs),157000);
    assert.match(await page.locator('#timelineCanvas').getAttribute('aria-valuetext'), /08:00:49/);
    await page.keyboard.press('End');
    await page.waitForSelector('#appShell[data-stream-mode=paused]');
    await focus(1);
    await checkTime('08:00:49');
    assert.match(await page.locator('#reviewStatus').innerText(), /原时刻已移出/);
    assert.equal(await page.locator('#reviewGo').innerText(), '回看此刻');
    await page.evaluate(() => {
      pushMessage({type:'telemetry.paused', isPaused:false});
      const list = sample.timeline;
      list.push({...list.at(-1), timestampMs:158000, timeLabel:'08:00:50', pressure:null});
      sample.timestampMs = 158000;
      pushFrame(structuredClone(sample));
    });
    await page.locator('#reviewGo').click();
    await page.waitForSelector('#appShell[data-stream-mode=replay]');
    assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'view.state').at(-1).payload.replayTimestampMs),157000);
    assert.equal(await page.evaluate(() => sent.some(m => m.cmd === 'telemetry.pause')),false);
    assert.deepEqual(errors, []);
    console.log('Load review: pressure, gap, priority, focus, tray jump, expired tick, stable replay and privacy passed');
  } finally { await browser.close(); }
})().catch(err => { console.error(err); process.exitCode = 1; });
