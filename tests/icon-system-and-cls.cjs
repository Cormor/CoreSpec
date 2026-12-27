const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({ headless: true });
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await context.newPage();

  const consoleErrors = [];
  const failedRequests = [];
  page.on('pageerror', err => consoleErrors.push(String(err)));
  page.on('console', msg => { if (msg.type() === 'error') consoleErrors.push(msg.text()); });
  page.on('requestfailed', req => failedRequests.push(req.url()));

  await loadUI(page, true);
  await page.waitForTimeout(180);

  // Measure steady-state CLS during live telemetry frames & icon updates (post-boot)
  await page.evaluate(() => {
    window.__clsScore = 0;
    try {
      const obs = new PerformanceObserver(list => {
        for (const entry of list.getEntries()) {
          if (!entry.hadRecentInput) window.__clsScore += entry.value;
        }
      });
      obs.observe({ type: 'layout-shift', buffered: false });
    } catch {}
  });

  // Push realistic processes with iconKey & categories
  await page.evaluate(() => {
    window.pushFrame({
      ...window.sample,
      processes: [
        { key: '100:111', pid: 100, parentPid: 4, createTime: '111', name: 'chrome.exe', category: 'browser', riskLevel: 'L0', cpuPct: 12.4, equivCores: 0.5, privateWsMb: 420, workingSetMb: 512, commitMb: 600, commitRatio: 1.4, ioReadMbSec: 2, ioWriteMbSec: 1, threads: 32, handles: 900, rowState: 'normal', iconKey: '0123456789abcdef' },
        { key: '200:222', pid: 200, parentPid: 4, createTime: '222', name: 'Code.exe', category: 'dev', riskLevel: 'L0', cpuPct: 8.1, equivCores: 0.3, privateWsMb: 380, workingSetMb: 440, commitMb: 510, commitRatio: 1.3, ioReadMbSec: 1, ioWriteMbSec: 0.5, threads: 24, handles: 700, rowState: 'normal', iconKey: 'fedcba9876543210' },
        { key: '300:333', pid: 300, parentPid: 4, createTime: '333', name: 'System', category: 'system', riskLevel: 'L3', isCritical: true, cpuPct: 1.2, equivCores: 0.05, privateWsMb: 12, workingSetMb: 16, commitMb: 20, commitRatio: 1.6, ioReadMbSec: 0, ioWriteMbSec: 0, threads: 180, handles: 4200, rowState: 'normal' }
      ],
      network: {
        ...window.sample.network,
        connections: [
          { pid: 100, createTime: '111', processName: 'chrome.exe', protocol: 'TCP', state: 'Established', localAddress: '192.168.1.5', localPort: 52341, remoteAddress: '142.250.72.14', remotePort: 443, domain: 'WAN', downBytesSec: 120000, upBytesSec: 18000, iconKey: '0123456789abcdef' }
        ]
      },
      spikes: [
        { timestampMs: 140000, timeLabel: '08:00:40', kind: 'CPU', summary: 'CPU 飙升 92%', culpritName: 'chrome.exe', culpritPid: 100, value: 92 }
      ]
    });
    // Simulate icons.ready broadcast in offline test: MUST NOT issue network fetch outside corespec.localhost
    window.pushMessage({ type: 'icons.ready', keys: ['0123456789abcdef', 'fedcba9876543210'] });
  });
  await page.waitForTimeout(180);

  // 1. Verify process table app icon slots have fixed 16x16 box and zero native <img> requests offline
  const procCheck = await page.evaluate(() => {
    const slots = Array.from(document.querySelectorAll('#procTableBody .app-icon-slot'));
    const rects = slots.map(s => {
      const r = s.getBoundingClientRect();
      return { w: Math.round(r.width), h: Math.round(r.height), hasSvg: Boolean(s.querySelector('svg')), hasImg: Boolean(s.querySelector('img')) };
    });
    const freezeBtn = document.getElementById('btnFreeze');
    const freezeBefore = getComputedStyle(freezeBtn, '::before').content;
    return { count: slots.length, rects, freezeHasSvg: Boolean(document.querySelector('#btnFreezeIcon svg')), freezeBefore };
  });
  assert.equal(procCheck.count, 3, 'All 3 process rows must have app icon slots');
  for (const r of procCheck.rects) {
    assert.equal(r.w, 16, 'App icon slot width must be fixed 16px');
    assert.equal(r.h, 16, 'App icon slot height must be fixed 16px');
    assert.equal(r.hasSvg, true, 'Fallback SVG must be present');
    assert.equal(r.hasImg, false, 'Offline fixture must NOT mount native <img>');
  }
  assert.equal(procCheck.freezeHasSvg, true, '#btnFreeze must render unified SVG icon');
  assert.equal(procCheck.freezeBefore, 'none', '#btnFreeze::before must be removed to avoid double icon');

  // 2. Verify compact name column 4-col grid has zero overlap between risk-dot, app-icon, and text
  await page.evaluate(() => {
    const tbl = document.getElementById('procTable');
    tbl.setAttribute('data-compact-cols', 'name');
  });
  await page.waitForTimeout(60);
  const compactOverlap = await page.evaluate(() => {
    const cell = document.querySelector('#procTableBody .proc-name-cell');
    const dot = cell.querySelector('.risk-dot').getBoundingClientRect();
    const icon = cell.querySelector('.app-icon-slot').getBoundingClientRect();
    const text = cell.querySelector('.proc-name-main').getBoundingClientRect();
    return {
      dotRight: dot.right, iconLeft: icon.left, iconRight: icon.right, textLeft: text.left
    };
  });
  assert.ok(compactOverlap.iconLeft >= compactOverlap.dotRight - 0.5, `Icon overlapped risk-dot: ${JSON.stringify(compactOverlap)}`);
  assert.ok(compactOverlap.textLeft >= compactOverlap.iconRight - 0.5, `Text overlapped icon in compact grid: ${JSON.stringify(compactOverlap)}`);
  await page.evaluate(() => document.getElementById('procTable').removeAttribute('data-compact-cols'));

  // 3. Verify Inspector drawer header icon (20x20 compact) + 6 drawer tabs fit without clipping
  await page.dblclick('#procTableBody tr:first-child');
  await page.waitForTimeout(160);
  const drawerCheck = await page.evaluate(() => {
    const icon = document.getElementById('drawerAppIcon');
    const r = icon.getBoundingClientRect();
    const tabs = document.getElementById('drawerTabs');
    const tabIcons = tabs.querySelectorAll('.lx-tab svg.cs-icon').length;
    return {
      w: Math.round(r.width),
      h: Math.round(r.height),
      hasSvg: Boolean(icon.querySelector('svg')),
      tabIcons,
      tabsOverflow: tabs.scrollWidth - tabs.clientWidth
    };
  });
  assert.equal(drawerCheck.w, 20);
  assert.equal(drawerCheck.h, 20);
  assert.equal(drawerCheck.hasSvg, true);
  assert.equal(drawerCheck.tabIcons, 0, 'Drawer tabs remain text-only so all 6 tabs fit cleanly');
  assert.ok(drawerCheck.tabsOverflow <= 2, `Drawer tabs must not clip/overflow: ${drawerCheck.tabsOverflow}`);
  await page.keyboard.press('Escape');
  await page.waitForTimeout(120);

  // 4. Verify Ctrl+K command palette icons inside .cmd-name without breaking 4-col grid
  await page.keyboard.press('Control+k');
  await page.waitForTimeout(150);
  const cmdCheck = await page.evaluate(() => {
    const names = Array.from(document.querySelectorAll('#cmdList .cmd-name'));
    return {
      count: names.length,
      withIcons: names.filter(n => n.querySelector('svg, .app-icon-slot')).length,
      withTextSpan: names.filter(n => n.querySelector('.cmd-name-text')).length
    };
  });
  assert.ok(cmdCheck.count > 0 && cmdCheck.withIcons === cmdCheck.count && cmdCheck.withTextSpan === cmdCheck.count,
    `Ctrl+K items missing icon or .cmd-name-text: ${JSON.stringify(cmdCheck)}`);
  await page.keyboard.press('Escape');
  await page.waitForTimeout(120);

  // 5. Verify right-click context menu uses .portal-menu-item__lead with icons
  await page.click('#procTableBody tr:first-child', { button: 'right' });
  await page.waitForTimeout(150);
  const menuCheck = await page.evaluate(() => {
    const leads = document.querySelectorAll('.portal-menu-item .portal-menu-item__lead');
    const icons = document.querySelectorAll('.portal-menu-item .portal-menu-item__lead svg.cs-icon');
    return { leads: leads.length, icons: icons.length };
  });
  assert.ok(menuCheck.leads > 0 && menuCheck.icons > 0, `Context menu missing lead icons: ${JSON.stringify(menuCheck)}`);
  await page.keyboard.press('Escape');

  // 6. Verify steady-state CLS == 0 before synthetic viewport/pill mutations
  const cls = await page.evaluate(() => window.__clsScore || 0);
  assert.ok(cls <= 0.001, `Unexpected steady-state CLS regression: ${cls}`);

  // 7. Verify topbar zero overflow across 1440x900, 1280x720, 1180x720, 960x640 (including suspended pill visible)
  await page.evaluate(() => {
    const pill = document.getElementById('btnSuspendedPill');
    if (pill) pill.hidden = false;
  });
  for (const [w, h] of [[1440, 900], [1280, 720], [1180, 720], [960, 640]]) {
    await page.setViewportSize({ width: w, height: h });
    await page.waitForTimeout(100);
    const bar = await page.evaluate(() => {
      const hdr = document.querySelector('header.topbar');
      return { sw: hdr.scrollWidth, cw: hdr.clientWidth, sh: hdr.scrollHeight, ch: hdr.clientHeight };
    });
    assert.ok(bar.sw <= bar.cw + 1, `Topbar horizontal overflow at ${w}x${h}: ${JSON.stringify(bar)}`);
  }

  // 8. Verify forced-colors mode keeps icons visible
  await page.emulateMedia({ forcedColors: 'active' });
  await page.waitForTimeout(80);
  const fcOk = await page.evaluate(() => {
    const svg = document.querySelector('#procTableBody .app-icon-slot svg');
    return Boolean(svg && getComputedStyle(svg).visibility === 'visible');
  });
  assert.equal(fcOk, true, 'Icons must stay visible in forced-colors mode');

  assert.deepEqual(consoleErrors, [], `Console/page errors: ${consoleErrors.join('; ')}`);
  assert.deepEqual(failedRequests, [], `Unexpected failed requests: ${failedRequests.join('; ')}`);

  // 9. End-to-end virtual host https://corespec.localhost native icon loading + reused slot switching + 204 isolation
  const fs = require('node:fs');
  const path = require('node:path');
  const uiRoot = path.resolve(__dirname, '../ui');
  const png1x1 = Buffer.from(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==',
    'base64'
  );
  const hostPage = await context.newPage();
  const hostErrors = [];
  hostPage.on('pageerror', err => hostErrors.push(String(err)));
  let failKey2 = true;
  await hostPage.route('https://corespec.localhost/**', async route => {
    const u = new URL(route.request().url());
    if (u.pathname === '/api/app-icon') {
      const k = u.searchParams.get('k') || '';
      if (k === '2222222222222222' && failKey2) {
        return route.fulfill({ status: 204, body: '' });
      }
      return route.fulfill({ status: 200, contentType: 'image/png', body: png1x1 });
    }
    const rel = u.pathname.replace(/^\/+/, '');
    const filePath = path.join(uiRoot, rel);
    if (fs.existsSync(filePath) && fs.statSync(filePath).isFile()) {
      const ext = path.extname(filePath).toLowerCase();
      const ct = ext === '.html' ? 'text/html' : ext === '.js' ? 'application/javascript' : ext === '.css' ? 'text/css' : 'application/octet-stream';
      return route.fulfill({ status: 200, contentType: ct, body: fs.readFileSync(filePath) });
    }
    return route.fulfill({ status: 404, body: '' });
  });
  await hostPage.addInitScript(() => {
    window.chrome = { webview: { addEventListener() {}, postMessage() {} } };
  });
  await hostPage.goto('https://corespec.localhost/index.html', { waitUntil: 'domcontentloaded' });
  await hostPage.waitForFunction(() => Boolean(window.CoreSpecIcons && window.CoreSpecBridge));

  const e2eResult = await hostPage.evaluate(async () => {
    const Icons = window.CoreSpecIcons;
    const canLoad = Icons.canLoadNativeIcons();
    const k1 = '1111111111111111';
    const k2 = '2222222222222222';
    const k3 = '3333333333333333';
    const slot = document.getElementById('drawerAppIcon');
    slot._iconSize = 20;

    // 1) Initial mount before ready: no <img>
    Icons.updateAppIconSlot(slot, { category: 'app', iconKey: k1 });
    const imgBeforeReady = Boolean(slot.querySelector('img'));

    // 2) Ready k1 + k3: slot mounts k1 <img> and gains .has-native-icon
    Icons.markReadyKeys([k1, k3]);
    await new Promise(r => setTimeout(r, 120));
    const hasK1 = slot.classList.contains('has-native-icon') && slot.querySelector('img')?.src.endsWith('?k=' + k1);

    // 3) Reuse same slot for k3 (tests closure bug fix: boundKey must reflect k3, NOT stale k1!)
    Icons.updateAppIconSlot(slot, { category: 'browser', iconKey: k3 });
    await new Promise(r => setTimeout(r, 120));
    const hasK3 = slot.classList.contains('has-native-icon') && slot.querySelector('img')?.src.endsWith('?k=' + k3);

    // 4) Switch to null: clears .has-native-icon
    Icons.updateAppIconSlot(slot, { category: 'system', iconKey: null });
    const clearedOnNull = !slot.classList.contains('has-native-icon');

    // 5) Switch to k2 which returns 204: must fail k2 ONLY and NOT poison k1/k3!
    Icons.markReadyKeys([k2]);
    Icons.updateAppIconSlot(slot, { category: 'app', iconKey: k2 });
    await new Promise(r => setTimeout(r, 120));
    const k2Failed = !slot.classList.contains('has-native-icon');

    // 6) Switch back to k1: MUST still succeed (proving k2 error did NOT poison k1!)
    Icons.updateAppIconSlot(slot, { category: 'app', iconKey: k1 });
    await new Promise(r => setTimeout(r, 120));
    const k1StillOk = slot.classList.contains('has-native-icon') && slot.querySelector('img')?.src.endsWith('?k=' + k1);

    return { canLoad, imgBeforeReady, hasK1, hasK3, clearedOnNull, k2Failed, k1StillOk };
  });
  assert.deepEqual(e2eResult, {
    canLoad: true,
    imgBeforeReady: false,
    hasK1: true,
    hasK3: true,
    clearedOnNull: true,
    k2Failed: true,
    k1StillOk: true
  }, `Virtual host E2E icon pipeline failed: ${JSON.stringify(e2eResult)}`);

  // 7) Backend re-broadcasts icons.ready for k2 after re-extraction: self-heals from previous 204!
  failKey2 = false;
  const k2Healed = await hostPage.evaluate(async () => {
    const Icons = window.CoreSpecIcons;
    const k2 = '2222222222222222';
    const slot = document.getElementById('drawerAppIcon');
    Icons.updateAppIconSlot(slot, { category: 'app', iconKey: k2 });
    Icons.markReadyKeys([k2]);
    await new Promise(r => setTimeout(r, 120));
    return slot.classList.contains('has-native-icon') && slot.querySelector('img')?.src.endsWith('?k=' + k2);
  });
  assert.equal(k2Healed, true, 'Re-broadcasted icons.ready must heal previously 204-evicted icon key');
  assert.deepEqual(hostErrors, [], `Virtual host page errors: ${hostErrors.join('; ')}`);

  await browser.close();
  console.log(`PASS icon-system-and-cls (cls=${cls.toFixed(4)}, e2e-vhost=ok)`);
})().catch(err => {
  console.error(err);
  process.exit(1);
});
