// Real drawer and palette, synthetic process identities. Never click operation buttons.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

const target = { pid:567, createTime:'133456789012345679', name:'Synthetic.exe' };

async function trayFromAnotherPage(page, mode) {
  await page.evaluate(mode => {
    if (mode === 'exited') sample.processes[0].rowState = 'grace_exited';
    document.querySelector('[data-view="about"]').click();
  }, mode);
  await page.waitForSelector('#view-about.active');
  const result = await page.evaluate(async mode => {
    const proc = sample.processes[0];
    fixture['process.inspect'] = {data:{...proc}};
    sent.length = 0;
    pushMessage({type:'focusProcess', pid:proc.pid,
      createTime:mode === 'uncertain' ? Number.MAX_SAFE_INTEGER + 1 : proc.createTime});
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    return {
      page:document.querySelector('.view-section.active').id,
      views:sent.filter(m => m.cmd === 'view.state').map(m => [m.payload.activeView, m.payload.selectedKey || '']),
      inspected:sent.filter(m => m.cmd === 'process.inspect').length,
      open:inspectorDrawer.classList.contains('open')
    };
  }, mode);
  const skip = mode === 'uncertain', open = mode === 'live';
  assert.deepEqual(result, {page:skip ? 'view-about' : 'view-overview',
    views:skip ? [] : [['overview', open ? '567:123' : '']], inspected:open ? 1 : 0, open});
}

async function traySelectionRace(page) {
  await page.evaluate(() => {
    const p = sample.processes[0];
    sample.processes.push({...p,pid:577,key:'577:321',createTime:'321',name:'Gone.exe',rowState:'grace_exited'});
    fixture['process.inspect'] = {data:{...p,readReason:'ok'}};
    pushFrame(sample);
  });
  await page.click('#procTableBody tr[data-key="567:123"]');
  await page.click('#dtabNet');
  const heading = await page.locator('#drawerProcName').innerText();
  await page.evaluate(() => {
    sent.length = 0;
    pushMessage({type:'focusProcess',pid:577,createTime:'321'});
  });
  await page.locator('.lx-toast__message').filter({hasText:'已退出'}).waitFor();
  assert.equal(await page.locator('#drawerProcName').innerText(),heading);
  assert.equal(await page.locator('#dtabNet').getAttribute('aria-selected'),'true');
  await page.click('#btnRefreshDrawer');
  await page.waitForSelector('#drawerBody[aria-busy=false]');
  assert.equal(await page.locator('#dNetCadence').count(),1, 'still subscribed after refused selection');
  assert.deepEqual(await page.evaluate(() => sent.filter(m => m.cmd === 'process.inspect')
    .map(m => [m.payload.pid,m.payload.createTime])),[[567,'123']]);
  await page.evaluate(() => pushMessage({type:'focusProcess',pid:0,createTime:'0'}));
  await page.locator('.lx-toast__message').filter({hasText:'PID 0'}).waitFor();
  assert.equal(await page.locator('#dNetCadence').count(),1);
  await page.keyboard.press('Escape');
  await page.waitForSelector('#inspectorDrawer:not(.open)',{state:'attached'});
}

async function lateProjection(page, riskLevel) {
  await page.evaluate(({target, riskLevel}) => {
    const row = {...sample.processes[0], ...target, riskLevel, key:target.pid + ':' + target.createTime,
      isSelfOrOwned:riskLevel === 'L3', isCritical:false, isSuspended:false, isEcoMode:false,
      threads:27, cpuPct:12, privateWsMb:225};
    // Current table contains the same PID with a different creation time.
    fixture['process.search'] = {data:[{...target, cpuPct:12, privateWsMb:225}]};
    const pending = window.heldViews = [];
    const original = chrome.webview.postMessage;
    chrome.webview.postMessage = message => {
      const {cmd, reqId, payload} = message;
      if (cmd === 'process.inspect') {
        sent.push({cmd, payload});
        // A missed inspection must not turn a protected projection into an ordinary row.
        const result = riskLevel === 'L3' ? {ok:false, errorCode:'TIMEOUT'} :
          {ok:true, data:{...target, riskLevel, isCritical:false}};
        queueMicrotask(() => pushMessage({type:'reply', reqId, ...result}));
      } else if ((cmd === 'view.state' && payload.selectedKey === row.key) ||
          (cmd === 'process.select' && payload.key === row.key)) {
        sent.push({cmd, payload});
        pending.push(() => pushMessage({type:'reply', reqId, ok:true,
          data:{...sample, processes:[], selectedProcess:row}}));
      } else original(message);
    };
  }, {target, riskLevel});
  await page.keyboard.press('Control+k');
  await page.fill('#cmdInput', target.name);
  await page.locator('#cmdList [data-process=instance]').click();
  await page.waitForFunction(() => heldViews.length > 0);
  // Any earlier inspection reply has settled; only the selection and projection are held.
  const early = await page.locator('#drawerBody :is(#actKill,#actKillTree,#actSuspend):enabled').count();
  await page.evaluate(() => heldViews.splice(0).forEach(reply => reply()));
  await page.waitForFunction(() => drawerProcSub.textContent.includes('27 线程'));
  const actual = await page.evaluate(() => ({
    risk:drawerRiskTag.textContent,
    buttons:['actKill','actKillTree'].map(id => {
      const button = document.getElementById(id);
      return button?.disabled ? 'disabled' : button?.classList.contains('hold-btn') ? 'hold' : 'plain';
    }),
    inspected:sent.filter(m => m.cmd === 'process.inspect').map(m => [m.payload.pid, m.payload.createTime])
  }));
  const expected = riskLevel === 'L3' ? 'disabled' : 'hold';
  assert.deepEqual({early, ...actual}, {early:0, risk:riskLevel, buttons:[expected, expected],
    inspected:[[target.pid, target.createTime]]});
}

async function detailWithoutProjection(page) {
  for (const [riskLevel, isSelfOrOwned, expected] of [[null,null,'未核实'],['L0',null,'未核实'],
      ['L3',true,'L3'],['L0',true,'L3']]) {
    await page.evaluate(({target,riskLevel,isSelfOrOwned})=>{
      const row = {...target,name:'msedgewebview2.exe'};
      fixture['process.search'] = {data:[row]};
      fixture['process.inspect'] = {data:{...row,riskLevel,isSelfOrOwned,isCritical:false,readReason:'ok',
        priorityName:'正常', affinityMask:'1',systemAffinityMask:'3',gpuPriorityReadOnly:true}};
    },{target,riskLevel,isSelfOrOwned});
    await page.keyboard.press('Control+k');
    await page.fill('#cmdInput','msedgewebview2.exe');
    await page.locator('#cmdList [data-process=instance]').click();
    const notice = page.locator('.inspect-readonly-note');
    await notice.waitFor();
    assert.match(await notice.innerText(),isSelfOrOwned ? /自身进程受保护/ : /尚未核实/);
    assert.ok(await page.locator('#drawerRiskTag').isHidden());
    assert.match(await page.locator('#drawerCpuPrioGroup').innerText(),/正常/);
    assert.equal(await page.locator('#drawerBody :is(#actKill,#actSuspend,[data-segment]):enabled').count(),0);
    await page.click('#dtabDiag');
    assert.match(await page.locator('#drawerBody').innerText(),new RegExp(expected+' · 否'));
    await page.click('#dtabOverview');
    await page.keyboard.press('Escape');
    await page.waitForSelector('#inspectorDrawer.open',{state:'detached'});
  }
}

async function trayPauseDuringReplay(page) {
  await page.locator('#historyPeak').click();
  await page.waitForSelector('#appShell[data-stream-mode=replay]');
  const hints = await page.evaluate(() => [
    {type:'telemetry.paused', isPaused:true},
    {type:'settings.externalChanged', isPaused:false, settings:{}},
    {type:'lifecycle', state:'active', isPaused:true}
  ].map(message => {
    pushMessage(message);
    return [appShell.dataset.streamMode, timelineHint.textContent];
  }));
  await page.keyboard.press('Escape');
  await page.waitForSelector('#appShell[data-stream-mode=paused]');
  assert.deepEqual(hints, [['replay','Esc 回到暂停'], ['replay','Esc 退出回放'], ['replay','Esc 回到暂停']]);
}

async function hudDuringReplay(page, paused = false) {
  await page.locator('#procSearch').fill('Example');
  await page.waitForFunction(() => sent.some(m => m.cmd === 'view.state' && m.payload.search === 'Example'));
  await page.locator('#historyPeak').click();
  await page.waitForSelector('#appShell[data-stream-mode=replay]');
  if (paused) {
    await page.evaluate(() => pushMessage({type:'telemetry.paused', isPaused:true}));
    await page.keyboard.press('Control+k');
    await page.waitForSelector('#cmdModal[open]');
  } else {
    await page.locator('#btnReview').click();
    await page.waitForSelector('#reviewDialog[open]');
  }
  await page.evaluate(({target, paused}) => {
    const live = {...sample.processes[0], ...target, key:target.pid + ':' + target.createTime};
    sample.processes = [];
    sample.selectedProcess = live;
    fixture['process.inspect'] = {data:target};
    if (paused) {
      // A real pair of HUD requests arrives in separate tasks. Hold the first
      // exit-replay response until the newer target is already on screen.
      const original = chrome.webview.postMessage;
      chrome.webview.postMessage = message => {
        const {cmd, reqId, payload} = message;
        if (cmd !== 'view.state' || payload.replayOffsetSec !== 0) return original(message);
        chrome.webview.postMessage = original;
        sent.push({cmd, payload});
        window.finishOlderTarget = () => pushMessage({type:'reply', reqId, ok:true,
          data:{...sample, selectedProcess:{...live, pid:568, createTime:'133456789012345690',
            key:'568:133456789012345690', name:'Previous.exe'}}});
      };
      pushMessage({type:'focusProcess', pid:568, createTime:'133456789012345690'});
    }
  }, {target, paused});
  if (paused) await page.waitForFunction(() => !!window.finishOlderTarget);
  await page.evaluate(target => pushMessage({type:'focusProcess', pid:target.pid, createTime:target.createTime}), target);
  await page.waitForSelector('#inspectorDrawer.open', {state:'attached'});
  if (paused) await page.evaluate(() => finishOlderTarget());
  const state = await page.evaluate(() => ({
    modal:reviewDialog.open || cmdModal.open, mode:appShell.dataset.streamMode, filter:procSearch.value,
    name:drawerProcName.textContent,
    inspected:sent.filter(m => m.cmd === 'process.inspect').map(m => [m.payload.pid, m.payload.createTime])
  }));
  assert.deepEqual(state, {modal:false, mode:paused ? 'paused' : 'live', filter:'Example', name:target.name,
    inspected:[[target.pid, target.createTime]]});
}

(async () => {
  const browser = await chromium.launch({headless:true, executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    for (const [name, run] of [
      ...['live','exited','uncertain'].map(m => ['tray from another page: ' + m, page => trayFromAnotherPage(page, m)]),
      ['rejected tray target keeps previous tab',traySelectionRace],
      ['late L2 projection', page => lateProjection(page, 'L2')],
      ['late protected projection', page => lateProjection(page, 'L3')],
      ['readable details with missing same-lifetime snapshot', detailWithoutProjection],
      ['tray pause hints without leaving replay', trayPauseDuringReplay],
      ['HUD target during replay and review', hudDuringReplay],
      ['latest HUD target during paused replay and quick find', page => hudDuringReplay(page, true)]
    ]) {
      const page = await browser.newPage({viewport:{width:960,height:640}});
      page.setDefaultTimeout(3500);
      const errors = [];
      page.on('pageerror', error => errors.push(error.message));
      try {
        await loadUI(page, true);
        await run(page);
        assert.deepEqual(errors, []);
        assert.deepEqual(await page.evaluate(() => sent.filter(m =>
          m.cmd.startsWith('process.') && !['process.search','process.select','process.inspect'].includes(m.cmd))), []);
        console.log('PASS:', name);
      } catch (error) {
        console.error('FAIL:', name, error.stack, errors);
        process.exitCode = 1;
      } finally { await page.close(); }
    }
  } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode = 1;});
