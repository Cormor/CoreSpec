// Production C29, markup and module. The only decision sink is an in-memory log.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const { pathToFileURL } = require('node:url');
const path = require('node:path');

async function checkApp(page) {
  await require('./ui-fixture.cjs')(page,true,true,false);
  const close = id => page.evaluate(id => {
    pushMessage({type:'window.closeCheck',id,reason:'timed',seconds:20});
    return sent.filter(m => m.cmd === 'ui.closeDecision' && m.payload.id === id).map(m => m.payload);
  }, id);
  await page.evaluate(() => {
    fixture['ui.closeDecision'] = {data:{}};
    window.watched = [];
    for (const type of ['change','blur']) inputSampleIntervalSec.addEventListener(type, () => watched.push(draftDialog.open));
  });
  await page.locator('.nav-item[data-view=settings]').click();
  const input = page.locator('#inputSampleIntervalSec');
  await input.focus();
  assert.deepEqual(await close('focus'), [{id:'focus',choice:'proceed'}]);
  await input.fill('0.345');
  assert.deepEqual(await close('typing'), [{id:'typing',choice:'prompt'}]);
  assert.equal(await page.locator('#draftKinds').textContent(),'刷新间隔');
  await page.keyboard.press('Escape');
  await page.waitForFunction(() => document.activeElement === inputSampleIntervalSec);
  assert.equal(await input.inputValue(),'0.345');
  assert.ok(await page.evaluate(() => watched.length > 0 && watched.every(Boolean)));
  assert.deepEqual(await page.evaluate(() => sent.filter(m => m.cmd === 'settings.save' && m.payload.sampleIntervalMs)),[]);
  assert.deepEqual(await close('again'), [{id:'again',choice:'prompt'}]);
  await page.evaluate(() => pushMessage({type:'window.closeCancel',id:'typing'}));
  assert.equal(await page.evaluate(() => draftDialog.open),true);
  await page.evaluate(() => pushMessage({type:'window.closeCancel',id:'again'}));
  assert.equal(await page.evaluate(() => draftDialog.open),false);
  await input.fill('1');
  assert.deepEqual(await close('reverted'), [{id:'reverted',choice:'proceed'}]);

  // A rule on another page must stay local even when cache cleanup replaces the window.
  await page.evaluate(() => {
    const gov = {config:{masterEnabled:false, proBalance:{excludeForeground:true},
      smartTrim:{excludeForeground:true,ramThresholdPct:85}, performanceMode:{},rules:[]},summary:{},powerPlans:[]};
    fixture['governance.getState'] = {data:gov};
    fixture['process.ruleTargets'] = {data:[]};
    pushFrame(gov,'governance.changed');
  });
  await page.locator('.nav-item[data-view=overview]').click();
  await page.locator('#procTableBody tr[data-key]').first().click({button:'right'});
  await page.getByText('新建永久规则…',{exact:true}).click();
  const target = page.locator('.re-target-input');
  await target.waitFor();
  assert.deepEqual(await close('opened'), [{id:'opened',choice:'proceed'}]);
  const pathDraft = 'C:\\Test\\NotSubmitted.exe';
  await target.fill(pathDraft);
  await page.locator('.nav-item[data-view=settings]').click();
  assert.deepEqual(await close('rule'), [{id:'rule',choice:'prompt'}]);
  assert.ok(!(await page.locator('#draftDialog').textContent()).includes(pathDraft));
  await page.locator('#draftContinue').click();
  // The native close gesture can arrive while the user is in a different
  // modal. Esc must cancel only the topmost decision and return the query.
  await page.keyboard.press('Control+k');
  await page.locator('#cmdInput').fill('GPU');
  assert.deepEqual(await close('palette'), [{id:'palette',choice:'prompt'}]);
  await page.keyboard.press('Escape');
  await page.waitForFunction(() => document.activeElement === cmdInput);
  assert.equal(await page.locator('#cmdInput').inputValue(),'GPU');
  await page.keyboard.press('Escape');
  await page.locator('#btnClearCache').click();
  assert.match(await page.locator('#draftEffect').textContent(),/主窗口.*关闭.*WebView2 缓存.*已保存的设置不受影响/);
  await page.keyboard.press('Escape');
  await page.waitForFunction(() => !draftDialog.open);
  assert.equal(await target.inputValue(),pathDraft);
  await page.locator('#btnClearCache').click();
  await page.locator('#draftProceed').click();
  assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'cache.clear').length),1);
  assert.ok(await page.evaluate(value => !JSON.stringify(sent).includes(value),pathDraft));
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:647,height:453},deviceScaleFactor:1.75});
    page.setDefaultTimeout(3500);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    // Do not attach application IPC, even when testing the native exit/elevation choices.
    await page.route('**/ui/app.js', route => route.fulfill({contentType:'application/javascript',body:''}));
    await page.goto(pathToFileURL(path.resolve(__dirname,'../ui/index.html')).href);
    await page.evaluate(() => {
      window.actions = [];
      window.held = {};
      window.edits = [];
      window.prepareCount = 0;
      window.guard = CoreSpecDraftGuard.create({
        describe:() => edits,
        reply:async (id,choice) => {
          actions.push([id,choice]);
          if (choice === 'prompt' && id.startsWith('delay')) return new Promise(resolve => { held[id] = resolve; });
          return {ok:true};
        },
        prepare:() => {
          ++prepareCount;
          CoreSpecPortal.closeAllPopups({restoreFocus:true});
          return btnTopViewMenu;
        }
      });
      window.addEventListener('keydown', e => actions.push(['background',e.key]));
      window.localAction = reason => guard.confirm(reason, () => actions.push(['run',reason]));
    });
    const request = (id,reason='timed',seconds=20) =>
      page.evaluate(data => guard.request(data),{id,reason,seconds});
    const local = reason => page.evaluate(r => localAction(r),reason);
    const log = () => page.evaluate(() => actions.splice(0));
    const opened = () => page.evaluate(() => guard.opened && draftDialog.open);
    const focus = () => page.evaluate(() => document.activeElement.id);
    const click = id => page.locator('#' + id).click();
    const key = name => page.keyboard.press(name);
    const effect = () => page.locator('#draftEffect').textContent();
    const minimize = page.locator('#draftMinimize');
    const nativeReasons = [
      ['timed', /10 秒/, '仍然收起', true],
      ['release', /立即释放/, '舍弃并收起', true],
      ['rebuild', /加速设置.*立即释放/, '舍弃并收起', true],
      ['exit', /退出核鉴/, '舍弃并退出', true],
      ['trayExit', /退出核鉴/, '舍弃并退出', false],
      ['trayElevate', /管理员权限/, '舍弃并切换', false]
    ];
    for (const [reason] of nativeReasons) {
      await request(reason,reason);
      assert.deepEqual(await log(), [[reason,'proceed']]);
    }
    await local('update');
    assert.deepEqual(await log(), [['run','update']]);
    assert.equal(await page.evaluate(() => prepareCount),0);
    await page.evaluate(() => {
      window.edits = ['治理参数','永久规则','处理器选核'];
      btnTopViewMenu.focus();
    });

    await request('first');
    assert.equal(await focus(),'draftContinue');
    assert.match(await effect(),/20 秒/);
    assert.equal(await page.locator('#draftKinds').textContent(),'治理参数、永久规则、处理器选核');
    await request('first');
    await request('second','exit');
    await local('elevate');
    await page.evaluate(() => guard.cancel('second'));
    assert.match(await effect(),/20 秒/);
    await key('Control+k'); await key('Control+f'); await key('1');
    await key('Shift+Tab');
    assert.equal(await focus(),'draftProceed');
    await key('Tab');
    assert.equal(await focus(),'draftContinue');
    await key('Escape');
    await page.waitForFunction(() => !guard.opened);
    assert.deepEqual(await log(),[['first','prompt'],['second','cancel'],['first','cancel']]);
    assert.equal(await focus(),'btnTopViewMenu');

    await request('backdrop');
    await page.mouse.click(5,5);
    assert.equal(await opened(),false);
    assert.deepEqual(await log(),[['backdrop','prompt'],['backdrop','cancel']]);
    await request('default');
    await key('Enter');
    assert.deepEqual(await log(),[['default','prompt'],['default','cancel']]);
    await request('delay-old');
    await page.evaluate(() => guard.cancel('delay-old'));
    await request('delay-new','exit');
    await page.evaluate(() => held['delay-old']({ok:false,errorCode:'STALE_CLOSE'}));
    assert.equal(await opened(),true);
    await page.evaluate(() => held['delay-new']({ok:false,errorCode:'STALE_CLOSE'}));
    assert.equal(await opened(),false);
    assert.deepEqual(await log(),[['delay-old','prompt'],['delay-new','prompt']]);
    await request('delay-timeout');
    await page.evaluate(() => held['delay-timeout']({ok:false,errorCode:'TIMEOUT'}));
    assert.equal(await opened(),true);
    await click('draftContinue');
    assert.deepEqual(await log(),[['delay-timeout','prompt'],['delay-timeout','cancel']]);

    for (const [i,[reason,expected,action,canMinimize]] of nativeReasons.entries()) {
      const width = [647,744,412,1440,360,647][i];
      await page.setViewportSize({width,height:453});
      await page.evaluate(n => {
        document.documentElement.dataset.palette = n%3===1 ? 'gold' : 'telemetry';
        document.documentElement.dataset.theme = n%3===2 ? 'light' : 'dark';
        LixingComponents.setReducedMotion(true);
      },i);
      await request(reason,reason,10);
      assert.match(await effect(),expected);
      assert.equal(await minimize.isVisible(),canMinimize);
      assert.equal(await page.locator('#draftProceed').textContent(),action);
      assert.equal(await focus(),'draftContinue');
      assert.ok(await page.evaluate(() => {
        const box = draftDialog.getBoundingClientRect();
        return box.left >= 0 && box.right <= innerWidth && box.top >= 0 && box.bottom <= innerHeight
          && [draftDialog,...draftDialog.querySelectorAll('button:not([hidden])')].every(el =>
            el.clientWidth >= el.scrollWidth && el.clientHeight >= el.scrollHeight);
      }),reason + ' overflows at ' + width);
      await click('draftProceed');
      assert.equal(await opened(),false);
      assert.equal(await page.locator('.lx-dialog-exit').count(),0);
      assert.deepEqual(await log(),[[reason,'prompt'],[reason,'proceed']]);
      if (canMinimize) {
        await request(reason,reason);
        await minimize.click();
        assert.deepEqual(await log(),[[reason,'prompt'],[reason,'minimize']]);
      }
    }

    for (const [reason,expected] of [['update',/更新/],['cache',/缓存/],['elevate',/管理员权限/]]) {
      await local(reason);
      assert.match(await effect(),expected);
      assert.equal(await minimize.isVisible(),false);
      await request('unexpected','release');
      await click('draftContinue');
      assert.deepEqual(await log(), [['unexpected','cancel']]);
      assert.equal(await focus(),'btnTopViewMenu');
      await local(reason);
      await click('draftProceed');
      assert.deepEqual(await log(),[['run',reason]]);
    }
    await page.close();
    const app = await browser.newPage({viewport:{width:744,height:520}});
    app.setDefaultTimeout(3500);
    app.on('pageerror', error => errors.push(error.message));
    await checkApp(app);
    assert.deepEqual(errors,[]);
    console.log('Draft guard: native and in-page choices, stale requests, keyboard, backdrop, themes and compact layout passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
