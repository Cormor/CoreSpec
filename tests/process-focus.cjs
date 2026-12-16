// Real keyboard navigation in an isolated page. Only synthetic process rows
// and a fake host; exercise both native and legacy table moves.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const fixture = require('./ui-fixture.cjs');

async function check(browser, fallback) {
  const page = await browser.newPage({viewport:{width:1210,height:755}});
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));
  page.setDefaultTimeout(4000);
  await page.addInitScript(() => { window.__installCoreSpecChecks = api => { window.app = api; }; });
  await fixture(page, true, true, false);
  await page.evaluate(fallback => {
    if (fallback) procTableBody.moveBefore = undefined;
    window.rows = Array.from({length:120}, (_,i) => ({
      ...sample.processes[0], pid:600+i, key:(600+i)+':123', name:'Demo'+i+'.exe'
    }));
    let seq = 100;
    window.show = processes => {
      const data = {...sample, processes, frameSeq:++seq, timestampMs:200000+seq*1000};
      fixture['view.state'] = {data};
      pushMessage({type:'telemetry',data});
    };
    window.replace = key => show(rows.map(row => row.key !== key ? row :
      {...row, key:row.pid+':456',createTime:'456',name:'Different.exe'}));
    show(rows);
  }, fallback);
  const press = key => page.keyboard.press(key);
  const active = () => page.evaluate(() => document.activeElement.dataset.key || document.activeElement.id);
  // The fixture replies to view.state in a zero-delay timer. Let the lock
  // projection finish before measuring the following telemetry push.
  const settle = () => page.evaluate(() => new Promise(resolve => setTimeout(resolve,0)));
  const unlocked = async () => {
    await page.waitForFunction(() => app.state.orderState === 'AUTO');
    await settle();
  };
  const checkRow = async key => {
    await settle();
    const result = await page.evaluate(() => {
      const row = document.activeElement;
      const rect = row.getBoundingClientRect();
      return [row.dataset.key, app.state.orderState, procRowLocator.dataset.key, row.tabIndex,
        rect.top >= procTable.querySelector('thead th').getBoundingClientRect().bottom - 1,
        rect.bottom <= procTableScroll.getBoundingClientRect().bottom + 1];
    });
    assert.deepEqual(result, [key,'HOVER_LOCKED',key,0,true,true]);
  };

  await page.mouse.move(5,5);
  await page.focus('#procSearch');
  for (let i=0; i<40 && await active() !== '600:123'; i++) await press('Tab');
  await checkRow('600:123');
  await page.evaluate(() => show(rows.slice().reverse().map(p => ({...p,cpuPct:31}))));
  await checkRow('600:123');
  assert.match(await page.locator('#procTableBody tr:focus [data-proc-tip-col=cpu]').innerText(), /^31/);
  await press('Enter');
  await unlocked();
  await page.evaluate(() => show(rows.slice().reverse()));
  assert.equal(await active(), 'inspectorDrawer');
  await press('Escape');
  await checkRow('600:123');
  await page.evaluate(() => show(rows));
  await checkRow('600:123');

  await page.focus('#procSearch');
  await unlocked();
  await page.evaluate(() => show(rows));
  await press('ArrowDown');
  for (let i=0; i<7; i++) await press('PageDown');
  const middle = await active();
  await page.evaluate(() => show(rows.slice(12)));
  await checkRow(middle);
  await page.evaluate(() => { procTableScroll.scrollTop = 0; show(rows.slice(20)); });
  assert.equal(await page.evaluate(() => procTableScroll.scrollTop), 0, 'respect manual scroll');
  await press('Enter');
  assert.equal(await page.evaluate(() => app.state.selectedKey), middle);
  await page.evaluate(key => replace(key), middle);
  assert.equal(await active(), 'inspectorDrawer', 'refresh must not steal focus');
  await press('Escape');
  assert.equal(await active(), 'procSearch');
  await unlocked();
  await page.evaluate(() => show(rows));
  await press('ArrowDown');
  await press('End');
  await checkRow('719:123');
  await page.evaluate(() => replace('719:123'));
  assert.equal(await active(), 'procSearch', 'do not select the replacement PID');
  await unlocked();

  for (const removed of [false,true]) {
    await page.evaluate(() => { show(rows); procTableScroll.scrollTop = 0; });
    await page.locator('#procTableBody tr').nth(3).click({button:'right'});
    await page.mouse.move(5,5);
    await unlocked();
    await page.evaluate(remove => remove ? replace('603:123') : show(rows.slice().reverse()), removed);
    assert.equal(await page.locator('.gov-menu button:focus').count(), 1);
    await press('Escape');
    if (removed) assert.equal(await active(), 'procSearch');
    else await checkRow('603:123');
    await page.focus('#procSearch');
    await unlocked();
  }
  // Closing with the pointer must not turn returned focus into a permanent
  // keyboard lock when the pointer has already left the table.
  await page.evaluate(() => { show(rows); procTableScroll.scrollTop = 0; });
  await page.locator('#procTableBody tr').nth(3).click();
  await page.mouse.move(5,5);
  await unlocked();
  await page.locator('#btnCloseDrawer').click();
  await page.mouse.move(5,5);
  await unlocked();
  await page.evaluate(() => show(rows.slice().reverse()));
  assert.equal(await page.locator('#procTableBody tr').first().getAttribute('data-key'), '719:123');
  // No system command is sent: these replies stop at the fake bridge.
  const inspect = async i => {
    await page.evaluate(i => {
      fixture['process.inspect'] = {data:{...rows[i],readReason:'ok',isCritical:false,
        isEcoMode:false,riskLevel:'L0',services:['DemoService']}};
      fixture['process.terminate'] = {ok:true,data:{}};
    },i);
    const row = page.locator('#procTableBody tr[data-key="'+(600+i)+':123"]');
    await row.focus();
    await press('Enter');
    await page.waitForFunction(() => app.state.selectedDetail?.readReason === 'ok' && !app.state.detailLoading);
  };
  await inspect(119);
  await page.focus('#actKill');
  await press('Space');
  await page.waitForFunction(() => !app.state.selectedKey);
  assert.equal(await active(), 'procSearch','never strand focus on a removed row');
  await inspect(118);
  await page.click('#dtabSvc');
  await page.focus('[data-jump-svc]');
  await press('Enter');
  assert.equal(await active(),'serviceSearch');
  assert.equal(await page.inputValue('#serviceSearch'),'DemoService');
  assert.deepEqual(errors, []);
  console.log('Process keyboard, menu, reordering, lost instances passed:', fallback ? 'fallback' : 'native');
  await page.close();
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    for (const fallback of [false,true]) await check(browser, fallback);
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
