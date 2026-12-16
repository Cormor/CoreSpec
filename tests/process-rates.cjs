// Synthetic telemetry in the production page. No process actions or native bridge.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({args: ['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1600, height:940}});
    page.setDefaultTimeout(4000);
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    const timeline = [0,1,2].map(i => ({
      timestampMs:100000 + i * 1000, timeLabel:'08:00:0' + i,
      cpuTimePct:25, physicalUsedPct:40, commitPct:45, diskTotalMbSec:2,
      diskReadMbSec:1, diskWriteMbSec:1, netPhysicalMbps:0, netDownMbps:0, netUpMbps:0
    }));
    const zero = {cpuPct:0, equivCores:0, cpuUtilityPct:0, ioReadMbSec:0, ioWriteMbSec:0, cpuHist:[]};
    const busy = {cpuPct:50, equivCores:2, cpuUtilityPct:65, ioReadMbSec:16, ioWriteMbSec:4, cpuHist:[0,25,50]};
    const proc = {key:'567:123', pid:567, parentPid:4, createTime:'123', name:'RenderStudio.exe',
      riskLevel:'L0', privateWsMb:10, workingSetMb:12, commitMb:15, commitRatio:1.5, threads:1,
      handles:10, rowState:'normal', ...zero, ratesPending:true};
    const columns = ['name','pid','cpu','cpuUtil','mem','commit','disk','ioRead','ioWrite','spark','netTotal']
      .map(id => ({id, visible:true}));
    await loadUI(page, true, true, false, {
      sample:{timeline, timestampMs:timeline.at(-1).timestampMs, totalProcessCount:3, processes:[proc],
        self:{cpuPending:true, selfCpuPct:8, hostPrivateWsMb:36, webViewPrivateWsMb:14,
          webViewProcessCount:3, sampleDurationMs:2, sampleP95Ms:4, handleCount:55, gdiObjects:21},
        tail:{processCount:2, ratesPending:true, cpuPct:20, privateWsMb:80}},
      ready:{settings:{tablePrefs:{process:{columns}}, sampleIntervalMs:1000}}
    });
    const row = page.locator('#procTableBody tr[data-key="567:123"]');
    const el = id => page.locator('#' + id);
    const read = () => row.evaluate(tr => Object.fromEntries([...tr.querySelectorAll('[data-proc-tip-col]')]
      .map(item => [item.dataset.procTipCol, item.textContent])));
    async function pending() {
      const values = await read();
      for (const id of ['cpu','cpuUtil','disk','ioRead','ioWrite']) assert.equal(values[id], '—', id);
      assert.match(values.mem, /MiB/);
      assert.match(values.commit, /MiB/);
      assert.equal(await row.locator('polyline').getAttribute('points'), '');
      assert.match(await el('procFooterSummary').textContent(), /2 项合计：CPU — · 内存 80/);
      assert.ok(await row.evaluate(tr => ['cpu','disk','ioRead','ioWrite'].every(id => {
        const td = tr.querySelector('[data-proc-tip-col="'+id+'"]').closest('td');
        return !td.hasAttribute('data-heat') &&
          [...td.querySelectorAll('.lx-meter-fill,.lx-meter-fill-sec')].every(fill =>
            fill.style.transform === 'scaleX(0)' && fill.getBoundingClientRect().width === 0);
      })), 'pending row retained heat or a live fill');
    }
    async function drawerPending() {
      assert.equal(await el('dLiveCpu').textContent(), '—');
      assert.equal(await el('dLiveCpuUtil').textContent(), '—');
      assert.equal(await el('dLiveIo').textContent(), '读 — / 写 —');
      assert.ok(await page.evaluate(() => ['dLiveCpuBar','dLiveIoBar'].every(id => {
        const fill = document.getElementById(id);
        return fill.style.transform === 'scaleX(0)' && fill.getBoundingClientRect().width === 0;
      })));
    }
    await pending();
    await page.evaluate(() => {
      window.originalRow = document.querySelector('#procTableBody tr[data-key]');
      const post = chrome.webview.postMessage;
      chrome.webview.postMessage = message => {
        if (message.cmd !== 'process.inspect') return post(message);
        chrome.webview.postMessage = post;
        window.finishInspection = () => pushMessage({type:'reply', reqId:message.reqId, ok:true,
          data:{pid:567, createTime:'123'}});
      };
    });
    await row.click();
    await el('drawerBody').locator('.detail-loading-placeholder').waitFor();
    await drawerPending();
    await page.evaluate(() => finishInspection());
    await el('drawerBody').locator('.detail-loading-placeholder').waitFor({state:'detached'});
    await drawerPending();
    const disabled = await el('actKill').isDisabled();
    await page.evaluate(() => { window.originalCpu = document.getElementById('dLiveCpu'); });
    const push = (rates, forced = false) => page.evaluate(({rates, forced}) => {
      const p = {...sample.processes[0], ...rates};
      if (!Object.hasOwn(rates, 'ratesPending')) delete p.ratesPending;
      sample.network.perProcessNetStatus = 'active';
      p.netDownBytesSec = 1250000;
      p.netTotalBytesSec = p.netDownBytesSec;
      p.netUpBytesSec = 0;
      sample.processes = [p];
      sample.tail = {...sample.tail, ratesPending:p.ratesPending, cpuPct:p.cpuPct};
      pushMessage({type:'telemetry', data:structuredClone(sample), forceRefresh:forced});
    }, {rates, forced});

    // Omitted flag is a valid interval, including idle readings.
    await push(zero);
    assert.equal((await read()).cpu, '0.0% (0.0核)');
    assert.equal((await read()).disk, '0.0 MiB/s');
    assert.match(await el('procFooterSummary').textContent(), /CPU 0.0%/);
    assert.equal(await el('dLiveCpu').textContent(), '0.00% (0.00 核)');
    assert.equal(await el('dLiveIo').textContent(), '读 0.00 / 写 0.00 MiB/s');
    await push({...busy, ratesPending:false}, true);
    const measured = await read();
    assert.equal(measured.cpu, '50.0% (2.0核)');
    assert.equal(measured.cpuUtil, '65.0%');
    assert.equal(measured.disk, '20.0 MiB/s');
    assert.equal(measured.ioRead, '16.0 MiB/s');
    assert.equal(measured.ioWrite, '4.0 MiB/s');
    assert.ok(await row.locator('polyline').getAttribute('points'));
    assert.equal(await el('dLiveCpu').textContent(), '50.00% (2.00 核)');
    await page.waitForFunction(() => document.getElementById('dLiveCpuBar').getBoundingClientRect().width > 0);

    // Deliberately retain stale nonzero fields. The availability flag wins.
    await push({...busy, ratesPending:true, privateWsMb:30, commitMb:45});
    await pending();
    await drawerPending();
    assert.match(await el('dLiveWs').textContent(), /30.*45/);
    assert.match((await read()).netTotal, /[1-9]/);
    assert.match(await el('dLiveNet').textContent(), /[1-9]/);
    assert.equal(await el('actKill').isDisabled(), disabled);
    assert.ok(await page.evaluate(() => originalRow.isConnected && originalCpu.isConnected));
    await page.evaluate(() => pushFrame({frameSeq:1, memory:{physicalUsedPct:41}}, 'telemetry.fast'));
    await drawerPending();
    await page.keyboard.press('Escape');

    // The same PID and creation time have measured live rates, but no interval
    // at the previous timestamp. A replay must not borrow live values.
    await push(busy, true);
    await page.evaluate(() => {
      const old = structuredClone(sample);
      old.processes[0].ratesPending = old.tail.ratesPending = true;
      fixture['view.state'] = {data:{...old, ...old.timeline[1], isReplay:true, replayOffsetSec:1}};
    });
    await el('timelineCanvas').press('ArrowLeft');
    await page.waitForFunction(() => document.querySelector('#procFooterSummary').textContent.includes('CPU —'));
    await pending();
    await row.click();
    const history = el('drawerBody');
    await history.getByText(/历史快照/).waitFor();
    for (const label of ['CPU 时间','等效核心','估算效用','读取','写入']) {
      assert.equal(await history.locator('.kv-box').filter({hasText:label}).locator('.kv-val').textContent(), '—');
    }
    assert.equal(await el('actKill').count(), 0);
    await page.evaluate(() => { delete fixture['view.state']; });
    await page.keyboard.press('Escape');
    await page.keyboard.press('Escape');
    await page.waitForFunction(() => document.querySelector('#appShell').dataset.streamMode === 'live');
    await row.locator('[data-proc-tip-col=cpu]').filter({hasText:'50.0%'}).waitFor();
    // Self CPU has its own interval, independent of process rows and global CPU.
    const selfFrame = fields => page.evaluate(fields => {
      sample.self = {...sample.self, ...fields};
      if (!fields.cpuPending) delete sample.self.cpuPending;
      pushMessage({type:'telemetry', data:structuredClone(sample)});
    }, fields);
    assert.equal(await el('selfCpuVal').textContent(), '—');
    assert.equal(await el('selfTotalMemVal').textContent(), '50 MiB');
    await el('selfGuardPill').hover();
    await el('selfTooltipCpu').waitFor();
    assert.match(await el('portalTooltip').textContent(), /处理器占比：—.*36.0 MiB.*采样耗时：2.0 ms/);
    await selfFrame({selfCpuPct:0, sampleDurationMs:3});
    assert.equal(await el('selfCpuVal').textContent(), '0.00%');
    assert.match(await el('portalTooltip').textContent(), /处理器占比：0.00%.*采样耗时：3.0 ms/);
    await el('streamStatusPill').click();
    assert.match(await el('selfStreamNote').textContent(), /自身 CPU 0.00%/);
    await selfFrame({cpuPending:true, hostPrivateWsMb:40});
    assert.match(await el('selfStreamNote').textContent(), /自身 CPU — · 内存 54 MiB · 采样 3.0 ms/);
    await page.keyboard.press('Escape');
    await page.setViewportSize({width:960,height:700});
    await el('btnTopViewMenu').click();
    assert.match(await el('selfMenuNote').textContent(), /CPU — · 内存 54 MiB/);
    await selfFrame({selfCpuPct:1.23});
    assert.match(await el('selfMenuNote').textContent(), /CPU 1.23%/);
    assert.equal(await el('selfCpuVal').textContent(), '1.23%');
    assert.deepEqual(errors, []);
    console.log('Process rates: pending, true zero, activity, reset, reused DOM, replay and live recovery passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
