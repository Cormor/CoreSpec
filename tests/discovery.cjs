// All commands use the production frontend with a synthetic in-memory host.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1440,height:900}});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(page,true,true,false);
    const click = selector => page.locator(selector).click();
    const key = name => page.keyboard.press(name);
    const active = () => page.evaluate(() => document.activeElement.id);
    const menu = () => click('#btnTopViewMenu');
    const dialog = page.locator('#shortcutDialog');
    const item = label => page.locator('.portal-menu-item').filter({hasText:label}).last();
    const focusedItem = () => page.locator('.portal-menu-item:focus').innerText();
    const expanded = () => page.getAttribute('#btnTopViewMenu','aria-expanded');
    await page.focus('#btnTopViewMenu');
    await key('Enter');
    assert.equal(await focusedItem(),'冷青深色');
    await key('ArrowDown');
    assert.equal(await focusedItem(),'黑金深色');
    await key('Enter');
    assert.equal(await page.locator('html').getAttribute('data-palette'),'gold');
    assert.equal(await active(),'btnTopViewMenu');
    await menu();
    assert.equal(await focusedItem(),'黑金深色');
    assert.equal(await item('黑金深色').getAttribute('role'),'menuitemradio');
    assert.equal(await item('黑金深色').getAttribute('aria-checked'),'true');
    await item('色觉友好').click();
    assert.equal(await page.locator('html').getAttribute('data-a11y'),'color-vision');
    await menu(); await item('铂白浅色').click();
    assert.equal(await page.locator('html').getAttribute('data-theme'),'light');
    await menu(); await item('键盘速查').click();
    await dialog.waitFor();
    await key('2'); await key('Control+k');
    assert.equal(await page.locator('#cmdModal').isVisible(),false);
    assert.equal(await page.locator('.view-section.active').getAttribute('id'),'view-overview');
    for (const [width,height] of [[1440,900],[1240,720],[744,520],[647,453]]) {
      await page.setViewportSize({width,height});
      await page.waitForTimeout(150);
      const bad = await page.evaluate(() => [...document.querySelectorAll(
        '.topbar, #shortcutDialog, #shortcutDialog dt, #shortcutDialog dd')].filter(el =>
          el.scrollWidth > el.clientWidth + 1 || el.scrollHeight > el.clientHeight + 1).map(el=>el.outerHTML.slice(0,90)));
      assert.deepEqual(bad,[]);
    }
    await key('Escape');
    assert.equal(await active(),'btnTopViewMenu');
    await page.locator('#procSearch').focus();
    await key('Shift+?');
    assert.equal(await dialog.isVisible(),false);
    await page.locator('#procSearch').fill('');
    await page.locator('#btnFreeze').focus();
    await key('Shift+?');
    await dialog.waitFor();
    await key('Escape');
    assert.equal(await active(),'btnFreeze');
    await key('6');
    await click('#aboutKeys'); await dialog.waitFor();
    await key('Escape');
    assert.equal(await active(),'aboutKeys');
    await click('#aboutReview');
    await page.locator('#reviewDialog').waitFor();
    await key('Escape');
    assert.equal(await active(),'aboutReview');
    await click('#aboutFind');
    await page.fill('#cmdInput','快捷键');
    await key('Enter');
    await dialog.waitFor();
    await key('Escape');
    assert.equal(await active(),'aboutFind');
    await click('#aboutTray');
    await page.waitForFunction(()=>document.activeElement.name === 'trayStyle');
    assert.equal(await page.locator('.view-section.active').getAttribute('id'),'view-settings');
    await page.emulateMedia({reducedMotion:'reduce'});
    await menu();
    assert.equal(await item('减弱动效').isDisabled(),true);
    assert.equal(await item('减弱动效').getAttribute('aria-checked'),'true');
    await key('End');
    assert.match(await focusedItem(),/键盘速查/);
    await key('ArrowUp');
    assert.equal(await focusedItem(),'色觉友好模式');
    await key('Home');
    assert.equal(await focusedItem(),'冷青深色');
    await key('ArrowUp');
    assert.match(await focusedItem(),/键盘速查/);
    await key('Escape');
    assert.equal(await active(),'btnTopViewMenu');
    assert.equal(await expanded(),'false');
    for (const shortcut of ['Shift+?', 'Control+k']) {
      await menu();
      await key(shortcut);
      await page.waitForSelector(shortcut === 'Control+k' ? '#cmdModal[open]' : '#shortcutDialog[open]');
      assert.equal(await expanded(),'false');
      await key('Escape');
      assert.equal(await active(),'btnTopViewMenu');
    }
    // Tab order should be identical to leaving the closed trigger.
    for (const direction of ['Tab','Shift+Tab']) {
      await page.focus('#btnTopViewMenu');
      await key(direction);
      const expected = await active();
      assert.ok(expected);
      await menu();
      await key(direction);
      assert.equal(await expanded(),'false');
      assert.equal(await active(),expected);
    }
    await menu();
    await page.locator('#btnTopViewMenu').click({delay:60});
    assert.equal(await expanded(),'false');
    await menu();
    await key('Control+f');
    assert.equal(await active(),'procSearch');
    assert.equal(await expanded(),'false');
    assert.deepEqual(errors,[]);
    console.log('Discovery: theme, accessibility, keyboard sheet, guide entry points and focus restoration passed');
  } finally { await browser.close(); }
})().catch(error => {console.error(error);process.exitCode=1;});
