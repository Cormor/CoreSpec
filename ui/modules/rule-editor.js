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
  const isLocalExePath = path => typeof path === 'string' && /^[a-z]:[\\/][^:*?"\x00-\x1f]+\.exe$/i.test(path);
  const isProcessProtected = (p, forGpu = false) => !p || Number(p.pid) <= 4 || Boolean(p.isSelfOrOwned) || Boolean(p.isCritical) || p.riskLevel === 'L3' || isProtectedName(p.name, forGpu);

  // Permanent name rules, a whole live instance and just one GPU class are
  // distinct scopes. The caller matches the detail to this exact lifetime.
  function instanceProtection(p, d) {
    if (!p) return 'unknown';
    const name = normName(p.name);
    const host = name === 'corespec.exe';
    if (p.isSelfOrOwned || d?.isSelfOrOwned || (host && p.isSelfOrOwned !== false)) return 'self';
    if (p.isWindowsProtected || d?.isWindowsProtected) return 'windows';
    if (p.isCritical || d?.isCritical || p.riskLevel === 'L3' || d?.riskLevel === 'L3' ||
        Number(p.pid) <= 4 || (!host && name !== 'explorer.exe' && (!name || PROTECTED.has(name)))) return 'system';
    return '';
  }

  // A stale "view only" badge never grants access. Reconcile it only when
  // both independent live replies agree, not from a name or an absent flag.
  function verifiedInstance(p, d) {
    return !p.projectionPending && d?.readReason === 'ok' && !instanceProtection(p, d) &&
      p.isSelfOrOwned === false && d.isSelfOrOwned === false &&
      p.isCritical === false && d.isCritical === false &&
      ['L0','L1','L2'].includes(p.riskLevel) && p.riskLevel === d.riskLevel;
  }

  function gpuProtectionScope(p, d) {
    if (instanceProtection(p, d)) return 'all';
    if (normName(p.name) === 'audiodg.exe' || d?.gpuPriorityReason === 'protected' ||
        d?.gpuPriorityReadOnly === true || (d?.readReason && d.gpuPriorityReadOnly !== false)) return 'gpu';
    // Permanent rules lock explorer.exe and CoreSpec.exe by name. A manual
    // operation targets a verified lifetime instead, never all namesakes.
    if (isProtectedName(p.name) && !(d?.gpuPriorityReadOnly === false && verifiedInstance(p, d))) return 'gpu';
    return 'none';
  }
  const wildcardToRegex = pat => new RegExp(`^${String(pat || '').replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.')}$`, 'i');

  function matchProcess(rule, proc) {
    if (!rule || !proc) return false;
    const pat = String(rule.pattern || '').trim();
    if (!pat) return false;
    const mode = rule.matchMode || 'name', name = String(proc.name || ''), path = String(proc.exePath || proc.path || '');
    if (mode === 'path') return Boolean(path) && path.toLowerCase() === pat.toLowerCase();
    return mode === 'wildcard' ? wildcardToRegex(pat).test(name) : name.toLowerCase() === pat.toLowerCase();
  }

  // GovernanceStore checks the literal filename even in wildcard mode.
  // A real wildcard is evaluated separately against each running instance.
  function ruleProtectionReason({ pattern, matchMode }, forGpu = false) {
    if (!pattern || (matchMode === 'wildcard' && /[*?]/.test(pattern))) return '';
    const name = normName(pattern);
    if (!name) return '';
    if (isProtectedName(name)) return name + ' 受保护，不能对其设置自动治理规则。';
    return forGpu && isProtectedName(name, true)
      ? name + ' 的 GPU 优先级受保护。请选择「不修改」以保存其他设置。' : '';
  }

  function previewMatches(rule, processes, { forGpu = false } = {}) {
    let matchedCount = 0, actionableCount = 0, protectedCount = 0, gpuOnlyCount = 0;
    const protectedNames = [], seen = new Set();
    for (const p of (processes || [])) {
      if (!matchProcess(rule, p)) continue;
      matchedCount++;
      if (isProcessProtected(p)) {
        protectedCount++;
        const n = p.name || `PID ${p.pid}`;
        if (!seen.has(n.toLowerCase())) { seen.add(n.toLowerCase()); protectedNames.push(n); }
      } else {
        actionableCount++;
        if (forGpu && isProtectedName(p.name, true)) gpuOnlyCount++;
      }
    }
    return { matchedCount, actionableCount, protectedCount, protectedNames, gpuOnlyCount };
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
      value: r.path || r.name, label: r.name, description: r.path || '无完整路径 · 匹配所有同名程序',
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
    // A source is a one-time hint, not a binding. Never reclaim an edited
    // draft, even if the text was cleared or IME composition has just begun.
    let source = opts.source, sourcePath = source?.exePath || '';
    let loading = Boolean(opts.pending), unavailable = false;
    let processes = opts.processes || [], history = opts.history || [], pattern = String(opts.value || '');
    let matchMode = opts.matchMode || (/[*?]/.test(pattern) ? 'wildcard' : (/^[a-z]:\\/i.test(pattern) ? 'path' : 'name'));
    const originalMode = matchMode, originalPattern = pattern.trim();
    let forGpu = Boolean(opts.forGpu);
    const onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    const input = el('input', 'lx-input re-target-input');
    input.type = 'text'; input.value = pattern; input.placeholder = '输入进程名、路径或通配符（如 game*.exe）…'; input.setAttribute('aria-label', '目标进程');
    const clearBtn = el('button', 'tool-btn re-clear-btn', '×'); clearBtn.setAttribute('aria-label', '清除目标');
    const browseBtn = el('button', 'tool-btn re-browse-btn', '浏览 .exe…');
    const preview = el('div', 're-preview-pill mono');
    preview.setAttribute('role', 'status');
    input.addEventListener('compositionstart', () => { source = null; });
    const emit = (modeOnly = false) => {
      if (!modeOnly) source = null;
      const stats = renderPreview();
      onChange({ pattern, matchMode, preview: stats });
    };
    const modeSeg = makeSeg([['path', '仅此路径'], ['name', '同名程序'], ['wildcard', '通配符']], {
      label: '匹配方式', value: matchMode, onChange: v => {
        if (source) {
          input.value = pattern = v === 'path' ? sourcePath : source.name;
          combo?.syncClear();
        }
        matchMode = v;
        emit(true);
      }
    }, 'lx-segments--compact re-mode-seg');
    container.replaceChildren(el('div', 're-target', null, el('div', 're-target-row', null, input, clearBtn, browseBtn), modeSeg.host, preview));

    const lx = root.LixingComponents;
    const combo = lx && lx.Combobox ? new lx.Combobox(input, {
      label: '目标进程', clear: clearBtn, openOnFocus: !source, options: buildTargetOptions(processes, history),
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
      // Exact targets can be validated without a sample, even while the
      // candidate list is loading or the host cannot supply one.
      const reason = ruleProtectionReason({ pattern, matchMode }, forGpu);
      opts.onProtectionChange?.(reason);
      if (reason) {
        preview.dataset.tone = 'danger';
        preview.textContent = reason;
        return;
      }
      if (source && matchMode === 'path' && !pattern) {
        preview.dataset.tone = loading ? 'muted' : 'warning';
        preview.textContent = loading ? '正在查找 ' + source.name + ' 的路径…'
          : '未取得 ' + source.name + ' 的完整路径。请浏览 .exe，或选择「同名程序」匹配所有目录。';
        return;
      }
      if (loading || unavailable) {
        preview.dataset.tone = loading ? 'muted' : 'warning';
        preview.textContent = loading ? '正在读取运行中的进程…' : '暂未取得完整采样，无法预览命中数。仍可输入目标或浏览文件。';
        return;
      }
      if (!pattern) { preview.dataset.tone = 'muted'; preview.textContent = '请选择运行中进程、浏览 .exe 或输入匹配模式'; return; }
      if (matchMode === 'path' && !isLocalExePath(pattern)) {
        preview.dataset.tone = 'warning'; preview.textContent = '请指定完整的本地 .exe 路径，或切换到「同名程序」。';
        return;
      }
      const st = previewMatches({ pattern, matchMode }, processes, { forGpu });
      if (st.gpuOnlyCount) {
        preview.dataset.tone = 'warning';
        preview.textContent = '当前命中 ' + st.matchedCount + ' 个' +
          (st.protectedCount ? ' · 受保护跳过 ' + st.protectedCount + ' 个' : '') +
          ' · ' + st.gpuOnlyCount + ' 个 audiodg.exe 仅跳过 GPU 设置。';
      } else if (st.protectedCount > 0) {
        preview.dataset.tone = 'warning'; preview.textContent = `当前命中 ${st.matchedCount} 个（可执行 ${st.actionableCount}，受保护跳过 ${st.protectedCount}：${st.protectedNames.slice(0, 2).join(', ')}）`;
      } else {
        preview.dataset.tone = st.matchedCount > 0 ? 'ok' : 'muted';
        preview.textContent = st.matchedCount > 0 ? `本次采样命中 ${st.matchedCount} 个可执行实例` : '当前无运行中实例命中（进程启动后自动生效）';
      }
      if (matchMode === 'name') preview.textContent += ' · 包含所有目录下的同名程序';
      return st;
    }
    renderPreview();
    return {
      setForGpu(value) {
        if (forGpu === Boolean(value)) return;
        forGpu = Boolean(value);
        renderPreview();
      },
      updateProcesses(list, hist) {
        loading = false;
        unavailable = !Array.isArray(list);
        processes = list || [];
        if (source?.createTime && !sourcePath) {
          const row = processes.find(p => p.pid === source.pid && p.createTime === source.createTime);
          if (isLocalExePath(row?.exePath)) sourcePath = row.exePath;
          if (sourcePath && matchMode === 'path' && !pattern) {
            input.value = pattern = sourcePath;
            combo?.syncClear();
            onChange({ pattern, matchMode });
          }
        }
        if (hist) history = hist;
        combo?.update(buildTargetOptions(processes, history));
        renderPreview();
      },
      getValue: () => ({ pattern, matchMode }),
      hasEdits() {
        // A resolved source path is the original target, not a manual edit.
        const baseline = originalMode === 'path' && !originalPattern ? sourcePath.trim() : originalPattern;
        return matchMode !== originalMode || input.value.trim() !== baseline;
      },
      setValue(p, m) { source = null; pattern = String(p || ''); input.value = pattern; if (m) { matchMode = m; modeSeg.inst?.setValue(m); } combo?.syncClear(); renderPreview(); },
      destroy() { combo?.destroy(); modeSeg.inst?.destroy(); }
    };
  }

  function groupMask(cores, group) {
    let mask = 0n;
    for (const c of cores) {
      if (c.group === group) mask |= 1n << BigInt(c.logicalProcessorIndex);
    }
    return mask;
  }

  // Match ProcessGovernanceEngine's precedence. A partial grid is never a
  // valid representation of an imported rule or a different machine.
  function affinityPreview(rule, native, cores, canUseSets, groups) {
    const soft = rule.cpuSetMode || 'none';
    const keep = reason => ({ mode: 'keep', note: reason + '。改选其他模式将替换原设置。' });
    if (rule.affinityMask) {
      if (soft !== 'none') return keep('原规则同时使用硬亲和性和 CPU Sets');
      const group = rule.affinityGroup ?? (groups.length === 1 ? groups[0] : null);
      const parsed = parseMaskBigInt(rule.affinityMask);
      if (!parsed.ok || !parsed.value || (parsed.value & ~groupMask(cores, group)))
        return keep('本机无法完整对应原掩码或处理器组');
      return { mode: 'hard', group };
    }
    if (soft === 'none') return { mode: 'none' };
    if (!canUseSets) return keep('本机无法核对原 CPU Sets');
    if (soft === 'p_cores' || soft === 'e_cores') {
      const cluster = soft === 'p_cores' ? 'P' : 'E';
      const ids = cores.filter(c => c.cluster === cluster).map(c => c.cpuSetId);
      if (!ids.length) return keep('本机未识别到原规则指定的 ' + cluster + ' 核');
      return { mode: 'cpusets', ids, note: '原规则动态匹配 ' + cluster + ' 核。改选其他软核后将使用固定 CPU Sets。' };
    }
    const direct = rule.cpuSetIds?.length;
    const requested = new Set(direct ? rule.cpuSetIds : rule.cpuSetIndices);
    const key = c => direct ? c.cpuSetId : c.logicalIndex;
    const mapping = new Map(native.map(c => [key(c), c.cpuSetId]));
    if (soft !== 'custom' || !requested.size || mapping.size !== native.length || [...requested].some(i => !mapping.has(i)))
      return keep('本机无法完整对应原 CPU Set ID 或逻辑核编号');
    return { mode: 'cpusets', ids: [...requested].map(i => mapping.get(i)) };
  }

  function mountAffinityMatrix(container, opts = {}) {
    const onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    const native = opts.topology?.cores || [];
    const rule = opts.rule;
    const normalized = CP.normalizeCores(native);
    const { mapped, canUseSets } = CP.selectionSupport(opts.topology, normalized);
    const cores = mapped ? normalized : [];
    const groups = [...new Set(cores.map(c => c.group))];
    const initial = affinityPreview(rule, native, cores, canUseSets, groups);
    let mode = initial.mode;
    let maskGroup = initial.group ?? (groups.length === 1 ? groups[0] : null);
    const modes = [['none', '不限制']];
    if (mode === 'keep') modes.unshift(['keep', '保留原设置']);
    if (canUseSets) modes.push(['cpusets', '优先使用 · CPU Sets']);
    if (mapped) modes.push(['hard', '仅允许 · 硬亲和性']);
    const modeSeg = makeSeg(modes, { label: 'CPU 亲和力模式', value: mode,
      onChange: v => { mode = v; syncUi(); emit(); } });
    const note = el('div', 'gov-note', [initial.note, !mapped ? '缺少可核对的处理器拓扑，暂不能选核。'
      : !canUseSets ? 'CPU Set ID 缺失或重复，暂不能设置软亲和性。' : ''].filter(Boolean).join(' '));
    note.hidden = !note.textContent;

    const warnMsg = el('span'), switchBtn = el('button', 'tool-btn', '切换至 CPU Sets');
    switchBtn.addEventListener('click', () => { mode = 'cpusets'; modeSeg.inst?.setValue('cpusets'); syncUi(); emit(); });
    const warnBox = el('div', 'lx-status re-group-warn', null, warnMsg, switchBtn);
    switchBtn.hidden = !canUseSets;
    warnBox.dataset.tone = 'warning';
    warnBox.hidden = true;

    const gridHost = el('div', 'cp-host');
    const gridCtrl = CP.mountCoreGrid(gridHost, {
      topology: cores,
      selectedCpuSetIds: initial.ids,
      selectedMask: mode === 'hard' ? rule.affinityMask : undefined,
      maskGroup,
      minSelected: 0,
      showPresets: true,
      showClear: true,
      showSummary: true,
      showMaskInSummary: mode === 'hard',
      onChange: () => { syncUi(); emit(); }
    });

    const hexInput = el('input', 'lx-input mono re-hex-input'), hexHint = el('div', 're-hex-hint');
    hexInput.placeholder = '0x00000000000000FF';
    hexInput.setAttribute('aria-label', '十六进制亲和力掩码');
    const hexTitle = el('span', '', '高级：64 位十六进制亲和力掩码');
    const hexButton = el('button', 're-hex-toggle', null, hexTitle);
    const hexPanel = el('div', 're-hex-panel', null, el('div', 're-hex-row', null, hexInput, hexHint));
    const hexDetails = el('div', 're-hex-details', null, hexButton, hexPanel);
    hexPanel.hidden = true;
    const hexFold = new root.LixingComponents.Disclosure(hexButton, hexPanel);
    hexButton.id = hexPanel.id + '-toggle';
    hexPanel.setAttribute('role', 'region');
    hexPanel.setAttribute('aria-labelledby', hexButton.id);
    hexHint.id = hexPanel.id + '-hint';
    hexInput.setAttribute('aria-describedby', hexHint.id);
    let maskTyped = false;
    function maskError(message = '') {
      // Keep the advice in the same line as validation so errors still fit
      // when a keyboard user opened the field at the bottom of the viewport.
      hexHint.textContent = message || '输入以 0x 开头的十六进制数或十进制正整数。';
      hexInput.setAttribute('aria-invalid', String(Boolean(message)));
    }
    hexInput.addEventListener('input', () => { maskTyped = true; maskError(); });
    hexInput.addEventListener('change', () => {
      if (mode !== 'hard') return;
      const next = currentValue();
      if (!next.valid) { maskError(next.error); return; }
      gridCtrl.setSelectedMask(next.affinityMask, next.affinityGroup, { silent: true });
      syncUi();
      emit();
    });
    const body = el('div', 're-affinity-body', null, warnBox, gridHost, hexDetails);
    container.replaceChildren(el('div', 're-affinity', null, el('div', 're-section-label', 'CPU 亲和力'), note, modeSeg.host, body));

    function computeState(gs = gridCtrl.getState()) {
      if (mode === 'none' || mode === 'keep') return { mode, cpuSetIds: [], affinityMask: null, affinityGroup: 0, valid: true, error: null };
      if (!gs.count) return { mode, cpuSetIds: [], affinityMask: null, affinityGroup: maskGroup, valid: false, error: '请至少选择一个逻辑处理器' };
      if (mode === 'cpusets') return { mode, cpuSetIds: gs.cpuSetIds, affinityMask: null, affinityGroup: 0, valid: true, error: null };
      if (gs.groups.length > 1) {
        const error = '硬亲和性仅支持单处理器组（≤64 线程）' + (canUseSets ? '，跨组请切换 CPU Sets' : '，请重新选核');
        return { mode, cpuSetIds: [], affinityMask: null, affinityGroup: gs.group, valid: false, error };
      }
      return { mode, cpuSetIds: [], affinityMask: gs.hexMask, affinityGroup: gs.group, valid: true, error: null };
    }

    // Submit and close can both happen before blur. Never fall back to the
    // last valid grid when the active mask text describes a different value.
    function currentValue(gs = gridCtrl.getState()) {
      const st = computeState(gs);
      if (mode !== 'hard' || hexInput.value === (st.affinityMask || '')) return st;
      const invalid = error => ({ ...st, affinityMask: null, valid: false, error });
      const parsed = parseMaskBigInt(hexInput.value);
      if (!parsed.ok) return invalid(parsed.error);
      if (!parsed.value) return invalid('请至少选择一个逻辑处理器');
      if (gs.groups.length > 1) return st;
      if (st.affinityGroup == null) return invalid('请先点选一个逻辑处理器确定处理器组');
      if (parsed.value & ~groupMask(cores, st.affinityGroup)) return invalid('掩码含当前处理器组未列出的核心');
      return { ...st, affinityMask: formatHexMask(parsed.value), valid: true, error: null };
    }

    function draftKey() {
      const gs = gridCtrl.getState();
      const st = currentValue(gs);
      return JSON.stringify(st.valid
        ? [mode, st.cpuSetIds, st.affinityGroup, st.affinityMask]
        : [mode, gs.selectedCores.map(c => c.key), mode === 'hard' ? hexInput.value : '']);
    }

    function getValue({ report = false } = {}) {
      const st = currentValue();
      if (report && !st.valid && mode === 'hard' && maskTyped) {
        maskError(st.error);
        hexFold.setExpanded(true, { animate: false, scroll: false });
        hexInput.focus({ preventScroll: true });
        hexDetails.scrollIntoView({ block: 'center', inline: 'nearest' });
      }
      return st;
    }

    function syncUi() {
      body.hidden = mode === 'none' || mode === 'keep';
      gridCtrl.setShowMaskInSummary(mode === 'hard');
      const gs = gridCtrl.getState();
      const st = computeState(gs);
      warnBox.hidden = mode !== 'hard' || gs.groups.length < 2;
      if (!warnBox.hidden) warnMsg.textContent = st.error;
      hexDetails.hidden = mode !== 'hard';
      if (hexDetails.hidden) hexFold.cancelScroll();
      if (mode === 'hard') {
        if (st.valid) maskGroup = st.affinityGroup;
        if (groups.length > 1) hexTitle.textContent =
          '高级：64 位十六进制亲和力掩码 · ' + (maskGroup == null ? '请先选核' : '组 ' + maskGroup);
        hexInput.value = st.affinityMask || '';
        maskTyped = false;
        maskError();
      }
    }

    const emit = () => onChange(computeState());
    syncUi();
    const openingKey = draftKey();
    return { getValue, hasEdits: () => draftKey() !== openingKey,
      destroy() { hexFold.destroy(); gridCtrl.destroy(); modeSeg.inst?.destroy(); } };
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
    const hint = '永久规则 GPU 优先级硬上限为「高于正常 (3)」，4/5 高危档仅限单进程手动临时调度';
    const note = el('div', 'gov-note', hint);
    container.replaceChildren(el('div', 're-prio-wrap', null, el('div', 're-section-label', 'GPU 优先级'), seg.host, note));
    return {
      getValue: () => gpuVal,
      setProtection(reason) {
        const message = gpuVal != null && reason ? reason : hint;
        if (note.textContent === message) return;
        note.className = message === hint ? 'gov-note' : 'gov-error';
        note.textContent = message;
      },
      destroy: () => seg.inst?.destroy()
    };
  }

  root.CoreSpecRuleEditor = Object.freeze({
    isProtectedName, isProcessProtected, instanceProtection, verifiedInstance, gpuProtectionScope,
    isLocalExePath, wildcardToRegex, matchProcess, previewMatches, ruleProtectionReason,
    formatHexMask, parseMaskBigInt, normalizeCluster, normalizeCores, mountTargetPicker, mountAffinityMatrix, mountRulePriorityControls
  });
})(window);
