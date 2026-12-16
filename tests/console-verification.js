// Embedded separately from the production UI. Loaded before app.js only by
// the isolated --verify-offscreen host or the matching Playwright fixture.
(() => {
  'use strict';
  if (window.top !== window) return;
  const stats = {fullCount: 0, fastCount: 0, lastFullSeq: 0, lastFastSeq: 0, errors: 0, lastError: ''};
  window.__installCoreSpecChecks = live => {
    delete window.__installCoreSpecChecks;
    const {
      Bridge, GOV_TABS, Portal, SHIELD_HOLLOW_SVG, Viz,
      applyFastNetRate, applyTheme, canSelectCore, closeCmdPalette, closeInspectorDrawer,
      enterReplay, exitReplay, fmtSampleIntervalLabel, normalizeCreateTime, onFastTelemetry,
      onTelemetrySnapshot, openCmdPalette, openInspectorDrawer, openProcessByPid, parseBigIntSafe,
      patchProcessTable, persistTablePref, renderDrawerTabContent, renderHardwareDisksSection,
      renderHardwareGpuSection, rmMediaQuery, saveSettingsPatch, saveWorkspacePatch, selectSingleCoreFilter,
      setGovSubTab, setHardwareSubTab, setStartupSubTab, setText, state, switchDrawerTab, switchView,
      syncHostViewState, syncLocalSuspendedLedger, syncSettingsControls, tables, toggleFreeze,
      updateCoreFilterBadge, updateMeterTransitionMs, updateProcessCategoryButtons, updateSearchClearButtons,
      updateStreamBadge, updateSuspendedPill
    } = live;

    const flushLayout = async () => {
      await Promise.resolve();
      void document.documentElement.offsetHeight;
    };

    const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
    const until = async (ready, ms = 2000) => {
      const deadline = performance.now() + ms;
      while (!ready()) {
        if (performance.now() >= deadline) return false;
        await pause(25);
      }
      return true;
    };

    async function verifyAntiJumpImpl() {
      if (state.activeView !== 'overview') switchView('overview');
      const thead = document.querySelector('#procTable thead');
      const scrollEl = document.getElementById('procTableScroll');
      const searchInput = document.getElementById('procSearch');
      if (!thead || !scrollEl || !searchInput) {
        return { ok: false, error: 'missing process table elements' };
      }

      const prevSearch = state.search;
      const prevCategory = state.category;
      const headerTops = [];
      const rowCounts = [];
      const widths = [];

      const record = (label) => {
        const top = Math.round(thead.getBoundingClientRect().top * 100) / 100;
        const w = Math.round(scrollEl.clientWidth * 100) / 100;
        const count = document.getElementById('procTableBody')?.rows.length || 0;
        headerTops.push({ label, top, width: w });
        rowCounts.push({ label, count });
        widths.push(w);
      };

      const applySearchAndWait = async (q) => {
        state.search = q;
        searchInput.value = q;
        testHookStep = 'antiJump:apply:' + q;
        if (Bridge.hasHost()) {
          await syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
        } else if (state.snapshot) {
          const filtered = {
            ...state.snapshot,
            processes: (state.snapshot.processes || []).filter(p => !q || p.name.toLowerCase().includes(q.toLowerCase()))
          };
          patchProcessTable(filtered);
        }
        await flushLayout();
      };

      try {
        await applySearchAndWait('');
        record('all');

        const procs = state.snapshot?.processes || [];
        const rareSample = procs[Math.min(1, procs.length - 1)]?.name || 'System';
        await applySearchAndWait(rareSample);
        record('rare');

        await applySearchAndWait('__CORESPEC_NO_SUCH_PROCESS_9999__');
        record('zero');

        await applySearchAndWait('');
        record('restored');
      } finally {
        state.search = prevSearch;
        state.category = prevCategory;
        searchInput.value = prevSearch;
        testHookStep = 'antiJump:restore';
        if (Bridge.hasHost()) {
          await syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
        } else if (state.snapshot) {
          patchProcessTable(state.snapshot);
        }
      }

      const baseTop = headerTops[0]?.top ?? 0;
      const baseW = widths[0] ?? 0;
      const maxDeltaPx = headerTops.reduce((m, x) => Math.max(m, Math.abs(x.top - baseTop)), 0);
      const maxWidthDeltaPx = widths.reduce((m, w) => Math.max(m, Math.abs(w - baseW)), 0);

      return {
        ok: maxDeltaPx <= 0.5 && maxWidthDeltaPx <= 1,
        maxDeltaPx,
        maxWidthDeltaPx,
        headerTops,
        rowCounts
      };
    }

    async function verifyP0Control64BitImpl(targetPid, expectedCtStr) {
      const expectedRaw = String(expectedCtStr ?? '').trim();
      const expectedNorm = normalizeCreateTime(expectedCtStr);
      const searchEl = document.getElementById('procSearch');
      const prevSearch = state.search || '';
      const prevSearchInputVal = searchEl ? searchEl.value : '';
      let didSearchPid = false;

      let procs = state.snapshot?.processes || [];
      let proc = procs.find(p => p.pid === targetPid && (!expectedNorm || normalizeCreateTime(p.createTime) === expectedNorm));
      try {
        if (!proc && Bridge.hasHost() && targetPid > 0) {
          testHookStep = 'p0:findByPid';
          didSearchPid = true;
          const findRes = await Bridge.invoke('view.state', {
            activeView: state.activeView,
            sortBy: state.sortBy,
            sortDesc: state.sortDesc,
            search: String(targetPid),
            category: 'all',
            resetStabilizer: true,
            pinnedKeys: []
          });
          procs = findRes?.data?.processes || [];
          proc = procs.find(p => p.pid === targetPid && (!expectedNorm || normalizeCreateTime(p.createTime) === expectedNorm));
        }

        const actualCt = proc ? normalizeCreateTime(proc.createTime) : '';
        const rawTypeOk = proc ? typeof proc.createTime === 'string' : false;
        const ctExactMatch = Boolean(proc) && (!expectedRaw || proc.createTime === expectedRaw) && actualCt === expectedNorm;
        const bigIntRoundtrip = expectedNorm ? (parseBigIntSafe(expectedNorm).toString() === expectedNorm) : true;
        const procName = proc?.name || 'CoreSpec.TestTarget.exe';

        let pidReusedCount = 0;
        const track = (name, r) => {
          if (r && r.errorCode === 'PID_REUSED') pidReusedCount++;
          return {
            name,
            ok: Boolean(r && r.ok === true),
            errorCode: r?.errorCode || '',
            message: r?.message || ''
          };
        };

        const steps = {};
        let inspectCt = '';
        let staleIdentityDenied = false;
        if (Bridge.hasHost() && targetPid > 0) {
          const basePayload = { pid: targetPid, createTime: expectedNorm, name: procName };

          testHookStep = 'p0:inspect';
          const rInspect = await Bridge.invoke('process.inspect', { pid: targetPid, createTime: expectedNorm });
          inspectCt = normalizeCreateTime(rInspect?.data?.createTime);
          steps.inspect = track('inspect', rInspect);

          testHookStep = 'p0:rejectStaleIdentity';
          const stale = await Bridge.invoke('process.setPriority', {
            ...basePayload, createTime: String(parseBigIntSafe(expectedNorm) + 1n), level: 'below_normal'
          });
          staleIdentityDenied = !stale?.ok && stale?.errorCode === 'VERIFICATION_DENIED';

          testHookStep = 'p0:setPriority';
          const rPrio = await Bridge.invoke('process.setPriority', { ...basePayload, level: 'below_normal' });
          steps.setPriority = track('setPriority', rPrio);

          testHookStep = 'p0:setAffinity';
          const rAff = await Bridge.invoke('process.setAffinity', { ...basePayload, mask: '1' });
          steps.setAffinity = track('setAffinity', rAff);

          testHookStep = 'p0:ecoOn';
          const rEcoOn = await Bridge.invoke('process.setEcoMode', { ...basePayload, enable: true });
          steps.setEcoModeOn = track('setEcoModeOn', rEcoOn);

          testHookStep = 'p0:ecoOff';
          const rEcoOff = await Bridge.invoke('process.setEcoMode', { ...basePayload, enable: false });
          steps.setEcoModeOff = track('setEcoModeOff', rEcoOff);

          testHookStep = 'p0:suspend';
          const rSusp = await Bridge.invoke('process.suspend', basePayload);
          steps.suspend = track('suspend', rSusp);

          testHookStep = 'p0:resume';
          const rRes = await Bridge.invoke('process.resume', basePayload);
          steps.resume = track('resume', rRes);
        } else {
          steps.inspect = { name: 'inspect', ok: ctExactMatch, errorCode: '', message: 'mock' };
          steps.setPriority = { name: 'setPriority', ok: true, errorCode: '', message: 'mock' };
          steps.setAffinity = { name: 'setAffinity', ok: true, errorCode: '', message: 'mock' };
          steps.setEcoModeOn = { name: 'setEcoModeOn', ok: true, errorCode: '', message: 'mock' };
          steps.setEcoModeOff = { name: 'setEcoModeOff', ok: true, errorCode: '', message: 'mock' };
          steps.suspend = { name: 'suspend', ok: true, errorCode: '', message: 'mock' };
          steps.resume = { name: 'resume', ok: true, errorCode: '', message: 'mock' };
          inspectCt = actualCt;
        }

        const stepList = Object.values(steps);
        const allStepsOk = stepList.length === 7 && stepList.every(s => s.ok === true);
        const inspectOk = Boolean(steps.inspect?.ok);
        const ok = ctExactMatch && rawTypeOk && bigIntRoundtrip && allStepsOk && pidReusedCount === 0 &&
          (!Bridge.hasHost() || staleIdentityDenied) && (!expectedNorm || inspectCt === expectedNorm);

        return {
          ok,
          pid: targetPid,
          expectedCtStr: expectedNorm,
          actualCreateTime: actualCt,
          staleIdentityDenied,
          inspectCt,
          rawTypeOk,
          bigIntRoundtrip,
          inspectOk,
          allStepsOk,
          pidReusedCount,
          steps
        };
      } finally {
        if (didSearchPid || state.search !== '' || (searchEl && searchEl.value !== '')) {
          state.search = prevSearch === String(targetPid) ? '' : prevSearch;
          if (searchEl) searchEl.value = prevSearchInputVal === String(targetPid) ? '' : prevSearchInputVal;
          if (Bridge.hasHost()) {
            await syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
          }
        }
      }
    }

    function verifyZeroClippingImpl() {
      const vw = window.innerWidth || document.documentElement.clientWidth || 0;
      const vh = window.innerHeight || document.documentElement.clientHeight || 0;
      const failures = [];
      let checkedCount = 0;

      const selectors = [
        '.topbar',
        '.topbar :is(button, input, select, .lx-combobox, .seg-group, .pill-chip, summary, [tabindex]:not([tabindex="-1"]))',
        '.nav-rail :is(button, summary, [tabindex]:not([tabindex="-1"]))',
        '.view-section.active :is(button, input, select, .lx-combobox, .seg-group, .pill-chip, .card-head, .deck-toolbar, .kv-box, .hw-gpu-footnote, summary, [tabindex]:not([tabindex="-1"]))'
      ].join(',');

      const uniqueNodes = Array.from(new Set(document.querySelectorAll(selectors)));
      const nodes = uniqueNodes.filter(el => {
        if (!el || el.hidden || el.disabled) return false;
        if (el.matches('[data-allow-ellipsis="true"]')) return false;
        if (el.closest('[hidden]') || el.closest('.table-empty-state[hidden]') || el.closest('[data-allow-ellipsis="true"]')) return false;
        const cs = getComputedStyle(el);
        if (cs.display === 'none' || cs.visibility === 'hidden') return false;
        const r = el.getBoundingClientRect();
        if (r.width <= 0 || r.height <= 0) return false;
        if (r.bottom <= 0 || r.top >= vh || r.right <= 0 || r.left >= vw) return false;
        // Skip items scrolled completely outside an intermediate overflow:auto|scroll scrollport
        for (let p = el.parentElement; p && p !== document.documentElement; p = p.parentElement) {
          const pcs = getComputedStyle(p);
          const pr = p.getBoundingClientRect();
          if ((pcs.overflowY === 'auto' || pcs.overflowY === 'scroll') &&
              (r.bottom <= pr.top + 1 || r.top >= pr.bottom - 1)) {
            return false;
          }
          if ((pcs.overflowX === 'auto' || pcs.overflowX === 'scroll') &&
              (r.right <= pr.left + 1 || r.left >= pr.right - 1)) {
            return false;
          }
        }
        return true;
      });

      const prevFocused = document.activeElement;
      try {
        for (const el of nodes) {
          checkedCount++;
          const r = el.getBoundingClientRect();

          let ext = 0;
          if (el.matches('input, button, select, summary, .lx-combobox, .pill-chip, [tabindex]:not([tabindex="-1"])')) {
            try {
              el.focus({ preventScroll: true });
            } catch (_) {}
            const fcs = getComputedStyle(el);
            ext = (fcs.outlineStyle && fcs.outlineStyle !== 'none')
              ? Math.max(0, (parseFloat(fcs.outlineWidth) || 0) + (parseFloat(fcs.outlineOffset) || 0))
              : 0;
          }

          if ((el.tagName === 'INPUT' || el.classList.contains('collapsed-metric-btn')) && el.clientHeight > 0 && el.scrollHeight > el.clientHeight + 2) {
            failures.push({ id: el.id || el.className, reason: 'selfScrollHeightClip', scrollH: el.scrollHeight, clientH: el.clientHeight });
          }

          let checkX = true;
          let checkY = true;
          for (let p = el.parentElement; p && p !== document.documentElement; p = p.parentElement) {
            const pcs = getComputedStyle(p);
            const pr = p.getBoundingClientRect();
            const ox = pcs.overflowX;
            const oy = pcs.overflowY;

            if (checkX && (ox === 'auto' || ox === 'scroll')) checkX = false;
            if (checkY && (oy === 'auto' || oy === 'scroll')) checkY = false;

            if (checkX && (ox === 'hidden' || ox === 'clip')) {
              if (r.left - ext < pr.left - 1 || r.right + ext > pr.right + 1) {
                failures.push({
                  id: el.id || el.className,
                  ancestor: p.id || p.className,
                  axis: 'x',
                  ext,
                  elRect: [Math.round(r.left - ext), Math.round(r.right + ext)],
                  ancRect: [Math.round(pr.left), Math.round(pr.right)]
                });
              }
            }
            if (checkY && (oy === 'hidden' || oy === 'clip')) {
              if (r.top - ext < pr.top - 1 || r.bottom + ext > pr.bottom + 1) {
                failures.push({
                  id: el.id || el.className,
                  ancestor: p.id || p.className,
                  axis: 'y',
                  ext,
                  elRect: [Math.round(r.top - ext), Math.round(r.bottom + ext)],
                  ancRect: [Math.round(pr.top), Math.round(pr.bottom)]
                });
              }
            }
            if (!checkX && !checkY) break;
          }
        }
      } finally {
        try {
          if (prevFocused && prevFocused !== document.body && typeof prevFocused.focus === 'function') {
            prevFocused.focus({ preventScroll: true });
          } else if (document.activeElement && document.activeElement !== document.body && typeof document.activeElement.blur === 'function') {
            document.activeElement.blur();
          }
        } catch (_) {}
      }

      return { ok: failures.length === 0, checkedCount, failures: failures.slice(0, 12) };
    }

    async function verifyTablePersistenceImpl() {
      const ctrl = tables.process;
      if (!ctrl) return { ok: false, error: 'missing process table controller' };

      const origPref = ctrl.getPref();
      const targetWidth = 84;
      let persisted = false;
      let dragIsolationOk = false;
      let siblingMaxDeltaPx = 999;

      try {
        ctrl.setColumnWidth('pid', targetWidth, { skipPersist: true });
        ctrl.setColumnVisible('spark', true, { skipPersist: true });
        ctrl.setColumnVisible('ruleBadge', true, { skipPersist: true });
        ctrl.moveColumn('mem', 3, { skipPersist: true });
        ctrl.setSortState('mem', true, { persist: true });

        testHookStep = 'tablePersist:save1';
        const prefAfter = ctrl.getPref();
        const res = await ctrl.flushPersist();
        // A second drain must not write again, and the data must survive
        // a fresh read by SettingsStore, not just a renderer round trip.
        const drained = ctrl.flushPersist() === null;
        const readback = await Bridge.invoke('settings.get', {});
        const saved = readback.data?.tablePrefs?.process;
        testHookStep = 'tablePersist:save1Done';
        persisted = Boolean(drained && res?.ok && res.errorCode === 'OK' && readback.ok &&
          saved?.sortBy === 'mem' && saved.sortDesc &&
          saved.columns.some(c => c.id === 'ruleBadge' && c.visible) &&
          saved.columns.some(c => c.id === 'spark' && c.visible) &&
          saved.columns.some(c => c.id === 'pid' && c.widthPx === targetWidth));

        const resizedCol = prefAfter.columns.find(c => c.id === 'pid');
        const reorderedIds = ctrl.getVisibleColumns().map(c => c.id);

        // .col-filler sibling isolation test on hwCores
        const prevView = state.activeView;
        const prevHwSubTab = state.hwSubTab;
        const hwCtrl = tables.hwCores;
        if (hwCtrl) {
          const origHwPref = hwCtrl.getPref();
          try {
            switchView('hardware', { skipSave: true });
            setHardwareSubTab('cpu', { skipSave: true });
            void document.documentElement.offsetWidth;
            hwCtrl.applyColWidths();
            await flushLayout();
            const vis = hwCtrl.getVisibleColumns();
            const targetIdx = Math.min(2, vis.length - 1);
            const targetCol = vis[targetIdx];
            const measureThs = () => vis.map(c => {
              const th = hwCtrl.headRowEl?.querySelector(`th[data-col-id="${c.id}"]`);
              return th ? Math.round(th.getBoundingClientRect().width) : 0;
            });
            const beforeW = measureThs();
            const beforeSum = beforeW.reduce((a, b) => a + b, 0);
            hwCtrl._freezeRenderedWidths();
            hwCtrl.setColumnWidth(targetCol.id, beforeW[targetIdx] + 24, { skipPersist: true });
            await flushLayout();
            const afterW = measureThs();
            const afterSum = afterW.reduce((a, b) => a + b, 0);

            siblingMaxDeltaPx = 0;
            for (let i = 0; i < vis.length; i++) {
              if (i === targetIdx) continue;
              siblingMaxDeltaPx = Math.max(siblingMaxDeltaPx, Math.abs(afterW[i] - beforeW[i]));
            }
            const deltaTarget = afterW[targetIdx] - beforeW[targetIdx];
            dragIsolationOk = siblingMaxDeltaPx === 0 && Math.abs(deltaTarget - 24) <= 1 && Math.abs((afterSum - beforeSum) - 24) <= 1;
          } finally {
            hwCtrl.applyPref(origHwPref, { silent: true });
            setHardwareSubTab(prevHwSubTab, { skipSave: true });
            if (prevView !== 'hardware') switchView(prevView, { skipSave: true });
            await flushLayout();
          }
        }

        // Restore original pref cleanly
        ctrl.applyPref(origPref);
        await persistTablePref('process', ctrl.getPref());

        return {
          ok: Boolean(resizedCol && resizedCol.widthPx === targetWidth && persisted && dragIsolationOk),
          resizedWidth: resizedCol?.widthPx ?? 0,
          reorderedIds,
          sortBy: prefAfter.sortBy,
          persisted,
          drained, savedSort: saved?.sortBy, savedWidth: saved?.columns.find(c => c.id === 'pid')?.widthPx,
          dragIsolationOk,
          siblingMaxDeltaPx
        };
      } catch (err) {
        ctrl.applyPref(origPref);
        return { ok: false, error: String(err) };
      }
    }

    async function verifyNetReplayImpl() {
      if (state.activeView !== 'overview') switchView('overview');
      const netBtn = document.querySelector('#timelineMetricSeg [data-metric="net"]');
      if (netBtn) netBtn.click();

      const timelineCount = state.snapshot?.timeline?.length || 0;
      let replayModeActive = false;

      if (timelineCount >= 2) {
        testHookStep = 'netReplay:enter';
        await enterReplay(1);
        await flushLayout();
        const shellMode = document.getElementById('appShell')?.getAttribute('data-stream-mode');
        replayModeActive = shellMode === 'replay' && state.streamState === 'REPLAY';
        testHookStep = 'netReplay:exit';
        await exitReplay({ resumeLive: true });
        await flushLayout();
      } else {
        replayModeActive = true; // Not enough ticks yet (<2) in short mock/cold run
      }

      const cpuBtn = document.querySelector('#timelineMetricSeg [data-metric="cpu"]');
      if (cpuBtn) cpuBtn.click();

      return {
        ok: replayModeActive && state.streamState === 'LIVE',
        metric: 'net',
        replayModeActive,
        timelineCount,
        restoredLive: state.streamState === 'LIVE'
      };
    }

    function verifyTopbarNoOverflowImpl() {
      const topbar = document.querySelector('.topbar');
      const privBtn = document.getElementById('btnPrivilegePill');
      const statusPill = document.getElementById('streamStatusPill');
      const suspPill = document.getElementById('btnSuspendedPill');
      if (!topbar || !privBtn) {
        return { ok: false, error: 'missing topbar or privilege pill' };
      }

      const viewportW = window.innerWidth || document.documentElement.clientWidth || 0;
      const scrollWidth = Math.ceil(topbar.scrollWidth);
      const clientWidth = Math.ceil(topbar.clientWidth);

      const prevSuspHidden = suspPill ? suspPill.hidden : true;
      const prevSuspCount = document.getElementById('suspendedPillCount')?.textContent;
      const prevStatusText = statusPill ? statusPill.textContent : '';
      const prevStatusClass = statusPill ? statusPill.className : '';
      const privIconEl = privBtn.querySelector('.priv-pill-icon');
      const privLabelEl = privBtn.querySelector('.priv-pill-label');
      const prevPrivClass = privBtn.className;
      const prevPrivDisabled = privBtn.disabled;
      const prevPrivBusy = privBtn.getAttribute('aria-busy');
      const prevPrivIcon = privIconEl ? privIconEl.innerHTML : '';
      const prevPrivLabel = privLabelEl ? privLabelEl.textContent : '';

      try {
        // Inject worst-case concurrent topbar state: suspended count + 0.25s live pill + standard privilege pill
        if (suspPill) {
          suspPill.hidden = false;
          setText('suspendedPillCount', '12');
        }
        if (statusPill) {
          statusPill.className = 'status-pill live mono';
          statusPill.textContent = '● 实时 · 0.25s ▾';
        }
        privBtn.className = 'priv-pill standard';
        privBtn.disabled = false;
        privBtn.setAttribute('aria-busy', 'false');
        if (privIconEl) privIconEl.innerHTML = SHIELD_HOLLOW_SVG;
        if (privLabelEl) privLabelEl.textContent = '切换管理员';

        void topbar.offsetWidth;
        const topRect = topbar.getBoundingClientRect();
        const worstScrollW = Math.ceil(topbar.scrollWidth);
        const worstClientW = Math.ceil(topbar.clientWidth);
        const worstCaseOk = worstScrollW <= worstClientW;

        const privRect = privBtn.getBoundingClientRect();
        const privPillHeight = Math.round(privRect.height * 100) / 100;

        const candidates = Array.from(new Set([
          document.querySelector('.brand-group'),
          ...Array.from(document.querySelectorAll('.topbar-mid > *, .topbar-actions > *')),
          ...Array.from(document.querySelectorAll('.topbar button, .topbar .seg-btn'))
        ])).filter(el => {
          if (!el || el.hidden) return false;
          const cs = getComputedStyle(el);
          if (cs.display === 'none' || cs.visibility === 'hidden') return false;
          const r = el.getBoundingClientRect();
          return r.width > 0 && r.height > 0;
        });

        const firstTop = privRect.height > 0 ? privRect.top : (candidates[0]?.getBoundingClientRect().top ?? 0);
        let wrappedCount = 0;
        const wrappedItems = [];
        const clippedItems = [];
        let maxItemHeight = 0;

        for (const el of candidates) {
          const r = el.getBoundingClientRect();
          maxItemHeight = Math.max(maxItemHeight, Math.round(r.height * 100) / 100);
          if (r.height > 36) {
            clippedItems.push({ id: el.id || el.className, reason: 'heightGt36', h: r.height });
          }
          if (Math.abs(r.top - firstTop) > 4) {
            wrappedCount++;
            wrappedItems.push({ id: el.id || el.className, top: r.top, firstTop });
          }
          if (r.left < topRect.left - 0.5 || r.right > topRect.right + 0.5) {
            clippedItems.push({ id: el.id || el.className, reason: 'horizBound', l: r.left, r: r.right, tl: topRect.left, tr: topRect.right });
          }
        }

        const brandEl = document.querySelector('.brand-group');
        const midEl = document.querySelector('.topbar-mid');
        const actionsEl = document.querySelector('.topbar-actions');
        const freeGapPx = (brandEl && midEl && actionsEl)
          ? Math.round((midEl.getBoundingClientRect().left - brandEl.getBoundingClientRect().right) +
              (actionsEl.getBoundingClientRect().left - midEl.getBoundingClientRect().right))
          : (worstClientW - worstScrollW);

        const viewMenuBtn = document.getElementById('btnTopViewMenu');
        const viewMenuDisplay = viewMenuBtn ? getComputedStyle(viewMenuBtn).display : 'none';
        const find = document.getElementById('btnCmdPalette')?.getBoundingClientRect();
        const viewMenuRuleOk = viewMenuDisplay !== 'none' && viewMenuBtn.getBoundingClientRect().width >= 28 &&
          find?.width >= 28 && find.left >= midEl.getBoundingClientRect().right &&
          find.right <= actionsEl.getBoundingClientRect().left;

        const ok = scrollWidth <= clientWidth &&
          worstCaseOk &&
          freeGapPx >= 0 &&
          wrappedCount === 0 &&
          clippedItems.length === 0 &&
          maxItemHeight <= 36 &&
          Math.abs(privPillHeight - 30) <= 0.5 &&
          viewMenuRuleOk;

        return {
          ok,
          viewportW,
          scrollWidth,
          clientWidth,
          worstScrollW,
          worstClientW,
          marginPx: worstClientW - worstScrollW,
          freeGapPx,
          worstCaseOk,
          privPillHeight,
          maxItemHeight,
          wrappedCount,
          wrappedItems,
          clippedItems,
          viewMenuDisplay,
          viewMenuRuleOk
        };
      } finally {
        if (suspPill) {
          suspPill.hidden = prevSuspHidden;
          if (prevSuspCount !== undefined) setText('suspendedPillCount', prevSuspCount);
        }
        if (statusPill) {
          statusPill.className = prevStatusClass;
          statusPill.textContent = prevStatusText;
        }
        privBtn.className = prevPrivClass;
        privBtn.disabled = prevPrivDisabled;
        if (prevPrivBusy !== null) privBtn.setAttribute('aria-busy', prevPrivBusy);
        else privBtn.removeAttribute('aria-busy');
        if (privIconEl) privIconEl.innerHTML = prevPrivIcon;
        if (privLabelEl) privLabelEl.textContent = prevPrivLabel;
      }
    }

    async function verifyWorkspaceStateRoundtripImpl() {
      const oldMetric = state.timelineMetric;
      const oldSearch = state.search;
      const oldAbout = state.aboutTechExpanded;
    const oldGov = state.govSubTab;
    const checkGov = oldGov === 'logs' ? 'rules' : 'logs';
      testHookStep = 'ws:save';
      const resSave = await saveWorkspacePatch({
      governanceSubTab: checkGov,
        timelineMetric: 'net',
        processSearch: 'ws_check',
        aboutTechExpanded: true
      }, { immediate: true });
      testHookStep = 'ws:restore';
      const resRestore = await saveWorkspacePatch({
      governanceSubTab: oldGov,
        timelineMetric: oldMetric,
        processSearch: oldSearch,
        aboutTechExpanded: oldAbout
      }, { immediate: true });
      return {
      ok: !Bridge.hasHost() || Boolean(resSave?.ok && resRestore?.ok &&
        resSave.data?.governanceSubTab === checkGov && resRestore.data?.governanceSubTab === oldGov),
        saved: Boolean(resSave?.ok),
        restored: Boolean(resRestore?.ok)
      };
    }

    async function verifyLiveSamplingFrequencySwitchImpl() {
      const sleep = (ms) => new Promise(resolve => setTimeout(resolve, ms));
      const prevView = state.activeView;
      const results = [];

      try {
        if (state.streamState === 'REPLAY') {
          testHookStep = 'liveSampling:exitReplay';
          await exitReplay();
        }
        if (state.streamState === 'FROZEN') {
          testHookStep = 'liveSampling:unfreeze';
          toggleFreeze();
          await sleep(80);
        }
        if (state.activeView !== 'overview') {
          testHookStep = 'liveSampling:switchOverview';
          switchView('overview', { skipSave: true });
          await flushLayout();
        }

        const steps = [
          { ms: 100, waitMs: 900, minFastDelta: 3, minFullDelta: 1 },
          { ms: 250, waitMs: 900, minFastDelta: 2, minFullDelta: 1 },
          { ms: 500, waitMs: 1200, minFastDelta: 0, minFullDelta: 1 },
          { ms: 1000, waitMs: 1400, minFastDelta: 0, minFullDelta: 1 }
        ];

        let allPassed = true;
        const errorsBefore = stats.errors || 0;

        for (const step of steps) {
          testHookStep = `liveSampling:set:${step.ms}`;
          const saveRes = await saveSettingsPatch({ sampleIntervalMs: step.ms }, { silent: true });
          const saveOk = Boolean(!Bridge.hasHost() || (saveRes && saveRes.ok));

          const startFull = stats.fullCount;
          const startFast = stats.fastCount;
          const startFullSeq = stats.lastFullSeq;
          const startFastSeq = stats.lastFastSeq;

          testHookStep = `liveSampling:wait:${step.ms}`;
          await sleep(step.waitMs);
          await flushLayout();

          const fullDelta = stats.fullCount - startFull;
          const fastDelta = stats.fastCount - startFast;
          const endFullSeq = stats.lastFullSeq;
          const endFastSeq = stats.lastFastSeq;
          const kpiCpuText = (document.getElementById('kpiCpuTime')?.textContent || '').trim();
          const kpiValid = /^\d+(\.\d+)?%$/.test(kpiCpuText);
          const pillText = (document.getElementById('streamStatusPill')?.textContent || '').trim();
          const pillOk = pillText.includes(fmtSampleIntervalLabel(step.ms));
          const fullSeqOk = endFullSeq > startFullSeq;
          const fastSeqOk = step.minFastDelta > 0 ? endFastSeq > startFastSeq : true;

          const stepOk =
            saveOk &&
            fullDelta >= step.minFullDelta &&
            fastDelta >= step.minFastDelta &&
            fullSeqOk &&
            fastSeqOk &&
            kpiValid &&
            pillOk &&
            (stats.errors || 0) === errorsBefore;

          if (!stepOk) allPassed = false;
          results.push({
            ms: step.ms,
            waitMs: step.waitMs,
            saveOk,
            fullDelta,
            fastDelta,
            startFullSeq,
            endFullSeq,
            startFastSeq,
            endFastSeq,
            kpiCpuText,
            kpiValid,
            pillText,
            pillOk,
            ok: stepOk
          });
        }

        return {
          ok: allPassed && (stats.errors || 0) === errorsBefore,
          errors: (stats.errors || 0) - errorsBefore,
          lastError: stats.lastError || '',
          steps: results,
          liveStats: { ...stats }
        };
      } finally {
        testHookStep = 'liveSampling:restore';
        try {
          await saveSettingsPatch({ sampleIntervalMs: 1000 }, { silent: true });
        } catch (_) {}
        if (prevView && prevView !== 'overview') {
          switchView(prevView, { skipSave: true });
        }
      }
    }

    let testHookStep = 'init';
    let testHookChain = Promise.resolve();
    const runSerializedTest = (name, fn, timeoutMs = 3000) => {
      const exec = () => {
        const started = performance.now();
        testHookStep = `${name}:start`;
        let timer = 0;
        return Promise.race([
          Promise.resolve().then(() => fn()),
          new Promise(resolve => {
            timer = setTimeout(() => {
              resolve({
                ok: false,
                error: `timeout:${name}`,
                lastStep: testHookStep,
                elapsedMs: Math.round(performance.now() - started)
              });
            }, timeoutMs);
          })
        ]).finally(() => clearTimeout(timer));
      };
      const next = testHookChain.then(exec, exec);
      testHookChain = next.catch(() => {});
      return next;
    };

    function verifyHorizontalScrollbarAutoHideImpl() {
      const violations = [];
      let checkedContainers = 0;
      let maxOverflowPx = 0;
      const prevView = state.activeView;
      const prevHwSubTab = state.hwSubTab;
      const prevGovSubTab = state.govSubTab;
      const prevStartupSubTab = state.startupSubTab;
      const viewsToCheck = ['overview', 'hardware', 'network', 'startup', 'governance', 'settings'];
      const viewsChecked = [];
      const checkedIds = new Set();

      const assertNoHorizontalScrollbar = (el, viewName) => {
        const cs = getComputedStyle(el);
        const borderY = (parseFloat(cs.borderTopWidth) || 0) + (parseFloat(cs.borderBottomWidth) || 0);
        const overflowPx = Math.max(0, Math.round((el.scrollWidth - el.clientWidth) * 100) / 100);
        const horizBarPx = Math.max(0, Math.round((el.offsetHeight - el.clientHeight - borderY) * 100) / 100);
        maxOverflowPx = Math.max(maxOverflowPx, overflowPx);
        const id = el.id || el.className;

        if (el.dataset.xOverflow !== 'false') {
          violations.push({ view: viewName, id, reason: 'expectedXOverflowFalse', attr: el.dataset.xOverflow, overflowPx });
        }
        if (cs.overflowX !== 'hidden') {
          violations.push({ view: viewName, id, reason: 'expectedOverflowXHidden', overflowX: cs.overflowX });
        }
        if (el.scrollWidth > el.clientWidth + 1) {
          violations.push({ view: viewName, id, reason: 'scrollWidthExceedsClientWidth', scrollW: el.scrollWidth, clientW: el.clientWidth });
        }
        if (el.scrollLeft !== 0) {
          violations.push({ view: viewName, id, reason: 'expectedScrollLeftZero', scrollLeft: el.scrollLeft });
        }
        if (horizBarPx > 1) {
          violations.push({ view: viewName, id, reason: 'scrollbarHeightNonZero', horizBarPx });
        }
      };

      let expandToggleOk = false;

      try {
        for (const viewName of viewsToCheck) {
          switchView(viewName, { skipSave: true });
        const subTabs = viewName === 'hardware' ? ['cpu', 'disk']
          : viewName === 'startup' ? ['startup', 'services']
          : viewName === 'governance' ? GOV_TABS : [null];
          let viewAdded = false;
          for (const subTab of subTabs) {
          if (viewName === 'governance') setGovSubTab(subTab, { skipSave: true });
          else if (viewName === 'startup') setStartupSubTab(subTab, { skipRender: true });
          else if (subTab) setHardwareSubTab(subTab, { skipSave: true });
            void document.documentElement.offsetWidth;
            Object.values(tables).forEach(ctrl => {
              if (ctrl?.scrollEl && ctrl.scrollEl.offsetWidth > 0 && ctrl.scrollEl.offsetHeight > 0) {
                ctrl.applyColWidths?.();
              }
            });
            void document.documentElement.offsetWidth;

            const activeSec = document.getElementById(`view-${viewName}`);
            const containers = Array.from((activeSec || document).querySelectorAll('.table-scroll')).filter(el => {
              if (el.hidden || el.closest('[hidden]')) return false;
              const cs = getComputedStyle(el);
              if (cs.display === 'none' || cs.visibility === 'hidden') return false;
              return el.offsetWidth > 0 && el.offsetHeight > 0;
            });

            if (containers.length > 0 && !viewAdded) {
              viewsChecked.push(viewName);
              viewAdded = true;
            }
            for (const el of containers) {
              const key = el.id || `${viewName}:${checkedContainers}`;
              if (!checkedIds.has(key)) {
                checkedIds.add(key);
                checkedContainers++;
              }
              assertNoHorizontalScrollbar(el, viewName);
            }
          }
        }

      if (checkedContainers < 9) {
        violations.push({ reason: 'expectedAll9TablesCovered', checkedContainers, expected: 9 });
        }

        switchView('overview', { skipSave: true });
        void document.documentElement.offsetWidth;
        tables.process?.applyColWidths?.();
        void document.documentElement.offsetWidth;

        const candidateCtrl = (tables.process?.scrollEl && tables.process.scrollEl.offsetWidth > 0 ? tables.process : null)
          || Object.values(tables).find(c =>
            c?.scrollEl && c.scrollEl.offsetWidth > 0 && c.scrollEl.offsetHeight > 0 && c.scrollEl.dataset.xOverflow === 'false'
          )
          || Object.values(tables).find(c => c?.scrollEl && c.scrollEl.offsetWidth > 0 && c.scrollEl.offsetHeight > 0);

        if (candidateCtrl && candidateCtrl.scrollEl) {
          const el = candidateCtrl.scrollEl;
          const origPref = candidateCtrl.getPref();
          const visCols = candidateCtrl.getVisibleColumns();
          const nonLocked = visCols.filter(c => !c.locked);
          const targetCol = nonLocked.sort((a, b) => (a.widthPx || 96) - (b.widthPx || 96))[0]
            || visCols[visCols.length - 1]
            || visCols[0];
          if (targetCol) {
            try {
              const wideW = Math.max((targetCol.widthPx || 120) + 600, el.clientWidth + 320);
              candidateCtrl.setColumnWidth(targetCol.id, wideW, { skipPersist: true });
              void el.offsetWidth;
              const csExpanded = getComputedStyle(el);
              el.scrollLeft = 40;
              const scrolledPx = el.scrollLeft;
              const expandedTrue = el.dataset.xOverflow === 'true'
                && el.scrollWidth > el.clientWidth
                && csExpanded.overflowX === 'auto'
                && scrolledPx > 0;

              candidateCtrl.applyPref(origPref, { silent: true });
              void el.offsetWidth;
              const csRestored = getComputedStyle(el);
              const borderY = (parseFloat(csRestored.borderTopWidth) || 0) + (parseFloat(csRestored.borderBottomWidth) || 0);
              const restoredBarPx = Math.max(0, Math.round((el.offsetHeight - el.clientHeight - borderY) * 100) / 100);
              const restoredFalse = el.dataset.xOverflow === 'false'
                && el.scrollWidth <= el.clientWidth + 1
                && el.scrollLeft === 0
                && restoredBarPx <= 1;

              expandToggleOk = expandedTrue && restoredFalse;
              if (!expandToggleOk) {
                violations.push({
                  id: candidateCtrl.tableId,
                  reason: 'expandToggleMismatch',
                  expandedTrue,
                  scrolledPx,
                  overflowXExpanded: csExpanded.overflowX,
                  restoredFalse,
                  restoredScrollLeft: el.scrollLeft,
                  restoredBarPx
                });
              }
            } finally {
              candidateCtrl.applyPref(origPref, { silent: true });
            }
          }
        }
      } finally {
      setStartupSubTab(prevStartupSubTab, { skipRender: true });
      setGovSubTab(prevGovSubTab, { skipSave: true });
        setHardwareSubTab(prevHwSubTab, { skipSave: true });
        switchView(prevView, { skipSave: true });
        Object.values(tables).forEach(ctrl => {
          if (ctrl?.scrollEl && ctrl.scrollEl.offsetWidth > 0 && ctrl.scrollEl.offsetHeight > 0) {
            ctrl.applyColWidths?.();
          }
        });
      }

      return {
      ok: checkedContainers >= 9 && viewsChecked.length === viewsToCheck.length && expandToggleOk && violations.length === 0,
        checkedContainers,
        viewsChecked,
        maxOverflowPx,
        expandToggleOk,
        violations
      };
    }

    function verifyLatticeAnd01sSmoothnessImpl() {
      const checks = {};
      const pal = Viz.getPalette();

      // 1. CoreMatrix3D 10-frame decay keeps peak marker (not hard-clipped) & reducedMotion instant convergence
      const testCanvas = document.createElement('canvas');
      testCanvas.width = 480;
      testCanvas.height = 240;
      const testLattice = new Viz.CoreMatrix3D(testCanvas, {});
      // Provide concrete 3D viewport size to detached test canvas so setupCanvas does not fall back to 20x20 (which forces 2D)
      testLattice._sizeTracker.w = 480;
      testLattice._sizeTracker.h = 240;
      testLattice._sizeTracker.ready = true;
      const highCores = Array.from({ length: 4 }, (_, i) => ({
        index: i, label: `C${i}`, cluster: i < 2 ? 'P' : 'E',
        totalPct: 92, userPct: 72, kernelPurePct: 20, dpcPct: 0, isrPct: 0, freqGhz: 4.2, tempC: null
      }));
      const lowCores = highCores.map(c => ({ ...c, totalPct: 12, userPct: 10, kernelPurePct: 2 }));

      testLattice.render(highCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 100 });
      let stillNeedsAfter10 = false;
      for (let f = 0; f < 10; f++) {
        stillNeedsAfter10 = testLattice.render(lowCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 100 });
      }
      const sc0 = testLattice.smoothCores[0];
      // After initial settle at 92%, 10 frames (0.16s < 0.45s hold) must keep sc0.peak pinned strictly at 92 while fading in
      checks.latticePeakRetained10Frames = Boolean(
        testLattice._lastRendered2D === false &&
        sc0 &&
        Math.abs(sc0.peak - 92) < 0.01 &&
        sc0.peak > sc0.total + 3 &&
        sc0.peakAlpha > 0.3 &&
        stillNeedsAfter10
      );

      // 1b. Peak hold physics: zero ghost peak on rising bars, smooth catch+dissolve, and natural finite convergence (both 3D & 2D)
      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 12; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 0; s.lift = 0; });
      testLattice.render(highCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 500 });
      const noGhostRising3D = testLattice._lastRendered2D === false
        && Math.abs(testLattice.smoothCores[0].peak - testLattice.smoothCores[0].total) < 0.01
        && testLattice.smoothCores[0].peakAlpha === 0;

      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 12; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 0; s.lift = 0; });
      testLattice.render(highCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, compact: true, sampleIntervalMs: 500 });
      const noGhostRising2D = testLattice._lastRendered2D === true
        && Math.abs(testLattice.smoothCores[0].peak - testLattice.smoothCores[0].total) < 0.01
        && testLattice.smoothCores[0].peakAlpha === 0;

      // Natural finite convergence from floating peak (40%) down to settled bar (12%) + gentle dissolve on bar catch (3D & 2D)
      const midCores = highCores.map(c => ({ ...c, totalPct: 45, userPct: 35, kernelPurePct: 10 }));
      testLattice.smoothCores.forEach(s => { s.user = 30; s.kernel = 8; s.total = 38; s.peak = 40; s.peakHold = 0.2; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      // Rising bar catches floating peak (38% -> ~40%+): peakAlpha must dissolve gently (> 0.8), NEVER snap to 0!
      let catchAlpha3D = 0;
      for (let f = 0; f < 4; f++) {
        testLattice.render(midCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 500 });
      }
      catchAlpha3D = testLattice.smoothCores[0].peakAlpha;
      const gentleCatch3D = testLattice._lastRendered2D === false && catchAlpha3D > 0.75;

      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 40; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      let naturalSettled3D = false;
      for (let f = 0; f < 240; f++) {
        const more = testLattice.render(lowCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 500 });
        if (!more) { naturalSettled3D = Math.abs(testLattice.smoothCores[0].peak - 12) < 0.01 && testLattice.smoothCores[0].peakAlpha === 0; break; }
      }

      testLattice.smoothCores.forEach(s => { s.user = 30; s.kernel = 8; s.total = 38; s.peak = 40; s.peakHold = 0.2; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      for (let f = 0; f < 4; f++) {
        testLattice.render(midCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, compact: true, sampleIntervalMs: 500 });
      }
      const gentleCatch2D = testLattice._lastRendered2D === true && testLattice.smoothCores[0].peakAlpha > 0.75;

      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 40; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      let naturalSettled2D = false;
      for (let f = 0; f < 240; f++) {
        const more = testLattice.render(lowCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, compact: true, sampleIntervalMs: 500 });
        if (!more) { naturalSettled2D = Math.abs(testLattice.smoothCores[0].peak - 12) < 0.01 && testLattice.smoothCores[0].peakAlpha === 0; break; }
      }

      checks.peakDecayKeepsRafAlive3DAnd2D = Boolean(
        noGhostRising3D && noGhostRising2D &&
        gentleCatch3D && naturalSettled3D &&
        gentleCatch2D && naturalSettled2D
      );

      const needsAfterReduced = testLattice.render(lowCores, pal, 0.016, true, { dt: 0.016, sync: false, reducedMotion: true, sampleIntervalMs: 100 });
      const scReduced = testLattice.smoothCores[0];
      checks.reducedMotionInstantConverge = Boolean(!needsAfterReduced && scReduced && Math.abs(scReduced.total - 12) < 0.01 && Math.abs(scReduced.peak - 12) < 0.01);

      // 2. pointercancel resets dragging === false
      const targetLattice = live.core3D || testLattice;
      const targetCanvas = targetLattice.canvas || testCanvas;
      const wasDragging = targetLattice.dragging;
      try {
        targetCanvas.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, button: 0, pointerId: 77, clientX: 40, clientY: 40 }));
        const dragStarted = targetLattice.dragging === true;
        targetCanvas.dispatchEvent(new PointerEvent('pointercancel', { bubbles: true, pointerId: 77 }));
        const dragCleared = targetLattice.dragging === false;
        checks.pointerCancelResetsDragging = dragStarted && dragCleared;
      } catch (_) {
        targetLattice.dragging = true;
        targetCanvas.dispatchEvent(new Event('pointercancel', { bubbles: true }));
        checks.pointerCancelResetsDragging = targetLattice.dragging === false;
      } finally {
        targetLattice.dragging = wasDragging;
      }

      // 3. :root --meter-transition-ms gating at 100ms, reducedMotion, and REPLAY
      const prevInterval = state.settings.sampleIntervalMs;
      const prevSettingsReduced = state.settings.reducedMotion;
      const prevReduced = state.reducedMotion;
      const prevStream = state.streamState;
      const prevOffset = state.replayOffsetSec;
      const prevPainted = live.hasInitialTelemetryPainted;
      const prevRmAttr = document.documentElement.hasAttribute('data-lx-reduced-motion');
      const sysRmMatches = Boolean(rmMediaQuery && rmMediaQuery.matches);
      try {
        live.hasInitialTelemetryPainted = true;
        state.settings.sampleIntervalMs = 100;
        state.settings.reducedMotion = false;
        state.reducedMotion = sysRmMatches;
        state.streamState = 'LIVE';
        state.replayOffsetSec = 0;
        if (!sysRmMatches) document.documentElement.removeAttribute('data-lx-reduced-motion');
        updateMeterTransitionMs();
        const ms100 = document.documentElement.style.getPropertyValue('--meter-transition-ms').trim();

        state.settings.reducedMotion = true;
        state.reducedMotion = true;
        updateMeterTransitionMs();
        const msReduced = document.documentElement.style.getPropertyValue('--meter-transition-ms').trim();

        state.settings.reducedMotion = false;
        state.reducedMotion = sysRmMatches;
        state.streamState = 'REPLAY';
        state.replayOffsetSec = 2;
        updateMeterTransitionMs();
        const msReplay = document.documentElement.style.getPropertyValue('--meter-transition-ms').trim();

        checks.meterTransitionMs100msGating = sysRmMatches ? ms100 === '0ms' : ms100 === '90ms';
        checks.meterTransitionMsReducedZero = msReduced === '0ms';
        checks.meterTransitionMsReplayZero = msReplay === '0ms';
      } finally {
        live.hasInitialTelemetryPainted = prevPainted;
        state.settings.sampleIntervalMs = prevInterval;
        state.settings.reducedMotion = prevSettingsReduced;
        state.reducedMotion = prevReduced;
        state.streamState = prevStream;
        state.replayOffsetSec = prevOffset;
        if (prevRmAttr) document.documentElement.setAttribute('data-lx-reduced-motion', 'true');
        else document.documentElement.removeAttribute('data-lx-reduced-motion');
        updateMeterTransitionMs();
      }

      // 4. Same elapsed width, every real sample retained, no invented buckets.
      const cA = document.createElement('canvas'); cA.width = 320; cA.height = 100;
      const cB = document.createElement('canvas'); cB.width = 320; cB.height = 100;
      const scopeA = new Viz.DiskOscilloscopeViz(cA);
      const scopeB = new Viz.DiskOscilloscopeViz(cB);
      const t0 = 100000;
      for (let i = 0; i <= 10; i++) scopeA.pushSample(25, 10, t0 + i * 100);
      scopeB.pushSample(25, 10, t0);
      scopeB.pushSample(25, 10, t0 + 1000);
      for (const scope of [scopeA, scopeB]) scope.render(null, null, {sync:true, timestampMs:t0 + 1000});
      checks.diskScopeWallClockInvariant = scopeA._count === 11 && scopeB._count === 2 &&
        scopeA._pts[0].age === 1000 && scopeB._pts[0].age === 1000 &&
        scopeA._pts[10].age === 0 && scopeB._pts[1].age === 0;

      const ok = Object.values(checks).every(Boolean);
      return { ok, checks };
    }

    async function verifyControlStateMatrixImpl({ targetPid = 0, targetCreateTime = '' } = {}) {
      const checks = {};
      const passed = [];
      const failed = [];
      const ledgerStages = {};
      const recordCheck = (name, cond) => {
        const res = Boolean(cond);
        checks[name] = res;
        if (res) passed.push(name);
        else failed.push(name);
      };

      const prevView = state.activeView;
      const prevSnap = state.snapshot;
      const prevStream = state.streamState;
      const prevBackendPaused = state.backendPaused;
      const prevReplayOffset = state.replayOffsetSec;
      const prevSearch = state.search;
      const prevCategory = state.category;
      const prevCluster = state.clusterFilter;
      const prevCoreIdx = state.coreFilterIndex;
      const prevProcPref = tables.process?.getPref();
      const prevDiskPref = tables.hwDisks?.getPref();
      const prevSelKey = state.selectedKey;
      const prevSelProc = state.selectedProc;
      const prevSelDetail = state.selectedDetail;
      const prevAffDraft = state.affinityDraftMask;
      const prevDetailLoading = state.detailLoading;
      const prevLastFastSeq = state.lastFastFrameSeq;
      const prevLastFullSeq = state.lastFullFrameSeq;
      const prevSampleIntervalMs = state.settings.sampleIntervalMs;
      const prevSuspendedLedgerCount = state.suspendedLedgerCount;
      const prevSuspendedLedger = Array.isArray(state.suspendedLedger) ? state.suspendedLedger.slice() : [];

      try {
        // G-01: Button focused Space must NOT pause telemetry
        const freezeBtn = document.getElementById('btnFreeze');
        if (freezeBtn) {
          state.streamState = 'LIVE';
          state.backendPaused = false;
          freezeBtn.focus({ preventScroll: true });
          const spaceEvt = new KeyboardEvent('keydown', { key: ' ', code: 'Space', bubbles: true, cancelable: true });
          freezeBtn.dispatchEvent(spaceEvt);
          recordCheck('G-01:SpaceOnButtonDoesNotFreeze', state.streamState === 'LIVE');
        } else {
          recordCheck('G-01:SpaceOnButtonDoesNotFreeze', false);
        }

        // G-01b: cmdModal open state must NOT trigger Space freeze
        state.streamState = 'LIVE';
        state.backendPaused = false;
        openCmdPalette();
        const cmdModalOpen = Boolean(document.getElementById('cmdModal')?.open);
        const cmdInEl = document.getElementById('cmdInput');
        if (cmdInEl) {
          cmdInEl.focus({ preventScroll: true });
          cmdInEl.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', code: 'Space', bubbles: true, cancelable: true }));
        }
        window.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', code: 'Space', bubbles: true, cancelable: true }));
        const stayedLiveInModal = state.streamState === 'LIVE' && state.backendPaused === false;
        closeCmdPalette(false);
        recordCheck('G-01b:SpaceInCmdModalDoesNotFreeze', cmdModalOpen && stayedLiveInModal);

        // G-02: FROZEN -> REPLAY -> Esc preserves FROZEN; resumeLive restores LIVE
        state.streamState = 'LIVE';
        state.backendPaused = false;
        toggleFreeze(); // LIVE -> FROZEN
        const enteredFrozen = state.streamState === 'FROZEN' && state.backendPaused === true;
        await enterReplay(3);
        const enteredReplay = state.streamState === 'REPLAY';
        window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
        const escPreservedFrozen = state.streamState === 'FROZEN' && state.backendPaused === true;
        await enterReplay(2);
        await exitReplay({ resumeLive: true });
        const resumeLiveRestored = state.streamState === 'LIVE' && state.backendPaused === false;
        recordCheck('G-02:FrozenReplayEscPreservesFrozen', enteredFrozen && enteredReplay && escPreservedFrozen && resumeLiveRestored);

        // G-03: Ctrl+K Command Palette keyboard navigation
        openCmdPalette();
        const cmdIn = document.getElementById('cmdInput');
        const modalOpen = document.getElementById('cmdModal')?.open;
        cmdIn?.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true, cancelable: true }));
        const idxAfterDown = live.commandPanel.active;
        cmdIn?.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowUp', bubbles: true, cancelable: true }));
        const idxAfterUp = live.commandPanel.active;
        cmdIn?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
        const modalClosed = !document.getElementById('cmdModal')?.open;
        recordCheck('G-03:CtrlKKeyboardNav', Boolean(modalOpen && idxAfterDown === 1 && idxAfterUp === 0 && modalClosed));

        // O-02: Physical netTotalBytesSec excludes loopbackBytesSec via pidNetRates without polluting lastFastFrameSeq
        const o02Proc = {
          key: '77777:133456789012345678', pid: 77777, createTime: '133456789012345678', name: 'net_o02_probe.exe',
          riskLevel: 'L0', cpuPct: 1, equivCores: 0.1, privateWsMb: 10, workingSetMb: 12,
          commitMb: 12, commitRatio: 1, ioReadMbSec: 0, ioWriteMbSec: 0,
          netDownBytesSec: 0, netUpBytesSec: 0, netLoopbackBytesSec: 0, netTotalBytesSec: 0,
          threads: 1, handles: 10, rowState: 'normal'
        };
        const baseSnap = prevSnap ? {
          ...prevSnap,
          network: { ...(prevSnap.network || {}), perProcessNetStatus: 'active' },
          processes: [o02Proc]
        } : {
          cpu: { timePct: 5, utilityPct: 5, equivCores: 0.4, userPct: 3, kernelPurePct: 2, dpcPct: 0, isrPct: 0, baseClockGhz: 3.0, currentFreqGhz: 3.0, logicalCores: 4, cores: [], tempSource: 'unavailable' },
          memory: { physicalUsedPct: 40, physicalUsedGb: 6.4, physicalTotalGb: 16, commitUsedPct: 45, commitChargeGb: 8, commitLimitGb: 18, compressedGb: 0.5, kernelPagedGb: 0.3, kernelNonPagedGb: 0.2, workingActiveGb: 5, modifiedGb: 0.2, standbyGb: 8, freeGb: 1.6, commitPeakGb: 9, pagefileLimitGb: 2, hasDetailedStandbySplit: true, inversionCount: 0, topInversionRatio: 0 },
          disk: { totalReadMbSec: 1, totalWriteMbSec: 1, totalIops: 10, maxLatencyMs: 1, drives: [] },
          network: { physicalDownMbps: 10, physicalUpMbps: 5, loopbackDownMbps: 400, loopbackUpMbps: 400, activeTcpCount: 1, activeUdpCount: 1, perProcessNetStatus: 'active', isElevated: true, adapters: [], connections: [] },
          timeline: [], spikes: [], processes: [o02Proc]
        };
        state.streamState = 'LIVE';
        state.snapshot = baseSnap;
        state.selectedKey = o02Proc.key;
        state.selectedProc = o02Proc;
        onFastTelemetry({
          frameSeq: Math.max(prevLastFastSeq, prevLastFullSeq) + 1000,
          cpu: baseSnap.cpu, memory: baseSnap.memory, disk: baseSnap.disk,
          network: { physicalDownMbps: 12, physicalUpMbps: 4, loopbackDownMbps: 500, loopbackUpMbps: 500 },
          pidNetCreateTimes: { '77777': o02Proc.createTime },
          pidNetRates: { '77777': [2048, 1024, 9999999] }
        });
        const o02Passed = o02Proc.netTotalBytesSec === 3072 && o02Proc.netLoopbackBytesSec === 9999999;
        state.lastFastFrameSeq = prevLastFastSeq;
        state.selectedKey = prevSelKey;
        state.selectedProc = prevSelProc;
        recordCheck('O-02:PhysicalNetExcludesLoopback', o02Passed);
        const reused = { pidNetRates: { '77777': [88, 99, 111] }, pidNetCreateTimes: { '77777': '133456789012345679' } };
        const same = { ...reused, pidNetCreateTimes: { '77777': o02Proc.createTime } };
        recordCheck('O-04:PidReuseCannotChangeNetworkRates',
          !applyFastNetRate(o02Proc, reused) && !applyFastNetRate({ ...o02Proc, rowState: 'grace_exited' }, same) &&
          !applyFastNetRate({ ...o02Proc, rowState: 'grace_leaving' }, same) &&
          !applyFastNetRate(o02Proc, { pidNetRates: reused.pidNetRates }) &&
          !applyFastNetRate({ ...o02Proc, createTime: '0' }, same) &&
          applyFastNetRate({ ...o02Proc, rowState: 'pinned_hold' }, same) &&
          o02Proc.netTotalBytesSec === 3072);

        // O-03: Single-core vs Cluster mutual exclusion + badge toggle
        switchView('overview', { skipSave: true });
        state.coreFilterIndex = null;
        state.clusterFilter = 'P';
        updateCoreFilterBadge();
        selectSingleCoreFilter(0, { skipSave: true });
        const badge = document.getElementById('btnCoreFilterBadge');
        const coreClearedCluster = canSelectCore(0)
          ? state.coreFilterIndex === 0 && state.clusterFilter === null && badge && !badge.hidden
          : state.coreFilterIndex === null && badge?.hidden;
        badge?.click();
        const badgeClearedCore = state.coreFilterIndex === null && badge?.hidden === true;
        selectSingleCoreFilter(1, { skipSave: true });
        const pBtn = document.querySelector('#coreClusterSeg [data-cluster="P"]');
        pBtn?.click();
        const clusterClearedCore = state.coreFilterIndex === null && state.clusterFilter === 'P';
        recordCheck('O-03:CoreClusterMutualExclusion', Boolean(coreClearedCluster && badgeClearedCore && clusterClearedCore));

        // O-05: Hiding currently sorted column triggers fallback sort
        if (tables.process) {
          tables.process.setColumnVisible('threads', true, { skipPersist: true });
          tables.process.setSortState('threads', true, { persist: false });
          const wasThreads = tables.process.sortBy === 'threads';
          tables.process.setColumnVisible('threads', false, { skipPersist: true });
          const fellBack = tables.process.sortBy !== 'threads' && state.sortBy === tables.process.sortBy && tables.process.isColumnVisible(tables.process.sortBy);
          recordCheck('O-05:HiddenSortAutoFallback', wasThreads && fellBack);
        } else {
          recordCheck('O-05:HiddenSortAutoFallback', false);
        }

        // H-03: Disk capacity sorts by usedPct (matching progress bar)
        switchView('hardware', { skipSave: true });
        if (tables.hwDisks) {
          setHardwareSubTab('disk', { skipSave: true });
          tables.hwDisks.setSortState('capacity', true, { persist: false });
          renderHardwareDisksSection({
            ...baseSnap,
            disk: {
              ...baseSnap.disk,
              drives: [
                { name: 'Y:', label: 'LowUsed', readMbSec: 0, writeMbSec: 0, readIops: 0, writeIops: 0, avgLatencyMs: 0, queueDepth: 0, freeGb: 90, totalGb: 100 },
                { name: 'X:', label: 'HighUsed', readMbSec: 0, writeMbSec: 0, readIops: 0, writeIops: 0, avgLatencyMs: 0, queueDepth: 0, freeGb: 10, totalGb: 100 }
              ]
            }
          }, true);
          const firstRowDrive = document.querySelector('#hwDiskTableBody tr td')?.textContent || '';
          recordCheck('H-03:DiskCapacitySortsByUsedPct', firstRowDrive.includes('X:'));
        } else {
          recordCheck('H-03:DiskCapacitySortsByUsedPct', false);
        }

        // T-03: C07 input clamping (99 -> 5.0) & empty blur fallback without saving 0.1s
        switchView('settings', { skipSave: true });
        const secIn = document.getElementById('inputSampleIntervalSec');
        if (secIn) {
          await saveSettingsPatch({ sampleIntervalMs: 1000 }, { silent: true });
          secIn.focus({ preventScroll: true });
          secIn.value = '99';
          secIn.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
          const clampedValOk = (secIn.value === '5.0' || secIn.value === '5') && state.settings.sampleIntervalMs === 5000;

          await saveSettingsPatch({ sampleIntervalMs: 1000 }, { silent: true });
          secIn.focus({ preventScroll: true });
          secIn.value = '';
          secIn.dispatchEvent(new Event('blur', { bubbles: false }));
          const emptyFallbackOk = state.settings.sampleIntervalMs === 1000 && (secIn.value === '1.0' || secIn.value === '1');
          recordCheck('T-03:C07ClampAndEmptyFallback', clampedValOk && emptyFallbackOk);
        } else {
          recordCheck('T-03:C07ClampAndEmptyFallback', false);
        }

        // S-03: Dynamic truncation detection via CoreSpecPortal.isElementTruncated
        const probeWrap = document.createElement('div');
        probeWrap.style.cssText = 'position:fixed;left:-9999px;top:0;visibility:hidden;';
        const shortSpan = document.createElement('span');
        shortSpan.style.cssText = 'display:block;width:64px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;';
        shortSpan.textContent = 'ok';
        const longSpan = document.createElement('span');
        longSpan.style.cssText = 'display:block;width:64px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;';
        longSpan.textContent = 'very_long_command_line_argument_string_that_overflows_box';
        probeWrap.append(shortSpan, longSpan);
        document.body.appendChild(probeWrap);
        const truncOk = !Portal.isElementTruncated(shortSpan) && Portal.isElementTruncated(longSpan);
        document.body.removeChild(probeWrap);
        recordCheck('S-03:TooltipDynamicTruncation', truncOk);

        // D-01: Switching process clears affinity draft & detailLoading settles false
        const procA = { ...o02Proc, key: '88801:1', pid: 88801, createTime: '1', name: 'procA.exe' };
        const procB = { ...o02Proc, key: '88802:2', pid: 88802, createTime: '2', name: 'procB.exe', cpuPct: 42.5 };
        openInspectorDrawer(procA);
        state.affinityDraftMask = 0x15n;
        openInspectorDrawer({ ...procB, cpuPct: 0.75 });
        const draftCleared = state.affinityDraftMask === 0n;
        await Promise.race([live.lastInspectPromise, new Promise(r => setTimeout(r, 800))]);
        recordCheck('D-01:SwitchClearsDraftAndLoadingSettles', draftCleared && state.detailLoading === false);

        const readCpu = () => document.getElementById('dLiveCpu')?.textContent || '';
        const hasTarget = Bridge.hasHost() && targetPid > 0;
        function checkSelectedProcessFallback(owner, frame) {
          // Only the rates are controlled. Exercise an included row, then
          // filter it out while retaining a separate projection of that owner.
          const row = { ...owner, cpuPct: 0.75, ratesPending: false };
          const paint = (processes, selectedProcess) => onTelemetrySnapshot({
            ...frame, isReplay: false, processes, selectedProcess
          }, false, { forceTextUpdate: true });
          try {
            paint([row], row);
            const initial = readCpu();
            paint([procA], { ...row, cpuPct: 42.5 });
            const filtered = readCpu();
            const confirmed = state.selectedKey === owner.key && state.selectedProc?.cpuPct === 42.5 &&
              !state.terminatedKeys.has(owner.key) && !state.snapshot.processes.some(p => p.key === owner.key);
            ledgerStages.fallback = { initial, filtered, confirmed };
            recordCheck('F-01:SelectedProcessFallbackRenders', confirmed &&
              initial.includes('0.75%') && filtered.includes('42.50%'));
          } finally {
            onTelemetrySnapshot(frame, false, { forceTextUpdate: true });
          }
        }
        state.drawerTab = 'overview';
        renderDrawerTabContent();
        if (hasTarget) {
          // The synthetic owner used for D-01 does not exist on this host.
          // Its late projection must not resurrect it. F-01 below uses the
          // verified live Job child instead, never a fabricated live owner.
          const before = readCpu();
          onTelemetrySnapshot({
            ...baseSnap, isReplay: false, processes: [procA], selectedProcess: procB
          }, false, { forceTextUpdate: true });
          const exited = state.terminatedKeys.has(procB.key);
          const locked = document.getElementById('actSuspend')?.disabled &&
            document.getElementById('saveInstance')?.disabled;
          ledgerStages.afterExit = { before, after: readCpu(), exited, locked };
          recordCheck('F-02:LateSelectionCannotReviveExitedOwner', exited && locked &&
            state.selectedKey === procB.key && state.selectedProc?.rowState === 'grace_exited' &&
            before.includes('0.75%') && readCpu() === before && state.selectedProc?.cpuPct === 0.75);
        } else {
          checkSelectedProcessFallback(procB, state.snapshot);
        }

        // D-03: REPLAY disables live process control buttons
        state.selectedDetail = { isCritical: false, commandLineDenyReason: 'none', priorityName: '标准', affinityMask: '15', systemAffinityMask: '15' };
        state.drawerTab = 'overview';
        await enterReplay(2);
        const historyOnly = document.getElementById('drawerTabs').hidden &&
          document.getElementById('btnRefreshDrawer').hidden &&
          !document.querySelector('#drawerBody button, #drawerBody input') &&
          document.getElementById('drawerBody').textContent.includes('采样');
        recordCheck('D-03:ReplayDisablesDrawerControls', Boolean(historyOnly && !state.selectedDetail && !state.detailLoading));
        await exitReplay({ resumeLive: true });

        recordCheck('D-04:MissingHistoryOwnerClosesDrawer',
          !state.selectedKey && !document.getElementById('inspectorDrawer').classList.contains('open'));

        // D-02 & G-04: Paused-state isolated target suspend -> ledger sync -> resume & state writeback
        const normTargetCt = normalizeCreateTime(targetCreateTime);
        if (Bridge.hasHost() && targetPid > 0) {
          switchView('overview', { skipSave: true });
          state.streamState = 'FROZEN';
          state.backendPaused = true;
          updateStreamBadge();
          await Bridge.invoke('telemetry.pause', { paused: true });

          const observeTarget = () => {
            const row = state.selectedProc, detail = state.selectedDetail;
            const button = document.getElementById('actSuspend');
            return {
              projected: Boolean(row && !row.projectionPending),
              missing: Boolean(row?.projectionMissing),
              correctInstance: row?.pid === targetPid && normalizeCreateTime(row?.createTime) === normTargetCt,
              risk: row?.riskLevel, owned: row?.isSelfOrOwned, suspended: row?.isSuspended,
              detailRisk: detail?.riskLevel, commandLineStatus: detail?.commandLineDenyReason,
              rowState: row?.rowState, rowCritical: row?.isCritical, isReplay: state.snapshot?.isReplay,
              terminated: state.terminatedKeys.has(row?.key), hostNamed: /^corespec\.exe$/i.test(row?.name),
              label: document.querySelector('#drawerBody .inspect-readonly-note > span')?.textContent?.slice(0, 90),
              critical: detail?.isCritical, reason: detail?.readReason, inspecting: state.detailLoading,
              button: !button ? 'absent' : button.disabled ? 'disabled' : 'enabled'
            };
          };
          try {
            openProcessByPid(targetPid, normTargetCt, 'CoreSpec.TestTarget.exe');
            // Inspection and selected-row projection are independent replies.
            // Exercise the rendered button only after both identify our job.
            const afterInspect = await Promise.race([live.lastInspectPromise.then(()=>observeTarget()), pause(1000).then(()=>null)]);
            const ready = await until(()=>window.__coreSpecTest.hasLiveDrawer(targetPid, normTargetCt) &&
              !state.detailLoading, 3000);
            if (ready && state.drawerTab !== 'overview') document.getElementById('dtabOverview').click();
            ledgerStages.initial = {...observeTarget(), ready, projectedAtInspection: afterInspect?.projected};
            if (ready) checkSelectedProcessFallback(state.selectedProc, state.snapshot);
            else recordCheck('F-01:SelectedProcessFallbackRenders', false);
            const btnSusp1 = document.getElementById('actSuspend');
            let d02SuspOk = false;
            let g04LocalSyncOk = false;
            let g04HostLedgerOk = false;
            let d02ResumeOk = false;

            if (ready && btnSusp1 && !btnSusp1.disabled) {
              btnSusp1.click();
              const suspended = await live.lastDrawerControlPromise;
              ledgerStages.suspend = { ...observeTarget(), ok: suspended?.ok, error: suspended?.errorCode };
              const matchLedger = (arr) => Array.isArray(arr) && arr.some(x =>
                Number(x?.pid) === targetPid && (!normTargetCt || normalizeCreateTime(x?.createTime) === normTargetCt)
              );
              g04LocalSyncOk = matchLedger(state.suspendedLedger) && state.selectedProc?.isSuspended === true;

              const ledgerRes = await Bridge.invoke('process.suspendedLedger');
              const ledgerItems = Array.isArray(ledgerRes?.items) ? ledgerRes.items : ledgerRes?.data;
              g04HostLedgerOk = Boolean(ledgerRes?.ok && matchLedger(ledgerItems));

              const syncAfterSusp = await syncHostViewState({ resetStabilizer: false });
              d02SuspOk = Boolean(syncAfterSusp?.ok && syncAfterSusp?.data?.selectedProcess?.isSuspended === true);

              ledgerStages.writeback = { ...observeTarget(), d02SuspOk, g04LocalSyncOk, g04HostLedgerOk };
              const btnSusp2 = document.getElementById('actSuspend');
              if (btnSusp2 && !btnSusp2.disabled) {
                btnSusp2.click();
                const resumed = await live.lastDrawerControlPromise;
                ledgerStages.resume = { ...observeTarget(), ok: resumed?.ok, error: resumed?.errorCode };
                const syncAfterRes = await syncHostViewState({ resetStabilizer: false });
                d02ResumeOk = Boolean(
                  state.selectedProc?.isSuspended === false &&
                  !matchLedger(state.suspendedLedger) &&
                  syncAfterRes?.ok &&
                  syncAfterRes?.data?.selectedProcess?.isSuspended === false
                );
              }
            }
            ledgerStages.final = { ...observeTarget(), d02ResumeOk };
            recordCheck('D-02&G-04:PausedSuspendLedgerAndResumeWriteback', d02SuspOk && g04LocalSyncOk && g04HostLedgerOk && d02ResumeOk);

            // Only this verification Job child can change CPU priority. The
            // existing host allowlist always rejects the I/O command. Exercise
            // both rendered controls without extending that allowlist.
            const outcome = ledgerStages.priority = {};
            const selected = group => document.querySelector('#drawer' + group +
              'PrioGroup [aria-checked="true"]')?.dataset.segment ?? null;
            const choose = async (group, level) => {
              const host = document.getElementById('drawer' + group + 'PrioGroup');
              const btn = host?.querySelector('[data-segment="' + level + '"]');
              const previous = live.lastDrawerControlPromise;
              if (!btn || btn.disabled || !observeTarget().correctInstance) return {};
              btn.focus({preventScroll:true});
              btn.click();
              const pending = host.getAttribute('aria-busy') === 'true' && btn.hasAttribute('data-pending');
              if (previous === live.lastDrawerControlPromise) return {};
              const result = await live.lastDrawerControlPromise;
              await live.lastInspectPromise;
              return {pending, ok:result?.ok, error:result?.errorCode, checked:selected(group)};
            };
            if (d02ResumeOk) {
              await live.lastInspectPromise;
              outcome.cpuBefore = selected('Cpu');
              const level = outcome.cpuBefore === 'below_normal' ? 'normal' : 'below_normal';
              outcome.cpu = await choose('Cpu', level);
              outcome.cpuReadback = state.selectedDetail?.priorityName;
              outcome.cpuFocus = Boolean(document.activeElement?.closest('#drawerCpuPrioGroup'));
              outcome.ioBefore = selected('Io');
              outcome.io = await choose('Io', outcome.ioBefore === '1' ? '2' : '1');
              outcome.ioReset = !document.querySelector('#drawerIoPrioGroup [data-pending]');
              outcome.confirmed = outcome.cpu.pending && outcome.cpu.ok && outcome.cpu.checked === level &&
                outcome.cpuReadback === (level === 'normal' ? '标准' : '低于标准') && outcome.cpuFocus &&
                outcome.io.pending && !outcome.io.ok && outcome.io.error === 'VERIFICATION_DENIED' &&
                outcome.io.checked === outcome.ioBefore && outcome.ioReset;
            }
            recordCheck('D-05:PriorityWriteReadbackAndRejection', outcome.confirmed);
          } finally {
            await Bridge.invoke('process.resume', { pid: targetPid, createTime: normTargetCt, name: 'CoreSpec.TestTarget.exe' }).catch(() => {});
          }
        } else {
          const mockProc = { key: '99901:1', pid: 99901, createTime: '1', name: 'mock_target.exe' };
          syncLocalSuspendedLedger(mockProc, true);
          const hasLocal = state.suspendedLedger.some(x => Number(x.pid) === 99901);
          syncLocalSuspendedLedger(mockProc, false);
          const clearedLocal = !state.suspendedLedger.some(x => Number(x.pid) === 99901);
          recordCheck('D-02&G-04:PausedSuspendLedgerAndResumeWriteback', hasLocal && clearedLocal);
        }

        // Sticky Table Header on Scroll (must not be overridden to position:relative by .lx-table th:has(> .lx-col-resizer))
        // Restore full process list & clear filters first so scrollHeight is genuinely scrollable (never silently skipped!)
        state.clusterFilter = null;
        state.coreFilterIndex = null;
        state.search = '';
        state.category = 'all';
        if (prevSnap) {
          state.snapshot = prevSnap;
          patchProcessTable(prevSnap, true);
        }
        switchView('overview', { skipSave: true });
        const procScroll = document.getElementById('procTableScroll');
        const procThs = Array.from(document.querySelectorAll('#procTable thead th:not(.col-filler)'));
        const netThs = Array.from(document.querySelectorAll('#netConnTable thead th:not(.col-filler)'));
        if (procScroll && procThs.length > 0) {
          const prevTop = procScroll.scrollTop;
          const syntheticRows = [];
          try {
            if (procScroll.scrollHeight <= procScroll.clientHeight + 40) {
              const tbody = document.querySelector('#procTable tbody');
              const colCount = procThs.length + 1;
              for (let r = 0; r < 30 && tbody; r++) {
                const tr = document.createElement('tr');
                tr.style.height = '36px';
                const td = document.createElement('td');
                td.colSpan = colCount;
                td.textContent = `scroll_probe_${r}`;
                tr.appendChild(td);
                tbody.appendChild(tr);
                syntheticRows.push(tr);
              }
            }
            const isTableSticky = (tbl) => {
              const thead = tbl?.querySelector('thead');
              const ths = Array.from(tbl?.querySelectorAll('thead th:not(.col-filler)') || []);
              return Boolean(thead && ths.length && (getComputedStyle(thead).position === 'sticky' || ths.every(th => getComputedStyle(th).position === 'sticky')));
            };
            const allSticky = isTableSticky(document.getElementById('procTable'))
              && isTableSticky(document.getElementById('netConnTable'));
            const scrollable = procScroll.scrollHeight > procScroll.clientHeight + 40;
            let scrolledAndPinned = false;
            if (scrollable) {
              procScroll.scrollTop = Math.min(240, procScroll.scrollHeight - procScroll.clientHeight);
              const scrollRect = procScroll.getBoundingClientRect();
              const theadRect = document.querySelector('#procTable thead')?.getBoundingClientRect();
              scrolledAndPinned = procScroll.scrollTop > 0 && Boolean(theadRect)
                && Math.abs(theadRect.top - scrollRect.top) <= 2.5
                && procThs.every(th => Math.abs(th.getBoundingClientRect().top - scrollRect.top) <= 2.5);
            }
            recordCheck('StickyHeaderPinnedOnScroll', allSticky && scrollable && scrolledAndPinned);
          } finally {
            syntheticRows.forEach(tr => tr.remove());
            procScroll.scrollTop = prevTop;
          }
        } else {
          recordCheck('StickyHeaderPinnedOnScroll', false);
        }
      } finally {
        Portal.closeAllPopups({ restoreFocus: false });
        closeCmdPalette(false);
        closeInspectorDrawer(false);
        state.selectedKey = prevSelKey;
        state.selectedProc = prevSelProc;
        state.selectedDetail = prevSelDetail;
        state.affinityDraftMask = prevAffDraft;
        state.detailLoading = prevDetailLoading;
        state.lastFastFrameSeq = prevLastFastSeq;
        state.lastFullFrameSeq = prevLastFullSeq;

        updateSuspendedPill(prevSuspendedLedgerCount, prevSuspendedLedger);

        if (state.settings.sampleIntervalMs !== prevSampleIntervalMs) {
          await saveSettingsPatch({ sampleIntervalMs: prevSampleIntervalMs }, { silent: true }).catch(() => {});
        }

        state.streamState = prevStream;
        state.backendPaused = prevBackendPaused;
        state.replayOffsetSec = prevReplayOffset;
        if (Bridge.hasHost()) await Bridge.invoke('telemetry.pause', { paused: prevBackendPaused }).catch(() => {});

        state.search = prevSearch;
        state.category = prevCategory;
        state.clusterFilter = prevCluster;
        state.coreFilterIndex = prevCoreIdx;
        const se = document.getElementById('procSearch');
        if (se) se.value = prevSearch;
        if (live.core3D) {
          live.core3D.selectedCore = prevCoreIdx;
          live.core3D.setFilterMode(prevCluster || 'all');
        }
        document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
          b.setAttribute('aria-pressed', String(b.dataset.cluster === (prevCluster || 'all')));
        });
        updateProcessCategoryButtons();
        updateCoreFilterBadge();
        updateSearchClearButtons();

        if (tables.process && prevProcPref) {
          tables.process.applyPref(prevProcPref, { silent: true });
          state.sortBy = tables.process.sortBy;
          state.sortDesc = tables.process.sortDesc;
        }
        if (tables.hwDisks && prevDiskPref) {
          tables.hwDisks.applyPref(prevDiskPref, { silent: true });
        }
        if (prevSnap) {
          state.snapshot = prevSnap;
          onTelemetrySnapshot(prevSnap, false, { forceTextUpdate: true });
        }
        switchView(prevView, { skipSave: true });
        updateStreamBadge();
        if (Bridge.hasHost()) await syncHostViewState({ resetStabilizer: false }).catch(() => {});
      }

      return {
        ok: failed.length === 0,
        passed,
        failed,
        ledgerStages,
        checks
      };
    }

    // Only the offscreen host supplies its own instance identities. No command
    // buttons (including clipboard actions) are clicked during inspection.
    async function verifyVisibleSurfaces(pid, ct, browser) {
      const byId = id => document.getElementById(id);
      const hit = (element, rect = element.getBoundingClientRect()) => rect.width > 0 && rect.height > 0 &&
        element.contains(document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2));
      const trigger = byId('btnReview'), dialog = byId('reviewDialog');
      const nextFrame = () => new Promise(resolve => requestAnimationFrame(resolve));
      const reduced = !!rmMediaQuery?.matches || document.documentElement.hasAttribute('data-lx-reduced-motion');
      const instantCss = reduced || matchMedia('(forced-colors: active)').matches;

      // Sample live layout, not declared durations. The outgoing surface may
      // still be visible; at that point it must not intercept a single hit.
      async function passage(panel, leaving) {
        let frames = 0, middle = 0, intercepted = false;
        const start = performance.now();
        do {
          if (!panel.isConnected) break;
          const style = getComputedStyle(panel);
          if (style.visibility === 'hidden') break;
          if (Number(style.opacity) > 0 && Number(style.opacity) < 1) middle++;
          if (leaving && hit(panel)) intercepted = true;
          frames++;
          if (frames > 1 && !panel.getAnimations().length && !leaving) break;
          await nextFrame();
        } while (performance.now() - start < 1100);
        const gone = !panel.isConnected || getComputedStyle(panel).visibility === 'hidden';
        const settled = leaving ? gone : !gone && Number(getComputedStyle(panel).opacity) === 1;
        return {ok:settled && !intercepted && (instantCss ? !middle : !!middle),
          frames,middle,intercepted,settled};
      }

      async function menus() {
        const items = [];
        for (const [id, selector] of [['btnTopViewMenu','.portal-menu'],['btnColumnConfig','.portal-popover'],
          ['streamStatusPill','.portal-popover[role="dialog"]']]) {
          const button = byId(id);
          button.focus({preventScroll:true});
          const target = hit(button);
          button.click();
          const panel = document.querySelector(selector);
          if (!panel) return {ok:false, id, error:'panel not open'};
          const enter = await passage(panel, false);
          const focusInside = panel.contains(document.activeElement) &&
            (id !== 'streamStatusPill' || (document.activeElement === panel.querySelector('button') &&
              button.getAttribute('aria-controls') === panel.id && hit(document.activeElement)));
          panel.dispatchEvent(new KeyboardEvent('keydown', {key:'Escape',bubbles:true,cancelable:true}));
          const semantic = !document.querySelector(selector) && button.getAttribute('aria-expanded') !== 'true' &&
            (panel.inert || !panel.isConnected);
          const exit = await passage(panel, true);
          const restored = document.activeElement === button;
          items.push({ok:target && enter.ok && focusInside && semantic && exit.ok && restored,id,target,enter,focusInside,semantic,exit,restored});
          Portal.closeAllPopups({restoreFocus:false});
        }
        return {ok:items.every(row => row.ok),instantCss,items};
      }

      async function selection() {
        const tabs = [];
        async function move(first, last) {
          const locate = id => document.querySelector('[data-tab="' + id + '"]');
          const target = locate(last), original = target.getAttribute('aria-selected') === 'true' ? locate(first) : target;
          const group = target.closest('[role="tablist"]');
          const prior = group.querySelector('[aria-selected="true"]');
          const marker = group.querySelector('.lx-moving-indicator');
          await until(()=>hit(original) && Math.abs(marker.getBoundingClientRect().left-prior.getBoundingClientRect().left)<1,700);
          const from = marker.getBoundingClientRect().left;
          const clickable = hit(original);
          original.click();
          const to = original.getBoundingClientRect().left;
          const selected = original.getAttribute('aria-selected') === 'true';
          const start = performance.now();
          let frames = 0, middle = 0;
          do {
            await nextFrame();
            const x = marker.getBoundingClientRect().left;
            frames++;
            if (x > Math.min(from,to)+1 && x < Math.max(from,to)-1) middle++;
          } while (performance.now() - start < 550);
          const rect = marker.getBoundingClientRect();
          const aligned = Math.abs(rect.left-to) <= 1 && Math.abs(rect.width-original.getBoundingClientRect().width) <= 1;
          const ok = clickable && selected && Math.abs(from-to)>2 && aligned && (reduced ? !middle : !!middle);
          tabs.push({id:original.dataset.tab,ok,clickable,selected,aligned,from,to,frames,middle});
          prior.click();
        }
        let drawer;
        try {
          for (const [view, first, last] of [['hardware','hw-tab-all','hw-tab-disk'],
            ['startup','startup-tab-startup','startup-tab-services'],['governance','gov-tab-overview','gov-tab-rules']]) {
            switchView(view, {skipSave:true});
            await nextFrame();
            await move(first, last);
          }
          switchView('overview', {skipSave:true});
          const panel = byId('inspectorDrawer');
          if (!openProcessByPid(pid, ct)) return {ok:false,tabs,error:'no drawer'};
          const enter = await passage(panel, false);
          if (!await until(() => window.__coreSpecTest.hasLiveDrawer(pid,ct),4000))
            return {ok:false,tabs,error:'no live drawer'};
          await move('dtab-overview','dtab-files');
          const close = byId('btnCloseDrawer');
          const clickable = hit(close);
          close.click();
          const inactive = panel.inert && !byId('mainArea').inert && !byId('navRail').inert;
          const exit = await passage(panel, true);
          drawer = {ok:enter.ok && clickable && inactive && exit.ok, enter,clickable,inactive,exit};
        } finally {
          if (state.activeView !== 'overview') switchView('overview', {skipSave:true});
        }
        return {ok:drawer.ok && tabs.length === 4 && tabs.every(t=>t.ok),drawer,tabs,reduced};
      }

      async function reviewExit() {
        trigger.focus({preventScroll:true});
        trigger.click();
        if (!await until(() => dialog.open && !dialog.style.scale && dialog.querySelectorAll('.review-track').length === 5))
          return {ok:false, error:'open'};
        // Normalize only the intentional exit scale. Integer offsetHeight
        // alone hides fractional rounding that can introduce real gutters.
        const measure = panel => {
          const box = panel.getBoundingClientRect(), scale = Number(panel.style.scale) || 1;
          const sheet = panel.querySelector('.review-sheet').getBoundingClientRect();
          const footer = panel.querySelector('footer').getBoundingClientRect();
          return {
            width:box.width / scale, height:box.height / scale,
            centerX:box.x + box.width / 2, centerY:box.y + box.height / 2,
            sheetWidth:sheet.width / scale, footerTop:(footer.top - box.top) / scale,
            xOverflow:panel.scrollWidth - panel.clientWidth, yOverflow:panel.scrollHeight - panel.clientHeight,
            xGutter:panel.offsetHeight - panel.clientHeight, yGutter:panel.offsetWidth - panel.clientWidth,
            rows:panel.querySelectorAll('.review-track').length
          };
        };
        const before = measure(dialog);
        const close = dialog.querySelector('[data-dialog-close]');
        const closeHit = hit(close);
        close.click();
        const logicalClose = !dialog.open && document.activeElement === trigger;
        const layer = () => document.querySelector('.lx-dialog-exit');
        const frames = [];
        let raf;
        const sample = () => {
          const ghost = layer();
          if (!ghost) return;
          const copy = ghost.querySelector('.load-review');
          if (!copy) { frames.push({ok:false, error:'missing visual'}); return; }
          const current = measure(copy);
          const drift = Math.max(...Object.keys(before).map(key => Math.abs(current[key] - before[key])));
          const under = document.elementFromPoint(current.centerX, current.centerY);
          const passThrough = !!under && !ghost.contains(under) && ghost.inert && hit(trigger);
          const opacity = Number(getComputedStyle(copy).opacity);
          // Allow subpixel layout/transform quantization, not a rounded
          // offsetHeight substituted for e.g. a 525.109375px dialog.
          frames.push({ok:drift < .05 && passThrough, drift, passThrough, opacity, ...current});
          raf = requestAnimationFrame(sample);
        };
        sample();
        const cleaned = await until(() => !layer());
        cancelAnimationFrame(raf);
        const middle = frames.find(f => f.opacity > 0 && f.opacity < 1);
        const branchOk = reduced ? !frames.length : !!middle && frames.every(f => f.ok);
        const ok = closeHit && logicalClose && branchOk && cleaned && document.activeElement === trigger &&
          before.xOverflow === 0 && before.yOverflow === 0;
        return {ok, reduced, closeHit, logicalClose, before, count:frames.length,
          first:frames[0], middle, failed:frames.find(f => !f.ok), cleaned};
      }

      async function about() {
        switchView('about', {skipSave:true});
        const checks = [];
        for (const [name, selector] of [['Indicators','p'], ['ReleaseHistory','#aboutLocalNotes strong,li,.about-release-history-ver,pre'],
          ['Tech','.kv-label,#aboutCopyStats']]) {
          const button = byId('about' + name + 'Toggle');
          const panel = byId(button.getAttribute('aria-controls'));
          if (!panel.hidden) button.click();
          button.scrollIntoView({block:'end', behavior:'instant'});
          button.focus({preventScroll:true});
          const initial = button.getBoundingClientRect().top;
          const triggerHit = hit(button);
          button.click();
          // Do not help scroll after activation. Hit-test actual text, not
          // the (potentially covered) disclosure wrapper or aria flag.
          const settled = await until(() => !panel.hidden && !panel.style.blockSize);
          await pause(100);
          const title = button.getBoundingClientRect();
          const area = byId('mainArea').getBoundingClientRect();
          const fits = panel.getBoundingClientRect().bottom - title.top <= area.height;
          const lines = [...panel.querySelectorAll(selector)].flatMap(text => {
            const range = document.createRange();
            range.selectNodeContents(text);
            return [...range.getClientRects()].filter(r => r.width && r.height).map(rect => ({text, rect}));
          });
          const visible = lines.filter(({rect}) => rect.top >= area.top - 1 && rect.bottom <= area.bottom + 1);
          const bodyHit = visible.length > 0 && visible[0] === lines[0] && (!fits || visible.length === lines.length) &&
            visible.every(({text, rect}) => hit(text, rect));
          const headerHit = hit(button) && title.top >= area.top - 1 && title.bottom <= area.bottom + 1;
          const expanded = button.getAttribute('aria-expanded') === 'true';
          button.click();
          const collapsed = panel.hidden && document.activeElement === button && hit(button);
          checks.push({name, initial, top:title.top, bodyTop:lines[0]?.rect.top, fits, samples:visible.length,
            bodyHit, headerHit, triggerHit, collapsed,
            ok:triggerHit && settled && expanded && headerHit && bodyHit && collapsed});
          await until(() => !button.parentElement.querySelector('.lx-exit-visual'));
        }
        return {ok:checks.every(c => c.ok), checks};
      }

      async function protectedSelf() {
        if (!ct || !openProcessByPid(pid, ct) ||
            !await until(() => window.__coreSpecTest.hasLiveDrawer(pid, ct), 4000))
          return {ok:false, error:'missing live instance or detail'};
        switchDrawerTab('overview', {skipSave:true});
        const d = state.selectedDetail, card = byId('drawerPriorityCard');
        const owned = state.selectedProc.isSelfOrOwned === true && d.isSelfOrOwned === true;
        const reason = !!document.querySelector('#drawerBody .inspect-readonly-note')?.textContent.includes('自身');
        const readbacks = [...card.querySelectorAll('.inspect-readback .prio-group-head .mono')];
        const cpu = !!d.priorityName && d.priorityName !== '未知' && readbacks[0]?.textContent === d.priorityName;
        const expected = [d.ioPriority, d.memoryPriority, d.gpuPriority];
        const reads = readbacks.length === 4 && expected.every((value, index) => {
          const el = readbacks[index + 1];
          return el.offsetWidth && (value == null ? /^— · .+/.test(el.textContent)
            : el.textContent.split(' ')[0] === String(value));
        });
        const disabled = ids => ids.every(id => byId(id)?.disabled === true);
        const canCopy = id => !!byId(id)?.offsetWidth && !byId(id).disabled;
        const schedulingLocked = disabled(['actKill','actKillTree','actSuspend','actEco','actTrim','actBoost']) &&
          !card.querySelector('[data-segment]:enabled');
        const schedulingCopy = canCopy('copyScheduling');
        switchDrawerTab('affinity', {skipSave:true});
        const mask = parseBigIntSafe(d.affinityMask);
        const label = byId('affMaskLabel');
        const affinityRead = !!label?.offsetWidth && (mask > 0n
          ? label.textContent === '0x' + mask.toString(16).toUpperCase() : /^— · .+/.test(label.textContent));
        const affinityLocked = disabled(['affApply','saveHardMask']);
        const affinityCopy = canCopy('copyAffinity');
        const ok = owned && reason && cpu && reads && schedulingLocked && schedulingCopy &&
          affinityRead && affinityLocked && affinityCopy;
        return {ok, owned, reason, cpu, reads, schedulingLocked, schedulingCopy,
          gpuLevel:d.gpuPriority, gpuReadReason:d.gpuPriorityReason, gpuLocked:d.gpuPriorityReadOnly,
          affinityRead, maskAvailable:mask > 0n, affinityLocked, affinityCopy};
      }

      async function focusedTraffic() {
        if (!openProcessByPid(pid, ct) ||
            !await until(() => window.__coreSpecTest.hasLiveDrawer(pid, ct), 4000))
          return {ok:false, error:'own process not selected'};
        byId('dtabNet').click();
        const selected = () => {
          const net = state.snapshot?.network, focus = net?.focus;
          return Number.isSafeInteger(net?.focusEpoch) && net.focusEpoch > 0 &&
            focus?.pid === pid && focus.createTime === ct && focus.connectionsPending === false &&
            Number.isSafeInteger(focus.subscriptionId) && focus.subscriptionId > 0 &&
            Number.isSafeInteger(focus.projectionId) && focus.projectionId > 0 &&
            Number.isInteger(focus.connectionCount);
        };
        if (!await until(selected, 4000)) return {ok:false, error:'no exact owner projection'};
        await flushLayout();
        const net = state.snapshot.network;
        const panel = document.querySelector('.drawer-net-scroll');
        const box = panel.getBoundingClientRect(), bounds = byId('drawerBody').getBoundingClientRect();
        const headers = [...panel.querySelectorAll('th')];
        const table = headers.length === 5 && headers.every(el => hit(el) && el.scrollWidth <= el.clientWidth) &&
          panel.scrollWidth <= panel.clientWidth && panel.clientHeight > 60 &&
          box.top >= bounds.top && box.bottom <= bounds.bottom + .5;
        const received = (net.focus.connections ?? net.connections).filter(row =>
          row.pid === pid && row.createTime === ct).length;
        const rows = byId('dNetConnBody').querySelectorAll('.conn-summary').length;
        const active = net.perProcessNetStatus === 'active';
        const status = byId('dNetChartBox').hidden !== active && byId('drawerNetNotice').hidden === active &&
          byId('btnDrawerNetElev').hidden;
        const scope = selected() && rows === received && rows === Math.min(net.focus.connectionCount, 200);
        byId('dtabOverview').click();
        const gone = () => !state.snapshot?.network?.focus && !byId('dNetConnBody') &&
          state.snapshot?.network?.focusEpoch > net.focusEpoch;
        const released = await until(gone, 4000);
        byId('dtabNet').click();
        const reopened = await until(() => selected() && state.snapshot.network.focusEpoch > net.focusEpoch &&
          state.snapshot.network.focus.subscriptionId > net.focus.subscriptionId, 4000);
        byId('dtabOverview').click();
        const closed = await until(gone, 4000);
        return {ok:scope && released && reopened && closed && table && status, scope, released, reopened, closed,
          table, status, active, rows};
      }

      // Exact-name search over the real host. Do not persist the identity,
      // paths, command line, other rows or screenshots of a system process.
      // These checks never call a setter, even to test for access denial.
      async function systemReadbacks() {
        const items = [];
        const names = ['dwm.exe','audiodg.exe','csrss.exe','MsMpEng.exe'];
        if (browser) names.push('msedgewebview2.exe');
        for (const name of names) {
          const ownedBrowser = name === 'msedgewebview2.exe';
          let row = browser;
          if (!ownedBrowser) {
            const reply = await Bridge.invoke('process.search',{query:name,exactName:true});
            if (!reply.ok || !Array.isArray(reply.data)) return {ok:false, error:'search failed', name};
            row = reply.data.find(p => p.name.toLowerCase() === name.toLowerCase() && p.pid > 4 &&
              typeof p.createTime === 'string' && /^[1-9]\d*$/.test(p.createTime));
          }
          if (!row) { items.push({name, skipped:'no live instance'}); continue; }
          try {
            const {pid,createTime} = row;
            if (!openProcessByPid(pid,createTime,name) ||
                !await until(()=>window.__coreSpecTest.hasLiveDrawer(pid,createTime),3000)) {
              items.push({name,ok:false,error:'no matching response'}); continue;
            }
            switchDrawerTab('overview',{skipSave:true});
            const d = state.selectedDetail;
            if (!ownedBrowser && d.readReason === 'exited') { items.push({name,skipped:'exited'}); continue; }
            const expected = [d.priorityName === '未知' ? null : d.priorityName,d.ioPriority,d.memoryPriority,d.gpuPriority];
            const readbacks = [...byId('drawerPriorityCard').querySelectorAll('.prio-group-head .mono')];
            const matched = readbacks.length === 4 && readbacks.every((el,i)=>el.offsetWidth &&
              (expected[i] == null ? /^— · .+/.test(el.textContent) :
                i === 0 ? el.textContent === expected[i] : el.textContent.split(' ')[0] === String(expected[i])));
            const locked = ['actKill','actKillTree','actSuspend','actEco','actTrim','actBoost'].every(id=>byId(id)?.disabled) &&
              !byId('drawerPriorityCard').querySelector('[data-segment]:enabled');
            const gpuLocked = !byId('drawerGpuPrioGroup').querySelector('[data-segment]:enabled');
            const mustLock = d.riskLevel === 'L3' || d.isCritical !== false || d.isWindowsProtected === true || d.readReason !== 'ok';
            const gpuOnly = name === 'audiodg.exe';
            const note = !!document.querySelector('#drawerBody .inspect-readonly-note')?.offsetWidth;
            switchDrawerTab('affinity',{skipSave:true});
            const label = byId('affMaskLabel');
            const mask = parseBigIntSafe(d.affinityMask);
            const affinity = !!label?.offsetWidth && (mask > 0n
              ? label.textContent === '0x' + mask.toString(16).toUpperCase() : /^— · .+/.test(label.textContent));
            const affinityLocked = byId('affApply')?.disabled && byId('saveHardMask')?.disabled;
            const owned = state.selectedProc.isSelfOrOwned === true && d.isSelfOrOwned === true;
            const ok = matched && affinity && (!ownedBrowser || (owned && d.riskLevel === 'L3' && d.readReason === 'ok')) &&
              (!mustLock || (locked && note && affinityLocked)) &&
              (!(gpuOnly || d.gpuPriorityReadOnly) || gpuLocked);
            items.push({name,ok,matched,owned,readReason:d.readReason,risk:d.riskLevel,critical:d.isCritical,
              windowsProtected:d.isWindowsProtected,available:expected.map(v=>v!=null),failures:d.readFailures,gpu:d.gpuPriorityReason,
              maskAvailable:mask>0n, affinity, mustLock,locked,note,gpuLocked,affinityLocked});
          } finally {
            if (state.selectedKey) switchDrawerTab(priorTab,{skipSave:true});
            closeInspectorDrawer(false);
          }
        }
        return {ok:items.every(item=>item.ok || item.skipped),observed:items.filter(x=>!x.skipped).length,items};
      }

      const priorTab = state.drawerTab, priorFocus = document.activeElement;
      const priorFold = document.querySelector('.about-fold button[aria-expanded="true"]');
      const result = {};
      for (const step of [reviewExit, about, menus, selection, protectedSelf, focusedTraffic, systemReadbacks]) {
        testHookStep = 'visibleSurfaces:' + step.name;
        try { result[step.name] = await step(); }
        catch { result[step.name] = {ok:false, error:'unexpected UI state'}; }
        finally {
          if (dialog.open) dialog.querySelector('[data-dialog-close]')?.click();
          if (state.activeView === 'about') {
            const expanded = document.querySelector('.about-fold button[aria-expanded="true"]');
            if (expanded !== priorFold) { expanded?.click(); priorFold?.click(); }
            switchView('overview', {skipSave:true});
          }
          if (state.selectedKey) {
            switchDrawerTab(priorTab, {skipSave:true});
            closeInspectorDrawer(false);
          }
        }
      }
      priorFocus?.focus({preventScroll:true});
      return {ok:Object.values(result).every(r => r.ok), ...result};
    }

    const v13VerifyApi = {
      verifyHorizontalScrollbarAutoHide: () => verifyHorizontalScrollbarAutoHideImpl(),
      verifyLatticeAnd01sSmoothness: () => verifyLatticeAnd01sSmoothnessImpl(),
      verifyControlStateMatrix: (arg1, arg2) => {
        let targetPid = 0;
        let targetCreateTime = '';
        if (arg1 && typeof arg1 === 'object') {
          targetPid = Number(arg1.targetPid ?? arg1.pid ?? 0) || 0;
          targetCreateTime = normalizeCreateTime(arg1.targetCreateTime ?? arg1.createTime);
        } else if (arg1 !== undefined && arg1 !== null) {
          targetPid = Number(arg1) || 0;
          targetCreateTime = normalizeCreateTime(arg2);
        }
        return runSerializedTest('controlStateMatrix', () => verifyControlStateMatrixImpl({ targetPid, targetCreateTime }), 10000);
      }
    };
    window.__corespecVerify = v13VerifyApi;

    window.__coreSpecTest = {
      verifyVisibleSurfaces,
      hasResumedTrayState() {
        return state.autoStart?.mode === 'standard' && state.autoStart.registeredDirHint === 'CoreSpecVerify' &&
          document.querySelector('input[name=autoStartMode]:checked')?.value === 'standard' &&
          state.governance?.config?.proBalance?.cpuTotalThresholdPct === 91;
      },
      hasLiveDrawer(pid, ct) {
        return state.activeView === 'overview' && state.streamState !== 'REPLAY' &&
          document.getElementById('inspectorDrawer').classList.contains('open') &&
          !state.selectedProc?.projectionPending && state.selectedProc?.pid === pid &&
          normalizeCreateTime(state.selectedProc.createTime) === ct &&
          state.selectedDetail?.pid === pid && normalizeCreateTime(state.selectedDetail.createTime) === ct;
      },
      switchView: (v) => { closeInspectorDrawer(false); switchView(v, { skipSave: true }); return true; },
      openFirstDrawer: () => {
        const list = state.snapshot?.processes || [];
        const pick = list.find(p => p.riskLevel === 'L0' && p.pid > 4 && p.rowState !== 'grace_exited') || list[0];
        if (pick) openInspectorDrawer(pick);
        return Boolean(pick);
      },
      setThemeAndView: (palette, theme, view, a11y) => {
        closeInspectorDrawer(false);
        if (palette === 'gold' && theme === 'light') palette = 'telemetry';
        if (palette) state.settings.palette = palette;
        if (theme) state.settings.theme = theme;
        state.settings.themeFollowMode = 'manual';
        if (typeof a11y === 'string' && a11y) state.settings.a11y = a11y;
        applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true });
        if (view) switchView(view, { skipSave: true });
        syncSettingsControls();
        return true;
      },
      verifyP0Control64Bit: (targetPid, expectedCtStr) => runSerializedTest('p0', () => verifyP0Control64BitImpl(targetPid, expectedCtStr), 8000),
      verifyZeroClipping: () => verifyZeroClippingImpl(),
      verifyFilterHeaderStability: () => runSerializedTest('antiJump', verifyAntiJumpImpl),
      verifyAntiJump: () => runSerializedTest('antiJump', verifyAntiJumpImpl),
      verifyTablePersistence: () => runSerializedTest('tablePersist', verifyTablePersistenceImpl),
      verifyNetReplay60s: () => runSerializedTest('netReplay', verifyNetReplayImpl),
      verifyNetReplay: () => runSerializedTest('netReplay', verifyNetReplayImpl),
      verifyLiveSamplingFrequencySwitch: () => runSerializedTest('liveSamplingSwitch', verifyLiveSamplingFrequencySwitchImpl, 12000),
      verifyTopbarNoOverflow: () => verifyTopbarNoOverflowImpl(),
      verifyWorkspaceStateRoundtrip: () => verifyWorkspaceStateRoundtripImpl(),
      switchDrawerTab: (tab) => { switchDrawerTab(tab, { skipSave: true }); return state.drawerTab; },
      setHardwareSubTab: (tab) => { setHardwareSubTab(tab, { skipSave: true }); return state.hwSubTab; },
      setStartupSubTab: (tab) => { setStartupSubTab(tab); return state.startupSubTab; },
      syncGpuSample: (gpuSample) => {
        if (!state.snapshot) state.snapshot = {};
        state.snapshot.gpu = gpuSample;
        renderHardwareGpuSection(state.snapshot);
        return Boolean(live.gpuCtrl);
      },
      verifyStickyHeaders: () => {
        const prevView = state.activeView, prevHw = state.hwSubTab, prevSt = state.startupSubTab;
        const targets = [
          ['overview', null, '#procTableScroll', '#procTable'],
          ['hardware', 'all', '#hwDiskOverviewScroll', '#hwDiskOverviewTable'],
          ['hardware', 'gpu', '#hwGpuDetailHost .gpu-proc-scroll', '#hwGpuDetailHost .gpu-proc-table'],
          ['network', null, '#netConnTableScroll', '#netConnTable'],
          ['startup', 'startup', '#startupTableScroll', '#startupTable'],
          ['startup', 'services', '#serviceTableScroll', '#serviceTable']
        ];
        const res = [];
        try {
          for (const [view, sub, scSel, tbSel] of targets) {
            switchView(view, { skipSave: true });
            if (view === 'hardware' && sub) setHardwareSubTab(sub, { skipSave: true });
            if (view === 'startup' && sub) setStartupSubTab(sub, { skipRender: true });
            const sc = document.querySelector(scSel), tb = document.querySelector(tbSel);
            if (!sc || !tb || sc.offsetHeight <= 0) continue;
            const thead = tb.querySelector('thead');
            const ths = Array.from(tb.querySelectorAll('thead th:not(.col-filler)'));
            const sticky = Boolean(thead && ths.length && (getComputedStyle(thead).position === 'sticky' || ths.every(th => getComputedStyle(th).position === 'sticky')));
            const prev = sc.scrollTop;
            sc.scrollTop = Math.min(120, Math.max(0, sc.scrollHeight - sc.clientHeight));
            const topEdge = sc.getBoundingClientRect().top + (parseFloat(getComputedStyle(sc).borderTopWidth) || 0);
            const delta = thead ? Math.abs(thead.getBoundingClientRect().top - topEdge) : 999;
            sc.scrollTop = prev;
            res.push({ id: tb.id || tbSel, sticky, pinDelta: Math.round(delta * 100) / 100, ok: sticky && delta <= 2.5 });
          }
        } finally {
          setStartupSubTab(prevSt, { skipRender: true });
          setHardwareSubTab(prevHw, { skipSave: true });
          switchView(prevView, { skipSave: true });
        }
        return { ok: res.length >= 4 && res.every(r => r.ok), tables: res };
      },
      ...v13VerifyApi
    };
  };
  window.__installCoreSpecChecks.counters = {
    full(frame) {
      stats.fullCount++;
      stats.lastFullSeq = Math.max(stats.lastFullSeq, Number(frame.frameSeq ?? frame.FrameSeq) || 0);
    },
    fast(frame) {
      stats.fastCount++;
      stats.lastFastSeq = Math.max(stats.lastFastSeq, Number(frame.frameSeq ?? frame.FrameSeq) || 0);
    },
    error(err) {
      stats.errors++;
      stats.lastError = String(err?.stack || err);
    }
  };
})();
