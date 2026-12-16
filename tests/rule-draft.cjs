// Real editors and lifecycle handshakes; only the in-memory bridge handles writes.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

async function verifyHexDisclosure(page, check) {
  const toggle = page.getByRole('button',{name:/高级：64 位十六进制亲和力掩码/});
  const mask = page.getByRole('textbox',{name:'十六进制亲和力掩码'});
  const key = name => page.keyboard.press(name);
  const hit = async () => assert.deepEqual(await toggle.evaluate(button => {
    const panel = document.getElementById(button.getAttribute('aria-controls'));
    const port = mainArea.getBoundingClientRect(), bar = govStickyBar.getBoundingClientRect();
    const misses = [button,panel.querySelector('input'),panel.querySelector('.re-hex-hint')].filter(node => {
      const r = node.getBoundingClientRect();
      return !r.width || r.top < Math.max(port.top,bar.bottom) - 1 || r.bottom > port.bottom + 1 ||
        !node.contains(document.elementFromPoint(r.left + 10,r.top + r.height / 2));
    }).map(node => node.className);
    if (panel.getAttribute('aria-labelledby') !== button.id || panel.getAttribute('role') !== 'region')
      misses.push('unnamed panel');
    return misses;
  }),[]);
  assert.equal(await toggle.getAttribute('aria-expanded'),'false');
  await page.setViewportSize({width:744,height:520});
  await toggle.evaluate(button => button.scrollIntoView({block:'end'}));
  const before = await page.evaluate(() => mainArea.scrollTop);
  await toggle.click();
  await page.waitForFunction(() => document.querySelector('.re-hex-panel').style.blockSize === '');
  assert.ok(await page.evaluate(() => mainArea.scrollTop) > before);
  assert.equal(await toggle.evaluate(button => button === document.activeElement),true);
  await hit();
  await check(false,'open without editing');
  await key('Tab');
  assert.equal(await mask.evaluate(node => node === document.activeElement),true);
  await mask.fill('0xZ');
  await key('Shift+Tab');
  await hit();
  assert.equal(await mask.getAttribute('aria-invalid'),'true');
  assert.match(await mask.evaluate(node => document.getElementById(node.getAttribute('aria-describedby')).textContent),/十六进制/);
  await key('Space');
  assert.equal(await toggle.getAttribute('aria-expanded'),'false');
  await check(true,'collapsed invalid mask');
  await page.click('#govSubmit');
  await hit();
  assert.equal(await mask.evaluate(node => node === document.activeElement),true);
  assert.equal(await mask.inputValue(),'0xZ');
  await mask.fill('0xA');
  await key('Shift+Tab');
  assert.equal(await mask.getAttribute('aria-invalid'),'false');
  await check(false,'corrected mask');
  await key('Enter');
  await key('Space');
  await key('Enter');
  assert.equal(await toggle.getAttribute('aria-expanded'),'false');
  await page.emulateMedia({reducedMotion:'reduce'});
  await page.setViewportSize({width:647,height:453});
  await toggle.evaluate(button => button.scrollIntoView({block:'end'}));
  await key('Enter');
  await hit();
  assert.equal(await page.locator('.re-hex-details .lx-exit-visual').count(),0);
  await page.emulateMedia({reducedMotion:'no-preference'});
  await page.setViewportSize({width:1440,height:900});
}

async function verifyAffinityRoundTrips(browser, cpu) {
  const page = await browser.newPage({viewport:{width:1280,height:800}});
  page.setDefaultTimeout(4000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));
  cpu.cores.forEach((core, i) => Object.assign(core, {group:i >> 1, logicalProcessorIndex:i % 2}));
  await loadUI(page, true, false, false, {sample:{cpu}});
  await page.evaluate(() => {
    fixture['process.ruleTargets'] = {data:[]};
    fixture['governance.upsertRule'] = {ok:false};
  });
  const open = async fields => {
    await page.evaluate(fields => {
      const rule = {id:'legacy',pattern:'Example.exe',matchMode:'name',enabled:true,...fields};
      const data = {config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[rule]},summary:{}};
      fixture['governance.getState'] = {data};
      pushFrame(data,'governance.changed');
    },fields);
    await page.click('[data-view=governance]');
    await page.click('[data-gov-tab=rules]');
    await page.locator('#govRulesBody').getByText('编辑',{exact:true}).click();
  };
  const selected = () => page.locator('.re-affinity [data-core-key][aria-pressed=true]')
    .evaluateAll(nodes => nodes.map(n => n.dataset.coreKey));
  const submit = async () => {
    const before = await page.evaluate(() => sent.length);
    await page.click('#govSubmit');
    await page.waitForFunction(() => !govEditor.inert);
    return page.evaluate(before => sent.slice(before).find(m => m.cmd === 'governance.upsertRule')?.payload.rule, before);
  };
  const base = {cpuSetMode:'none',cpuSetIds:[],cpuSetIndices:[],affinityMask:null,affinityGroup:null};
  for (const [fields,mode,keys] of [
    [{cpuSetIds:[201]},'none',[]],
    [{cpuSetMode:'p_cores',cpuSetIds:[203]},'cpusets',['0:0','0:1']],
    [{cpuSetMode:'e_cores'},'cpusets',['1:0','1:1']],
    [{cpuSetMode:'custom',cpuSetIndices:[2]},'cpusets',['1:0']],
    [{cpuSetMode:'custom',cpuSetIndices:[3],cpuSetIds:[200]},'cpusets',['0:0']],
    [{cpuSetMode:'custom',cpuSetIndices:[3,42]},'keep',[]],
    [{cpuSetMode:'custom',cpuSetIds:[201,999]},'keep',[]],
    [{affinityMask:'0x5',affinityGroup:1},'keep',[]],
    [{affinityMask:'0x1'},'keep',[]],
    [{affinityMask:'0x2',affinityGroup:1,cpuSetMode:'e_cores'},'keep',[]]
  ]) {
    const original = {...base,...fields};
    await open(original);
    assert.equal(await page.locator('.re-affinity [aria-checked=true]').getAttribute('data-segment'),mode);
    assert.deepEqual(await selected(),keys);
    if (mode === 'keep') assert.match(await page.locator('.re-affinity .gov-note').innerText(),/替换原设置/);
    await page.click('.re-prio-wrap [data-segment="1"]');
    const saved = await submit();
    assert.equal(saved.gpuPriority,1);
    for (const key in original) assert.deepEqual(saved[key],original[key],key);
    await page.click('#govCancel');
  }
  await open({...base,cpuSetMode:'custom',cpuSetIds:[201,999]});
  await page.click('.re-affinity [data-segment=cpusets]');
  assert.equal(await submit(),undefined);
  await page.click('.re-affinity [data-core-key="1:1"]');
  assert.deepEqual((await submit()).cpuSetIds,[203]);
  await page.click('#govCancel');
  await open({...base,affinityMask:'0x1',affinityGroup:1});
  await page.click('.re-affinity [data-core-key="1:0"]');
  await page.getByRole('button',{name:/高级：64 位十六进制亲和力掩码 · 组 1/}).click();
  await page.fill('.re-hex-input','0x2');
  const replacement = await submit();
  assert.equal(replacement.affinityGroup,1);
  assert.equal(replacement.affinityMask,'0x2');

  // Only native, unique IDs can enable the soft-mode segment.
  for (const ids of [[1,null],[7,7],[0,0],[]]) {
    const available = await page.evaluate(ids => {
      const host = document.createElement('div');
      const topology = {cores:ids.map((cpuSetId,logicalIndex) => ({cpuSetId,logicalIndex}))};
      const editor = CoreSpecRuleEditor.mountAffinityMatrix(host,{topology,rule:{cpuSetMode:'custom',cpuSetIds:[257]}});
      const values = [...host.querySelectorAll('[data-segment]')].map(n => n.dataset.segment);
      editor.destroy();
      return values;
    },ids);
    assert.deepEqual(available,ids.some(Boolean) ? ['keep','none','hard'] : ['keep','none']);
  }
  assert.deepEqual(errors,[]);
  await page.close();
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu'], ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    const page = await browser.newPage({viewport:{width:1440,height:900}});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await loadUI(page, true, true, false);
    await page.evaluate(() => {
      window.statusFixture = {config:{
        masterEnabled:false, proBalance:{enabled:false,excludeForeground:true},
        smartTrim:{enabled:false,excludeForeground:true}, performanceMode:{enabled:false},
        rules:[{id:'1',pattern:'Example.exe',matchMode:'name',enabled:true,
          affinityMask:'0xA',affinityGroup:0,gpuPriority:0}],
        cpuLimiterRules:[],watchdogRules:[{id:'2',pattern:'Example.exe',matchMode:'name',
          enabled:true,metric:'cpu_pct',action:'lower_io',targetIoPriority:0}]
      },summary:{},powerPlans:[]};
      fixture['governance.getState'] = {data:statusFixture};
      pushFrame(statusFixture,'governance.changed');
      const post = chrome.webview.postMessage;
      chrome.webview.postMessage = message => {
        if (message.cmd === 'process.ruleTargets' && !fixture[message.cmd]) window.pendingTargets = message.reqId;
        else post(message);
      };
    });
    const $ = selector => page.locator(selector);
    const click = selector => $(selector).click();
    const target = $('.re-target-input');
    const writes = () => page.evaluate(() => sent.filter(m => m.cmd.startsWith('governance.upsert')));
    const check = async (expected, id) => {
      const actual = await page.evaluate(id => {
        pushMessage({type:'lifecycle',state:'paused',suspensionId:id});
        const reply = sent.filter(m => m.cmd === 'ui.suspending').at(-1)?.payload;
        pushMessage({type:'lifecycle',state:'active',isPaused:false});
        return reply;
      }, id);
      assert.equal(actual?.id, id);
      assert.equal(actual.hasEdits, expected, id);
    };
    const select = async (name, option) => {
      await page.getByRole('combobox',{name,exact:true}).click();
      await page.getByRole('option',{name:option,exact:true}).click();
    };
    const mode = value => click('.re-affinity [data-segment="'+value+'"]');
    const core = bit => click('.re-affinity [data-core-bit="'+bit+'"]');
    const priority = value => click('.re-prio-wrap [data-segment="'+value+'"]');

    const openFromRow = async () => {
      await $('#procTableBody tr[data-key="567:123"]').click({button:'right'});
      await page.getByText('新建永久规则…',{exact:true}).click();
    };
    const resolveTarget = () => page.evaluate(() => pushMessage({type:'reply',reqId:pendingTargets,ok:true,
      data:[{pid:567,createTime:'123',exePath:'C:\\Tools\\Example.exe',name:'Example.exe'}]}));
    await openFromRow();
    await check(false,'waiting for executable');
    await click('.re-mode-seg [data-segment=name]');
    await check(true,'explicitly widened scope');
    await resolveTarget();
    await check(true,'late path preserves scope change');
    await click('.re-mode-seg [data-segment=path]');
    assert.equal(await target.inputValue(),'C:\\Tools\\Example.exe');
    await check(false,'late path is the baseline');
    await target.fill('C:\\Other\\Example.exe');
    await check(true,'manual path');
    await click('#govCancel');
    await check(false,'cancel');

    await click('[data-view=overview]');
    await openFromRow();
    await priority(0);
    await resolveTarget();
    assert.equal(await target.inputValue(),'C:\\Tools\\Example.exe');
    await check(true,'automatic fill cannot reset a GPU edit');
    await priority('');
    await check(false,'automatic fill alone');
    await click('#govCancel');
    await page.evaluate(() => {fixture['process.ruleTargets'] = {data:[]};});

    await click('[data-new-rule=Rule]');
    await check(false,'new permanent rule');
    const toggle = $('#govEditor').getByRole('switch',{name:'多实例核均衡'});
    await toggle.click();
    await check(true,'enabled previously omitted field');
    await toggle.click();
    await check(false,'omitted is off');
    await select('效率模式','关闭');
    await check(true,'explicit false differs from null');
    await select('效率模式','不指定');
    await check(false,'nullable option reverted');
    await priority(0);
    await check(true,'idle GPU');
    await priority('');
    await check(false,'GPU reverted');
    await mode('cpusets');
    await core(0);
    await check(true,'soft selection');
    await mode('none');
    await check(false,'inactive selection');
    await mode('hard');
    await click('.re-hex-toggle');
    await $('.re-hex-input').fill('0xZ');
    await mode('none');
    await check(false,'invalid hidden mask ignored');
    const previousToggle = await $('.re-hex-toggle').elementHandle();
    await click('#govCancel');
    assert.equal(await previousToggle.evaluate(button => {
      const previous = button.getAttribute('aria-expanded');
      button.click();
      return !button.isConnected && button.getAttribute('aria-expanded') === previous;
    }),true,'closing the editor destroys its disclosure');
    await previousToggle.dispose();

    await $('#govRulesBody').getByText('编辑',{exact:true}).click();
    await check(false,'existing hard mask');
    await core(0);
    await check(true,'changed core');
    await core(0);
    await check(false,'same selection after reordering');
    await verifyHexDisclosure(page,check);
    const mask = $('.re-hex-input');
    for (const value of ['0x000a','10']) {
      await mask.fill(value);
      await check(false,'equivalent '+value);
    }
    await mask.fill('0x1');
    await check(true,'typed before blur');
    for (const invalid of ['','0','0x1z','0x10000000000000000','0x1A']) {
      await mask.fill(invalid);
      await check(true,'invalid '+invalid);
      await click('#govSubmit');
      assert.equal(await mask.inputValue(),invalid);
      assert.ok(await $('#govError').innerText());
      assert.equal((await writes()).length,0);
    }
    await core(0);
    assert.equal(await mask.inputValue(),'0xB');
    await core(0);
    await check(false,'grid replaces invalid text');
    await mask.fill('0xZ');
    await mode('cpusets');
    await check(true,'same cores but soft mode');
    await page.evaluate(() => {fixture['governance.upsertRule'] = {ok:false,data:null};});
    await click('#govSubmit');
    await page.waitForFunction(() => !govEditor.inert);
    const saved = (await writes()).at(-1).payload.rule;
    assert.equal(saved.affinityMask,null);
    assert.deepEqual(saved.cpuSetIds,[201,203]);
    await click('[data-view=overview]');
    await check(true,'failed save on hidden tab');
    await click('[data-view=governance]');
    await page.evaluate(rule => {
      const data = {...statusFixture, config:{...statusFixture.config, rules:[rule]}};
      fixture['governance.getState'] = fixture['governance.upsertRule'] = {data};
    },saved);
    await click('#govSubmit');
    await target.waitFor({state:'hidden'});
    await check(false,'saved');
    await $('#govRulesBody').getByText('编辑',{exact:true}).click();
    await check(false,'existing soft selection');
    await core(1);
    await check(true,'changed CPU Set');
    await core(1);
    await check(false,'CPU Sets restored');
    await click('#govCancel');

    await click('[data-gov-tab=automation]');
    await click('[data-new-rule=Limiter]');
    await check(false,'new limiter');
    const threshold = $('#govEditor [name=cpuThresholdPct]');
    await threshold.fill('');
    await check(true,'unfinished number');
    await threshold.fill('40.5');
    await check(true,'fractional threshold');
    await threshold.fill('50.0');
    await check(false,'equivalent threshold');
    await click('#govCancel');
    await click('[data-new-rule=Watchdog]');
    await check(false,'new watchdog');
    await select('触发动作','降低 I/O 优先级');
    await check(true,'watchdog action');
    await priority(0);
    await select('触发动作','仅记录');
    await check(false,'hidden I/O option not submitted');
    await click('#govCancel');
    await $('#govWatchdogs').getByText('编辑',{exact:true}).click();
    await priority(1);
    await check(true,'changed watchdog I/O priority');
    await priority(0);
    await check(false,'watchdog I/O priority reverted');
    await click('#govCancel');
    assert.equal((await writes()).length,2);
    assert.deepEqual(errors,[]);
    await verifyAffinityRoundTrips(browser, await page.evaluate(() => sample.cpu));
    console.log('Rule drafts: delayed paths, defaults, masks, saves, limiter, watchdog and legacy multi-group round trips passed');
  } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode=1;});
