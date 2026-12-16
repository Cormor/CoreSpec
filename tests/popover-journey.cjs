// Navigate the shipped portal and dialogs. Only the studio data and the
// WebView host are synthetic; no application internals or QA hooks.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');
const { studio } = require('../scripts/capture-previews.cjs');

async function journey(browser, {reduced, elevated}) {
  const page = await browser.newPage({viewport:{width:1280,height:800},
    reducedMotion:reduced ? 'reduce' : 'no-preference'});
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  page.setDefaultTimeout(3500);
  const demo = studio(reduced ? 'light' : 'dark');
  if (!elevated) {
    demo.ready.isElevated = demo.sample.network.isElevated = false;
    demo.ready.elevationCapability = 'standard_user_no_auto_elevate';
    demo.sample.disk.drives = [{name:'Demo',tempStatus:'elevation_required'}];
  }
  await loadUI(page, false, true, false, demo);
  const stream = '#streamStatusPill', privilege = '#btnPrivilegePill';
  const popup = page.locator('.portal-popover.is-present');
  const press = key => page.keyboard.press(key);
  const focus = async selector => {
    assert.ok(await page.locator(selector).evaluate(el => document.activeElement === el),
      'expected ' + selector + ', focused ' + await page.evaluate(() => document.activeElement.id || document.activeElement.tagName));
  };
  const open = async selector => {
    await focus(selector);
    await press('Enter');
    assert.equal(await page.getAttribute(selector, 'aria-expanded'), 'true');
    assert.equal(await popup.getAttribute('role'), 'dialog');
    assert.ok(await popup.getAttribute('aria-label'));
    const target = await page.getAttribute(selector, 'aria-controls');
    assert.ok(target);
    assert.equal(await popup.getAttribute('id'), target);
  };
  const closed = async (selector, target = selector) => {
    assert.equal(await page.getAttribute(selector, 'aria-expanded'), 'false');
    assert.equal(await popup.count(), 0);
    await focus(target);
  };
  const tabToLast = async () => {
    const actions = popup.locator('button:visible:enabled');
    const count = await actions.count();
    assert.ok(count > 0);
    for (let i = 0; i < count; ++i) {
      if (i) await press('Tab');
      assert.ok(await actions.nth(i).evaluate(el => el === document.activeElement), 'missed action ' + i);
    }
  };

  for (const [trigger, next] of [[stream,'#btnFreeze'],[privilege,'#btnTopViewMenu']]) {
    await page.focus(trigger);
    await open(trigger);
    await press('Shift+Tab');
    await closed(trigger);
    await open(trigger);
    await press('Escape');
    await closed(trigger);
    await open(trigger);
    await tabToLast();
    await press('Control+k');
    await closed(trigger, '#cmdInput');
    await press('Escape');
    await closed(trigger);
    await open(trigger);
    await tabToLast();
    await press('Tab');
    await closed(trigger, next);
  }

  await page.click(stream);
  await page.click(privilege);
  assert.equal(await page.getAttribute(stream, 'aria-expanded'), 'false');
  assert.equal(await page.getAttribute(privilege, 'aria-expanded'), 'true');
  await tabToLast();
  await page.click('#procSearch');
  await closed(privilege, '#procSearch');

  await page.focus(stream);
  await open(stream);
  await press('Control+f');
  await closed(stream, '#procSearch');

  await page.focus(privilege);
  await open(privilege);
  await press('Enter');
  if (elevated) {
    await closed(privilege, 'input[name=autoStartMode]:checked');
    await page.click('.nav-item[data-view=overview]');
  } else await closed(privilege);

  await page.focus(stream);
  for (const paused of [true,false]) {
    await page.evaluate(paused => { fixture['telemetry.pause'] = {data:{paused}}; }, paused);
    await open(stream);
    await press('Enter');
    await closed(stream);
    assert.equal(await page.getAttribute('#btnFreeze', 'aria-pressed'), String(paused));
  }
  assert.deepEqual(await page.evaluate(() => sent.filter(m => m.cmd === 'telemetry.pause').map(m => m.payload.paused)),
    [true,false]);
  await open(stream);
  await press('Tab');
  await press('Enter');
  await closed(stream);
  await page.waitForFunction(() => sent.some(m => m.cmd === 'settings.save' && m.payload.sampleIntervalMs === 100));
  await open(stream);
  await tabToLast();
  await press('Enter');
  await closed(stream, '#rangeSampleInterval');

  const clear = '#btnClearCache';
  await page.focus(clear);
  await open(clear);
  assert.equal(await popup.locator(':focus').innerText(), '取消');
  await press('Enter');
  await closed(clear);

  await page.click('.nav-item[data-view=hardware]');
  const help = '#btnHwThermalHelp';
  await page.focus(help);
  await open(help);
  assert.ok(await popup.evaluate(el => document.activeElement === el), 'temperature explanation must come first');
  if (!elevated) {
    await press('Tab');
    await focus('#popBtnElevTemp');
  }
  await press('Escape');
  await closed(help);
  assert.deepEqual(await page.evaluate(() => sent.filter(m => /cache\.clear|elevat|autostart\.set/i.test(m.cmd))), []);
  assert.deepEqual(errors, []);
  await page.close();
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    await journey(browser, {reduced:false, elevated:false});
    await journey(browser, {reduced:true, elevated:true});
    console.log('Popover tab order, action focus, dialog handoff and cancellation passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
