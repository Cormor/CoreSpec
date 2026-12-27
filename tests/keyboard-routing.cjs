// Press, autorepeat and release on the production UI. No system input or writes.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const load = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  try {
    for (const [width, height] of [[647,453],[744,520],[1440,900]]) {
      const page = await browser.newPage({viewport:{width,height}});
      page.setDefaultTimeout(3500);
      const errors = [];
      page.on('pageerror', e => errors.push(e.stack));
      await load(page,true,true,false);
      const key = k => page.keyboard.press(k);
      const pauses = () => page.evaluate(() => sent.filter(m => m.cmd === 'telemetry.pause').map(m => m.payload.paused));
      for (let i=0; i<4; i++) await page.keyboard.down('Space');
      await page.keyboard.up('Space');
      assert.deepEqual(await pauses(), [true]);
      await key('Space');
      await page.locator('#procSearch').focus();
      await key('Space');
      assert.deepEqual(await pauses(), [true,false]);
      assert.equal(await page.inputValue('#procSearch'), ' ');
      await page.fill('#procSearch', '');
      await page.focus('#btnFreeze');
      for (let i=0; i<6; i++) await page.keyboard.down('Enter');
      await page.keyboard.up('Enter');
      assert.deepEqual(await pauses(), [true,false,true]);
      await key('Enter');
      assert.deepEqual(await pauses(), [true,false,true,false]);
      await page.evaluate(() => {
        const data = {config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[]},summary:{}};
        fixture['governance.getState'] = {data};
        fixture['process.ruleTargets'] = {data:[]};
        pushFrame(data,'governance.changed');
      });

      const toggle = page.locator('#btnToggleRail');
      const narrow = width < 960;
      for (const [number, target] of [['7','#view-about'],['1','#btnReview'],['5','#govMaster']]) {
        if (narrow) await toggle.click();
        else await toggle.focus();
        assert.equal(await toggle.getAttribute('aria-expanded'),'true');
        await key(number);
        assert.equal(await toggle.getAttribute('aria-expanded'),String(!narrow));
        assert.equal(await page.locator('.nav-item[aria-current=page]:focus').count(),1);
        await page.locator(target).waitFor();
        if (number !== '7') await page.locator(target).click({trial:true});
      }

      for (const kind of ['Rule','Limiter','Watchdog']) {
        const tab = kind === 'Rule' ? 'rules' : 'automation';
        await page.click('[data-gov-tab=' + tab + ']');
        await page.click('[data-new-rule=' + kind + ']');
        const target = page.locator('#govEditor .re-target-input');
        const draft = 'clip-' + kind + '.exe';
        await target.fill(draft);
        await key('Escape');
        await page.focus('#govCancel');
        await key('Control+f');
        assert.equal(await target.evaluate(el => document.activeElement === el &&
          el.selectionStart === el.selectionEnd && el.getClientRects().length > 0),true,kind);
        assert.equal(await target.inputValue(),draft);
        assert.equal(await page.getAttribute('[data-gov-tab=' + tab + ']','aria-selected'),'true');
        await key('/');
        assert.equal(await target.inputValue(),draft + '/');
        await key('Escape');
        if (kind === 'Rule') {
          await page.click('[data-gov-tab=logs]');
          await key('Control+f');
          assert.equal(await page.locator('#govLogSearch:focus:visible').count(),1);
          await page.click('[data-gov-tab=overview]');
          await key('Control+f');
          assert.equal(await page.locator('#govEditor .re-target-input:focus:visible').count(),1);
          assert.equal(await target.inputValue(),draft + '/');
          await key('Escape');
        }
        await page.click('#govCancel');
      }
      await key('Control+f');
      assert.equal(await page.locator('#govAutoSearch:focus:visible').count(),1);
      await page.click('[data-gov-tab=overview]');
      await key('Control+f');
      assert.equal(await page.locator('#govRuleSearch:focus:visible').count(),1);
      await page.locator('#govRuleSearch').blur();
      await key('4');
      await page.locator('#view-startup').waitFor();
      await key('Control+f');
      assert.equal(await page.locator('#serviceSearch:focus:visible').count(),1);
      assert.equal(await page.locator('#view-startup [data-startup-tab=startup]').getAttribute('aria-selected'),'true');
      assert.deepEqual(await pauses(), [true,false,true,false]);
      assert.deepEqual(errors,[]);
      await page.close();
    }
    console.log('Keyboard: one pause per press, compact navigation hit targets, three draft types and text input passed');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
