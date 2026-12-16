// The production C20/C21 controls and form talk only to a synthetic bridge.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({
    executablePath:process.env.CHROMIUM, args:['--disable-gpu'], ignoreDefaultArgs:['--hide-scrollbars']
  });
  try {
    const page = await browser.newPage({viewport:{width:744,height:520}});
    const errors = [];
    page.on('pageerror', error => errors.push(error.stack));
    page.setDefaultTimeout(4000);
    await require('./ui-fixture.cjs')(page,true,true,false);
    const path = 'C:\\Windows\\System32\\AudioDG.exe';
    await page.evaluate(path => {
      const audio = Object.assign(sample.processes[0],{name:'audiodg.exe',riskLevel:'L2',exePath:path});
      const state = {config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[
        {id:'audio',pattern:audio.name,matchMode:'name',enabled:true,excludeFromProBalance:true},
        {id:'other',pattern:'AudioMixer.exe',matchMode:'name',enabled:true,gpuPriority:2},
        {id:'protected',pattern:'explorer.exe',matchMode:'name',enabled:false,excludeFromProBalance:true}
      ]},summary:{}};
      fixture['governance.getState'] = {data:state};
      fixture['process.inspect'] = {data:{...audio,readReason:'ok',isCritical:false,gpuPriorityReadOnly:true}};
      window.targets = [audio,{pid:568,name:'AudioMixer.exe',createTime:'124'}, {pid:569,name:'dwm.exe',createTime:'125'}];
      const post = chrome.webview.postMessage;
      chrome.webview.postMessage = msg => {
        if (msg.cmd === 'process.ruleTargets' && !fixture[msg.cmd]) {
          window.releaseTargets = () => pushMessage({type:'reply',reqId:msg.reqId,ok:true,data:targets});
        } else post(msg);
      };
      pushFrame(state,'governance.changed');
      pushFrame(sample);
    },path);
    const by = selector => page.locator(selector);
    const input = by('.re-target-input');
    const preview = by('.re-preview-pill');
    const submit = by('#govSubmit');
    const writes = () => page.evaluate(() => sent.filter(e => e.cmd.startsWith('governance.upsert')));
    const gpu = value => by('.re-prio-wrap [data-segment="' + value + '"]');
    const cancel = () => by('#govCancel').click();
    const blocked = async () => {
      assert.match(await preview.innerText(),/audiodg\.exe.*GPU.*受保护.*不修改/);
      assert.equal(await preview.getAttribute('data-tone'),'danger');
      assert.ok(await submit.isDisabled());
      assert.equal(await by('.re-prio-wrap .gov-error').innerText(),await preview.innerText());
    };

    // Capture a genuine path handoff. A held reply must not overwrite protection or focus.
    await by('#procTableBody tr[data-key]').first().click();
    await by('#drawerBody[aria-busy=false]').waitFor();
    await by('#newPathRule').click();
    await page.waitForFunction(()=>Boolean(window.releaseTargets));
    assert.equal(await input.inputValue(),path);
    const original = await input.elementHandle();
    await by('#govEditor').getByRole('switch',{name:'ProBalance 豁免'}).click();
    await gpu('0').click();
    await blocked();
    await page.evaluate(()=>releaseTargets());
    await blocked();
    for (const value of ['0','1','2','3']) {
      if (value !== '0') await page.keyboard.press('ArrowRight');
      assert.ok(await gpu(value).evaluate(el=>el===document.activeElement));
      await blocked();
    }
    assert.ok(await original.evaluate(el=>el.isConnected));
    await original.dispose();
    // Also exercise the form handler, not just the disabled button.
    await page.evaluate(()=>govEditor.requestSubmit());
    assert.match(await by('#govError').innerText(),/GPU/);
    assert.equal((await writes()).length,0);
    await gpu('').click();
    assert.equal(await preview.getAttribute('data-tone'),'ok');
    assert.ok(await submit.isEnabled());
    assert.equal(await by('#govError').innerText(),'');
    await submit.click();
    const saved = (await writes()).at(-1).payload.rule;
    assert.deepEqual([saved.pattern,saved.matchMode,saved.gpuPriority,saved.excludeFromProBalance],[path,'path',null,true]);
    await cancel();

    // Existing rules: both directions of a GPU change and of a target change.
    await page.emulateMedia({reducedMotion:'reduce'});
    await page.evaluate(()=>{fixture['process.ruleTargets']={data:targets};});
    const row = name => by('#govRulesBody tr').filter({hasText:name});
    const edit = name => row(name).getByText('编辑',{exact:true}).click();
    assert.ok(await row('explorer.exe').getByRole('switch').isDisabled());
    assert.ok(await row('explorer.exe').getByText('删除',{exact:true}).isEnabled());
    await edit('explorer.exe');
    assert.ok(await submit.isDisabled());
    await input.fill('AudioMixer.exe');
    assert.ok(await submit.isEnabled());
    await cancel();
    assert.ok(await row('audiodg.exe').getByRole('switch').isEnabled());
    await edit('audiodg.exe');
    await gpu('2').click();
    await blocked();
    await gpu('').click();
    assert.ok(await submit.isEnabled());
    await cancel();
    await edit('AudioMixer.exe');
    await input.fill('AUDIODG.EXE');
    await blocked();
    await input.fill('audio*.exe');
    assert.ok(await submit.isEnabled());
    assert.match(await preview.innerText(),/命中 2 个.*1 个 audiodg\.exe 仅跳过 GPU/);
    await input.fill('audiodg.exe');
    assert.equal(await by('.re-mode-seg [aria-checked=true]').getAttribute('data-segment'),'wildcard');
    await blocked();
    await input.fill('*.exe');
    assert.match(await preview.innerText(),/命中 3 个.*受保护跳过 1 个.*1 个 audiodg\.exe 仅跳过 GPU/);
    await submit.click();
    const changed = (await writes()).at(-1).payload.rule;
    assert.deepEqual([changed.id,changed.matchMode,changed.pattern,changed.gpuPriority],['other','wildcard','*.exe',2]);
    await cancel();

    // Lack of a sample is not a free pass for an exact protected target.
    await page.evaluate(()=>{fixture['process.ruleTargets']={ok:false};});
    await by('[data-new-rule=Rule]').click();
    await input.fill('audiodg.exe');
    await gpu('1').click();
    await blocked();
    await input.fill('AudioMixer.exe');
    assert.match(await preview.innerText(),/无法预览/);
    assert.ok(await submit.isEnabled());
    await cancel();
    await by('[data-gov-tab=automation]').click();
    for (const kind of ['Limiter','Watchdog']) {
      await by('[data-new-rule='+kind+']').click();
      await input.fill('audiodg.exe');
      assert.ok(await submit.isEnabled());
      await input.fill('dwm.exe');
      assert.ok(await submit.isDisabled());
      await cancel();
    }
    assert.equal((await writes()).length,2);
    assert.deepEqual(errors,[]);
    console.log('Rule GPU protection: exact path/name, delayed and missing samples, wildcards, existing rules, focus and save gates passed');
  } finally { await browser.close(); }
})().catch(error=>{ console.error(error); process.exitCode=1; });
