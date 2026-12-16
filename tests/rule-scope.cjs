// Real menu, drawer and C21 picker; synthetic bridge, no writes to the OS.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:744,height:520}});
    page.setDefaultTimeout(3500);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await require('./ui-fixture.cjs')(page, true);
    const ct = '133456789012345679';
    const target = {pid:567, createTime:ct, name:'Example.exe', exePath:'C:\\Games\\Example.exe'};
    const reused = {...target,createTime:'133456789012345678',exePath:'D:\\Tools\\Example.exe'};
    const other = {...target,pid:765,exePath:'D:\\Other\\Example.exe'};
    await page.evaluate(ct => {
      const gov = {config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[]},summary:{}};
      fixture['governance.getState'] = {data:gov};
      pushFrame(gov,'governance.changed');
      Object.assign(sample.processes[0],{key:'567:'+ct,createTime:ct});
      pushFrame(sample);
    },ct);

    const row = page.locator('#procTableBody tr[data-key="567:'+ct+'"]');
    const input = page.locator('.re-target-input');
    const preview = page.locator('.re-preview-pill');
    const mode = () => page.locator('.re-mode-seg [aria-checked=true]').getAttribute('data-segment');
    const writes = () => page.evaluate(() => sent.filter(e=>e.cmd.startsWith('governance.upsert')));
    const candidates = (data,delay=0) => page.evaluate(([data,delay]) => {
      fixture['process.ruleTargets'] = {data,delay,ok:data!==null};
    },[data,delay]);
    const open = async (kind='永久') => {
      await row.click({button:'right'});
      await page.getByText('永久规则 · 所有同名程序',{exact:true}).waitFor();
      await page.getByText('新建'+kind+'规则…',{exact:true}).click();
      await input.waitFor();
    };
    const back = async () => {
      await page.click('#govCancel');
      await page.click('[data-view=overview]');
    };
    const ready = () => page.waitForFunction(() => !document.querySelector('.re-preview-pill').textContent.startsWith('正在'));
    // Neither the visible columns nor the first same-name/same-PID candidate determines the path.
    await candidates([reused,other,target]);
    for (const kind of ['永久',' CPU 限流',' Watchdog ']) {
      await open(kind);
      await ready();
      assert.ok(await page.evaluate(() => [govSubmit, document.querySelector('.re-preview-pill')].every(el => {
        const r = el.getBoundingClientRect();
        return el.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2));
      })));
      assert.equal(await input.inputValue(),target.exePath);
      assert.equal(await mode(),'path');
      assert.match(await preview.innerText(),/命中 1 个/);
      await page.click('#govSubmit');
      const sent = (await writes()).at(-1);
      const rule = sent.payload.rule || sent.payload.limiter || sent.payload.watchdog;
      assert.deepEqual([rule.pattern,rule.matchMode],[target.exePath,'path']);
      await back();
    }
    assert.equal((await writes()).length,3);
    for (const list of [[reused,other],[{...target,exePath:''}],null]) {
      await candidates(list);
      await open();
      await ready();
      assert.equal(await input.inputValue(),'');
      assert.equal(await mode(),'path');
      assert.match(await preview.innerText(),/未取得 Example\.exe.*浏览.*同名/);
      await page.click('#govSubmit');
      assert.equal((await writes()).length,3);
      await back();
    }
    for (const edit of ['name','manual','clear','ime']) {
      await candidates([target,other],400);
      await open();
      if (edit === 'name') await page.click('.re-mode-seg [data-segment=name]');
      else if (edit === 'ime') await input.dispatchEvent('compositionstart');
      else {
        await input.fill('D:\\User\\Choice.exe');
        if (edit === 'clear') await page.click('.re-clear-btn');
      }
      await ready();
      assert.equal(await input.inputValue(),edit === 'name' ? target.name : edit === 'manual' ? 'D:\\User\\Choice.exe' : '');
      assert.equal(await mode(),edit === 'name' ? 'name' : 'path');
      if (edit === 'name') {
        assert.match(await preview.innerText(),/命中 2 个.*所有目录/);
        await page.click('.re-mode-seg [data-segment=path]');
        assert.equal(await input.inputValue(),target.exePath);
        assert.match(await preview.innerText(),/命中 1 个/);
      }
      if (edit === 'ime') await input.dispatchEvent('compositionend');
      await back();
    }
    await candidates([reused]);
    await page.evaluate(data => {fixture['process.inspect']={data};},target);
    await row.click();
    await page.waitForFunction(() => !saveInstance.disabled);
    assert.match(await page.locator('#saveInstance').innerText(),/同名/);
    await page.click('#saveInstance');
    const shortcut = (await writes()).at(-1).payload.rule;
    assert.deepEqual([shortcut.matchMode,shortcut.pattern],['name',target.name]);
    await page.click('#newPathRule');
    await ready();
    assert.equal(await input.inputValue(),target.exePath);
    assert.equal(await mode(),'path');
    await back();
    // A stale detail with a different creation time cannot supply a missing path.
    await page.evaluate(data => {fixture['process.inspect']={data};},reused);
    await row.click();
    await page.locator('#saveInstance').waitFor();
    await page.locator('#drawerBody .detail-loading-placeholder').waitFor({state:'detached'});
    assert.ok(await page.locator('#saveInstance').isDisabled());
    assert.ok(await page.locator('#newPathRule').isEnabled());
    await page.click('#newPathRule');
    await ready();
    assert.equal(await input.inputValue(),'');
    assert.equal(await mode(),'path');
    await page.click('#govSubmit');
    assert.equal((await writes()).length,4);
    await back();
    assert.deepEqual(errors,[]);
    console.log('Rule scope: hidden paths, PID reuse, three editor submissions, missing samples, delayed edits, IME, drawer and same-name shortcut passed');
  } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode=1;});
