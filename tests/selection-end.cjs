// Production telemetry listener and UI, synthetic processes and replies only.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

async function scenario(page, mode) {
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));
  page.setDefaultTimeout(3500);
  await require('./ui-fixture.cjs')(page, true, true, false);
  await page.evaluate(() => {
    const proc = (name, createTime) => ({ ...sample.processes[0], name, createTime, key:'567:' + createTime });
    window.first = proc('First.exe', '133712345678900000');
    window.nextProc = proc('Second.exe', '133712345678900001');
    window.full = (frameSeq, processes, selectionEnd) => {
      // view.state must also see the latest rows when opening/closing the drawer.
      if (frameSeq > fixture['view.state'].data.frameSeq) fixture['view.state'] = {data:{...sample, frameSeq, processes}};
      pushMessage({type:'telemetry', activeView:'overview', data:{ ...sample, frameSeq, processes, selectionEnd }});
    };
    const gov = {config:{masterEnabled:false, proBalance:{}, smartTrim:{}, performanceMode:{}, rules:[]}, summary:{}};
    fixture['governance.getState'] = {data:gov};
    pushFrame(gov, 'governance.changed');
    const post = chrome.webview.postMessage;
    chrome.webview.postMessage = msg => {
      if (msg.cmd !== 'process.inspect' && msg.cmd !== 'process.setPriority') return post(msg);
      sent.push(msg);
      const p = msg.payload.createTime === first.createTime ? first : nextProc;
      const data = {...p, readReason:'ok', priorityName:'标准', isCritical:false, isEcoMode:false};
      const reply = () => pushMessage({type:'reply', reqId:msg.reqId, ok:true, data});
      if (window.hold) {
        data.priorityName = '高于标准';
        window.release = reply;
      } else queueMicrotask(reply);
    };
    fixture['view.state'] = {data:{...sample, frameSeq:10, processes:[first]}};
    pushFrame({...fixture['view.state'].data});
  });
  const row = page.locator('#procTableBody tr[data-key="567:133712345678900000"]');
  const nextRow = page.locator('#procTableBody tr[data-key="567:133712345678900001"]');
  const by = selector => page.locator(selector);
  const ready = () => by('#inspectorDrawer.open #drawerBody[aria-busy=false]').waitFor();
  const writable = async () => {
    assert.ok(await by('#saveInstance').isEnabled());
    assert.ok(await by('#actKill').isEnabled());
    assert.ok(await by('#drawerCpuPrioGroup [data-segment="below_normal"]').isEnabled());
  };
  const ended = async () => {
    assert.match(await by('#drawerProcName').innerText(), /First\.exe/);
    assert.match(await by('.inspect-readonly-note').innerText(), mode === 'PROCESS_NOT_FOUND' ? /已退出/ : /PID 已复用/);
    assert.equal(await by('#drawerCpuPrioGroup .prio-group-head .mono').innerText(), '标准');
    assert.equal(await by('#drawerPriorityCard [data-segment]:enabled, #drawerPriorityCard [data-pending]').count(), 0);
    for (const id of ['saveInstance', 'newPathRule', 'actKill']) assert.ok(await by('#' + id).isDisabled(), id);
    assert.ok(await by('#copyScheduling').isEnabled());
  };
  if (mode === 'menu') {
    await row.click({button:'right'});
    await page.getByText('禁止运行', {exact:true}).click();
    const confirm = page.getByText('确认禁止运行', {exact:true});
    await confirm.waitFor();
    assert.ok(await confirm.isEnabled());
    await page.evaluate(() => full(11, [nextProc]));
    if (await confirm.isVisible() && await confirm.isEnabled()) await confirm.click();
    const writes = () => page.evaluate(() => sent.filter(m => m.cmd === 'governance.upsertRule').map(m => m.payload.rule.pattern));
    assert.deepEqual(await writes(), []);
    if (await confirm.isVisible()) await page.keyboard.press('Escape');
    await nextRow.click({button:'right'});
    await page.getByText('从 ProBalance 豁免', {exact:true}).click();
    assert.deepEqual(await writes(), ['Second.exe']);
  } else {
    await row.click();
    await ready();
    await writable();
    if (mode === 'grace') {
      const refresh = by('#btnRefreshDrawer');
      await by('#dtabNet').click();
      await refresh.focus();
      await page.evaluate(() => full(11, [{...first, rowState:'grace_exited'}]));
      assert.match(await by('#dNetConnBody').innerText(), /已退出/);
      assert.ok(await refresh.isDisabled());
      assert.ok(await page.evaluate(() => inspectorDrawer.contains(document.activeElement)));
      await page.evaluate(() => btnRefreshDrawer.click());
      const reads = () => page.evaluate(() => sent.filter(m => m.cmd === 'process.inspect').length);
      assert.equal(await reads(), 1);
      // A hover placeholder by itself is not an authoritative exit verdict.
      await page.evaluate(() => full(12, [first]));
      await by('#btnRefreshDrawer:enabled').waitFor();
      assert.doesNotMatch(await by('#dNetConnBody').innerText(), /已退出/);
      await refresh.click();
      await ready();
      assert.equal(await reads(), 2);
      await by('#dtabOverview').click();
      await writable();
    } else if (mode === 'visible') {
      await page.evaluate(() => {
        full(11, []);
        full(12, [{...nextProc, rowState:'grace_exited'}]);
        full(13, [{...first, key:'alias'}]);
        full(14, [{...nextProc, createTime:'0'}]);
        full(15, [{...first, key:'567:123', createTime:'123'}]);
        full(9, [nextProc], {key:first.key, reason:'PID_REUSED'});
        full(16, [], {key:nextProc.key, reason:'PROCESS_NOT_FOUND'});
        full(17, [], {key:first.key, reason:'ACCESS_DENIED'});
        pushMessage({type:'telemetry.fast', activeView:'overview', data:{...sample, frameSeq:25}});
      });
      await writable();
      await page.evaluate(() => full(18, [{...first, rowState:'grace_exited'}, nextProc]));
      await ended();
    } else {
      await page.evaluate(() => { window.hold = true; });
      await by(mode === 'PID_REUSED' ? '#drawerCpuPrioGroup [data-segment="below_normal"]' : '#btnRefreshDrawer').click();
      await page.evaluate(reason => {
        window.hold = false;
        full(11, [], {key:first.key, reason});
      }, mode);
      await ended();
      if (mode === 'PID_REUSED') {
        await page.keyboard.press('Escape');
        await page.evaluate(() => full(12, [nextProc]));
        await nextRow.click();
        await ready();
        await page.evaluate(() => release());
        assert.match(await by('#drawerProcName').innerText(), /Second\.exe/);
        assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'process.inspect').length), 2);
        await writable();
      } else {
        await page.evaluate(() => release());
        await ended();
      }
    }
  }
  assert.deepEqual(errors, []);
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu'], ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    for (const mode of ['menu', 'grace', 'visible', 'PROCESS_NOT_FOUND', 'PID_REUSED']) {
      const page = await browser.newPage({viewport:{width:1160, height:700}});
      try { await scenario(page, mode); console.log('Selection end:', mode, 'passed'); }
      catch (e) { console.error(mode, e); process.exitCode = 1; }
      finally { await page.close(); }
    }
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
