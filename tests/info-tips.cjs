// Feature info badges and the "运行中校准亲和性" switch on production markup;
// only the in-memory bridge answers. C30 hover / keyboard focus, C10 click,
// Esc focus return, no draft side effects, and the switch's partial payload.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1440,height:900}});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await loadUI(page, true, true, false);
    await page.evaluate(() => {
      window.govData = recal => ({config:{
        masterEnabled:false, recalibrateAffinity:recal,
        proBalance:{enabled:false,excludeForeground:true,cpuTotalThresholdPct:80,processCpuThresholdPct:10,triggerHoldSec:3,
          restoreTotalThresholdPct:60,restoreHoldSec:5,cooldownSec:15,excludeServices:true,action:'below_normal'},
        smartTrim:{enabled:false,excludeForeground:true,ramThresholdPct:85,minWorkingSetMb:512,cooldownMin:10},
        performanceMode:{enabled:false,targetPlanGuid:null},
        rules:[{id:'1',pattern:'Example.exe',matchMode:'name',enabled:true}],cpuLimiterRules:[],watchdogRules:[]
      },summary:{},powerPlans:[]});
      fixture['governance.getState'] = {data:govData(false)};
      fixture['process.ruleTargets'] = {data:[]};
      pushFrame(govData(false),'governance.changed');
    });
    const $ = selector => page.locator(selector);
    const seen = new Set();
    const collect = async () => (await page.$$eval('.info-tip', els => els.map(e => e.dataset.info))).forEach(k => seen.add(k));
    const tooltipText = () => page.evaluate(() => {
      const tip = [...document.querySelectorAll('[role=tooltip].info-tip__tooltip')].find(t => !t.hidden);
      return tip ? tip.textContent : null;
    });
    const openPanel = () => page.evaluate(() => {
      const panel = [...document.querySelectorAll('.info-tip__panel')].find(p => !p.hidden);
      return panel ? {label:panel.getAttribute('aria-label'), text:panel.textContent,
        focusInside:panel.contains(document.activeElement)} : null;
    });

    await $('.nav-item[data-view=governance]').click();
    await $('#govBalance .info-tip').first().waitFor();
    await collect();

    // Every badge is a named, focusable native button outside any switch.
    const shape = await page.$$eval('.info-tip', els => els.filter(e => e.getClientRects().length).map(e => ({
      tag:e.tagName, type:e.type, label:e.getAttribute('aria-label'), text:e.textContent.trim(),
      inSwitch:Boolean(e.parentElement.closest('[role=switch]'))
    })));
    assert.equal(shape.length, 18, 'master + ProBalance 10 + SmartTrim 5 + performance 2');
    for (const s of shape) {
      assert.equal(s.tag, 'BUTTON'); assert.equal(s.type, 'button');
      assert.match(s.label, /说明$/); assert.equal(s.text, ''); assert.equal(s.inSwitch, false);
    }

    // Hover → C30 one-liner, not a dialog.
    const trigger = $('#govBalance .info-tip[data-info="pb.excludeForeground"]');
    const dirty = () => page.locator('#govDirtyStatus').textContent();
    const fgSwitch = page.getByRole('switch',{name:'排除前台进程'}).first();
    const before = await fgSwitch.getAttribute('aria-checked');
    await trigger.hover();
    await page.waitForFunction(() => [...document.querySelectorAll('.info-tip__tooltip')].some(t => !t.hidden));
    assert.match(await tooltipText(), /前台窗口/);
    assert.equal(await openPanel(), null);

    // Click → C10 detail with focus inside; tooltip retracts; switch and draft untouched.
    await trigger.click();
    await page.waitForFunction(() => [...document.querySelectorAll('.info-tip__panel')].some(p => !p.hidden));
    let panel = await openPanel();
    assert.equal(panel.label, '排除前台进程（ProBalance）说明');
    assert.match(panel.text, /游戏帧率/);
    assert.ok(panel.focusInside, 'popover takes focus');
    assert.equal(await trigger.getAttribute('aria-expanded'), 'true');
    assert.equal(await tooltipText(), null);
    assert.equal(await fgSwitch.getAttribute('aria-checked'), before);
    assert.equal(await dirty(), '已保存');

    // Esc closes and returns focus to the badge (not to the drawer/replay stack).
    await page.keyboard.press('Escape');
    await page.waitForFunction(() => ![...document.querySelectorAll('.info-tip__panel')].some(p => !p.hidden));
    assert.ok(await trigger.evaluate(el => el === document.activeElement), 'focus returned to badge');
    assert.equal(await trigger.getAttribute('aria-expanded'), 'false');
    assert.ok(await page.evaluate(() => document.getElementById('view-governance').classList.contains('active')));

    // Keyboard: Tab onto the next badge shows its tooltip; Enter / Space open the popover.
    await page.mouse.move(5, 5);
    const next = $('#govBalance .info-tip[data-info="pb.cpuTotalThresholdPct"]');
    await next.focus();
    await page.keyboard.press('Shift+Tab');
    await page.keyboard.press('Tab');
    assert.ok(await next.evaluate(el => el === document.activeElement));
    await page.waitForFunction(() => [...document.querySelectorAll('.info-tip__tooltip')].some(t => !t.hidden && t.textContent.includes('80%')));
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => [...document.querySelectorAll('.info-tip__panel')].some(p => !p.hidden));
    assert.match((await openPanel()).text, /调低会让 ProBalance 更早出手/);
    await page.keyboard.press('Escape');
    assert.ok(await next.evaluate(el => el === document.activeElement));
    await page.keyboard.press('Space');
    await page.waitForFunction(() => [...document.querySelectorAll('.info-tip__panel')].some(p => !p.hidden));
    // Opening another badge closes the first popover (single open detail).
    await $('#govTrim .info-tip[data-info="trim.enabled"]').click();
    await page.waitForFunction(() => [...document.querySelectorAll('.info-tip__panel')].filter(p => !p.hidden).length === 1);
    assert.match((await openPanel()).label, /SmartTrim/);
    await page.mouse.click(1400, 880);
    await page.waitForFunction(() => ![...document.querySelectorAll('.info-tip__panel')].some(p => !p.hidden));
    assert.equal(await dirty(), '已保存');

    // Master switch badge sits beside, not inside, the immediate switch.
    assert.equal(await page.evaluate(() => govMaster.nextElementSibling?.dataset.info), 'gov.master');

    // Permanent rules: recalibrate switch + admin note.
    await $('[data-gov-tab=rules]').click();
    const recal = page.getByRole('switch',{name:'运行中校准亲和性'});
    await recal.waitFor();
    await collect();
    assert.equal(await recal.getAttribute('aria-checked'), 'false');
    assert.ok(await recal.isEnabled());
    const note = $('#govAdminNote');
    assert.equal(await note.getAttribute('data-tone'), 'info');
    assert.match(await note.innerText(), /管理员身份运行时.*反作弊.*用户目录/s);
    assert.ok(await $('#govAdminSkip').isVisible(), 'non-elevated skip line');
    await page.evaluate(() => pushFrame({...sample, network:{...sample.network, isElevated:true}}));
    await page.waitForFunction(() => govAdminSkip.hidden);
    await page.evaluate(() => pushFrame({...sample, network:{...sample.network, isElevated:false}}));
    await page.waitForFunction(() => !govAdminSkip.hidden);

    const saves = () => page.evaluate(() => sent.filter(m => m.cmd === 'governance.saveConfig').map(m => m.payload));
    await page.evaluate(() => { fixture['governance.saveConfig'] = {data:govData(true), delay:60}; });
    await recal.click();
    assert.ok(await recal.isDisabled(), 'locked while writing');
    await page.waitForFunction(() => govRecalibrate.getAttribute('aria-checked') === 'true' && !govRecalibrate.disabled);
    assert.deepEqual(await saves(), [{recalibrateAffinity:true}]);
    // Failure falls back to the confirmed value.
    await page.evaluate(() => { fixture['governance.saveConfig'] = {ok:false, errorCode:'IO_ERROR', message:'写入失败'}; });
    await recal.click();
    await page.waitForFunction(() => !govRecalibrate.disabled);
    assert.equal(await recal.getAttribute('aria-checked'), 'true');
    assert.deepEqual((await saves()).at(-1), {recalibrateAffinity:false});
    // A host push (e.g. tray) updates it without a write.
    await page.evaluate(() => pushFrame(govData(false),'governance.changed'));
    await page.waitForFunction(() => govRecalibrate.getAttribute('aria-checked') === 'false');
    assert.equal((await saves()).length, 2);
    // Replay disables it.
    await page.evaluate(() => document.activeElement?.blur());
    await page.keyboard.press('[');
    await page.waitForFunction(() => govRecalibrate.disabled);
    await page.keyboard.press('Escape');
    await page.waitForFunction(() => !govRecalibrate.disabled);

    // Rule editor: every single-name field has a badge; switches keep their names.
    await $('[data-new-rule=Rule]').click();
    await $('.re-target-input').waitFor();
    await collect();
    for (const key of ['rule.enabled','rule.cpuPriority','rule.ioPriority','rule.memoryPriority','rule.priorityBoostDisabled',
      'rule.ecoMode','rule.recalibrateAffinity','rule.maxInstances','rule.instanceBalance','rule.excludeFromProBalance','rule.performanceMode',
      'rule.passThrough','rule.disallowed','rule.keepRunning','rule.note','rule.gpuPriority','rule.affinity'])
      assert.equal(await $('#govEditor .info-tip[data-info="' + key + '"]').count(), 1, key);
    const balance = $('#govEditor').getByRole('switch',{name:'多实例核均衡'});
    await $('#govEditor .info-tip[data-info="rule.instanceBalance"]').click();
    assert.match((await openPanel()).text, /物理核/);
    await page.keyboard.press('Escape');
    assert.equal(await balance.getAttribute('aria-checked'), 'false');
    const draft = await page.evaluate(() => { pushMessage({type:'lifecycle',state:'paused',suspensionId:'tip'});
      const r = sent.filter(m => m.cmd === 'ui.suspending').at(-1)?.payload;
      pushMessage({type:'lifecycle',state:'active',isPaused:false}); return r; });
    assert.equal(draft.hasEdits, false, 'opening a badge is not an edit');
    await balance.click();
    assert.equal(await balance.getAttribute('aria-checked'), 'true');
    await $('#govCancel').click();
    await page.locator('#draftContinue, #draftProceed').first().waitFor({state:'attached'}).catch(() => {});
    if (await page.evaluate(() => draftDialog.open)) await $('#draftProceed').click();

    await $('[data-gov-tab=automation]').click();
    await $('[data-new-rule=Limiter]').click();
    await $('.re-target-input').waitFor();
    await collect();
    await $('#govCancel').click();
    await $('[data-new-rule=Watchdog]').click();
    await $('.re-target-input').waitFor();
    await collect();
    await $('#govCancel').click();

    // Inspector: four priority groups and two mode readouts; copy-out unchanged.
    await page.evaluate(() => {
      fixture['process.inspect'] = {data:{...sample.processes[0], readReason:'ok', priorityName:'标准', ioPriority:2,
        memoryPriority:5, gpuPriority:2, isCritical:false, isEcoMode:false, priorityBoostDisabled:false}};
    });
    await $('.nav-item[data-view=overview]').click();
    await $('#procTableBody tr[data-key="567:123"]').click();
    await $('#inspectorDrawer.open #drawerCpuPrioGroup .info-tip').waitFor();
    await collect();
    for (const key of ['drawer.cpu','drawer.io','drawer.memory','drawer.gpu','drawer.eco','drawer.boost'])
      assert.equal(await $('#drawerBody .info-tip[data-info="' + key + '"]').count(), 1, key);
    const cpuTip = $('#drawerBody .info-tip[data-info="drawer.cpu"]');
    await cpuTip.click();
    assert.match((await openPanel()).text, /当前这个进程实例/);
    // Space while reading a popover must not trigger global sample freeze or close the popover.
    const freezeBefore = await page.evaluate(() => sent.filter(m => m.cmd === 'telemetry.pause' || m.cmd === 'telemetry.resume').length);
    await page.keyboard.press('Space');
    const freezeAfter = await page.evaluate(() => sent.filter(m => m.cmd === 'telemetry.pause' || m.cmd === 'telemetry.resume').length);
    assert.equal(freezeAfter, freezeBefore, 'Space inside info popover must not toggle freeze');
    assert.ok((await openPanel()).text.length > 0, 'Space must keep the info popover open');
    await page.keyboard.press('Escape');
    assert.ok(await page.evaluate(() => inspectorDrawer.classList.contains('open')), 'Esc closed only the popover');
    assert.ok(await cpuTip.evaluate(el => el === document.activeElement));
    // Closing the drawer immediately dismisses any open info popover inside it.
    await cpuTip.click();
    assert.ok((await openPanel()).text.length > 0);
    await $('#btnCloseDrawer').click();
    assert.equal(await page.evaluate(() => document.querySelectorAll('.info-tip__panel:not([hidden])').length), 0);
    // Re-open briefly to verify copy-out text is unaffected.
    await $('#procTableBody tr[data-key="567:123"]').click();
    await $('#copyScheduling').waitFor();
    await $('#copyScheduling').click();
    const copied = await page.evaluate(() => window.copied);
    assert.match(copied, /CPU 优先级：标准/);
    assert.doesNotMatch(copied, /说明/);

    // No registered description is orphaned.
    const keys = await page.evaluate(() => CoreSpecInfoTips.keys());
    assert.deepEqual(keys.filter(k => !seen.has(k)), []);
    // Closed editors release their controllers and floating nodes automatically without manual sweep.
    assert.equal(await page.evaluate(() =>
      [...document.querySelectorAll('.info-tip__panel')]
        .filter(p => !document.querySelector('.info-tip[aria-controls="' + p.id + '"]')).length), 0);
    assert.deepEqual(errors, []);
    console.log('Info badges: hover/focus tooltip, click popover, Esc focus return, no draft side effects; recalibrate switch payload passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
