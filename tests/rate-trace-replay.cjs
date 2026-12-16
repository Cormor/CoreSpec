// Node + Playwright. With no file, exercise discontinuities and clock skew.
// CORESPEC_RATE_TRACE points to a completed RateCadenceObservationTests JSON.
// This reader never creates, modifies or requests a trace.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium } = require('playwright');
const fixture = require('./ui-fixture.cjs');

function smoke() {
  const reading = timestampMs => ({timestampMs,diskReadMbSec:0,diskWriteMbSec:1,
    netDownMbps:0.004,netUpMbps:3,netLoopbackMbps:0});
  const timeline = [1000,2000,3000,4000,7400,8400].map(t => ({
    ...reading(t),diskTimestampMs:t-80,netTimestampMs:t-60
  }));
  timeline[2].rateSamples = [{...reading(2400),diskSampled:false,netDownMbps:null}];
  timeline[3].rateSamples = [{...reading(3300),diskSampled:false,netUpMbps:12}];
  timeline[4].priorRateSamples = [reading(4200)];
  timeline[4].breakBefore = true;
  const frame = t => ({timestampMs:t.timestampMs,
    disk:{rateTimestampMs:t.diskTimestampMs,totalReadMbSec:t.diskReadMbSec,totalWriteMbSec:t.diskWriteMbSec},
    network:{rateTimestampMs:t.netTimestampMs,physicalDownMbps:t.netDownMbps,physicalUpMbps:t.netUpMbps,
      loopbackDownMbps:t.netLoopbackMbps,loopbackUpMbps:0}});
  const frames = timeline.map((tick,i)=>({lane:i%2?'fast':'full',frameSeq:i+1,elapsedMs:tick.timestampMs,data:frame(tick)}));
  return {failures:[],phases:[{name:'smoke',timeline}],frames,projections:[
    {label:'open-immediate',data:{...frame(timeline[3]),timestampMs:3970},timeline:timeline.slice(0,4)},
    {label:'reopen-immediate',data:frame(timeline[4]),timeline},
    {label:'reopen-replay',isReplay:true,target:3000,data:frame(timeline[2]),timeline,replayOffsetSec:3}
  ]};
}

(async()=>{
  const file = process.env.CORESPEC_RATE_TRACE;
  const trace = file ? JSON.parse(fs.readFileSync(file,'utf8')) : smoke();
  assert.deepEqual(trace.failures, []);
  for (const key of ['phases','frames','projections']) assert.ok(trace[key]?.length, 'empty ' + key);
  assert.ok(trace.projections.some(p=>p.isReplay) && trace.projections.some(p=>p.label.startsWith('reopen')));
  for (const lane of ['fast','full']) assert.ok(trace.frames.some(f=>f.lane===lane),'missing '+lane);
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,
    ignoreDefaultArgs:['--hide-scrollbars'],args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1440,height:900}});
    const errors=[];
    page.on('pageerror',e=>errors.push(e.message));
    await page.addInitScript(()=>{
      window.__installCoreSpecChecks = api => {
        window.harness = api;
        for (const [key,C] of [['disk',api.Viz.DiskOscilloscopeViz],['network',api.Viz.NetworkSpectrumViz]]) {
          const render = C.prototype.render;
          C.prototype.render = function(...args) {
            const result=render.apply(this,args);
            if(this.canvas.id) {
              api[key]=this;
              api.draws=(api.draws||0)+1;
            }
            return result;
          };
        }
      };
    });
    await fixture(page,false,true,false);
    await page.waitForFunction(()=>window.harness?.network && harness.disk);
    const report = await page.evaluate(async ({phases,frames,projections})=>{
      const {Viz,state}=harness;
      const ticks=phases.flatMap(p=>p.timeline);
      const check=(ok,msg)=>{if(!ok) throw Error(msg);};
      check(ticks.length>1 && ticks.every((t,i)=>Number.isSafeInteger(t.timestampMs) &&
        (!i || ticks[i-1].timestampMs<t.timestampMs)), 'bad history timestamps');
      const summary={ticks:ticks.length,lanes:{},projections:[],sources:{},frozenChecks:0};
      const canvas=document.body.appendChild(document.createElement('canvas'));
      canvas.style.cssText='position:fixed;left:0;top:0;width:922px;height:130px;pointer-events:none';
      const ctx=canvas.getContext('2d',{alpha:false});
      let paths,pen,labels,marks;
      for(const name of ['beginPath','moveTo','lineTo','bezierCurveTo','stroke','arc','fillRect','fillText']){
        const draw=ctx[name].bind(ctx);
        ctx[name]=(...args)=>{
          if(name==='beginPath') pen=[];
          if(['moveTo','lineTo','bezierCurveTo'].includes(name)) pen.push(args.slice(-2));
          if(name==='stroke' && Math.abs(ctx.lineWidth-1.6)<.001) paths.push(pen.slice());
          if(name==='arc'||(name==='fillRect'&&args[2]===4&&args[3]===4)) marks++;
          if(name==='fillText') labels.push(args[0]);
          draw(...args);
        };
      }

      // Build an independent sorted timestamp map from source observations.
      // A null timestamp is a missing-time sentinel, not a measured batch.
      const inspect={};
      for(const kind of ['disk','network']){
        const net=kind==='network';
        const Scope=net?Viz.NetworkSpectrumViz:Viz.DiskOscilloscopeViz;
        const sourceStamp=net?'netTimestampMs':'diskTimestampMs';
        const flag=net?'netSampled':'diskSampled';
        const pair=s=>net?[s.netDownMbps,s.netUpMbps]:[s.diskReadMbSec,s.diskWriteMbSec];
        const fromFrame=d=>{
          const s=d[kind];
          return {time:s.rateTimestampMs??d.timestampMs,measured:s.rateTimestampMs!=null,
            values:net?[s.physicalDownMbps,s.physicalUpMbps]:[s.totalReadMbSec,s.totalWriteMbSec]};
        };
        const valid=v=>v===null||Number.isFinite(v)&&v>=0;
        function records(timeline,live=[]){
          const byTime=new Map(live.map(p=>[p.time,p]));
          let split=false;
          const add=(stamp,s)=>{
            const values=pair(s);
            check(values.every(valid) && (stamp!=null||values.every(v=>v===null)),kind+': invalid reading');
            const time=stamp??s.timestampMs;
            byTime.set(time,{time,values,measured:stamp!=null,split:split||byTime.get(time)?.split});
            split=false;
          };
          const batch=rows=>{
            for(const s of rows||[]){
              split ||= !!s.breakBefore;
              if(s[flag]!==false) add(s.timestampMs,s);
            }
          };
          for(const t of timeline){
            batch(t.priorRateSamples);
            split ||= !!t.breakBefore;
            batch(t.rateSamples);
            add(t[sourceStamp],t);
          }
          return [...byTime.values()].sort((a,b)=>a.time-b.time);
        }
        const all=records(ticks).filter(p=>p.measured);
        for(const p of phases) if(p[kind]) check(records(p.timeline).filter(r=>r.measured).length===p[kind].batches,
          p.name+' '+kind+' raw count differs');
        const observed=new Set();
        const stats=summary.sources[kind]={batches:all.length,missingDirections:0,zeros:0,frameBatches:0,
          renderChecks:0,segments:0,breaks:0};
        for(const r of all) for(const value of r.values) {
          if(value===null) stats.missingDirections++;
          if(value===0) stats.zeros++;
        }
        const log=value=>value==null?null:Math.log10(1+value*(net?4:1));
        function compare(v,rows,anchor,label,commands){
          const points=rows.filter(r=>r.time>=anchor-30000&&r.time<=anchor);
          const where=kind+' '+label+' @'+anchor;
          check(v.scopeBounds?.endTimestampMs===anchor,where+' wrong anchor '+v.scopeBounds?.endTimestampMs);
          check(v._count===points.length,where+' samples '+v._count+' expected '+points.length);
          const ceiling=Math.max(1.5,...points.flatMap(p=>p.values.map(log)));
          const expected=[];
          for(let axis=0;axis<2;axis++){
            let path=null;
            for(let i=0;i<points.length;i++){
              const p=points[i],q=v._pts[i],value=log(p.values[axis]);
              const split=i>0&&(p.split||p.time-points[i-1].time>1500);
              check(q.time===p.time && q[axis?'b':'a']===value,where+' wrong source '+p.time+' axis '+axis);
              check(q.gap===!!split,where+' wrong break '+p.time);
              if(value===null||split) path=null;
              if(value===null) continue;
              // Independently calculate expected Canvas vertices for this
              // fixed-size probe. These are actual path commands, not hit data.
              if(!path) path=[];
              path.push([910-(anchor-p.time)*.03,65.5+(axis?1:-1)*46.5*value/ceiling]);
              if(path.length===2) expected.push(path);
            }
          }
          if(!commands) return;
          check(!marks&&paths.length===expected.length,where+' wrong number of strokes/markers');
          expected.forEach((path,j)=>{
            check(paths[j].length===path.length && path.every((pt,i)=>
              pt.every((coord,k)=>Math.abs(coord-paths[j][i][k])<1e-5)),where+' wrong painted path '+j);
            stats.segments+=path.length-1;
          });
          stats.renderChecks++;
          stats.breaks+=points.filter((p,i)=>i&&(p.split||p.time-points[i-1].time>1500)).length;
          if(label==='history') for(const p of points) if(p.measured) observed.add(p.time);
        }
        function draw(v,data,opts,rows,anchor,label,values){
          paths=[]; labels=[]; marks=0;
          v.render(data,null,{sync:true,...opts});
          compare(v,rows,anchor,label,true);
          const caption=values.map(n=>net?Viz.formatNetMbps(n):Viz.diskRateLabel(n));
          check(labels.includes((net?'↓ ':'▲ 读 ')+caption[0]) &&
            labels.includes((net?'↑ ':'▼ 写 ')+caption[1]),kind+' '+label+' stale labels: '+labels);
        }
        // Every historical position, including rotations out of a 60-tick ring.
        const replay=new Scope(canvas);
        ticks.forEach((t,i)=>{
          const ring=ticks.slice(Math.max(0,i-59),i+1);
          draw(replay,null,{replayTimeline:ring,replayTimestampMs:t.timestampMs},records(ring),t.timestampMs,'history',pair(t));
        });
        check(all.length && all.every(r=>observed.has(r.time)),kind+' missed recorded source times');
        stats.covered=observed.size;

        // Feed raw fast/full captures in delivery order, ignoring older
        // sequence numbers just as the WebView does. No synthesized history.
        const live=new Scope(canvas),received=new Map(),saved=new Map(all.map(p=>[p.time,p]));
        const matched=new Set(),pending=new Set();
        let high=-1;
        for(const f of frames){
          const d=f.data,r=fromFrame(d),s=d[kind];
          check(r.values.every(valid),kind+' invalid frame');
          if(r.measured) {
            const row=saved.get(r.time);
            if(!row && r.time>ticks.at(-1).timestampMs) pending.add(r.time);
            else {
              check(row && row.values.every((value,i)=>value===r.values[i]),
                kind+' missing or changed measured batch '+r.time);
              matched.add(r.time);
            }
          }
          if(f.frameSeq<=high) continue;
          high=f.frameSeq;
          received.set(r.time,r);
          if(net)live.pushSample(...r.values,s.loopbackDownMbps==null||s.loopbackUpMbps==null?null:
            s.loopbackDownMbps+s.loopbackUpMbps,r.time);
          else live.pushSample(...r.values,r.time);
          draw(live,s,{timestampMs:d.timestampMs},records([],[...received.values()]),
            d.timestampMs,'frame '+f.frameSeq,r.values);
        }
        stats.frameBatches=[...received.values()].filter(r=>r.measured).length;
        stats.storedFrameBatches=matched.size;
        stats.pendingAtEnd=pending.size;
        check(stats.frameBatches>0 && stats.segments>0,kind+' empty trace');
        inspect[kind]=p=>{
          const ring=p.timeline.filter(t=>!p.isReplay || t.timestampMs<=p.target);
          const tick=ring.at(-1),d=p.data;
          const anchor=p.isReplay?p.target:Math.max(tick.timestampMs,d.timestampMs);
          const r=fromFrame(d),values=p.isReplay||tick.timestampMs>d.timestampMs?pair(tick):r.values;
          const rows=records(ring,p.isReplay?[]:[r]);
          draw(new Scope(canvas),d[kind],{timestampMs:d.timestampMs,timeline:p.timeline,
            replayTimeline:p.isReplay?p.timeline:null,replayTimestampMs:p.target},rows,anchor,p.label,values);
          if(!p.isReplay && tick.timestampMs>d.timestampMs) {
            const before=ring.filter(t=>t.timestampMs<=d.timestampMs);
            draw(new Scope(canvas),d[kind],{timestampMs:d.timestampMs,timeline:p.timeline,frozen:true},
              records(before),d.timestampMs,p.label+' frozen',r.values);
            summary.frozenChecks++;
          }
          return {anchor,rows,compare,values};
        };
      }
      for(const f of frames) summary.lanes[f.lane]=(summary.lanes[f.lane]||0)+1;
      // Exercise the production view handler and retained chart, with the
      // same fields and clocks as the real snapshot. Only the non-I/O fields
      // are borrowed from the UI fixture.
      for(const p of projections){
        const expected={disk:inspect.disk(p),network:inspect.network(p)};
        const prior=harness.draws;
        state.streamState=p.isReplay?'REPLAY':'LIVE';
        state.replayOffsetSec=p.replayOffsetSec||0;
        const packet={...sample,...p.data,frameSeq:0,isReplay:!!p.isReplay,timeline:p.timeline};
        harness.onTelemetrySnapshot(packet,false,{forceTextUpdate:true});
        for(let i=0;i<30 && harness.draws<prior+2;i++)
          await new Promise(resolve=>requestAnimationFrame(resolve));
        check(harness.draws>=prior+2,p.label+' no production draw');
        const entry={label:p.label,anchor:expected.disk.anchor,frame:p.data.timestampMs};
        for(const kind of ['disk','network']){
          const e=expected[kind];
          e.compare(harness[kind],e.rows,e.anchor,'production '+p.label,false);
          const total=e.values.every(Number.isFinite)?e.values[0]+e.values[1]:null;
          const disk=kind==='disk';
          const actual=document.getElementById(disk?'collapsedDiskVal':'collapsedNetVal').textContent;
          const caption=disk?Viz.diskRateLabel(total):Viz.formatNetMbps(total,state.settings.netRateUnit);
          check(actual===caption,p.label+' stale '+kind+' KPI '+actual+' expected '+caption);
          entry[kind]=harness[kind]._count;
        }
        summary.projections.push(entry);
      }
      canvas.remove();
      return summary;
    },trace);
    // Replay the engine's fast/full event order at the actual JS bridge as a
    // burst, independent of the view.state tests. Rendering may coalesce,
    // but a new frame's measurements must already have reached both scopes.
    await page.reload();
    await page.waitForFunction(()=>window.harness?.network && harness.disk);
    report.bridge=await page.evaluate(frames=>{
      const calls={disk:[],network:[]};
      for(const key of Object.keys(calls)){
        const viz=harness[key],push=viz.pushSample;
        viz.pushSample=function(...args){
          calls[key].push(args);
          return push.apply(this,args);
        };
      }
      let high=0,accepted=0;
      for(const {lane,frameSeq,data} of frames){
        const {disk:d,network:n,timestampMs:t}=data;
        const fast=lane==='fast';
        pushMessage({type:fast?'telemetry.fast':'telemetry',
          data:{...(fast?{}:sample),...data,frameSeq}});
        if(frameSeq>high){
          high=frameSeq;
          accepted++;
          const loop=n.loopbackDownMbps==null||n.loopbackUpMbps==null?null:n.loopbackDownMbps+n.loopbackUpMbps;
          const expected={disk:[d.totalReadMbSec,d.totalWriteMbSec,d.rateTimestampMs??t],
            network:[n.physicalDownMbps,n.physicalUpMbps,loop,n.rateTimestampMs??t]};
          for(const key of Object.keys(calls)){
            const input=calls[key].at(-1);
            if(!expected[key].every((v,i)=>v===input?.[i])) throw Error(key+' bridge lost frame '+frameSeq);
          }
        }
        if(calls.disk.length!==accepted||calls.network.length!==accepted)
          throw Error('duplicate/skipped bridge push '+frameSeq);
      }
      return {accepted,stale:frames.length-accepted};
    },trace.frames);
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({mode:file?'recorded':'smoke',...report},null,2));
  } finally { await browser.close(); }
})().catch(error=>{ console.error(error); process.exitCode=1; });
