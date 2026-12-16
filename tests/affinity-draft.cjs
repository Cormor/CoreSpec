// Real inspector and lifecycle, isolated Chromium. All writes stop at the fake bridge.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({ headless:true, executablePath:process.env.CHROMIUM, args:['--disable-gpu'] });
  try {
    const page = await browser.newPage({viewport:{width:1200,height:840}});
    page.setDefaultTimeout(3500);
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.addInitScript(() => {
      window.__installCoreSpecChecks = ({state}) => { window.testState = state; };
    });
    await loadUI(page, true, true, false);
    await page.evaluate(() => {
      window.writes = [];
      const gov = {config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[]},summary:{}};
      fixture['governance.getState'] = {data:gov};
      pushFrame(gov,'governance.changed');
      const post = chrome.webview.postMessage;
      chrome.webview.postMessage = message => {
        if (message.cmd === 'process.inspect') {
          if (window.holdDetail) window.heldDetail = message.reqId;
          else queueMicrotask(() => pushMessage({type:'reply',reqId:message.reqId,ok:true,
            data:structuredClone(fixture['process.inspect'].data)}));
        }
        else if (['process.setAffinity','process.setCpuSets'].includes(message.cmd)) writes.push(message);
        else post(message);
      };
    });
    const open = async (ct, shape = 'single', detail = {}) => {
      await page.evaluate(({ct,shape,detail}) => {
        const row = {...sample.processes[0], key:'567:'+ct, createTime:ct};
        sample.processes = [row];
        testState.topology.cores = sample.cpu.cores.map((c,i) => ({
          ...c, logicalIndex:i, group:shape === 'multi' ? i >> 1 : 0,
          logicalProcessorIndex:shape === 'multi' ? i % 2 : i,
          cpuSetId:shape === 'duplicate' ? 200 : shape === 'missing' ? undefined : shape === 'estimate' ? 0 : 200+i
        }));
        fixture['process.inspect'] = {data:{ ...row, affinityMask:'15', systemAffinityMask:'15',
          defaultCpuSetIds:shape === 'multi' ? [202] : [201,200], defaultCpuSetLogicalIndices:[1,0], ...detail }};
        pushFrame(sample);
      }, {ct,shape,detail});
      await page.click('#procTableBody tr[data-key="567:'+ct+'"]');
      await page.waitForFunction(ct => testState.selectedDetail?.createTime === ct, ct);
      await page.click('#dtabAffinity');
    };
    const close = async () => {
      await page.keyboard.press('Escape');
      await page.waitForFunction(() => !testState.selectedKey);
    };
    const dirty = () => page.evaluate(() => {
      const id = 'draft' + sent.length;
      pushMessage({type:'lifecycle',state:'paused',suspensionId:id});
      const report = sent.find(m => m.cmd === 'ui.suspending' && m.payload.id === id);
      pushMessage({type:'lifecycle',state:'active',isPaused:false});
      return report?.payload.hasEdits;
    });
    const write = i => page.evaluate(i => writes[i], i);
    const rules = () => page.evaluate(() => sent.filter(m => m.cmd === 'governance.upsertRule').map(m => m.payload.rule));
    const saveOverview = async () => {
      await page.click('#dtabOverview');
      await page.click('#saveInstance');
      await page.click('#dtabAffinity');
    };
    const reply = (i, data, ok = true) => page.evaluate(({i,data,ok}) => {
      pushMessage({type:'reply', reqId:writes[i].reqId, data, ok, message:'simulated'});
    }, {i,data,ok});
    const hard = '#affGrid [data-core-bit="0"]';
    const soft = '#softSets [data-core-key="0:1"]';
    const pressed = selector => page.getAttribute(selector,'aria-pressed');
    const focused = s => page.locator(s).evaluate(el => el === document.activeElement);
    const applyFromKeyboard = async (s, expectedCount) => {
      const button = page.locator(s);
      await button.focus();
      await page.keyboard.press('Space');
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
      assert.ok(await focused(s),'pending keeps keyboard focus: ' + s);
      assert.ok(await button.isDisabled());
      assert.ok(await page.isDisabled(s === '#affApply' ? '#applySets' : '#affApply'));
      assert.equal(await button.getAttribute('aria-busy'),'true');
      await page.keyboard.press('Enter');
      await button.evaluate(el => el.click());
      assert.equal(await page.evaluate(() => writes.length),expectedCount);
    };
    const ct = '133456789012345678';
    await open(ct);
    assert.equal(await dirty(),false);
    await page.click(hard);
    assert.equal(await dirty(),true);
    await page.click(hard);
    assert.equal(await dirty(),false);
    await page.click(soft);
    await page.click('#dtabOverview');
    assert.equal(await dirty(),true);
    await page.click('#dtabAffinity');
    assert.equal(await pressed(soft),'false');
    await page.click('#saveSets');
    assert.deepEqual((await rules())[0].cpuSetIds,[200],'explicit save uses selected cores');
    await saveOverview();
    assert.deepEqual((await rules())[1].cpuSetIds,[201,200],'overview saves the reading, not a pending selection');
    await page.evaluate(() => { window.holdDetail = true; });
    await page.click('#btnRefreshDrawer');
    await page.waitForFunction(() => !!window.heldDetail);
    await applyFromKeyboard('#applySets',1);
    assert.deepEqual((await write(0)).payload,{pid:567,createTime:ct,name:'Example.exe',cpuSetIds:[200]});
    await page.click(soft);
    assert.equal(await dirty(),true,'re-edited while the previous selection is in flight');
    await reply(0,{pid:567,cpuSetIds:[200],readbackVerified:true});
    await page.evaluate(() => {
      window.holdDetail = false;
      pushMessage({type:'reply',reqId:heldDetail,ok:true,data:structuredClone(fixture['process.inspect'].data)});
    });
    await page.waitForFunction(() => !testState.detailLoading);
    assert.equal(await pressed(soft),'true');
    assert.ok(await focused(soft),'readback keeps focus on the newly edited core, not the original apply button');
    assert.equal(await dirty(),true);
    await page.click(soft);
    assert.equal(await dirty(),false);
    await page.click(hard);
    await applyFromKeyboard('#affApply',2);
    assert.deepEqual((await write(1)).payload,{pid:567,createTime:ct,name:'Example.exe',mask:'14',affinityGroup:0});
    await reply(1,null,false);
    assert.ok(await focused('#affApply'),'failure keeps focus');
    assert.equal(await dirty(),true);
    await page.click('#affApply');
    await reply(2,{pid:567,affinityMask:'14',readbackVerified:true});
    assert.ok(await focused('#affApply'),'success keeps focus');
    assert.equal(await dirty(),false);
    await page.click(hard);
    await page.click('#affApply');
    await close();
    await open('133456789012345679','multi');
    await reply(3,{pid:567,affinityMask:'7',readbackVerified:true});
    assert.equal(await page.textContent('#affMaskLabel'),'0xF');
    assert.equal(await dirty(),false);
    assert.equal(await page.isDisabled('#affApply'),true);
    const group0 = '#softSets [data-core-key="0:0"]';
    assert.equal(await pressed(group0),'false');
    assert.equal(await pressed('#softSets [data-core-key="1:0"]'),'true');
    await page.click(group0);
    await page.click('#applySets');
    assert.deepEqual((await write(4)).payload.cpuSetIds,[200,202]);
    await page.focus('#btnRefreshDrawer');
    await reply(4,{pid:567,cpuSetIds:[202,200],readbackVerified:false});
    assert.ok(await focused('#btnRefreshDrawer'),'never steal focus from a different control');
    assert.equal(await dirty(),false);
    assert.match(await page.textContent('#softSets .gov-note'),/未核验/);
    await saveOverview();
    assert.equal((await rules()).length,2,'unverified values cannot be persisted via overview');
    await page.click('#btnRefreshDrawer');
    await page.waitForFunction(() => !testState.detailLoading && testState.selectedDetail.defaultCpuSetIds.length === 1);
    assert.equal(await pressed(group0),'true');
    assert.equal(await dirty(),true,'refresh contradicting an unverified submission must preserve the selection');
    await page.click('#softSets [data-preset="clear"]');
    await page.click('#applySets');
    assert.deepEqual((await write(5)).payload.cpuSetIds,[]);
    await reply(5,{pid:567,cpuSetIds:[202],readbackVerified:false});
    assert.equal(await dirty(),true,'unmatched readback keeps the request as a draft');
    await page.click('#applySets');
    await reply(6,{pid:567,cpuSetIds:[],readbackVerified:true});
    assert.equal(await dirty(),false);
    await close();
    for (const [id,shape] of [['321','duplicate'],['456','missing']]) {
      await open(id,shape);
      assert.equal(await page.isDisabled('#applySets'),true);
      assert.equal(await page.isDisabled('#saveSets'),true);
      assert.equal(await page.isDisabled(group0),true);
      assert.equal(await dirty(),false);
      await saveOverview();
      assert.equal((await rules()).length,2);
      await close();
    }
    // Estimated bit positions and unknown bits must not become real settings.
    for (const [id, shape, mask] of [['510','estimate','7'],['511','single','31']]) {
      await open(id,shape,{affinityMask:mask,defaultCpuSetIds:[]});
      assert.equal(await page.isDisabled('#affApply'),true);
      assert.equal(await page.isDisabled('#saveHardMask'),true);
      await saveOverview();
      assert.equal((await rules()).length,2);
      await close();
    }
    await open('457','multi',{affinityMask:'7'});
    await saveOverview();
    assert.equal((await rules()).length,2,'cannot assume group 0 for a restricted hard mask');
    await close();
    await open('458','multi',{defaultCpuSetIds:null});
    await saveOverview();
    assert.equal((await rules()).length,2,'group-relative legacy indices are ambiguous');
    await close();
    await open('459','single',{defaultCpuSetIds:null, affinityMask:'7'});
    await saveOverview();
    const legacy = (await rules())[2];
    assert.deepEqual(legacy.cpuSetIds,[201,200]);
    assert.equal(legacy.affinityMask,'0x7');
    assert.equal(legacy.affinityGroup,0);
    await page.click('#softSets [data-preset="p"]');
    await page.click('#btnRefreshDrawer');
    await page.waitForFunction(() => !testState.detailLoading);
    await page.click('#saveSets');
    assert.equal((await rules())[3].cpuSetMode,'p_cores','equal readings preserve the explicit preset');
    assert.equal(await page.evaluate(() => writes.length),7);
    // Terminal verdicts are about a lifetime, even when its original
    // panel has been closed. They cannot interact with a new owner.
    await close();
    for (const [i, kind] of ['mask','sets','inspect','lateInspectExit'].entries()) {
      const owner = String(133456789012345700n+BigInt(2*i));
      const other = String(BigInt(owner)+1n);
      await open(owner);
      const index = await page.evaluate(() => writes.length);
      if (i < 2) {
        await applyFromKeyboard(i ? '#applySets' : '#affApply',index+1);
      } else {
        await page.evaluate(() => { window.heldDetail = null; window.holdDetail = true; });
        await page.click('#btnRefreshDrawer');
        await page.waitForFunction(() => !!window.heldDetail);
        await page.evaluate(() => { window.holdDetail = false; });
      }
      await close();
      await open(other);
      await page.focus('#btnRefreshDrawer');
      await page.evaluate(({kind, owner, index}) => {
        const reqId = writes[index]?.reqId || heldDetail;
        const result = kind === 'lateInspectExit'
          ? {ok:true,data:{pid:567,createTime:owner,readReason:'exited'}}
          : {ok:false,errorCode:'PID_REUSED',message:'已复用'};
        pushMessage({type:'reply',reqId,...result});
      },{kind,owner,index});
      assert.ok(await focused('#btnRefreshDrawer'),'do not steal another instance’s focus');
      assert.equal(await page.isEnabled('#affApply'),true);
      assert.equal(await page.evaluate(() => testState.selectedProc.createTime),other);
      await close();
      await page.evaluate(owner => pushMessage({type:'focusProcess',pid:567,createTime:owner}), owner);
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(()=>requestAnimationFrame(resolve))));
      assert.equal(await page.evaluate(() => testState.selectedKey),null,kind + ': stale lifetime cannot reopen from HUD');
    }
    const grid = await page.evaluate(() => {
      const cp = window.CoreSpecCorePicker;
      const topology = {cores:[0, 1, 64, 65].map((logicalIndex, i) =>
        ({logicalIndex, group:i>>1, logicalProcessorIndex:i%2, cpuSetId:500+i}))};
      const cores = cp.normalizeCores(topology);
      const ctrl = cp.mountCoreGrid(document.createElement('div'),{topology:cores,selectedIndices:[64]});
      const selected = Array.from(ctrl.getState().selectedKeys);
      ctrl.setSelectedIndices([1,65]);
      const {logicalIndices, cpuSetIds} = ctrl.getState();
      ctrl.destroy();
      const enabled = cp.selectionSupport(topology, cores);
      const partial = cp.selectionSupport({...topology,logicalCoreCount:6},cores);
      const estimated = cp.normalizeCores([{logicalIndex:0}])[0];
      return {selected,logicalIndices,cpuSetIds,unique:enabled.canUseSets,partial:partial.mapped,missingId:estimated.cpuSetId};
    });
    assert.deepEqual(grid,{selected:['1:0'],logicalIndices:[1,65],cpuSetIds:[501,503],unique:true,partial:false,missingId:0});
    assert.deepEqual(errors,[]);
    console.log('Affinity draft: identity, lifecycle, delayed replies and CPU Set groups passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
