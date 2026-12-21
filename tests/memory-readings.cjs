// Synthetic, isolated WebView input. Exercise production canvases, keyboard
// tooltip, ledger, and the history review without any native operations.
const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,
    ignoreDefaultArgs:['--hide-scrollbars'],args:['--disable-gpu']});
  try {
    for (const dpr of [1,1.5]) {
      const page = await browser.newPage({viewport:{width:1440,height:900},deviceScaleFactor:dpr});
      const errors=[];
      page.setDefaultTimeout(4500);
      page.on('pageerror',e=>errors.push(e.stack));
      await loadUI(page,true,true,false);
      const card=page.locator('#memChamberWrap');
      await page.locator('#canvasMemChamber[data-layout=dials]').waitFor();
      const screenshot=async (name,element)=>{
        const dir=process.env.CORESPEC_MEMORY_EVIDENCE;
        if(dir) await element.screenshot({path:path.join(dir,name+'-'+dpr+'.png')});
      };
      const probes=await page.evaluate(()=>{
        const check=(ok,msg)=>{if(!ok) throw Error(msg);};
        const canvas=document.body.appendChild(document.createElement('canvas'));
        const ctx=canvas.getContext('2d',{alpha:false});
        const viz=new CoreSpecViz.MemoryDualChamberViz(canvas);
        let labels,triangles,points,lines;
        for(const key of ['beginPath','moveTo','lineTo','fillText','fill','stroke']){
          const draw=ctx[key].bind(ctx);
          ctx[key]=(...args)=>{
            if(key==='beginPath')points=[];
            if(key==='moveTo'||key==='lineTo') points.push([key,...args]);
            if(key==='fill'&&points.length===3)triangles.push(points);
            if(key==='fillText')labels.push(args[0]);
            if(key==='stroke'&&Math.abs(ctx.lineWidth-1.4)<.01)lines.push(points);
            return draw(...args);
          };
        }
        const base={...sample.memory,hasDetailedStandbySplit:true,kernelPagedGb:0,kernelNonPagedGb:0};
        const draw=(patch,opts={sync:true})=>{
          labels=[];triangles=[];lines=[];
          const animating=viz.render({...base,...patch},null,opts);
          check(!animating,'availability change scheduled another frame');
          check(!labels.some(t=>/NaN|null|undefined/.test(t)),'invalid numeric text');
        };
        const sizes=[[321,177],[192,134],[188,117],[264,88],[188,88],[162,56]];
        for(const [w,h] of sizes){
          canvas.style.cssText='position:fixed;width:'+w+'px;height:'+h+'px';
          draw({});
          const rails=canvas.dataset.layout==='rails';
          const kernel=label=>h<117||labels.some(t=>t.includes('内核 '+label));
          const zeroUnit = rails ? '0.0G' : '0.0 GiB';
          check(kernel(zeroUnit),'true kernel zero hidden');
          draw({kernelPagedGb:null},{updateText:false});
          check(kernel('—'),'partial kernel misreported');
          draw({},{updateText:false});
          check(kernel(zeroUnit),'kernel did not recover');
          draw({kernelPagedGb:null,kernelNonPagedGb:null,modifiedGb:null,compressedGb:null,
            hasDetailedStandbySplit:false,standbyGb:null,freeGb:0,physicalAvailableGb:9.6},{updateText:false});
          check(kernel('—')&&!labels.some(t=>t.includes('空闲')),'unknown pool or free shown as zero');
          if(rails&&h>=117)check(labels.some(t=>t.includes('可用 9.6G')),'merged available memory missing');
          draw({commitPct:null,commitLimitGb:null,commitChargeGb:null},{updateText:false});
          check(!triangles.length&&labels.includes('提交 —'),'unknown commitment got a marker');
          draw({commitLimitGb:8});
          check(!triangles.length,'off-scale reference');
          for(const cap of [16,26,1024]){
            draw({commitLimitGb:cap});
            check(triangles.length===1,'missing physical reference '+w+'x'+h);
            if(!rails)continue;
            const [[,x,y],[,x1,y1],[,x2,y2]]=triangles[0];
            const pad=w<190?7:10;
            check(Math.abs(x-(pad+(w-2*pad)*16/cap))<=.51,'reference drift');
            check(x1>=0&&x2<=w&&x1<x&&x2>x&&y1===y2&&y1>y&&y1<h,'clipped reference');
          }
        }
        const history=new CoreSpecViz.TimelineScrubberViz(canvas);
        const plot=values=>{
          lines=[];
          history.render(values.map((commitPct,i)=>({timestampMs:1000+i*1000,physicalUsedPct:33,commitPct})),
            0,null,{metric:'mem',sync:true});
          return lines.map(line=>line.map(p=>p[0]).join(','));
        };
        check(plot([0,0,null,54,50]).join()==='moveTo,lineTo,moveTo,lineTo','commit history bridged a gap');
        check(plot([0,0]).join()==='moveTo,lineTo','zero commit lost');
        check(!plot([null,null]).length,'missing commitment drew a line');
        canvas.remove();
        return sizes.length;
      });

      const missing={kernelPagedGb:null,kernelNonPagedGb:null,compressedGb:null,modifiedGb:null,
        hasDetailedStandbySplit:false,physicalAvailableGb:9.6,workingActiveGb:6.4,standbyGb:null,freeGb:null,
        commitChargeGb:null,commitLimitGb:null,commitPct:null,pagefileLimitGb:null,commitPeakGb:null};
      await page.evaluate(m=>{
        const frame=structuredClone(sample);
        Object.assign(frame.memory,m);
        frame.timeline=frame.timeline.slice(-6).map((t,i)=>({...t,commitPct:[0,0,null,50,50,null][i],
          physicalUsedPct:[8,8,8,null,32,null][i]}));
        fixture['view.state']={data:frame};
        pushFrame(frame);
      },missing);
      await page.waitForFunction(()=>kpiMemRemaining.textContent==='—');
      await card.focus();
      const tip=page.locator('#portalTooltip');
      await tip.waitFor({state:'visible'});
      const text=await tip.textContent();
      assert.match(text,/内核池 未采集/);
      assert.match(text,/可用 9.6 GiB/);
      assert.match(text,/已修改 未采集/);
      assert.doesNotMatch(text,/空闲 0|三角标记/);
      await screenshot('缺测仪表',card);
      await screenshot('缺测提示',tip);
      await card.press('Enter');
      await page.waitForSelector('#view-hardware.active[data-hw-tab=memory]');
      const ledger=page.locator('#hwMemLedgerGrid');
      await ledger.locator('.kv-val').first().waitFor();
      const values=()=>ledger.locator('.kv-val').allTextContents();
      assert.deepEqual((await values()).slice(1),['未采集','未采集','9.60 GiB','已合并至可用',
        '未采集 / 未采集','未采集 / 未采集','未采集 / 未采集']);
      await screenshot('硬件账本',ledger);
      await page.evaluate(()=>{
        const frame=fixture['view.state'].data;
        pushMessage({type:'telemetry.fast',data:{frameSeq:10,memory:{...frame.memory,kernelNonPagedGb:0}}});
      });
      assert.equal((await values())[5],'未采集 / 0.00 GiB');
      await page.locator('.nav-item[data-view=overview]').click();
      await page.locator('#btnReview').click();
      const track=page.locator('.review-track').nth(2);
      await track.waitFor();
      assert.equal(await track.locator('strong').textContent(),'—');
      assert.equal(await track.locator('button').textContent(),'50.0%');
      assert.equal(await track.locator('span.mono').textContent(),'25.0%');
      assert.equal((await track.locator('path').getAttribute('d')).split('M').length-1,2);
      const physical=page.locator('.review-track').nth(1);
      assert.equal(await physical.locator('strong').textContent(),'—');
      assert.equal(await physical.locator('span.mono').textContent(),'14.0%');
      assert.equal(await physical.locator('button').textContent(),'32.0%');
      await page.keyboard.press('Escape');
      const timeline=page.locator('#timelineCanvas');
      await timeline.hover({position:{x:Math.floor((await timeline.boundingBox()).width)-1,y:16}});
      await page.waitForFunction(()=>portalTooltip.textContent.includes('内存 — · 提交 —'));
      await page.mouse.move(1,1);
      await page.evaluate(()=>{
        const frame=fixture['view.state'].data;
        const send=memory=>pushMessage({type:'telemetry.fast',data:{frameSeq:++window.seq,memory}});
        window.seq=20;
        const zero={...sample.memory,commitChargeGb:0,commitPct:0,kernelPagedGb:0,kernelNonPagedGb:0};
        send(zero);
        if(!kpiMemSub.textContent.includes('0.0%'))throw Error('missing real zero');
        send(frame.memory);
        if(kpiMemRemaining.textContent!=='—')throw Error('stale headroom');
        send(zero);
        fixture['view.state'].data={...frame,memory:zero,frameSeq:window.seq};
      });
      await page.setViewportSize({width:960,height:640});
      await page.locator('#canvasMemChamber[data-layout=rails]').waitFor();
      await screenshot('紧凑标记',card);
      await page.setViewportSize({width:760,height:560});
      await page.locator('#canvasMemChamber[data-layout=rails]').waitFor();
      await screenshot('窄屏标记',card);
      await card.focus();
      await tip.waitFor({state:'visible'});
      assert.match(await tip.textContent(),/内核池 0.0 GiB/);
      assert.match(await tip.textContent(),/三角标记/);
      await page.evaluate(m=>{
        const lost={...m,physicalTotalGb:0,physicalUsedGb:0,physicalAvailableGb:0,
          physicalUsedPct:0,workingActiveGb:0,compressedGb:0.7};
        pushMessage({type:'telemetry.fast',data:{frameSeq:++window.seq,memory:lost}});
        if(kpiMemAvailable.textContent!=='—'||collapsedMemVal.textContent!=='—')
          throw Error('blank physical memory presented as zero');
      },missing);
      // Do not blur: an already open tooltip must follow the loss too.
      await tip.waitFor({state:'visible'});
      assert.match(await tip.textContent(),/压缩 0.7 GiB/);
      assert.doesNotMatch(await tip.textContent(),/0\.0 GiB/);
      assert.deepEqual(errors,[]);
      console.log({dpr,probes,tooltip:true,ledger:true,history:true,fastRecovery:true});
      await page.close();
    }
  } finally { await browser.close(); }
})().catch(e=>{console.error(e);process.exitCode=1;});
