// Production path with synthetic telemetry, no verifier script.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport: {width: 1024, height: 700}});
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await require('./ui-fixture.cjs')(page, true, true, false);
    const noChecks = async () => assert.deepEqual(await page.evaluate(() =>
      Object.getOwnPropertyNames(window).filter(k => /^__(installCoreSpec|coreSpec)/i.test(k))), []);
    await noChecks();
    await page.evaluate(() => localStorage.setItem('__coreSpecTest', 'true'));
    await page.goto(page.url() + '?verify-offscreen=1');
    await page.waitForSelector('#procTableBody tr[data-key]', {timeout: 3500});
    await noChecks();
    await page.keyboard.press('Control+k');
    await page.locator('#cmdInput').waitFor({timeout: 2800});
    await page.keyboard.press('Escape');
    await page.evaluate(() => window.pushFrame(structuredClone(window.sample)));
    await noChecks();
    await page.locator('.nav-item[data-view="hardware"]').click();
    await page.locator('button[data-hw-tab="memory"]').click();
    const writes = await page.evaluate(() => {
      const mo = new MutationObserver(() => {});
      mo.observe(document.querySelector('[data-hw-panel="gpu"]'),
        {attributes: true, characterData: true, childList: true, subtree: true});
      for (let t = 1; t <= 6; t++) {
        sample.gpu = {enabled:true, available:false, sampledAtMs:t * 1000, devices:[], processes:[]};
        pushFrame(structuredClone(sample));
      }
      const count = mo.takeRecords().length;
      mo.disconnect();
      return count;
    });
    assert.equal(writes, 0);
    await page.locator('button[data-hw-tab="gpu"]').click();
    const tag = page.locator('#hwGpuSourceTag');
    const detail = page.locator('#hwGpuDetailHost');
    assert.equal(await tag.textContent(), '暂无可用显卡');
    assert.match(await detail.innerText(), /未检测到/);
    await page.evaluate(() => {
      sample.gpu = {enabled:true, available:true, sampledAtMs:7000, processes:[],
        devices:[{id:'A',name:'Example',engines:[],sensors:{source:'nvml',pciBound:false}}]};
      pushFrame(structuredClone(sample));
    });
    assert.equal(await tag.textContent(), '1 张物理卡 · DXGI');
    assert.match(await detail.innerText(), /暂无引擎读数/);
    assert.match(await detail.innerText(), /暂无 GPU 进程读数/);
    await page.evaluate(() => {
      sample.gpu.sampledAtMs = 8000;
      Object.assign(sample.gpu.devices[0], {utilizationPct:0,engines:[{type:'3D',utilPct:0}],sensors:{source:'nvml',pciBound:true}});
      pushFrame(structuredClone(sample));
    });
    assert.equal(await tag.textContent(), '1 张物理卡 · DXGI+PDH+NVML');
    assert.match(await detail.innerText(), /引擎空闲/);
    assert.deepEqual(errors, []);
    console.log('Production console: keyboard, live frame, no verification hooks, hidden GPU and source states passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
