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
    svg.setAttribute('preserveAspectRatio', 'none'); // x maps to time, not the SVG's intrinsic aspect ratio.
    svg.setAttribute('aria-hidden', 'true');
    const path = document.createElementNS(SVG_NS, 'path');
    svg.append(path);
    return { svg, path };
  }

  const isNum = v => typeof v === 'number' && Number.isFinite(v);
  const hasEngineData = dev => (dev.engines || []).some(e => isNum(e.utilPct));
  const engineStatus = dev => !hasEngineData(dev) ? '暂无引擎读数' :
    dev.utilizationPct === 0 ? '引擎空闲' :
    dev.busiestEngine ? `${translateEngine(dev.busiestEngine)} · 最忙引擎` : '引擎负载';

  function sourceLabel(gpu, replay) {
    const devices = gpu?.devices || [];
    if (replay) return devices.length ? '历史读数 · 不记录显卡进程' : '该时刻无显卡读数';
    if (!devices.length) return gpu?.enabled && gpu.sampledAtMs > 0 ? '暂无可用显卡' : '按需采集中';
    const sources = ['DXGI'];
    if (devices.some(hasEngineData) ||
        gpu.processes?.some(p => isNum(p.utilPct) || isNum(p.dedicatedMb) || isNum(p.sharedMb))) sources.push('PDH');
    if (devices.some(d => d.sensors?.source === 'nvml' && d.sensors.pciBound)) sources.push('NVML');
    return `${devices.length} 张物理卡 · ${sources.join('+')}`;
  }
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
    const resolveScope = opts.getProtectionScope ||
      (opts.isProtectedProcess ? p => opts.isProtectedProcess(p) ? 'all' : 'none'
        : p => root.CoreSpecRuleEditor?.gpuProtectionScope(p) ?? 'all');

    const history = new Map();
    let selectedId = null, engineFilter = null, procQuery = '', last = null, ov = null, dt = null;

    function pushSample(gpu) {
      if (!gpu || !Array.isArray(gpu.devices) || !isNum(gpu.sampledAtMs)) return;
      const now = gpu.sampledAtMs, cutoff = now - WINDOW_MS;
      for (const [id, rec] of history) {
        if (rec.lastT < cutoff || rec.lastT > now) history.delete(id);
      }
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
      // A missing engine or adapter in a completed sample is a gap even if it
      // returns before C38's 3.5 s timeout. One null suffices for the entire gap.
      for (const rec of history.values()) {
        markMissing(rec.main, now);
        for (const [type, arr] of rec.engines) {
          if (arr[arr.length - 1].t < cutoff) rec.engines.delete(type);
          else markMissing(arr, now);
        }
      }
    }

    function markMissing(points, now) {
      const end = points[points.length - 1];
      if (end.t < now && end.v !== null) points.push({ t: now, v: null });
    }

    function pickDevice(devices) {
      if (!devices || !devices.length) return null;
      const dev = (selectedId && devices.find(d => d.id === selectedId)) || devices[0];
      if (selectedId !== dev.id) engineFilter = null;
      selectedId = dev.id;
      return dev;
    }

    function syncSelect(host, state, devices, current) {
      if (!host) return;
      host.hidden = devices.length <= 1;
      if (host.hidden) { state.inst?.close(false); return; }
      const sig = devices.map(d => `${d.id}:${d.name}`).join('|');
      if (state.sig === sig && state.inst?.value === current.id) return;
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
      return (gpu.processes || []).filter(p => p.deviceId === dev.id || (!p.deviceId && gpu.devices.length === 1))
        .sort((a, b) => (b.utilPct || 0) - (a.utilPct || 0) || (b.dedicatedMb || 0) - (a.dedicatedMb || 0));
    }

    function makeProcRow(p, overview, identified, scope, reason) {
      const name = p.name || `PID ${p.pid}`;
      const gpuReadOnly = scope !== 'none';
      const instanceReadOnly = !identified || scope === 'all';
      const label = gpuReadOnly ? '查看' : '调度';
      const action = el('button', overview ? 'gpu-ov-proc-row' :
        'tool-btn ' + (gpuReadOnly ? 'gpu-proc-readonly' : 'gpu-sched-btn'), overview ? null : label);
      action.disabled = !identified;
      if (reason) action.title = reason;
      if (identified) {
        const suffix = scope === 'all' ? '，只读' : scope === 'gpu' ? '，GPU 调度只读' : '';
        action.setAttribute('aria-label', `${label} ${name}，PID ${p.pid}${suffix}`);
        action.addEventListener('click', () => {
          if (last && !last.replay && overview === (last.mode === 'overview') && action.isConnected)
            onSelectProcess({ pid: p.pid, createTime: String(p.createTime), name, focusGpuPriority: true, readOnly: instanceReadOnly }, action);
        });
      }
      if (overview) {
        action.append(el('span', 'gpu-ov-proc-name', name), el('span', 'gpu-ov-proc-eng'), el('span', 'gpu-ov-proc-stat mono'));
        return action;
      }
      const op = identified ? action : el('span', 'gpu-proc-readonly', '待核验');
      if (!identified) op.title = reason;
      return el('tr', null, null, el('td', 'gpu-proc-name', name), el('td', 'lx-table__num mono', p.pid),
        el('td', 'lx-table__num mono'), el('td'), el('td', 'lx-table__num mono'),
        el('td', 'lx-table__num mono'), el('td', 'lx-table__num', null, op));
    }

    // Reconcile by process lifetime, never by visual slot. Keep a focused/pressed
    // target attached while ranking changes, but remove stale identities immediately.
    function patchProcs(host, procs, dev, overview, message) {
      if (!procs.length) {
        let node = host.firstElementChild;
        if (!node || node.dataset.procKey) {
          if (overview) {
            node = el('button', 'gpu-ov-proc-empty');
            node.addEventListener('click', () => onJumpDetail(selectedId));
          } else {
            const cell = el('td', 'lx-table__empty');
            cell.colSpan = 7;
            node = el('tr', null, null, cell);
          }
          host.replaceChildren(node);
        }
        setText(overview ? node : node.firstChild, message);
        return;
      }
      const existing = new Map(Array.from(host.children, node => [node.dataset.procKey, node]));
      const key = p => `${p.pid}:${p.createTime}`;
      if (host.contains(document.activeElement) || host.matches(':active')) {
        const order = new Map(Array.from(existing.keys(), (id, i) => [id, i]));
        procs.sort((a, b) => (order.get(key(a)) ?? Infinity) - (order.get(key(b)) ?? Infinity));
      }
      const nodes = [];
      let returnFocus = null;
      for (const p of overview ? procs.slice(0, 3) : procs) {
        const id = key(p);
        const identified = Number.isInteger(p.pid) && p.pid > 0 && /^[1-9]\d*$/.test(String(p.createTime)) &&
          (typeof p.createTime === 'string' || Number.isSafeInteger(p.createTime));
        const scope = !identified ? 'unidentified' : resolveScope(p);
        const name = p.name || `PID ${p.pid}`;
        const reason = scope === 'unidentified'
          ? '尚未核实进程身份，无法打开实例详情'
          : scope === 'all'
            ? '受保护的进程，仅供查看'
            : scope === 'gpu'
              ? (/^audiodg\.exe$/i.test(name) ? 'GPU 调度档位受保护，仅供查看' : 'GPU 调度档位当前仅供查看')
              : '';
        const old = existing.get(id);
        let node = old;
        if (!old || old.dataset.device !== dev.id || old.dataset.protectionScope !== scope ||
            old.dataset.readOnlyReason !== reason || old.dataset.procName !== name) {
          node = makeProcRow(p, overview, identified, scope, reason);
          node.dataset.procKey = id;
          node.dataset.device = dev.id;
          node.dataset.protectionScope = scope;
          node.dataset.readOnlyReason = reason;
          node.dataset.procName = name;
          if (identified && old?.dataset.device === dev.id) {
            const prev = overview ? old : old.querySelector('button');
            const next = overview ? node : node.querySelector('button');
            if (prev && next) {
              if (prev === document.activeElement) returnFocus = next;
              opts.onTargetReplaced?.(prev, next);
            }
          }
        } else existing.delete(id);
        const cells = node.children;
        const engine = translateEngine(p.primaryEngine);
        if (overview) {
          setText(cells[1], engine);
          setText(cells[2], `${formatPct(p.utilPct)} · ${formatMb(p.dedicatedMb)}`);
        } else {
          setText(cells[2], formatPct(p.utilPct));
          setText(cells[3], engine);
          setText(cells[4], formatMb(p.dedicatedMb));
          setText(cells[5], formatMb(p.sharedMb));
        }
        nodes.push(node);
      }
      for (const stale of existing.values()) stale.remove();
      nodes.forEach((node, i) => {
        if (host.children[i] !== node) host.insertBefore(node, host.children[i] || null);
      });
      returnFocus?.focus({ preventScroll: true });
    }

    function emptyMessage(gpu) {
      if (last.replay) return '该时刻未记录显卡读数';
      return gpu?.enabled && gpu.sampledAtMs > 0 ? '未检测到可用物理显卡' : '正在等待显卡采样…';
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
      const axis = el('div', 'gpu-axis mono', null, el('span', '', '-60s'), el('span', '', '-30s'), el('span', '', '现在'));
      const mainBox = el('div', 'gpu-main-box', null, el('div', 'gpu-main-head', null, mainPct, mainEng), mainSvg, axis);
      const engList = el('div', 'gpu-engine-list');
      const caption = el('div', 'gpu-box-caption');
      const trendRow = el('div', 'gpu-trend-row', null, mainBox, el('div', 'gpu-engines-box', null, caption, engList));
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
      const note = el('span', 'gpu-proc-note', '共享显存可能跨进程重复计入');
      const procSection = el('div', 'gpu-proc-section', null,
        el('div', 'gpu-proc-bar', null, procTitle, filterChip, search, note),
        el('div', 'lx-table-scroll gpu-proc-scroll', null, el('table', 'lx-table lx-table--sticky lx-table--compact gpu-proc-table', null, thead, tbody)));
      const empty = el('div', 'gpu-empty', '暂未检测到可用物理显卡或正在初始化采样…'); empty.hidden = true;
      detailHost.replaceChildren(el('div', 'gpu-page', null, bar, trendRow, vramRow, sensorGrid, procSection, empty));
      return { bar, devTitle, selectHost, selectState: {}, specMeta, trendRow, mainPct, mainEng, mainPath, engList, engineRows: new Map(), vramRow, ded, shr, sensorGrid, sensorCells, procSection, procTitle, filterChip, search, note, axis, caption, tbody, empty };
    }

    function renderOverview(gpu) {
      if (!overviewHost) return;
      if (!ov) ov = buildOverview();
      const devices = (gpu && Array.isArray(gpu.devices)) ? gpu.devices : [], dev = pickDevice(devices), ok = Boolean(dev);
      ov.head.hidden = ov.hero.hidden = ov.vram.hidden = ov.engStrip.hidden = ov.topProcs.hidden = !ok;
      ov.empty.hidden = ok;
      if (!ok) {
        ov.selectState.inst?.close(false);
        setText(ov.empty, emptyMessage(gpu));
        ov.topProcs.replaceChildren();
        return;
      }
      const s = dev.sensors || {}, now = isNum(gpu.sampledAtMs) ? gpu.sampledAtMs : Date.now(), rec = history.get(dev.id);
      ov.nameEl.hidden = devices.length > 1;
      setText(ov.nameEl, dev.name || '物理显卡');
      syncSelect(ov.selectHost, ov.selectState, devices, dev);
      setText(ov.metaEl, [dev.pciLocation && `PCI ${dev.pciLocation}`, isNum(s.tempC) && `${Math.round(s.tempC)}°C`, isNum(s.powerW) && `${Math.round(s.powerW)}W`, isNum(s.fanPct) && `风扇 ${Math.round(s.fanPct)}%`].filter(Boolean).join(' · ') || (dev.isIntegrated ? '集成显卡' : '独立显卡'));
      setText(ov.pctEl, formatPct(dev.utilizationPct));
      setText(ov.subEl, engineStatus(dev));
      ov.sparkPath.parentNode.style.display = last.replay ? 'none' : '';
      if (!last.replay) ov.sparkPath.setAttribute('d', sparkD(rec && rec.main, 180, 42, now));
      updateVram(ov.ded, ov.shr, dev);
      const engines = (dev.engines || []).slice(0, 4);
      while (ov.engStrip.childElementCount > engines.length) ov.engStrip.lastChild.remove();
      engines.forEach((e, i) => {
        if (!ov.engStrip.children[i]) ov.engStrip.append(el('span', 'gpu-ov-eng-chip', null, el('span'), el('strong')));
        const chip = ov.engStrip.children[i];
        setText(chip.firstChild, translateEngine(e.type));
        setText(chip.lastChild, formatPct(e.utilPct));
      });
      if (last.replay) {
        if (!ov.topProcs.querySelector('.gpu-proc-readonly'))
          ov.topProcs.replaceChildren(el('span', 'gpu-proc-readonly', '历史读数 · 不记录显卡进程'));
      } else {
        if (ov.topProcs.firstChild?.classList.contains('gpu-proc-readonly')) ov.topProcs.replaceChildren();
        patchProcs(ov.topProcs, devProcs(gpu, dev), dev, true,
          hasEngineData(dev) ? '当前样本未列出 GPU 进程' : '暂无 GPU 进程读数');
      }
    }

    function renderDetail(gpu) {
      if (!detailHost) return;
      if (!dt) dt = buildDetail();
      const devices = (gpu && Array.isArray(gpu.devices)) ? gpu.devices : [], dev = pickDevice(devices), ok = Boolean(dev);
      dt.bar.hidden = dt.trendRow.hidden = dt.vramRow.hidden = dt.sensorGrid.hidden = dt.procSection.hidden = !ok;
      dt.empty.hidden = ok;
      if (!ok) {
        dt.selectState.inst?.close(false);
        setText(dt.empty, emptyMessage(gpu));
        dt.tbody.replaceChildren();
        return;
      }
      const s = dev.sensors || {}, now = isNum(gpu.sampledAtMs) ? gpu.sampledAtMs : Date.now(), rec = history.get(dev.id);
      dt.devTitle.hidden = devices.length > 1;
      setText(dt.devTitle, dev.name || '物理显卡');
      syncSelect(dt.selectHost, dt.selectState, devices, dev);
      setText(dt.specMeta, [dev.pciLocation && `PCI ${dev.pciLocation}`, dev.isIntegrated ? '核显' : '独显', s.driverVersion && `驱动 ${s.driverVersion}`, s.pcieLink, s.pciBound === false && '传感器未 PCI 绑定', last.replay ? '历史读数' : '60 秒窗口'].filter(Boolean).join(' · '));
      setText(dt.mainPct, formatPct(dev.utilizationPct));
      const measured = hasEngineData(dev);
      setText(dt.mainEng, engineStatus(dev));
      dt.mainPath.parentNode.style.display = last.replay ? 'none' : '';
      dt.axis.hidden = last.replay;
      setText(dt.caption, last.replay ? 'GPU 引擎 · 历史读数' :
        measured ? 'GPU 引擎（点击筛选下方进程）' : 'GPU 引擎 · 暂无读数');
      if (!last.replay) dt.mainPath.setAttribute('d', sparkD(rec && rec.main, 360, 88, now));

      const engines = dev.engines || [], seen = new Set(engines.map(e => e.type));
      if (!last.replay && engineFilter &&
          !engines.some(e => e.type === engineFilter && isNum(e.utilPct))) engineFilter = null;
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
        row.btn.disabled = last.replay || !isNum(eng.utilPct);
        row.btn.setAttribute('aria-pressed', String(!last.replay && engineFilter === eng.type));
        setText(row.pct, formatPct(eng.utilPct));
        if (last.replay) row.path.removeAttribute('d');
        else row.path.setAttribute('d', sparkD(rec && rec.engines.get(eng.type), 92, 20, now));
      }

      updateVram(dt.ded, dt.shr, dev);
      [isNum(s.tempC) ? `${s.tempC.toFixed(0)} °C` : '—', isNum(s.hotspotTempC) ? `${s.hotspotTempC.toFixed(0)} °C` : '—',
        isNum(s.powerW) ? (isNum(s.powerLimitW) ? `${s.powerW.toFixed(1)} / ${s.powerLimitW.toFixed(0)} W` : `${s.powerW.toFixed(1)} W`) : '—',
        isNum(s.coreClockMhz) ? `${Math.round(s.coreClockMhz)} MHz` : '—', isNum(s.memClockMhz) ? `${Math.round(s.memClockMhz)} MHz` : '—',
        isNum(s.fanPct) ? `${Math.round(s.fanPct)}%` : '—'].forEach((val, i) => setText(dt.sensorCells[i], val));

      dt.search.hidden = dt.note.hidden = last.replay;
      if (last.replay) {
        dt.filterChip.hidden = true;
        setText(dt.procTitle, '历史读数');
        patchProcs(dt.tbody, [], dev, false, '历史采样不记录显卡进程');
        return;
      }
      const listed = devProcs(gpu, dev);
      const filtered = listed.filter(p => (!engineFilter || p.primaryEngine === engineFilter)
        && (!procQuery || `${p.name || ''} ${p.pid} ${translateEngine(p.primaryEngine)}`.toLowerCase().includes(procQuery)));
      const missing = !measured && !listed.length;
      setText(dt.procTitle, missing ? 'GPU 进程' : `活跃 GPU 进程（${filtered.length}）`);
      dt.filterChip.hidden = !engineFilter;
      if (engineFilter) setText(dt.filterChip, `引擎：${translateEngine(engineFilter)} ×`);
      patchProcs(dt.tbody, filtered, dev, false,
        missing ? '暂无 GPU 进程读数' : engineFilter || procQuery ?
          '没有匹配当前筛选条件的活跃 GPU 进程' : '当前样本未列出 GPU 进程');
    }

    function processScopeSig(gpu, replay) {
      if (replay || !gpu || !Array.isArray(gpu.processes) || !gpu.processes.length) return '';
      return gpu.processes.map(p => `${p.pid}:${p.createTime}:${p.name || ''}:${resolveScope(p)}`).join('|');
    }

    const renderCurrent = (gpu, mode) => (mode === 'detail' ? renderDetail(gpu) : renderOverview(gpu));
    return {
      update(gpu, { mode = 'overview', active = true, replay = false } = {}) {
        if (!replay) pushSample(gpu);
        if (last && (!active || last.mode !== mode)) {
          (last.mode === 'detail' ? dt : ov)?.selectState.inst?.close(false);
        }
        if (!active) { last = null; return; }
        const scopeSig = processScopeSig(gpu, replay);
        if (last && last.mode === mode && last.replay === replay && last.scopeSig === scopeSig &&
            (gpu === last.gpu || (gpu?.sampledAtMs > 0 && gpu.sampledAtMs === last.gpu?.sampledAtMs))) return;
        last = { gpu, mode, replay, scopeSig };
        if (opts.sourceTag) setText(opts.sourceTag, sourceLabel(gpu, replay));
        renderCurrent(gpu, mode);
      },
      setSelectedDevice(id) { selectedId = id || null; engineFilter = null; if (last) renderCurrent(last.gpu, last.mode); },
      getSelectedDevice() { return selectedId; },
      setEngineFilter(type) { engineFilter = type || null; if (last) renderCurrent(last.gpu, last.mode); },
      getEngineFilter() { return engineFilter; },
      reset() {
        history.clear();
        engineFilter = null;
        last = null;
        ov?.selectState.inst?.close(false);
        dt?.selectState.inst?.close(false);
        ov?.topProcs.replaceChildren();
        dt?.tbody.replaceChildren();
      },
      destroy() {
        history.clear();
        ov?.selectState.inst?.destroy();
        dt?.selectState.inst?.destroy();
        overviewHost?.replaceChildren();
        detailHost?.replaceChildren();
        ov = dt = last = null;
      }
    };
  }

  root.CoreSpecGpu = Object.freeze({ ENGINE_LABELS, translateEngine, formatMb, formatPct, createController });
})(window);
