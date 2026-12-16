// Production UI with a synthetic tray and bridge; no verification hooks or native controls.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

async function startReview(page, hold = false) {
  await page.evaluate(hold => {
    if (hold) {
      // Release only this tray projection after the user has chosen another entry.
      const send = chrome.webview.postMessage;
      chrome.webview.postMessage = message => {
        const {cmd, payload, reqId} = message;
        if (cmd !== 'view.state') return send(message);
        chrome.webview.postMessage = send;
        sent.push({cmd, payload});
        window.releaseReview = () => pushMessage({type:'reply', reqId, ok:true, data:sample});
      };
    }
    pushMessage({type:'focusLoad', timestampMs:119000});
  }, hold);
  if (hold) await page.waitForFunction(() => !!window.releaseReview);
  else await page.waitForFunction(() => reviewDialog.open && reviewClock.textContent === '08:00:19');
}

async function drawerToReview(page) {
  await page.evaluate(() => pushMessage({type:'telemetry.paused', isPaused:true}));
  await page.click('#procTableBody tr[data-key]');
  await page.waitForSelector('#inspectorDrawer.open');
  const drawer = () => page.evaluate(() => ({
    drawer:inspectorDrawer.classList.contains('open'), blocked:mainArea.inert || navRail.inert,
    modal:reviewDialog.open || cmdModal.open, focus:document.activeElement.id, mode:appShell.dataset.streamMode
  }));
  await startReview(page);
  await page.keyboard.press('Escape');
  await page.waitForSelector('#reviewDialog', {state:'hidden'});
  assert.deepEqual(await drawer(), {drawer:true, blocked:true, modal:false, focus:'inspectorDrawer', mode:'paused'});

  await startReview(page);
  await page.click('#reviewGo');
  await page.waitForSelector('#appShell[data-stream-mode=replay]');
  assert.deepEqual(await drawer(), {drawer:false, blocked:false, modal:false, focus:'timelineCanvas', mode:'replay'});
  const request = await page.evaluate(() => sent.filter(m => m.cmd === 'view.state').at(-1).payload);
  assert.equal(request.replayTimestampMs,119000);
  assert.ok(!request.selectedKey);
  await page.keyboard.press('ArrowLeft');
  await page.waitForFunction(() => sent.filter(m => m.cmd === 'view.state').at(-1).payload.replayTimestampMs === 118000);
  await page.keyboard.press('Escape');
  await page.waitForSelector('#appShell[data-stream-mode=paused]');
  assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'process.inspect').length), 1);
}

async function reviewDuringQuickFind(page) {
  await page.focus('#procSearch');
  await startReview(page, true);
  await page.evaluate(() => {
    fixture['process.search'] = {data:[{name:'Render.exe',count:2,cpuPct:9,privateWsMb:100}]};
  });
  await page.keyboard.press('Control+k');
  await page.fill('#cmdInput','Render');
  await page.waitForSelector('#cmdList [data-process=group]');
  await page.evaluate(() => {
    fixture['process.search'] = {data:[11234,1234].map((pid,i) => ({
      pid, name:'Render.exe', createTime:String(133456789012345678n + BigInt(i)), cpuPct:8-7*i, privateWsMb:50
    }))};
  });
  await page.keyboard.press('Enter');
  await page.waitForSelector('#cmdList [data-process=instance]');
  await page.fill('#cmdInput','1234');
  await page.evaluate(() => releaseReview());
  const after = await page.evaluate(() => ({
    review:reviewDialog.open, quick:cmdModal.open, focus:document.activeElement.id, query:cmdInput.value,
    selected:document.getElementById(cmdInput.getAttribute('aria-activedescendant'))?.getAttribute('aria-label')
  }));
  assert.match(after.selected,/PID 1234\b/);
  assert.deepEqual([after.review,after.quick,after.focus,after.query],[false,true,'cmdInput','1234']);
  await page.keyboard.press('Enter');
  await page.waitForSelector('#inspectorDrawer.open');
  assert.deepEqual(await page.evaluate(() => sent.filter(m=>m.cmd === 'process.inspect')
    .map(m => [m.payload.pid, m.payload.createTime])), [[1234,'133456789012345679']]);
  await page.keyboard.press('Escape');
  assert.equal(await page.evaluate(() => document.activeElement.id), 'procSearch');
}

async function completedQuickFind(page) {
  await startReview(page, true);
  await page.keyboard.press('Control+k');
  await page.fill('#cmdInput','Render');
  await page.waitForSelector('#cmdList [data-process=instance]');
  await page.keyboard.press('Enter');
  await page.waitForSelector('#inspectorDrawer.open');
  // Merely checking cmdModal.open on reply is too late: the user already
  // accepted a newer search result and C40 has restored the trigger.
  await page.evaluate(() => releaseReview());
  assert.deepEqual(await page.evaluate(() => [
    reviewDialog.open, cmdModal.open, inspectorDrawer.classList.contains('open'), document.activeElement.id,
    sent.filter(m => m.cmd === 'process.inspect').at(-1).payload.createTime
  ]), [false,false,true,'inspectorDrawer','133456789012345679']);
}

async function newerTrayTarget(page) {
  await startReview(page, true);
  await page.evaluate(() => pushMessage({type:'focusProcess',pid:567,createTime:'123',name:'Example.exe'}));
  await page.waitForSelector('#inspectorDrawer.open');
  await page.evaluate(() => releaseReview());
  assert.deepEqual(await page.evaluate(() => [
    reviewDialog.open, cmdModal.open, drawerProcName.textContent, document.activeElement.id
  ]), [false,false,'Example.exe','inspectorDrawer']);
}

async function trayAfterQuickFind(page) {
  await page.focus('#procSearch');
  await page.keyboard.press('Control+k');
  await page.fill('#cmdInput','Render');
  await page.waitForSelector('#cmdList [data-process=instance]');
  // Closing C40 can leave an inert exit visual. It is not an active modal.
  await startReview(page);
  assert.deepEqual(await page.evaluate(() => [
    cmdModal.open, reviewDialog.open, document.activeElement.id, reviewClock.textContent
  ]), [false,true,'reviewCursor','08:00:19']);
  await page.keyboard.press('Escape');
  await page.waitForSelector('#reviewDialog', {state:'hidden'});
  assert.equal(await page.evaluate(() => document.activeElement.id), 'procSearch');
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  try {
    for (const run of [drawerToReview, reviewDuringQuickFind, completedQuickFind, newerTrayTarget, trayAfterQuickFind]) {
      const page = await browser.newPage({viewport:{width:647,height:453}});
      page.setDefaultTimeout(3600);
      const errors = [];
      page.on('pageerror', e => errors.push(e.stack));
      try {
        await loadUI(page,true,true,false);
        await page.evaluate(() => {
          sample.timeline[19].pressure = {metric:'cpu',level:'crit',value:95,threshold:90};
          sample.timeline[19].cpuTimePct = 95;
          pushFrame(structuredClone(sample));
        });
        await run(page);
        assert.deepEqual(errors, []);
        assert.deepEqual(await page.evaluate(() => sent.filter(m => m.cmd === 'telemetry.pause' ||
          (m.cmd.startsWith('process.') && !['process.inspect','process.select','process.search'].includes(m.cmd)))), []);
        console.log('PASS:',run.name);
      } catch (error) {
        console.error('FAIL:',run.name,error.stack,errors);
        process.exitCode = 1;
      } finally { await page.close(); }
    }
  } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode = 1;});
