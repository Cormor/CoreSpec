// Real Chromium layout, native CSS transitions and WAAPI; only the host is synthetic.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

async function open(browser, width, height, preview) {
  const page = await browser.newPage({viewport:{width,height}, deviceScaleFactor:1.25});
  page.setDefaultTimeout(4000);
  page.on('pageerror', e => errors.push(e.stack));
  await loadUI(page,true,true,false,preview);
  await page.evaluate(() => {
    const sleeve = navRail.parentElement;
    const icons = [btnToggleRail.querySelector('svg'),...navRail.querySelectorAll('.nav-icon')];
    const center = node => {
      const r = node.getBoundingClientRect();
      const x = r.left + r.width / 2, y = r.top + r.height / 2;
      return { x, y, hit:node.closest('button').contains(document.elementFromPoint(x,y)) };
    };
    window.railSample = () => ({
      edge:sleeve.getBoundingClientRect().width, rail:navRail.offsetWidth,
      main:mainArea.offsetWidth, table:procTableScroll.clientWidth,
      footer:railFooter.offsetHeight, overflow:navRail.scrollHeight - navRail.clientHeight,
      expanded:btnToggleRail.getAttribute('aria-expanded') === 'true',
      icons:icons.map(center), movement:sleeve.getAnimations().some(a => a.transitionProperty === 'width'),
      // The opaque tail on the way out still covers content. It must not pass
      // clicks to an unrelated control that already occupies the final column.
      shielded:sleeve.offsetWidth <= navRail.offsetWidth + 4 || sleeve.contains(document.elementFromPoint(
        (sleeve.getBoundingClientRect().right + navRail.getBoundingClientRect().right) / 2,innerHeight / 2))
    });
    window.recordRail = reverse => {
      const first = railSample();
      const log = [first];
      // Reverse in the browser on a painted intermediate frame. A round trip to
      // the runner can otherwise miss the entire short transition under load.
      window.railTrace = new Promise(resolve => {
        let reversed = false, started = false;
        function frame() {
          const point = railSample();
          log.push(point);
          started ||= point.expanded !== first.expanded;
          if (reverse && !reversed && point.movement && Math.abs(point.edge-first.edge) > 2 &&
              Math.abs(point.edge-point.rail) > 2) {
            reversed = true;
            pushFrame(sample);
            btnToggleRail.click();
          }
          if (started && !point.movement) resolve(log);
          else if (log.length > 100) resolve(log);
          else requestAnimationFrame(frame);
        }
        requestAnimationFrame(frame);
      });
    };
    // Observe actual animation objects, not a counter of calls to the renderer.
    const seen = new WeakSet();
    window.feedback = [];
    window.badge = () => {
      const anims = streamStatusPill.getAnimations().filter(a =>
        a.effect.getKeyframes().some(k => k.transform && k.transform !== 'none'));
      for (const a of anims) {
        if (seen.has(a)) continue;
        seen.add(a);
        const from = new DOMMatrix(a.effect.getKeyframes()[0].transform);
        feedback.push({mode:appShell.dataset.streamMode, x:from.m41, y:from.m42, duration:a.effect.getTiming().duration});
      }
      return {mode:appShell.dataset.streamMode, text:streamStatusPill.textContent,
        running:anims.length, count:feedback.length, hit:center(streamStatusPill).hit};
    };
    new MutationObserver(badge).observe(streamStatusPill,{childList:true,attributes:true});
    window.external = settings => pushMessage({type:'settings.externalChanged',settings,changedFields:Object.keys(settings)});
  });
  return page;
}

async function exerciseRail(page, overlay) {
  const key = k => page.keyboard.press(k);
  const toggle = page.locator('#btnToggleRail');
  const from = await page.evaluate(() => railSample());
  assert.ok(!from.movement && from.icons.length === 8);
  const play = async (action, reverse = false, reduced = false) => {
    await page.evaluate(r => { recordRail(r); },reverse);
    await action();
    const trace = await page.evaluate(() => railTrace);
    const start = trace[0], end = trace.at(-1);
    assert.equal(end.expanded,reverse ? start.expanded : !start.expanded);
    assert.equal(end.movement,false);
    assert.ok(Math.abs(end.edge - end.rail) <= 1);
    assert.equal(await toggle.getAttribute('aria-label'),end.expanded ? '收起导航栏' : '展开导航栏');
    assert.equal(await page.evaluate(() => document.activeElement.id),'btnToggleRail');
    assert.equal(trace.some(p => p.movement),!reduced,'CSS width transition');
    const low = Math.min(...trace.map(p => p.rail)), high = Math.max(...trace.map(p => p.rail));
    assert.ok(high > low,'rail did not toggle');
    assert.equal(trace.some(p => p.edge > low + 1 && p.edge < high - 1),!reduced,'intermediate reveal');
    const endpoints = [start,trace.find(p => p.expanded !== start.expanded)];
    assert.equal(endpoints[0].main === endpoints[1].main,overlay,'overlay must not resize workspace');
    for (const p of trace) {
      const endpoint = endpoints.find(e => e.expanded === p.expanded);
      assert.ok(p.shielded,'closing rail passed a click into the workspace');
      assert.ok(p.edge >= low - 1 && p.edge <= high + 1);
      assert.ok(p.overflow <= 1 && p.footer <= Math.max(...endpoints.map(e => e.footer)) + 2,'transient footer wrap');
      assert.equal(p.rail,endpoint.rail,'text column was squeezed');
      assert.equal(p.main,endpoint.main,'main chart relayout during reveal');
      assert.ok(Math.abs(p.table-endpoint.table) <= 1,'table resize during reveal');
      p.icons.forEach((icon,i) => {
        assert.ok(icon.hit,'navigation anchor is obscured: ' + i);
        assert.ok(Math.abs(icon.x-start.icons[i].x) < 2,'horizontal icon jump: ' + i);
        assert.ok(Math.abs(icon.y-start.icons[i].y) < 2,'vertical icon jump: ' + i);
      });
    }
  };
  await toggle.focus();
  await play(() => key('Enter'));
  await play(() => key('Space'));
  await play(() => toggle.click(),true);
  if (from.expanded) await play(() => key('Enter'));
  const names = await page.locator('#navRail .nav-item').evaluateAll(items =>
    items.map(b => b.getAttribute('aria-label') === b.dataset.navLabel && !!b.dataset.navLabel));
  assert.ok(names.every(Boolean));
  if (overlay) {
    await page.locator('[data-view=hardware]').hover();
    await page.waitForFunction(() => portalTooltip.offsetWidth > 0 && portalTooltip.textContent.includes('硬件性能'));
    await page.mouse.move(400,180);
    await play(() => key('Enter'));
    await key('Tab');
    assert.ok(await page.locator('[data-view=overview]:focus').count());
    await play(() => key('Escape'));
    await play(() => key('Enter'));
    await page.locator('[data-view=about]').click();
    assert.equal(await toggle.getAttribute('aria-expanded'),'false');
    assert.ok(await page.locator('#view-about.active').count());
    await page.locator('[data-view=overview]').click();
    assert.ok(await page.evaluate(() => !sent.some(m => m.cmd === 'workspace.save' && 'railCollapsed' in m.payload)));
  }
  await page.emulateMedia({reducedMotion:'reduce'});
  await play(() => toggle.click(),false,true);
  await page.emulateMedia({reducedMotion:'no-preference',forcedColors:'active'});
  await play(() => key('Enter'),false,true);
  await page.emulateMedia({forcedColors:'none'});
}

async function exerciseStream(page) {
  const key = k => page.keyboard.press(k);
  const state = async (mode, count) => {
    const current = await page.evaluate(() => badge());
    assert.equal(current.mode,mode);
    assert.ok(current.hit && current.running <= 1,JSON.stringify(current));
    assert.match(current.text,{live:/实时/,paused:/已暂停/,replay:/已定格|回放/}[mode]);
    assert.equal(current.count,count,JSON.stringify(current));
    return current.text;
  };
  await state('live',0);
  await page.locator('#btnFreeze').click();
  await state('paused',1);
  await page.evaluate(() => pushMessage({type:'telemetry.paused',isPaused:true}));
  await state('paused',1);
  await key('[');
  const previous = await state('replay',2);
  await key('[');
  assert.notEqual(await state('replay',2),previous,'replay pointer did not move');
  await key('Escape');
  await state('paused',3);
  await page.locator('#btnFreeze').click();
  await state('live',4);
  await page.evaluate(() => {
    pushFrame(sample);
    external({sampleIntervalMs:2000});
  });
  assert.match(await state('live',4),/2s/);
  const events = await page.evaluate(() => feedback);
  assert.deepEqual(events.map(e => e.mode),['paused','replay','paused','live']);
  assert.ok(events[0].y < 0 && events[1].x > 0 && events[3].y > 0);
  assert.ok(events.every(e => e.duration >= 100 && e.duration <= 300));
  // Switching accessibility preferences while feedback is in flight should
  // settle the current effect, not just suppress the next one.
  const interrupted = await page.evaluate(() => {
    btnFreeze.click();
    btnToggleRail.click();
    const before = [badge().running,railSample().movement];
    external({reducedMotion:true});
    const after = railSample();
    return [...before,badge().running,after.movement,Math.abs(after.edge-after.rail) <= 1];
  });
  assert.deepEqual(interrupted,[1,true,0,false,true]);
  await page.locator('#btnFreeze').click();
  await state('live',5);
  await page.emulateMedia({reducedMotion:'reduce'});
  await page.evaluate(() => external({reducedMotion:false}));
  await key('[');
  await state('replay',5);
  await page.emulateMedia({reducedMotion:'no-preference',forcedColors:'active'});
  await key('Escape');
  await state('live',5);
  await page.emulateMedia({forcedColors:'none'});
}

const errors = [];
(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,
    args:['--disable-gpu'],ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    for (const [width,height] of [[1440,900],[960,640],[744,520],[647,453]]) {
      const page = await open(browser,width,height);
      try {
        await exerciseRail(page,width < 960);
        if (width === 744) await exerciseStream(page);
      } catch (error) {
        console.error('Shell motion at ' + width + '×' + height);
        throw error;
      }
      await page.close();
    }
    const restored = await open(browser,1440,900,{sample:{},ready:{workspace:{railCollapsed:true}}});
    assert.equal(await restored.getAttribute('#btnToggleRail','aria-expanded'),'false');
    assert.ok(!await restored.evaluate(() => railSample().movement));
    await restored.locator('#btnToggleRail').click();
    await restored.waitForFunction(() => !railSample().movement);
    await restored.evaluate(() => {
      window.addEventListener('resize', () => requestAnimationFrame(() => {
        window.resized = {width:innerWidth,...railSample()};
      }));
    });
    for (const width of [744,960,1440]) {
      await restored.setViewportSize({width,height:640});
      await restored.waitForFunction(w => window.resized?.width === w,width);
      const point = await restored.evaluate(() => window.resized);
      assert.equal(point.expanded,width >= 960);
      assert.ok(!point.movement && Math.abs(point.rail-point.edge) <= 1,'resize must not animate at ' + width);
    }
    assert.deepEqual(errors,[]);
    console.log('Shell motion: rail layout, reverse, focus, overlay and stream feedback passed');
  } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode = 1;});
