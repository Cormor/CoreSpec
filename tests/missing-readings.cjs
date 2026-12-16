// Missing samples must not turn into zero readings, or vice versa.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1180, height:730}});
    page.setDefaultTimeout(3200);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await require('./ui-fixture.cjs')(page,true,true,false);
    const row = page.locator('#procTableBody tr').first();
    await page.evaluate(() => {
      Object.assign(sample.network, {perProcessNetStatus:'active'});
      Object.assign(sample.processes[0], {createTime:'0', key:'567:0', isCommitInversion:true,
        privateWsMb:0, commitMb:600, commitRatio:null, netDownBytesSec:1000000, netTotalBytesSec:1000000});
      Object.assign(sample.memory, {inversionCount:null, compressedGb:null, topInversionRatio:0});
      pushFrame(structuredClone(sample));
    });
    const net = row.locator('td').nth(6);
    assert.match(await net.textContent(), /—/);
    assert.match(await net.getAttribute('title'), /身份/);
    assert.match(await row.textContent(), /未驻留/);
    assert.doesNotMatch(await row.textContent(), /0\.0×|1\.00×/);
    await page.evaluate(() => {
      Object.assign(sample.processes[0], {createTime:'123', key:'567:123', privateWsMb:.5,
        commitRatio:1200, netTotalBytesSec:0, netDownBytesSec:0});
      pushFrame(structuredClone(sample));
    });
    assert.match(await row.textContent(), /1200×/);
    assert.match(await net.textContent(), /0 B\/s/);
    assert.equal(await net.getAttribute('title'), null);
    await page.click('.nav-item[data-view=hardware]');
    await page.click('[data-hw-tab=memory]');
    const ledger = page.locator('#hwMemLedgerGrid');
    assert.match(await ledger.innerText(), /系统内存压缩\s*未采集/);
    assert.match(await ledger.innerText(), /使用中（含压缩）/);
    await page.evaluate(() => {
      Object.assign(sample.memory, {compressedGb:0, inversionCount:0});
      pushFrame(structuredClone(sample));
    });
    assert.match(await ledger.innerText(), /系统内存压缩\s*0\.00 GiB/);
    // Capacity, temperature and rates come from independent sources. The same
    // drive row must also lose its live recovery action in replay.
    await page.evaluate(() => {
      sample.disk.drives = [{name:'F:', label:'Data', readMbSec:2, writeMbSec:0, readIops:1, writeIops:0,
        avgLatencyMs:1, queueDepth:0, totalGb:200, freeGb:50, tempStatus:'elevation_required'}];
      pushFrame(structuredClone(sample));
    });
    await page.click('[data-hw-tab=disk]');
    const drive = page.locator('#hwDiskTableBody tr').first();
    const permission = drive.getByRole('button', {name:/F: 盘温/});
    await permission.waitFor();
    await permission.focus();
    assert.equal(await permission.evaluate(el => el === document.activeElement), true);
    assert.match(await drive.innerText(), /75%/);
    assert.match(await drive.innerText(), /2\.00 MiB\/s/);
    await page.evaluate(() => Object.assign(sample.disk.drives[0], {totalGb:0, freeGb:0, label:''}));
    await page.click('.nav-item[data-view=overview]');
    await page.click('#historyPeak');
    await page.waitForSelector('#appShell[data-stream-mode=replay]');
    await page.click('.nav-item[data-view=hardware]');
    await drive.locator('td[title="该时刻没有卷容量读数"]').waitFor();
    assert.equal(await permission.count(), 0);
    assert.doesNotMatch(await drive.innerText(), /75%|0\/0G|需提权|Data/);
    assert.equal(await drive.locator('td[title="该时刻没有盘温读数"]').textContent(), '—');
    await page.click('#btnHwThermalHelp');
    assert.equal(await page.locator('#popBtnElevTemp').count(), 0);
    await page.keyboard.press('Escape');
    await page.keyboard.press('Escape');
    await page.waitForSelector('#appShell[data-stream-mode=live]');
    await permission.waitFor();
    for (const gone of [false, true]) {
      await page.evaluate(gone => {
        pushFrame(structuredClone(sample));
        const known = { ...sample.disk.drives[0], tempC:42, tempStatus:'ok' };
        const other = { ...sample.disk.drives[0], name:'Y:' };
        pushFrame({frameSeq:gone ? 36 : 35, disk:{...sample.disk, drives:gone ? [other] : [known, other]}},
          'telemetry.fast');
        // The live sensor reply need not have repainted the slow table yet.
        document.querySelector('.hw-temp-permission[aria-label^="F:"]')?.click();
      }, gone);
      assert.equal(await page.getByRole('button', {name:/F: 盘温/}).count(), 0);
      assert.equal(await page.evaluate(() => sent.some(m => m.cmd === 'app.relaunchElevated')), false);
    }
    await page.evaluate(() => {
      Object.assign(sample.disk.drives[0], {tempC:42, tempStatus:'ok'});
      pushFrame(structuredClone(sample));
    });
    assert.match(await drive.innerText(), /42 °C/);
    assert.equal(await permission.count(), 0);
    assert.equal(await page.evaluate(() => sent.some(m => m.cmd === 'app.relaunchElevated')), false);
    assert.deepEqual(errors, []);
    console.log('Missing/zero samples, disk preview and replay recovery transitions passed');
  } finally { await browser.close(); }
})().catch(err => {console.error(err);process.exitCode=1;});
