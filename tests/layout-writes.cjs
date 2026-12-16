// Real DOM and lifecycle, synthetic IPC only. A close is not a layout edit.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM, args: ['--disable-gpu']});
  try {
    const p = await browser.newPage({viewport: {width: 1440, height: 900}});
    p.setDefaultTimeout(3500);
    const errors = [];
    p.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(p, true, true, false);
    await p.evaluate(() => {
      window.writes = [];
      const pass = chrome.webview.postMessage;
      chrome.webview.postMessage = m => {
        if (m.cmd !== 'workspace.save' && !m.payload?.tablePrefs) return pass(m);
        writes.push(m);
        const errorCode = window.result || 'OK';
        queueMicrotask(() => pushMessage({type:'reply', reqId:m.reqId,
          ok:errorCode !== 'SETTINGS_WRITE_FAILED', errorCode, data:{}}));
      };
      window.drain = () => {
        pushMessage({type:'lifecycle', state:'paused'});
        dispatchEvent(new PageTransitionEvent('pagehide'));
        pushMessage({type:'lifecycle', state:'active', isPaused:false});
      };
      drain();
    });
    const tables = () => p.evaluate(() => writes.flatMap(m => Object.keys(m.payload?.tablePrefs || {})));
    assert.deepEqual(await tables(), []);
    await p.evaluate(() => {
      window.result = 'SETTINGS_WRITE_FAILED';
      const col = document.querySelector('#procHeadRow th[data-col-id="cpu"]');
      col.click();
      col.click();
      drain();
    });
    await p.waitForTimeout(350);
    assert.deepEqual(await tables(), ['process']);
    const warning = p.locator('#toastStack .lx-toast__message').filter({hasText:/布局未能保存/});
    await warning.first().waitFor();
    await p.locator('#btnToggleRail').click();
    assert.equal(await warning.count(), 1);
    await p.evaluate(() => { window.result = 'SESSION_ONLY'; });
    await p.locator('.nav-item[data-view="settings"]').click();
    await p.locator('#settingsSessionNotice').waitFor();
    await p.evaluate(() => { window.result = 'OK'; });
    await p.locator('#btnToggleRail').click();
    await p.locator('#settingsSessionNotice').waitFor({state:'hidden'});
    assert.deepEqual(await tables(), ['process']);
    assert.deepEqual(errors, []);
    console.log('Layout: no writes on idle close, one coalesced edit, rejection and session recovery passed');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
