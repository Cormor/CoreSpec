// The production listener sees synthetic host projections only. Hold new
// view.state replies across resume to expose even a one-frame stale display.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const { studio } = require('../scripts/capture-previews.cjs');
const load = require('./ui-fixture.cjs');

async function open(page, elevated = true) {
  const data = studio('dark'), sample = data.sample, proc = sample.processes[1];
  const {pid, createTime, key} = proc;
  data.ready.isElevated = sample.network.isElevated = elevated;
  data.ready.perProcessNetStatus = sample.network.perProcessNetStatus = elevated ? 'active' : 'elevation_required';
  const projection = (id, port, down) => {
    const t = sample.timestampMs + id * 1000;
    const point = {t,downBytesSec:down,upBytesSec:12};
    const history = elevated ? (id === 1 ? [{...point,t:t-1000},point] : [point]) : [];
    const focus = {pid,createTime,subscriptionId:id,projectionId:id,etwAvailable:elevated,history,
      downBytesSec:elevated ? down : null, upBytesSec:elevated ? 12 : null,
      rateTimestampMs:elevated ? t : null, loopbackBytesSec:elevated ? 23 : null,
      connectionCount:1, connectionsPending:false, connections:[{pid,createTime,protocol:'TCP',
        localAddress:'127.0.0.1',localPort:port,remoteAddress:'127.0.0.1',remotePort:80,
        state:'Established',domain:'LOOPBACK'}]};
    return {...sample, frameSeq:id * 10, timestampMs:t,
      network:{...sample.network, sampledAtMs:t, focusEpoch:id, focus}};
  };
  await load(page, false, true, false, data);
  await page.evaluate(({proc, current}) => {
    fixture['process.inspect'] = {data:{...proc, readReason:'ok',priorityName:'标准',isCritical:false}};
    const send = chrome.webview.postMessage;
    chrome.webview.postMessage = msg => {
      if (msg.cmd !== 'view.state') return send(msg);
      sent.push(msg);
      if (!window.holdView) {
        const data = msg.payload.networkFocus ? current : sample;
        queueMicrotask(() => pushMessage({type:'reply',reqId:msg.reqId,ok:true,data}));
      }
    };
  }, {proc, current:projection(1, 44101, 777)});
  await page.click('#procTableBody tr[data-key="' + key + '"]');
  await page.locator('#inspectorDrawer.open #drawerBody[aria-busy=false]').waitFor();
  await page.click('#dtabNet');
  await page.locator('#dNetConnBody .conn-summary').waitFor();
  const subscribed = await page.evaluate(() => {
    window.holdView = true;
    const owner = sent.filter(m => m.cmd === 'view.state').at(-1)?.payload.networkFocus;
    sent.length = 0;
    return owner;
  });
  assert.deepEqual(subscribed, {pid,createTime});
  return {key, late:{...projection(1, 44101, 777), frameSeq:15},
    retired:projection(2, 44101, 777), fresh:projection(3, 44102, 333)};
}

function panel(page) {
  return page.evaluate(() => {
    const text = id => document.getElementById(id)?.innerText;
    return {
      rates:['dNetDown','dNetUp','dNetTot','dNetLoop'].map(text),
      paths:['dNetSparkDown','dNetSparkUp'].map(id => document.getElementById(id)?.getAttribute('d') || ''),
      table:text('dNetConnBody'), body:text('drawerBody'), peak:text('dNetPeakLbl'),
      focus:sent.filter(m => m.cmd === 'view.state').map(m => m.payload.networkFocus)
    };
  });
}

async function resume(page) {
  await page.evaluate(() => {
    Object.defineProperty(document,'hidden',{value:true,configurable:true});
    document.dispatchEvent(new Event('visibilitychange'));
    pushMessage({type:'lifecycle',state:'paused',suspensionId:'focus-test'});
  });
  await cleared(page); // The old DOM must be safe before the first visible paint.
  await page.evaluate(() => {
    delete document.hidden;
    document.dispatchEvent(new Event('visibilitychange'));
    pushMessage({type:'lifecycle',state:'active',isPaused:false});
  });
}

async function end(page, key, reason) {
  await page.evaluate(({key, reason}) => {
    const data = {...sample, frameSeq:20, processes:sample.processes.filter(p => p.key !== key),
      selectedProcess:null, selectionEnd:{key,reason}, network:{...sample.network, focusEpoch:2, focus:null}};
    // Until this verdict a row-hover update can legitimately repeat the
    // subscription. Start observing in the same task, before dispatch, so
    // the immediate release and all later view updates are both checked.
    sent.length = 0;
    pushMessage({type:'telemetry',activeView:'overview',data});
  }, {key,reason});
}

const empty = ['—','—','—','—'];
async function cleared(page) {
  const current = await panel(page);
  assert.deepEqual(current.rates, empty);
  assert.deepEqual(current.paths, ['', '']);
  assert.doesNotMatch(current.peak, /777|333/);
  assert.doesNotMatch(current.table, /4410[12]/);
}

async function resubscribe(page, minimize) {
  const {late, retired, fresh} = await open(page);
  const before = await panel(page);
  assert.deepEqual(before.rates, ['777 B/s','12 B/s','789 B/s','23 B/s']);
  assert.match(before.table, /44101/);
  for (const path of before.paths) assert.match(path, /M.*L/);
  const retire = () => page.evaluate(() => pushMessage({type:'network.retired',focusEpoch:2}));
  const project = data => page.evaluate(data => pushMessage({type:'telemetry', activeView:'overview', data}), data);
  if (minimize) await retire();
  else await resume(page);
  await cleared(page);
  await project(late);
  await cleared(page);
  if (minimize) {
    await project(retired); // The retirement fence includes its own epoch.
    await cleared(page);
  }
  await project(fresh);
  const current = await panel(page);
  assert.deepEqual(current.rates, ['333 B/s','12 B/s','345 B/s','23 B/s']);
  assert.deepEqual(current.paths, ['', ''], 'the first sample cannot connect to the previous subscription');
  assert.match(current.table, /44102/);
  assert.doesNotMatch(current.table, /44101/);
  assert.match(current.peak, /333 B\/s/);
  if (minimize) {
    await retire(); // Delayed duplicate notification must not erase newer data.
    assert.deepEqual(await panel(page), current);
  }
}

async function delayedProjection(page, fast, sameFrame) {
  const {fresh} = await open(page);
  await resume(page);
  // Resume restores the subscription natively. Revisiting the tab gives us
  // a real outstanding view.state request, not an invented response ID.
  await page.click('#dtabOverview');
  await page.click('#dtabNet');
  const {network} = fresh;
  // A cached full frame can be projected twice. The equal-sequence fast
  // case tests the protocol boundary; today's fast ticks use distinct IDs.
  const timestampMs = sameFrame ? fresh.timestampMs : fresh.timestampMs - 500;
  // Fast and full use distinct host sequences; sameFast probes the client boundary only.
  const frameSeq = sameFrame ? fresh.frameSeq : fresh.frameSeq - 1;
  const stale = {...fresh, frameSeq, timestampMs, processes:[], selectedProcess:null,
    network:{...network, sampledAtMs:timestampMs, focus:null, connections:[]}};
  const {target, before} = await page.evaluate(({fresh, stale, fast}) => {
    // A row-hover timer can legitimately send another view.state between
    // Playwright calls. Deliver both messages in one job against the current
    // outstanding request. Read the UI before replying, not the test fixture.
    const latest = () => sent.filter(m => m.cmd === 'view.state').at(-1);
    const request = latest();
    let data = fresh;
    if (fast) {
      const {focus, focusEpoch} = fresh.network;
      delete focus.connections;
      delete focus.connectionCount;
      data = {frameSeq:fresh.frameSeq, timestampMs:fresh.timestampMs,
        network:{focusEpoch, perProcessNetStatus:'active', focus}};
    }
    pushMessage({type:fast ? 'telemetry.fast' : 'telemetry', activeView:'overview', forceRefresh:true, data});
    const before = {
      rates:['dNetDown','dNetUp','dNetTot','dNetLoop'].map(id => document.getElementById(id).innerText),
      table:dNetConnBody.innerText, peak:dNetPeakLbl.innerText
    };
    if (latest() !== request) throw Error('live projection superseded the request');
    pushMessage({type:'reply', reqId:request.reqId, data:stale, ok:true});
    return {target:request.payload.networkFocus, before};
  }, {fresh, stale, fast});
  const {pid, createTime} = network.focus;
  assert.deepEqual(target, {pid, createTime});
  assert.deepEqual(before.rates, ['333 B/s','12 B/s','345 B/s','23 B/s']);
  assert.match(before.table, fast ? /正在读取/ : /44102/);
  const verify = async () => {
    const {rates, table, peak} = await panel(page);
    assert.deepEqual({rates, table, peak}, before);
  };
  await verify();
  // With an empty process cache the drawer can skip that paint entirely.
  // Refresh from its retained snapshot: unchanged pixels alone are no proof.
  await page.click('#btnRefreshDrawer');
  await page.locator('#inspectorDrawer.open #drawerBody[aria-busy=false]').waitFor();
  assert.ok(await page.evaluate(() => sent.some(m => m.cmd === 'process.inspect')));
  await verify();

  await page.evaluate(data => pushMessage({type:'telemetry', activeView:'overview', forceRefresh:true, data}),
    {...fresh, frameSeq:fresh.frameSeq + 1,
      network:{...network, focusEpoch:sameFrame ? network.focusEpoch : network.focusEpoch + 1, focus:null, connections:[]}});
  await cleared(page);
  assert.match((await panel(page)).table, /正在读取/);
}

async function selectionEnd(page, reason) {
  const elevated = reason === 'PID_REUSED';
  const {key} = await open(page, elevated);
  const elevate = page.locator('#btnDrawerNetElev');
  assert.equal(await elevate.isVisible(), !elevated);
  await end(page, key, reason);
  const ended = async () => {
    const current = await panel(page);
    assert.match(current.table, /已退出.*监测已结束/);
    assert.doesNotMatch(current.body, /正在读取|尚未就绪|44101/);
    assert.ok(await elevate.isHidden());
    assert.equal(current.focus[0], null, 'ending the instance must explicitly release its network focus');
    assert.deepEqual(current.focus.filter(Boolean), [], 'ended instance resubscribed');
    await cleared(page);
  };
  await ended();
  await page.click('#dtabOverview');
  assert.match(await page.innerText('.inspect-readonly-note'), elevated ? /PID 已复用/ : /已退出/);
  assert.equal(await page.innerText('#drawerCpuPrioGroup .prio-group-head .mono'), '标准');
  await page.click('#dtabNet');
  await ended();
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    for (const scenario of ['resume','minimize','lateFull','lateFast','sameFull','sameFast','PROCESS_NOT_FOUND','PID_REUSED']) {
      const page = await browser.newPage({viewport:{width:1280,height:800}});
      const errors = [];
      page.setDefaultTimeout(3500);
      page.on('pageerror', e => errors.push(e.message));
      try {
        if (scenario === 'resume' || scenario === 'minimize') await resubscribe(page, scenario === 'minimize');
        else if (scenario.endsWith('Full') || scenario.endsWith('Fast'))
          await delayedProjection(page, scenario.endsWith('Fast'), scenario.startsWith('same'));
        else await selectionEnd(page, scenario);
        assert.deepEqual(errors, []);
        console.log('Focus lifecycle:', scenario, 'passed');
      } finally { await page.close(); }
    }
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
