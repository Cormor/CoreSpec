/* CoreSpec v2 — Shared L2 CPU Topology Normalizer, BigInt Mask Utils & CorePicker Matrix
 * Exports: window.CoreSpecCorePicker (classic script, zero innerHTML, strict BigInt 64-bit masks)
 */
(function (root) {
  'use strict';

  const MAX_U64 = (1n << 64n) - 1n;

  function el(tag, cls, text, ...children) {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text != null) n.textContent = String(text);
    if (tag === 'button') n.type = 'button';
    if (children.length) n.append(...children);
    return n;
  }

  const numOr = (v, fb) => (v != null && v !== '' && Number.isFinite(Number(v))) ? Number(v) : fb;

  function formatHexMask(v) {
    return (typeof v === 'bigint' && v > 0n && v <= MAX_U64)
      ? '0x' + v.toString(16).toUpperCase()
      : null;
  }

  function parseMaskBigInt(raw) {
    if (typeof raw === 'bigint') {
      return (raw >= 0n && raw <= MAX_U64)
        ? { ok: true, value: raw }
        : { ok: false, error: '掩码超出 64 位无符号范围' };
    }
    const s = String(raw ?? '').trim();
    if (!s) return { ok: true, value: 0n };
    if (!/^(?:0x[0-9a-f]+|\d+)$/i.test(s)) {
      return { ok: false, error: '请输入合法十六进制（0x...）或非负整数掩码' };
    }
    try {
      const val = BigInt(s);
      return val <= MAX_U64
        ? { ok: true, value: val }
        : { ok: false, error: '掩码超出 64 位无符号范围' };
    } catch (_) {
      return { ok: false, error: '掩码格式无效' };
    }
  }

  function normalizeCluster(raw, efficiencyClass = 0) {
    if (raw === 1 || raw === '1') return 'P';
    if (raw === 2 || raw === '2') return 'E';
    if (raw === 0 || raw === '0') return 'U';
    if (typeof raw === 'string') {
      const s = raw.trim().toLowerCase();
      if (s === 'p' || s === 'p-core' || s === 'performance' || s.startsWith('p-')) return 'P';
      if (s === 'e' || s === 'e-core' || s === 'efficiency' || s.startsWith('e-')) return 'E';
      if (s === 'u' || s === 'unified' || s === 'c') return 'U';
    }
    return numOr(efficiencyClass, 0) > 0 ? 'P' : 'U';
  }

  function normalizeCores(topology) {
    const raw = Array.isArray(topology) ? topology : (topology?.cores || []);
    let pSeq = 0, eSeq = 0;
    return raw.map((c, i) => {
      const lp = numOr(c?.logicalProcessorIndex, numOr(c?.logicalIndex, numOr(c?.index, i)));
      const group = numOr(c?.group, 0);
      const coreIndex = topology?.physicalCoreCount === 0 ? -1 : numOr(c?.coreIndex, -1);
      const cluster = normalizeCluster(c?.cluster, c?.efficiencyClass);
      const seq = cluster === 'P' ? pSeq++ : (cluster === 'E' ? eSeq++ : lp);
      const rawLabel = typeof c?.label === 'string' ? c.label.trim() : '';
      const label = rawLabel && !/undefined|nan/i.test(rawLabel)
        ? rawLabel
        : `${cluster === 'U' ? 'C' : cluster}${seq}`;
      return {
        key: `${group}:${lp}`,
        cpuSetId: c?.cpuSetId ?? 0,
        logicalIndex: numOr(c?.logicalIndex, numOr(c?.index, i)),
        group,
        logicalProcessorIndex: lp,
        coreIndex,
        cluster,
        label
      };
    });
  }

  // The detector's all-zero ID fallback is only a display estimate. Check
  // original keys instead of trusting IDs or bit positions added for layout.
  function selectionSupport(topology, cores) {
    const raw = topology?.cores || [];
    const mapped = raw.length === cores.length && raw.length === (topology?.logicalCoreCount ?? raw.length)
      && raw.some(c => Number.isInteger(c.cpuSetId) && c.cpuSetId > 0)
      && new Set(cores.map(c => c.key)).size === raw.length
      && raw.every((c, i) => {
        const group = c.group ?? 0;
        const bit = c.logicalProcessorIndex ?? (group === 0 ? c.logicalIndex : null);
        return Number.isInteger(group) && group >= 0 && group <= 65535 &&
          Number.isInteger(bit) && bit >= 0 && bit < 64 && cores[i].key === group + ':' + bit;
      });
    const ids = new Set(raw.map(c => c.cpuSetId));
    const canUseSets = mapped && ids.size === raw.length && raw.every((c, i) =>
      Number.isInteger(c.cpuSetId) && c.cpuSetId > 0 && c.cpuSetId <= 0xffffffff && c.cpuSetId === cores[i].cpuSetId);
    return { mapped, canUseSets, ids };
  }

  function mountCoreGrid(container, opts = {}) {
    const cores = normalizeCores(opts.topology);
    const groups = [...new Set(cores.map(c => c.group))].sort((a, b) => a - b);
    const hasHetero = cores.some(c => c.cluster === 'P') && cores.some(c => c.cluster === 'E');
    const physicalKnown = cores.every(c => c.coreIndex >= 0);
    const hasSmt = physicalKnown && cores.length > new Set(cores.map(c => `${c.group}:${c.coreIndex}`)).size;
    const minSelected = Math.max(0, numOr(opts.minSelected, 0));
    const readOnly = Boolean(opts.readOnly);
    const showPresets = !readOnly && opts.showPresets !== false;
    const showClear = opts.showClear != null ? Boolean(opts.showClear) : (minSelected === 0);
    const showSummary = opts.showSummary !== false;
    const presetIds = opts.presetIds || {};
    const presetLabels = opts.presetLabels || {};
    const onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    const onMinSelectedReject = typeof opts.onMinSelectedReject === 'function' ? opts.onMinSelectedReject : () => {};
    const allowedMaskParsed = opts.allowedMask != null ? parseMaskBigInt(opts.allowedMask) : { ok: true, value: 0n };
    const allowedMask = allowedMaskParsed.ok ? allowedMaskParsed.value : 0n;

    let isDisabled = readOnly || Boolean(opts.disabled);
    let showMaskInSummary = Boolean(opts.showMaskInSummary);
    const selected = new Set();

    const isCoreAllowed = c => {
      if (allowedMask <= 0n) return true;
      if (c.group !== 0 || c.logicalProcessorIndex >= 64) return false;
      return ((allowedMask >> BigInt(c.logicalProcessorIndex)) & 1n) === 1n;
    };

    function applyInitialSelection() {
      selected.clear();
      if (opts.selectedKeys) {
        const keySet = new Set(opts.selectedKeys);
        cores.forEach(c => { if (keySet.has(c.key)) selected.add(c.key); });
      } else if (Array.isArray(opts.selectedCpuSetIds) && opts.selectedCpuSetIds.length) {
        const idSet = new Set(opts.selectedCpuSetIds);
        cores.forEach(c => { if (idSet.has(c.cpuSetId)) selected.add(c.key); });
      } else if (Array.isArray(opts.selectedIndices)) {
        const idxSet = new Set(opts.selectedIndices.map(Number));
        cores.forEach(c => { if (idxSet.has(c.logicalIndex)) selected.add(c.key); });
      } else if (opts.selectedMask != null) {
        const parsed = parseMaskBigInt(opts.selectedMask);
        const g = numOr(opts.maskGroup, 0);
        if (parsed.ok && parsed.value > 0n) {
          cores.forEach(c => {
            if (c.group === g && c.logicalProcessorIndex < 64 && ((parsed.value >> BigInt(c.logicalProcessorIndex)) & 1n) === 1n) {
              selected.add(c.key);
            }
          });
        }
      }
    }
    applyInitialSelection();

    const coreBtns = [];
    const clusterToggles = [];
    const smtHeads = [];
    const presetBtns = [];
    const summaryEl = el('span', 're-aff-summary mono');
    const hostWrap = el('div', 're-core-picker');

    function computeState() {
      const selectedCores = cores.filter(c => selected.has(c.key));
      const chosenGroups = [...new Set(selectedCores.map(c => c.group))];
      let mask = null;
      if (selectedCores.length > 0 && chosenGroups.length === 1 && selectedCores.every(c => c.logicalProcessorIndex < 64)) {
        let m = 0n;
        selectedCores.forEach(c => { m |= (1n << BigInt(c.logicalProcessorIndex)); });
        mask = m;
      }
      return {
        cores,
        selectedKeys: new Set(selected),
        selectedCores,
        count: selectedCores.length,
        total: cores.length,
        cpuSetIds: selectedCores.map(c => c.cpuSetId),
        logicalIndices: selectedCores.map(c => c.logicalIndex),
        groups: chosenGroups,
        group: chosenGroups[0] ?? 0,
        mask,
        hexMask: formatHexMask(mask),
        hasHetero,
        hasSmt
      };
    }

    function commitNext(nextSet, meta) {
      if (isDisabled) return false;
      if (nextSet.size < minSelected) {
        onMinSelectedReject(minSelected, meta);
        return false;
      }
      selected.clear();
      nextSet.forEach(k => selected.add(k));
      syncUi();
      onChange(computeState(), meta);
      return true;
    }

    if (showPresets) {
      const presetDefs = [
        ['all', presetLabels.all || '全选核心'],
        ...(hasHetero ? [['p', presetLabels.p || '仅性能核 (P)'], ['e', presetLabels.e || '仅能效核 (E)']] : []),
        ...(hasSmt ? [['phys', presetLabels.phys || '仅物理核']] : []),
        ...(physicalKnown ? [['no0', presetLabels.no0 || '避开 Core 0']] : []),
        ...(showClear ? [['clear', presetLabels.clear || '清空']] : [])
      ];
      const presetsBar = el('div', 're-presets');
      for (const [id, lbl] of presetDefs) {
        const b = el('button', 'tool-btn re-preset-btn', lbl);
        b.dataset.preset = id;
        if (presetIds[id]) b.id = presetIds[id];
        b.addEventListener('click', () => {
          if (isDisabled) return;
          const next = new Set();
          const seenPhys = new Set();
          for (const c of cores) {
            if (!isCoreAllowed(c)) continue;
            if (id === 'all'
              || (id === 'p' && c.cluster === 'P')
              || (id === 'e' && c.cluster === 'E')
              || (id === 'no0' && !(c.group === 0 && c.coreIndex === 0))) {
              next.add(c.key);
            } else if (id === 'phys' && !seenPhys.has(`${c.group}:${c.coreIndex}`)) {
              seenPhys.add(`${c.group}:${c.coreIndex}`);
              next.add(c.key);
            }
          }
          commitNext(next, { source: 'preset', presetId: id });
        });
        presetBtns.push(b);
        presetsBar.append(b);
      }
      if (showSummary) presetsBar.append(summaryEl);
      hostWrap.append(presetsBar);
    } else if (showSummary) {
      hostWrap.append(el('div', 're-presets', null, summaryEl));
    }

    const matrixWrap = el('div', 're-matrix-wrap');
    if (opts.matrixId) matrixWrap.id = opts.matrixId;

    const makeCoreBtn = (c, lbl, extraCls = '') => {
      const b = el('button', extraCls ? `core-check ${extraCls}` : 'core-check', lbl);
      b.dataset.coreKey = c.key;
      b.dataset.coreBit = String(c.logicalProcessorIndex);
      b.title = `${c.label} · 逻辑核心 #${c.logicalProcessorIndex}`;
      b.addEventListener('click', () => {
        if (isDisabled || !isCoreAllowed(c)) return;
        const next = new Set(selected);
        if (next.has(c.key)) next.delete(c.key); else next.add(c.key);
        commitNext(next, { source: 'core', core: c });
      });
      coreBtns.push({ btn: b, core: c });
      return b;
    };

    for (const grp of groups) {
      const grpCores = cores.filter(c => c.group === grp);
      if (groups.length > 1) matrixWrap.append(el('div', 're-group-title mono', `处理器组 Group ${grp}`));
      const sections = hasHetero
        ? [['P', '性能核 · P-Core'], ['E', '能效核 · E-Core'], ['U', '通用核']]
          .map(([code, title]) => [title, grpCores.filter(c => c.cluster === code)])
          .filter(([, list]) => list.length)
        : [[null, grpCores]];
      for (const [secTitle, list] of sections) {
        const byPhys = new Map();
        list.forEach(c => {
          if (!byPhys.has(c.coreIndex)) byPhys.set(c.coreIndex, []);
          byPhys.get(c.coreIndex).push(c);
        });
        const secHasSmt = physicalKnown && [...byPhys.values()].some(ts => ts.length > 1);
        const grid = el('div', secHasSmt ? 'affinity-grid re-smt-grid' : 'affinity-grid');
        if (!secHasSmt) {
          for (const c of list) grid.append(makeCoreBtn(c, c.label));
        } else {
          for (const [ci, threads] of byPhys.entries()) {
            if (threads.length === 1) {
              grid.append(makeCoreBtn(threads[0], threads[0].label));
              continue;
            }
            const prefix = threads[0].cluster === 'U' ? 'C' : threads[0].cluster;
            const headBtn = el('button', 're-smt-head mono', `${prefix}${ci}`);
            headBtn.title = '点击切换此物理核全部线程';
            headBtn.addEventListener('click', () => {
              if (isDisabled) return;
              const allowedThreads = threads.filter(isCoreAllowed);
              if (!allowedThreads.length) return;
              const allOn = allowedThreads.every(t => selected.has(t.key));
              const next = new Set(selected);
              allowedThreads.forEach(t => { if (allOn) next.delete(t.key); else next.add(t.key); });
              commitNext(next, { source: 'smt-head', coreIndex: ci });
            });
            smtHeads.push({ btn: headBtn, threads });
            grid.append(el('div', 're-smt-pair', null, headBtn, ...threads.map((t, ti) => makeCoreBtn(t, `T${ti}`, 're-smt-thread'))));
          }
        }
        if (secTitle) {
          const toggleBtn = el('button', 'tool-btn re-cluster-toggle', '全选本组');
          toggleBtn.addEventListener('click', () => {
            if (isDisabled) return;
            const allowedList = list.filter(isCoreAllowed);
            if (!allowedList.length) return;
            const allOn = allowedList.every(c => selected.has(c.key));
            const next = new Set(selected);
            allowedList.forEach(c => { if (allOn) next.delete(c.key); else next.add(c.key); });
            commitNext(next, { source: 'cluster', section: secTitle });
          });
          clusterToggles.push({ btn: toggleBtn, list });
          matrixWrap.append(
            el('div', 're-cluster-section', null,
              el('div', 're-cluster-head', null, el('span', 're-cluster-title', `${secTitle} (${list.length})`), toggleBtn),
              grid)
          );
        } else {
          matrixWrap.append(grid);
        }
      }
    }

    if (readOnly) hostWrap.classList.add('core-map-readonly');
    hostWrap.append(matrixWrap);
    container.replaceChildren(hostWrap);

    function syncUi() {
      for (const b of presetBtns) b.disabled = isDisabled;
      for (const { btn, core } of coreBtns) {
        const on = selected.has(core.key);
        btn.classList.toggle('checked', on);
        btn.setAttribute('aria-pressed', String(on));
        if (readOnly) btn.setAttribute('aria-label', btn.title + (on ? '，已选' : '，未选'));
        btn.disabled = isDisabled || !isCoreAllowed(core);
      }
      for (const { btn, threads } of smtHeads) {
        btn.disabled = isDisabled || !threads.some(isCoreAllowed);
      }
      for (const { btn, list } of clusterToggles) {
        const allowedList = list.filter(isCoreAllowed);
        const allOn = allowedList.length > 0 && allowedList.every(c => selected.has(c.key));
        btn.textContent = allOn ? '取消本组' : '全选本组';
        btn.setAttribute('aria-pressed', String(allOn));
        btn.disabled = isDisabled || !allowedList.length;
      }
      if (showSummary) {
        const st = computeState();
        const maskSuffix = (showMaskInSummary && st.hexMask) ? ` · ${st.hexMask}` : '';
        summaryEl.textContent = `已选 ${st.count} / ${st.total} 核${maskSuffix}`;
      }
    }

    syncUi();

    return {
      getState: computeState,
      setSelectedKeys(keys, { silent = true } = {}) {
        const keySet = new Set(keys || []);
        selected.clear();
        cores.forEach(c => { if (keySet.has(c.key)) selected.add(c.key); });
        syncUi();
        if (!silent) onChange(computeState(), { source: 'api' });
      },
      setSelectedMask(rawMask, group = 0, { silent = true } = {}) {
        const parsed = parseMaskBigInt(rawMask);
        if (!parsed.ok) return false;
        selected.clear();
        if (parsed.value > 0n) {
          cores.forEach(c => {
            if (c.group === group && c.logicalProcessorIndex < 64 && ((parsed.value >> BigInt(c.logicalProcessorIndex)) & 1n) === 1n) {
              selected.add(c.key);
            }
          });
        }
        syncUi();
        if (!silent) onChange(computeState(), { source: 'api' });
        return true;
      },
      setSelectedIndices(indices, { silent = true } = {}) {
        const idxSet = new Set((indices || []).map(Number));
        selected.clear();
        cores.forEach(c => { if (idxSet.has(c.logicalIndex)) selected.add(c.key); });
        syncUi();
        if (!silent) onChange(computeState(), { source: 'api' });
      },
      setSelectedCpuSetIds(ids, { silent = true } = {}) {
        const idSet = new Set(ids || []);
        selected.clear();
        cores.forEach(c => { if (idSet.has(c.cpuSetId)) selected.add(c.key); });
        syncUi();
        if (!silent) onChange(computeState(), { source: 'api' });
      },
      setDisabled(flag) {
        isDisabled = readOnly || Boolean(flag);
        syncUi();
      },
      setShowMaskInSummary(flag) {
        showMaskInSummary = Boolean(flag);
        syncUi();
      },
      refresh: syncUi,
      destroy() {
        container.replaceChildren();
      }
    };
  }

  // The overview is a read-only navigator, not a mask editor. Moving across
  // cores never changes a process filter until Enter or Space confirms it.
  function bindCoreCursor(canvas, readCores, preview, toggle) {
    const hint = el('span', 'core-cursor-hint');
    hint.hidden = true;
    hint.setAttribute('aria-hidden', 'true');
    canvas.after(hint);
    let index = 0;
    function move(next, refresh = false) {
      const cores = readCores();
      if (!cores?.length) return;
      index = Math.min(cores.length - 1, Math.max(0, next));
      const core = cores[index];
      const label = (core.label || 'CPU ' + core.index) + ' · ' + core.totalPct.toFixed(1) + '%';
      if (canvas.getAttribute('aria-valuemax') !== String(cores.length - 1)) canvas.setAttribute('aria-valuemax', String(cores.length - 1));
      if (canvas.getAttribute('aria-valuenow') !== String(index)) canvas.setAttribute('aria-valuenow', String(index));
      if (hint.textContent !== label) {
        canvas.setAttribute('aria-valuetext', label);
        hint.textContent = label;
      }
      hint.hidden = false;
      if (!refresh) preview(core.index);
    }
    function hide() {
      if (hint.hidden) return;
      hint.hidden = true;
      preview(null);
    }
    canvas.addEventListener('focus', () => { if (canvas.matches(':focus-visible')) move(index); });
    canvas.addEventListener('blur', hide);
    canvas.addEventListener('pointerdown', hide);
    canvas.addEventListener('pointermove', hide, true);
    canvas.addEventListener('keydown', event => {
      if (event.ctrlKey || event.altKey || event.metaKey) return;
      const next = { Home: 0, End: Infinity, ArrowLeft: index - 1, ArrowDown: index - 1,
        ArrowRight: index + 1, ArrowUp: index + 1, PageUp: index + 8, PageDown: index - 8 };
      if (Object.prototype.hasOwnProperty.call(next, event.key)) move(next[event.key]);
      else if (event.key === 'Enter' || event.key === ' ') {
        if (!event.repeat) {
          const core = readCores()?.[index];
          if (core) { move(index); toggle(core.index); }
        }
      } else return;
      event.preventDefault();
      event.stopPropagation();
    });
    return () => {
      const missing = canvas.getAttribute('aria-disabled') === 'true';
      if (!readCores()?.length) {
        if (missing) return;
        hide();
        hint.textContent = '';
        canvas.setAttribute('aria-disabled', 'true');
        canvas.setAttribute('aria-valuemax', '0');
        canvas.setAttribute('aria-valuenow', '0');
        canvas.setAttribute('aria-valuetext', '暂无核心负载数据');
      } else if (missing) {
        canvas.removeAttribute('aria-disabled');
        canvas.removeAttribute('aria-valuetext');
        canvas.setAttribute('aria-valuemax', String(readCores().length - 1));
        if (canvas.matches(':focus-visible')) move(index);
      } else if (!hint.hidden) move(index, true);
    };
  }

  root.CoreSpecCorePicker = Object.freeze({
    MAX_U64,
    formatHexMask,
    parseMaskBigInt,
    normalizeCluster,
    normalizeCores,
    selectionSupport,
    bindCoreCursor,
    mountCoreGrid
  });
})(window);
