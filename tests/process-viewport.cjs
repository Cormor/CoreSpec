// Production scrollport and popups, synthetic bridge. No native process commands.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

const settle = page => page.evaluate(() => new Promise(done =>
  requestAnimationFrame(() => requestAnimationFrame(() => requestAnimationFrame(() => done())))));

async function followRow(page) {
  const press = key => page.keyboard.press(key);
  const view = async (width, height) => {
    await page.setViewportSize({width, height});
    await settle(page);
  };
  await page.evaluate(() => {
    const rows = Array.from({length:314}, (_, i) => ({...sample.processes[0], pid:600+i,
      key:(600+i)+':123', name:'Window' + i + '.exe', cpuPct:i === 313 ? 74 : 3}));
    Object.assign(sample,{processes:rows, totalProcessCount:rows.length});
    pushFrame(sample);
    window.lastRow = procTableBody.rows[313];
  });
  await settle(page);
  const counts = () => page.evaluate(() => [
    procTableBody.rows.length,
    [...procTableBody.rows].filter(tr => tr.querySelector('.lx-meter-cell')).length,
    lastRow.querySelector('.proc-name-main').textContent,
    lastRow.querySelector('[data-proc-tip-col=pid]').textContent
  ]);
  const cold = await counts();
  assert.deepEqual([cold[0], cold[1] > 0 && cold[1] < 60, ...cold.slice(2)],
    [314, true, 'Window313.exe', '913']);
  await page.evaluate(() => app.tables.process.autoFitAllColumns());
  await settle(page);
  assert.equal((await counts())[1], 60);
  await page.evaluate(() => app.tables.process.applyPreset('standard'));
  await page.locator('#procSearch').focus();
  await press('ArrowDown');
  await press('End');
  const reached = async () => {
    await settle(page);
    const stats = await page.evaluate(() => {
      const r = lastRow.getBoundingClientRect();
      return [lastRow === document.activeElement,
        r.top >= procHeadRow.getBoundingClientRect().bottom - 1,
        r.bottom <= procTableScroll.getBoundingClientRect().top + procTableScroll.clientHeight + 1,
        lastRow.querySelector('[data-proc-tip-col=cpu]')?.textContent];
    });
    assert.deepEqual(stats.slice(0,3),[true,true,true], 'visible keyboard row ' + JSON.stringify(page.viewportSize()));
    assert.match(stats[3],/^74/);
  };
  await reached();
  for (const size of [[960,701],[1440,900],[1061,701],[760,560],[1440,900]]) {
    await view(...size);
    await reached();
  }
  await page.evaluate(() => { procTableScroll.scrollTop = 0; });
  await settle(page);
  await view(760,560);
  assert.equal(await page.evaluate(() => procTableScroll.scrollTop), 0, 'manual scroll wins');
  await press('Home');
  await press('End');
  await reached();
  const cols = () => page.evaluate(() => [...procColGroup.children].map(el => el.style.width));
  const narrow = await cols();
  await press('6');
  await page.waitForSelector('#view-about.active');
  await view(1440,900);
  await page.evaluate(() => app.tables.process.applyColWidths());
  assert.deepEqual(await cols(), narrow, 'no hidden reflow');
  await press('1');
  await page.waitForSelector('#view-overview.active');
  await settle(page);
  assert.notDeepEqual(await cols(), narrow, 'refit when visible');
  assert.equal(await page.evaluate(() => lastRow === procTableBody.rows[313]), true);
  console.log('Long table: identities, auto fit, first visits, keyboard resize, manual scroll and page return', cold);
}

async function ruleReturn(page) {
  const labels = await page.evaluate(() => {
    app.tables.process.setColumnVisible('ruleBadge', true);
    const index = app.tables.process.getVisibleColumns().findIndex(c => c.id === 'ruleBadge');
    const label = () => procTableBody.rows[0].cells[index].textContent;
    const result = [label()];
    pushMessage({type:'telemetry.paused',isPaused:true});
    for (const enabled of [true,false]) {
      // No new process snapshot is needed when the underlying rules change.
      app.switchView('about');
      pushMessage({type:'governance.changed', data:{config:{rules:[{
        enabled,matchMode:'name',pattern:sample.processes[0].name,cpuPriority:'normal'
      }]}}});
      app.switchView('overview');
      result.push(label());
    }
    return result;
  });
  assert.equal(labels[0],'-');
  assert.match(labels[1],/Example\.exe/);
  assert.equal(labels[2],'-');
  console.log('Rule badges refreshed on page return before a new sample',labels);
}

async function drawerNotices(page) {
  await page.evaluate(() => {
    const p = sample.processes[0];
    fixture['process.inspect'] = {data:{...p,readReason:'ok',isSelfOrOwned:false}};
  });
  await page.click('#procTableBody tr[data-key]');
  await page.waitForSelector('#drawerBody[aria-busy=false]');
  for (let i=0; i<3; i++) await page.click('#copyScheduling');
  await page.click('#streamStatusPill');
  await page.waitForSelector('.portal-popover.is-present');
  await page.waitForFunction(()=>[...document.querySelectorAll('.lx-toast')].every(t=>!t.getAnimations().length));
  await settle(page);
  const hits = await page.evaluate(() => [...document.querySelectorAll('.lx-toast button')].map(el => {
    const r=el.getBoundingClientRect();
    return [el.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)),
      el.closest('.lx-toast').getBoundingClientRect().right <= inspectorDrawer.getBoundingClientRect().left];
  }));
  assert.deepEqual(hits,Array.from({length:3},()=>[true,true]));
  await page.setViewportSize({width:page.viewportSize().width + 1,height:510});
  await settle(page);
  // Draggable popover survives resize and keeps toast lane reserved until dismissed.
  assert.ok(await page.getAttribute('#toastStack','data-lane'));
  await page.keyboard.press('Escape');
  await settle(page);
  assert.equal(await page.getAttribute('#toastStack','data-lane'),null);
  console.log('All three dismiss targets reachable beside inspector and refresh menu', page.viewportSize());
}

async function columnNotice(page) {
  await page.click('#btnColumnConfig');
  await page.click('.portal-check-row[data-col-id="cpu"]');
  await page.waitForSelector('.lx-toast');
  const label = page.locator('.lx-toast__message').last();
  assert.match(await label.textContent(), /CPU.*进程名称/);
  for (const name of ['自动适应列宽','恢复默认']) {
    const button = page.locator('.portal-popover').getByRole('button',{name,exact:true});
    assert.ok(await button.evaluate(el => {
      const r = el.getBoundingClientRect();
      return el.contains(document.elementFromPoint(r.left + r.width/2, r.top + r.height/2));
    }), name + ' must stay clickable with the notification visible');
    await button.click({timeout:1200});
  }
  assert.ok(await label.isVisible(), 'did not wait for notice expiry');
  assert.equal(await page.locator('#procHeadRow [data-col-id=cpu]').count(),1);
  await page.keyboard.press('Escape');
  await page.waitForSelector('#btnColumnConfig:focus');
  console.log('Notice and column tools both available', page.viewportSize());
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu'],
    ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    for (const [test,width,height] of [[ruleReturn,970,630],[followRow,960,700],[columnNotice,647,453],
                                      [columnNotice,760,560],[columnNotice,1440,900],
                                      [drawerNotices,647,453],[drawerNotices,744,453],[drawerNotices,960,453]]) {
      const page = await browser.newPage({viewport:{width,height},deviceScaleFactor:1.25});
      page.setDefaultTimeout(4000);
      const errors = [];
      page.on('pageerror', e => errors.push(e.message));
      try {
        await page.addInitScript(() => { window.__installCoreSpecChecks = api => { window.app = api; }; });
        await loadUI(page,false,true,false);
        await test(page);
        assert.deepEqual(errors,[]);
      } catch (err) {
        console.error(test.name, width, err.message, err.stack.split('\n').find(x => x.includes('.cjs:')), errors);
        process.exitCode = 1;
      } finally { await page.close(); }
    }
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode=1; });
