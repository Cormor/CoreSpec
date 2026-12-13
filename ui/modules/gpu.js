/* CoreSpec v2 — GPU Overview Quadrant & 900px Single-Screen GPU Cockpit
 * Exports: window.CoreSpecGpu (classic script, textContent-only, zero-GPU SVG sparklines)
 */
(function (root) {
  'use strict';

  const SVG_NS = 'http://www.w3.org/2000/svg';
  const WINDOW_MS = 60000;
  const MAX_GAP_MS = 3500;
  const ENGINE_LABELS = Object.freeze({
    '3d': '3D 渲染', '3d render': '3D 渲染', 'high priority 3d': '高优 3D',
    'copy': '显存复制', 'copy 0': '显存复制', 'copy 1': '显存复制 1',
    'video decode': '视频解码', 'videodecode': '视频解码',
    'video encode': '视频编码', 'videoencode': '视频编码',
    'video processing': '视频处理', 'videoprocessing': '视频处理',
    'compute': '通用计算', 'compute 0': '通用计算', 'compute 1': '通用计算 1', 'high priority compute': '高优计算',
    'jpeg': 'JPEG 解码', 'jpeg decode': 'JPEG 解码',
    'optical flow': '光流加速', 'opticalflow': '光流加速',
    'security': '安全引擎', 'vr': 'VR 渲染', 'overlay': '合成叠加',
    'gdi render': 'GDI 渲染', 'graphics_1': '图形引擎', 'cuda': 'CUDA 计算'
  });

  function translateEngine(type) {
    if (!type) return '—';
    const raw = String(type).trim(), key = raw.toLowerCase();
    if (ENGINE_LABELS[key]) return ENGINE_LABELS[key];
    if (key.startsWith('copy')) return '显存复制';
    if (key.startsWith('compute')) return '通用计算';
    if (key.startsWith('video decode')) return '视频解码';
    if (key.startsWith('video encode')) return '视频编码';
    return key.startsWith('video') ? '视频处理' : raw;
  }

  function el(tag, cls, text, ...children) {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text != null) n.textContent = String(text);
    if (tag === 'button') n.type = 'button';
    if (children.length) n.append(...children);
    return n;
  }

  function sparkSvg(cls, w, h) {
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('class', `lx-sparkline ${cls}`);
    svg.setAttribute('viewBox', `0 0 ${w} ${h}`);
    svg.setAttribute('aria-hidden', 'true');
    const path = document.createElementNS(SVG_NS, 'path');
    svg.append(path);
    return { svg, path };
  }

  const isNum = v => typeof v === 'number' && Number.isFinite(v);
  const setText = (n, v) => { const s = v == null ? '—' : String(v); if (n && n.textContent !== s) n.textContent = s; };
  const formatPct = v => isNum(v) ? `${v.toFixed(v >= 10 || v === 0 ? 0 : 1)}%` : '—';
  const formatMb = mb => !isNum(mb) ? '—' : (mb >= 1024 ? `${(mb / 1024).toFixed(mb >= 10240 ? 1 : 2)} GiB` : `${Math.round(mb)} MiB`);
  const formatPair = (u, t) => (!isNum(u) && !isNum(t)) ? '—' : `${formatMb(u)} / ${formatMb(t)}`;
  const ratio = (u, t) => (isNum(u) && isNum(t) && t > 0) ? Math.max(0, Math.min(1, u / t)) : 0;

  function sparkD(pts, w, h, now) {
    const fn = root.LixingComponents && root.LixingComponents.sparklinePath;
    return fn && pts && pts.length ? fn(pts, { width: w, height: h, min: 0, max: 100, from: now - WINDOW_MS, to: now, maxGapMs: MAX_GAP_MS }) : '';
  }

  function makeVramBar(label, secondary) {
    const val = el('span', 'gpu-vram-val mono', '—');
    const fill = el('div', secondary ? 'lx-meter-fill-sec gpu-vram-fill' : 'lx-meter-fill gpu-vram-fill');
    const wrap = el('div', 'gpu-vram-item', null,
      el('div', 'gpu-vram-top', null, el('span', 'gpu-vram-label', label), val),
      el('div', 'lx-meter-track gpu-vram-track', null, fill));
    return { wrap, val, fill };
  }

  function updateVram(ded, shr, dev) {
    setText(ded.val, formatPair(dev.dedicatedUsedMb, dev.dedicatedTotalMb));
    ded.fill.style.transform = `scaleX(${ratio(dev.dedicatedUsedMb, dev.dedicatedTotalMb)})`;
    setText(shr.val, formatPair(dev.sharedUsedMb, dev.sharedLimitMb));
    shr.fill.style.transform = `scaleX(${ratio(dev.sharedUsedMb, dev.sharedLimitMb)})`;
  }

  function createController(opts = {}) {
    const { overviewHost = null, detailHost = null } = opts;
    const onSelectProcess = typeof opts.onSelectProcess === 'function' ? opts.onSelectProcess : () => {};
    const onJumpDetail = typeof opts.onJumpDetail === 'function' ? opts.onJumpDetail : () => {};
    const isProtected = typeof opts.isProtectedProcess === 'function'
      ? opts.isProtectedProcess
      : p => Boolean(p && (p.pid <= 4 || /^(dwm|csrss|smss|wininit|winlogon|services|lsass|audiodg)\.exe$/i.test(p.name || '')));

    const history = new Map();
    let selectedId = null, engineFilter = null, procQuery = '', last = null, ov = null, dt = null;

    function pushSample(gpu) {
      if (!gpu || !Array.isArray(gpu.devices) || !isNum(gpu.sampledAtMs)) return;
      const now = gpu.sampledAtMs, cutoff = now - WINDOW_MS;
      for (const dev of gpu.devices) {
        if (!dev || !dev.id) continue;
        let rec = history.get(dev.id);
        if (!rec) history.set(dev.id, rec = { lastT: -1, main: [], engines: new Map() });
        if (now <= rec.lastT) continue;
        rec.lastT = now;
        rec.main.push({ t: now, v: isNum(dev.utilizationPct) ? dev.utilizationPct : null });
        while (rec.main.length && rec.main[0].t < cutoff) rec.main.shift();
        for (const eng of (dev.engines || [])) {
          if (!eng || !eng.type) continue;
          let arr = rec.engines.get(eng.type);
          if (!arr) rec.engines.set(eng.type, arr = []);
          arr.push({ t: now, v: isNum(eng.utilPct) ? eng.utilPct : null });
          while (arr.length && arr[0].t < cutoff) arr.shift();
        }
      }
    }

    function pickDevice(devices) {
      if (!devices || !devices.length) return null;
      const dev = (selectedId && devices.find(d => d.id === selectedId)) || devices[0];
      selectedId = dev.id;
      return dev;
    }

    function syncSelect(host, state, devices, current) {
      if (!host) return;
      host.hidden = devices.length <= 1;
      if (host.hidden) return;
      const sig = devices.map(d => `${d.id}:${d.name}`).join('|');
      const items = devices.map((d, i) => ({ value: d.id, label: `GPU ${i} · ${d.name}` }));
      if (state.sig !== sig) {
        state.sig = sig;
        if (state.inst && state.inst.update) state.inst.update(items, current.id);
        else if (root.LixingComponents && root.LixingComponents.Select) {
          host.replaceChildren();
          state.inst = new root.LixingComponents.Select(host, {
            label: '选择物理显卡', value: current.id, options: items,
            onChange: v => { selectedId = v; engineFilter = null; if (last) renderCurrent(last.gpu, last.mode); }
          });
        }
      } else if (state.inst && state.inst.value !== current.id && state.inst.update) state.inst.update(items, current.id);
    }

    function devProcs(gpu, dev) {
      return (gpu.processes || []).filter(p => !dev.id || !p.deviceId || p.deviceId === dev.id)
        .sort((a, b) => (b.utilPct || 0) - (a.utilPct || 0) || (b.dedicatedMb || 0) - (a.dedicatedMb || 0));
    }

    function buildOverview() {
      const nameEl = el('div', 'gpu-ov-name'), selectHost = el('div', 'gpu-dev-select'), metaEl = el('div', 'gpu-ov-meta mono');
      selectHost.hidden = true;
      const head = el('div', 'gpu-ov-head', null, nameEl, selectHost, metaEl);
      const pctEl = el('div', 'gpu-ov-pct mono', '—'), subEl = el('div', 'gpu-ov-sub', '等待采样…');
      const { svg, path: sparkPath } = sparkSvg('gpu-ov-spark', 180, 42);
      const hero = el('div', 'gpu-ov-hero', null, el('div', 'gpu-ov-readout', null, pctEl, subEl), svg);
      const ded = makeVramBar('专用显存', false), shr = makeVramBar('共享显存', true);
      const vram = el('div', 'gpu-vram-bars', null, ded.wrap, shr.wrap);
      const engStrip = el('div', 'gpu-ov-engines mono'), topProcs = el('div', 'gpu-ov-procs');
      const empty = el('div', 'gpu-empty', '暂未检测到可用物理显卡或正在初始化采样…'); empty.hidden = true;
      overviewHost.replaceChildren(el('div', 'gpu-ov', null, head, hero, vram, engStrip, topProcs, empty));
      return { head, nameEl, selectHost, selectState: {}, metaEl, hero, pctEl, subEl, sparkPath, vram, ded, shr, engStrip, topProcs, empty };
    }

    function buildDetail() {
      const devTitle = el('div', 'gpu-cockpit-title'), selectHost = el('div', 'gpu-dev-select'), specMeta = el('div', 'gpu-cockpit-meta mono');
      selectHost.hidden = true;
      const bar = el('div', 'gpu-cockpit-bar', null, devTitle, selectHost, specMeta);
      const mainPct = el('span', 'gpu-main-pct mono', '—'), mainEng = el('span', 'gpu-main-eng', '最忙引擎');
      const { svg: mainSvg, path: mainPath } = sparkSvg('gpu-main-spark', 360, 88);
      const mainBox = el('div', 'gpu-main-box', null, el('div', 'gpu-main-head', null, mainPct, mainEng), mainSvg,
        el('div', 'gpu-axis mono', null, el('span', '', '-60s'), el('span', '', '-30s'), el('span', '', '现在')));
      const engList = el('div', 'gpu-engine-list');
      const trendRow = el('div', 'gpu-trend-row', null, mainBox, el('div', 'gpu-engines-box', null, el('div', 'gpu-box-caption', 'GPU 引擎（点击筛选下方进程）'), engList));
      const ded = makeVramBar('专用显存', false), shr = makeVramBar('共享显存', true);
      const vramRow = el('div', 'gpu-vram-bars gpu-vram-bars--wide', null, ded.wrap, shr.wrap);
      const sensorCells = [];
      const sensorGrid = el('div', 'gpu-sensor-grid', null, ...['核心温度', '热点温度', '实时功耗', '核心频率', '显存频率', '风扇转速'].map(k => {
        const v = el('strong', 'gpu-sensor-v mono', '—'); sensorCells.push(v);
        return el('div', 'gpu-sensor-cell', null, el('span', 'gpu-sensor-k', k), v);
      }));
      const procTitle = el('span', 'gpu-proc-title', '活跃 GPU 进程');
      const filterChip = el('button', 'pill-chip gpu-filter-chip'); filterChip.hidden = true;
      filterChip.addEventListener('click', () => { engineFilter = null; if (last) renderDetail(last.gpu); });
      const search = el('input', 'lx-input gpu-proc-search');
      search.type = 'search'; search.placeholder = '筛选活跃 GPU 进程…'; search.setAttribute('aria-label', '筛选活跃 GPU 进程');
      search.addEventListener('input', () => { procQuery = search.value.trim().toLowerCase(); if (last) renderDetail(last.gpu); });
      const tbody = el('tbody');
      const cols = [['进程', ''], ['PID', 'lx-table__num'], ['GPU', 'lx-table__num'], ['活跃引擎', ''], ['专用显存', 'lx-table__num'], ['共享显存', 'lx-table__num'], ['操作', 'lx-table__num']];
      const thead = el('thead', null, null, el('tr', null, null, ...cols.map(([h, c]) => { const th = el('th', c, h); th.scope = 'col'; return th; })));
      const procSection = el('div', 'gpu-proc-section', null,
        el('div', 'gpu-proc-bar', null, procTitle, filterChip, search, el('span', 'gpu-proc-note', '共享显存可能跨进程重复计入')),
        el('div', 'lx-table-scroll gpu-proc-scroll', null, el('table', 'lx-table lx-table--sticky lx-table--compact gpu-proc-table', null, thead, tbody)));
      const empty = el('div', 'gpu-empty', '暂未检测到可用物理显卡或正在初始化采样…'); empty.hidden = true;
      detailHost.replaceChildren(el('div', 'gpu-page', null, bar, trendRow, vramRow, sensorGrid, procSection, empty));
      return { bar, devTitle, selectHost, selectState: {}, specMeta, trendRow, mainPct, mainEng, mainPath, engList, engineRows: new Map(), vramRow, ded, shr, sensorGrid, sensorCells, procSection, procTitle, filterChip, tbody, empty };
    }

    function renderOverview(gpu) {
      if (!overviewHost) return;
      if (!ov) ov = buildOverview();
      const devices = (gpu && Array.isArray(gpu.devices)) ? gpu.devices : [], dev = pickDevice(devices), ok = Boolean(dev);
      ov.head.hidden = ov.hero.hidden = ov.vram.hidden = ov.engStrip.hidden = ov.topProcs.hidden = !ok;
      ov.empty.hidden = ok;
      if (!ok) return;
      const s = dev.sensors || {}, now = isNum(gpu.sampledAtMs) ? gpu.sampledAtMs : Date.now(), rec = history.get(dev.id);
      ov.nameEl.hidden = devices.length > 1;
      setText(ov.nameEl, dev.name || '物理显卡');
      syncSelect(ov.selectHost, ov.selectState, devices, dev);
      setText(ov.metaEl, [dev.pciLocation && `PCI ${dev.pciLocation}`, isNum(s.tempC) && `${Math.round(s.tempC)}°C`, isNum(s.powerW) && `${Math.round(s.powerW)}W`, isNum(s.fanPct) && `风扇 ${Math.round(s.fanPct)}%`].filter(Boolean).join(' · ') || (dev.isIntegrated ? '集成显卡' : '独立显卡'));
      setText(ov.pctEl, formatPct(dev.utilizationPct));
      setText(ov.subEl, dev.busiestEngine ? `${translateEngine(dev.busiestEngine)} · 最忙引擎` : (gpu.available ? '采样中…' : '指标不可用'));
      ov.sparkPath.setAttribute('d', sparkD(rec && rec.main, 180, 42, now));
      updateVram(ov.ded, ov.shr, dev);
      ov.engStrip.replaceChildren(...(dev.engines || []).slice(0, 4).map(e => el('span', 'gpu-ov-eng-chip', null, el('span', '', translateEngine(e.type)), el('strong', '', formatPct(e.utilPct)))));
      const procs = devProcs(gpu, dev).slice(0, 3);
      ov.topProcs.replaceChildren(...(procs.length ? procs.map(p => {
        const btn = el('button', 'gpu-ov-proc-row', null, el('span', 'gpu-ov-proc-name', p.name || `PID ${p.pid}`), el('span', 'gpu-ov-proc-eng', translateEngine(p.primaryEngine)), el('span', 'gpu-ov-proc-stat mono', `${formatPct(p.utilPct)} · ${formatMb(p.dedicatedMb)}`));
        btn.addEventListener('click', () => onSelectProcess({ pid: p.pid, createTime: String(p.createTime ?? ''), name: p.name || '', focusGpuPriority: true }));
        return btn;
      }) : [(() => { const b = el('button', 'gpu-ov-proc-empty', '当前无活跃 GPU 进程 · 查看显卡详页 →'); b.addEventListener('click', () => onJumpDetail(dev.id)); return b; })()]));
    }

    function renderDetail(gpu) {
      if (!detailHost) return;
      if (!dt) dt = buildDetail();
      const devices = (gpu && Array.isArray(gpu.devices)) ? gpu.devices : [], dev = pickDevice(devices), ok = Boolean(dev);
      dt.bar.hidden = dt.trendRow.hidden = dt.vramRow.hidden = dt.sensorGrid.hidden = dt.procSection.hidden = !ok;
      dt.empty.hidden = ok;
      if (!ok) return;
      const s = dev.sensors || {}, now = isNum(gpu.sampledAtMs) ? gpu.sampledAtMs : Date.now(), rec = history.get(dev.id);
      dt.devTitle.hidden = devices.length > 1;
      setText(dt.devTitle, dev.name || '物理显卡');
      syncSelect(dt.selectHost, dt.selectState, devices, dev);
      setText(dt.specMeta, [dev.pciLocation && `PCI ${dev.pciLocation}`, dev.isIntegrated ? '核显' : '独显', s.driverVersion && `驱动 ${s.driverVersion}`, s.pcieLink, s.pciBound === false && '传感器未 PCI 绑定', '60 秒窗口'].filter(Boolean).join(' · '));
      setText(dt.mainPct, formatPct(dev.utilizationPct));
      setText(dt.mainEng, dev.busiestEngine ? `${translateEngine(dev.busiestEngine)} · 最忙引擎` : '最忙引擎');
      dt.mainPath.setAttribute('d', sparkD(rec && rec.main, 360, 88, now));

      const engines = dev.engines || [], seen = new Set(engines.map(e => e.type));
      for (const [k, r] of dt.engineRows.entries()) if (!seen.has(k)) { r.btn.remove(); dt.engineRows.delete(k); }
      for (const eng of engines) {
        let row = dt.engineRows.get(eng.type);
        if (!row) {
          const { svg, path } = sparkSvg('gpu-engine-spark', 92, 20), pct = el('span', 'gpu-engine-pct mono', '—');
          const btn = el('button', 'gpu-engine-row', null, el('span', 'gpu-engine-lbl', translateEngine(eng.type)), svg, pct);
          btn.addEventListener('click', () => { engineFilter = engineFilter === eng.type ? null : eng.type; if (last) renderDetail(last.gpu); });
          dt.engineRows.set(eng.type, row = { btn, path, pct });
          dt.engList.append(btn);
        }
        row.btn.setAttribute('aria-pressed', String(engineFilter === eng.type));
        setText(row.pct, formatPct(eng.utilPct));
        row.path.setAttribute('d', sparkD(rec && rec.engines.get(eng.type), 92, 20, now));
      }

      updateVram(dt.ded, dt.shr, dev);
      [isNum(s.tempC) ? `${s.tempC.toFixed(0)} °C` : '—', isNum(s.hotspotTempC) ? `${s.hotspotTempC.toFixed(0)} °C` : '—',
        isNum(s.powerW) ? (isNum(s.powerLimitW) ? `${s.powerW.toFixed(1)} / ${s.powerLimitW.toFixed(0)} W` : `${s.powerW.toFixed(1)} W`) : '—',
        isNum(s.coreClockMhz) ? `${Math.round(s.coreClockMhz)} MHz` : '—', isNum(s.memClockMhz) ? `${Math.round(s.memClockMhz)} MHz` : '—',
        isNum(s.fanPct) ? `${Math.round(s.fanPct)}%` : '—'].forEach((val, i) => setText(dt.sensorCells[i], val));

      const filtered = devProcs(gpu, dev).filter(p => (!engineFilter || p.primaryEngine === engineFilter)
        && (!procQuery || `${p.name || ''} ${p.pid} ${translateEngine(p.primaryEngine)}`.toLowerCase().includes(procQuery)));
      setText(dt.procTitle, `活跃 GPU 进程（${filtered.length}）`);
      dt.filterChip.hidden = !engineFilter;
      if (engineFilter) setText(dt.filterChip, `引擎：${translateEngine(engineFilter)} ×`);
      if (!filtered.length) {
        const td = el('td', 'lx-table__empty', engineFilter || procQuery ? '没有匹配当前筛选条件的活跃 GPU 进程' : '当前无活跃 GPU 进程');
        td.colSpan = 7; dt.tbody.replaceChildren(el('tr', null, null, td));
        return;
      }
      dt.tbody.replaceChildren(...filtered.map(p => {
        const ctStr = String(p.createTime ?? '');
        const op = isProtected(p) ? el('span', 'gpu-proc-readonly', '🔒 只读') : (() => {
          const b = el('button', 'tool-btn gpu-sched-btn', '调度');
          b.addEventListener('click', () => onSelectProcess({ pid: p.pid, createTime: ctStr, name: p.name || '', focusGpuPriority: true }));
          return b;
        })();
        const tr = el('tr', null, null, el('td', 'gpu-proc-name', p.name || `PID ${p.pid}`), el('td', 'lx-table__num mono', p.pid),
          el('td', 'lx-table__num mono', formatPct(p.utilPct)), el('td', '', translateEngine(p.primaryEngine)),
          el('td', 'lx-table__num mono', formatMb(p.dedicatedMb)), el('td', 'lx-table__num mono', formatMb(p.sharedMb)),
          el('td', 'lx-table__num', null, op));
        tr.dataset.procKey = `${p.pid}:${ctStr}`;
        return tr;
      }));
    }

    const renderCurrent = (gpu, mode) => (mode === 'detail' ? renderDetail(gpu) : renderOverview(gpu));
    return {
      update(gpu, { mode = 'overview', active = true } = {}) { if (!active) return; pushSample(gpu); last = { gpu, mode }; renderCurrent(gpu, mode); },
      setSelectedDevice(id) { selectedId = id || null; engineFilter = null; if (last) renderCurrent(last.gpu, last.mode); },
      getSelectedDevice() { return selectedId; },
      setEngineFilter(type) { engineFilter = type || null; if (last) renderCurrent(last.gpu, last.mode); },
      getEngineFilter() { return engineFilter; },
      reset() { history.clear(); engineFilter = null; last = null; },
      destroy() { history.clear(); ov?.selectState.inst?.destroy(); dt?.selectState.inst?.destroy(); ov = dt = last = null; }
    };
  }

  root.CoreSpecGpu = Object.freeze({ ENGINE_LABELS, translateEngine, formatMb, formatPct, createController });
})(window);
