// Drive the production renderer with messages from a reused controller.
// Only the fake bridge receives commands; no login or governance changes.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

function governance(enabled, threshold = 85) {
  return {
    config: {
      masterEnabled: enabled,
      proBalance: {
        enabled, cpuTotalThresholdPct:80, processCpuThresholdPct:10, triggerHoldSec:3,
        restoreTotalThresholdPct:60, restoreHoldSec:5, cooldownSec:15,
        excludeServices:true, excludeForeground:true, action:'below_normal'
      },
      smartTrim: {enabled:false, ramThresholdPct:threshold, minWorkingSetMb:512,
        cooldownMin:10, excludeForeground:true},
      performanceMode: {enabled:false, targetPlanGuid:null},
      rules:[], cpuLimiterRules:[], watchdogRules:[]
    },
    summary: {masterEnabled:enabled, proBalanceEnabled:enabled},
    powerPlans:[], activeRestraints:[], actionLog:[]
  };
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1440,height:900}});
    page.setDefaultTimeout(3500);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(page, true, true, false);
    const $ = sel => page.locator(sel);
    await page.evaluate(() => {
      window.setHidden = value => {
        if (value) Object.defineProperty(document,'hidden',{value:true,configurable:true});
        else delete document.hidden;
        document.dispatchEvent(new Event('visibilitychange'));
      };
      window.hideConsole = suspensionId => {
        setHidden(true);
        pushMessage({type:'lifecycle',state:'paused',suspensionId});
      };
      window.activateConsole = (isPaused = false) => pushMessage({type:'lifecycle',state:'active',isPaused});
    });
    const view = $('#btnTopViewMenu');
    const focus = () => page.evaluate(() => document.activeElement.id || document.activeElement.tagName);
    for (const visibleFirst of [true, false]) {
      await view.press('Enter');
      await page.keyboard.press('ArrowDown');
      assert.equal(await $('.portal-menu-item:focus').count(), 1);
      await page.evaluate(() => hideConsole());
      assert.equal(await focus(), 'BODY');
      await page.evaluate(first => first ? setHidden(false) : activateConsole(), visibleFirst);
      assert.equal(await focus(), 'BODY');
      await page.evaluate(first => first ? activateConsole() : setHidden(false), visibleFirst);
      assert.equal(await focus(), 'btnTopViewMenu');
      assert.equal(await view.getAttribute('aria-expanded'), 'false');
    }
    // A later selection owns focus; do not retry a discarded restoration.
    await view.press('Enter');
    await page.evaluate(() => { hideConsole(); setHidden(false); procSearch.focus(); activateConsole(); });
    assert.equal(await focus(), 'procSearch');
    await page.keyboard.press('ArrowDown');
    await page.evaluate(() => { hideConsole(); setHidden(false); activateConsole(); });
    assert.equal(await page.evaluate(() => document.activeElement.dataset.key), '567:123');
    await view.press('Enter');
    await page.evaluate(() => {
      hideConsole(); btnTopViewMenu.hidden = true; setHidden(false); activateConsole();
      btnTopViewMenu.hidden = false; activateConsole();
    });
    assert.equal(await focus(), 'BODY');
    // A row is a valid anchor only for that exact process instance.
    const row = $('#procTableBody tr[data-key]').first();
    for (const reused of [false, true]) {
      await row.dispatchEvent('contextmenu', {clientX:200, clientY:200});
      assert.equal(await $('.portal-menu-item:focus').count(), 1);
      await row.evaluate((tr, change) => {
        hideConsole();
        if (change) tr.dataset.key = '567:456';
        setHidden(false); activateConsole();
        tr.dataset.key = '567:123';
      }, reused);
      assert.equal(await focus(), reused ? 'BODY' : 'TR');
    }
    await row.dispatchEvent('contextmenu', {clientX:200, clientY:200});
    await page.evaluate(() => {
      hideConsole();
      pushFrame({...sample, processes:[]});
      setHidden(false); activateConsole();
    });
    assert.equal(await row.count(), 0);
    assert.equal(await focus(), 'BODY');
    await page.evaluate(() => pushFrame(sample));
    await view.press('Enter');
    await page.evaluate(() => {
      hideConsole();
      Object.defineProperty(document, 'hasFocus', {value:() => false, configurable:true});
      setHidden(false); activateConsole();
      delete document.hasFocus;
    });
    assert.equal(await focus(), 'BODY');
    await page.evaluate(initial => {
      fixture['autostart.status'] = {data:{mode:'standard', enabled:true}};
      pushMessage({type:'governance.changed', data:initial});
    }, governance(false));
    await $('.nav-item[data-view=settings]').click();
    await page.waitForSelector('input[name=autoStartMode][value=standard]:checked', {state:'attached'});
    const findMaster = async action => {
      await page.keyboard.press('Control+k');
      await $('#cmdInput').fill('智能治理总开关');
      await $('#cmdList').getByText(action + '智能治理总开关', {exact:true}).waitFor();
    };
    await findMaster('开启');
    await page.evaluate(current => {
      hideConsole();
      const status = {mode:'off', enabled:false};
      fixture['autostart.status'] = {data:status};
      fixture['governance.getState'] = {data:current};
      setHidden(false);
      activateConsole(true);
      pushMessage({type:'settings.externalChanged', settings:{trayFollowUp:false}, isPaused:true});
      pushMessage({type:'autostart.changed', autoStart:status, autoStartStatus:status});
      pushMessage({type:'governance.changed', data:current});
    }, governance(true));
    // An open palette cannot continue to offer a stale command on resume.
    if (await $('#cmdModal').isVisible()) {
      await $('#cmdList').getByText('关闭智能治理总开关', {exact:true}).waitFor();
      assert.equal(await $('#cmdList').getByText('开启智能治理总开关', {exact:true}).count(), 0);
      await page.keyboard.press('Escape');
    }
    assert.equal(await $('input[name=autoStartMode]:checked').inputValue(), 'off');
    assert.match(await $('#autoStartModeDesc').innerText(), /不自动启动/);
    assert.equal(await $('#btnTrayFollowUp').getAttribute('aria-checked'), 'false');
    assert.equal(await $('#appShell').getAttribute('data-stream-mode'), 'paused');
    assert.match(await $('#railBalance').innerText(), /守护中/);
    await findMaster('关闭');
    await page.keyboard.press('Escape');

    // Editing SmartTrim must not undo a newer tray change to ProBalance.
    await $('.nav-item[data-view=governance]').click();
    const threshold = $('#govTrim input[name=ramThresholdPct]');
    const balance = $('#govBalance [role=switch]').first();
    assert.equal(await threshold.inputValue(), '85');
    assert.equal(await balance.getAttribute('aria-checked'), 'true');
    await page.evaluate(() => {
      hideConsole('clean');
      setHidden(false);
      activateConsole();
    });
    await threshold.fill('71');
    await page.evaluate(({current, saved}) => {
      // The host's pause can beat visibilitychange, including on a fresh
      // WebView2 controller. Confirm once and keep the original edit state.
      pushMessage({type:'lifecycle',state:'paused',suspensionId:'draft'});
      setHidden(true);
      setHidden(true);
      fixture['governance.getState'] = {data:current};
      fixture['governance.saveConfig'] = {data:saved};
      activateConsole();
      setHidden(false);
      pushMessage({type:'settings.externalChanged', settings:{}, isPaused:false});
      pushMessage({type:'governance.changed', data:current});
    }, {current:governance(false), saved:governance(false,71)});
    assert.deepEqual(await page.evaluate(() => sent.filter(e => e.cmd === 'ui.suspending').map(e => e.payload)),
      [{id:'clean', hasEdits:false, hidden:true}, {id:'draft', hasEdits:true, hidden:false},
       {id:'draft', hasEdits:true, hidden:true}]);
    assert.deepEqual(await page.evaluate(() => {
      pushMessage({type:'lifecycle',state:'paused',suspensionId:'cancelled'});
      activateConsole();
      setHidden(true);
      setHidden(false);
      return sent.filter(e => e.cmd === 'ui.suspending' && e.payload.id === 'cancelled').map(e=>e.payload.hidden);
    }), [false]);
    assert.equal(await $('#govMasterStateBadge').innerText(), '待机');
    assert.equal(await balance.getAttribute('aria-checked'), 'false');
    assert.equal(await threshold.inputValue(), '71');
    assert.equal(await $('#govDirtyStatus').innerText(), '已修改 1 项');
    await $('#govSave').click();
    await page.waitForFunction(() => govDirtyStatus.dataset.dirty === 'false');
    const writes = () => page.evaluate(() => sent.filter(e =>
      e.cmd === 'governance.saveConfig' || e.cmd === 'autostart.set'));
    const trimEdit = {cmd:'governance.saveConfig', payload:{smartTrim:{ramThresholdPct:71}}};
    assert.deepEqual(await writes(), [trimEdit]);

    // An edit within ProBalance does not own the other fields of the same card.
    const cpu = $('#govBalance input[name=cpuTotalThresholdPct]');
    await cpu.fill('93');
    const saved = governance(true, 71);
    saved.config.proBalance.cpuTotalThresholdPct = 93;
    await page.evaluate(({current, saved}) => {
      pushMessage({type:'lifecycle', state:'paused'});
      fixture['governance.getState'] = {data:current};
      fixture['governance.saveConfig'] = {data:saved};
      pushMessage({type:'lifecycle', state:'active', isPaused:false});
      pushMessage({type:'governance.changed', data:current});
    }, {current:governance(true, 71), saved});
    assert.equal(await $('#govMasterStateBadge').innerText(), '运行中');
    assert.equal(await balance.getAttribute('aria-checked'), 'true');
    assert.equal(await cpu.inputValue(), '93');
    assert.equal(await $('#govDirtyStatus').innerText(), '已修改 1 项');
    await $('#govSave').click();
    await page.waitForFunction(() => govDirtyStatus.dataset.dirty === 'false');
    assert.deepEqual(await writes(), [trimEdit,
      {cmd:'governance.saveConfig', payload:{proBalance:{cpuTotalThresholdPct:93}}}]);
    assert.equal(await threshold.inputValue(), '71');
    assert.equal(await balance.getAttribute('aria-checked'), 'true');

    // Keep a draft typed after a submit, even when it reverts to the previous
    // persisted value. GovernanceSession.Changed pushes before the save reply.
    await page.evaluate(() => {
      const send = chrome.webview.postMessage;
      chrome.webview.postMessage = message => {
        if (message.cmd === 'governance.saveConfig' || message.cmd === 'autostart.status') {
          window.held = message;
        } else send(message);
      };
    });
    async function assertInFlightDraft(tag) {
      assert.equal(await $('#govDirtyStatus').innerText(), '已修改 1 项');
      assert.equal(await page.evaluate(id => {
        pushMessage({type:'window.closeCheck', id, reason:'timed', seconds:20});
        return document.getElementById('draftDialog').open;
      }, tag), true);
      await $('#draftContinue').click();
      assert.equal(await page.evaluate(id => {
        pushMessage({type:'lifecycle', state:'paused', suspensionId:id});
        pushMessage({type:'lifecycle', state:'active', isPaused:false});
        return sent.find(e => e.cmd === 'ui.suspending' && e.payload.id === id)?.payload.hasEdits;
      }, tag), true);
    }
    for (const [submitted, draft] of [[87,90], [82,87]]) {
      await cpu.fill(String(submitted));
      await $('#govSave').click();
      assert.deepEqual(await page.evaluate(() => held.payload),
        {proBalance:{cpuTotalThresholdPct:submitted}});
      assert.equal(await $('#govSave').isDisabled(), true);
      assert.equal(await $('#govReset').isDisabled(), true);
      assert.equal(await cpu.isEditable(), true);
      await cpu.fill(String(draft));
      await assertInFlightDraft('pending-' + submitted);
      saved.config.proBalance.cpuTotalThresholdPct = submitted;
      await page.evaluate(data => {
        pushMessage({type:'governance.changed', data:structuredClone(data)});
        pushMessage({type:'reply', reqId:held.reqId, ok:true, data});
        delete window.held;
      }, saved);
      assert.equal(await cpu.inputValue(), String(draft));
      assert.equal(await $('#govDirtyStatus').innerText(), '已修改 1 项');
      assert.equal(await $('#govSave').isEnabled(), true);
    }
    await $('#govReset').click();
    assert.equal(await cpu.inputValue(), '82');
    await cpu.fill('78');
    await $('#govSave').click();
    await cpu.fill('82');
    await assertInFlightDraft('pending-failure');
    await page.evaluate(() => {
      pushMessage({type:'reply', reqId:held.reqId, ok:false, errorCode:'WRITE_FAILED'});
      delete window.held;
    });
    await page.waitForFunction(() => document.getElementById('govDirtyStatus').dataset.dirty === 'false');
    assert.equal(await cpu.inputValue(), '82');
    assert.equal(await $('#govSave').isDisabled(), true);

    // A status query issued before the tray edit may return after its event.
    await $('.nav-item[data-view=settings]').click();
    await page.waitForFunction(() => window.held?.cmd === 'autostart.status');
    await page.evaluate(() => {
      pushMessage({type:'autostart.changed', autoStart:{mode:'standard', enabled:true}});
      pushMessage({type:'reply', reqId:held.reqId, ok:true, data:{mode:'off', enabled:false}});
      delete window.held;
    });
    assert.equal(await $('input[name=autoStartMode]:checked').inputValue(), 'standard');
    assert.match(await $('#autoStartModeDesc').innerText(), /标准权限/);

    // Refresh both the label and the actual C40 action without losing focus.
    await findMaster('关闭');
    const off = governance(false, 71);
    off.config.proBalance.cpuTotalThresholdPct = 82;
    await page.evaluate(data => pushMessage({type:'governance.changed', data}), off);
    await $('#cmdList').getByText('开启智能治理总开关', {exact:true}).waitFor();
    assert.equal(await page.evaluate(() => document.activeElement.id), 'cmdInput');
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => window.held?.cmd === 'governance.saveConfig');
    assert.deepEqual(await page.evaluate(() => held.payload), {masterEnabled:true});
    off.config.masterEnabled = off.summary.masterEnabled = true;
    await page.evaluate(data => pushMessage({type:'reply', reqId:held.reqId, ok:true, data}), off);
    assert.equal(await $('#govMasterStateBadge').textContent(), '运行中');
    assert.deepEqual(errors, []);
    console.log('Resume: popup focus, both visibility orders, tray startup, pause, governance, command menu and independent draft passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
