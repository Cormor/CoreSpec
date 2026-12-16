// Public WebView messages only; no ETW session or access to real connections.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const { studio } = require('../scripts/capture-previews.cjs');
const loadUI = require('./ui-fixture.cjs');

async function run(browser, width, height, theme, scale) {
  const page = await browser.newPage({viewport:{width,height}, deviceScaleFactor:scale});
  const errors = [];
  page.on('pageerror', e => errors.push(e.stack));
  page.setDefaultTimeout(4000);
  const data = studio(theme), sample = data.sample, proc = sample.processes[1];
  const owner = {pid:proc.pid, createTime:proc.createTime};
  const start = sample.timestampMs;
  const point = (i, split = false) => ({
    t:start + i*1000, downBytesSec:i===0 ? 0 : 1000 + i*100, upBytesSec: i*10, breakBefore:split
  });
  const ipv6 = '2001:db8:8514:92ab:5a13:6c04:3451:1234';
  const connections = Array.from({length:200},(_,i) => ({
    ...owner, protocol:i%2?'TCP6':'TCP', state:i%2?'FIN_WAIT2':'Established', domain:'LOOPBACK',
    localAddress:i%2?ipv6:'127.0.0.1', localPort:44000+i,
    remoteAddress:i%2?'::1':'127.0.0.1', remotePort:443, downBytesSec:499998000, upBytesSec:1260000000
  }));
  function reading(history, fast) {
    const latest = history.at(-1);
    return { ...owner, etwAvailable:true, history, rateTimestampMs:latest?.t ?? null,
      loopbackBytesSec:latest ? 241 : null, connectionsPending:false,
      downBytesSec:latest?.downBytesSec ?? null, upBytesSec:latest?.upBytesSec ?? null,
      ...(fast ? {} : { connections, connectionCount:218 }) };
  }
  Object.assign(sample.network,{sampledAtMs:start, focusEpoch:2, focus:reading([point(0,true)])});
  sample.frameSeq = 10;
  await loadUI(page, true, true, false, data);
  await page.click('#procTableBody tr[data-key="' + proc.key + '"]');
  await page.click('#dtabNet');
  await page.waitForSelector('.drawer-net-scroll');
  const send = (seq, history, fast = false, overrides = {}) => page.evaluate(
    ({seq, focus, fast, pid, ct}) => {
      const network = { perProcessNetStatus:'active', focusEpoch:seq < 19 ? 2 : 3, focus };
      const stamp = focus.rateTimestampMs || sample.timestampMs;
      if (fast) {
        // A sparse rate with a valid owner must not supersede a focus sample,
        // including measured zero or an intentional gap.
        pushFrame({frameSeq:seq, timestampMs:stamp, network,
          pidNetCreateTimes:{[pid]:ct},pidNetRates:{[pid]:[9999999,1000,10]}},'telemetry.fast');
      } else {
        pushFrame({...sample, frameSeq:seq, timestampMs:stamp,
          network:{...sample.network, ...network, sampledAtMs:stamp}});
      }
    },{seq, focus:{...reading(history,fast), ...overrides}, fast,pid:proc.pid,ct:proc.createTime});
  const text = id => page.locator('#'+id).innerText();
  const expectPaths = async (down, up = down) => {
    const result = await page.evaluate(() => [dNetSparkDown, dNetSparkUp].map(path =>
      (path.getAttribute('d')||'').replace(/[^A-Za-z]/g,'')));
    assert.deepEqual(result,[down,up]);
  };
  const shape = await page.evaluate(() => {
    const body = dNetConnBody, scroll = body.closest('.drawer-net-scroll'), table = body.closest('table');
    const over = [...table.querySelectorAll('th,.conn-summary td,.conn-route td')].some(el => {
      const range=document.createRange();
      range.selectNodeContents(el);
      return el.scrollWidth > el.clientWidth || (!el.closest('.conn-route') &&
        range.getBoundingClientRect().height > 23);
    });
    const head = table.tHead.getBoundingClientRect().top;
    scroll.scrollTop = scroll.scrollHeight;
    const sticky = Math.abs(table.tHead.getBoundingClientRect().top - head) < 2;
    const result = {count:body.querySelectorAll('.conn-summary').length, over, sticky,
      single:drawerBody.clientHeight === drawerBody.scrollHeight && scroll.scrollTop > 0 &&
        scroll.scrollWidth === scroll.clientWidth && scroll.clientHeight > 100,
      last:body.lastElementChild.innerText};
    scroll.scrollTop = 0;
    return result;
  });
  assert.deepEqual({...shape,last:null},{count:200,over:false,sticky:true,single:true,last:null});
  assert.ok(shape.last.includes('[' + ipv6 + ']:44199') && shape.last.includes('[::1]:443'),shape.last);
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (200/218)');
  await expectPaths('');
  assert.equal(await text('dNetTot'),'0 B/s');
  assert.equal(await text('dNetPeakLbl'),'单向峰值 0 B/s');
  const hint = page.locator('#dNetChartHint');
  const tableTop = () => page.locator('.drawer-net-scroll').evaluate(el => el.getBoundingClientRect().top);
  const chartAnchor = await tableTop();
  assert.ok(await hint.isVisible());
  assert.match(await hint.innerText(), /连续采样/);
  // A manual detail refresh completes while the reader is browsing the
  // independent connections, not the top of the process list.
  const scroll = await page.locator('.drawer-net-scroll').elementHandle();
  const position = await scroll.evaluate(el => {
    el.focus();
    el.scrollTop = 1200;
    btnRefreshDrawer.click();
    return el.scrollTop;
  });
  await page.locator('#drawerBody[aria-busy=false]').waitFor();
  assert.ok(position > 0);
  assert.ok(await scroll.evaluate((el,top) => document.activeElement === el &&
    el === dNetConnBody.closest('.drawer-net-scroll') && el.scrollTop === top,position));
  await scroll.evaluate(el => { el.scrollTop = 0; });

  assert.ok(await page.evaluate(() => {
    const a = getComputedStyle(dNetSparkDown), b = getComputedStyle(dNetSparkUp);
    return a.stroke !== b.stroke && a.strokeDasharray === 'none' && b.strokeDasharray !== 'none' &&
      a.stroke === getComputedStyle(document.querySelector('.conn-series-down')).color &&
      b.stroke === getComputedStyle(document.querySelector('.conn-series-up')).color;
  }));
  assert.ok(await page.evaluate(() => [...dNetPeakLbl.parentNode.children].every(el =>
    el.scrollWidth <= el.clientWidth && el.getBoundingClientRect().height < 22)));
  const record = await page.locator('.conn-summary').first().elementHandle();
  const first = Array.from({length:6},(_,i)=>point(i,i===0));
  await send(13,[point(5)],true);
  assert.ok(await record.evaluate(el => el === dNetConnBody.firstElementChild));
  await send(12,first.slice(0,5)); // slow projection fills four missing harvests
  await expectPaths('MLLLLL');
  assert.ok(await hint.isHidden());
  assert.equal(await tableTop(),chartAnchor);
  assert.equal(await text('dNetTot'),'1.6 KB/s');
  assert.equal(await text('dNetLoop'),'241 B/s');
  await send(14,[],true);
  await expectPaths('MLLLLL');
  assert.equal(await text('dNetTot'),'—');
  assert.equal(await text('dNetLoop'),'—');
  await send(15,[point(6,true)],true);
  await expectPaths('MLLLLL');
  await send(16,[point(7)],true);
  await expectPaths('MLLLLLML');
  await send(17,[...first,point(6,true),point(7),{...point(8),downBytesSec:null},point(9)]);
  await expectPaths('MLLLLLML','MLLLLLMLLL');
  await send(18,[{...point(0),downBytesSec:900000000},point(68,true),point(69)]);
  await expectPaths('ML');
  assert.match(await text('dNetPeakLbl'),/7\.9 KB\/s/);
  await send(19,[point(1,true)],true); // host split after clock rollback
  await expectPaths('');
  await send(18,[point(60),point(61)]); // late packet from the pre-reset epoch
  await expectPaths('');
  await send(20,[point(2)],true);
  await expectPaths('ML');
  await send(21,[point(3,true),point(4)],false,{
    connections:[connections[0],{...connections[0],createTime:'1'}, {...connections[0],createTime:Number(proc.createTime)}],
    connectionCount:1
  });
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (1)');
  await send(22,[point(5),point(6)],false,{connections:[],connectionCount:0});
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (0)');
  assert.equal(await page.locator('.conn-summary').count(),0);
  // Even if no close acknowledgement has arrived, a new tab never
  // paints the previous subscription's speed or filtered connections.
  await page.evaluate(() => {
    dtabOverview.click();
    dtabNet.click();
  });
  await expectPaths('');
  assert.equal(await text('dNetTot'),'—');
  assert.match(await text('dNetConnBody'), /正在读取/);
  const fresh = (seq, epoch, focus, fast = false) => page.evaluate(
    ({seq,epoch,focus,fast,conn}) => {
      const network = {...sample.network, focusEpoch:epoch, focus, connections:[conn]};
      const frame = {...sample, frameSeq:seq, network, timestampMs:sample.timestampMs+12000};
      pushFrame(frame, fast ? 'telemetry.fast' : 'telemetry');
    },{seq,epoch,focus,fast,conn:connections[0]});
  const pending = {...reading([],true),connectionsPending:true};
  await fresh(23,4,null);
  assert.match(await text('dNetConnBody'),/正在读取/);
  assert.match(await hint.innerText(), /第一笔/);
  assert.equal(await text('dNetTot'),'—');
  await fresh(24,5,pending);
  assert.match(await text('dNetConnBody'),/正在读取/);
  await fresh(25,5,reading([point(10,true)],true),true);
  assert.match(await text('dNetConnBody'),/正在读取/);
  assert.equal(await text('dNetLoop'),'241 B/s');
  await fresh(24,5,{...reading([point(9,true)],true),connectionCount:1});
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (1)');
  assert.equal(await page.locator('.conn-summary').count(),1);
  await fresh(24,5,pending);
  assert.equal(await page.locator('.conn-summary').count(),1);
  await fresh(25,5,pending);
  assert.equal(await page.locator('.conn-summary').count(),1);
  const flat = Array.from({length:31},(_,i)=>({...point(0),t:start+i*1000,breakBefore:i===12}));
  await fresh(26,5,{...reading(flat,true),connectionCount:1});
  await expectPaths('MLML');
  assert.equal(await text('dNetPeakLbl'),'单向峰值 0 B/s');
  // Re-subscribing from a frozen older frame invalidates both the
  // curve and all four values, including loopback, before ETW is ready.
  await fresh(105,5,reading([point(31)],true),true);
  await fresh(100,7,pending);
  await expectPaths('');
  for (const id of ['dNetUp','dNetDown','dNetTot','dNetLoop']) assert.equal(await text(id),'—');
  assert.match(await text('dNetConnBody'),/正在读取/);
  await fresh(106,7,reading([point(1,true)],true),true);
  await fresh(107,7,reading([point(2)],true),true);
  await expectPaths('ML');
  await fresh(108,8,null,true);
  await expectPaths('');
  assert.equal(await text('dNetLoop'),'—');
  await fresh(109,7,reading([point(30),point(31)],false)); // later sequence but stale epoch
  await expectPaths('');
  assert.match(await text('dNetConnBody'),/正在读取/);
  // Connections survive a *rate* epoch reset (pause/resume, clock
  // correction), but not a different subscription or a recycled PID.
  const projection = (id, history, fields={}) => ({
    ...reading(history,true), subscriptionId:10, projectionId:id, ...fields
  });
  const table = {connectionCount:1, connections:[connections[0]]};
  await fresh(110,10,projection(1,[point(30,true),point(31)],table));
  await expectPaths('ML');
  const connected = await page.locator('.conn-summary').first().elementHandle();
  await fresh(111,11,projection(2,[point(1,true)]),true);
  await expectPaths('');
  assert.ok(await connected.evaluate(el => el === dNetConnBody.firstElementChild));
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (1)');
  await fresh(112,12,projection(3,[]),true);
  await expectPaths('');
  assert.equal(await text('dNetTot'),'—');
  assert.ok(await connected.evaluate(el => el === dNetConnBody.firstElementChild));
  await fresh(113,12,projection(4,[point(2,true)]),true);
  await fresh(114,12,projection(6,[point(3)]),true);
  const two = [point(2,true),point(3)];
  await expectPaths('ML');
  // A later rate can carry an earlier table. Let the complete publication
  // update the table even though its process scan is older.
  const newerTable = {connectionCount:2,connections:connections.slice(0,2)};
  await fresh(113,12,projection(5,two.slice(0,1),newerTable));
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (2)');
  const last = await text('dNetTot');
  assert.notEqual(last,'—');
  await fresh(114,12,projection(4,two.slice(0,1),table));
  await expectPaths('ML');
  assert.equal(await text('dNetTot'),last);
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (2)');
  // A view projection can read the same frame before the owner cache
  // is repopulated. Empty is older here; a new epoch below still clears.
  await fresh(114,12,null);
  await expectPaths('ML');
  assert.equal(await text('dNetTot'),last);
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (2)');
  // Same scan sequence in the 5 s setting. Neither a late value nor a
  // late explicit gap may replace a newer focus observation.
  await fresh(115,12,projection(9,two,newerTable));
  await fresh(115,12,projection(8,[],table));
  assert.equal(await text('dNetTot'),last);
  await fresh(115,12,projection(10,[],{...newerTable,history:two}));
  await fresh(115,12,projection(9,two,table));
  assert.equal(await text('dNetTot'),'—');
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (2)');
  await fresh(116,14,projection(11,[point(10,true)],{subscriptionId:14}),true);
  assert.match(await text('dNetConnBody'),/正在读取/);
  await expectPaths('');
  // The global channel is active throughout, but this process may have
  // no rate yet, a frozen history, or no two adjacent readings.
  const offline = {etwAvailable:false,rateTimestampMs:null,downBytesSec:null,upBytesSec:null,loopbackBytesSec:null};
  const project = (id, history, extra={}) => fresh(120+id,id,projection(id,history,{...table,subscriptionId:id,...extra}));
  await project(15,[],offline);
  assert.equal(await text('dNetTot'),'—');
  assert.equal(await text('dNetConnCount'),'活跃网络连接 (1)');
  assert.match(await hint.innerText(), /暂时无法/);
  assert.ok(await page.locator('#btnDrawerNetElev').isHidden());
  const pause = isPaused => page.evaluate(isPaused => pushMessage({type:'telemetry.paused',isPaused}),isPaused);
  await pause(true);
  assert.match(await hint.innerText(), /已暂停/);
  assert.equal(await text('dNetCadence'),'已暂停采集');
  await pause(false);
  assert.doesNotMatch(await hint.innerText(), /已暂停/);
  assert.match(await text('dNetCadence'),/每秒/);
  await project(16,[point(0,true),point(1,true)]);
  await expectPaths('');
  assert.match(await hint.innerText(), /连续采样/);
  assert.equal(await text('dNetPeakLbl'),'单向峰值 1.1 KB/s');
  await project(17,[point(0,true),point(1)],offline);
  await expectPaths('ML');
  assert.ok(await hint.isHidden());
  assert.equal(await text('dNetTot'),'—');
  assert.equal(await text('dNetPeakLbl'),'单向峰值 1.1 KB/s');
  await project(18,[]);
  assert.equal(await text('dNetPeakLbl'),'单向峰值 —');
  assert.match(await hint.innerText(), /第一笔/);
  await expectPaths('');
  const stale = n => page.evaluate(({n,focus,t}) => {
    pushFrame({...sample,frameSeq:160+n,timestampMs:t,network:{...sample.network,
      sampledAtMs:t,focusEpoch:19,focus}});
  },{n,t:start+(n+2)*1000,focus:projection(20+n,[point(1,true),point(2)],{...table,...offline,subscriptionId:19})});
  await stale(0);
  const edge = () => page.locator('#dNetSparkDown').evaluate(el => el.getBBox().x);
  const right = await edge();
  await stale(30);
  await expectPaths('ML');
  assert.ok((await edge()) < right - 170);
  await stale(61);
  await expectPaths('');
  assert.equal(await text('dNetPeakLbl'),'单向峰值 —');
  assert.match(await hint.innerText(), /暂时无法/);
  assert.equal(await tableTop(),chartAnchor);

  // The 5 s process frame can predate a wall-clock correction. The same
  // subscription already has a new epoch, from a different time domain.
  const corrected = [{...point(1,true), t:start-90000}, {...point(2), t:start-89000}];
  const epoch = (id, extra={}) => fresh(230,20,projection(id,corrected,
    {...table,subscriptionId:19,...extra}));
  const tick = corrected[1].t;
  await epoch(90); // previous protocol: a real rate timestamp is authoritative
  await expectPaths('ML');
  assert.equal(await text('dNetPeakLbl'),'单向峰值 1.2 KB/s');
  assert.ok((await edge()) > 340);
  await epoch(91,{observedAtMs:tick});
  await expectPaths('ML');
  await epoch(92,{...offline,observedAtMs:tick+30000});
  await expectPaths('ML');
  const frozen = await edge();
  assert.ok(frozen > 166 && frozen < 185);
  assert.equal(await text('dNetTot'),'—');
  await pause(true);
  assert.equal(await edge(),frozen);
  await pause(false);
  await epoch(91,{observedAtMs:tick}); // older full snapshot cannot revive a reading
  assert.equal(await edge(),frozen);
  assert.equal(await text('dNetTot'),'—');
  // A real fast update is a new tick and carries no history on missing data.
  await fresh(231,20,projection(93,[],{...offline,subscriptionId:19,observedAtMs:tick+61000}),true);
  await expectPaths('');
  assert.equal(await text('dNetPeakLbl'),'单向峰值 —');
  assert.deepEqual(errors,[]);
  await page.close();
}

(async()=>{
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,ignoreDefaultArgs:['--hide-scrollbars'],args:['--disable-gpu']});
  try {
    await run(browser,744,520,'light',1.5);
    await run(browser,1280,800,'dark',1);
    console.log('Focused rates, missing samples, phase boundaries, late history and 200 independent connection rows passed');
  } finally { await browser.close(); }
})().catch(e=>{console.error(e);process.exitCode=1;});
