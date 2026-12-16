// Real inspector, no native bridge, process access, clipboard or user settings.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright');

async function checkHandoff(browser, reused) {
  const page = await browser.newPage({viewport:{width:960,height:640},reducedMotion:'reduce'});
  page.setDefaultTimeout(4000);
  try {
    const data = require('../scripts/capture-previews.cjs').studio('light');
    const proc = data.sample.processes[0];
    const ct = reused ? String(BigInt(proc.createTime) - 1n) : proc.createTime;
    data.ready.isElevated = true;
    data.ready.handoffContext = {
      fromHandoff:true, activeView:'overview', selectedPid:proc.pid, selectedCreateTime:ct, drawerTab:'files',
      highlightTarget:{kind:'process', id:String(proc.pid), label:'legacy-target.exe'}
    };
    await require('./ui-fixture.cjs')(page,false,true,false,data);
    await page.waitForFunction(() => sent.some(m => m.cmd==='process.inspect'));
    await page.evaluate(() => new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
    const result = await page.evaluate(()=>({
      requests:sent.filter(m=>m.cmd.startsWith('process.') || m.cmd==='app.relaunchElevated')
        .map(m=>[m.cmd,m.payload.pid,m.payload.createTime]),
      highlights:[...procTableBody.querySelectorAll('tr.handoff-highlight')].map(el=>el.dataset.key),
      toasts:toastStack.innerText
    }));
    assert.deepEqual(result.requests,[['process.inspect',proc.pid,ct]]);
    assert.deepEqual(result.highlights,reused ? [] : [proc.key]);
    assert.doesNotMatch(result.toasts,/已为您定位|请继续操作/);
    assert.equal(await page.locator('#dtabFiles').getAttribute('aria-selected'),'true');
  } finally { await page.close(); }
}

// A protected process is still an observation target. The fixture acknowledges
// only an explicit switch request, and simulates cancellation without a UAC call.
async function checkReadAccess(browser, tab, account, readReason = 'ok') {
  const page = await browser.newPage({viewport:{width:744,height:520},reducedMotion:'reduce'});
  const errors = [];
  page.on('pageerror', err => errors.push(err.message));
  page.setDefaultTimeout(4000);
  try {
    const data = require('../scripts/capture-previews.cjs').studio('light');
    const p = Object.assign(data.sample.processes[0], {name:'dwm.exe', riskLevel:'L3', isSelfOrOwned:false});
    data.ready.isElevated = data.sample.network.isElevated = account === 'admin';
    data.ready.elevationCapability = account === 'standard' ? 'standard_user_no_auto_elevate' : 'can_elevate_same_user';
    data.ready.perProcessNetStatus = data.sample.network.perProcessNetStatus = 'elevation_required';
    await require('./ui-fixture.cjs')(page,false,true,false,data);
    await page.evaluate(({p,readReason})=>{
      fixture['process.inspect']={data:{...p,readReason,isWindowsProtected:true,commandLineDenyReason:'access_denied'}};
      const send=chrome.webview.postMessage;
      chrome.webview.postMessage = msg => {
        if (msg.cmd !== 'app.relaunchElevated') return send(msg);
        sent.push(msg);
        window.cancelElevation=(errorCode='UAC_CANCELLED')=>pushMessage({type:'reply',reqId:msg.reqId,ok:false,errorCode});
      };
    },{p,readReason});
    const sentSwitches=()=>page.evaluate(()=>sent.filter(m=>m.cmd==='app.relaunchElevated').map(m=>m.payload));
    const files = tab === 'files';
    const tabId = files ? '#dtabFiles' : '#dtabNet';
    const notice = files ? '#drawerCmdElevateBar' : '#drawerNetReason';
    const btn=page.locator(files ? '#btnDrawerCmdElev' : '#btnDrawerNetElev');
    await page.click('#procTableBody tr[data-key="' + p.key + '"]');
    await page.locator('#inspectorDrawer.open #drawerBody[aria-busy=false]').waitFor();
    assert.equal(await page.locator('#actKill').isEnabled(),false);
    await page.click(tabId);
    assert.deepEqual(await sentSwitches(),[]);
    if (files) assert.ok(await page.locator('#btnCopyCmd').isDisabled());
    if (account === 'admin') {
      assert.ok(await btn.isHidden());
      assert.match(await page.innerText('#drawerBody'), /管理员权限.+拒绝/);
    } else if (account === 'standard') {
      assert.ok(await btn.isHidden());
      assert.match(await page.innerText(notice), /标准账户/);
    } else {
      assert.ok(await btn.isVisible());
      if (files) {
        await page.click('#btnRefreshDrawer');
        await page.locator('#drawerBody[aria-busy=false]').waitFor();
        assert.ok(await btn.isVisible(), 'refresh lost same-instance denial');
      }
      await btn.scrollIntoViewIfNeeded();
      assert.ok(await btn.evaluate(el=>{
        const r = el.getBoundingClientRect();
        return el.scrollWidth <= el.clientWidth && el.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2));
      }));
      await btn.press('Enter');
      await page.waitForFunction(()=>!!window.cancelElevation);
      assert.ok(await btn.isDisabled());
      assert.equal(await btn.getAttribute('aria-busy'),'true');
      assert.ok(await btn.evaluate(el=>el===document.activeElement),'lost keyboard focus during authorization');
      await page.keyboard.press('Enter');
      const requests=await sentSwitches();
      assert.equal(requests.length,1);
      const {selectedPid,selectedCreateTime,drawerTab}=requests[0];
      assert.deepEqual([selectedPid,selectedCreateTime,drawerTab],[p.pid,p.createTime,tab]);
      assert.equal('commandLine' in requests[0],false);
      if (account === 'rejected') {
        await page.evaluate(()=>cancelElevation('STANDARD_USER_NOT_SUPPORTED'));
        await page.locator(notice).filter({hasText:'标准账户'}).waitFor();
        assert.ok(await btn.isHidden());
        assert.ok(await page.locator(tabId).evaluate(el=>el===document.activeElement));
        assert.deepEqual(errors,[]);
        return;
      }
      await page.evaluate(()=>cancelElevation());
      await btn.and(page.locator('[aria-busy="false"]')).waitFor();
      assert.equal(await btn.getAttribute('aria-busy'),'false');
      assert.ok(await btn.evaluate(el=>el===document.activeElement),'cancel lost focus');
      await page.click('#dtabOverview');
      assert.ok(await page.locator('#actKill').isDisabled());
      await page.evaluate(p=>{
        fixture['process.inspect']={data:{...p,readReason:'ok',isSelfOrOwned:true,commandLineDenyReason:'access_denied'}};
      },p);
      await page.click('#btnRefreshDrawer');
      await page.locator('#drawerBody[aria-busy=false]').waitFor();
      await page.click(tabId);
      assert.ok(await btn.isHidden());
      assert.match(await page.innerText(notice), /重启/);
      assert.equal((await sentSwitches()).length,1);
    }
    assert.deepEqual(errors,[]);
  } finally { await page.close(); }
}

async function staleFiles(browser, admin) {
  const page = await browser.newPage({viewport:{width:744,height:520},reducedMotion:'reduce'});
  const errors = [];
  page.on('pageerror', err => errors.push(err.message));
  page.setDefaultTimeout(3000);
  try {
    const data = require('../scripts/capture-previews.cjs').studio('dark');
    const p = Object.assign(data.sample.processes[0], {name:'dwm.exe',riskLevel:'L3',isSelfOrOwned:false});
    data.ready.isElevated = data.sample.network.isElevated = admin;
    data.ready.elevationCapability = 'can_elevate_same_user';
    const ok = {data:{...p,commandLine:'example /title',commandLineDenyReason:'none',readReason:'ok',services:['Mock']}};
    const denied = {data:{...p,commandLineDenyReason:'access_denied',readReason:'access_denied'}};
    await require('./ui-fixture.cjs')(page,false,true,false,data);
    const reply = r => page.evaluate(r => { fixture['process.inspect'] = r; },r);
    const refresh = async r => {
      await reply(r);
      await page.click('#btnRefreshDrawer');
      await page.waitForSelector('#drawerBody[aria-busy=false]');
    };
    await reply(ok);
    await page.click('#procTableBody tr[data-key="' + p.key + '"]');
    await page.click('#dtabFiles');
    const note = page.locator('#drawerReadStatus');
    const retry = page.locator('#btnDrawerCmdElev');
    const value = page.locator('.code-box').filter({hasText:'example /title'});
    await refresh(denied);
    assert.equal(await value.count(),1);
    assert.ok(await note.isVisible(), 'stale file values need a visible notice');
    assert.match(await note.innerText(),/拒绝|权限不足/);
    assert.match(await note.innerText(),/上次/);
    assert.equal(await retry.isVisible(),!admin);
    for (const key of ['Svc','Diag','Overview','Affinity','Net','Files']) {
      await page.click('#dtab'+key);
      assert.ok(await note.isVisible(), key);
      if (key === 'Overview' || key === 'Affinity') {
        await page.click(key === 'Overview' ? '#copyScheduling' : '#copyAffinity');
        assert.match(await page.evaluate(() => copied), /上次/);
      }
    }
    await page.click('#btnCopyCmd');
    assert.equal(await page.evaluate(() => copied), 'example /title');
    await refresh({ok:false,errorCode:'TIMEOUT'});
    assert.match(await note.innerText(),/超时.*上次/);
    assert.equal(await value.count(),1);
    assert.ok(await retry.isHidden(), 'timeout is not a request for more privileges');
    await refresh({data:{...ok.data,commandLine:''}});
    assert.ok(await note.isHidden());
    assert.match(await page.innerText('#drawerBody'),/命令行为空/);
    await refresh(denied);
    assert.match(await note.innerText(),/上次/);
    assert.equal(await retry.isVisible(),!admin);
    await refresh(ok);
    assert.ok(await note.isHidden());
    assert.ok(await retry.isHidden());
    assert.equal(await value.count(),1);
    assert.deepEqual(errors,[]);
  } finally { await page.close(); }
}

async function pendingOwnership(browser, name) {
  const page = await browser.newPage({viewport:{width:744,height:520},reducedMotion:'reduce'});
  const errors = [];
  page.on('pageerror', err => errors.push(err.message));
  page.setDefaultTimeout(3000);
  try {
    await require('./ui-fixture.cjs')(page,false,true,false);
    const p = {pid:750,createTime:'133456789012345789',name};
    await page.evaluate(p => {
      fixture['process.inspect']={data:{...p,readReason:'ok',isSelfOrOwned:null,commandLineDenyReason:'access_denied'}};
      pushMessage({type:'focusProcess',pid:p.pid,createTime:p.createTime});
    },p);
    await page.waitForSelector('#drawerPriorityCard');
    await page.click('#dtabNet');
    const net=page.locator('#btnDrawerNetElev'), files=page.locator('#btnDrawerCmdElev');
    assert.ok(await net.isHidden(),name);
    for (const isPaused of [true,false]) {
      await page.evaluate(isPaused=>pushMessage({type:'telemetry.paused',isPaused}),isPaused);
      assert.ok(await net.isHidden(),name+' after pause');
    }
    await page.click('#dtabFiles');
    assert.ok(await files.isHidden());
    assert.match(await page.innerText('#drawerCmdElevateBar'),/自身|归属/);
    for (const own of [false,true]) {
      await page.evaluate(({p,own}) => {
        sample.selectedProcess = {...sample.processes[0],...p,key:p.pid+':'+p.createTime,isSelfOrOwned:own};
        pushFrame({...sample,frameSeq:own ? 23 : 22});
      }, {p,own});
      assert.equal(await files.isVisible(),!own);
      await page.click('#dtabNet');
      assert.equal(await net.isVisible(),!own);
      await page.click('#dtabFiles');
    }
    assert.deepEqual(await page.evaluate(()=>sent.filter(m=>m.cmd==='app.relaunchElevated')),[]);
    assert.deepEqual(errors,[]);
  } finally { await page.close(); }
}

(async () => {
  const browser = await chromium.launch({
    executablePath:process.env.CHROMIUM, ignoreDefaultArgs:['--hide-scrollbars'], args:['--disable-gpu']
  });
  try {
    for (const admin of [false,true]) await staleFiles(browser,admin);
    for (const name of ['msedgewebview2.exe','CoreSpec.exe']) await pendingOwnership(browser,name);
    await checkHandoff(browser,false);
    await checkHandoff(browser,true);
    for (const tab of ['net','files']) {
      for (const account of ['canSwitch','standard','rejected']) await checkReadAccess(browser,tab,account);
    }
    await checkReadAccess(browser,'files','admin');
    await checkReadAccess(browser,'files','canSwitch','access_denied');
    const page = await browser.newPage({viewport:{width:1280,height:800},deviceScaleFactor:1.25,reducedMotion:'reduce'});
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    page.setDefaultTimeout(4000);
    await require('./ui-fixture.cjs')(page,true,true,false);
    const by = s => page.locator(s);
    const text = s => by(s).innerText();
    const click = s => by(s).click();
    const key = k => page.keyboard.press(k);
    const ready = () => by('#inspectorDrawer.open #drawerBody[aria-busy="false"]').waitFor();
    const shot = async name => {
      const dir = process.env.CORE_READONLY_EVIDENCE;
      if (!dir) return;
      fs.mkdirSync(dir,{recursive:true});
      await by("#toastStack .lx-toast").last().waitFor({ state:"detached", timeout:6000 });
      await page.screenshot({path:path.join(dir,name + '.png')});
    };
    const protectedActions = async () => {
      for (const id of ['actKill','actKillTree','actTrim','actEco','actSuspend','saveInstance','newPathRule','actBoost'])
        assert.ok(await by('#'+id).isDisabled(),id);
      assert.equal(await by('#drawerPriorityCard [data-segment]:enabled').count(),0);
    };
    await page.evaluate(() => {
      const proc = Object.assign(sample.processes[0], {name:'dwm.exe',riskLevel:'L3',isEcoMode:true,basePriority:13});
      window.detail = {...proc,readReason:'ok',isCritical:true,priorityName:'高',ioPriority:0,memoryPriority:5,
        gpuPriority:0,gpuPriorityReadOnly:true,gpuPrioritySupported:true,gpuPriorityReason:'ok',
        isEcoMode:false,priorityBoostDisabled:false,affinityMask:'5',systemAffinityMask:'15',
        defaultCpuSetIds:[200,203],commandLineDenyReason:'access_denied',services:[]};
      fixture['process.inspect']={data:detail};
      sample.gpu = {enabled:true,available:true,sampledAtMs:1000,
        devices:[{name:'Studio',id:'A',utilizationPct:36,engines:[{type:'3D',utilPct:36}]}],
        processes:[{...proc,deviceId:'A',utilPct:36,primaryEngine:'3D',dedicatedMb:64,sharedMb:4}]};
      sample.network.connections = ['123','0','123','123'].map((createTime,i) => ({pid:567,createTime,processName:proc.name,
        protocol:'TCP',domain:'WAN',state:'Established',localAddress:'127.0.0.1',remoteAddress:'192.0.2.8',
        remotePort:443,localPort:4870+i}));
      pushFrame(sample);
    });
    const row = '#procTableBody tr[data-key="567:123"]';
    await click(row);
    await ready();
    await protectedActions();
    assert.match(await text('#drawerCpuPrioGroup'),/高/);
    assert.match(await text('#drawerIoPrioGroup'),/0 /);
    assert.match(await text('#drawerMemPrioGroup'),/5 /);
    assert.match(await text('#drawerGpuPrioGroup'),/0 /);
    assert.match(await text('.inspect-modes'),/效率模式 · 已关闭[\s\S]*动态优先级提升 · 已开启/);
    await shot('01-调度读数');
    await click('#copyScheduling');
    assert.match(await page.evaluate(()=>copied),/GPU 调度优先级：0 /);
    await click('#dtabAffinity');
    for (const [scope,labels] of [['#softSets',['0:0','0:3']],['#affGrid',['0:0','0:2']]]) {
      assert.deepEqual(await by(scope+' [aria-pressed=true]').evaluateAll(els=>els.map(el=>el.dataset.coreKey)),labels);
      assert.equal(await by(scope+' .core-check:enabled').count(),0);
      assert.equal(await by(scope+' [aria-pressed=true]').first().evaluate(el=>getComputedStyle(el).opacity),'1');
    }
    await shot('02-已选核心');
    await click('#copyAffinity');
    assert.match(await page.evaluate(()=>copied),/200, 203[\s\S]*0x5/);
    await click('#dtabFiles');
    assert.match(await text('#drawerBody'),/权限/);
    assert.ok(await by('#btnDrawerCmdElev').isVisible());
    await key('Escape');
    await click('#btnTopViewMenu');
    await by('.portal-menu-item').filter({hasText:'铂白浅色'}).last().click();
    await page.setViewportSize({width:744,height:520});
    await click('[data-view=hardware]');
    await click('#hwGpuContainer .gpu-ov-proc-row');
    await ready();
    await protectedActions();
    await key('Escape');
    await click('button[data-hw-tab=gpu]');
    const gpu = '#hwGpuDetailHost button.gpu-proc-readonly';
    assert.equal(await text(gpu),'查看');
    await by(gpu).press('Enter');
    await ready();
    await by('#drawerGpuPrioGroup:focus').waitFor();
    await shot('03-显卡只读');
    await key('Escape');
    await by(gpu+':focus').waitFor();
    await click('[data-view=network]');
    const conn = by('#netConnTableBody tr').filter({hasText:'4870'});
    const stop = by('#netConnTableBody tr[tabindex="0"]');
    assert.equal(await stop.count(),1);
    await stop.focus();
    await key('Home');
    const first = await stop.innerText();
    await key('ArrowDown');
    assert.notEqual(await stop.innerText(),first);
    assert.doesNotMatch(await stop.innerText(),/4871/);
    await key('ArrowUp');
    assert.equal(await stop.innerText(),first);
    await key('End');
    assert.notEqual(await stop.innerText(),first);
    await key('Tab');
    assert.equal(await by('#netConnTableBody tr:focus').count(),0);
    await conn.press('Enter');
    await ready();
    await click('#dtabNet');
    assert.ok(await by('#btnDrawerNetElev').isVisible());
    assert.match(await text('#drawerNetReason'),/单进程网速/);
    await click('#dtabOverview');
    const update = async patch => {
      await page.evaluate(patch=> {fixture['process.inspect']={data:{...detail,...patch}};},patch);
      await click('#btnRefreshDrawer');
      await ready();
    };
    await update({ioPriority:null,gpuPriority:null,gpuPriorityReason:'unsupported',gpuPrioritySupported:false,
      priorityBoostDisabled:null,isEcoMode:null,affinityMask:'0',systemAffinityMask:'0',defaultCpuSetIds:null,
      readFailures:{ioPriority:'access_denied',priorityBoostDisabled:'unsupported',isEcoMode:'unknown',
        affinityMask:'access_denied',defaultCpuSetIds:'unsupported'}});
    await protectedActions();
    assert.match(await text('#drawerIoPrioGroup'),/权限不足/);
    assert.match(await text('#drawerGpuPrioGroup'),/不支持/);
    assert.doesNotMatch(await text('.inspect-modes'),/关闭|开启/);
    await shot('04-分项拒读');
    await click('#dtabAffinity');
    assert.match(await text('#affMaskLabel'),/权限不足/);
    assert.doesNotMatch(await text('#drawerBody'),/未绑定|0x0/);
    assert.equal(await by('#drawerBody .core-check').count(),0);
    await update({defaultCpuSetIds:[]});
    assert.match(await text('#softSets'),/未绑定/);
    await shot('05-空绑定');
    await update({readReason:'exited'});
    await click('#dtabDiag');
    assert.match(await text('#drawerBody'),/已退出/);
    await key('Escape');
    await conn.evaluate(el=>{if (el!==document.activeElement) throw Error('Network return focus lost');});
    // An L2 menu request opens the inspector, never executes a control.
    // Recycle its PID while inspection is pending: no late scroll or stale readback.
    await click('[data-view=overview]');
    await page.evaluate(()=>{
      const post = chrome.webview.postMessage;
      chrome.webview.postMessage = msg => {
        if (msg.cmd === 'process.inspect' && msg.payload.createTime === '124') {
          window.replyOld = () => pushMessage({type:'reply',reqId:msg.reqId,ok:true,
            data:{...detail,createTime:'124',priorityName:'旧实例'}});
        } else post(msg);
      };
      const scroll = Element.prototype.scrollIntoView;
      window.moves = 0;
      Element.prototype.scrollIntoView = function(...args) {
        if (this.id === 'actKill') ++moves;
        return scroll.apply(this,args);
      };
      window.recycle = ct => {
        const proc = {...sample.processes[0],key:'567:'+ct,createTime:ct,riskLevel:'L2',name:'New.exe'};
        sample.processes = [proc];
        window.detail = {...detail,...proc,isCritical:false,gpuPriorityReadOnly:false};
        fixture['process.inspect']={data:detail};
        pushFrame(sample);
      };
      recycle('124');
    });
    await by('#procTableBody tr[data-key="567:124"]').click({button:'right'});
    await by('.portal-menu-item').filter({hasText:'结束进程'}).first().click();
    await page.waitForFunction(()=>!!window.replyOld);
    await key('Escape');
    await page.evaluate(()=>recycle('125'));
    await click('#procTableBody tr[data-key="567:125"]');
    await click('#dtabOverview');
    await ready();
    await page.evaluate(()=>replyOld());
    assert.equal(await page.evaluate(()=>moves),0);
    assert.ok(await by('#actKill.hold-btn').isEnabled());
    assert.doesNotMatch(await text('#drawerPriorityCard'),/旧实例/);
    await update({gpuPriority:null,gpuPrioritySupported:false,gpuPriorityReason:'access_denied'});
    assert.match(await text('#drawerGpuPrioGroup'),/权限不足/);
    assert.ok(await by('#drawerGpuPrioGroup [data-segment]:enabled').count());
    await update({isCritical:null,readFailures:{isCritical:'access_denied'}});
    await protectedActions();
    assert.match(await text('.inspect-readonly-note'),/权限不足/);
    await page.evaluate(()=>{fixture['process.inspect']={ok:false};});
    await click('#btnRefreshDrawer');
    await ready();
    await protectedActions();
    await key('Escape');

    // The real tray bridge sends just the lifetime, not the display name.
    // A matching inspection may arrive before the filtered row is available.
    await page.evaluate(() => {
      window.fromTray = {pid:12345, createTime:'133456789012345679'};
      fixture['process.inspect'] = {data:{...detail,...fromTray,
        name:'audiodg.exe', riskLevel:'L2', isSuspended:true, isCritical:false,
        isSelfOrOwned:null, readReason:'ok', gpuPriorityReadOnly:true}};
      pushMessage({type:'focusProcess',...fromTray});
    });
    await by('#drawerPriorityCard').waitFor();
    await ready();
    await protectedActions();
    assert.equal(await text('#drawerProcName'),'audiodg.exe');
    assert.equal(await by('#drawerProcName').getAttribute('title'),'audiodg.exe');
    assert.match(await text('#drawerProcSub'),/PID 12345.*已挂起/);
    assert.match(await text('.inspect-readonly-note'),/缺少占用快照/);
    await page.evaluate(() => pushMessage({type:'governance.changed', data:{config:{
      rules:[{enabled:true,matchMode:'name',pattern:'audiodg.exe',cpuPriority:'normal'}]}}}));
    assert.match(await text('#drawerRules'),/audiodg\.exe/);
    await click('#copyScheduling');
    assert.match(await page.evaluate(()=>copied),/^audiodg\.exe · PID 12345/);
    await click('#dtabAffinity');
    await click('#copyAffinity');
    assert.match(await page.evaluate(()=>copied),/^audiodg\.exe · PID 12345/);
    await click('#dtabDiag');
    assert.match(await text('#drawerBody'),/已挂起/);
    // The host can send pause/resume before any full row is available.
    await click('#dtabNet');
    await page.evaluate(() => pushMessage({type:'telemetry.paused',isPaused:true}));
    assert.equal(await text('#dNetCadence'),'已暂停采集');
    await page.evaluate(() => pushMessage({type:'telemetry.paused',isPaused:false}));
    assert.match(await text('#dNetCadence'),/每秒/);
    await click('#dtabFiles');
    assert.ok(await by('#btnDrawerCmdElev').isVisible(), 'same-instance inspection confirmed even before process table');

    // Never merge another name's scheduling privileges into this session.
    await click('#dtabOverview');
    await page.evaluate(() => {
      sample.selectedProcess = {...sample.processes[0],...fromTray,key:'12345:' + fromTray.createTime,
        name:'Conflicting.exe',riskLevel:'L0',isSelfOrOwned:false,isCritical:false};
      pushFrame(sample);
    });
    await protectedActions();
    assert.match(await text('.inspect-readonly-note'),/名称不一致/);
    await page.evaluate(() => {
      sample.selectedProcess = {...sample.selectedProcess,name:'audiodg.exe',riskLevel:'L2'};
      pushFrame(sample);
    });
    assert.ok(await by('#actKill.hold-btn').isEnabled());
    assert.equal(await by('#drawerGpuPrioGroup [data-segment]:enabled').count(),0);
    await key('Escape');
    await page.evaluate(() => {
      const target = {...fromTray, createTime:'133456789012345680'};
      fixture['process.inspect'] = {data:{...target,name:'stale.exe',readReason:'access_denied',
        commandLineDenyReason:'access_denied',isSelfOrOwned:null}};
      pushMessage({type:'focusProcess',...target});
    });
    await by('#drawerPriorityCard').waitFor();
    await ready();
    assert.equal(await text('#drawerProcName'),'PID 12345');
    await protectedActions();
    await click('#dtabFiles');
    assert.ok(await by('#btnDrawerCmdElev').isHidden(), 'unverified tray placeholder is not an identity');
    await click('#dtabNet');
    assert.ok(await by('#btnDrawerNetElev').isHidden());
    assert.deepEqual(await page.evaluate(()=>sent.filter(m=>/^(process\.(?!inspect)|governance\.(save|set)|app\.relaunch)/.test(m.cmd))),[]);
    assert.deepEqual(errors,[]);
    console.log('Protected read-only: process / GPU / network, measured zero and false, partial reads, affinity, copy and focus passed');
  } finally { await browser.close(); }
})().catch(e=>{console.error(e);process.exitCode=1;});
