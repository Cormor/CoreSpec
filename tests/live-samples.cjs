// Exercise the real bridge listeners with ordered synthetic frames, including
// a first sensor preview arriving after a newer fast tick on a paused page.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const fixture = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport: {width: 1230, height: 780}});
    const errors = [];
    page.on('pageerror', e => errors.push(e.stack));
    await page.addInitScript(() => {
      window.__installCoreSpecChecks = ({state, Viz, onTelemetrySnapshot}) => {
        window.observe = {state, onTelemetrySnapshot, disk:0, net:0};
        for (const [name, Type] of [['disk', Viz.DiskOscilloscopeViz], ['net', Viz.NetworkSpectrumViz]]) {
          const push = Type.prototype.pushSample;
          Type.prototype.pushSample = function (...args) {
            observe[name]++;
            return push.apply(this, args);
          };
        }
      };
    });
    await fixture(page, true, true, false);
    const received = await page.evaluate(() => {
      const {state} = observe;
      const owner = {pid:567, createTime:'133456789012345679'};
      const drive = (name, n) => ({name, label:'', readMbSec:n, writeMbSec:n + 1, readIops:n + 2,
        writeIops:0, avgLatencyMs:.5, queueDepth:2, activePct:1, tempC:null, totalGb:0, freeGb:0});
      const old = structuredClone(sample);
      old.frameSeq = 100;
      old.timestampMs = 100000;
      old.timeLabel = '08:00:00';
      old.memory.inversionCount = 5;
      old.cpu.packageTempC = 70;
      old.cpu.cores[0].tempC = 55;
      old.cpu.cores[1].tempC = null;
      old.disk.drives = [{...drive('F:',1), tempC:41, label:'Data', totalGb:100, freeGb:22}, drive('G:',2)];
      Object.assign(old.network, {perProcessNetStatus:'active', activeTcpCount:8, totalConnectionCount:8,
        focus:{...owner, etwAvailable:true, downBytesSec:12, history:[{t:1}]}});
      Object.assign(old.processes[0], owner, {key:'567:' + owner.createTime, netTotalBytesSec:99});
      old.selectedProcess = structuredClone(old.processes[0]);
      const fresh = {
        frameSeq:103, timestampMs:103000, timeLabel:'08:00:03', healthLevel:'crit',
        cpu:{...old.cpu, timePct:90, isrPct:6, packageTempC:null,
          cores:old.cpu.cores.map(c => ({...c, totalPct:92, tempC:31})).reverse()},
        memory:{...old.memory, physicalUsedPct:91, inversionCount:1},
        disk:{...old.disk, totalReadMbSec:25, totalQueueDepth:3, drives:[drive('G:',17),drive('F:',8)]},
        network:{physicalDownMbps:37, activeTcpCount:0, perProcessNetStatus:'active', etwEventsPerSec:20},
        pidNetRates:{567:[201,202,203]}, pidNetCreateTimes:{567:owner.createTime}
      };
      const before = [observe.disk, observe.net];
      pushFrame(fresh,'telemetry.fast');
      pushFrame(structuredClone(old));
      const merged = structuredClone(state.snapshot);
      pushFrame({...fresh, frameSeq:102, timeLabel:'stale'}, 'telemetry.fast');
      const check = [state.snapshot.frameSeq, state.snapshot.timeLabel, observe.disk - before[0], observe.net - before[1]];
      const staleOwner = structuredClone(old);
      staleOwner.processes[0].createTime = '133456789012345678';
      staleOwner.selectedProcess.rowState = 'grace_exited';
      pushFrame(staleOwner);
      const reused = [state.snapshot.processes[0].netTotalBytesSec, state.snapshot.selectedProcess.netTotalBytesSec];
      // A forced update is not another sample, even if it is a newer projection.
      pushFrame({...old, frameSeq:104});
      const forced = [observe.disk - before[0], observe.net - before[1]];
      // Hidden: full, then fast, then a pause delivered by the native tray.
      Object.defineProperty(document, 'hidden', {configurable:true, value:true});
      pushMessage({type:'telemetry',data:{...old,frameSeq:105}});
      pushFrame({...fresh, frameSeq:106},'telemetry.fast');
      pushMessage({type:'telemetry.paused',isPaused:true});
      delete document.hidden;
      document.dispatchEvent(new Event('visibilitychange'));
      const frozen = [state.streamState, state.snapshot.frameSeq, state.snapshot.cpu.timePct,
        state.snapshot.processes[0].netTotalBytesSec, state.snapshot.network.focus.downBytesSec,
        observe.disk - before[0], observe.net - before[1]];
      // A replay and the initial returned live snapshot are complete projections,
      // never a mixture of thermal or network data from different moments.
      observe.onTelemetrySnapshot({...old,isReplay:true,frameSeq:0},false,{forceTextUpdate:true});
      const replay = [state.snapshot.cpu.timePct, state.snapshot.network.focus.downBytesSec];
      observe.onTelemetrySnapshot({...old,cpu:{...old.cpu,timePct:23}},false,{forceTextUpdate:true});
      const resumed = [state.snapshot.cpu.timePct, state.snapshot.network.focus.downBytesSec];
      return {merged, check, reused, forced, frozen, replay, resumed};
    });
    const {merged:d} = received;
    assert.deepEqual(received.check,[103,'08:00:03',1,1]);
    assert.deepEqual([d.timestampMs,d.cpu.timePct,d.cpu.isrPct,d.cpu.packageTempC], [103000,90,6,70]);
    assert.equal(d.cpu.cores.find(c => c.index === 0).tempC,55);
    assert.equal(d.cpu.cores.find(c => c.index === 1).tempC,null);
    assert.equal(d.cpu.cores[0].totalPct,92);
    assert.deepEqual([d.memory.physicalUsedPct,d.memory.inversionCount],[91,5]);
    assert.deepEqual([d.disk.totalReadMbSec,d.disk.totalQueueDepth],[25,3]);
    assert.deepEqual(d.disk.drives.map(r => [r.name, r.readMbSec, r.tempC, r.totalGb]),[['F:',8,41,100],['G:',17,null,0]]);
    assert.deepEqual([d.network.physicalDownMbps,d.network.etwEventsPerSec,d.network.activeTcpCount],[37,20,8]);
    assert.deepEqual([d.network.focus.downBytesSec,d.network.focus.history.length,d.network.focus.rateTimestampMs],[201,1,103000]);
    assert.deepEqual([d.processes[0].netTotalBytesSec,d.selectedProcess.netTotalBytesSec],[403,403]);
    assert.deepEqual(received.reused,[99,99]);
    assert.deepEqual(received.forced,[1,1]);
    // Both in-flight frames were received while hidden. Resume paints only.
    assert.deepEqual(received.frozen,['FROZEN',106,90,403,201,3,3]);
    assert.deepEqual(received.replay,[50,12]);
    assert.deepEqual(received.resumed,[23,12]);
    const lists = await page.evaluate(() => {
      const lane = new CoreSpecLiveSamples();
      const drive = (name, n) => ({name, readMbSec:n, writeMbSec:0});
      const make = (frameSeq, names, detailsOmitted = false) => ({
        frameSeq, detailsOmitted,
        disk:{totalReadMbSec:frameSeq, drives:names.map(name => drive(name,frameSeq))},
        network:{physicalDownMbps:frameSeq, adapters:names.map(name => ({name,downMbps:frameSeq}))}
      });
      const read = s => [s.frameSeq, s.disk.totalReadMbSec, s.network.physicalDownMbps,
        s.disk.drives.map(d => [d.name,d.readMbSec]), s.network.adapters.map(a => [a.name,a.downMbps])];
      const out = [];
      let frame = lane.fast({}, make(10,['D','N']),10);
      const stale = make(8,['D','OLD']);
      Object.assign(stale.disk.drives[0], {label:'Old name',totalGb:100,freeGb:30});
      Object.assign(frame.disk.drives[0], {label:'',totalGb:120,freeGb:40});
      frame.disk.drives[0].readMbSec = null;
      frame = lane.full(frame,stale,8);
      if (frame.disk.drives[0].label !== '' || frame.disk.drives[0].totalGb !== 120)
        throw Error('an unnamed volume must not inherit the previous label');
      out.push(read(frame)); // 'OLD' must disappear; the new drive N survives.
      frame = lane.fast(frame, make(11,[],true),11);
      frame = lane.full(frame, make(9,[],true),9);
      frame = lane.full(frame, make(10,['X']),10);
      out.push(read(frame));
      frame = lane.full(frame, make(8,['OLD']),8);
      out.push(read(frame));
      frame = lane.full(frame,make(15,[],true),15);
      frame = lane.full(frame,make(12,['Y']),12);
      frame = lane.full(frame,make(14,['Z']),14);
      out.push(read(frame));
      frame = lane.fast(frame,make(16,[]),16);
      frame = lane.full(frame,make(15,['OLD']),15);
      out.push(read(frame)); // explicit absence is not a slim projection
      return out;
    });
    assert.deepEqual(lists[0], [10,10,10,[['D',null],['N',10]],[['D',10],['N',10]]]);
    assert.deepEqual(lists[1], [11,11,11,[['X',10]],[['X',10]]]);
    assert.deepEqual(lists[2], lists[1]);
    assert.deepEqual(lists[3], [15,15,15,[['Z',14]],[['Z',14]]]);
    assert.deepEqual(lists[4], [16,16,16,[],[]]);
    assert.deepEqual(errors,[]);
    console.log('Fast/full sequence, detail merge, identity, hidden freeze, chart and replay boundaries passed');
  } finally { await browser.close(); }
})().catch(err => { console.error(err); process.exitCode=1; });
