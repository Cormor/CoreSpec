/* ==========================================================================
   核鉴 CoreSpec — Main Console Application Controller
   Orthogonal 3-State Machine (StreamState / OrderState / ActionState)
   True Keyed DOM Patch · On-Demand <=30fps 3D rAF · Full Real Host Bridge
   ========================================================================== */
(function () {
  'use strict';

  const Bridge = window.CoreSpecBridge;
  const Viz = window.CoreSpecViz;

  // ---------- Application State ----------
  const state = {
    activeView: 'overview',
    streamState: 'LIVE',       // 'LIVE' | 'FROZEN' | 'REPLAY'
    orderState: 'AUTO',        // 'AUTO' | 'HOVER_LOCKED'
    replayOffsetSec: 0,
    lifecyclePaused: false,
    reducedMotion: window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches,
    settings: {
      palette: 'telemetry',
      theme: 'dark',
      a11y: 'standard',
      reducedMotion: false,
      trayStyle: 'bars',
      l2IdleDisposeSec: 20,
      hardwareGpuAccel: false,
      minimizeToTrayOnClose: true
    },
    autoStart: { enabled: false, registeredCommand: null, currentExecutablePath: '', pathMatches: false },
    topology: null,
    snapshot: null,
    sortBy: 'cpu',
    sortDesc: true,
    search: '',
    category: 'all',
    clusterFilter: null,
    coreFilterIndex: null,
    netDomain: 'ALL',
    netSearch: '',
    serviceSearch: '',
    startupItems: [],
    services: [],
    // Drawer state
    selectedKey: null,
    selectedProc: null,
    selectedDetail: null,
    drawerTab: 'overview',
    affinityDraftMask: 0n,
    // Hover order lock state
    lockedOrderKeys: [],
    unlockTimer: null
  };

  // ---------- Canvas Renderers ----------
  let core3D = null;
  let memViz = null;
  let diskViz = null;
  let netViz = null;
  let timelineViz = null;

  // On-demand <=30fps rAF scheduler for 3D CoreMatrix only
  let rafId = 0;
  let lastRafTs = 0;
  const MIN_FRAME_MS = 33.3; // 30fps cap

  function stop3DRaf() {
    if (rafId) {
      cancelAnimationFrame(rafId);
      rafId = 0;
    }
  }

  function wake3D() {
    if (state.lifecyclePaused || state.activeView !== 'overview' || !core3D || !state.snapshot) {
      stop3DRaf();
      return;
    }
    if (state.reducedMotion) {
      stop3DRaf();
      core3D.render(state.snapshot.cpu.cores, Viz.getPalette(), 0.05, true);
      return;
    }
    if (!rafId) {
      lastRafTs = performance.now();
      rafId = requestAnimationFrame(on3DRaf);
    }
  }

  function on3DRaf(ts) {
    rafId = 0;
    if (state.lifecyclePaused || state.activeView !== 'overview' || !core3D || !state.snapshot) return;

    const elapsed = ts - lastRafTs;
    if (elapsed < MIN_FRAME_MS) {
      rafId = requestAnimationFrame(on3DRaf);
      return;
    }
    lastRafTs = ts;
    const stillNeeds = core3D.render(
      state.snapshot.cpu.cores,
      Viz.getPalette(),
      Math.min(0.1, elapsed / 1000),
      state.reducedMotion
    );
    if (stillNeeds) {
      rafId = requestAnimationFrame(on3DRaf);
    }
  }

  // ---------- Utility & Escape Helpers ----------
  function esc(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function fmtMb(mb) {
    const v = Number(mb) || 0;
    if (v >= 1024) return (v / 1024).toFixed(2) + ' GB';
    return v.toFixed(v >= 100 ? 0 : 1) + ' MB';
  }

  function showToast(message, tone = 'ok') {
    const stack = document.getElementById('toastStack');
    if (!stack) return;
    const el = document.createElement('div');
    el.className = `toast ${tone}`;
    el.textContent = message;
    stack.appendChild(el);
    setTimeout(() => {
      if (el.parentNode) el.parentNode.removeChild(el);
    }, 4500);
  }

  // ---------- Three-Axis Theme Engine (Zero Grey-Frame Flash) ----------
  function applyTheme(palette, theme, a11y, reducedMotion) {
    const root = document.documentElement;
    root.classList.add('theme-switching');
    root.setAttribute('data-palette', palette || 'telemetry');
    root.setAttribute('data-theme', theme || 'dark');
    root.setAttribute('data-a11y', a11y || 'standard');
    state.reducedMotion = Boolean(reducedMotion);

    const preset = theme === 'light' ? 'light' : (palette === 'gold' ? 'gold' : 'cyan');
    document.querySelectorAll('[data-theme-preset]').forEach(btn => {
      btn.setAttribute('aria-pressed', String(btn.dataset.themePreset === preset));
    });
    const btnA11y = document.getElementById('btnA11y');
    if (btnA11y) btnA11y.setAttribute('aria-pressed', String(a11y === 'color-vision'));
    const btnRm = document.getElementById('btnReducedMotion');
    if (btnRm) btnRm.setAttribute('aria-pressed', String(state.reducedMotion));

    requestAnimationFrame(() => {
      requestAnimationFrame(() => {
        root.classList.remove('theme-switching');
        redrawEventDrivenCanvases();
        wake3D();
      });
    });
  }

  function saveSettingsPatch(patch) {
    Object.assign(state.settings, patch);
    applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
    syncSettingsControls();
    Bridge.invoke('settings.save', patch).then(res => {
      if (!res.ok) showToast(res.message || '保存设置失败', 'err');
    });
  }

  function syncSettingsControls() {
    document.querySelectorAll('#trayStyleSeg [data-tray]').forEach(btn => {
      btn.setAttribute('aria-pressed', String(btn.dataset.tray === state.settings.trayStyle));
    });
    const selIdle = document.getElementById('selIdleDispose');
    if (selIdle) selIdle.value = String(state.settings.l2IdleDisposeSec);

    const btnGpu = document.getElementById('btnToggleGpuAccel');
    if (btnGpu) {
      btnGpu.setAttribute('aria-pressed', String(Boolean(state.settings.hardwareGpuAccel)));
      btnGpu.textContent = state.settings.hardwareGpuAccel ? '已开启（需重开生效）' : '默认关闭';
    }

    const btnAuto = document.getElementById('btnToggleAutoStart');
    const descAuto = document.getElementById('autoStartStatusDesc');
    if (btnAuto) {
      btnAuto.setAttribute('aria-pressed', String(Boolean(state.autoStart.enabled)));
      btnAuto.textContent = state.autoStart.enabled ? '已开启' : '已关闭';
    }
    if (descAuto) {
      descAuto.textContent = state.autoStart.enabled
        ? `已登记自启命令：${state.autoStart.registeredCommand || '--'}${state.autoStart.pathMatches ? '（路径已校验匹配）' : '（路径不一致，建议重新开关更新）'}`
        : '初始默认关闭；开启后写入 HKCU Run (--minimized)，不弹窗不抢焦点';
    }
  }

  // ---------- Stream & View State Sync with Host ----------
  function syncHostViewState() {
    return Bridge.invoke('view.state', {
      activeView: state.activeView,
      sortBy: state.sortBy,
      sortDesc: state.sortDesc,
      search: state.search,
      category: state.category,
      selectedKey: state.selectedKey,
      clusterFilter: state.clusterFilter,
      coreFilterIndex: state.coreFilterIndex,
      replayOffsetSec: state.replayOffsetSec
    }).then(res => {
      if (res.ok && res.data) {
        onTelemetrySnapshot(res.data, false);
      }
    });
  }

  function updateStreamBadge() {
    const pill = document.getElementById('streamStatusPill');
    const btnFreeze = document.getElementById('btnFreeze');
    const btnBackLive = document.getElementById('btnBackLive');
    if (!pill) return;

    pill.classList.remove('live', 'frozen', 'replay');
    if (state.streamState === 'REPLAY') {
      pill.classList.add('replay');
      pill.textContent = `◷ 历史回放 -${state.replayOffsetSec}s`;
      if (btnBackLive) btnBackLive.style.display = 'inline-flex';
    } else if (state.streamState === 'FROZEN') {
      pill.classList.add('frozen');
      pill.textContent = '❚❚ 已冻结采样';
      if (btnBackLive) btnBackLive.style.display = 'none';
    } else {
      pill.classList.add('live');
      pill.textContent = '● 实时 1Hz';
      if (btnBackLive) btnBackLive.style.display = 'none';
    }

    if (btnFreeze) {
      btnFreeze.setAttribute('aria-pressed', String(state.streamState === 'FROZEN'));
      btnFreeze.textContent = state.streamState === 'FROZEN' ? '恢复 Space' : '冻结 Space';
    }
  }

  function switchView(viewName) {
    state.activeView = viewName;
    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      if (btn.dataset.view === viewName) btn.setAttribute('aria-current', 'page');
      else btn.removeAttribute('aria-current');
    });
    document.querySelectorAll('.view-section').forEach(sec => {
      sec.classList.toggle('active', sec.id === `view-${viewName}`);
    });

    if (viewName !== 'overview') {
      stop3DRaf();
    } else {
      redrawEventDrivenCanvases();
      wake3D();
    }

    syncHostViewState();

    if (viewName === 'startup') {
      loadStartupAndServices();
    } else if (viewName === 'hardware' && state.snapshot) {
      renderHardwareView(state.snapshot);
    } else if (viewName === 'network' && state.snapshot) {
      renderNetworkView(state.snapshot);
    } else if (viewName === 'settings' && state.snapshot) {
      renderSpikesTable(state.snapshot.spikes || []);
      syncSettingsControls();
    }
  }

  // ---------- Telemetry Frame Ingestion ----------
  function onTelemetrySnapshot(snap, pushHistoryCharts = true) {
    if (!snap) return;
    state.snapshot = snap;

    // Header & Rail badges
    const brandEl = document.getElementById('cpuBrandLabel');
    if (brandEl && snap.cpu) {
      const topoStr = snap.cpu.isHeterogeneous
        ? `${snap.cpu.pCoreCount}P+${snap.cpu.eCoreCount}E (${snap.cpu.logicalCores}核)`
        : `${snap.cpu.logicalCores} 逻辑核`;
      brandEl.textContent = `${snap.cpu.brand} · ${topoStr}`;
    }

    if (snap.self) {
      setText('selfCpuVal', `${snap.self.selfCpuPct.toFixed(2)}%`);
      setText('selfHostMemVal', `${snap.self.hostPrivateWsMb.toFixed(1)}M`);
      setText('selfWvMemVal', `${snap.self.webViewPrivateWsMb.toFixed(0)}M (${snap.self.webViewProcessCount})`);
      setText('railSampleStats', `采样 ${snap.self.sampleDurationMs.toFixed(1)}ms (P95 ${snap.self.sampleP95Ms.toFixed(1)}ms) · GDI ${snap.self.gdiObjects}`);
    }

    setText('badgeProcCount', String(snap.totalProcessCount));
    setText('badgeCoreCount', `${snap.cpu.logicalCores}核`);
    setText('badgeNetConn', String((snap.network?.activeTcpCount || 0) + (snap.network?.activeUdpCount || 0)));
    setText('badgeSpikes', String((snap.spikes || []).length));

    const rhTitle = document.getElementById('railHealthTitle');
    if (rhTitle) {
      rhTitle.className = `health-line health-${snap.healthLevel || 'healthy'}`;
      rhTitle.textContent = snap.healthLevel === 'crit' ? '● 负载危急' : (snap.healthLevel === 'warn' ? '▲ 压力偏高' : '◆ 运行平稳');
    }
    setText('railHealthDesc', snap.healthReason || '');

    // Feed oscilloscope history buffers only on live ticks
    if (pushHistoryCharts && !snap.isReplay) {
      if (diskViz && snap.disk) diskViz.pushSample(snap.disk.totalReadMbSec, snap.disk.totalWriteMbSec);
      if (netViz && snap.network) {
        netViz.pushSample(
          snap.network.physicalDownMbps,
          snap.network.physicalUpMbps,
          snap.network.loopbackDownMbps + snap.network.loopbackUpMbps
        );
      }
    }

    // Overview KPIs & Canvases
    if (state.activeView === 'overview') {
      updateOverviewKpis(snap);
      redrawEventDrivenCanvases();
      wake3D();
      patchProcessTable(snap);
    } else if (state.activeView === 'hardware') {
      renderHardwareView(snap);
    } else if (state.activeView === 'network') {
      renderNetworkView(snap);
    } else if (state.activeView === 'settings') {
      renderSpikesTable(snap.spikes || []);
    }

    // Live-patch open inspector drawer metrics without destroying buttons/hold state
    if (state.selectedKey) {
      const updated = (snap.processes || []).find(p => p.key === state.selectedKey);
      if (updated) {
        state.selectedProc = updated;
        patchOpenDrawerLiveNumbers(updated);
      }
    }
  }

  function setText(id, text) {
    const el = document.getElementById(id);
    if (el && el.textContent !== text) el.textContent = text;
  }

  function updateOverviewKpis(snap) {
    const cpu = snap.cpu;
    const mem = snap.memory;
    const disk = snap.disk;
    const net = snap.network;

    setText('cpuEquivTag', `${cpu.equivCores.toFixed(2)} / ${cpu.logicalCores} 核`);
    setText('kpiCpuTime', `${cpu.timePct.toFixed(1)}%`);
    setText('kpiCpuSub', `效用 ${cpu.utilityPct.toFixed(0)}% · 用户 ${cpu.userPct.toFixed(1)}% · 纯内核 ${cpu.kernelPurePct.toFixed(1)}% · DPC ${cpu.dpcPct.toFixed(1)}%`);

    setText('kpiMemPhys', `${mem.physicalUsedPct.toFixed(1)}%`);
    setText('kpiMemSub', `物理 ${mem.physicalUsedGb.toFixed(1)}/${mem.physicalTotalGb.toFixed(0)}G · 提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`);

    const invTag = document.getElementById('memInversionTag');
    if (invTag) {
      if (mem.inversionCount > 0) {
        invTag.style.display = 'inline-flex';
        invTag.textContent = `▲ ${mem.inversionCount} 倒挂`;
      } else {
        invTag.style.display = 'none';
      }
    }

    setText('kpiDiskMini', `${(disk.totalReadMbSec + disk.totalWriteMbSec).toFixed(1)} MB/s · ${disk.maxLatencyMs.toFixed(1)}ms`);
    setText('kpiNetMini', `物理 ${(net.physicalDownMbps + net.physicalUpMbps).toFixed(1)}M · 环回 ${(net.loopbackDownMbps + net.loopbackUpMbps).toFixed(1)}M`);
  }

  function redrawEventDrivenCanvases() {
    if (!state.snapshot || state.activeView !== 'overview') return;
    const pal = Viz.getPalette();
    if (memViz) memViz.render(state.snapshot.memory, pal);
    if (diskViz) diskViz.render(state.snapshot.disk, pal);
    if (netViz) netViz.render(state.snapshot.network, pal);
    if (timelineViz) timelineViz.render(state.snapshot.timeline, state.replayOffsetSec, pal);
  }

  // ---------- Keyed DOM Patch Process Command Deck (ZERO innerHTML table rebuild) ----------
  const rowDomMap = new Map(); // key -> { tr, refs }
  let tailRowDom = null;

  function buildSparklinePoints(arr) {
    if (!arr || arr.length < 2) return '0,16 56,16';
    const maxV = Math.max(10, ...arr);
    const step = 56 / Math.max(1, arr.length - 1);
    const pts = [];
    for (let i = 0; i < arr.length; i++) {
      const x = (i * step).toFixed(1);
      const y = (16 - Math.min(1, (arr[i] || 0) / maxV) * 14).toFixed(1);
      pts.push(`${x},${y}`);
    }
    return pts.join(' ');
  }

  function createProcessRow(p) {
    const tr = document.createElement('tr');
    tr.dataset.key = p.key;

    const tdName = document.createElement('td');
    const nameWrap = document.createElement('div');
    nameWrap.className = 'proc-name-cell';
    const dot = document.createElement('span');
    dot.className = `risk-dot risk-${p.riskLevel}`;
    const textCol = document.createElement('div');
    textCol.style.minWidth = '0';
    const mainLine = document.createElement('div');
    mainLine.style.display = 'flex';
    mainLine.style.alignItems = 'center';
    mainLine.style.gap = '6px';
    const nameSpan = document.createElement('span');
    nameSpan.className = 'proc-name-main';
    const stateBadge = document.createElement('span');
    stateBadge.className = 'tag';
    stateBadge.style.display = 'none';
    mainLine.appendChild(nameSpan);
    mainLine.appendChild(stateBadge);
    const subLine = document.createElement('div');
    subLine.className = 'proc-meta-sub';
    textCol.appendChild(mainLine);
    textCol.appendChild(subLine);
    nameWrap.appendChild(dot);
    nameWrap.appendChild(textCol);
    tdName.appendChild(nameWrap);

    const tdPid = document.createElement('td');
    tdPid.className = 'num-col';

    const tdCpu = document.createElement('td');
    tdCpu.className = 'num-col';

    const tdSpark = document.createElement('td');
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('class', 'spark-svg');
    svg.setAttribute('viewBox', '0 0 56 18');
    const poly = document.createElementNS('http://www.w3.org/2000/svg', 'polyline');
    poly.setAttribute('fill', 'none');
    poly.setAttribute('stroke', 'var(--accent)');
    poly.setAttribute('stroke-width', '1.6');
    svg.appendChild(poly);
    tdSpark.appendChild(svg);

    const tdMem = document.createElement('td');
    tdMem.className = 'num-col';

    const tdCommit = document.createElement('td');
    tdCommit.className = 'num-col';

    const tdDisk = document.createElement('td');
    tdDisk.className = 'num-col';

    const tdNet = document.createElement('td');
    tdNet.className = 'num-col';

    tr.append(tdName, tdPid, tdCpu, tdSpark, tdMem, tdCommit, tdDisk, tdNet);

    tr.addEventListener('click', () => {
      const current = (state.snapshot?.processes || []).find(x => x.key === tr.dataset.key);
      if (current) openInspectorDrawer(current);
    });

    return {
      tr,
      refs: { dot, nameSpan, stateBadge, subLine, tdPid, tdCpu, poly, tdMem, tdCommit, tdDisk, tdNet }
    };
  }

  function updateProcessRowContent(entry, p) {
    const { tr, refs } = entry;
    tr.classList.toggle('selected', state.selectedKey === p.key);
    tr.classList.toggle('suspended-row', Boolean(p.isSuspended));

    refs.dot.className = `risk-dot risk-${p.riskLevel}`;
    if (refs.nameSpan.textContent !== p.name) refs.nameSpan.textContent = p.name;

    if (p.isSuspended) {
      refs.stateBadge.style.display = 'inline-flex';
      refs.stateBadge.className = 'tag info';
      refs.stateBadge.textContent = '已挂起';
    } else if (p.isCommitInversion) {
      refs.stateBadge.style.display = 'inline-flex';
      refs.stateBadge.className = 'tag warn';
      refs.stateBadge.textContent = `倒挂 ${p.commitRatio.toFixed(1)}×`;
    } else if (p.isEcoMode) {
      refs.stateBadge.style.display = 'inline-flex';
      refs.stateBadge.className = 'tag ok';
      refs.stateBadge.textContent = '效率模式';
    } else if (p.riskLevel === 'L3') {
      refs.stateBadge.style.display = 'inline-flex';
      refs.stateBadge.className = 'tag danger';
      refs.stateBadge.textContent = 'L3保护';
    } else {
      refs.stateBadge.style.display = 'none';
    }

    const subText = p.servicesSummary
      ? `服务: ${p.servicesSummary}`
      : (p.description || p.publisher || `${p.threads} 线程 · ${p.handles} 句柄`);
    if (refs.subLine.textContent !== subText) refs.subLine.textContent = subText;

    const pidTxt = String(p.pid);
    if (refs.tdPid.textContent !== pidTxt) refs.tdPid.textContent = pidTxt;

    const cpuTxt = `${p.cpuPct.toFixed(1)}% (${p.equivCores.toFixed(2)}核)`;
    if (refs.tdCpu.textContent !== cpuTxt) refs.tdCpu.textContent = cpuTxt;
    refs.tdCpu.style.color = p.cpuPct >= 25 ? 'var(--danger)' : (p.cpuPct >= 8 ? 'var(--warning)' : '');

    refs.poly.setAttribute('points', buildSparklinePoints(p.cpuHist));

    const memTxt = fmtMb(p.privateWsMb);
    if (refs.tdMem.textContent !== memTxt) refs.tdMem.textContent = memTxt;

    const comTxt = `${fmtMb(p.commitMb)}${p.isCommitInversion ? ` (${p.commitRatio.toFixed(1)}×)` : ''}`;
    if (refs.tdCommit.textContent !== comTxt) refs.tdCommit.textContent = comTxt;
    refs.tdCommit.style.color = p.isCommitInversion ? 'var(--warning)' : '';

    const ioSum = (p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0);
    const diskTxt = ioSum >= 0.05 ? `${ioSum.toFixed(1)} MB/s` : '0.0';
    if (refs.tdDisk.textContent !== diskTxt) refs.tdDisk.textContent = diskTxt;

    const netTxt = p.activeConnections > 0 ? `${p.activeConnections} (${p.primaryNetDomain}) ${p.portsSummary}` : '-';
    if (refs.tdNet.textContent !== netTxt) refs.tdNet.textContent = netTxt;
  }

  function patchProcessTable(snap) {
    const tbody = document.getElementById('procTableBody');
    if (!tbody) return;
    const procs = snap.processes || [];
    const byKey = new Map(procs.map(p => [p.key, p]));

    let orderedProcs;
    if (state.orderState === 'HOVER_LOCKED' && state.lockedOrderKeys.length > 0) {
      const seen = new Set();
      orderedProcs = [];
      for (const k of state.lockedOrderKeys) {
        const p = byKey.get(k);
        if (p) {
          orderedProcs.push(p);
          seen.add(k);
        }
      }
      let newCount = 0;
      for (const p of procs) {
        if (!seen.has(p.key)) {
          orderedProcs.push(p);
          newCount++;
        }
      }
      setText('orderLockHint', newCount > 0 ? `已有 ${newCount} 个新进程排在底部，移出列表 400ms 后重排` : '移出列表 400ms 后自动恢复排序');
    } else {
      orderedProcs = procs;
      state.lockedOrderKeys = procs.map(p => p.key);
    }

    const activeKeys = new Set();
    let prevNode = null;

    for (const p of orderedProcs) {
      activeKeys.add(p.key);
      let entry = rowDomMap.get(p.key);
      if (!entry) {
        entry = createProcessRow(p);
        rowDomMap.set(p.key, entry);
      }
      updateProcessRowContent(entry, p);

      const expectedNext = prevNode ? prevNode.nextSibling : tbody.firstChild;
      if (entry.tr !== expectedNext) {
        tbody.insertBefore(entry.tr, expectedNext);
      }
      prevNode = entry.tr;
    }

    // Remove exited/filtered rows
    for (const [k, entry] of rowDomMap.entries()) {
      if (!activeKeys.has(k)) {
        if (entry.tr.parentNode === tbody) tbody.removeChild(entry.tr);
        rowDomMap.delete(k);
      }
    }

    // Patch honest TailSummary row at bottom
    const tail = snap.tail;
    if (tail && tail.processCount > 0) {
      if (!tailRowDom) {
        tailRowDom = document.createElement('tr');
        tailRowDom.className = 'tail-row';
        for (let i = 0; i < 8; i++) {
          const td = document.createElement('td');
          if (i === 1 || i === 2 || i >= 4) td.className = 'num-col';
          tailRowDom.appendChild(td);
        }
      }
      const cells = tailRowDom.children;
      cells[0].textContent = `长尾聚合桶：其余 ${tail.processCount} 个低活跃进程（总计 ${snap.totalProcessCount} 个）`;
      cells[1].textContent = '--';
      cells[2].textContent = `${tail.cpuPct.toFixed(1)}% (${tail.equivCores.toFixed(2)}核)`;
      cells[3].textContent = '';
      cells[4].textContent = fmtMb(tail.privateWsMb);
      cells[5].textContent = fmtMb(tail.commitMb);
      cells[6].textContent = `${(tail.ioReadMbSec + tail.ioWriteMbSec).toFixed(1)} MB/s`;
      cells[7].textContent = '-';
      if (tailRowDom.parentNode !== tbody || tbody.lastChild !== tailRowDom) {
        tbody.appendChild(tailRowDom);
      }
    } else if (tailRowDom && tailRowDom.parentNode === tbody) {
      tbody.removeChild(tailRowDom);
    }
  }

  // ---------- 5-Tab Process Deep Inspector Drawer ----------
  function openInspectorDrawer(proc) {
    state.selectedKey = proc.key;
    state.selectedProc = proc;
    state.selectedDetail = null;

    document.getElementById('drawerBackdrop')?.classList.add('open');
    document.getElementById('inspectorDrawer')?.classList.add('open');
    updateDrawerHeader(proc);
    renderDrawerTabContent();

    Bridge.invoke('process.inspect', { pid: proc.pid, createTime: proc.createTime }).then(res => {
      if (state.selectedKey !== proc.key) return;
      if (res.ok && res.data) {
        state.selectedDetail = res.data;
        state.affinityDraftMask = BigInt(res.data.affinityMask || 0);
        renderDrawerTabContent();
      }
    });
    syncHostViewState();
  }

  function closeInspectorDrawer() {
    state.selectedKey = null;
    state.selectedProc = null;
    state.selectedDetail = null;
    document.getElementById('drawerBackdrop')?.classList.remove('open');
    document.getElementById('inspectorDrawer')?.classList.remove('open');
    syncHostViewState();
  }

  function updateDrawerHeader(p) {
    const dot = document.getElementById('drawerRiskDot');
    if (dot) dot.className = `risk-dot risk-${p.riskLevel}`;
    setText('drawerProcName', p.name);
    const tag = document.getElementById('drawerRiskTag');
    if (tag) {
      tag.textContent = p.riskLevel;
      tag.className = `tag mono ${p.riskLevel === 'L3' ? 'danger' : (p.riskLevel === 'L2' ? 'warn' : (p.riskLevel === 'L1' ? 'info' : 'ok'))}`;
    }
    setText('drawerProcSub', `PID ${p.pid} · PPID ${p.parentPid} · ${p.threads} 线程 · ${p.handles} 句柄${p.isSuspended ? ' · [已挂起]' : ''}`);
  }

  function patchOpenDrawerLiveNumbers(p) {
    updateDrawerHeader(p);
    setText('dLiveCpu', `${p.cpuPct.toFixed(2)}% (${p.equivCores.toFixed(2)} 核)`);
    setText('dLiveWs', fmtMb(p.privateWsMb));
    setText('dLiveCommit', `${fmtMb(p.commitMb)} (${p.commitRatio.toFixed(1)}×)`);
    setText('dLiveIo', `读 ${p.ioReadMbSec.toFixed(2)} / 写 ${p.ioWriteMbSec.toFixed(2)} MB/s`);
  }

  function bindHoldButton(btn, holdMs, onComplete) {
    if (!btn || btn.disabled) return;
    let raf = 0;
    let start = 0;
    const bar = btn.querySelector('.hold-progress');

    const cancel = () => {
      if (raf) cancelAnimationFrame(raf);
      raf = 0;
      if (bar) bar.style.width = '0%';
    };

    btn.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || btn.disabled) return;
      start = performance.now();
      const tick = (now) => {
        const pct = Math.min(1, (now - start) / holdMs);
        if (bar) bar.style.width = `${(pct * 100).toFixed(1)}%`;
        if (pct >= 1) {
          cancel();
          onComplete();
        } else {
          raf = requestAnimationFrame(tick);
        }
      };
      raf = requestAnimationFrame(tick);
    });
    btn.addEventListener('pointerup', cancel);
    btn.addEventListener('pointerleave', cancel);
    btn.addEventListener('pointercancel', cancel);
  }

  function renderDrawerTabContent() {
    const body = document.getElementById('drawerBody');
    const p = state.selectedProc;
    const d = state.selectedDetail;
    if (!body || !p) return;

    const isL3 = p.riskLevel === 'L3' || p.isSelfOrOwned || Boolean(d?.isCritical);
    const needHold = p.riskLevel === 'L1' || p.riskLevel === 'L2';

    if (state.drawerTab === 'overview') {
      body.innerHTML = `
        <div class="kv-grid">
          <div class="kv-box"><div class="kv-label">CPU 等效核数</div><div class="kv-val mono" id="dLiveCpu">${p.cpuPct.toFixed(2)}% (${p.equivCores.toFixed(2)} 核)</div></div>
          <div class="kv-box"><div class="kv-label">物理工作集 (Private WS)</div><div class="kv-val mono" id="dLiveWs">${fmtMb(p.privateWsMb)}</div></div>
          <div class="kv-box"><div class="kv-label">虚拟提交 (Commit)</div><div class="kv-val mono" id="dLiveCommit">${fmtMb(p.commitMb)} (${p.commitRatio.toFixed(1)}×)</div></div>
          <div class="kv-box"><div class="kv-label">进程总文件/IO 速率</div><div class="kv-val mono" id="dLiveIo">读 ${p.ioReadMbSec.toFixed(2)} / 写 ${p.ioWriteMbSec.toFixed(2)} MB/s</div></div>
        </div>
        ${isL3 ? `<div class="code-box" style="border-color:var(--danger);color:var(--danger);">🔒 L3 铁壁保护已锁定：${p.isSelfOrOwned ? '核鉴自身及归属 WebView2 子进程' : '系统核心进程 / dwm.exe / 内核临界进程'} 严禁挂起、降级或结束，保护系统与后台 GPU 图形渲染任务不崩溃。</div>` : ''}
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">安全处置动作（单句柄 PID+CreateTime 强绑定）</div>
          <div class="action-grid" style="margin-top:6px;">
            <button class="tool-btn" id="actSuspend" ${isL3 ? 'disabled' : ''}>${p.isSuspended ? '▶ 恢复运行' : '❚❚ 挂起试探（可逆）'}</button>
            <button class="tool-btn" id="actEco" ${isL3 ? 'disabled' : ''}>${p.isEcoMode ? '关闭效率模式' : '开启效率模式 (EcoQoS)'}</button>
            ${p.riskLevel === 'L1' ? `<button class="tool-btn primary" id="actRestartExplorer" style="grid-column:1/-1;">↻ 安全重启 Windows 资源管理器 (explorer.exe)</button>` : ''}
            <button class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKill" ${isL3 ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2s 结束进程' : '结束进程'}</span>
            </button>
            <button class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKillTree" ${isL3 ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2s 结束进程树' : '结束进程树'}</span>
            </button>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">调度优先级（写入后强制回读真值）</div>
          <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:6px;">
            ${['idle', 'below_normal', 'normal', 'above_normal', 'high'].map(lv => {
              const lbl = { idle: '低', below_normal: '低于标准', normal: '标准', above_normal: '高于标准', high: '高' }[lv];
              return `<button class="tool-btn" data-pri="${lv}" ${isL3 ? 'disabled' : ''}>${lbl}</button>`;
            }).join('')}
          </div>
          <div class="card-sub">当前生效优先级：<span class="mono">${esc(d?.priorityName || '读取中...')}</span></div>
        </div>
      `;

      const runCtrl = (cmd, payload) => {
        Bridge.invoke(cmd, payload).then(res => {
          showToast(res.message || (res.ok ? '操作成功' : res.errorCode), res.ok ? 'ok' : 'err');
          if (res.ok) {
            setTimeout(() => {
              if (state.selectedProc) openInspectorDrawer(state.selectedProc);
              refreshSuspendedBanner();
            }, 250);
          }
        });
      };

      const btnSusp = document.getElementById('actSuspend');
      if (btnSusp && !isL3) {
        btnSusp.addEventListener('click', () => runCtrl(p.isSuspended ? 'process.resume' : 'process.suspend', { pid: p.pid, createTime: p.createTime, name: p.name }));
      }
      const btnEco = document.getElementById('actEco');
      if (btnEco && !isL3) {
        btnEco.addEventListener('click', () => runCtrl('process.setEcoMode', { pid: p.pid, createTime: p.createTime, name: p.name, enable: !p.isEcoMode }));
      }
      const btnExp = document.getElementById('actRestartExplorer');
      if (btnExp) {
        btnExp.addEventListener('click', () => runCtrl('process.restartExplorer', { pid: p.pid, createTime: p.createTime }));
      }

      const btnKill = document.getElementById('actKill');
      const btnKillTree = document.getElementById('actKillTree');
      if (needHold) {
        bindHoldButton(btnKill, 1200, () => runCtrl('process.terminate', { pid: p.pid, createTime: p.createTime, name: p.name }));
        bindHoldButton(btnKillTree, 1200, () => runCtrl('process.terminateTree', { pid: p.pid, createTime: p.createTime, name: p.name }));
      } else {
        btnKill?.addEventListener('click', () => runCtrl('process.terminate', { pid: p.pid, createTime: p.createTime, name: p.name }));
        btnKillTree?.addEventListener('click', () => runCtrl('process.terminateTree', { pid: p.pid, createTime: p.createTime, name: p.name }));
      }

      body.querySelectorAll('[data-pri]').forEach(btn => {
        btn.addEventListener('click', () => runCtrl('process.setPriority', { pid: p.pid, createTime: p.createTime, name: p.name, level: btn.dataset.pri }));
      });
    } else if (state.drawerTab === 'affinity') {
      const cores = state.snapshot?.cpu?.cores || [];
      const mask = state.affinityDraftMask || BigInt(d?.affinityMask || 0);
      const sysMask = BigInt(d?.systemAffinityMask || 0);

      body.innerHTML = `
        <div class="card-sub">动态匹配本机 ${cores.length} 颗逻辑核心；系统可用掩码 <span class="mono">0x${sysMask.toString(16).toUpperCase()}</span>，当前草案 <span class="mono" id="affMaskLabel">0x${mask.toString(16).toUpperCase()}</span></div>
        <div style="display:flex;gap:6px;flex-wrap:wrap;">
          <button class="tool-btn" id="affAll" ${isL3 ? 'disabled' : ''}>全选核心</button>
          ${state.snapshot?.cpu?.isHeterogeneous ? `
            <button class="tool-btn" id="affOnlyP" ${isL3 ? 'disabled' : ''}>仅 P-Core</button>
            <button class="tool-btn" id="affOnlyE" ${isL3 ? 'disabled' : ''}>仅 E-Core</button>
          ` : ''}
          <button class="tool-btn primary" id="affApply" ${isL3 ? 'disabled' : ''}>应用并回读</button>
        </div>
        <div class="affinity-grid" id="affGrid">
          ${cores.map(c => {
            const bit = 1n << BigInt(c.index);
            const checked = (mask & bit) !== 0n;
            return `<button class="core-check ${checked ? 'checked' : ''}" data-core-bit="${c.index}" ${isL3 ? 'disabled' : ''}>${esc(c.label)}</button>`;
          }).join('')}
        </div>
      `;

      const updateMaskUI = (nextMask) => {
        state.affinityDraftMask = nextMask;
        setText('affMaskLabel', '0x' + nextMask.toString(16).toUpperCase());
        body.querySelectorAll('[data-core-bit]').forEach(b => {
          const bit = 1n << BigInt(Number(b.dataset.coreBit));
          b.classList.toggle('checked', (nextMask & bit) !== 0n);
        });
      };

      body.querySelectorAll('[data-core-bit]').forEach(btn => {
        btn.addEventListener('click', () => {
          const bit = 1n << BigInt(Number(btn.dataset.coreBit));
          const next = (state.affinityDraftMask ^ bit);
          if (next === 0n) { showToast('至少保留 1 颗核心，掩码不能为 0', 'warn'); return; }
          updateMaskUI(next);
        });
      });

      document.getElementById('affAll')?.addEventListener('click', () => {
        let m = 0n;
        cores.forEach(c => { m |= (1n << BigInt(c.index)); });
        updateMaskUI(m);
      });
      document.getElementById('affOnlyP')?.addEventListener('click', () => {
        let m = 0n;
        cores.filter(c => c.cluster === 'P').forEach(c => { m |= (1n << BigInt(c.index)); });
        if (m > 0n) updateMaskUI(m);
      });
      document.getElementById('affOnlyE')?.addEventListener('click', () => {
        let m = 0n;
        cores.filter(c => c.cluster === 'E').forEach(c => { m |= (1n << BigInt(c.index)); });
        if (m > 0n) updateMaskUI(m);
      });
      document.getElementById('affApply')?.addEventListener('click', () => {
        if (state.affinityDraftMask === 0n) { showToast('亲和性掩码不能为 0', 'warn'); return; }
        Bridge.invoke('process.setAffinity', {
          pid: p.pid, createTime: p.createTime, name: p.name, mask: state.affinityDraftMask.toString()
        }).then(res => {
          showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
          if (res.ok && res.data) updateMaskUI(BigInt(res.data.affinityMask || 0));
        });
      });
    } else if (state.drawerTab === 'net') {
      const svcs = d?.services || [];
      const conns = d?.connections || [];
      body.innerHTML = `
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">承载的 Windows 服务 (${svcs.length})</div>
          <div class="code-box">${svcs.length ? esc(svcs.join(', ')) : '非 svchost 服务宿主或无关联活跃服务'}</div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">活跃 TCP / UDP 端点 (${conns.length})</div>
          <div class="card-sub">普通权限诚实展示真实端口与三域归属（不伪造单进程网速）。</div>
          <div class="table-scroll" style="max-height:300px;margin-top:6px;">
            <table class="proc-table">
              <thead><tr><th>协议</th><th>域</th><th>状态</th><th>本地</th><th>远端</th></tr></thead>
              <tbody>
                ${conns.length ? conns.slice(0, 60).map(c => `
                  <tr>
                    <td class="mono">${esc(c.protocol)}</td>
                    <td><span class="tag ${c.domain === 'WAN' ? 'warn' : 'info'}">${esc(c.domain)}</span></td>
                    <td class="mono">${esc(c.state)}</td>
                    <td class="mono">${esc(c.localAddress)}:${c.localPort}</td>
                    <td class="mono">${esc(c.remoteAddress)}${c.remotePort ? ':' + c.remotePort : ''}</td>
                  </tr>`).join('') : '<tr><td colspan="5" style="color:var(--text-muted);">当前无活跃网络连接</td></tr>'}
              </tbody>
            </table>
          </div>
        </div>
      `;
    } else if (state.drawerTab === 'files') {
      const exePath = d?.exePath || p.exePath || '';
      const cmdLine = d ? d.commandLine : '正在按需查询命令行...';
      body.innerHTML = `
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">发行商与文件描述</div>
          <div class="kv-grid" style="margin-top:6px;">
            <div class="kv-box"><div class="kv-label">发行商</div><div class="kv-val" style="font-size:12.5px;">${esc(d?.publisher || p.publisher || '未知 / 未签名')}</div></div>
            <div class="kv-box"><div class="kv-label">描述</div><div class="kv-val" style="font-size:12.5px;">${esc(d?.description || p.description || '-')}</div></div>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">可执行文件完整路径</div>
          <div class="code-box">${esc(exePath || '权限不足或内核系统进程无磁盘路径')}</div>
          <div style="display:flex;gap:8px;margin-top:6px;">
            <button class="tool-btn" id="btnOpenLoc" ${!exePath ? 'disabled' : ''}>在资源管理器中定位</button>
            <button class="tool-btn" id="btnCopyCmd" ${!cmdLine || d?.commandLineAccessDenied ? 'disabled' : ''}>复制命令行</button>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">启动命令行（按需单进程查询）</div>
          <div class="code-box">${esc(cmdLine || '(空)')}</div>
        </div>
      `;

      document.getElementById('btnOpenLoc')?.addEventListener('click', () => {
        Bridge.invoke('process.openLocation', { exePath }).then(res => showToast(res.message, res.ok ? 'ok' : 'err'));
      });
      document.getElementById('btnCopyCmd')?.addEventListener('click', () => {
        if (navigator.clipboard && cmdLine) {
          navigator.clipboard.writeText(cmdLine).then(() => showToast('已复制命令行至剪贴板', 'ok')).catch(() => showToast('复制失败', 'warn'));
        }
      });
    } else {
      body.innerHTML = `
        <div class="kv-grid">
          <div class="kv-box"><div class="kv-label">防 TOCTOU 身份指纹</div><div class="kv-val mono" style="font-size:12px;">${p.pid} : ${p.createTime}</div></div>
          <div class="kv-box"><div class="kv-label">风险分级 / 临界态</div><div class="kv-val mono">${p.riskLevel} · Critical=${Boolean(d?.isCritical || p.isCritical)}</div></div>
          <div class="kv-box"><div class="kv-label">物理工作集 / 总工作集</div><div class="kv-val mono">${fmtMb(p.privateWsMb)} / ${fmtMb(p.workingSetMb)}</div></div>
          <div class="kv-box"><div class="kv-label">虚拟提交 / 倒挂倍率</div><div class="kv-val mono">${fmtMb(p.commitMb)} (${p.commitRatio.toFixed(2)}×)</div></div>
          <div class="kv-box"><div class="kv-label">线程 / 句柄 / 基础优先级</div><div class="kv-val mono">${p.threads} / ${p.handles} / ${p.basePriority}</div></div>
          <div class="kv-box"><div class="kv-label">当前状态</div><div class="kv-val">${p.isSuspended ? '已挂起（登记于恢复账本）' : (p.isEcoMode ? '效率模式运行中' : '正常运行')}</div></div>
        </div>
      `;
    }
  }

  // ---------- Secondary Views ----------
  function renderHardwareView(snap) {
    const cpu = snap.cpu;
    setText('hwCpuSummary', `${cpu.brand} · 基准 ${cpu.baseClockGhz.toFixed(2)} GHz · 当前均值 ${cpu.currentFreqGhz.toFixed(2)} GHz · 效用 ${cpu.utilityPct.toFixed(0)}%`);

    const coreBody = document.getElementById('hwCoreTableBody');
    if (coreBody) {
      coreBody.innerHTML = cpu.cores.map(c => `
        <tr>
          <td class="mono"><strong>${esc(c.label)}</strong> (#${c.index})</td>
          <td><span class="tag ${c.cluster === 'P' ? 'info' : 'ok'}">${c.cluster === 'P' ? 'P-Core' : (c.cluster === 'E' ? 'E-Core' : 'Unified')}</span></td>
          <td class="num-col">${c.totalPct.toFixed(1)}%</td>
          <td class="num-col">${c.userPct.toFixed(1)}%</td>
          <td class="num-col">${c.kernelPurePct.toFixed(1)}%</td>
          <td class="num-col">${c.dpcPct.toFixed(1)}%</td>
          <td class="num-col">${c.isrPct.toFixed(1)}%</td>
          <td class="num-col">${c.freqGhz.toFixed(2)} GHz</td>
          <td class="num-col" style="color:var(--text-muted);">${c.tempC != null ? c.tempC + '°C' : 'N/A'}</td>
        </tr>`).join('');
    }

    const gpuBox = document.getElementById('hwGpuContainer');
    const gpuTag = document.getElementById('hwGpuSourceTag');
    if (gpuBox) {
      const devices = snap.gpu?.devices || [];
      if (gpuTag) gpuTag.textContent = devices.length ? `只读来源: ${devices[0].source}` : '按需探测中';
      if (devices.length === 0) {
        gpuBox.innerHTML = `<div class="code-box">正在按需只读探测 NVIDIA NVML (System32) / WDDM PDH GPU 计数器（或本机无可用 GPU 计数器）...</div>`;
      } else {
        gpuBox.innerHTML = devices.map(g => `
          <div class="kv-box">
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
              <strong>${esc(g.name)}</strong>
              <span class="tag info mono">${esc(g.source)}</span>
            </div>
            <div class="kv-grid">
              <div><div class="kv-label">GPU 引擎占用</div><div class="kv-val mono">${g.gpuUtilPct != null ? g.gpuUtilPct.toFixed(1) + '%' : 'N/A'}</div></div>
              <div><div class="kv-label">显存占用</div><div class="kv-val mono">${g.vramUsedGb != null ? `${g.vramUsedGb.toFixed(2)}${g.vramTotalGb != null ? ' / ' + g.vramTotalGb.toFixed(1) : ''} GB` : 'N/A'}</div></div>
              <div><div class="kv-label">核心温度</div><div class="kv-val mono">${g.tempC != null ? g.tempC + ' °C' : 'N/A'}</div></div>
              <div><div class="kv-label">实时功耗</div><div class="kv-val mono">${g.powerWatts != null ? g.powerWatts.toFixed(1) + ' W' : 'N/A'}</div></div>
            </div>
          </div>`).join('');
      }
    }

    const m = snap.memory;
    setText('hwMemSplitNote', m.hasDetailedStandbySplit ? 'PDH 细拆六分区已就绪' : 'Standby/Free 合并显示（不编假比例）');
    const memGrid = document.getElementById('hwMemLedgerGrid');
    if (memGrid) {
      const kvs = [
        ['活跃工作集', `${m.workingActiveGb.toFixed(2)} GB`],
        ['内存压缩 (Memory Compression)', `${m.compressedGb.toFixed(2)} GB`],
        ['已修改页 (Modified)', `${m.modifiedGb.toFixed(2)} GB`],
        [m.hasDetailedStandbySplit ? '备用缓存 (Standby)' : '系统可用与缓存', `${m.standbyGb.toFixed(2)} GB`],
        ['空闲与零页 (Free)', m.hasDetailedStandbySplit ? `${m.freeGb.toFixed(2)} GB` : '已合并至可用'],
        ['内核分页 / 非分页池', `${m.kernelPagedGb.toFixed(2)} / ${m.kernelNonPagedGb.toFixed(2)} GB`],
        ['虚拟提交 / 上限', `${m.commitChargeGb.toFixed(2)} / ${m.commitLimitGb.toFixed(2)} GB`],
        ['历史提交峰值 / 分页文件上限', `${m.commitPeakGb.toFixed(2)} / ${m.pagefileLimitGb.toFixed(2)} GB`]
      ];
      memGrid.innerHTML = kvs.map(([k, v]) => `<div class="kv-box"><div class="kv-label">${k}</div><div class="kv-val mono">${v}</div></div>`).join('');
    }

    const drives = snap.disk?.drives || [];
    setText('hwDiskCount', `${drives.length} 个活动盘符`);
    const diskBody = document.getElementById('hwDiskTableBody');
    if (diskBody) {
      diskBody.innerHTML = drives.map(d => `
        <tr>
          <td class="mono"><strong>${esc(d.name)}</strong> ${esc(d.label)}</td>
          <td class="num-col">${d.readMbSec.toFixed(2)}</td>
          <td class="num-col">${d.writeMbSec.toFixed(2)}</td>
          <td class="num-col">${Math.round(d.readIops + d.writeIops)}</td>
          <td class="num-col" style="color:${d.avgLatencyMs >= 25 ? 'var(--warning)' : ''}">${d.avgLatencyMs.toFixed(2)}</td>
          <td class="num-col">${d.queueDepth.toFixed(2)}</td>
          <td class="num-col">${d.totalGb > 0 ? `${d.freeGb.toFixed(0)} / ${d.totalGb.toFixed(0)} GB` : 'N/A'}</td>
        </tr>`).join('');
    }
  }

  function renderNetworkView(snap) {
    const net = snap.network;
    if (!net) return;
    setText('netAdapterSummary', `物理 ↓${net.physicalDownMbps.toFixed(2)} ↑${net.physicalUpMbps.toFixed(2)} Mbps · 环回 ${(net.loopbackDownMbps + net.loopbackUpMbps).toFixed(2)} Mbps · TCP ${net.activeTcpCount} / UDP ${net.activeUdpCount}`);

    const grid = document.getElementById('netAdaptersGrid');
    if (grid) {
      grid.innerHTML = (net.adapters || []).slice(0, 6).map(a => `
        <div class="kv-box">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
            <strong style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(a.name)}</strong>
            <span class="tag ${a.isLoopback ? 'info' : 'ok'}">${a.isLoopback ? '环回' : '物理'}</span>
          </div>
          <div class="card-sub" style="margin:3px 0 6px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(a.description)}</div>
          <div class="mono" style="font-size:12.5px;">↓ ${a.downMbps.toFixed(2)} / ↑ ${a.upMbps.toFixed(2)} Mbps</div>
          <div class="mono" style="font-size:11px;color:var(--text-muted);margin-top:2px;">累计 ↓${a.totalDownMb.toFixed(1)}M · ↑${a.totalUpMb.toFixed(1)}M${a.linkSpeedMbps > 0 ? ` · ${a.linkSpeedMbps}M 链路` : ''}</div>
        </div>`).join('');
    }

    const q = (state.netSearch || '').trim().toLowerCase();
    const conns = (net.connections || []).filter(c => {
      if (state.netDomain !== 'ALL' && c.domain !== state.netDomain) return false;
      if (!q) return true;
      const portQ = q.startsWith(':') ? q.slice(1) : q;
      return c.processName.toLowerCase().includes(q) ||
        String(c.pid).includes(q) ||
        String(c.localPort) === portQ ||
        String(c.remotePort) === portQ ||
        c.localAddress.toLowerCase().includes(q) ||
        c.remoteAddress.toLowerCase().includes(q);
    });

    const tbody = document.getElementById('netConnTableBody');
    if (tbody) {
      tbody.innerHTML = conns.slice(0, 150).map(c => `
        <tr>
          <td><strong>${esc(c.processName)}</strong></td>
          <td class="num-col">${c.pid}</td>
          <td class="mono">${esc(c.protocol)}</td>
          <td class="mono">${esc(c.state)}</td>
          <td><span class="tag ${c.domain === 'WAN' ? 'warn' : (c.domain === 'LAN' ? 'ok' : 'info')}">${esc(c.domain)}</span></td>
          <td class="mono">${esc(c.localAddress)}:${c.localPort}</td>
          <td class="mono">${esc(c.remoteAddress)}${c.remotePort ? ':' + c.remotePort : ''}</td>
        </tr>`).join('') || '<tr><td colspan="7" style="color:var(--text-muted);">无匹配连接记录</td></tr>';
    }
  }

  function loadStartupAndServices() {
    Bridge.invoke('startup.list').then(res => {
      if (res.ok && Array.isArray(res.data)) {
        state.startupItems = res.data;
        setText('badgeStartup', String(res.data.length));
        renderStartupTable();
      }
    });
    Bridge.invoke('service.list').then(res => {
      if (res.ok && Array.isArray(res.data)) {
        state.services = res.data;
        renderServiceTable();
      }
    });
  }

  function renderStartupTable() {
    const tbody = document.getElementById('startupTableBody');
    if (!tbody) return;
    const shortScope = (s) => ({
      HKCU_RUN: 'HKCU',
      HKLM_RUN: 'HKLM',
      HKLM_RUN32: 'WOW64',
      USER_STARTUP: '用户启动夹',
      COMMON_STARTUP: '公共启动夹'
    }[s] || s);

    tbody.innerHTML = state.startupItems.map((item, idx) => `
      <tr>
        <td style="max-width:190px;">
          <div class="proc-name-main" title="${esc(item.name)}">${esc(item.name)}</div>
          <div class="proc-meta-sub mono" style="max-width:180px;" title="${esc(item.command)}">${esc(item.command)}</div>
        </td>
        <td><span class="tag" title="${esc(item.scopeLabel)}">${esc(shortScope(item.scope))}</span></td>
        <td><span class="tag ${item.enabled ? 'ok' : 'warn'}">${item.enabled ? '已启用' : '已禁用'}</span></td>
        <td class="num-col">
          <button class="tool-btn" data-startup-idx="${idx}" style="height:26px;">${item.enabled ? '禁用' : '启用'}</button>
        </td>
      </tr>`).join('') || '<tr><td colspan="4" style="color:var(--text-muted);">当前未发现注册表或启动文件夹项</td></tr>';

    tbody.querySelectorAll('[data-startup-idx]').forEach(btn => {
      btn.addEventListener('click', () => {
        const item = state.startupItems[Number(btn.dataset.startupIdx)];
        if (!item) return;
        Bridge.invoke('startup.toggle', { scope: item.scope, name: item.name, enable: !item.enabled }).then(res => {
          showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
          if (res.ok) loadStartupAndServices();
        });
      });
    });
  }

  function renderServiceTable() {
    const tbody = document.getElementById('serviceTableBody');
    if (!tbody) return;
    const q = (state.serviceSearch || '').trim().toLowerCase();
    const filtered = state.services.filter(s =>
      !q || s.name.toLowerCase().includes(q) || s.displayName.toLowerCase().includes(q) || String(s.pid) === q
    );

    tbody.innerHTML = filtered.slice(0, 140).map(s => `
      <tr>
        <td style="max-width:260px;">
          <div class="proc-name-main">${esc(s.name)} ${s.isCritical ? '<span class="tag danger">关键锁</span>' : ''}</div>
          <div class="proc-meta-sub">${esc(s.displayName)}</div>
        </td>
        <td class="num-col">${s.pid || '-'}</td>
        <td><span class="tag ${s.status === 'Running' ? 'ok' : ''}">${esc(s.status)}</span></td>
        <td class="num-col">
          ${s.status === 'Running'
            ? `<button class="tool-btn danger" data-svc-stop="${esc(s.name)}" ${s.isCritical ? 'disabled' : ''} style="height:26px;">停止</button>`
            : `<button class="tool-btn" data-svc-start="${esc(s.name)}" style="height:26px;">启动</button>`}
        </td>
      </tr>`).join('') || '<tr><td colspan="4" style="color:var(--text-muted);">无匹配服务</td></tr>';

    tbody.querySelectorAll('[data-svc-stop]').forEach(btn => {
      btn.addEventListener('click', () => {
        Bridge.invoke('service.stop', { name: btn.dataset.svcStop }).then(res => {
          showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
          if (res.ok) setTimeout(loadStartupAndServices, 400);
        });
      });
    });
    tbody.querySelectorAll('[data-svc-start]').forEach(btn => {
      btn.addEventListener('click', () => {
        Bridge.invoke('service.start', { name: btn.dataset.svcStart }).then(res => {
          showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
          if (res.ok) setTimeout(loadStartupAndServices, 400);
        });
      });
    });
  }

  function renderSpikesTable(spikes) {
    setText('spikeCountLabel', `${spikes.length} 条`);
    const tbody = document.getElementById('spikeTableBody');
    if (!tbody) return;
    tbody.innerHTML = spikes.map(s => `
      <tr>
        <td class="mono">${esc(s.timeLabel)}</td>
        <td><span class="tag danger">${esc(s.kind)}</span></td>
        <td>${esc(s.summary)}</td>
        <td class="num-col mono">${esc(s.culpritName)} (${s.culpritPid})</td>
      </tr>`).join('') || '<tr><td colspan="4" style="color:var(--text-muted);">暂未捕获异常尖峰（CPU ≥85% / 提交 ≥85% / 磁盘 ≥400 MB/s 自动记档）</td></tr>';
  }

  function refreshSuspendedBanner(initialList) {
    const apply = (list) => {
      const banner = document.getElementById('recoveryBanner');
      const txt = document.getElementById('recoveryBannerText');
      if (!banner || !txt) return;
      if (Array.isArray(list) && list.length > 0) {
        txt.textContent = `⚠ 检测到 ${list.length} 个由核鉴挂起且仍在冻结中的进程（${list.map(x => `${x.name}:${x.pid}`).slice(0, 3).join(', ')}），可随时一键安全恢复。`;
        banner.classList.add('visible');
      } else {
        banner.classList.remove('visible');
      }
    };

    if (Array.isArray(initialList)) {
      apply(initialList);
    } else if (state.snapshot) {
      const susp = (state.snapshot.processes || []).filter(p => p.isSuspended);
      apply(susp);
    }
  }

  // ---------- Ctrl+K Command Palette ----------
  const paletteCommands = [
    { label: '冻结 / 恢复实时采样', key: 'Space', run: toggleFreeze },
    { label: '切换到：总览与进程', key: '1', run: () => switchView('overview') },
    { label: '切换到：硬件与性能 (GPU)', key: '2', run: () => switchView('hardware') },
    { label: '切换到：网络与端口', key: '3', run: () => switchView('network') },
    { label: '切换到：启动与服务', key: '4', run: () => switchView('startup') },
    { label: '切换到：档案与设置', key: '5', run: () => switchView('settings') },
    { label: '筛选：虚拟内存倒挂大户 (Commit/WS ≥ 3×)', key: '', run: () => { switchView('overview'); setCategory('inversion'); } },
    { label: '配色：深空冷青遥测 (Telemetry Dark)', key: '', run: () => saveSettingsPatch({ palette: 'telemetry', theme: 'dark' }) },
    { label: '配色：砺行精密黑金 (Gold Dark)', key: '', run: () => saveSettingsPatch({ palette: 'gold', theme: 'dark' }) },
    { label: '配色：昼间铂金白 (Gold Light)', key: '', run: () => saveSettingsPatch({ palette: 'gold', theme: 'light' }) },
    { label: '复位 3D 光学晶格视角', key: '', run: () => core3D?.resetView() }
  ];

  function openCmdPalette() {
    const modal = document.getElementById('cmdModal');
    const input = document.getElementById('cmdInput');
    if (!modal || !input) return;
    modal.classList.add('open');
    input.value = '';
    renderCmdList('');
    input.focus();
  }

  function closeCmdPalette() {
    document.getElementById('cmdModal')?.classList.remove('open');
  }

  function renderCmdList(query) {
    const list = document.getElementById('cmdList');
    if (!list) return;
    const q = (query || '').trim().toLowerCase();
    const items = paletteCommands.filter(c => !q || c.label.toLowerCase().includes(q));
    list.innerHTML = items.map((c, idx) => `
      <button class="cmd-item" data-cmd-idx="${idx}">
        <span>${esc(c.label)}</span>
        <span class="mono" style="color:var(--text-muted);font-size:11px;">${esc(c.key)}</span>
      </button>`).join('');
    list.querySelectorAll('[data-cmd-idx]').forEach(btn => {
      btn.addEventListener('click', () => {
        const item = items[Number(btn.dataset.cmdIdx)];
        closeCmdPalette();
        if (item) item.run();
      });
    });
  }

  function toggleFreeze() {
    if (state.streamState === 'REPLAY') {
      exitReplay();
      return;
    }
    const nextPaused = state.streamState !== 'FROZEN';
    state.streamState = nextPaused ? 'FROZEN' : 'LIVE';
    updateStreamBadge();
    Bridge.invoke('telemetry.pause', { paused: nextPaused });
  }

  function exitReplay() {
    state.replayOffsetSec = 0;
    state.streamState = 'LIVE';
    updateStreamBadge();
    syncHostViewState();
  }

  function setCategory(cat) {
    state.category = cat;
    document.querySelectorAll('#categoryPills [data-cat]').forEach(b => {
      b.setAttribute('aria-pressed', String(b.dataset.cat === cat));
    });
    syncHostViewState();
  }

  // ---------- Event Wiring ----------
  function initUI() {
    core3D = new Viz.CoreMatrix3D(document.getElementById('canvasCore3D'), {
      onWake: wake3D,
      onHover: (coreIdx, mx, my) => {
        const tip = document.getElementById('core3dTooltip');
        if (!tip) return;
        if (coreIdx === null || !state.snapshot) {
          tip.style.display = 'none';
          return;
        }
        const c = state.snapshot.cpu.cores.find(x => x.index === coreIdx);
        if (!c) { tip.style.display = 'none'; return; }
        tip.innerHTML = `<strong>${esc(c.label)}</strong> (${c.cluster === 'P' ? 'P-Core' : (c.cluster === 'E' ? 'E-Core' : 'Core')})<br>` +
          `总 ${c.totalPct.toFixed(1)}% · 用户 ${c.userPct.toFixed(1)}% · 内核 ${c.kernelPurePct.toFixed(1)}% · DPC ${c.dpcPct.toFixed(1)}%<br>` +
          `频率 ${c.freqGhz.toFixed(2)} GHz · 温度 N/A`;
        tip.style.display = 'block';
        tip.style.left = `${Math.min(mx + 14, 280)}px`;
        tip.style.top = `${Math.max(8, my - 12)}px`;
      },
      onSelect: (coreIdx) => {
        state.coreFilterIndex = coreIdx;
        setText('core3dHint', coreIdx !== null
          ? `已按核心 #${coreIdx} 活跃负载筛选进程（再次点击空白处取消）`
          : '左键拖拽 360° 旋转 · 滚轮缩放 · 点击晶柱按核心活跃集群筛选进程（核温无 Ring0 驱动诚实标 N/A）');
        syncHostViewState();
      }
    });

    memViz = new Viz.MemoryDualChamberViz(document.getElementById('canvasMemChamber'));
    diskViz = new Viz.DiskOscilloscopeViz(document.getElementById('canvasDiskScope'));
    netViz = new Viz.NetworkSpectrumViz(document.getElementById('canvasNetSpec'));
    timelineViz = new Viz.TimelineScrubberViz(document.getElementById('canvasTimeline'), (offsetSec) => {
      if (offsetSec <= 0) {
        exitReplay();
      } else {
        state.replayOffsetSec = offsetSec;
        state.streamState = 'REPLAY';
        updateStreamBadge();
        syncHostViewState();
      }
    });

    // Topbar controls
    document.getElementById('btnFreeze')?.addEventListener('click', toggleFreeze);
    document.getElementById('btnBackLive')?.addEventListener('click', exitReplay);
    document.getElementById('btnReset3D')?.addEventListener('click', () => core3D.resetView());
    document.getElementById('btnCmdPalette')?.addEventListener('click', openCmdPalette);
    document.getElementById('btnFilterInversion')?.addEventListener('click', () => setCategory(state.category === 'inversion' ? 'all' : 'inversion'));

    document.querySelectorAll('[data-theme-preset]').forEach(btn => {
      btn.addEventListener('click', () => {
        const p = btn.dataset.themePreset;
        if (p === 'cyan') saveSettingsPatch({ palette: 'telemetry', theme: 'dark' });
        else if (p === 'gold') saveSettingsPatch({ palette: 'gold', theme: 'dark' });
        else saveSettingsPatch({ palette: 'gold', theme: 'light' });
      });
    });

    document.getElementById('btnA11y')?.addEventListener('click', () => {
      saveSettingsPatch({ a11y: state.settings.a11y === 'color-vision' ? 'standard' : 'color-vision' });
    });
    document.getElementById('btnReducedMotion')?.addEventListener('click', () => {
      saveSettingsPatch({ reducedMotion: !state.reducedMotion });
    });

    // Core cluster filter buttons
    document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(btn => {
      btn.addEventListener('click', () => {
        const cl = btn.dataset.cluster;
        document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => b.setAttribute('aria-pressed', String(b === btn)));
        core3D.setFilterMode(cl);
        state.clusterFilter = cl === 'all' ? null : cl;
        syncHostViewState();
      });
    });

    // Nav rail
    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      btn.addEventListener('click', () => switchView(btn.dataset.view));
    });

    // Process search & filters
    let searchTimer = 0;
    document.getElementById('procSearch')?.addEventListener('input', (e) => {
      state.search = e.target.value || '';
      clearTimeout(searchTimer);
      searchTimer = setTimeout(syncHostViewState, 120);
    });

    document.querySelectorAll('#categoryPills [data-cat]').forEach(btn => {
      btn.addEventListener('click', () => setCategory(btn.dataset.cat));
    });

    // Sortable table headers
    document.querySelectorAll('#view-overview thead th[data-sort]').forEach(th => {
      th.addEventListener('click', () => {
        const key = th.dataset.sort;
        if (state.sortBy === key) state.sortDesc = !state.sortDesc;
        else { state.sortBy = key; state.sortDesc = key !== 'name' && key !== 'pid'; }

        document.querySelectorAll('#view-overview thead th[data-sort]').forEach(h => {
          h.classList.toggle('sorted', h === th);
          h.textContent = h.textContent.replace(/[ ▲▼]+$/, '') + (h === th ? (state.sortDesc ? ' ▼' : ' ▲') : '');
        });
        syncHostViewState();
      });
    });

    // Hover Order Lock on process table tbody (400ms graceful unlock)
    const tbody = document.getElementById('procTableBody');
    const lockBar = document.getElementById('orderLockBar');
    tbody?.addEventListener('pointerenter', () => {
      clearTimeout(state.unlockTimer);
      state.orderState = 'HOVER_LOCKED';
      lockBar?.classList.add('visible');
    });
    tbody?.addEventListener('pointerleave', () => {
      clearTimeout(state.unlockTimer);
      state.unlockTimer = setTimeout(() => {
        state.orderState = 'AUTO';
        lockBar?.classList.remove('visible');
        if (state.snapshot) patchProcessTable(state.snapshot);
      }, 400);
    });

    // Drawer wiring
    document.getElementById('btnCloseDrawer')?.addEventListener('click', closeInspectorDrawer);
    document.getElementById('drawerBackdrop')?.addEventListener('click', closeInspectorDrawer);
    document.querySelectorAll('.drawer-tab[data-dtab]').forEach(tab => {
      tab.addEventListener('click', () => {
        state.drawerTab = tab.dataset.dtab;
        document.querySelectorAll('.drawer-tab[data-dtab]').forEach(t => t.setAttribute('aria-selected', String(t === tab)));
        renderDrawerTabContent();
      });
    });

    // Recovery banner
    document.getElementById('btnResumeAllLedger')?.addEventListener('click', () => {
      Bridge.invoke('process.resumeAllLedger').then(res => {
        showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
        if (res.ok) document.getElementById('recoveryBanner')?.classList.remove('visible');
      });
    });
    document.getElementById('btnDismissBanner')?.addEventListener('click', () => {
      document.getElementById('recoveryBanner')?.classList.remove('visible');
    });

    // Network view filters
    document.getElementById('netConnSearch')?.addEventListener('input', (e) => {
      state.netSearch = e.target.value || '';
      if (state.snapshot) renderNetworkView(state.snapshot);
    });
    document.querySelectorAll('#netDomainPills [data-domain]').forEach(btn => {
      btn.addEventListener('click', () => {
        state.netDomain = btn.dataset.domain;
        document.querySelectorAll('#netDomainPills [data-domain]').forEach(b => b.setAttribute('aria-pressed', String(b === btn)));
        if (state.snapshot) renderNetworkView(state.snapshot);
      });
    });

    // Startup & Services view
    document.getElementById('btnRefreshStartup')?.addEventListener('click', loadStartupAndServices);
    document.getElementById('btnRefreshServices')?.addEventListener('click', loadStartupAndServices);
    document.getElementById('serviceSearch')?.addEventListener('input', (e) => {
      state.serviceSearch = e.target.value || '';
      renderServiceTable();
    });

    // Settings view controls
    document.getElementById('btnToggleAutoStart')?.addEventListener('click', () => {
      const target = !state.autoStart.enabled;
      Bridge.invoke('autostart.set', { enable: target }).then(res => {
        showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
        if (res.ok && res.data) {
          state.autoStart = res.data;
          syncSettingsControls();
        }
      });
    });

    document.querySelectorAll('#trayStyleSeg [data-tray]').forEach(btn => {
      btn.addEventListener('click', () => saveSettingsPatch({ trayStyle: btn.dataset.tray }));
    });

    document.getElementById('selIdleDispose')?.addEventListener('change', (e) => {
      saveSettingsPatch({ l2IdleDisposeSec: Number(e.target.value) });
    });

    document.getElementById('btnToggleGpuAccel')?.addEventListener('click', () => {
      saveSettingsPatch({ hardwareGpuAccel: !state.settings.hardwareGpuAccel });
      showToast('已更新 GPU 硬件加速开关，关闭并重新打开主控台后生效。', 'ok');
    });

    document.getElementById('btnClearCache')?.addEventListener('click', () => {
      Bridge.invoke('cache.clear').then(res => showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err'));
    });

    // Command palette modal
    document.getElementById('cmdModal')?.addEventListener('click', (e) => {
      if (e.target.id === 'cmdModal') closeCmdPalette();
    });
    document.getElementById('cmdInput')?.addEventListener('input', (e) => renderCmdList(e.target.value));

    // Global keyboard shortcuts
    window.addEventListener('keydown', (e) => {
      const inInput = ['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName);
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        openCmdPalette();
        return;
      }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
        e.preventDefault();
        switchView('overview');
        document.getElementById('procSearch')?.focus();
        return;
      }
      if (e.key === 'Escape') {
        if (document.getElementById('cmdModal')?.classList.contains('open')) { closeCmdPalette(); return; }
        if (state.selectedKey) { closeInspectorDrawer(); return; }
        if (state.streamState === 'REPLAY') { exitReplay(); return; }
      }
      if (inInput) return;

      if (e.code === 'Space') {
        e.preventDefault();
        toggleFreeze();
      } else if (e.key === '/') {
        e.preventDefault();
        switchView('overview');
        document.getElementById('procSearch')?.focus();
      } else if (e.key >= '1' && e.key <= '6') {
        const views = ['overview', 'hardware', 'network', 'startup', 'settings', 'about'];
        switchView(views[Number(e.key) - 1]);
      }
    });

    // Resize redraw
    let resizeTimer = 0;
    window.addEventListener('resize', () => {
      clearTimeout(resizeTimer);
      resizeTimer = setTimeout(() => {
        redrawEventDrivenCanvases();
        wake3D();
      }, 100);
    });

    // Host push listeners
    Bridge.on('telemetry', (msg) => {
      if (state.streamState === 'LIVE' && msg.data) {
        onTelemetrySnapshot(msg.data, true);
      }
    });

    Bridge.on('lifecycle', (msg) => {
      state.lifecyclePaused = msg.state === 'paused';
      if (state.lifecyclePaused) stop3DRaf();
      else {
        redrawEventDrivenCanvases();
        wake3D();
      }
    });

    Bridge.on('focusProcess', (msg) => {
      switchView('overview');
      const found = (state.snapshot?.processes || []).find(p => p.pid === msg.pid);
      if (found) {
        openInspectorDrawer(found);
      } else if (msg.pid) {
        openInspectorDrawer({
          key: `${msg.pid}:${msg.createTime || 0}`,
          pid: msg.pid,
          parentPid: 0,
          createTime: msg.createTime || 0,
          name: `PID ${msg.pid}`,
          riskLevel: 'L0',
          isSelfOrOwned: false,
          isCritical: false,
          isSuspended: false,
          isEcoMode: false,
          cpuPct: 0,
          equivCores: 0,
          privateWsMb: 0,
          workingSetMb: 0,
          commitMb: 0,
          commitRatio: 1,
          ioReadMbSec: 0,
          ioWriteMbSec: 0,
          threads: 0,
          handles: 0,
          basePriority: 8
        });
      }
    });

    // Read-only test automation hooks for --verify-offscreen visual verification
    window.__coreSpecTest = {
      switchView: (v) => { closeInspectorDrawer(); switchView(v); return true; },
      openFirstDrawer: () => {
        const list = state.snapshot?.processes || [];
        const pick = list.find(p => p.riskLevel === 'L0' && p.pid > 4) || list[0];
        if (pick) openInspectorDrawer(pick);
        return Boolean(pick);
      },
      setThemeAndView: (palette, theme, view) => {
        closeInspectorDrawer();
        state.settings.palette = palette;
        state.settings.theme = theme;
        applyTheme(palette, theme, state.settings.a11y, state.reducedMotion);
        if (view) switchView(view);
        return true;
      }
    };

    // Bootstrap handshake with native host
    Bridge.invoke('ui.ready').then(res => {
      if (res.ok && res.data) {
        if (res.data.settings) Object.assign(state.settings, res.data.settings);
        if (res.data.autoStart) state.autoStart = res.data.autoStart;
        state.topology = res.data.topology || null;
        applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
        syncSettingsControls();
        refreshSuspendedBanner(res.data.suspendedLedger);
        if (res.data.snapshot) onTelemetrySnapshot(res.data.snapshot, true);
      }
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initUI);
  } else {
    initUI();
  }
})();
