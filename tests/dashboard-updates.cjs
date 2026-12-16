// A common churn pattern should not move or recreate every surviving process.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');

(async () => {
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1253,height:783},deviceScaleFactor:2});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await require('./ui-fixture.cjs')(page, true);
    await page.evaluate(() => {
      const ref = sample.processes[0];
      window.list = Array.from({length:152}, (_,i) => ({
        ...ref, pid:2000+i, key:(2000+i)+':125', createTime:'125', name:'Task'+i+'.exe'
      }));
      window.show = (i, cpu) => {
        list[i].cpuPct = cpu;
        pushFrame(structuredClone({...sample, processes:list.slice(i,i+142),totalProcessCount:142}));
      };
      show(0,5);
    });
    const ready = i => page.waitForFunction(pid => procTableBody.rows.length === 142 &&
      procTableBody.rows[0].dataset.key === pid+':125', 2000+i);
    await ready(0);
    await page.evaluate(() => {
      window.survivor = procTableBody.rows[10];
      window.records = [];
      new MutationObserver(changes => records.push(...changes)).observe(procTableBody, {childList:true});
    });
    for (let i=1; i<=10; i++) {
      await page.evaluate(i => show(i,5),i);
      await ready(i);
    }
    const delta = await page.evaluate(() => ({
      added:records.reduce((n,r)=>n+r.addedNodes.length,0),
      removed:records.reduce((n,r)=>n+r.removedNodes.length,0),
      identity:survivor === procTableBody.rows[0],
      order:[...procTableBody.rows].every((row,i)=>row.dataset.key===list[i+10].key)
    }));
    assert.deepEqual(delta, {added:10,removed:10,identity:true,order:true});
    const checkMeter = async (value, cap) => {
      await page.evaluate(v => show(10,v),value);
      await page.waitForFunction(v => survivor.querySelector('.lx-meter-fill')._qFill === v*2, value);
      return assert.equal(await page.evaluate(() => survivor.querySelector('.lx-meter-fill').style.getPropertyValue('--process-meter-cap')),cap);
    };
    await checkMeter(30, '65ms');
    await checkMeter(31, '0ms');
    await page.evaluate(() => {
      fixture['view.state'] = {data:{...sample, processes:list.slice(10)}};
    });
    await page.locator('#procTableBody tr').first().hover();
    await page.waitForFunction(() => sent.some(m => m.cmd === 'view.state' && m.payload.pinnedKeys?.length));
    const pinned = await page.evaluate(() => sent.filter(m => m.cmd === 'view.state').at(-1).payload.pinnedKeys);
    assert.equal(pinned.length, 142);
    assert.equal(pinned.at(-1), '2151:125');
    await page.evaluate(() => pushFrame({...sample,processes:[
      ...list.slice(11).reverse(), {...list[10],rowState:'grace_leaving'}
    ],tail:{filteredMatchedCount:141,processCount:0}}));
    await page.waitForFunction(() => survivor.classList.contains('row-grace-leaving'));
    assert.ok(await page.evaluate(() => survivor === procTableBody.rows[0]));
    assert.match(await page.textContent('#procFooterSummary'), /列表 142 · 匹配 141/);
    assert.equal(await page.evaluate(() => procTableBody.rows[141].dataset.key), '2151:125');
    await page.evaluate(() => pushFrame({...sample,processes:list.slice(11)}));
    await page.waitForFunction(() => !survivor.isConnected);
    assert.deepEqual(errors, []);
    console.log('142-row churn: 10 insertions, 10 removals; stable identity, grace and motion thresholds passed');
  } finally {await browser.close();}
})().catch(error => {console.error(error);process.exitCode=1;});
