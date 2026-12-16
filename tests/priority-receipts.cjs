// Controlled replies through the page bridge. Never operates on any process.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:744,height:520},deviceScaleFactor:1.25});
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    page.setDefaultTimeout(3200);
    await require('./ui-fixture.cjs')(page,true,true,false);
    await page.evaluate(() => {
      const p = sample.processes[0];
      window.readback = {...p,readReason:'ok',priorityName:'标准',ioPriority:2,memoryPriority:5,
        gpuPriority:2,gpuPrioritySupported:true,gpuPriorityReadOnly:false,gpuPriorityReason:'ok',
        isCritical:false,isEcoMode:false,priorityBoostDisabled:false,services:[]};
      window.held = [];
      const post = chrome.webview.postMessage;
      chrome.webview.postMessage = msg => {
        if (msg.cmd === 'process.inspect') {
          sent.push(msg);
          const data = {...readback,pid:msg.payload.pid,createTime:msg.payload.createTime};
          const send = result => pushMessage({type:'reply',reqId:msg.reqId,...(result || {ok:true,data})});
          if (window.holdRead) held.push(send);
          else queueMicrotask(send);
        } else if (/^process\.set/.test(msg.cmd) || msg.cmd === 'governance.restoreProBalanceNow') {
          sent.push(msg);
          held.push(result => pushMessage({type:'reply',reqId:msg.reqId,...result}));
        } else post(msg);
      };
    });
    const by = s => page.locator(s);
    const group = id => '#drawer' + id + 'PrioGroup';
    const btn = (id, v) => by(group(id) + ' [data-segment="' + v + '"]');
    const selected = id => by(group(id) + ' [aria-checked=true]').evaluateAll(els => els.map(el => el.dataset.segment));
    const ready = () => by('#inspectorDrawer.open #drawerBody[aria-busy=false]').waitFor();
    const writes = () => page.evaluate(() => sent.filter(m => m.cmd.startsWith('process.set')).length);
    const reply = (result, index=0) => page.evaluate(([r,i]) => held.splice(i,1)[0](r), [result,index]);
    const failure = {ok:false,errorCode:'ACCESS_DENIED',message:'操作被拒绝'};
    const open = async () => {
      await by('#procTableBody tr[data-key="567:123"]').click();
      await ready();
    };
    await open();
    const groups = [['Cpu','normal','below_normal'],['Io','2','1'],['Mem','5','4'],['Gpu','2','3']];
    for (const [id, initial, desired] of groups) {
      assert.deepEqual(await selected(id),[initial]);
      await btn(id,desired).click();
      await reply(failure);
      assert.deepEqual(await selected(id),[initial],id + ' rejected');
      assert.equal(await by(group(id) + ' [data-pending]').count(),0);
    }

    await btn('Cpu','below_normal').click();
    assert.deepEqual(await selected('Cpu'),['normal']);
    assert.equal(await by(group('Cpu')).getAttribute('aria-busy'),'true');
    assert.ok(await by('#saveInstance').isDisabled());
    await btn('Cpu','high').evaluate(el => el.click());
    assert.equal(await writes(),5);
    await btn('Io','1').click();
    assert.equal(await writes(),6);
    await page.evaluate(() => { window.holdRead = true; readback.ioPriority = 1; });
    await reply({ok:true},1);
    assert.equal(await by(group('Cpu')).getAttribute('aria-busy'),'true');
    await page.evaluate(() => { readback.priorityName = '高于标准'; });
    await reply({ok:true});
    assert.deepEqual(await selected('Cpu'),[],'neither a requested nor a pre-write level is a reading');
    assert.match(await by(group('Cpu')).innerText(),/待核实.*上次 标准/);
    assert.ok(await by('#saveInstance').isDisabled());
    // The newest read wins even if the first write's inspection arrives last.
    await reply(null,1);
    await ready();
    await reply(null);
    assert.deepEqual(await selected('Cpu'),['above_normal']);
    assert.deepEqual(await selected('Io'),['1']);
    assert.ok(await by('#saveInstance').isEnabled());
    assert.equal(await by(group('Io') + ' :focus').count(),1);
    await page.evaluate(() => { window.holdRead = false; });

    await btn('Gpu','5').click();
    assert.equal(await writes(),6,'confirmation cannot send a write');
    await by(group('Gpu')).getByRole('button',{name:'取消'}).click();
    assert.deepEqual(await selected('Gpu'),['2']);
    await btn('Gpu','3').click();
    await page.keyboard.press('Escape');
    await open();
    await btn('Gpu','1').click();
    await reply({ok:true,data:{previousPriority:2,priority:3}});
    assert.equal(await by(group('Gpu')).getAttribute('aria-busy'),'true');
    await reply(failure);
    await page.click('#btnRefreshDrawer');
    await ready();
    assert.equal(await by(group('Gpu')).getByText(/恢复至原档位/).count(),0);
    assert.deepEqual(await selected('Gpu'),['2']);

    await btn('Gpu','3').click();
    await page.evaluate(() => {readback.gpuPriority = 3;});
    await reply({ok:true,data:{previousPriority:2,priority:3}});
    await ready();
    assert.deepEqual(await selected('Gpu'),['3']);
    await by(group('Gpu')).getByText(/恢复至原档位/).click();
    await page.evaluate(() => {readback.gpuPriority = 2;});
    await by('#btnRefreshDrawer').focus();
    await reply({ok:true,data:{previousPriority:3,priority:2}});
    await ready();
    assert.equal(await by('#btnRefreshDrawer:focus').count(),1);
    assert.equal(await by(group('Gpu')).getByText(/恢复至原档位/).count(),0);
    assert.deepEqual(await selected('Gpu'),['2']);
    await page.evaluate(() => {
      readback.activeWatchdogIo = {originalIoPriority:2,appliedIoPriority:1};
      readback.gpuPriority = 5;
      const data = {config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[]},summary:{}};
      fixture['governance.getState'] = {data};
      pushFrame(data,'governance.changed');
    });
    await page.click('#btnRefreshDrawer');
    await ready();
    await btn('Io','2').click();
    const undo = by(group('Io')).getByRole('button',{name:'立即恢复'});
    assert.ok(await undo.evaluate(el => el.disabled));
    await undo.evaluate(el => el.click());
    assert.equal(await page.evaluate(() => sent.some(m => m.cmd === 'governance.restoreProBalanceNow')),false);
    await reply(failure);
    assert.ok(await undo.isEnabled());
    // A missing Watchdog lease is not an exited process. It may have
    // expired while the drawer was open. Recheck even when restore fails.
    for (const result of [{ok:false,errorCode:'NOT_FOUND'},{ok:true}]) {
      await page.evaluate(() => { window.holdRead = true; });
      await undo.click();
      assert.ok(await undo.isDisabled());
      await reply(result);
      assert.deepEqual(await selected('Io'),[]);
      assert.ok(await by('#saveInstance').isDisabled());
      await reply({ok:false,errorCode:'TIMEOUT'});
      await ready();
      assert.deepEqual(await selected('Io'),[]);
      assert.match(await by(group('Io')).innerText(),/待核实/);
      await page.evaluate(() => { window.holdRead = false; });
      await page.click('#btnRefreshDrawer');
      await ready();
      assert.deepEqual(await selected('Io'),['1'],'use the readback even if it differs from the requested restore');
      assert.ok(await undo.isEnabled());
    }
    await btn('Cpu','high').click();
    await page.evaluate(() => pushFrame({...sample,processes:[{...sample.processes[0],isSuspended:true}]}));
    await reply(failure);
    assert.equal(await by(group('Cpu') + ' [data-segment][tabindex="0"]').count(),1);

    // A stale inspection cannot discard the recovery entry. Restoring 5
    // from a lower level needs exactly the same explicit confirmation.
    await btn('Gpu','3').click();
    await page.evaluate(() => { window.holdRead = true; readback.gpuPriority = 3; });
    await reply({ok:true,data:{previousPriority:5,priority:3}});
    const restore = by(group('Gpu')).getByText(/恢复至原档位/);
    assert.ok(await restore.isDisabled());
    await reply(null);
    await ready();
    await page.evaluate(() => {window.holdRead = false;});
    const before = await writes();
    await restore.click();
    assert.equal(await writes(),before);
    await page.keyboard.press('Escape');
    assert.equal(await by('#inspectorDrawer.open').count(),1);
    assert.equal(await by(group('Gpu') + ' [role=alertdialog]').count(),0);
    assert.ok(await restore.evaluate(el => el === document.activeElement));
    await restore.click();
    assert.equal(await writes(),before);
    await by(group('Gpu')).getByRole('button',{name:'确认设为实时'}).click();
    const request = await page.evaluate(() => sent.filter(m => m.cmd === 'process.setGpuPriority').at(-1).payload);
    assert.equal(request.priority,5);
    assert.equal(request.confirmedRealtime,true);
    await reply(failure);
    assert.equal(await restore.count(),1);

    // A confirmed external change retires a restore operation permanently.
    for (const priority of [2,3]) {
      await page.evaluate(v => { readback.gpuPriority = v; },priority);
      await by('#btnRefreshDrawer').click();
      await ready();
      assert.equal(await restore.count(),0);
    }

    // A downgrade from 2 to 3 is still a real change, even if 4 was requested.
    await page.evaluate(() => {readback.gpuPriority = 2;});
    await by('#btnRefreshDrawer').click();
    await ready();
    await btn('Gpu','4').click();
    await page.evaluate(() => {readback.gpuPriority = 3;});
    await reply({ok:true,data:{previousPriority:2,priority:3,requestedPriority:4,downgraded:true,readbackVerified:true}});
    await ready();
    assert.match(await restore.innerText(),/2 正常/);
    assert.deepEqual(await selected('Gpu'),['3']);

    const reads = () => page.evaluate(() => sent.filter(m => m.cmd === 'process.inspect').length);
    const timeout = {ok:false,errorCode:'TIMEOUT',message:'超时'};
    for (const [result, readError] of [
      [{ok:false,errorCode:'READBACK_UNVERIFIED',data:{previousPriority:3,priority:null,readbackVerified:false}},timeout],
      [timeout,failure],
      [{ok:true,data:{previousPriority:3,priority:1,readbackVerified:true}},timeout]
    ]) {
      const verified = result.ok;
      const nWrites = await writes(), nReads = await reads();
      await page.evaluate(() => { window.holdRead = true; });
      await btn('Gpu','1').focus();
      await page.keyboard.press('Space');
      await reply(result);
      assert.equal(await reads(),nReads+1,'exactly one readback');
      assert.deepEqual(await selected('Gpu'),verified ? ['1'] : []);
      assert.ok(await by('#saveInstance').isDisabled());
      await reply(readError);
      await ready();
      assert.equal(await writes(),nWrites+1,'never retry a write');
      assert.equal(await reads(),nReads+1);
      assert.equal(await by('#copyScheduling:focus').count(),1);
      assert.ok(await by('#actKill').isDisabled());
      assert.ok(await by('#saveInstance').isDisabled());
      assert.match(await by('#drawerBody').innerText(),/上次读数/);
      await by('#copyScheduling').click();
      const text = await page.evaluate(() => copied);
      assert.match(text,/上次读数/);
      assert.match(text,/CPU 优先级：高于标准/);
      assert.match(text,verified ? /GPU 调度优先级：1 低于正常/ : /GPU 调度优先级：待核实 · 上次 3 高于正常/);
      await page.evaluate(() => { window.holdRead = false; });
      await by('#btnRefreshDrawer').click();
      await ready();
      assert.ok(await by('#saveInstance').isEnabled());
      assert.deepEqual(await selected('Gpu'),['3']);
    }

    // Unlike access denial, PID reuse invalidates all writes from this row.
    await btn('Cpu','normal').click();
    await reply({ok:false,errorCode:'PID_REUSED',message:'进程号已被复用'});
    assert.ok(await by('#saveInstance').isDisabled());
    assert.ok(await by('#actKill').isDisabled());
    assert.match(await by('#drawerBody').innerText(),/PID 已复用/);
    assert.match(await by(group('Cpu')).innerText(),/高于标准/);
    assert.equal(await by('#drawerPriorityCard [data-segment]:enabled').count(),0);
    assert.ok(await by('#copyScheduling').isEnabled());
    assert.equal(await by('#copyScheduling:focus').count(),1);
    assert.equal(await page.evaluate(() => held.length),0);
    assert.deepEqual(errors,[]);
    console.log('Priority groups: refused, pending, reverse completion, readback, focus, confirm, reopened and restored passed');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
