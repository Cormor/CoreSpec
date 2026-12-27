// Independent WSL Playwright test for Read F-01: GPU-only lock vs whole-instance read-only.
// Synthetic rows only; never clicks write controls, never touches native bridge or real processes.
const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({
    executablePath: process.env.CHROMIUM,
    ignoreDefaultArgs: ['--hide-scrollbars'],
    args: ['--disable-gpu']
  });
  try {
    const errors = [];

    // Part 1: Isolated CoreSpecGpu + CoreSpecRuleEditor unit verification (overview + detail + stale row cleanup)
    const unitPage = await browser.newPage({ viewport: { width: 1200, height: 900 } });
    unitPage.on('pageerror', e => errors.push('unit: ' + e.message));
    await unitPage.setContent('<html data-theme="dark"><body><div id="overview"></div><div id="detail" style="height:600px;display:flex"></div></body></html>');
    const ui = file => path.resolve(__dirname, '../ui', file);
    for (const file of ['vendor/lixing-components/tokens.css', 'vendor/lixing-components/components.css',
      'corespec-theme-overrides.css', 'styles.css']) await unitPage.addStyleTag({ path: ui(file) });
    for (const file of ['vendor/lixing-components/motion.js', 'vendor/lixing-components/components.js',
      'modules/core-picker.js', 'modules/rule-editor.js', 'modules/gpu.js'])
      await unitPage.addScriptTag({ path: ui(file) });

    await unitPage.evaluate(() => {
      window.selected = [];
      window.scopeOverrides = new Map();
      window.ctrl = CoreSpecGpu.createController({
        overviewHost: document.querySelector('#overview'),
        detailHost: document.querySelector('#detail'),
        onSelectProcess: item => selected.push(item),
        getProtectionScope: p => scopeOverrides.get(`${p.pid}:${p.createTime}`) ?? CoreSpecRuleEditor.gpuProtectionScope(p)
      });
      window.makeGpu = (sampledAtMs, procs) => ({
        enabled: true, available: true, sampledAtMs,
        devices: [{ name: 'Studio GPU', id: 'A', utilizationPct: 48, engines: [{ type: '3D', utilPct: 48 }] }],
        processes: procs.map(p => ({ deviceId: 'A', primaryEngine: '3D', dedicatedMb: 64, sharedMb: 4, ...p }))
      });
      window.baseProcs = [
        { pid: 101, createTime: '133700000000000101', name: 'render.exe', utilPct: 50 },
        { pid: 102, createTime: '133700000000000102', name: 'audiodg.exe', utilPct: 30, riskLevel: 'L2' },
        { pid: 103, createTime: '133700000000000103', name: 'dwm.exe', utilPct: 20, riskLevel: 'L3' },
        { pid: 104, createTime: '133700000000000104', name: 'msedgewebview2.exe', utilPct: 10, isSelfOrOwned: true },
        { pid: 105, createTime: '0', name: 'unknown.exe', utilPct: 5 }
      ];
      ctrl.update(makeGpu(1000, baseProcs), { mode: 'detail' });
    });

    // Detail rows: normal / GPU-only / L3 / self / unidentified
    const detailMeta = await unitPage.evaluate(() => {
      return Array.from(document.querySelectorAll('#detail tbody tr')).map(tr => {
        const btn = tr.querySelector('button');
        const span = tr.querySelector('span.gpu-proc-readonly');
        return {
          key: tr.dataset.procKey,
          scope: tr.dataset.protectionScope,
          btnText: btn?.textContent || null,
          btnClass: btn?.className || null,
          title: (btn || span)?.getAttribute('title') || '',
          aria: btn?.getAttribute('aria-label') || ''
        };
      });
    });
    assert.deepEqual(detailMeta.map(r => [r.key, r.scope, r.btnText]), [
      ['101:133700000000000101', 'none', '调度'],
      ['102:133700000000000102', 'gpu', '查看'],
      ['103:133700000000000103', 'all', '查看'],
      ['104:133700000000000104', 'all', '查看'],
      ['105:0', 'unidentified', null]
    ]);
    assert.match(detailMeta[1].title, /GPU 调度档位受保护/);
    assert.match(detailMeta[1].aria, /GPU 调度只读/);
    assert.match(detailMeta[2].title, /受保护的进程，仅供查看/);
    assert.match(detailMeta[2].aria, /，只读$/);
    assert.match(detailMeta[3].title, /受保护的进程，仅供查看/);
    assert.match(detailMeta[4].title, /尚未核实进程身份/);

    // Click each identified detail row and verify readOnly payload
    for (const key of ['101:133700000000000101', '102:133700000000000102', '103:133700000000000103', '104:133700000000000104']) {
      await unitPage.locator(`#detail tr[data-proc-key="${key}"] button`).click();
    }
    assert.deepEqual(
      await unitPage.evaluate(() => selected.map(s => [s.name, s.readOnly, s.focusGpuPriority])),
      [
        ['render.exe', false, true],
        ['audiodg.exe', false, true],
        ['dwm.exe', true, true],
        ['msedgewebview2.exe', true, true]
      ]
    );

    // Same (PID, CT) cached row eligibility change MUST replace cached row & clean stale state
    // Even if sampledAtMs does not advance!
    const staleCleaned = await unitPage.evaluate(() => {
      const oldAudioRow = document.querySelector('#detail tr[data-proc-key="102:133700000000000102"]');
      const oldAudioBtn = oldAudioRow.querySelector('button');
      scopeOverrides.set('102:133700000000000102', 'all');
      ctrl.update(makeGpu(1000, baseProcs), { mode: 'detail' });
      const newAudioRow = document.querySelector('#detail tr[data-proc-key="102:133700000000000102"]');
      const beforeClicks = selected.length;
      oldAudioBtn.click(); // detached stale button must not fire
      newAudioRow.querySelector('button').click();
      return {
        replaced: oldAudioRow !== newAudioRow && !oldAudioRow.isConnected,
        newScope: newAudioRow.dataset.protectionScope,
        newTitle: newAudioRow.querySelector('button').getAttribute('title'),
        staleFired: selected.length !== beforeClicks + 1,
        latestReadOnly: selected.at(-1).readOnly
      };
    });
    assert.deepEqual(staleCleaned, {
      replaced: true,
      newScope: 'all',
      newTitle: '受保护的进程，仅供查看',
      staleFired: false,
      latestReadOnly: true
    });

    // Overview mode: top 3 rows (render.exe, audiodg.exe restored to 'gpu', dwm.exe)
    await unitPage.evaluate(() => {
      selected.length = 0;
      scopeOverrides.delete('102:133700000000000102');
      ctrl.update(makeGpu(2000, baseProcs), { mode: 'overview' });
    });
    const ovMeta = await unitPage.evaluate(() =>
      Array.from(document.querySelectorAll('#overview .gpu-ov-proc-row')).map(btn => ({
        key: btn.dataset.procKey,
        scope: btn.dataset.protectionScope,
        title: btn.getAttribute('title') || '',
        aria: btn.getAttribute('aria-label') || ''
      }))
    );
    assert.deepEqual(ovMeta.map(r => [r.key, r.scope]), [
      ['101:133700000000000101', 'none'],
      ['102:133700000000000102', 'gpu'],
      ['103:133700000000000103', 'all']
    ]);
    assert.match(ovMeta[1].title, /GPU 调度档位受保护/);
    assert.match(ovMeta[2].title, /受保护的进程，仅供查看/);
    for (const key of ['101:133700000000000101', '102:133700000000000102', '103:133700000000000103']) {
      await unitPage.locator(`#overview .gpu-ov-proc-row[data-proc-key="${key}"]`).click();
    }
    assert.deepEqual(
      await unitPage.evaluate(() => selected.map(s => [s.name, s.readOnly, s.focusGpuPriority])),
      [
        ['render.exe', false, true],
        ['audiodg.exe', false, true],
        ['dwm.exe', true, true]
      ]
    );
    await unitPage.close();

    // Part 2: Integrated real UI fixture (ensureGpuController -> openProcessByPid -> inspector drawer)
    const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, reducedMotion: 'reduce' });
    page.on('pageerror', e => errors.push('app: ' + e.stack));
    page.setDefaultTimeout(4000);
    await require('./ui-fixture.cjs')(page, true, true, false);
    const by = s => page.locator(s);
    const text = s => by(s).innerText();
    const ready = () => by('#inspectorDrawer.open #drawerBody[aria-busy="false"]').waitFor();

    await page.evaluate(() => {
      const base = { ...sample.processes[0] };
      const mkProc = (pid, ct, name, extra) => ({
        ...base, key: `${pid}:${ct}`, pid, createTime: ct, name,
        riskLevel: 'L0', isCritical: false, isSelfOrOwned: false, ...extra
      });
      window.procs = {
        normal: mkProc(701, '133710000000000701', 'render.exe', { riskLevel: 'L0' }),
        audio: mkProc(702, '133710000000000702', 'audiodg.exe', { riskLevel: 'L2' }),
        dwm: mkProc(703, '133710000000000703', 'dwm.exe', { riskLevel: 'L3', isCritical: true }),
        owned: mkProc(704, '133710000000000704', 'msedgewebview2.exe', { riskLevel: 'L3', isSelfOrOwned: true })
      };
      window.details = {
        '701:133710000000000701': {
          ...procs.normal, readReason: 'ok', isCritical: false, priorityName: '正常', ioPriority: 2, memoryPriority: 5,
          gpuPriority: 2, gpuPriorityReadOnly: false, gpuPrioritySupported: true, gpuPriorityReason: 'ok',
          isEcoMode: false, priorityBoostDisabled: false, affinityMask: '15', systemAffinityMask: '15', defaultCpuSetIds: []
        },
        '702:133710000000000702': {
          ...procs.audio, readReason: 'ok', isCritical: false, priorityName: '高', ioPriority: 2, memoryPriority: 5,
          gpuPriority: 2, gpuPriorityReadOnly: true, gpuPrioritySupported: true, gpuPriorityReason: 'ok',
          isEcoMode: false, priorityBoostDisabled: false, affinityMask: '15', systemAffinityMask: '15', defaultCpuSetIds: []
        },
        '703:133710000000000703': {
          ...procs.dwm, readReason: 'ok', isCritical: true, priorityName: '高', ioPriority: 0, memoryPriority: 5,
          gpuPriority: 0, gpuPriorityReadOnly: true, gpuPrioritySupported: true, gpuPriorityReason: 'ok',
          isEcoMode: false, priorityBoostDisabled: false, affinityMask: '15', systemAffinityMask: '15', defaultCpuSetIds: []
        },
        '704:133710000000000704': {
          ...procs.owned, readReason: 'ok', isCritical: false, isSelfOrOwned: true, priorityName: '正常', ioPriority: 2, memoryPriority: 5,
          gpuPriority: 2, gpuPriorityReadOnly: true, gpuPrioritySupported: true, gpuPriorityReason: 'ok',
          isEcoMode: false, priorityBoostDisabled: false, affinityMask: '15', systemAffinityMask: '15', defaultCpuSetIds: []
        }
      };
      const origPost = chrome.webview.postMessage;
      chrome.webview.postMessage = msg => {
        if (msg.cmd === 'process.inspect') {
          sent.push(msg);
          const k = `${msg.payload.pid}:${msg.payload.createTime}`;
          const d = details[k];
          if (d) {
            const reply = () => pushMessage({ type: 'reply', reqId: msg.reqId, ok: true, data: d });
            if (window.holdDetail) window.deliver = reply;
            else setTimeout(reply, 0);
            return;
          }
        }
        return origPost(msg);
      };
      window.pushGpuFrame = (sampledAtMs, snapList, gpuList) => {
        sample.processes = snapList;
        sample.gpu = {
          enabled: true, available: true, sampledAtMs,
          devices: [{ name: 'Studio GPU', id: 'A', utilizationPct: 42, engines: [{ type: '3D', utilPct: 42 }] }],
          processes: gpuList
        };
        pushFrame(sample);
      };
      // Exercise old rows without optional ownership flags as well as current rows.
      window.gpuEntries = [
        { pid: 702, createTime: '133710000000000702', name: 'audiodg.exe', deviceId: 'A', primaryEngine: '3D', utilPct: 40, dedicatedMb: 64, sharedMb: 4 },
        { pid: 703, createTime: '133710000000000703', name: 'dwm.exe', deviceId: 'A', primaryEngine: '3D', utilPct: 30, dedicatedMb: 64, sharedMb: 4 },
        { pid: 701, createTime: '133710000000000701', name: 'render.exe', deviceId: 'A', primaryEngine: '3D', utilPct: 20, dedicatedMb: 64, sharedMb: 4 },
        { pid: 704, createTime: '133710000000000704', name: 'msedgewebview2.exe', deviceId: 'A', primaryEngine: '3D', utilPct: 10, dedicatedMb: 64, sharedMb: 4 }
      ];
      pushGpuFrame(1000, [procs.normal, procs.audio, procs.dwm, procs.owned], gpuEntries);
    });

    await by('[data-view=hardware]').click();
    // 1. Overview: audiodg.exe opens with GPU-only lock (non-GPU controls remain enabled, GPU tier read-only)
    const ovAudio = by('#hwGpuContainer .gpu-ov-proc-row[data-proc-key="702:133710000000000702"]');
    assert.equal(await ovAudio.getAttribute('data-protection-scope'), 'gpu');
    await ovAudio.click();
    await ready();
    assert.match(await text('#drawerGpuPrioGroup'), /GPU 调度优先级 · 只读/);
    assert.match(await text('#drawerGpuPrioGroup'), /2 正常/);
    assert.equal(await by('#drawerGpuPrioGroup [data-segment]:enabled').count(), 0);
    assert.ok(await by('#drawerCpuPrioGroup [data-segment]:enabled').count() > 0, 'audiodg.exe CPU priority must remain controllable');
    assert.ok(await by('#actSuspend').isEnabled(), 'audiodg.exe L2 suspend must not be blanket-locked');
    await page.keyboard.press('Escape');

    // 2. Detail tab: verify audiodg.exe, dwm.exe (L3), msedgewebview2.exe (self/owned), render.exe (normal)
    await by('button[data-hw-tab=gpu]').click();
    const dtAudioBtn = by('#hwGpuDetailHost tr[data-proc-key="702:133710000000000702"] button');
    assert.equal(await dtAudioBtn.innerText(), '查看');
    assert.match(await dtAudioBtn.getAttribute('title'), /GPU 调度档位受保护/);
    await dtAudioBtn.click();
    await ready();
    assert.equal(await by('#drawerGpuPrioGroup [data-segment]:enabled').count(), 0);
    assert.ok(await by('#drawerCpuPrioGroup [data-segment]:enabled').count() > 0);
    await page.keyboard.press('Escape');

    // L3 dwm.exe -> whole instance read-only
    const dtDwmBtn = by('#hwGpuDetailHost tr[data-proc-key="703:133710000000000703"] button');
    assert.equal(await dtDwmBtn.innerText(), '查看');
    assert.match(await dtDwmBtn.getAttribute('title'), /受保护的进程，仅供查看/);
    await dtDwmBtn.click();
    await ready();
    assert.equal(await by('#drawerPriorityCard [data-segment]:enabled').count(), 0);
    assert.ok(await by('#actKill').isDisabled());
    assert.ok(await by('#actSuspend').isDisabled());
    await page.keyboard.press('Escape');

    // Self-owned msedgewebview2.exe (resolved via snapshot) -> whole instance read-only
    const dtOwnedRow = by('#hwGpuDetailHost tr[data-proc-key="704:133710000000000704"]');
    assert.equal(await dtOwnedRow.getAttribute('data-protection-scope'), 'all');
    await dtOwnedRow.locator('button').click();
    await ready();
    assert.equal(await by('#drawerPriorityCard [data-segment]:enabled').count(), 0);
    assert.ok(await by('#actKill').isDisabled());
    await page.keyboard.press('Escape');

    // Normal render.exe -> full scheduling available
    const dtNormalBtn = by('#hwGpuDetailHost tr[data-proc-key="701:133710000000000701"] button');
    assert.equal(await dtNormalBtn.innerText(), '调度');
    await dtNormalBtn.click();
    await ready();
    assert.ok(await by('#drawerCpuPrioGroup [data-segment]:enabled').count() > 0);
    assert.ok(await by('#drawerGpuPrioGroup [data-segment]:enabled').count() > 0);
    await page.keyboard.press('Escape');

    // 3. Pending snapshot projection for audiodg.exe: must NOT expand write permissions when absent from snapshot
    await page.evaluate(() => {
      pushGpuFrame(2000, [procs.normal, procs.dwm, procs.owned], gpuEntries);
    });
    await by('#hwGpuDetailHost tr[data-proc-key="702:133710000000000702"] button').click();
    await ready();
    assert.equal(await by('#drawerPriorityCard [data-segment]:enabled').count(), 0, 'unprojected audiodg.exe must stay write-locked');
    assert.ok(await by('#actSuspend').isDisabled());
    await page.keyboard.press('Escape');

    // 4. Same (PID, CT) eligibility change in live snapshot: audiodg.exe becomes isCritical: true -> row refreshes to 'all'
    await page.evaluate(() => {
      const critAudio = { ...procs.audio, isCritical: true };
      details['702:133710000000000702'] = { ...details['702:133710000000000702'], isCritical: true };
      pushGpuFrame(2000, [procs.normal, critAudio, procs.dwm, procs.owned], gpuEntries);
    });
    const critRow = by('#hwGpuDetailHost tr[data-proc-key="702:133710000000000702"]');
    assert.equal(await critRow.getAttribute('data-protection-scope'), 'all');
    assert.match(await critRow.locator('button').getAttribute('title'), /受保护的进程，仅供查看/);
    await critRow.locator('button').click();
    await ready();
    assert.equal(await by('#drawerPriorityCard [data-segment]:enabled').count(), 0);
    assert.ok(await by('#actSuspend').isDisabled());
    await page.keyboard.press('Escape');

    // A GPU sample can carry explicit but older flags. The active process
    // projection wins in both directions without waiting for the next GPU tick.
    const normalRow = dtNormalBtn.locator('..').locator('..');
    await dtNormalBtn.focus();
    await page.evaluate(() => {
      gpuEntries[2] = {...gpuEntries[2],riskLevel:'L0',isCritical:false,isSelfOrOwned:false};
      pushGpuFrame(2000, [{...procs.normal,isCritical:true}], gpuEntries);
    });
    assert.equal(await normalRow.getAttribute('data-protection-scope'), 'all');
    assert.ok(await dtNormalBtn.evaluate(b=>document.activeElement===b));
    await page.evaluate(() => {
      gpuEntries[2] = {...gpuEntries[2],riskLevel:'L3',isCritical:true};
      pushGpuFrame(2000, [procs.normal], gpuEntries);
    });
    assert.equal(await dtNormalBtn.innerText(), '调度');
    assert.ok(await dtNormalBtn.evaluate(b=>document.activeElement===b));

    // The first inspection itself can change the row, including the target
    // for Esc. Block immediately, before the held read returns.
    const holdNext = () => page.evaluate(() => {
      window.holdDetail = true;
      window.deliver = null;
    });
    const release = async () => {
      await page.waitForFunction(()=>typeof window.deliver==='function');
      await page.evaluate(()=>{window.holdDetail=false; window.deliver();});
      await ready();
    };
    await page.evaluate(() => {
      details[procs.normal.key].isWindowsProtected = true;
    });
    await holdNext();
    await page.keyboard.press('Enter');
    await by('#drawerBody[aria-busy="true"]').waitFor();
    assert.ok(await by('#actKill').isDisabled());
    await release();
    assert.match(await text('.inspect-readonly-note'), /Windows/);
    assert.equal(await dtNormalBtn.innerText(), '查看');
    assert.equal(await by('#drawerPriorityCard [data-segment]:enabled').count(), 0);
    await page.keyboard.press('Escape');
    assert.ok(await dtNormalBtn.evaluate(b=>document.activeElement===b));
    await holdNext();
    await dtNormalBtn.click();
    await by('#drawerBody[aria-busy="true"]').waitFor();
    assert.ok(await by('#actKill').isDisabled());
    await page.evaluate(()=>{ details[procs.normal.key].isWindowsProtected = null; });
    await release();
    assert.ok(await by('#actKill').isDisabled(), 'uncertain reply must not erase earlier protection');
    await page.keyboard.press('Escape');
    await by('[data-view=overview]').click();
    await by('#procTableBody tr[data-key="701:133710000000000701"]').click({button:'right'});
    assert.ok(await by('.portal-menu-item').filter({hasText:'结束进程'}).first().isDisabled());
    await page.keyboard.press('Escape');
    await by('[data-view=hardware]').click();
    await by('button[data-hw-tab=gpu]').click();
    await page.evaluate(()=>{ details[procs.normal.key].isWindowsProtected = false; });
    await dtNormalBtn.click();
    await ready();
    assert.ok(await by('#actKill').isEnabled(), 'both replies now verify an ordinary process');
    await page.keyboard.press('Escape');
    assert.equal(await dtNormalBtn.innerText(), '调度');
    assert.ok(await dtNormalBtn.evaluate(b=>document.activeElement===b));

    // No authority is cached. A PID with a different creation time is not
    // the old protected instance. Permanent restrictions are not GPU policy.
    await page.evaluate(()=>{ details[procs.normal.key].isWindowsProtected = true; });
    await dtNormalBtn.click();
    await ready();
    await page.keyboard.press('Escape');
    for (const [name,risk,ct] of [['render.exe','L0','300'],['explorer.exe','L1','301'],['CoreSpec.exe','L0','302']]) {
      await page.evaluate(([name,riskLevel,createTime])=>{
        const fresh = {...procs.normal,key:'701:'+createTime,createTime,riskLevel,name};
        details[fresh.key] = {...details[procs.normal.key],...fresh,isWindowsProtected:false};
        pushGpuFrame(3000, [fresh], [{...gpuEntries[2],...fresh}]);
      }, [name,risk,ct]);
      const btn = by('#hwGpuDetailHost tr[data-proc-key="701:'+ct+'"] button');
      assert.equal(await btn.innerText(), risk === 'L0' && name === 'render.exe' ? '调度' : '查看');
      await btn.click();
      await ready();
      assert.ok(await by('#drawerGpuPrioGroup [data-segment]:enabled').count() > 0);
      assert.equal(await by('#saveInstance').isDisabled(),name!=='render.exe');
      if (name!=='render.exe') {
        assert.ok(await by('#newPathRule').isDisabled());
        assert.match(await text('#drawerBody'),/永久锁定|名称受保护/);
        await by('#dtabAffinity').click();
        assert.ok(await by('#saveHardMask').isDisabled());
        assert.ok(await by('#saveSets').isDisabled());
        await by('#dtabOverview').click();
      }
      await page.keyboard.press('Escape');
      assert.ok(await btn.evaluate(b=>document.activeElement===b));
    }

    // A query made from the context menu is also evidence, even when the
    // target is never opened in the drawer. Use only the synthetic bridge.
    await by('[data-view=overview]').click();
    await page.evaluate(()=>{
      const row={...procs.normal,key:'701:303',createTime:'303'};
      details[row.key]={...details[procs.normal.key],...row,isWindowsProtected:true,priorityBoostDisabled:false};
      pushGpuFrame(4000,[row],[]);
    });
    const entry = by('#procTableBody tr[data-key="701:303"]');
    await entry.click({button:'right'});
    await by('.portal-menu-item').filter({hasText:'切换动态提升'}).first().click();
    await page.waitForFunction(()=>sent.some(m=>m.cmd==='process.inspect' && m.payload.createTime==='303'));
    await page.waitForFunction(()=>Array.from(document.querySelectorAll('#toastStack .lx-toast'))
      .some(t=>t.textContent.includes('Windows 保护')));
    await entry.click({button:'right'});
    assert.ok(await by('.portal-menu-item').filter({hasText:'结束进程'}).first().isDisabled());
    await page.keyboard.press('Escape');

    // Confirm ZERO write commands were ever issued
    const writes = await page.evaluate(() =>
      sent.filter(m => /^(process\.(?!inspect)|governance\.(save|set)|app\.relaunch)/.test(m.cmd))
    );
    assert.deepEqual(writes, []);
    assert.deepEqual(errors, []);
    console.log('GPU scope: projections, instance vs permanent policy, focus, delayed read and menu protection passed');
  } finally {
    await browser.close();
  }
})().catch(error => {
  console.error(error);
  process.exitCode = 1;
});
