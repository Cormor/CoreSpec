/* CoreSpec v2 — Visual CPU Topology Affinity Matrix, C21 Target Picker & Priority Controls
 * Exports: window.CoreSpecRuleEditor (classic script, textContent-only, delegates topology/grid to CoreSpecCorePicker)
 */
(function (root) {
  'use strict';

  const CP = root.CoreSpecCorePicker;
  const PROTECTED = new Set([
    'system', 'system idle process', 'idle', 'registry', 'memory compression', 'secure system',
    'smss.exe', 'csrss.exe', 'wininit.exe', 'winlogon.exe', 'services.exe', 'lsass.exe',
    'lsaiso.exe', 'fontdrvhost.exe', 'dwm.exe', 'ntoskrnl.exe', 'explorer.exe', 'corespec.exe'
  ]);

  function el(tag, cls, text, ...children) {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text != null) n.textContent = String(text);
    if (tag === 'button') n.type = 'button';
    if (children.length) n.append(...children);
    return n;
  }

  function makeSeg(items, opts, cls = 'lx-segments--compact') {
    const host = el('div', cls, null, ...items.map(([v, l, bCls]) => {
      const b = el('button', bCls || '', l); b.dataset.segment = v; return b;
    }));
    const lx = root.LixingComponents;
    return { host, inst: lx && lx.Segments ? new lx.Segments(host, { activation: 'manual', ...opts }) : null };
  }

  function normName(raw) {
    const s = String(raw || '').trim(), cut = Math.max(s.lastIndexOf('\\'), s.lastIndexOf('/'));
    return (cut >= 0 ? s.slice(cut + 1) : s).replace(/[ .]+$/, '').toLowerCase();
  }

  const isProtectedName = (name, forGpu = false) => { const f = normName(name); return !f || PROTECTED.has(f) || (forGpu && f === 'audiodg.exe'); };
  const isProcessProtected = (p, forGpu = false) => !p || Number(p.pid) <= 4 || Boolean(p.isSelfOrOwned) || Boolean(p.isCritical) || p.riskLevel === 'L3' || isProtectedName(p.name, forGpu);
  const wildcardToRegex = pat => new RegExp(`^${String(pat || '').replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.')}$`, 'i');

  function matchProcess(rule, proc) {
    if (!rule || !proc) return false;
    const pat = String(rule.pattern || '').trim();
    if (!pat) return false;
    const mode = rule.matchMode || 'name', name = String(proc.name || ''), path = String(proc.exePath || proc.path || '');
    if (mode === 'path') return Boolean(path) && path.toLowerCase() === pat.toLowerCase();
    return mode === 'wildcard' ? wildcardToRegex(pat).test(name) : name.toLowerCase() === pat.toLowerCase();
  }

  function previewMatches(rule, processes, { forGpu = false } = {}) {
    let matchedCount = 0, actionableCount = 0, protectedCount = 0;
    const protectedNames = [], seen = new Set();
    for (const p of (processes || [])) {
      if (!matchProcess(rule, p)) continue;
      matchedCount++;
      if (isProcessProtected(p, forGpu)) {
        protectedCount++;
        const n = p.name || `PID ${p.pid}`;
        if (!seen.has(n.toLowerCase())) { seen.add(n.toLowerCase()); protectedNames.push(n); }
      } else actionableCount++;
    }
    return { matchedCount, actionableCount, protectedCount, protectedNames };
  }

  const formatHexMask = (...a) => CP.formatHexMask(...a);
  const parseMaskBigInt = (...a) => CP.parseMaskBigInt(...a);
  const normalizeCluster = (...a) => CP.normalizeCluster(...a);
  const normalizeCores = (...a) => CP.normalizeCores(...a);

  function buildTargetOptions(processes, history) {
    const byKey = new Map();
    for (const p of (processes || [])) {
      const name = String(p.name || '').trim(); if (!name) continue;
      const path = String(p.exePath || p.path || '').trim();
      const key = path ? `p:${path.toLowerCase()}` : `n:${name.toLowerCase()}`;
      let rec = byKey.get(key);
      if (!rec) byKey.set(key, rec = { name, path, count: 0, pids: [], prot: isProcessProtected(p, false) });
      rec.count++;
      if (rec.pids.length < 3) rec.pids.push(String(p.pid));
    }
    const opts = [...byKey.values()].sort((a, b) => b.count - a.count || a.name.localeCompare(b.name)).map(r => ({
      value: r.path || r.name, label: r.name, description: r.path || '无完整路径（按进程名匹配）',
      meta: r.prot ? `受保护 · ${r.count} 实例` : `${r.count} 个实例`, group: '运行中',
      keywords: [r.name, r.path, ...r.pids], matchModeHint: r.path ? 'path' : 'name'
    }));
    const seen = new Set(opts.map(o => o.value.toLowerCase()));
    for (const h of (history || [])) {
      const pat = String(typeof h === 'string' ? h : h?.pattern || '').trim();
      if (!pat || seen.has(pat.toLowerCase())) continue;
      seen.add(pat.toLowerCase());
      const mode = (typeof h === 'object' && h.matchMode) || (/[*?]/.test(pat) ? 'wildcard' : (/\\|\//.test(pat) ? 'path' : 'name'));
      opts.push({ value: pat, label: normName(pat) || pat, description: pat, meta: mode === 'wildcard' ? '通配符' : '历史', group: '历史/模板', keywords: [pat], matchModeHint: mode });
    }
    return opts;
  }

  function mountTargetPicker(container, opts = {}) {
    let processes = opts.processes || [], history = opts.history || [], pattern = String(opts.value || '');
    let matchMode = opts.matchMode || (/[*?]/.test(pattern) ? 'wildcard' : (/^[a-z]:\\/i.test(pattern) ? 'path' : 'name'));
    const forGpu = Boolean(opts.forGpu), onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    const input = el('input', 'lx-input re-target-input');
    input.type = 'text'; input.value = pattern; input.placeholder = '输入进程名、路径或通配符（如 game*.exe）…'; input.setAttribute('aria-label', '目标进程');
    const clearBtn = el('button', 'tool-btn re-clear-btn', '×'); clearBtn.setAttribute('aria-label', '清除目标');
    const browseBtn = el('button', 'tool-btn re-browse-btn', '浏览 .exe…');
    const preview = el('div', 're-preview-pill mono');
    const emit = () => { renderPreview(); onChange({ pattern, matchMode, preview: previewMatches({ pattern, matchMode }, processes, { forGpu }) }); };
    const modeSeg = makeSeg([['path', '仅此路径'], ['name', '同名程序'], ['wildcard', '通配符']], { label: '匹配方式', value: matchMode, onChange: v => { matchMode = v; emit(); } }, 'lx-segments--compact re-mode-seg');
    container.replaceChildren(el('div', 're-target', null, el('div', 're-target-row', null, input, clearBtn, browseBtn), modeSeg.host, preview));

    const lx = root.LixingComponents;
    const combo = lx && lx.Combobox ? new lx.Combobox(input, {
      label: '目标进程', clear: clearBtn, openOnFocus: true, options: buildTargetOptions(processes, history),
      onInput: val => {
        pattern = val.trim();
        const inferred = /[*?]/.test(pattern) ? 'wildcard' : (/^[a-z]:\\/i.test(pattern) ? 'path' : null);
        if (inferred && inferred !== matchMode) { matchMode = inferred; modeSeg.inst?.setValue(matchMode); }
        emit();
      },
      onChange: (val, opt) => {
        pattern = String(val || ''); input.value = pattern;
        matchMode = opt?.matchModeHint || (/^[a-z]:\\/i.test(pattern) ? 'path' : 'name');
        modeSeg.inst?.setValue(matchMode); emit();
      }
    }) : null;

    browseBtn.addEventListener('click', async () => {
      if (typeof opts.pickExecutable !== 'function') return;
      browseBtn.disabled = true;
      try {
        const res = await opts.pickExecutable();
        if (res && !res.canceled && res.path) {
          pattern = String(res.path); input.value = pattern; matchMode = 'path';
          modeSeg.inst?.setValue('path'); combo?.syncClear(); emit();
        }
      } finally { browseBtn.disabled = false; }
    });

    function renderPreview() {
      if (!pattern) { preview.dataset.tone = 'muted'; preview.textContent = '请选择运行中进程、浏览 .exe 或输入匹配模式'; return; }
      const st = previewMatches({ pattern, matchMode }, processes, { forGpu });
      if (matchMode !== 'wildcard' && isProtectedName(pattern, forGpu)) {
        preview.dataset.tone = 'danger'; preview.textContent = `🔒 ${normName(pattern)} 属于受保护系统进程，自动调度将被拦截跳过`;
      } else if (st.protectedCount > 0) {
        preview.dataset.tone = 'warning'; preview.textContent = `当前命中 ${st.matchedCount} 个（可执行 ${st.actionableCount}，受保护跳过 ${st.protectedCount}：${st.protectedNames.slice(0, 2).join(', ')}）`;
      } else {
        preview.dataset.tone = st.matchedCount > 0 ? 'ok' : 'muted';
        preview.textContent = st.matchedCount > 0 ? `当前实时命中 ${st.matchedCount} 个可执行实例` : '当前无运行中实例命中（进程启动后自动生效）';
      }
    }
    renderPreview();
    return {
      updateProcesses(list, hist) { processes = list || []; if (hist) history = hist; combo?.update(buildTargetOptions(processes, history)); renderPreview(); },
      getValue: () => ({ pattern, matchMode }),
      setValue(p, m) { pattern = String(p || ''); input.value = pattern; if (m) { matchMode = m; modeSeg.inst?.setValue(m); } combo?.syncClear(); renderPreview(); },
      destroy() { combo?.destroy(); modeSeg.inst?.destroy(); }
    };
  }

  function mountAffinityMatrix(container, opts = {}) {
    const onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    let mode = opts.mode || 'none';

    const modeSeg = makeSeg(
      [['none', '不限制'], ['cpusets', '优先使用 · CPU Sets'], ['hard', '仅允许 · 硬亲和性']],
      { label: 'CPU 亲和力模式', value: mode, onChange: v => { mode = v; syncUi(); emit(); } }
    );

    const warnMsg = el('span'), switchBtn = el('button', 'tool-btn', '切换至 CPU Sets');
    switchBtn.addEventListener('click', () => { mode = 'cpusets'; modeSeg.inst?.setValue('cpusets'); syncUi(); emit(); });
    const warnBox = el('div', 'lx-status re-group-warn', null, warnMsg, switchBtn);
    warnBox.dataset.tone = 'warning';
    warnBox.hidden = true;

    const gridHost = el('div', 'cp-host');
    const gridCtrl = CP.mountCoreGrid(gridHost, {
      topology: opts.topology,
      selectedCpuSetIds: mode === 'cpusets' && Array.isArray(opts.cpuSetIds) ? opts.cpuSetIds : undefined,
      selectedMask: mode === 'hard' && opts.affinityMask ? opts.affinityMask : undefined,
      maskGroup: opts.affinityGroup ?? 0,
      minSelected: 0,
      showPresets: true,
      showClear: true,
      showSummary: true,
      showMaskInSummary: mode === 'hard',
      onChange: () => { syncUi(); emit(); }
    });

    const hexInput = el('input', 'lx-input mono re-hex-input'), hexErr = el('div', 'gov-error');
    hexInput.placeholder = '0x00000000000000FF';
    hexInput.setAttribute('aria-label', '十六进制亲和力掩码');
    hexErr.hidden = true;
    hexInput.addEventListener('change', () => {
      const parsed = parseMaskBigInt(hexInput.value);
      if (!parsed.ok) { hexErr.textContent = parsed.error; hexErr.hidden = false; return; }
      hexErr.hidden = true;
      const g = computeState().affinityGroup ?? 0;
      gridCtrl.setSelectedMask(parsed.value, g, { silent: true });
      syncUi();
      emit();
    });
    const hexDetails = el('details', 're-hex-details', null, el('summary', '', '高级：64 位十六进制亲和力掩码'), el('div', 're-hex-row', null, hexInput), hexErr);
    const body = el('div', 're-affinity-body', null, warnBox, gridHost, hexDetails);
    container.replaceChildren(el('div', 're-affinity', null, el('div', 're-section-label', 'CPU 亲和力'), modeSeg.host, body));

    function computeState() {
      const gs = gridCtrl.getState();
      if (mode === 'none') return { mode, cpuSetIds: [], affinityMask: null, affinityGroup: 0, valid: true, error: null };
      if (!gs.count) return { mode, cpuSetIds: [], affinityMask: null, affinityGroup: 0, valid: false, error: '请至少选择一个逻辑处理器' };
      if (mode === 'cpusets') return { mode, cpuSetIds: gs.cpuSetIds, affinityMask: null, affinityGroup: 0, valid: true, error: null };
      if (gs.groups.length > 1 || gs.selectedCores.some(c => c.logicalProcessorIndex >= 64)) {
        return { mode, cpuSetIds: [], affinityMask: null, affinityGroup: gs.group, valid: false, error: '硬亲和性仅支持单处理器组（≤64 线程），跨组请切换 CPU Sets' };
      }
      return { mode, cpuSetIds: [], affinityMask: gs.hexMask, affinityGroup: gs.group, valid: true, error: null };
    }

    function syncUi() {
      body.hidden = mode === 'none';
      gridCtrl.setShowMaskInSummary(mode === 'hard');
      const st = computeState();
      warnBox.hidden = !(mode === 'hard' && !st.valid && st.error?.includes('CPU Sets'));
      if (!warnBox.hidden) warnMsg.textContent = st.error;
      hexDetails.hidden = mode !== 'hard';
      if (mode === 'hard') {
        if (st.affinityMask) { hexInput.value = st.affinityMask; hexErr.hidden = true; }
        else if (gridCtrl.getState().count === 0) { hexInput.value = ''; hexErr.hidden = true; }
      }
    }

    const emit = () => onChange(computeState());
    syncUi();
    return { getValue: computeState, destroy() { gridCtrl.destroy(); modeSeg.inst?.destroy(); } };
  }

  function mountRulePriorityControls(container, opts = {}) {
    const onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    if (opts.kind === 'watchdog_io') {
      let val = opts.targetIoPriority === 0 ? 0 : 1;
      const seg = makeSeg([['1', '低 · 1（默认）'], ['0', '极低 · 0']], { label: '看门狗降低 I/O 目标档位', value: String(val), onChange: v => { val = v === '0' ? 0 : 1; onChange(val); } });
      container.replaceChildren(el('div', 're-prio-wrap', null, el('div', 're-section-label', '看门狗降低 I/O 目标档位'), seg.host, el('div', 'gov-note', '只降不升 · 负载回落并连续稳定 5 秒后自动恢复原档位')));
      return { getValue: () => val, destroy: () => seg.inst?.destroy() };
    }
    let gpuVal = (typeof opts.gpuPriority === 'number' && opts.gpuPriority >= 0 && opts.gpuPriority <= 3) ? opts.gpuPriority : null;
    const seg = makeSeg([['', '不修改'], ['0', '0 空闲'], ['1', '1 低于正常'], ['2', '2 正常'], ['3', '3 高于正常']], {
      label: '永久规则 GPU 优先级', value: gpuVal == null ? '' : String(gpuVal),
      onChange: v => { gpuVal = v === '' ? null : Math.max(0, Math.min(3, parseInt(v, 10))); onChange(gpuVal); }
    });
    container.replaceChildren(el('div', 're-prio-wrap', null, el('div', 're-section-label', 'GPU 优先级'), seg.host, el('div', 'gov-note', '永久规则 GPU 优先级硬上限为「高于正常 (3)」，4/5 高危档仅限单进程手动临时调度')));
    return { getValue: () => gpuVal, destroy: () => seg.inst?.destroy() };
  }

  root.CoreSpecRuleEditor = Object.freeze({
    isProtectedName, isProcessProtected, wildcardToRegex, matchProcess, previewMatches,
    formatHexMask, parseMaskBigInt, normalizeCluster, normalizeCores, mountTargetPicker, mountAffinityMatrix, mountRulePriorityControls
  });
})(window);
