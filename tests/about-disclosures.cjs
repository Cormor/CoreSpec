// Exercise the shipped page in a real scrollport. Only the native host is synthetic.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

const guide = 'aboutIndicatorsToggle', history = 'aboutReleaseHistoryToggle', tech = 'aboutTechToggle';
const errors = [];
const observe = page => {
  page.setDefaultTimeout(4000);
  page.on('pageerror', e => errors.push(e.stack));
};
const top = page => page.evaluate(() => mainArea.scrollTop);
const active = page => page.evaluate(() => document.activeElement.id);
const saves = page => page.evaluate(() => sent.filter(m =>
  m.cmd === 'workspace.save' && 'aboutTechExpanded' in m.payload).map(m => m.payload.aboutTechExpanded));

async function session(page, revision, count) {
  await page.evaluate(({revision,count}) => pushMessage({
    type:'update.session', revision, phase: count ? 'checked' : 'checking',
    latest: count ? { currentVersion:'2.1.1', latestVersion:'2.2.0', available:true, verified:true, canDownload:true,
      assetSize:100, assetName:'CoreSpec.exe', versionHistory:Array.from({length:count}, (_,i) =>
        ({version:'2.1.' + i, notes:'阅读说明。\n新增内容 <a> 作为文本显示。\n' + '示例'.repeat(45)})) } : null
  }), {revision,count});
}

async function verify(page, id, expanded = true) {
  const stats = await page.locator('#' + id).evaluate(button => {
    const panel = document.getElementById(button.getAttribute('aria-controls'));
    const header = button.getBoundingClientRect(), body = panel.getBoundingClientRect();
    const port = mainArea.getBoundingClientRect();
    const hit = (node,x,y) => node.contains(document.elementFromPoint(x,y));
    const active = [...document.querySelectorAll('#view-about button[aria-expanded=true]')].map(b => b.id);
    const errors = [];
    if (button !== document.activeElement || header.top < port.top - 1 || header.bottom > port.bottom + 1 ||
        !hit(button,header.left + 35,header.top + 12)) errors.push('trigger offscreen, obscured or not focused');
    if (panel.getAttribute('role') !== 'region' || panel.getAttribute('aria-labelledby') !== button.id ||
        panel.hidden !== (button.getAttribute('aria-expanded') === 'false')) errors.push('broken disclosure semantics');
    if (!panel.hidden) {
      const next = button.parentElement.nextElementSibling || button.closest('.card')?.nextElementSibling;
      if (next && next.getBoundingClientRect().top < body.bottom) errors.push('overlap with next card');
      if (body.width < 1 || body.height < 25 || body.top < header.bottom - 1 ||
          !hit(panel,body.left + 24,body.top + 20)) errors.push('opening not hittable');
      if (body.height + header.height <= port.height && body.bottom > port.bottom + 1) errors.push('fits but clipped');
      if (body.height + header.height > port.height && header.top > port.top + 22) errors.push('long panel missing start');
      if (panel.scrollWidth > panel.clientWidth + 1) errors.push('horizontal clipping');
      if (getComputedStyle(panel.firstElementChild).userSelect !== 'text') errors.push('cannot select text');
    }
    return { active, errors, header:header.top, body:body.height, end:body.bottom, scroll:mainArea.scrollTop };
  });
  assert.deepEqual(stats.active,expanded ? [id] : [],id + ' single-open policy');
  assert.deepEqual(stats.errors, [], id + ' ' + JSON.stringify(stats));
}

async function focusedContent(browser) {
  // Tab intentionally ends C03's title tracking. If the viewport then shrinks,
  // keep the copy button in view without scrolling back to the title.
  for (const width of [647,960,1280]) {
    const page = await browser.newPage({viewport:{width,height:520},reducedMotion:'reduce'});
    observe(page);
    await loadUI(page,true,true,false);
    await page.keyboard.press('6');
    await page.click('#aboutTechToggle');
    await page.keyboard.press('Tab');
    await page.waitForSelector('#aboutCopyStats:focus');
    const settle = () => page.evaluate(() => new Promise(done =>
      requestAnimationFrame(() => requestAnimationFrame(() => requestAnimationFrame(() => done())))));
    const visible = () => page.evaluate(() => {
      const box = aboutCopyStats.getBoundingClientRect();
      return aboutCopyStats === document.activeElement &&
        box.bottom <= mainArea.getBoundingClientRect().bottom + 1 &&
        aboutCopyStats.contains(document.elementFromPoint(box.left+box.width/2,box.top+box.height/2));
    });
    await settle();
    assert.ok(await visible());
    await page.setViewportSize({width,height:453});
    await settle();
    assert.ok(await visible(), width + ' focused copy button clipped after resize');
    await page.setViewportSize({width,height:520});
    await settle();
    const before = await top(page);
    await page.mouse.move(width/2,290);
    await page.mouse.wheel(0,-170);
    await page.waitForFunction(n=>mainArea.scrollTop < n-110,before);
    await settle();
    assert.equal(await visible(),false);
    const manual = await top(page);
    await page.setViewportSize({width,height:453});
    await settle();
    assert.equal(await top(page),manual, 'a reader who scrolled away is not pulled back');
    assert.equal(await active(page),'aboutCopyStats');
    await page.close();
  }
}

async function run(browser, width, height, reduced) {
  const page = await browser.newPage({viewport:{width,height},reducedMotion:reduced ? 'reduce' : 'no-preference'});
  observe(page);
  await loadUI(page,true,true,false);
  await page.evaluate(() => {
    sample.self = {cpuPct:0.2, totalPrivateWsMb:132, sampleDurationMs:1.2, sampleP95Ms:4.3,
      webViewPrivateWsMb:87, webViewProcessCount:5, handleCount:631, gdiObjects:21};
    Object.assign(sample.network,{isElevated:true, perProcessNetStatus:'active', etwEventsPerSec:123, etwEventsLost:0});
    pushFrame(sample);
  });
  const key = k => page.keyboard.press(k);
  const settle = () => page.waitForTimeout(reduced ? 80 : 930);
  const click = id => page.locator('#' + id).click();
  await key('6');
  await page.waitForSelector('#view-about.active');
  await click(history);
  await settle();
  await verify(page,history);
  assert.ok(await page.locator('#aboutLocalNotes').isVisible());
  assert.ok(await page.locator('#aboutVerifiedReleases').isHidden());
  assert.equal(await page.locator('#aboutReleaseHistoryTitle').textContent(),'本版说明');
  await key('Space');
  await settle();
  await page.evaluate(() => { mainArea.scrollTop = 0; });
  await session(page,1,12);
  assert.ok(await page.evaluate(() => mainArea.offsetWidth > mainArea.clientWidth), 'real scrollbar required');
  const start = await top(page);
  await click(guide);
  await settle();
  await verify(page,guide);
  if (width > 1200) assert.equal(await top(page),start, 'wide guide already fits');
  await key('Space');
  await settle();
  await verify(page,guide,false);
  assert.equal(await page.locator('#appShell').getAttribute('data-stream-mode'),'live');
  await key('Enter');
  await key('Space');
  await key('Enter');
  await settle();
  await verify(page,guide);
  await click(history);
  await settle();
  await verify(page,history);
  assert.equal(await page.locator('#aboutReleaseHistoryBody a').count(),0);
  await session(page,2,1);
  await settle();
  await verify(page,history);
  await session(page,3,16);
  await settle();
  await verify(page,history);

  // The reader takes over. Neither a progress snapshot nor a longer list can
  // pull the scrollport back up, even with the original button still focused.
  const before = await top(page);
  await page.mouse.move(width - 110,height - 80);
  await page.mouse.wheel(0,235);
  await page.waitForFunction(value => mainArea.scrollTop > value + 100,before);
  await page.waitForTimeout(150);
  const reading = await top(page);
  await page.evaluate(() => getSelection().selectAllChildren(aboutReleaseHistoryBody.querySelector('pre')));
  await session(page,4,16);
  assert.match(await page.evaluate(() => getSelection().toString()),/阅读说明/);
  await session(page,5,18);
  await settle();
  assert.equal(await top(page),reading);
  await key('Enter');
  await settle();
  await verify(page,history,false);
  // A status line above the title also shrinks. Do not rely on Chromium
  // choosing this button as its native scroll anchor to keep it visible.
  if (reduced) await page.evaluate(() => { mainArea.style.overflowAnchor = 'none'; });
  await key('Space');
  await session(page,6,0);
  await settle();
  await verify(page,history);
  assert.ok(await page.locator('#aboutLocalNotes').isVisible());
  assert.ok(await page.locator('#aboutVerifiedReleases').isHidden());
  assert.equal(await page.locator('#aboutReleaseHistoryBody').textContent(),'');
  await session(page,7,12);
  await settle();
  await verify(page,history);
  if (reduced) await page.evaluate(() => { mainArea.style.overflowAnchor = ''; });
  assert.ok(await page.locator('#aboutVerifiedReleases').isVisible());

  if (!reduced) {
    // A shortcut can take focus before the spring settles. The background
    // panel may finish expanding but must not scroll behind the command dialog.
    await click(tech);
    await page.waitForTimeout(48);
    await key('Control+k');
    await page.waitForSelector('#cmdInput:focus');
    const behind = await top(page);
    await settle();
    assert.equal(await top(page),behind,'stale reveal behind Ctrl+K');
    await key('Escape');
    assert.equal(await active(page),tech);
    await key('Space');
    await settle();
    await verify(page,tech,false);
  }
  await click(tech);
  await settle();
  await verify(page,tech);
  if (width > 1200) {
    await page.setViewportSize({width:647,height});
    await settle();
    await verify(page,tech);
  }
  await click('aboutCopyStats');
  const copied = await page.evaluate(() => window.copied);
  assert.equal(copied.split('\n').length,5);
  assert.match(copied,/核鉴 v/);
  assert.match(copied,/1\.2 ms \(P95 4\.3 ms\)/);
  assert.match(copied,/123 事件\/秒 · 丢失 0/);
  assert.match(copied,/87 MiB .*句柄 631/);
  assert.match(copied,/权限与运行模式/);
  assert.doesNotMatch(copied,/Example\.exe|Adapter |[A-Z]:\\/);
  await click(history);
  await settle();
  await verify(page,history);
  assert.deepEqual(await saves(page),reduced ? [true,false] : [true,false,true,false]);
  await key('Space');
  await key('Enter');
  await key('5');
  await settle();
  assert.equal(await top(page),0, 'old reveal bled into settings');
  assert.ok(await page.locator('.nav-item[data-view=settings]:focus').count());
  await key('6');
  await settle();
  assert.equal(await top(page),0, 'old page offset returned');
  await page.evaluate(() => {
    for (const n of sample.network.adapters.slice(8)) Object.assign(n,{isVirtual:true,downMbps:0,upMbps:0});
    sample.network.connections = Array.from({length:32}, (_,i) => ({
      pid:567, createTime:'123', processName:'Example.exe', protocol:'TCP', state:'ESTABLISHED',
      domain:'LOOPBACK', localAddress:'127.0.0.1', localPort:6000 + i, remoteAddress:'127.0.0.1', remotePort:9001
    }));
  });
  await key('3');
  await click('btnToggleNetAdapters');
  assert.equal(await page.evaluate(() => netAdaptersGrid.children[8].getAnimations().some(
    a => a.animationName === 'adapter-arrive')), !reduced);
  await page.waitForTimeout(290);
  assert.ok(await page.evaluate(() => {
    const grid = netAdaptersGrid.getBoundingClientRect(), card = netAdaptersGrid.children[8];
    const row = card.getBoundingClientRect(), name = card.querySelector('strong').getBoundingClientRect();
    return row.top >= grid.top - 1 && name.bottom <= grid.bottom && grid.bottom <= innerHeight &&
      card.contains(document.elementFromPoint(name.left + 1, name.top + 5)) &&
      document.activeElement === btnToggleNetAdapters && !card.classList.contains('adapter-arrival');
  }), 'first new adapter is not in the scrollport');
  await page.evaluate(() => netAdaptersGrid.scrollTop = netAdaptersGrid.scrollHeight);
  const last = await page.evaluate(() => netAdaptersGrid.scrollTop);
  await page.evaluate(() => pushFrame(sample));
  await page.waitForTimeout(120);
  assert.equal(await page.evaluate(() => netAdaptersGrid.scrollTop),last);
  assert.equal(await page.locator('.adapter-arrival').count(),0);
  await key('Space');
  assert.equal(await page.evaluate(() => netAdaptersGrid.scrollTop),0);
  assert.ok(await page.evaluate(() => {
    const target = netConnTableBody.rows[12];
    netConnTableScroll.scrollTop = netConnTableScroll.scrollHeight;
    target.scrollIntoView({block:'nearest',inline:'nearest'});
    return target.getBoundingClientRect().top >= netConnHeadRow.firstElementChild.getBoundingClientRect().bottom;
  }), 'sticky header covers the selected connection');
  await page.close();
}

async function setupNetAdapters(page, primaryCount, hiddenCount) {
  await page.evaluate(({ primaryCount, hiddenCount }) => {
    sample.network.adapters = Array.from({ length: primaryCount + hiddenCount }, (_, i) => ({
      id: 'ad-' + i,
      name: i < primaryCount ? 'Adapter ' + i : 'Virtual Adapter ' + i,
      description: 'NIC ' + i,
      isUp: true,
      isVirtual: i >= primaryCount,
      isLoopback: false,
      downMbps: i < primaryCount ? 1.5 : 0,
      upMbps: i < primaryCount ? 0.5 : 0,
      totalDownMb: 100 + i,
      totalUpMb: 50 + i,
      linkSpeedMbps: 1000
    }));
    sample.network.connections = Array.from({ length: 32 }, (_, i) => ({
      pid: 567, createTime: '123', processName: 'Example.exe', protocol: 'TCP', state: 'ESTABLISHED',
      domain: 'LOOPBACK', localAddress: '127.0.0.1', localPort: 6000 + i, remoteAddress: '127.0.0.1', remotePort: 9001
    }));
    pushFrame(sample);
  }, { primaryCount, hiddenCount });
}

async function verifyAdapterFold(browser) {
  // A saturated list tests scrolling but cannot reveal a one-frame jump of the
  // connection table. Also exercise two rows which fit with no scroll at all.
  const page = await browser.newPage({viewport:{width:960, height:640}});
  observe(page);
  await loadUI(page, true, true, false);
  await setupNetAdapters(page, 2, 2);
  await page.keyboard.press('3');
  await page.waitForSelector('#view-network.active');
  const measure = () => page.evaluate(async () => {
    const grid = netAdaptersGrid, table = grid.parentElement.nextElementSibling;
    const frame = () => ({
      height: grid.getBoundingClientRect().height,
      top: table.getBoundingClientRect().top,
      width: grid.clientWidth,
      row: grid.firstElementChild.offsetHeight
    });
    btnToggleNetAdapters.focus();
    const frames = [frame()];
    btnToggleNetAdapters.click();
    frames.push(frame());
    const start = performance.now();
    do {
      await new Promise(requestAnimationFrame);
      frames.push(frame());
    } while (performance.now() - start < 315);
    return frames;
  });
  for (const [width,height] of [[960,640],[960,900]]) {
    await page.setViewportSize({width,height});
    for (const sign of [1,-1]) {
      const frames = await measure(), first = frames[0], last = frames.at(-1);
      assert.ok(sign * (last.height - first.height) > 60);
      assert.ok(new Set(frames.map(f => f.height)).size >= 4, 'list snapped');
      assert.ok(new Set(frames.map(f => f.top)).size >= 4, 'connection table snapped');
      assert.ok(Math.abs(first.height - frames[1].height) <= 1, 'jump on first frame');
      for (const [i,f] of frames.entries()) {
        assert.ok(i === 0 || sign * (f.height - frames[i-1].height) >= -1);
        assert.ok(Math.abs((f.top - first.top) - (f.height - first.height)) <= 1);
        assert.equal(f.row, first.row, 'retained cards must not stretch');
        if (height > 800) assert.equal(f.width, first.width, 'temporary scrollbar');
      }
    }
  }
  const turn = await page.evaluate(async () => {
    const h = () => netAdaptersGrid.getBoundingClientRect().height;
    const initial = h();
    btnToggleNetAdapters.click();
    await new Promise(resolve => setTimeout(resolve, 65));
    const middle = h();
    btnToggleNetAdapters.click();
    const reverse = h();
    await new Promise(resolve => setTimeout(resolve, 320));
    return {initial, middle, reverse, final:h(), focus:document.activeElement.id};
  });
  assert.ok(turn.middle > turn.initial + 1 && Math.abs(turn.reverse - turn.middle) < 1);
  assert.equal(turn.final, turn.initial);
  assert.equal(turn.focus, 'btnToggleNetAdapters');
  await page.emulateMedia({reducedMotion:'reduce'});
  const plain = await measure();
  assert.equal(plain[1].top, plain.at(-1).top);
  assert.ok(plain[1].height > plain[0].height + 60);
  await page.close();
}

async function verifyNetAdapterScroll(browser) {
  // 1. Narrow viewport + high DPI: smooth frame-by-frame scroll, accurate landing,
  //    parent/table isolation, telemetry stability, and all interruption paths.
  const page = await browser.newPage({
    viewport: { width: 647, height: 453 },
    deviceScaleFactor: 1.5,
    reducedMotion: 'no-preference'
  });
  observe(page);
  await loadUI(page, true, true, false);
  await setupNetAdapters(page, 12, 6);
  await page.keyboard.press('3');
  await page.waitForSelector('#view-network.active');
  await page.evaluate(() => { netConnTableScroll.scrollTop = 180; });
  const connBefore = await page.evaluate(() => netConnTableScroll.scrollTop);
  assert.ok(connBefore > 0, 'connection table should have scroll offset');

  // Frame-by-frame intermediate states on expand
  await page.evaluate(() => {
    window.scrollFrames = [netAdaptersGrid.scrollTop];
    window.recordScroll = () => {
      scrollFrames.push(netAdaptersGrid.scrollTop);
      window.nextFrame = requestAnimationFrame(recordScroll);
    };
    recordScroll();
  });
  await page.locator('#btnToggleNetAdapters').click();
  await page.waitForTimeout(340);
  const frames = await page.evaluate(() => { cancelAnimationFrame(nextFrame); return scrollFrames; });
  const finalTop = frames[frames.length - 1];
  assert.ok(finalTop > 100, `expected smooth scroll distance > 100, got ${finalTop}`);
  assert.ok(frames.some(v => v > 1 && v < finalTop - 1),
    `expected intermediate scrollTop frames before ${finalTop}, got ${JSON.stringify(frames)}`);

  const landed = await page.evaluate(() => {
    const grid = netAdaptersGrid.getBoundingClientRect();
    const card = netAdaptersGrid.children[12];
    const row = card.getBoundingClientRect();
    const name = card.querySelector('strong').getBoundingClientRect();
    return {
      mainTop: mainArea.scrollTop,
      connTop: netConnTableScroll.scrollTop,
      visible: row.top >= grid.top - 1 && name.bottom <= grid.bottom + 1 && grid.bottom <= innerHeight,
      hittable: card.contains(document.elementFromPoint(name.left + 2, name.top + 5)),
      focused: document.activeElement === btnToggleNetAdapters
    };
  });
  assert.equal(landed.mainTop, 0, 'mainArea must not scroll when expanding adapters');
  assert.equal(landed.connTop, connBefore, 'connections table must not scroll when expanding adapters');
  assert.ok(landed.visible && landed.hittable && landed.focused, 'first new adapter not visible/hittable on narrow high-DPI');

  // Telemetry refresh must not hijack scroll or replay arrival
  await page.evaluate(() => {
    sample.network.adapters[0].downMbps = 9.4;
    pushFrame(sample);
  });
  await page.waitForTimeout(150);
  assert.ok(Math.abs(await page.evaluate(() => netAdaptersGrid.scrollTop) - finalTop) <= 1,
    'telemetry refresh must not move adapter scrollTop');
  assert.equal(await page.locator('.adapter-arrival').count(), 0);

  const collapseNow = async () => {
    await page.locator('#btnToggleNetAdapters').click();
    assert.equal(await page.evaluate(() => netAdaptersGrid.scrollTop), 0);
  };
  const expandMidFlight = async () => {
    await page.locator('#btnToggleNetAdapters').click();
    await page.waitForFunction(target => netAdaptersGrid.scrollTop > 2 && netAdaptersGrid.scrollTop < target - 10, finalTop);
  };

  // Interruption 1: rapid toggle collapse mid-scroll
  await collapseNow();
  await expandMidFlight();
  await page.locator('#btnToggleNetAdapters').click();
  assert.equal(await page.evaluate(() => netAdaptersGrid.scrollTop), 0, 'collapse must jump back to top');
  await page.waitForTimeout(450);
  assert.equal(await page.evaluate(() => netAdaptersGrid.scrollTop), 0, 'stale smooth scroll resumed after collapse');
  assert.equal(await page.getAttribute('#btnToggleNetAdapters', 'aria-expanded'), 'false');

  // Interruption 2: Ctrl+K mid-scroll
  await expandMidFlight();
  await page.keyboard.press('Control+k');
  await page.waitForSelector('#cmdInput:focus');
  const ctrlKTop = await page.evaluate(() => netAdaptersGrid.scrollTop);
  assert.ok(ctrlKTop < finalTop - 5, `Ctrl+K should interrupt before ${finalTop}, got ${ctrlKTop}`);
  await page.waitForTimeout(500);
  assert.ok(Math.abs(await page.evaluate(() => netAdaptersGrid.scrollTop) - ctrlKTop) <= 1,
    'stale adapter scroll continued behind Ctrl+K');
  await page.keyboard.press('Escape');
  await collapseNow();

  // Interruption 3: manual wheel takeover mid-scroll
  await expandMidFlight();
  const box = await page.locator('#netAdaptersGrid').boundingBox();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.wheel(0, -160);
  await page.waitForTimeout(500);
  const wheelTop = await page.evaluate(() => netAdaptersGrid.scrollTop);
  assert.ok(wheelTop < finalTop - 20, `wheel takeover must prevent reaching ${finalTop}, got ${wheelTop}`);
  await page.evaluate(() => pushFrame(sample));
  await page.waitForTimeout(120);
  assert.equal(await page.evaluate(() => netAdaptersGrid.scrollTop), wheelTop, 'telemetry hijacked after wheel takeover');
  await collapseNow();

  // Interruption 4: focus leaves mid-scroll
  await expandMidFlight();
  await page.evaluate(() => netConnSearch.focus());
  const blurTop = await page.evaluate(() => netAdaptersGrid.scrollTop);
  assert.ok(blurTop < finalTop - 5, `focus leave should interrupt before ${finalTop}, got ${blurTop}`);
  await page.waitForTimeout(500);
  assert.ok(Math.abs(await page.evaluate(() => netAdaptersGrid.scrollTop) - blurTop) <= 1,
    'stale adapter scroll continued after focus left');
  await collapseNow();

  // Interruption 5: switch view mid-scroll
  await expandMidFlight();
  await page.evaluate(() => document.addEventListener('keydown', () => {
    window.leaveTop = netAdaptersGrid.scrollTop;
  },{capture:true,once:true}));
  await page.keyboard.press('5');
  await page.waitForSelector('#view-settings.active');
  await page.waitForTimeout(500);
  assert.equal(await top(page), 0, 'adapter scroll bled into settings view');
  await page.keyboard.press('3');
  await page.waitForSelector('#view-network.active');
  const [leaveTop,returnTop] = await page.evaluate(() => [window.leaveTop,netAdaptersGrid.scrollTop]);
  assert.ok(returnTop < finalTop - 5 && Math.abs(returnTop - leaveTop) <= 1,
    `adapter scroll chased old target across view switch: left=${leaveTop}, returned=${returnTop}, final=${finalTop}`);
  await page.close();

  // 2. Reduced motion & forced-colors: immediate landing (no smooth frames, no arrival animation)
  for (const mode of [
    { label: 'reduced-motion', opts: { reducedMotion: 'reduce', forcedColors: 'none' } },
    { label: 'forced-colors', opts: { reducedMotion: 'no-preference', forcedColors: 'active' } }
  ]) {
    const p = await browser.newPage({
      viewport: { width: 647, height: 453 },
      deviceScaleFactor: 1.5,
      ...mode.opts
    });
    observe(p);
    await loadUI(p, true, true, false);
    await setupNetAdapters(p, 12, 6);
    await p.keyboard.press('3');
    await p.waitForSelector('#view-network.active');
    await p.evaluate(() => { netConnTableScroll.scrollTop = 140; });
    const immediate = await p.evaluate(() => {
      btnToggleNetAdapters.click();
      const topAfterClick = netAdaptersGrid.scrollTop;
      const card = netAdaptersGrid.children[12];
      const grid = netAdaptersGrid.getBoundingClientRect();
      const row = card.getBoundingClientRect();
      const name = card.querySelector('strong').getBoundingClientRect();
      return {
        topAfterClick,
        mainTop: mainArea.scrollTop,
        connTop: netConnTableScroll.scrollTop,
        hasArrivalAnim: card.getAnimations().some(a => a.animationName === 'adapter-arrive'),
        visible: row.top >= grid.top - 1 && name.bottom <= grid.bottom + 1
      };
    });
    assert.ok(immediate.topAfterClick > 100, `${mode.label}: should land immediately, got ${immediate.topAfterClick}`);
    assert.equal(immediate.mainTop, 0, `${mode.label}: mainArea must not scroll`);
    assert.equal(immediate.connTop, 140, `${mode.label}: connection table must not scroll`);
    assert.equal(immediate.hasArrivalAnim, false, `${mode.label}: must not animate adapter-arrive`);
    assert.ok(immediate.visible, `${mode.label}: first new adapter not visible immediately`);
    await p.waitForTimeout(250);
    assert.equal(await p.evaluate(() => netAdaptersGrid.scrollTop), immediate.topAfterClick,
      `${mode.label}: scrollTop drifted after immediate landing`);
    await p.locator('#btnToggleNetAdapters').click();
    assert.equal(await p.evaluate(() => netAdaptersGrid.scrollTop), 0, `${mode.label}: collapse must return to top`);
    await p.close();
  }
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,
    args:['--disable-gpu'],ignoreDefaultArgs:['--hide-scrollbars']});
  try {
    const cold = await browser.newPage({viewport:{width:744,height:520}});
    observe(cold);
    await loadUI(cold,true,true,false,{sample:{},ready:{workspace:{activeView:'overview',aboutTechExpanded:true}}});
    await cold.keyboard.press('6');
    await cold.waitForTimeout(950);
    assert.equal(await top(cold),0);
    assert.equal(await cold.getAttribute('#' + tech,'aria-expanded'),'true');
    assert.deepEqual(await saves(cold),[]);
    await cold.close();
    await focusedContent(browser);
    await Promise.all([run(browser,647,453,true),run(browser,1253,783,false),verifyNetAdapterScroll(browser)]);
    await verifyAdapterFold(browser);
    assert.deepEqual(errors,[]);
    console.log('About: real scrollports, exclusive disclosures, manual takeover, diagnostics, resume and adapter list passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
