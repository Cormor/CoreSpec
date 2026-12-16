// Uses the production UI against the isolated, read-only fixture bridge.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:744,height:520}});
    page.setDefaultTimeout(3200);
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await require('./ui-fixture.cjs')(page,true);
    const el = id => page.locator('#' + id);
    const search = el('procSearch');
    const press = key => page.keyboard.press(key);
    const focused = () => page.evaluate(() => document.activeElement.dataset.key || document.activeElement.id);
    const waitForFilter = () => page.waitForFunction(() => !procTableBody.inert);
    const response = (pid, delay, ok = true) => page.evaluate(([pid, delay, ok]) => {
      const processes = pid ? [{...sample.processes[0], key:pid+':123', pid, name:'App'+pid+'.exe'}] : [];
      fixture['view.state'] = { data:{...sample,processes},delay,ok };
    },[pid,delay,ok]);

    // No movement into the first stale row even if Enter arrives during debounce or IPC.
    await response(0,260);
    await search.fill('nonexistent.exe');
    await press('ArrowDown');
    await press('Enter');
    assert.equal(await focused(),'procSearch');
    assert.ok(await el('procTableBody').evaluate(e => e.inert));
    await waitForFilter();
    assert.equal(await focused(),'procSearch');
    assert.equal(await page.locator('#procTableBody tr').count(),0);
    assert.ok(!await page.evaluate(() => sent.some(e => /process\.(select|inspect)/.test(e.cmd))));

    // A delayed reply cannot resurrect an older selection after a query change.
    await response(812,450);
    await search.fill('812');
    await press('ArrowDown');
    await response(913,80);
    await search.fill('913');
    await press('ArrowDown');
    await waitForFilter();
    assert.equal(await focused(),'913:123');
    await page.waitForTimeout(500);
    assert.equal(await focused(),'913:123');
    await press('ArrowUp');
    assert.equal(await focused(),'procSearch');

    // Repeated keys, a failed request, a change of focus, and a retry.
    await response(1002,140,false);
    await search.fill('1002');
    await press('ArrowDown');
    await press('ArrowDown');
    await page.waitForFunction(() => !procTableBody.hasAttribute('aria-busy'));
    assert.ok(await el('procTableBody').evaluate(e => e.inert));
    assert.equal(await focused(),'procSearch');
    await response(1002,160);
    await press('ArrowDown');
    await el('btnReview').focus();
    await waitForFilter();
    assert.equal(await focused(),'btnReview');
    await search.focus();
    await press('ArrowDown');
    assert.equal(await focused(),'1002:123');
    await press('ArrowUp');
    await response(1100,210);
    await search.fill('1100');
    await press('ArrowDown');
    await page.locator('[data-view=about]').click();
    await page.waitForTimeout(300);
    assert.notEqual(await focused(),'1100:123');

    const check = el('btnCheckUpdate');
    const download = el('btnDownloadUpdate');
    const apply = el('btnApplyUpdate');
    const verify = async (latestVersion, available, ok=true) => {
      await page.evaluate(([latestVersion, available, ok]) => {
        fixture['update.check'] = { ok, data:{
          currentVersion:'2.1.1',latestVersion,available,verified:true,canDownload:available,
          versionHistory:[{version:latestVersion,notes:'<a href="#">sample</a>'}],assetSize:12345,assetName:'CoreSpec.exe'
        }};
      },[latestVersion,available,ok]);
      await check.click();
      await page.waitForFunction(() => !btnCheckUpdate.disabled);
    };
    await verify('2.0.1',false);
    assert.match(await el('aboutUpdateStatus').innerText(), /本机 v2.1.1 高于.+v2.0.1/);
    assert.ok(!await download.isVisible() && !await apply.isVisible());
    await verify('2.1.1',false);
    assert.match(await el('aboutUpdateStatus').innerText(),/与最新公开版相同/);
    await verify('2.2.0',true);
    assert.equal(await page.locator('#aboutReleaseHistoryBody a').count(),0);
    assert.ok(await download.isVisible());
    const progress = el('aboutUpdateProgressWrap');
    const label = el('aboutUpdateProgressText');
    await page.evaluate(() => {
      fixture['update.download'] = {ok:false,delay:330};
      window.progress = (reqId, received) => pushMessage({type:'update.progress',reqId,received,total:100});
      window.progress('retired',50);
    });
    assert.ok(!await progress.isVisible());
    await download.click();
    await page.evaluate(() => { window.progress(downloadId,55); window.progress('retired',88); });
    assert.match(await label.innerText(), /^55%/);
    await page.evaluate(() => window.progress(downloadId,100));
    assert.match(await label.innerText(), /校验/);
    await progress.waitFor({state:'hidden'});
    await page.evaluate(() => window.progress(downloadId,100));
    assert.ok(!await progress.isVisible() && !await apply.isVisible());
    await page.evaluate(() => {fixture['update.download'] = {data:{version:'2.2.0',size:12345}};});
    await download.click();
    await apply.waitFor();
    assert.match(await label.innerText(), /^100%/);
    await page.evaluate(() => window.progress(downloadId,43));
    assert.match(await label.innerText(), /^100%/);
    await verify('2.2.0',true,false);
    assert.ok(!await download.isVisible() && !await apply.isVisible());
    assert.equal(await el('aboutReleaseHistoryBody').textContent(),'');
    await page.evaluate(() => { delete fixture['view.state']; });
    await page.locator('[data-view=overview]').click();
    await waitForFilter();
    assert.deepEqual(errors,[]);
    console.log('Delayed search, first-row focus, cancellation, retry, signed update state and stale buttons passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
