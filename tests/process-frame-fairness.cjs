// Synthetic WebView messages; run the real table and its normal input handlers.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const fixture = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM, args: ['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport: {width: 1240, height: 780}});
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await page.addInitScript(() => { window.__installCoreSpecChecks = api => { window.app = api; }; });
    await fixture(page, true, true, false);
    const result = await page.evaluate(() => {
      app.state.settings.sampleIntervalMs = 100;
      const data = n => ({
        ...sample, frameSeq: 2 * n + 1, timestampMs: 150000 + n * 100,
        processes: [{...sample.processes[0], cpuPct:n, privateWsMb:100+n}],
        self:{selfCpuPct:n, hostPrivateWsMb:20, webViewPrivateWsMb:100+n, sampleDurationMs:5, sampleP95Ms:7}
      });
      const digits = () => {
        const row = procTableBody.rows[0];
        const text = col => row.querySelector('[data-proc-tip-col="' + col + '"]').textContent;
        return [parseFloat(text('cpu')), parseFloat(text('mem')), parseFloat(selfCpuVal.textContent),
          parseFloat(selfTotalMemVal.textContent), parseFloat(kpiCpuTime.textContent)];
      };
      let clock = performance.now() + 1000;
      performance.now = () => clock;
      const full = n => pushMessage({type:'telemetry', data:data(n)});
      const fast = n => pushMessage({type:'telemetry.fast', data:{frameSeq:2*n+2, timestampMs:150000+n*100,
        cpu:{...sample.cpu, timePct:n+40}, memory:sample.memory}});
      const delivered = [];
      // CPU and PID scan start together. The fast result has a higher sequence
      // and reaches the page 20 ms before the slower scan from that tick.
      for (let n=1; n<=30; n++) {
        clock += 100;
        fast(n);
        if (n%2) continue;
        clock += 20;
        full(n);
        delivered.push(digits());
        clock -= 20;
      }
      const freeze = [];
      for (const tray of [false, true]) {
        const pause = value => tray ? pushMessage({type:'telemetry.paused', isPaused:value}) : app.toggleFreeze();
        const n = tray ? 40 : 34;
        pushFrame(data(n));
        clock += 40;
        fast(n+1);
        full(n+1);
        pause(true);
        fast(n+2);
        full(n+2);
        freeze.push(digits());
        pause(false);
        clock += 10;
        fast(n+3);
        full(n+3);
        freeze.push(digits());
      }
      delete performance.now;
      return {delivered, freeze};
    });
    const changes = new Set(result.delivered.map(row => row[0]));
    assert.ok(changes.size >= 7 && changes.size <= 8, JSON.stringify(result.delivered));
    for (const [cpu, mem, self, total] of result.delivered) {
      assert.deepEqual([mem,self,total], [cpu+100,cpu,cpu+120]);
    }
    assert.equal(result.delivered.at(-1)[4], 68, 'late process scan must not rewind the fast CPU reading');
    assert.deepEqual(result.freeze, [35,37,41,43].map(n => [n,n+100,n,n+120,n+40]));

    const boundaries = await page.evaluate(async () => {
      const read = () => parseFloat(procTableBody.querySelector('[data-proc-tip-col="cpu"]').textContent);
      await app.enterReplay(1);
      const replay = read();
      pushMessage({type:'telemetry.paused', isPaused:true});
      const pausedReplay = read();
      await app.exitReplay();
      const returned = [app.state.streamState, read()];
      pushMessage({type:'telemetry.paused', isPaused:false});
      app.switchView('about');
      await app.syncHostViewState();
      fixture['view.state'] = {data:{...sample, processes:[{...sample.processes[0],cpuPct:28}]}};
      app.switchView('overview');
      await app.syncHostViewState();
      return [replay, pausedReplay, returned, read()];
    });
    assert.deepEqual(boundaries, [5,5,['FROZEN',5],28]);

    const order = await page.evaluate(() => {
      const body = procTableBody;
      const rows = Array.from({length:200}, (_,i) => ({...sample.processes[0],
        key:(600+i)+':123',pid:600+i,name:'Demo'+i+'.exe',ioReadMbSec:0}));
      const send = processes => pushFrame({...sample, processes});
      send(rows);
      const first = body.rows[0];
      const obs = new MutationObserver(() => {});
      obs.observe(body, {childList:true, subtree:true, attributes:true, attributeFilter:['style','hidden']});
      send(rows);
      const same = obs.takeRecords().length;
      send([...rows.slice(1), rows[0]]);
      const moves = obs.takeRecords().filter(m => m.target === body && m.addedNodes.length).length;
      obs.disconnect();
      if (body.rows[199] !== first) throw Error('displaced instance was recreated');
      // Move the focused row with native moveBefore when supported and
      // exercise the older WebView insertBefore fallback as well.
      first.focus({preventScroll:true});
      send(rows);
      if (document.activeElement !== first) throw Error('lost focus moving to front');
      body.moveBefore = undefined;
      send([...rows.slice(1), rows[0]]);
      delete body.moveBefore;
      if (document.activeElement !== first) throw Error('lost focus moving to end');
      first.blur();
      send([{...rows[0], createTime:'999', key:'600:999'}, ...rows.slice(1)]);
      if (first.isConnected || body.rows[0].dataset.key !== '600:999') throw Error('reused PID retained old row');
      app.tables.process.setColumnWidth('cpu',150,{skipPersist:true});
      const width = app.tables.process.columnsById.get('cpu').widthPx;
      procTableScroll.scrollTop = 320;
      const scroll = procTableScroll.scrollTop;
      let seed = 97841;
      const rand = () => (seed = seed * 16807 % 2147483647);
      let current = rows.slice();
      for (let pass=0; pass<40; pass++) {
        const prior = new Map([...body.rows].map(row => [row.dataset.key, row]));
        const next = rows.slice(0, 120 + rand()%81);
        for (let i=next.length-1; i>0; i--) {
          const j = rand()%(i+1);
          [next[i],next[j]] = [next[j],next[i]];
        }
        send(next);
        if (body.rows.length !== next.length || next.some((p,i) => body.rows[i].dataset.key !== p.key ||
          (prior.has(p.key) && prior.get(p.key) !== body.rows[i]))) throw Error('order or identity on pass ' + pass);
        current = next;
      }
      const stable = procTableScroll.scrollTop === scroll && scroll > 0 &&
        app.tables.process.columnsById.get('cpu').widthPx === width;
      procTableScroll.scrollTop = 0;
      const target = body.rows[0];
      target.focus({preventScroll:true});
      target.dispatchEvent(new PointerEvent('pointerdown', {bubbles:true, isPrimary:true, button:2}));
      send(current.slice().reverse());
      const focus = document.activeElement === target && target === body.rows[0];
      target.dispatchEvent(new MouseEvent('contextmenu', {bubbles:true, clientX:300, clientY:300}));
      const menu = document.querySelector('.gov-menu')?.textContent.includes(current[0].name);
      return {same,moves,stable,focus,menu};
    });
    assert.deepEqual(order, {same:0,moves:1,stable:true,focus:true,menu:true});
    assert.deepEqual(errors, []);
    console.log('Process frame clocks, freeze, view changes, row stability and reorder passed');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
