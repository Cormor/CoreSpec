// Documentation captures of the shipping UI. No native host, verification
// script, user data or network. Usage: node scripts/capture-previews.cjs <out>
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const loadUI = require('../tests/ui-fixture.cjs');

function studio(theme) {
  // The last 30 seconds share the fictional studio in FlyoutReviewTests.
  const loads = [84,71,61,66,88,54,76,41,37,22,49,28,13,24,43,31,18,27,56,39];
  const cores = loads.map((totalPct, index) => ({
    index, coreIndex:index, label:index < 8 ? 'P'+index : 'E'+(index-8), cluster:index < 8 ? 'P' : 'E',
    totalPct, userPct:totalPct-5, kernelPurePct:4.6, dpcPct:.3, isrPct:.1, freqGhz:index < 8 ? 4.8 : 3.6
  }));
  const busy = [22,20,31,29,34,27,23,34,39,32,35,47,55,54,58,62,78,93,56,48,35,38,29,36,30,41,47,42,55,49,46.4];
  const io = [22,21,18,45,68,32,19,16,24,58,48,51,32,46,79,68,102,151,109,81,24,13,25,42,26,30,74,58,93,64,92.6];
  const traffic = [4,3,5,8,7,4,12,9,6,2,2,3,8,5,6,8,6,9,4,2,7,8,14,10,5,5,3,7,11,9,12.8];
  const timeline = Array.from({length:60}, (_, i) => {
    const j = i - 29;
    const timestampMs = Date.parse('2026-06-18T14:03:00+08:00') + j * 1000;
    const timeLabel = new Date(timestampMs + 8*3600000).toISOString().slice(11,19);
    const cpuTimePct = busy[j] ?? (20 + 6 * Math.sin(i) + (i>9 && i<20 ? 29 : 0));
    const diskTotalMbSec = io[j] ?? (28 + (i * 53 % 77));
    const netPhysicalMbps = traffic[j] ?? (5 + i * 37 % 9);
    const diskReadMbSec = j === 30 ? 68.4 : diskTotalMbSec * (.5 + .33 * Math.cos(i));
    const netDownMbps = j === 30 ? 10.4 : netPhysicalMbps * (.55 + .32 * Math.sin(i));
    const physicalUsedPct = j < 0 ? 44 + i * .1 : j < 12 ? 47 + j*.35 : j < 18 ? 51+(j-12)*2 : j<22 ? 63 : 59.375;
    const level = cpuTimePct >= 90 ? 'crit' : 'warn';
    return {timestampMs, timeLabel, cpuTimePct, physicalUsedPct, commitPct:physicalUsedPct - 9.375,
      diskTotalMbSec, diskReadMbSec, diskWriteMbSec:diskTotalMbSec-diskReadMbSec,
      netPhysicalMbps, netDownMbps, netUpMbps:netPhysicalMbps-netDownMbps, netLoopbackMbps:.8, perProcessNetRecorded:true,
      pressure:cpuTimePct >= 65 ? {metric:'cpu', value:cpuTimePct, level, threshold:level==='crit'?90:65} : null,
      hasSpike:j===17, ...(j===17 ? {spikeType:'CPU',spikeTimestampMs:timestampMs, spikeValue:93, spikeLabel:'整机 CPU 93%'} : {})};
  });
  const apps = [
    ['RenderStudio',4820,25.3,4250,7210,61.9,0,0], ['AtlasBrowser',7164,8.4,1260,1810,7.4,920000,14],
    ['AtlasBrowser',9328,5.9,860,1096,2,190000,7], ['FrameEncoder',6532,2.8,750,2960,14,0,0],
    ['StudioSync',5740,1.2,170,217,4.3,310000,4], ['AudioMixer',3036,.88,450,606,.8,0,2],
    ['VectorEdit',5112,.56,710,950,.42,0,0], ['BuildWorker',9580,.38,420,550,2.5,5400,1],
    ['AtlasBrowser',12188,.25,328,410,.28,14900,4], ['PhotoLibrary',7864,.15,940,1240,1.9,2500,1],
    ['AtlasBrowser',8188,.12,267,525,0,7700,3], ['SoundBridge',6008,.11,55,68,.3,0,1],
    ['ClockDesk',3248,.07,183,219,0,0,0], ['AtlasBrowser',1440,.06,132,174,.3,31000,3],
    ['StudioNotes',1588,.03,257,338,0,7200,2]
  ];
  const processes = apps.map(([app,pid,cpuPct,privateWsMb,commitMb,io,bytes,activeConnections],i) => {
    const createTime = String(134260000000000000n + BigInt(pid));
    return {key:pid+':'+createTime,pid,parentPid:4,createTime,name:app+'.exe',displayName:app,
      category:app==='AtlasBrowser'?'browser':'app',riskLevel:'L0',cpuPct,cpuUtilityPct:cpuPct*1.1,equivCores:cpuPct/5,
      privateWsMb,workingSetMb:privateWsMb+80,commitMb,commitRatio:commitMb/privateWsMb,isCommitInversion:commitMb/privateWsMb>=3&&commitMb>=500,
      ioReadMbSec:io*(i%2 ? .2 : .85),ioWriteMbSec:io*(i%2 ? .8 : .15),
      netTotalBytesSec:bytes,netDownBytesSec:bytes*.8,netUpBytesSec:bytes*.2,
      primaryNetDomain:activeConnections ? (i===5 ? 'LOOPBACK' : 'WAN') : '',
      portsSummary:activeConnections ? (i===5 ? ':6144' : ':443') : '',
      netLoopbackBytesSec:0,activeConnections,threads:47-i,handles:382-i,basePriority:8,rowState:'normal',
      cpuHist:timeline.slice(-15).map(t=>t.cpuTimePct*cpuPct/46.4)};
  });
  const workspace = {railCollapsed:false,activeView:'overview'};
  return {ready:{settings:{theme,palette:'telemetry',themeFollowMode:'manual',workspace},workspace,
    effectiveTheme:theme,browserHardwareAccel:false,appVersion:'2.6.0',isElevated:true,perProcessNetStatus:'active'},sample:{
    timestampMs:timeline.at(-1).timestampMs,timeLabel:'14:03:30',totalProcessCount:156,processes,
    tail:{processCount:141,filteredMatchedCount:156,cpuPct:.19,privateWsMb:2540,netDownBytesSec:52000,netUpBytesSec:8000},
    healthLevel:'healthy',healthReason:'CPU 46% · 物理内存 59%',responsivenessPct:99.4,timeline,
    spikes:[{kind:'CPU',timestampMs:timeline[46].timestampMs,timeLabel:timeline[46].timeLabel,summary:'整机 CPU 93%',culpritPid:0,culpritName:'整机系统',value:93}],
    cpu:{brand:'Studio CPU',timePct:46.4,utilityPct:52,equivCores:9.28,userPct:41.4,kernelPurePct:4.6,dpcPct:.3,isrPct:.1,
      currentFreqGhz:4.08,baseClockGhz:3.2,logicalCores:20,physicalCores:20,isHeterogeneous:true,pCoreCount:8,eCoreCount:12,cores},
    memory:{physicalUsedPct:59.375,physicalUsedGb:19,physicalTotalGb:32,physicalAvailableGb:13,commitPct:50,commitChargeGb:24,
      commitLimitGb:48,compressedGb:.3,workingActiveGb:18.2,modifiedGb:.5,standbyGb:9,freeGb:4,kernelPagedGb:.6,kernelNonPagedGb:.4,
      systemCacheGb:2,hasDetailedStandbySplit:true,pagefileLimitGb:16,commitPeakGb:27,inversionCount:1,topInversionRatio:3.95,topInversionName:'FrameEncoder.exe'},
    disk:{totalReadMbSec:68.4,totalWriteMbSec:24.2,totalIops:728,maxLatencyMs:1.8,totalQueueDepth:.72,drives:[]},
    network:{physicalDownMbps:10.4,physicalUpMbps:2.4,loopbackDownMbps:.4,loopbackUpMbps:.4,activeTcpCount:42,activeUdpCount:6,
      wanConnCount:30,lanConnCount:10,loopbackConnCount:8,adapters:[],connections:[],isElevated:true,perProcessNetStatus:'active'},
    self:{selfCpuPct:1.22,hostPrivateWsMb:72,webViewPrivateWsMb:161,webViewProcessCount:6,sampleDurationMs:1.42,sampleP95Ms:2.14,handleCount:434,gdiObjects:65}
  }};
}

// Same synthetic instance as the process list; rates sum to the latest row.
// Documentation-range addresses only, including a bracketed IPv6 example.
function focusedBrowser(sample) {
  const proc = sample.processes.find(p => p.pid === 7164);
  const owner = {pid:proc.pid, createTime:proc.createTime};
  const history = sample.timeline.map((tick,i) => ({
    t:tick.timestampMs, breakBefore:i===0,
    downBytesSec:Math.round(tick.netDownMbps * 125000 * (.53 + .18*Math.cos(.26*i))),
    upBytesSec:Math.round(tick.netUpMbps * 125000 * (.32 + .12*Math.sin(.5*i)))
  }));
  Object.assign(history.at(-1), {downBytesSec:proc.netDownBytesSec, upBytesSec:proc.netUpBytesSec});
  const weights = [40,17,11,8,5,4,4,3,2,2,1,1,1,1];
  const connections = weights.map((share,i) => {
    const v6 = i===2 || i===8;
    return {...owner, processName:proc.name, protocol:v6?'TCP6':'TCP', state:'ESTAB', domain:'WAN',
      localAddress:v6?'2001:db8:10:1::12':'192.168.1.20', localPort:48000 + proc.pid + i,
      remoteAddress:v6?'2001:db8:21::'+(i+8):'198.51.100.'+(24+i), remotePort:443,
      downBytesSec:proc.netDownBytesSec * share/100, upBytesSec:proc.netUpBytesSec * share/100};
  });
  return {...owner, etwAvailable:true, rateTimestampMs:sample.timestampMs, history,
    downBytesSec:proc.netDownBytesSec, upBytesSec:proc.netUpBytesSec,
    loopbackBytesSec:proc.netLoopbackBytesSec, connectionsPending:false, connectionCount:connections.length, connections};
}

async function capture(browser, theme, out) {
  const page = await browser.newPage({viewport:{width:1440,height:900},deviceScaleFactor:1.25});
  const errors = [];
  page.setDefaultTimeout(5000);
  page.on('pageerror', e => errors.push(String(e)));
  await page.route(/^https?:/,route=>route.abort());
  const demo = studio(theme === 'gold' ? 'dark' : theme);
  if (theme === 'gold') demo.ready.settings.palette = 'gold';
  const save = async (name, locator = page) => {
    await page.waitForTimeout(420);
    const png = await locator.screenshot();
    fs.writeFileSync(path.join(out,name+'-22.png'), png, {flag:'wx'});
  };
  try {
    await loadUI(page,false,true,false,demo);
    await page.evaluate(() => document.fonts.ready);
    await page.mouse.move(1,1);
    await page.waitForTimeout(800);
    assert.equal(await page.locator('#procTableBody tr[data-key]').count(), demo.sample.processes.length);
    await save('overview-'+theme);
    if (theme === 'dark') {
      await page.evaluate(() => {
        fixture['history.leaders'] = {data:sample.timeline.map(t => ({
          timestampMs:t.timestampMs, cpu:{name:'RenderStudio.exe',pid:4820,value:t.cpuTimePct*.62},
          mem:{name:'RenderStudio.exe',pid:4820,value:t.physicalUsedPct*90},commit:{name:'RenderStudio.exe',pid:4820,value:t.commitPct*138},
          disk:{name:'FrameEncoder.exe',pid:6532,value:t.diskTotalMbSec*.57},net:{name:'AtlasBrowser.exe',pid:7164,value:t.netPhysicalMbps*83000}
        }))};
        const instances = sample.processes.filter(p=>p.name==='AtlasBrowser.exe');
        const sum = key=>instances.reduce((v,p)=>v+p[key],0);
        fixture['process.search'] = {data:[{name:'AtlasBrowser.exe',count:instances.length,cpuPct:sum('cpuPct'),privateWsMb:sum('privateWsMb')}]};
      });
      await page.locator('#btnReview').click();
      await page.keyboard.press('Home');
      await page.locator('#reviewPin').click();
      await page.locator('.review-track button').first().click();
      await page.mouse.move(1,1);
      await page.waitForFunction(()=>reviewClock.textContent==='14:03:17' && reviewRows.textContent.includes('RenderStudio'));
      await save('load-review',page.locator('#reviewDialog'));
      await page.keyboard.press('Escape');
      await page.keyboard.press('Control+k');
      await page.locator('#cmdInput').fill('Atlas');
      await page.locator('#cmdList [data-process=group]').waitFor();
      await page.evaluate(()=>{ fixture['process.search']={data:sample.processes.filter(p=>p.name==='AtlasBrowser.exe')}; });
      await page.keyboard.press('Enter');
      await page.locator('#cmdList [data-process=instance]').first().waitFor();
      await save('process-group',page.locator('#cmdInput').locator('xpath=ancestor::*[@role="dialog" or self::dialog][1]'));
      await page.keyboard.press('Escape');
      await page.evaluate(focus => { Object.assign(sample.network,{focusEpoch:1,focus}); pushFrame(sample); },focusedBrowser(demo.sample));
      await page.click('#procTableBody tr[data-key^="7164:"]');
      await page.click('#dtabNet');
      await page.waitForFunction(()=>dNetConnBody.querySelectorAll('.conn-summary').length === 14 &&
        dNetSparkDown.getAttribute('d').includes('L'));
      await page.mouse.move(1,1);
      await save('focus-traffic',page.locator('#inspectorDrawer'));
    }
    assert.deepEqual(errors,[]);
  } finally { await page.close(); }
}

module.exports = { studio, focusedBrowser };
if (require.main === module) (async()=>{
  assert.ok(process.argv[2], 'Pass a preview output directory');
  const out = path.resolve(process.argv[2]);
  fs.mkdirSync(out,{recursive:true});
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  try { for (const theme of ['dark','light','gold']) await capture(browser,theme,out); }
  finally { await browser.close(); }
})().catch(e=>{console.error(e);process.exitCode=1;});
