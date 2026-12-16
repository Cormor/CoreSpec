// Local UI, synthetic bridge, no traffic or OS interactions.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1280,height:768}});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await require('./ui-fixture.cjs')(page);
    const results = await page.evaluate(() => {
      const {formatNetBytes: bytes, formatNetMbps: mbps, NetworkSpectrumViz, networkPeak} = window.CoreSpecViz;
      const values = [0, 0.25, 999, 1000, 100000, 999949, 999950, 1000000, 999950000, 1000000000];
      const units = ['bytes','bits'];
      return {
        values: values.map(x => bytes(x)),
        adapters: values.map(x => mbps(x / 125000)),
        bits: [1,125,125000,125000000].map(x => bytes(x, 'bits')),
        invalid: [null, undefined, NaN, Infinity, -1].map(x => bytes(x)),
        matches: units.every(u => values.every(x => bytes(x,u) === NetworkSpectrumViz.prototype._formatRate(x/125000,u))),
        peak: networkPeak([{t:1,d:9999,u:0},{t:7000,d:4,u:55},{t:72000,d:99999}], 65000),
        absent: networkPeak([{t:65000,d:null,u:null}], 65000),
        zero: networkPeak([{t:65000,d:0,u:null}], 65000)
      };
    });
    assert.deepEqual(results.values,['0 B/s','<1 B/s','999 B/s','1.0 KB/s','100.0 KB/s','999.9 KB/s','1.0 MB/s','1.0 MB/s','1.00 GB/s','1.00 GB/s']);
    assert.deepEqual(results.adapters, results.values);
    assert.deepEqual(results.bits,['8 bps','1.0 Kbps','1.0 Mbps','1.00 Gbps']);
    assert.deepEqual(results.invalid,Array(5).fill('—'));
    assert.equal(results.matches,true);
    assert.equal(results.peak,55);
    assert.equal(results.absent,null);
    assert.equal(results.zero,0);
    const view = id => page.locator('.nav-item[data-view=' + id + ']').click();
    await view('network');
    await page.waitForFunction(() => netAdapterSummary.textContent.includes('250.0 KB/s'));
    assert.match(await page.locator('#netAdaptersGrid').innerText(), /150\.0 MiB/);
    await view('settings');
    await page.locator('#segNetRateUnit label').last().click();
    assert.equal(await page.locator('input[name=netRateUnit]:checked').inputValue(),'bits');
    await view('network');
    await page.waitForFunction(() => netAdapterSummary.textContent.includes('2.0 Mbps'));
    await view('overview');
    await page.waitForFunction(() => kpiNetMini.textContent.includes('32.0 Mbps'));
    assert.match(await page.locator('#kpiDiskMini').textContent(),/2\.0 MiB\/s/);
    assert.deepEqual(errors,[]);
    console.log('Network SI: ETW, adapter, chart, peaks, unit settings, cumulative MiB and disk isolation passed.');
  } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode = 1;});
