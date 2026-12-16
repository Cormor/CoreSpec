// A logical close is not a visual close. Observe actual, unsuppressed scrollbars and
// the in-flight surface, not just dialog.open, endpoint screenshots or CSS values.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

function instrument() {
  const next = () => new Promise(resolve => requestAnimationFrame(resolve));
  const ghost = () => document.querySelector('.lx-dialog-exit');
  const presentation = el => Number(getComputedStyle(el).opacity);
  const box = el => {
    const rect = el.getBoundingClientRect(), scale = Number(el.style.scale) || 1;
    const list = el.querySelector('.cmd-list');
    return [rect.width/scale, rect.height/scale, rect.x + rect.width/2, rect.y + rect.height/2,
      el.offsetWidth-el.clientWidth, el.offsetHeight-el.clientHeight,
      el.scrollWidth-el.clientWidth, el.scrollHeight-el.clientHeight, el.scrollTop,
      list?.scrollTop || 0, list?.scrollHeight || 0];
  };
  window.closeVisual = async (id, external = false) => {
    const panel = document.getElementById(id);
    if (id === 'cmdModal') panel.querySelector('.cmd-list').scrollTop = 170;
    await next();
    const before = box(panel);
    if (external) {
      // Arm before Playwright sends a real Escape or a backdrop pointer sequence.
      await new Promise((resolve,reject) => {
        const watch = new MutationObserver(() => {
          if (panel.open) return;
          clearTimeout(limit);
          watch.disconnect();
          resolve();
        });
        const limit = setTimeout(() => {watch.disconnect(); reject(Error(id + ' did not close'));}, 3000);
        watch.observe(panel,{attributes:true,attributeFilter:['open']});
        window.exitWatchArmed = true;
      });
    } else panel.querySelector('[data-dialog-close]').click();
    const closed = !panel.open, focus = document.activeElement.id;
    const frames = [];
    const limit = performance.now() + 2000;
    while (ghost() && performance.now() < limit) {
      const current = ghost();
      const copy = current.querySelector('.lx-dialog');
      const actual = box(copy), target = document.elementFromPoint(actual[2],actual[3]);
      frames.push({opacity:presentation(copy), geometry:actual,
        transparent:current.inert && !!target && !current.contains(target),
        drift: Math.max(...actual.map((v,i)=>Math.abs(v-before[i])))});
      await next();
    }
    return {id,closed,focus,before,leftover:!!ghost(),count:frames.length,
      midpoint:frames.some(f=>f.opacity > .05 && f.opacity < .95),
      bad:frames.find(f=>!f.transparent || f.drift >= .06)};
  };
}

async function exerciseDialogs(browser, width, height, scale, reduced) {
  const page = await browser.newPage({viewport:{width,height}, deviceScaleFactor:scale,
    reducedMotion:reduced ? 'reduce' : 'no-preference'});
  const errors = [];
  page.setDefaultTimeout(4500);
  page.on('pageerror',e=>errors.push(e.stack));
  await loadUI(page,true,true,false);
  await page.evaluate(instrument);
  await page.evaluate(() => document.fonts.ready);
  const key = k=>page.keyboard.press(k), click = selector=>page.locator(selector).click();
  const dialog = async (id, open, focus, dismiss) => {
    await open();
    await page.waitForFunction(id=>{
      const el=document.getElementById(id);
      return el.open && !el.style.scale && !el.style.opacity;
    },id);
    if (dismiss) {
      await page.evaluate(id=>{
        window.exitWatchArmed = false;
        window.exitObservation = window.closeVisual(id,true);
      },id);
      await page.waitForFunction(()=>window.exitWatchArmed);
      await dismiss();
    }
    const result = await page.evaluate(([id,external])=>external ? window.exitObservation : window.closeVisual(id),[id,!!dismiss]);
    assert.ok(result.closed && !result.leftover && !result.bad, JSON.stringify(result));
    assert.equal(result.midpoint,!reduced,JSON.stringify(result));
    if (reduced) assert.equal(result.count,0);
    if (focus) assert.equal(result.focus,focus,id);
    return result.count;
  };
  const counts = [
    await dialog('reviewDialog',()=>click('#btnReview'),'btnReview'),
    await dialog('cmdModal',()=>key('Control+k')),
    await dialog('shortcutDialog',()=>key('Shift+?'))
  ];
  const gestures = [()=>key('Escape'),()=>page.mouse.click(3,3)];
  for (const dismiss of gestures) {
    counts.push(await dialog('reviewDialog',()=>click('#btnReview'),'btnReview',dismiss));
  }
  // Reopen during departure. The first surface must be discarded before the new
  // panel becomes interactive; Escape must not go to a dormant visual copy.
  await click('#btnReview');
  await page.waitForFunction(()=>reviewDialog.open && !reviewDialog.style.scale);
  await key('Escape');
  await page.evaluate(()=>btnReview.click());
  await page.waitForFunction(()=>reviewDialog.open && !document.querySelector('.lx-dialog-exit'));
  await key('Escape');
  await page.waitForFunction(()=>!reviewDialog.open && !document.querySelector('.lx-dialog-exit'));
  await click('.nav-item[data-view=settings]');
  await page.locator('#inputSampleIntervalSec').fill('0.345');
  for (const [n,dismiss] of [null,...gestures].entries()) {
    const id = 'motion-'+n;
    counts.push(await dialog('draftDialog',()=>page.evaluate(id=>{
      fixture['ui.closeDecision']={data:{}};
      pushMessage({type:'window.closeCheck',id,reason:'timed',seconds:20});
    },id),'inputSampleIntervalSec',dismiss));
    assert.equal(await page.locator('#inputSampleIntervalSec').inputValue(),'0.345');
    assert.deepEqual(await page.evaluate(id=>sent.filter(m=>m.cmd==='ui.closeDecision' && m.payload.id===id)
      .map(m=>m.payload.choice),id),['prompt','cancel']);
  }
  assert.deepEqual(errors,[]);
  console.log(width, height, scale, 'reduced',reduced,'exit frames', counts);
  await page.close();
}

async function exerciseLayers(browser,reduced) {
  const page=await browser.newPage({viewport:{width:1253,height:783}, reducedMotion:reduced?'reduce':'no-preference'});
  const errors=[];
  page.on('pageerror', e=>errors.push(e.stack));
  page.setDefaultTimeout(4000);
  await loadUI(page,true,true,false);
  const key=k=>page.keyboard.press(k), click=s=>page.locator(s).click();
  const check = await page.evaluate(async reduced => {
    const next = ()=>new Promise(resolve=>requestAnimationFrame(resolve));
    const visible = el=>getComputedStyle(el).visibility==='visible' && Number(getComputedStyle(el).opacity);
    const measurements = {};
    for (const [id,selector] of [['btnTopViewMenu','.portal-menu'],['btnColumnConfig','.portal-popover']]) {
      const button=document.getElementById(id);
      button.focus();
      button.click();
      const menu=document.querySelector(selector);
      const samples=[];
      for(let i=0;i<60;i++) {
        samples.push(visible(menu));
        if(i>0 && !menu.getAnimations().length)break;
        await next();
      }
      menu.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}));
      if(document.querySelector(selector))button.click();
      const semantic = !document.querySelector(selector) && button.getAttribute('aria-expanded')!=='true';
      const hidden = !menu.isConnected || (menu.inert && !menu.querySelector('[id]'));
      const frames = [];
      for(let i=0;menu.isConnected && i<60;i++) {
        const r=menu.getBoundingClientRect();
        const target=document.elementFromPoint(r.x+r.width/2,r.y+r.height/2);
        frames.push({alpha:visible(menu),hit:menu.contains(target)});
        await next();
      }
      const mid=value=>value>0 && value<1;
      measurements[id]={semantic,hidden,arrives:samples.some(mid),leaves:frames.some(f=>mid(f.alpha)),
        catches:frames.some(f=>f.hit),removed:!menu.isConnected};
    }
    return measurements;
  },reduced);
  for (const m of Object.values(check)) assert.deepEqual(m,{
    semantic:true, hidden:true, arrives:!reduced, leaves:!reduced, catches:false, removed:true
  },JSON.stringify(check));
  await click('#procTableBody tr:first-child');
  await page.waitForFunction(()=>inspectorDrawer.classList.contains('open') && !inspectorDrawer.getAnimations().length);
  await click('#dtabFiles');
  const drawer = await page.evaluate(async () => {
    const frame=()=>new Promise(done=>requestAnimationFrame(done));
    const drawer=inspectorDrawer, trigger=document.querySelector('#procTableBody tr');
    const left = drawer.getBoundingClientRect().left;
    const release=()=>btnCloseDrawer.click();
    release();
    const closed=drawer.inert && !mainArea.inert && !navRail.inert && !drawer.classList.contains('open');
    const states=[];
    for(let i=0;i<60 && getComputedStyle(drawer).visibility==='visible';i++) {
      const r=drawer.getBoundingClientRect();
      const hit=document.elementFromPoint(r.x+r.width/2,r.y+r.height/2);
      states.push({alpha:Number(getComputedStyle(drawer).opacity),x:r.x-left,blocked:drawer.contains(hit)});
      await frame();
    }
    const hidden=getComputedStyle(drawer).visibility==='hidden';
    trigger.click(); await frame(); await frame();
    release(); await frame(); trigger.click();
    for(let i=0;i<64 && drawer.getAnimations().length;i++)await frame();
    return {closed,hidden,blocked:states.some(s=>s.blocked), leaving:states.some(s=>s.alpha>0&&s.alpha<1&&s.x>.01),
      reopened:!drawer.inert && mainArea.inert && drawer.classList.contains('open') && drawer.getBoundingClientRect().left===left};
  });
  assert.deepEqual(drawer,{closed:true,hidden:true,blocked:false,leaving:!reduced,reopened:true});
  await key('Escape');
  await page.waitForFunction(()=>!inspectorDrawer.classList.contains('open'));
  await click('.nav-item[data-view=about]');
  await click('#aboutTechToggle');
  await click('#aboutCopyStats');
  const toast = page.locator('#toastStack .lx-toast:not([inert])');
  await toast.waitFor();
  assert.equal(await page.locator('#toastStack [role=status]').count(),1);
  await toast.getByRole('button').click();
  await page.waitForFunction(()=>!document.querySelector('.lx-toast'));
  await page.waitForFunction(()=>!document.querySelector('.lx-dialog-exit,.portal-retiring'));
  // mainArea.scrollTop is reset on view change, but 'scroll' is deferred.
  // It must not dismiss a topbar menu already opened in the new view.
  const handoff = await page.evaluate(async () => {
    const before = mainArea.scrollTop;
    document.querySelector('.nav-item[data-view=overview]').click();
    btnTopViewMenu.focus({preventScroll:true});
    btnTopViewMenu.click();
    await new Promise(requestAnimationFrame);
    await new Promise(requestAnimationFrame);
    return {scrolled:before>0,reset:mainArea.scrollTop===0,open:!!document.querySelector('.portal-menu')};
  });
  assert.deepEqual(handoff,{scrolled:true,reset:true,open:true});
  await key('Escape');
  assert.ok(await page.evaluate(()=>document.activeElement===btnTopViewMenu));
  assert.deepEqual(errors,[]);
  await page.close();
}

async function exercisePresetMotion(browser, reduced) {
  const page = await browser.newPage({viewport:{width:1000,height:644}, deviceScaleFactor:1.25,
    reducedMotion:reduced?'reduce':'no-preference'});
  await loadUI(page,true,true,false);
  await page.mouse.move(1, 1);
  const scope = page.locator('#canvasDiskScope');
  const rect = await scope.boundingBox();
  await scope.hover();
  const motion = await scope.evaluate(el => getComputedStyle(el.parentElement).transitionDuration);
  assert.equal(parseFloat(motion)>0, !reduced);
  assert.deepEqual(await scope.boundingBox(),rect);
  await page.click('[data-view="settings"]');
  const presets = page.locator('#sampleIntervalPills');
  await presets.scrollIntoViewIfNeeded();
  await page.waitForTimeout(300);
  const changes = await presets.evaluate(async group => {
    const all = [...group.querySelectorAll('button')];
    const rects = () => all.map(el => [el.offsetLeft,el.offsetTop,el.offsetWidth,el.offsetHeight]);
    const before = rects();
    const target = all.find(b => b.dataset.intervalMs === '250');
    const seen = new Set();
    const animated = e => { if (e.target === target) seen.add(e.propertyName); };
    group.addEventListener('transitionrun', animated);
    target.click();
    await new Promise(r=>setTimeout(r,350));
    group.removeEventListener('transitionrun', animated);
    return {selected:target.getAttribute('aria-pressed'), stable:JSON.stringify(rects())===JSON.stringify(before),
      animated:seen.has('background-color'), settled:group.getAnimations({subtree:true}).length===0};
  });
  assert.deepEqual(changes,{selected:'true',stable:true,animated:!reduced,settled:true});
  await page.close();
}

// C25 owns the selection spring. Any subsequent render of the same state must
// not send it a second programmatic selection and snap the indicator to its end.
async function exerciseTabSelection(browser, reduced) {
  const page = await browser.newPage({viewport:{width:1100,height:692}, deviceScaleFactor:1.25,
    reducedMotion:reduced?'reduce':'no-preference'});
  await loadUI(page,true,true,false);
  for (const [key,id] of [['2','hw-tab-disk'],['4','startup-tab-services'],['7','gov-tab-rules'],['1','dtab-files']]) {
    await page.keyboard.press(key);
    if (key === '1') await page.click('#procTableBody tr:first-child');
    const target = page.locator('[data-tab="' + id + '"]');
    await target.waitFor();
    await page.waitForTimeout(320);
    const result = await target.evaluate(async el => {
      const mark = el.closest('[role="tablist"]').querySelector('.lx-moving-indicator');
      const left = () => mark.getBoundingClientRect().left;
      const from = left();
      el.click();
      const to = el.getBoundingClientRect().left, raw = [left()];
      const active = el.getAttribute('aria-selected') === 'true';
      const start = performance.now();
      while (performance.now() - start < 650) {
        await new Promise(requestAnimationFrame);
        raw.push(left());
      }
      const near = (a,b) => Math.abs(a - b) <= 1;
      const inFlight = raw.some(x => x > Math.min(from,to)+1 && x < Math.max(from,to)-1);
      return {active, moved:!near(from,to), inFlight, final:near(raw.at(-1),to), aligned:
        near(mark.getBoundingClientRect().width,el.getBoundingClientRect().width) &&
        getComputedStyle(el,'::after').content === 'none'};
    });
    assert.deepEqual(result,{active:true,moved:true,inFlight:!reduced,final:true,aligned:true},id);
  }
  await page.close();
}

(async()=>{
  const browser=await chromium.launch({executablePath:process.env.CHROMIUM, ignoreDefaultArgs:['--hide-scrollbars'],args:['--disable-gpu']});
  try{
    for(const args of [[1253,783,1,false],[744,520,1.5,false],[1253,783,1.25,true]])
      await exerciseDialogs(browser,...args);
    for (const reduced of [false,true]) {
      await exerciseLayers(browser,reduced);
      await exercisePresetMotion(browser,reduced);
      await exerciseTabSelection(browser,reduced);
    }
    console.log('Dialog geometry, quick reversal, menus, inspector, C07 presets, C25 indicators and notification passed');
  } finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1});
