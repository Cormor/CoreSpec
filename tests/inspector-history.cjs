// Real UI, synthetic bridge only. Hold the inspection reply until view.state
// has replaced the selected row, independent of machine speed.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:744,height:520}});
    page.setDefaultTimeout(3200);
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.addInitScript(() => {
      window.chrome ??= {};
      let bridge;
      Object.defineProperty(window.chrome, 'webview', {
        configurable: true,
        get: () => bridge,
        set(value) {
          bridge = value;
          const listen = value.addEventListener;
          value.addEventListener = (type, listener) => listen(type, event => {
            const reply = event.data;
            if (reply.data?.holdInspect) {
              window.finishInspect = result => {
                delete window.finishInspect;
                listener({data:{...reply, data:null, ...result}});
              };
            } else listener(event);
          });
        }
      });
    });
    await require('./ui-fixture.cjs')(page, true);
    const press = key => page.keyboard.press(key);
    const open = () => page.locator('#procTableBody tr').first().click();
    const kill = page.locator('#actKill');
    const finish = async result => {
      await page.waitForFunction(() => !!window.finishInspect);
      await page.evaluate(r => window.finishInspect(r), result);
    };

    const reviewFromDrawer = async () => {
      await open();
      await press('Control+k');
      await page.fill('#cmdModal input', '负载对照');
      await press('Enter');
      await page.waitForSelector('#reviewDialog[open]');
    };
    await reviewFromDrawer();
    await press('Escape');
    await page.waitForFunction(() => document.activeElement.dataset.key === '567:123');
    assert.equal(await page.locator('#inspectorDrawer.open').count(), 0);
    await reviewFromDrawer();
    await page.evaluate(() => window.pushFrame({...sample, processes:[]}));
    await page.waitForFunction(() => !procTableBody.rows.length);
    await press('Escape');
    await page.waitForFunction(() => document.activeElement === btnCmdPalette);

    await page.evaluate(() => {
      window.pushFrame(sample);
      fixture['process.inspect'] = {data:{holdInspect:true}};
      fixture['view.state'] = {data:{...sample, processes:[{...sample.processes[0], threads:23}]}};
    });
    await open();
    await page.waitForFunction(() => drawerProcSub.textContent.includes('23 线程'));
    await finish({ok:false, errorCode:'NOT_FOUND'});
    await page.waitForFunction(() => actKill.disabled);
    assert.ok(await page.locator('#btnRefreshDrawer').isDisabled());
    assert.match(await page.locator('#drawerProcSub').textContent(), /23 线程.*已退出/);
    await page.evaluate(() => window.pushFrame(sample));
    assert.ok(await kill.isDisabled());
    assert.match(await page.locator('#drawerProcSub').textContent(), /23 线程.*已退出/);
    await press('Escape');
    await page.evaluate(() => { delete fixture['view.state']; });
    await page.locator('#timelineCanvas').focus();
    await press('ArrowLeft');
    await page.waitForSelector('#appShell[data-stream-mode="replay"] #procTableBody tr[data-key="567:123"]');
    await open();
    await page.waitForFunction(() => drawerBody.innerText.includes('历史快照'));
    assert.equal(await kill.count(), 0);
    await press('Escape');
    await press('Escape');
    await page.waitForSelector('#appShell[data-stream-mode="live"]');
    await page.waitForFunction(() => !procTableBody.rows.length);

    await page.evaluate(() => {
      const fresh = {...sample, processes:[{...sample.processes[0], createTime:'124', key:'567:124'}]};
      fixture['view.state'] = {data:fresh};
      window.pushFrame(fresh);
    });
    await open();
    await finish({ok:false, errorCode:'TIMEOUT'});
    await page.waitForFunction(() => drawerBody.getAttribute('aria-busy') === 'false');
    assert.ok(await kill.isDisabled());
    assert.match(await page.locator('#drawerBody').textContent(), /超时/);
    assert.doesNotMatch(await page.locator('#drawerProcSub').textContent(), /已退出/);
    await page.click('#btnRefreshDrawer');
    await finish({ok:true, data:{pid:567,createTime:'124',commandLineDenyReason:'access_denied'}});
    assert.ok(await kill.isEnabled());
    await page.click('#btnRefreshDrawer');
    await finish({ok:true, data:{pid:567,createTime:'124',commandLineDenyReason:'exited'}});
    await page.waitForFunction(() => actKill.disabled);
    assert.deepEqual(errors, []);
    console.log('Inspector focus, replaced selection, stale live frames, replay, PID reuse and inspection outcomes passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
