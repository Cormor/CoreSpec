// Group navigation must never change the overview or silently choose another PID.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const path = require('node:path');

(async () => {
  const browser = await chromium.launch({ executablePath:process.env.CHROMIUM, args:['--disable-gpu'] });
  const errors = [];
  try {
    const page = await browser.newPage({viewport:{width:647,height:453}});
    page.setDefaultTimeout(3500);
    page.on('pageerror', e => errors.push(e.message));
    await require('./ui-fixture.cjs')(page, true);
    const press = key => page.keyboard.press(key);
    const input = page.locator('#cmdInput');
    const groups = page.locator('#cmdList [data-process=group]');
    const instances = page.locator('#cmdList [data-process=instance]');
    const countSearch = () => page.evaluate(() => sent.filter(m => m.cmd === 'process.search').length);
    const setGroups = () => page.evaluate(() => {
      fixture['process.search'] = { data:[
        {name:'Render.exe',count:52,cpuPct:21.25,privateWsMb:9123.7},
        {name:'RenderService.exe',pid:42,createTime:'133456789012345678',cpuPct:1.06,privateWsMb:32}
      ]};
    });
    const setInstances = delay => page.evaluate(delay => {
      fixture['process.search'] = { delay, data:Array.from({length:52}, (_,i) => ({
        name:'Render.exe', pid:9000 + i, createTime:String(133456789012345678n + BigInt(i)),
        cpuPct:i === 51 ? null : Math.max(0, 12.4 - 8.65 * i), privateWsMb: Math.max(22, 4100 - i * 927)
      }))};
    }, delay);

    await page.locator('#procSearch').fill('Example');
    await page.waitForTimeout(450);
    await setGroups();
    await press('Control+k');
    await input.fill('Render');
    await groups.waitFor();
    assert.match(await groups.innerText(), /合计 CPU 21.3%/);
    assert.match(await groups.innerText(), /52 个实例/);
    await setInstances(350);
    await press('Enter');
    await press('Backspace');
    await page.waitForTimeout(440);
    assert.equal(await input.inputValue(), 'Render');
    assert.equal(await groups.getAttribute('aria-selected'), 'true');
    assert.equal(await instances.count(), 1);
    assert.equal(await page.locator('#procSearch').inputValue(), 'Example');
    await setInstances(30);
    await groups.click();
    await instances.first().waitFor();
    assert.equal(await instances.count(), 24);
    assert.equal(await page.evaluate(() => sent.filter(m => m.cmd === 'process.search').at(-1).payload.exactName), true);
    assert.match(await instances.first().getAttribute('aria-label'), /CPU 12.4%/);
    assert.match(await instances.nth(2).getAttribute('aria-label'), /CPU 0\.0%/);
    assert.equal(await instances.nth(2).locator('.lx-meter-track').first().isVisible(), true);
    assert.equal(await instances.first().locator('.lx-meter-fill').first().evaluate(el => el.style.transform), 'scaleX(1)');
    assert.ok(await page.evaluate(() => [cmdModal,...cmdList.children].every(el => el.scrollWidth <= el.clientWidth + 1)));
    if (process.env.CORE_SHOTS)
      await page.screenshot({path:path.join(process.env.CORE_SHOTS,'process-group.png')});
    await press('PageDown');
    assert.match(await instances.first().innerText(), /9024/);
    await page.locator('[data-cmd-next]').click();
    assert.equal(await instances.count(), 4);
    await press('PageUp');
    assert.equal(await instances.count(), 24);
    await page.locator('#cmdList').evaluate(el => { el.scrollTop = el.scrollHeight; });
    await press('Enter');
    assert.equal(await input.isVisible(), true, 'Enter must first reveal a scrolled offscreen result');
    assert.ok(await page.locator('#cmdList').evaluate(el => el.scrollTop < 10));
    await input.fill('99999');
    assert.equal(await instances.count(), 0);
    await press('Enter');
    assert.equal(await input.isVisible(), true);
    await input.fill('9051');
    assert.equal(await instances.count(), 1);
    assert.equal(await countSearch(), 3, 'Filtering a snapshot must not query the host');
    await input.dispatchEvent('compositionstart');
    await press('Enter');
    assert.equal(await input.isVisible(), true);
    await input.dispatchEvent('compositionend');
    await page.locator('[data-cmd-back]').click();
    assert.equal(await input.inputValue(), 'Render');
    await page.evaluate(() => fixture['process.search'].data.unshift(
      {name:'Render.exe', pid:19051, createTime:'133456789012340000', cpuPct:67, privateWsMb:123}));
    await press('Enter');
    await instances.first().waitFor();
    await input.fill('9051');
    assert.equal(await instances.count(), 2);
    assert.match(await instances.first().innerText(), /PID 9051/);
    assert.match(await instances.first().getAttribute('aria-label'), /CPU —，私有工作集 22/);
    assert.equal(await instances.first().locator('.lx-meter-track').first().isVisible(), false);
    assert.equal(await instances.first().locator('.lx-meter-track').last().isVisible(), true);
    await press('Enter');
    await page.locator('#inspectorDrawer.open').waitFor();
    const target = await page.evaluate(() => sent.filter(m => m.cmd === 'process.inspect').at(-1).payload);
    assert.equal(target.pid, 9051);
    assert.equal(target.createTime, '133456789012345729');
    assert.equal(await page.locator('#procSearch').inputValue(), 'Example');
    await press('Escape');
    await press('Control+k');
    // Multi-instance group inspection retains session on reopen, restoring group context with input selected & clear button.
    assert.equal(await input.inputValue(), '9051');
    assert.equal(await page.locator('.cmd-group').isVisible(), true);
    assert.equal(await page.locator('[data-cmd-clear]').isVisible(), true);
    await page.locator('[data-cmd-clear]').click();
    assert.equal(await input.inputValue(), '');
    assert.equal(await page.locator('.cmd-group').isVisible(), false);
    await setGroups();
    await page.evaluate(() => { for (const row of fixture['process.search'].data) row.cpuPct = null; });
    await input.fill('Render');
    await groups.waitFor();
    assert.match(await groups.innerText(), /合计 CPU — · [0-9]/);
    assert.match(await instances.innerText(), /CPU — · 32/);
    await setInstances(250);
    await groups.click();
    await press('Escape');
    await page.waitForTimeout(310);
    assert.equal(await input.isVisible(), false);
    assert.equal(await instances.count(), 0);
    assert.equal(await page.evaluate(() => document.activeElement.id), 'procSearch');
    assert.deepEqual(errors, []);
    console.log('Instance groups: focus, paging, IME, filter isolation, PID generation and late replies passed');
  } finally {await browser.close();}
})().catch(error => {console.error(error); process.exitCode=1;});
