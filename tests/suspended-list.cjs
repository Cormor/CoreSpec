// A real page and portal, with replies released one at a time at the mock
// WebView boundary. No native host, real process, or verification hooks.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

const read = 'process.suspendedLedger', one = 'process.resume', all = 'process.resumeAllLedger';
const old = { pid:567, createTime:'133456789012345678', name:'Previous.exe', alive:true };
const current = { ...old, createTime:'133456789012345679', name:'Current.exe' };
const other = { ...current, pid:568, name:'Other.exe' };
const pill = '#btnSuspendedPill', pop = '.portal-popover.is-present';
const button = (page, text) => page.locator(pop + ' button:visible').filter({hasText:new RegExp('^' + text + '$')});

async function setup(page) {
  await loadUI(page, false, true, false, {
    sample:{}, ready:{suspendedLedger:[old, other], suspendedLedgerCount:2}
  });
  assert.ok(await page.evaluate(() => !('__coreSpecTest' in window) && !('__corespecVerify' in window)));
  await page.evaluate(({commands, stale}) => {
    const bridge = window.chrome.webview, send = bridge.postMessage.bind(bridge);
    window.pendingLedger = [];
    bridge.postMessage = message => {
      if (commands.includes(message.cmd)) pendingLedger.push(message);
      else send(message);
    };
    // Both rows remain suspended in the last telemetry frame even after
    // restoration. The first PID is now a different instance in the ledger.
    sample.processes = stale.map(item => ({...sample.processes[0], ...item,
      key:item.pid + ':' + item.createTime, isSuspended:true}));
    pushFrame(sample);
  }, {commands:[read, one, all], stale:[old, other]});
}

async function pending(page, command) {
  await page.waitForFunction(() => pendingLedger.length > 0);
  const calls = await page.evaluate(() => pendingLedger);
  assert.deepEqual(calls.map(m => m.cmd), [command], 'one outstanding request, including after reopen');
  return calls[0].payload;
}

async function reply(page, command, data, errorCode = 'OK') {
  await pending(page, command);
  await page.evaluate(({data, errorCode}) => {
    const { reqId } = pendingLedger.shift();
    pushMessage({type:'reply', reqId, ok:errorCode === 'OK', data, errorCode, message:errorCode});
  }, {data, errorCode});
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
}

async function inside(page) {
  assert.ok(await page.locator(pop).evaluate(el => el.contains(document.activeElement)),
    'keyboard focus escaped the suspended list');
}

async function waiting(page, command) {
  await pending(page, command);
  await inside(page);
  assert.ok((await page.locator(pop).getByRole('status').innerText()).trim(), 'missing wait status');
  const controls = page.locator(pop + ' button:visible').filter({hasText:/^(恢复|全部恢复|重新读取)$/});
  for (const control of await controls.all()) {
    assert.ok(await control.isDisabled(), 'command available while busy');
    // aria-disabled keeps the button focusable. It does not suppress a real
    // keyboard activation; the request owner must also guard the handler.
    if (await control.getAttribute('aria-disabled') === 'true') await control.press('Enter');
  }
  await pending(page, command);
}

async function reopenDuring(page, command) {
  await waiting(page, command);
  await page.keyboard.press('Escape');
  await page.locator(pop).waitFor({state:'detached'});
  await page.locator(pill).press('Enter');
  await waiting(page, command);
}

async function rows(page, items) {
  const panel = page.locator(pop);
  assert.equal(await button(page, '恢复').count(), items.length);
  assert.equal(await page.textContent('#suspendedPillCount'), String(items.length));
  for (const item of [old, current, other]) {
    assert.equal((await panel.innerText()).includes(item.name), items.includes(item), item.name);
  }
  await inside(page);
}

async function retryAndResume(page) {
  await page.locator(pill).press('Enter');
  await reopenDuring(page, read);
  await page.keyboard.press('Space');
  assert.equal(await page.evaluate(() => sent.some(m => m.cmd === 'telemetry.pause')), false);
  await reply(page, read, null, 'TIMEOUT');
  await inside(page);
  assert.equal(await page.locator(pop + ' button:visible:enabled').filter({hasText:/^(恢复|全部恢复)$/}).count(), 0);
  await button(page, '重新读取').press('Enter');
  await waiting(page, read);
  // An unsafe JSON number has lost FILETIME precision. Do not offer either
  // operation until a fresh, exact identity is available.
  await reply(page, read, [{...current, createTime:Number(current.createTime)}]);
  assert.equal(await button(page, '恢复').count(), 0);
  assert.equal(await button(page, '全部恢复').count(), 0);
  await button(page, '重新读取').press('Enter');
  await reply(page, read, [current, current, {...old, alive:false}]);
  await rows(page, [current]);
  await button(page, '恢复').press('Enter');
  const {pid, createTime} = await pending(page, one);
  assert.deepEqual({pid, createTime}, {pid:current.pid, createTime:current.createTime});
  await reopenDuring(page, one);
  await reply(page, one, {pid, createTime});
  await waiting(page, read);
  await reply(page, read, []);
  assert.equal(await page.locator(pop).count(), 0);
  assert.ok(await page.locator(pill).isHidden());
  assert.ok(await page.evaluate(() => document.activeElement === document.getElementById('btnFreeze')));
}

async function partialRecovery(page) {
  await page.click(pill);
  await reply(page, read, [current, other]);
  await rows(page, [current, other]);
  await button(page, '全部恢复').click();
  await reopenDuring(page, all);
  await reply(page, all, {resumed:1, failed:1}, 'PARTIAL_RESUME');
  await waiting(page, read);
  await reply(page, read, [other]);
  await page.evaluate(() => pushFrame(sample));
  await rows(page, [other]);
  await button(page, '恢复').click();
  const {pid, createTime} = await pending(page, one);
  assert.deepEqual({pid, createTime}, {pid:other.pid, createTime:other.createTime});
  await reply(page, one, null, 'ACCESS_DENIED');
  await reply(page, read, null, 'READ_FAILED');
  await inside(page);
  await button(page, '重新读取').click();
  await reply(page, read, [other]);
  await rows(page, [other]);
}

async function replacePopup(page) {
  await page.click(pill);
  await reply(page, read, [current]);
  await button(page, '恢复').click();
  await waiting(page, one);
  await page.click('#btnTopViewMenu');
  const menu = page.locator('.portal-menu.is-present');
  await menu.waitFor();
  assert.ok(await menu.evaluate(el => el.contains(document.activeElement)));
  const focus = await page.evaluateHandle(() => document.activeElement);
  await reply(page, one, {pid:current.pid, createTime:current.createTime});
  await reply(page, read, []);
  assert.ok(await menu.isVisible(), 'late reply closed an unrelated menu');
  assert.ok(await page.evaluate(el => el === document.activeElement && el.isConnected, focus),
    'late reply stole focus from the new menu');
  assert.ok(await page.locator(pill).isHidden());
}

async function invalidateStaleRead(page) {
  await page.click(pill);
  await waiting(page, read);
  const original = await page.evaluate(() => pendingLedger.shift());
  await page.keyboard.press('Escape');
  // A separate surface updates the same ledger while the read is in flight.
  await page.locator('#procTableBody tr[data-key="' + old.pid + ':' + old.createTime + '"]').click({button:'right'});
  await page.locator('.portal-menu-item').filter({hasText:'恢复运行'}).click();
  const {pid, createTime} = await pending(page, one);
  assert.deepEqual({pid, createTime}, {pid:old.pid, createTime:old.createTime});
  await reply(page, one, {pid, createTime});
  assert.equal(await page.textContent('#suspendedPillCount'), '1');
  await page.locator(pill).press('Enter');
  await page.evaluate(({reqId, stale}) => pushMessage({type:'reply', reqId, ok:true, data:stale}),
    {reqId:original.reqId, stale:[old, other]});
  await waiting(page, read);
  assert.equal(await page.textContent('#suspendedPillCount'), '1');
  await reply(page, read, [other]);
  await rows(page, [other]);
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,
    args:['--disable-gpu'], ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    for (const scenario of [retryAndResume, partialRecovery, replacePopup, invalidateStaleRead]) {
      const page = await browser.newPage({viewport:{width:1280,height:800}});
      page.setDefaultTimeout(3500);
      const errors = [];
      page.on('pageerror', e => errors.push(e.message));
      try {
        await setup(page);
        await scenario(page);
        assert.equal(await page.evaluate(() => pendingLedger.length), 0);
        assert.deepEqual(errors, []);
        console.log('Suspended list:', scenario.name, 'passed');
      } finally { await page.close(); }
    }
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
