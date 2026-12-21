// Exercise the production controls with manually ordered replies (no native writes).
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1060, height:700}});
    page.setDefaultTimeout(3500);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(page, true, true, false, {sample:{}, ready:{browserHardwareAccel:false}});
    await page.locator('.nav-item[data-view=settings]').click();
    await page.evaluate(() => {
      const pass = chrome.webview.postMessage;
      window.queue = [];
      chrome.webview.postMessage = m => {
        if (m.cmd === 'settings.save' && !m.payload.tablePrefs) queue.push(m);
        else pass(m);
      };
    });
    const gpu = page.locator('#btnToggleGpuAccel');
    const label = () => page.locator('#gpuAccelStateLabel').innerText();
    const checked = () => gpu.getAttribute('aria-checked');
    const answer = async (index, ok, errorCode = 'OK', patch) =>
      page.evaluate(({index,ok,errorCode,patch}) => {
        const m = queue[index];
        pushMessage({type:'reply', reqId:m.reqId, ok, errorCode, message:ok?'仅本次有效':'磁盘未写入',
          data:patch || m.payload});
      }, {index,ok,errorCode,patch});
    const toast = page.locator('#toastStack');
    const summary = () => page.locator('#idleSummary').innerText();
    assert.match(await summary(), /20 秒后释放界面.*托盘提前释放。\s*进程网速：按需模式/);
    await gpu.click();
    assert.equal(await label(), '保存中');
    assert.match(await summary(), /保存中.*加速变更.*本次收起立即释放/);
    assert.equal(await toast.innerText(), '');
    await answer(0,false,'SETTINGS_WRITE_FAILED');
    assert.equal(await label(), '已关闭');
    assert.match(await summary(), /^收起 20 秒/);
    assert.equal(await checked(), 'false');
    assert.match(await toast.textContent(), /磁盘未写入/);
    assert.doesNotMatch(await toast.textContent(), /重新打开|已保存/);
    // The second write fails first; the first request is still live.
    await gpu.click(); await gpu.click();
    await answer(2,false);
    assert.equal(await label(), '保存中');
    await answer(1,true);
    assert.equal(await label(), '下次开启');
    assert.equal(await checked(), 'true');
    await gpu.click(); await gpu.click();
    await answer(4,true);
    await answer(3,true);
    assert.equal(await label(), '下次开启');
    assert.match(await summary(), /^因加速变更.*再打开时重建/);
    const close = page.locator('#btnToggleMinToTray');
    await close.click();
    assert.match(await summary(), /关闭将退出核鉴/);
    assert.doesNotMatch(await summary(), /进程网速|重建|提前释放/);
    await gpu.click();
    await answer(6,true);
    await answer(5,false);
    assert.equal(await close.getAttribute('aria-checked'), 'true');
    assert.equal(await label(), '已关闭');
    assert.match(await summary(), /^收起 20 秒/);

    await gpu.click();
    await page.evaluate(() => pushMessage({type:'settings.externalChanged',
      settings:{hardwareGpuAccel:false}, changedFields:['hardwareGpuAccel']}));
    await answer(7,true);
    assert.equal(await label(), '已关闭');
    await close.click();
    await answer(8,true,'SESSION_ONLY');
    const notice = page.locator('#settingsSessionNotice');
    assert.equal(await notice.isVisible(), true);
    assert.equal(await close.getAttribute('aria-checked'), 'false');
    assert.match(await summary(), /^关闭将退出核鉴/);
    await page.evaluate(() => pushMessage({type:'settings.externalChanged',
      settingsSessionOnly:false, settings:{minimizeToTrayOnClose:true}}));
    assert.equal(await notice.isVisible(), false);
    assert.equal(await close.getAttribute('aria-checked'), 'true');
    await page.locator('#sampleIntervalPills [data-interval-ms="100"]').click();
    await answer(9,true,'OK',{sampleIntervalMs:250});
    assert.equal(await page.locator('#sampleIntervalPills [aria-pressed=true]').getAttribute('data-interval-ms'), '250');

    const seconds = page.locator('#inputSampleIntervalSec');
    const slider = page.locator('#rangeSampleInterval');
    const intervals = () => page.evaluate(() => queue.slice(10).map(m => m.payload.sampleIntervalMs));
    // Focus alone does not own the value. Tab must not overwrite a newer
    // external setting or silently retry a rejected Enter submission.
    await seconds.focus();
    await page.evaluate(() => pushMessage({type:'settings.externalChanged',settings:{sampleIntervalMs:5000}}));
    assert.equal(await seconds.inputValue(),'5.0');
    await seconds.press('Tab');
    assert.deepEqual(await intervals(),[]);
    await seconds.fill('0.1');
    await seconds.press('Enter');
    await answer(10,false,'SETTINGS_WRITE_FAILED');
    assert.equal(await seconds.inputValue(),'5.0');
    await seconds.press('Tab');
    assert.deepEqual(await intervals(),[100]);

    // A normalized reply must not eat the next, still-uncommitted draft.
    await seconds.fill('0.125');
    await seconds.press('Enter');
    assert.equal(await seconds.inputValue(),'0.125');
    await seconds.fill('0.345');
    assert.deepEqual(await page.evaluate(() => {
      Object.defineProperty(document, 'hidden', {value:true, configurable:true});
      document.dispatchEvent(new Event('visibilitychange'));
      pushMessage({type:'lifecycle', state:'paused', suspensionId:'uncommitted-number'});
      delete document.hidden;
      document.dispatchEvent(new Event('visibilitychange'));
      pushMessage({type:'lifecycle', state:'active', isPaused:false});
      return sent.find(e => e.cmd === 'ui.suspending')?.payload;
    }), {id:'uncommitted-number', hasEdits:true, hidden:true});
    assert.equal(await seconds.evaluate(input => document.activeElement === input), true);
    await answer(11,true,'OK',{sampleIntervalMs:250});
    assert.equal(await seconds.inputValue(),'0.345');
    await seconds.press('Tab');
    await answer(12,true);
    assert.match(await page.locator('#streamStatusPill').innerText(),/0\.345s/);
    await seconds.fill('');
    await seconds.press('Tab');
    assert.equal(await seconds.inputValue(),'0.345');
    assert.deepEqual(await intervals(),[100,125,345]);

    // Drag from the pending 100ms preset to 5s. The old acknowledgement
    // arrives before release; only the new thumb position may be committed.
    await page.locator('#sampleIntervalPills [data-interval-ms="100"]').click();
    await slider.scrollIntoViewIfNeeded();
    const box = await slider.boundingBox();
    await page.mouse.move(box.x+6,box.y+box.height/2);
    await page.mouse.down();
    await page.mouse.move(box.x+box.width-4,box.y+box.height/2);
    // Some runtimes still report a visible document when the host pauses.
    assert.deepEqual(await slider.evaluate(input => {
      input.dispatchEvent(new Event('input', {bubbles:true}));
      pushMessage({type:'lifecycle', state:'paused', suspensionId:'drag'});
      pushMessage({type:'lifecycle', state:'active', isPaused:false});
      return sent.find(e => e.cmd === 'ui.suspending' && e.payload.id === 'drag')?.payload;
    }), {id:'drag', hasEdits:true, hidden:false});
    await answer(13,true);
    assert.equal(await seconds.inputValue(),'5.0');
    await page.waitForFunction(() => queue.length >= 15);
    await page.mouse.up();
    await answer(14,true);
    assert.deepEqual(await intervals(),[100,125,345,100,5000]);
    await slider.press('ArrowLeft');
    assert.equal(await slider.getAttribute('aria-valuetext'),'4.95 秒');
    await answer(15,true);
    assert.deepEqual(await intervals(),[100,125,345,100,5000,4950]);
    const follow = page.locator('#btnTrayFollowUp');
    assert.equal(await follow.getAttribute('aria-checked'), 'true');
    await follow.click();
    assert.equal(await follow.getAttribute('aria-checked'), 'false');
    let index = await page.evaluate(() => queue.findLastIndex(m => m.payload.trayFollowUp === false));
    assert.ok(index >= 0);
    await answer(index, false, 'SETTINGS_WRITE_FAILED');
    assert.equal(await follow.getAttribute('aria-checked'), 'true');
    await follow.click();
    await answer(index + 1, true);
    assert.equal(await follow.getAttribute('aria-checked'), 'false');

    const idle = page.getByRole('combobox', {name:'空闲界面自动释放'});
    assert.equal(await idle.getAttribute('aria-describedby'), 'idleSummary');
    await idle.press('End');
    await idle.press('Enter');
    assert.match(await summary(), /保存中.*保留界面.*托盘单次释放/);
    await page.locator('#btnToggleNetTraceMode').click();
    assert.match(await summary(), /进程网速：保存中.*持续模式/);
    await answer(index + 3, true);
    await answer(index + 2, false);
    assert.match(await summary(), /^收起 20 秒.*\n进程网速：持续模式.*需管理员权限和可用通道/);
    await page.evaluate(() => pushMessage({type:'settings.externalChanged', settings:{l2IdleDisposeSec:0}}));
    assert.match(await summary(), /^收起到托盘后立即释放界面/);
    assert.equal(await page.locator('#idleCloseEffect').getAttribute('title'), '');
    await page.evaluate(() => pushMessage({type:'settings.externalChanged', settings:{l2IdleDisposeSec:10}}));
    assert.match(await summary(), /^收起 10 秒/);

    const narrow = await browser.newPage({viewport:{width:647,height:453},deviceScaleFactor:1.75});
    narrow.on('pageerror', e => errors.push(e.stack));
    narrow.setDefaultTimeout(3500);
    await require('./ui-fixture.cjs')(narrow, false, true, false, {sample:{}, ready:{
      browserHardwareAccel:true, settings:{hardwareGpuAccel:true, l2IdleDisposeSec:-1, netTraceMode:'always_on'}
    }});
    await narrow.locator('.nav-item[data-view=settings]').click();
    const effect = narrow.locator('#idleCloseEffect');
    assert.match(await effect.innerText(), /保留界面.*不自动释放/);
    assert.match(await effect.getAttribute('title'), /释放已收起的主控台/);
    await narrow.locator('#btnToggleGpuAccel').click();
    assert.match(await effect.innerText(), /加速变更.*本次收起立即释放/);
    await narrow.locator('#btnToggleGpuAccel').click();
    assert.match(await effect.innerText(), /^收起后保留界面/);
    const trigger = narrow.getByRole('combobox', {name:'空闲界面自动释放'});
    for (const width of [647,1221,1440,550]) {
      await narrow.setViewportSize({width,height:453});
      await trigger.scrollIntoViewIfNeeded();
      assert.ok(await trigger.evaluate(el => {
        const summary = document.getElementById('idleSummary');
        const text = summary.getBoundingClientRect(), box = el.getBoundingClientRect();
        return text.left >= 0 && box.right <= innerWidth && (text.right <= box.left || text.bottom <= box.top)
          && [summary,el,el.querySelector('[data-lx-part=value]')].every(e => e.clientWidth >= e.scrollWidth);
      }), 'summary and long select label fit at ' + width);
    }
    // Verify preferEfficiencyCores toggle & rollback on hybrid CPU.
    const eff = narrow.locator('#btnTogglePreferEfficiencyCores');
    const effLabel = () => narrow.locator('#preferEfficiencyCoresStateLabel').innerText();
    assert.equal(await eff.getAttribute('aria-checked'), 'true');
    assert.equal(await effLabel(), '已开启');
    await narrow.evaluate(() => {
      window.effQueue = [];
      const orig = chrome.webview.postMessage;
      chrome.webview.postMessage = m => {
        if (m.cmd === 'settings.save' && 'preferEfficiencyCores' in m.payload) window.effQueue.push(m);
        else orig(m);
      };
    });
    await eff.click();
    assert.equal(await effLabel(), '保存中');
    await narrow.evaluate(() => {
      const m = window.effQueue[0];
      pushMessage({type:'reply', reqId:m.reqId, ok:false, errorCode:'SETTINGS_WRITE_FAILED', message:'磁盘未写入', data:m.payload});
    });
    assert.equal(await eff.getAttribute('aria-checked'), 'true');
    assert.equal(await effLabel(), '已开启');

    // Verify non-hybrid (no P/E cores) CPU disables the switch cleanly without writing settings.save.
    const uniformPage = await browser.newPage({viewport:{width:1060, height:700}});
    uniformPage.setDefaultTimeout(3500);
    uniformPage.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(uniformPage, false, true, false, {
      sample: {
        cpu: {
          timePct: 25, utilityPct: 25, equivCores: 1, userPct: 20, kernelPurePct: 4, dpcPct: 1, isrPct: 0,
          currentFreqGhz: 3.8, baseClockGhz: 3.6, logicalCores: 4, isHeterogeneous: false, pCoreCount: 0, eCoreCount: 0,
          cores: [20, 30, 25, 25].map((totalPct, index) => ({
            index, totalPct, label: 'C' + index, cluster: 'U', userPct: totalPct - 5, kernelPurePct: 4, dpcPct: 1, isrPct: 0, freqGhz: 3.8
          }))
        }
      },
      ready: { browserHardwareAccel: false }
    });
    await uniformPage.locator('.nav-item[data-view=settings]').click();
    const uEff = uniformPage.locator('#btnTogglePreferEfficiencyCores');
    assert.equal(await uEff.isDisabled(), true);
    assert.equal(await uEff.getAttribute('aria-disabled'), 'true');
    assert.equal(await uEff.getAttribute('aria-checked'), 'false');
    assert.equal(await uniformPage.locator('#preferEfficiencyCoresStateLabel').innerText(), '不适用');
    assert.match(await uniformPage.locator('#preferEfficiencyCoresDesc').innerText(), /无 P\/E/);
    const savesBefore = await uniformPage.evaluate(() => window.sent.filter(m => m.cmd === 'settings.save').length);
    await uEff.click({ force: true });
    const savesAfter = await uniformPage.evaluate(() => window.sent.filter(m => m.cmd === 'settings.save').length);
    assert.equal(savesAfter, savesBefore);
    await uniformPage.close();

    // Verify degraded hybrid topology (all cpuSetId == 0) also disables the switch cleanly.
    const degradedPage = await browser.newPage({viewport:{width:1060, height:700}});
    degradedPage.setDefaultTimeout(3500);
    degradedPage.on('pageerror', e => errors.push(e.stack));
    await degradedPage.addInitScript(() => {
      const c = {};
      let wv;
      Object.defineProperty(c, 'webview', {
        configurable: true, enumerable: true,
        get: () => wv,
        set: (v) => {
          if (v && typeof v.addEventListener === 'function') {
            const origAdd = v.addEventListener.bind(v);
            v.addEventListener = (type, listener) => origAdd(type, evt => {
              const d = evt?.data;
              if (d?.type === 'reply' && d?.data?.topology?.cores) {
                d.data.topology = {
                  ...d.data.topology,
                  isHeterogeneous: true, pCoreCount: 2, eCoreCount: 2, clusterFilterSupported: false,
                  cores: d.data.topology.cores.map(c => ({ ...c, cpuSetId: 0 }))
                };
              }
              listener(evt);
            });
          }
          wv = v;
        }
      });
      window.chrome = c;
    });
    await require('./ui-fixture.cjs')(degradedPage, false, true, false, { sample: {}, ready: { browserHardwareAccel: false } });
    await degradedPage.locator('.nav-item[data-view=settings]').click();
    const dEff = degradedPage.locator('#btnTogglePreferEfficiencyCores');
    assert.equal(await dEff.isDisabled(), true);
    assert.equal(await dEff.getAttribute('aria-disabled'), 'true');
    assert.equal(await dEff.getAttribute('aria-checked'), 'false');
    assert.equal(await degradedPage.locator('#preferEfficiencyCoresStateLabel').innerText(), '不适用');
    await degradedPage.close();

    assert.deepEqual(errors, []);
    console.log('Preferences: rollback, reversed acks, normalization, session-only, external changes, interval drafts, drag and tray policy passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
