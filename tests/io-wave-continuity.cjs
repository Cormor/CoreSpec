// Exercise the real bridge and Canvas2D in a headless browser. Host times
// are synthetic and intentionally unrelated to message delivery time.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const fixture = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({ executablePath:process.env.CHROMIUM,
    ignoreDefaultArgs:['--hide-scrollbars'], args:['--disable-gpu'] });
  try {
    const page = await browser.newPage({ viewport:{width:1253,height:783}, deviceScaleFactor:2 });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.addInitScript(() => {
      window.__installCoreSpecChecks = ({ Viz, state }) => {
        window.trace = { state, draws:0 };
        for (const [name, Type] of [['disk',Viz.DiskOscilloscopeViz],['net',Viz.NetworkSpectrumViz]]) {
          const render = Type.prototype.render;
          Type.prototype.render = function (...args) {
            if (this.canvas.id) {
              trace[name] = this;
              trace.draws++;
            }
            return render.apply(this,args);
          };
        }
      };
    });
    await fixture(page,true,true,false);
    await page.waitForFunction(() => window.trace?.disk && trace.net);
    const recorded = await page.evaluate(() => {
      const check = (ok, msg) => { if (!ok) throw Error(msg); };
      const scroll = document.body.appendChild(document.createElement('div'));
      scroll.style.cssText = 'position:fixed;width:100px;height:50px;overflow:scroll';
      const gutter = scroll.offsetWidth - scroll.clientWidth;
      scroll.remove();
      check(gutter > 0, 'hidden scrollbars');
      const canvas = document.createElement('canvas');
      canvas.style.cssText = 'width:622px;height:100px';
      document.body.appendChild(canvas);
      const ctx = canvas.getContext('2d',{alpha:false});
      let segments, dots, lines, labels;
      for (const name of ['beginPath','lineTo','bezierCurveTo','stroke','arc','fillRect','fillText']) {
        const draw = ctx[name].bind(ctx);
        ctx[name] = (...args) => {
          if (name === 'beginPath') lines = 0;
          if (name === 'lineTo' || name === 'bezierCurveTo') lines++;
          if (name === 'stroke' && Math.abs(ctx.lineWidth - 1.6) < .001) segments += lines;
          if (name === 'arc' || (name === 'fillRect' && args[2] === 4 && args[3] === 4)) dots++;
          if (name === 'fillText') labels.push(args[0]);
          return draw(...args);
        };
      }
      const reading = timestampMs => ({timestampMs,diskReadMbSec:0,diskWriteMbSec:1,
        netDownMbps:0,netUpMbps:1,netLoopbackMbps:0});
      const timeline = Array.from({length:31},(_,i)=>reading(100000 + i*1000));
      const output = {gutter};
      for (const net of [false,true]) {
        const Type = net ? CoreSpecViz.NetworkSpectrumViz : CoreSpecViz.DiskOscilloscopeViz;
        const push = (v,t) => net ? v.pushSample(0,1,0,t) : v.pushSample(0,1,t);
        const verify = (v,opts,n,count,msg,data=null) => {
          segments = dots = 0;
          labels = [];
          v.render(data,null,{sync:true,...opts});
          check(v._count===n && segments===count && !dots,
            msg + ': samples=' + v._count + ' segments=' + segments + ' dots=' + dots);
          const points = v._pts.slice(0,n);
          check(points.every((p,i)=>p.age>=0 && p.age<=30000 && (!i || p.time>points[i-1].time)),
            msg + ': unordered or duplicate sample');
          return points;
        };
        const live = new Type(canvas);
        push(live,100000);
        verify(live,{},1,0,'first sample');
        check(labels.includes(net?'↓ 0 B/s':'▲ 读 0.0 MiB/s'),'first number missing');
        for (let t=105000;t<=130000;t+=5000) push(live,t);
        const wide = verify(live,{timestampMs:130000,timeline},31,60,'5s UI / 1s history');
        check(wide.every((p,i)=>p.time===timeline[i].timestampMs),'replaced a recorded time');
        const fast = new Type(canvas);
        for (let i=0;i<=600;i++) push(fast,70000+i*100);
        verify(fast,{timestampMs:130000,timeline},301,600,'100ms stream');
        check(fast._live.length===301,'unbounded stream');
        const source = new Type(canvas);
        const ticks = [
          {...reading(100000),diskTimestampMs:99900,netTimestampMs:99900},
          {...reading(101000),diskTimestampMs:99900,netTimestampMs:100800,rateSamples:[
            {...reading(100200),diskSampled:false,netSampled:true},
            {...reading(100500),diskSampled:false,netSampled:true}]},
          {...reading(102000),diskTimestampMs:101800,netTimestampMs:101800,rateSamples:[
            {...reading(101300),netSampled:false,diskSampled:true}]},
          {...reading(103000),breakBefore:true,rateSamples:[reading(102600)]}
        ];
        const frame = net ? {physicalDownMbps:0,physicalUpMbps:1} : {totalReadMbSec:0,totalWriteMbSec:1};
        const pts = verify(source,{timestampMs:103000,timeline:ticks},net?7:5,net?10:6,'cold start',frame);
        check(pts.at(-2).gap && !pts.at(-1).gap, 'short pause not preserved');
        const before = JSON.stringify(source._live);
        verify(source,{replayTimestampMs:101000,replayTimeline:ticks},net?4:1,net?6:0,'replay cutoff');
        check(JSON.stringify(source._live)===before,'replay contaminated live stream');
        const shifted = new Type(canvas);
        push(shifted,130000);
        push(shifted,123000);
        push(shifted,124000);
        verify(shifted,{timestampMs:124000,timeline:[reading(130000),reading(123000),reading(124000)]},2,2,'clock reset');
        const pause = new Type(canvas);
        push(pause,100000);
        pause.interrupt();
        push(pause,101000);
        verify(pause,{},2,0,'uncommitted pause');
        verify(pause,{timeline:[reading(100000),{...reading(101000),breakBefore:true,
          rateSamples:[reading(100600)]}]},3,2,'two breaks for one pause');
        const interrupted = [reading(100000),{...reading(101000),breakBefore:true,
          priorRateSamples:[reading(100200),{...reading(100300),breakBefore:true,diskSampled:false},
            reading(100400),reading(100550)],
          rateSamples:[reading(100800)]}];
        for (const opts of [{timeline:interrupted},{replayTimeline:interrupted,replayTimestampMs:101000}]) {
          const tail = verify(pause,opts,net?7:6,net?8:6,'pre-pause readings');
          check(tail.filter(p=>p.gap).map(p=>p.time).join(',') === (net?'100300,100800':'100400,100800'),
            'mistimed source-specific pause boundary');
        }
        verify(pause,{replayTimeline:interrupted,replayTimestampMs:100000},1,0,'future pause tail in replay');
        const duplicate = {...reading(101000),diskReadMbSec:null,netDownMbps:null};
        const saved = verify(pause,{timeline:[reading(100000),duplicate]},2,0,'duplicate pause sample');
        check(saved[1].a===null && saved[1].b>0,'saved direction not authoritative');
        const warm = new Type(canvas);
        push(warm,100000);
        const measured = {...frame,rateTimestampMs:100750};
        verify(warm,{timestampMs:101000},2,2,'fresh sensor reading in view reply',measured);
        verify(warm,{timestampMs:101100},2,2,'repeated view reply',measured);
        verify(warm,{timestampMs:101100,frozen:true},0,0,'paused projection',{...frame,rateTimestampMs:101050});
        check(warm._live.length===2,'frozen projection queued a reading');
        output[net?'net':'disk'] = {live:fast._count,slow:live._count,cold:pts.map(p=>p.time),replay:source._count};
      }
      canvas.remove();
      return output;
    });
    // A retained WebView receives two in-flight fast samples, hides,
    // then receives a full frame covering the entire tray interval.
    await page.evaluate(() => {
      const ticks = Array.from({length:31},(_,i)=>({...sample.timeline[i],timestampMs:200000+i*1000}));
      window.sendRate = (seq,t,stamp=t) => {
        const value = {frameSeq:seq,timestampMs:t,
          disk:{...sample.disk,rateTimestampMs:stamp},network:{...sample.network,rateTimestampMs:stamp}};
        if (t===230000) pushMessage({type:'telemetry',data:{...sample,...value,timeline:ticks}});
        else pushMessage({type:'telemetry.fast',data:value});
      };
      Object.defineProperty(document,'hidden',{configurable:true,value:true});
      document.dispatchEvent(new Event('visibilitychange'));
      trace.before = trace.draws;
      sendRate(20,200200,200100);
      sendRate(21,200300,200100);
      sendRate(22,200500,200400);
      const view = (t) => pushFrame({...sample,frameSeq:23,timestampMs:t,
        disk:{...sample.disk,rateTimestampMs:t},network:{...sample.network,rateTimestampMs:t}});
      view(200700);
      view(200700);
      sendRate(24,230000);
    });
    await page.waitForTimeout(150);
    assert.equal(await page.evaluate(()=>trace.draws-trace.before),0,'painted while hidden');
    await page.evaluate(()=>{
      delete document.hidden;
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await page.waitForFunction(()=>trace.disk.scopeBounds?.endTimestampMs===230000 && trace.net.scopeBounds?.endTimestampMs===230000);
    const expected = [200000,200100,200400,200700,...Array.from({length:30},(_,i)=>201000+i*1000)];
    const received = await page.evaluate(()=>[trace.disk,trace.net].map(v=>v._pts.slice(0,v._count).map(p=>p.time)));
    assert.deepEqual(received,[expected,expected]);
    await page.evaluate(()=>{
      pushMessage({type:'telemetry.paused',isPaused:true});
      sendRate(25,230200);
      pushMessage({type:'telemetry.paused',isPaused:false});
      sendRate(26,230600);
    });
    await page.waitForFunction(()=>trace.disk.scopeBounds?.endTimestampMs===230600);
    assert.equal(await page.evaluate(()=>[trace.disk,trace.net].every(v=>v._pts[v._count-1].gap &&
      !v._live.some(p=>p.time===230200))),true,'bridged short pause');
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({recorded,hiddenDraws:0,restored:received[0]}));
  } finally { await browser.close(); }
})().catch(error=>{ console.error(error); process.exitCode=1; });
