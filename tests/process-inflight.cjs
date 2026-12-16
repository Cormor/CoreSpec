// Only synthetic identities and the isolated mock WebView bridge. Exercise
// actual keyboard and pointer gestures; keep replies pending across renders.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const load = require('./ui-fixture.cjs');

const processRow = (pid, createTime, riskLevel = 'L0') => ({
  pid, createTime, key:pid + ':' + createTime, name:'Synthetic.exe', riskLevel,
  isEcoMode:false, priorityBoostDisabled:false, isSelfOrOwned:false, isCritical:false, isSuspended:false
});
const first = processRow(7301, '134260000000009301');
const next = processRow(first.pid, '134260000000009302');
const other = processRow(7302, first.createTime);
const row = (page, item) => page.locator('#procTableBody tr[data-key="' + item.key + '"]');

async function setup(page, withHistory) {
  await load(page, withHistory, true, false);
  await page.evaluate(() => {
    if ('__coreSpecTest' in window || '__corespecVerify' in window) throw Error('verification hooks injected');
    const bridge = chrome.webview, post = bridge.postMessage.bind(bridge);
    window.calls = [];
    bridge.postMessage = message => {
      if (message.cmd.startsWith('process.') &&
          !['process.inspect','process.select','process.setQuery','process.suspendedLedger'].includes(message.cmd))
        calls.push(message);
      else post(message);
    };
  });
}

async function open(page, item) {
  await page.evaluate(item => {
    sample.processes = [{...sample.processes[0], ...item}];
    fixture['process.inspect'] = {data:item};
    pushFrame(sample);
  }, item);
  await row(page, item).click();
  await page.locator('#inspectorDrawer.open #drawerBody[aria-busy=false]').waitFor();
}

async function hold(page, gesture) {
  await page.keyboard.down('Space');
  if (gesture === 'cancel') {
    await page.waitForTimeout(200);
    await page.keyboard.press('Tab');
  }
  if (gesture === 'submit') await page.waitForFunction(() => calls.length > 0);
  else await page.waitForTimeout(1350);
  await page.keyboard.up('Space');
}

const root = 'process.terminate', tree = 'process.terminateTree';
const requests = page => page.evaluate(() => calls.map(({cmd, payload}) => [cmd, payload.pid, payload.createTime]));
const expected = (cmd, item = first) => [cmd, item.pid, item.createTime];
const drawer = '#inspectorDrawer.open';
const close = page => page.click('#btnCloseDrawer');
const menuItem = (page, text) => page.locator('.portal-menu.is-present .portal-menu-item').filter({hasText:text});

async function reply(page, index, errorCode = 'OK') {
  await page.evaluate(({index, errorCode}) => {
    const {reqId} = calls[index];
    pushMessage({type:'reply', reqId, ok:errorCode === 'OK', errorCode, message:errorCode});
  }, {index, errorCode});
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
}

async function locked(page, ids = ['actKill', 'actKillTree']) {
  for (const id of ids) {
    const control = page.locator('#' + id);
    assert.ok(await control.isDisabled(), id + ' available while pending');
    assert.match(await control.evaluate(el => getComputedStyle(el, '::after').content), /处理|等待/);
  }
}

async function delayedDuringReplay(page) {
  await open(page, first);
  await page.click('#actKill');
  await page.evaluate(() => pushMessage({type:'focusLoad', timestampMs:119000}));
  await page.click('#reviewGo');
  await page.waitForSelector('#appShell[data-stream-mode=replay]');
  await row(page, first).focus();
  assert.ok(await row(page, first).evaluate(tr => tr === document.activeElement), 'initial replay focus');
  await reply(page, 0);
  assert.equal(await row(page, first).count(), 1, 'late success must not remove a historical row');
  assert.ok(await row(page, first).evaluate(tr => tr === document.activeElement), 'replay keeps its focus');
}

async function longPress(page) {
  await open(page, {...first, riskLevel:'L2'});
  await page.focus('#actKill');
  await hold(page, 'cancel');
  assert.deepEqual(await requests(page), [], 'Tab must cancel a hold');
  await page.focus('#actKill');
  await hold(page, 'submit');
  assert.deepEqual(await requests(page), [expected(root)]);
  assert.equal(await page.evaluate(() => document.activeElement.id), 'actKill');
  await hold(page, 'repeat');
  assert.deepEqual(await requests(page), [expected(root)], 'second hold before acknowledgement');
  await locked(page);
  await reply(page, 0, 'ACCESS_DENIED');
  assert.ok(await page.locator('#actKill').isEnabled());
}

async function actionGroups(page) {
  await open(page, {...first, name:'explorer.exe', riskLevel:'L1'});
  await page.focus('#actKillTree');
  await hold(page, 'submit');
  assert.deepEqual(await requests(page), [expected(tree)]);
  await locked(page, ['actKill', 'actKillTree', 'actRestartExplorer']);
  await reply(page, 0, 'ACCESS_DENIED');
  const groups = {actSuspend:'suspend', actTrim:'trimWorkingSet', actEco:'setEcoMode', actBoost:'setPriorityBoost'};
  for (const id of Object.keys(groups)) {
    await page.click('#' + id);
    await page.keyboard.press('Enter');
  }
  await locked(page, Object.keys(groups));
  assert.deepEqual(await requests(page), [expected(tree), ...Object.values(groups).map(cmd => expected('process.' + cmd))]);
}

async function crossEntry(page) {
  await open(page, first);
  await page.click('#actKill');
  // A repeated click must not be synthesized by Playwright waiting for a
  // disabled button to become enabled again.
  await page.mouse.down();
  await page.mouse.up();
  await page.locator('#actKillTree').press('Enter');
  assert.deepEqual(await requests(page), [expected(root)]);
  await page.click('#dtabAffinity');
  await page.locator('#affMaskLabel').waitFor();
  await page.click('#dtabOverview');
  await locked(page);
  await close(page);
  await row(page, first).click({button:'right'});
  const action = menuItem(page, '结束进程');
  assert.ok(await action.isDisabled());
  await action.press('Enter');
  assert.ok(await action.isVisible(), 'an unavailable command should not open confirmation');
  await page.keyboard.press('Escape');
  await reply(page, 0, 'ACCESS_DENIED');
  await row(page, first).click({button:'right'});
  await menuItem(page, '结束进程').click();
  await menuItem(page, '确认结束').click();
  await open(page, first);
  await locked(page);
  await reply(page, 1);
  await page.locator(drawer).waitFor({state:'detached'});
  assert.equal(await row(page, first).count(), 0);
  assert.equal(await page.evaluate(() => document.activeElement.id), 'procSearch');
  assert.deepEqual(await requests(page), [expected(root), expected(root)]);
}

async function identities(page) {
  await open(page, first);
  await page.click('#actKillTree');
  await locked(page);
  await close(page);
  // Same creation time with another PID, then a reused PID whose FILETIME
  // differs only below Number's precision. All three can be in flight.
  for (const item of [other, next]) {
    await open(page, item);
    await page.click('#actKill');
    if (item === other) await close(page);
  }
  const history = [expected(tree), expected(root, other), expected(root, next)];
  assert.deepEqual(await requests(page), history);
  await reply(page, 0);
  await reply(page, 1, 'ACCESS_DENIED');
  assert.ok(await page.locator(drawer).isVisible());
  assert.equal(await page.evaluate(() => document.activeElement.id), 'actKill');
  await locked(page);
  await reply(page, 2, 'TIMEOUT');
  assert.match(await page.innerText('#toastStack'), /结果尚未确认/);
  assert.deepEqual(await requests(page), history, 'never automatically repeat on timeout');
  await page.click('#actKillTree');
  assert.deepEqual(await requests(page), [...history, expected(tree, next)]);
  await reply(page, 3, 'ACCESS_DENIED');
}

async function ledgerOverlap(page) {
  const item = {...first, isSuspended:true};
  await page.evaluate(item => {
    sample.suspendedLedgerCount = 1;
    fixture['process.suspendedLedger'] = {data:[{...item, alive:true}]};
  }, item);
  await open(page, item);
  await page.click('#actSuspend');
  await close(page);
  await page.click('#btnSuspendedPill');
  const panel = page.locator('.portal-popover.is-present');
  for (const name of ['恢复','全部恢复']) {
    const action = panel.getByRole('button', {name, exact:true});
    assert.ok(await action.isDisabled());
    await action.press('Enter');
  }
  assert.deepEqual(await requests(page), [expected('process.resume')]);
  await reply(page, 0, 'ACCESS_DENIED');
  await panel.getByRole('button', {name:'全部恢复'}).click();
  await page.keyboard.press('Escape');
  await open(page, item);
  await locked(page, ['actSuspend']);
  await page.locator('#actSuspend').press('Enter');
  assert.deepEqual((await requests(page)).map(r => r[0]), ['process.resume','process.resumeAllLedger']);
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    for (const scenario of [delayedDuringReplay, longPress, actionGroups, crossEntry, identities, ledgerOverlap]) {
      const page = await browser.newPage({viewport:{width:1280,height:800}});
      const errors = [];
      page.on('pageerror', e => errors.push(e.message));
      page.setDefaultTimeout(3500);
      try {
        await setup(page, scenario === delayedDuringReplay);
        await scenario(page);
        assert.deepEqual(errors, []);
        console.log('Process in flight:', scenario.name, 'passed');
      } finally { await page.close(); }
    }
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
