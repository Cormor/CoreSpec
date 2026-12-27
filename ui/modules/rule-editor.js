/* CoreSpec v2 — Visual CPU Topology Affinity Matrix, C21 Target Picker & Priority Controls
 * Exports: window.CoreSpecRuleEditor (classic script, textContent-only, delegates topology/grid to CoreSpecCorePicker)
 */
(function (root) {
  'use strict';

  const CP = root.CoreSpecCorePicker;
  const OBS = root.CoreSpecGovObservation;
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
  const isLocalDirPath = path => typeof path === 'string' && /^[a-z]:[\\/][^:*?"\x00-\x1f]*$/i.test(path.trim());
  function ensureDirBoundary(dir) {
    const s = String(dir || '').trim();
    return !s ? '' : (/[\\/]$/.test(s) ? s : s + '\\');
  }
  function isPathUnderDir(exePath, dirPattern) {
    const p = String(exePath || '').trim().replace(/\//g, '\\').toLowerCase();
    const d = ensureDirBoundary(dirPattern).replace(/\//g, '\\').toLowerCase();
    return Boolean(p && d) && p.startsWith(d);
  }
  function parentDir(exePath) {
    const s = String(exePath || '').trim();
    const cut = Math.max(s.lastIndexOf('\\'), s.lastIndexOf('/'));
    if (cut < 0) return '';
    return cut === 2 && /^[a-z]:/i.test(s) ? s.slice(0, 3) : s.slice(0, cut);
  }
  const isCatchAllWildcard = pattern => /^[*]+(?:\.[*]+)?$/.test(String(pattern || '').trim());
  function allMatchers(rule) {
    if (OBS?.getAllRuleMatches) return OBS.getAllRuleMatches(rule);
    if (!rule) return [];
    const out = [];
    const pat = String(rule.pattern || '').trim();
    if (pat) out.push({ matchMode: rule.matchMode || 'name', pattern: pat });
    if (Array.isArray(rule.extraMatches)) {
      for (const m of rule.extraMatches) {
        if (!m) continue;
        const ep = String(m.pattern || '').trim();
        if (ep) out.push({ matchMode: m.matchMode || 'name', pattern: ep });
      }
    }
    return out;
  }

  function isCatchAllRule(rule) {
    if (OBS?.isCatchAllRule) return OBS.isCatchAllRule(rule);
    return allMatchers(rule).some(m => (m.matchMode || 'name') === 'wildcard' && isCatchAllWildcard(m.pattern));
  }
  function normalizePathForMatch(raw) {
    if (OBS?.normalizePathForMatch) return OBS.normalizePathForMatch(raw);
    let s = String(raw || '').trim();
    if (s.startsWith('\\\\?\\') || s.startsWith('\\??\\')) {
      s = s.slice(4);
      if (/^unc\\/i.test(s)) s = s.slice(3);
    }
    return s.replace(/\\/g, '/').replace(/\/+/g, '/');
  }
  function matchPathGlob(pattern, rawPath) {
    if (OBS?.matchPathGlob) return OBS.matchPathGlob(pattern, rawPath);
    const np = normalizePathForMatch(rawPath), pat = normalizePathForMatch(pattern);
    if (!np || !pat) return { matched: false, matchSpan: null, normalizedPath: np };
    const idx = np.toLowerCase().indexOf(pat.toLowerCase());
    return idx >= 0 ? { matched: true, matchSpan: [idx, pat.length], normalizedPath: np } : { matched: false, matchSpan: null, normalizedPath: np };
  }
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

  function matchConditionWithSpan(mode, rawPat, proc) {
    const pat = String(rawPat || '').trim();
    if (!pat || !proc) return { matched: false, matchSpan: null, normalizedPath: '' };
    const name = String(proc.name || '');
    const rawPath = String(proc.exePath || proc.path || '');
    const normPath = normalizePathForMatch(rawPath);
    if (mode === 'path') {
      const normPat = normalizePathForMatch(pat);
      const ok = Boolean(normPath && normPat) && normPath.toLowerCase() === normPat.toLowerCase();
      return { matched: ok, matchSpan: ok ? [0, normPath.length] : null, normalizedPath: normPath };
    }
    if (mode === 'dir') {
      const ok = Boolean(rawPath) && isPathUnderDir(rawPath, pat);
      if (!ok) return { matched: false, matchSpan: null, normalizedPath: normPath };
      const dirNorm = normalizePathForMatch(ensureDirBoundary(pat));
      return { matched: true, matchSpan: [0, Math.min(dirNorm.length, normPath.length)], normalizedPath: normPath };
    }
    if (mode === 'path_glob') {
      return matchPathGlob(pat, rawPath);
    }
    if (mode === 'regex') {
      // Regex evaluation is authoritative on the backend engine (anti-ReDoS).
      return { matched: false, matchSpan: null, normalizedPath: normPath };
    }
    const ok = mode === 'wildcard' ? wildcardToRegex(pat).test(name) : name.toLowerCase() === pat.toLowerCase();
    return { matched: ok, matchSpan: null, normalizedPath: normPath };
  }

  function matchProcessWithSpan(rule, proc) {
    if (!rule || !proc) return { matched: false, matchSpan: null, normalizedPath: '' };
    const matchers = allMatchers(rule);
    if (!matchers.length) return { matched: false, matchSpan: null, normalizedPath: '' };
    let fallbackNorm = '';
    for (const m of matchers) {
      const res = matchConditionWithSpan(m.matchMode || 'name', m.pattern, proc);
      if (!fallbackNorm && res.normalizedPath) fallbackNorm = res.normalizedPath;
      if (res.matched) return res;
    }
    return { matched: false, matchSpan: null, normalizedPath: fallbackNorm };
  }

  function matchProcess(rule, proc) {
    return matchProcessWithSpan(rule, proc).matched;
  }

  function conditionCovers(rMode, rPat, candMode, candPat) {
    if (isCatchAllRule({ matchMode: rMode, pattern: rPat })) return true;
    if (rMode === candMode) {
      if (rMode === 'dir') return isPathUnderDir(ensureDirBoundary(candPat), rPat);
      if (rMode === 'path' || rMode === 'path_glob') {
        return normalizePathForMatch(rPat).toLowerCase() === normalizePathForMatch(candPat).toLowerCase();
      }
      return rPat.toLowerCase() === candPat.toLowerCase();
    }
    if (rMode === 'dir' && candMode === 'path') return isPathUnderDir(candPat, rPat);
    if (rMode === 'path_glob' && candMode === 'path') return matchPathGlob(rPat, candPat).matched;
    if (rMode === 'name' && candMode === 'path') {
      const cn = normName(candPat), rn = normName(rPat);
      return Boolean(cn) && cn === rn;
    }
    if (rMode === 'wildcard' && (candMode === 'name' || candMode === 'path')) {
      const cn = normName(candPat);
      return Boolean(cn) && wildcardToRegex(rPat).test(cn);
    }
    return false;
  }

  function findShadowingRules(rules, candidate, candidateIndex = -1) {
    if (!Array.isArray(rules) || !candidate) return [];
    const candMatchers = allMatchers(candidate);
    if (!candMatchers.length) return [];
    const limit = candidateIndex >= 0 ? Math.min(candidateIndex, rules.length) : rules.length;
    const hits = [];
    for (let i = 0; i < limit; i++) {
      const r = rules[i];
      if (!r || !r.enabled || r.isQuarantined) continue;
      if (candidate.id != null && r.id != null && r.id === candidate.id) continue;
      const rMatchers = allMatchers(r);
      if (!rMatchers.length) continue;
      let covers = false;
      for (const rm of rMatchers) {
        for (const cm of candMatchers) {
          if (conditionCovers(rm.matchMode || 'name', rm.pattern, cm.matchMode || 'name', cm.pattern)) {
            covers = true;
            break;
          }
        }
        if (covers) break;
      }
      if (covers) hits.push({ index: i, rank: i + 1, rule: r });
    }
    return hits;
  }

  // GovernanceStore checks the literal filename for name/path/literal wildcard only.
  // dir / path_glob / regex / real wildcards are checked per-instance at runtime.
  function singleConditionProtectionReason(pattern, matchMode, forGpu = false) {
    if (!pattern || matchMode === 'dir' || matchMode === 'path_glob' || matchMode === 'regex' ||
        (matchMode === 'wildcard' && /[*?]/.test(pattern))) return '';
    const name = normName(pattern);
    if (!name) return '';
    if (isProtectedName(name)) return name + ' 受保护，不能对其设置自动治理规则。';
    return forGpu && isProtectedName(name, true)
      ? name + ' 的 GPU 优先级受保护。请选择「不修改」以保存其他设置。' : '';
  }

  function ruleProtectionReason(rule, forGpu = false) {
    if (!rule) return '';
    const matchers = allMatchers(rule);
    if (!matchers.length) return '';
    for (const m of matchers) {
      const reason = singleConditionProtectionReason(m.pattern, m.matchMode || 'name', forGpu);
      if (reason) return reason;
    }
    return '';
  }

  function protectedGroupReason(p) {
    const prot = instanceProtection(p);
    if (prot === 'self') return '核鉴自身受保护';
    if (prot === 'windows') return 'Windows 保护进程';
    if (normName(p?.name) === 'explorer.exe') return '桌面外壳受保护';
    return '系统关键进程受保护';
  }

  function previewMatches(rule, processes, { forGpu = false } = {}) {
    let matchedCount = 0, actionableCount = 0, protectedCount = 0, gpuOnlyCount = 0;
    const protectedNames = [], seen = new Set();
    const actMap = new Map(), protMap = new Map();
    const pushGroup = (map, p, gpuOnly, reason, matchInfo) => {
      const name = String(p.name || '').trim() || `PID ${p.pid}`;
      const path = String(p.exePath || p.path || '').trim();
      const normPath = matchInfo?.normalizedPath || normalizePathForMatch(path);
      const key = name.toLowerCase() + '\0' + path.toLowerCase();
      let rec = map.get(key);
      if (!rec) map.set(key, rec = {
        name, path, normalizedPath: normPath, matchSpan: matchInfo?.matchSpan || null,
        count: 0, pids: [], createTimes: [], gpuOnly: Boolean(gpuOnly), reason: reason || ''
      });
      rec.count++;
      if (p.pid != null) {
        rec.pids.push(p.pid);
        rec.createTimes.push(p.createTime != null ? String(p.createTime) : '');
      }
      if (gpuOnly && !rec.gpuOnly) { rec.gpuOnly = true; rec.reason = reason || rec.reason; }
    };
    for (const p of (processes || [])) {
      const m = matchProcessWithSpan(rule, p);
      if (!m.matched) continue;
      matchedCount++;
      if (isProcessProtected(p)) {
        protectedCount++;
        const n = p.name || `PID ${p.pid}`;
        if (!seen.has(n.toLowerCase())) { seen.add(n.toLowerCase()); protectedNames.push(n); }
        pushGroup(protMap, p, false, protectedGroupReason(p), m);
      } else {
        actionableCount++;
        const gpuOnly = Boolean(forGpu && isProtectedName(p.name, true));
        if (gpuOnly) gpuOnlyCount++;
        pushGroup(actMap, p, gpuOnly, gpuOnly ? '仅跳过 GPU 优先级设置' : '', m);
      }
    }
    const sortGroups = m => [...m.values()].sort((a, b) => b.count - a.count || a.name.localeCompare(b.name));
    return {
      matchedCount, actionableCount, protectedCount, protectedNames, gpuOnlyCount,
      actionableGroups: sortGroups(actMap),
      protectedGroups: sortGroups(protMap)
    };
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

  const MATCH_MODE_OPTIONS = Object.freeze([
    { value: 'name', label: '同名程序' },
    { value: 'wildcard', label: '通配符' },
    { value: 'path', label: '仅此路径' },
    { value: 'dir', label: '目录下程序' },
    { value: 'path_glob', label: '部分路径' },
    { value: 'regex', label: '路径正则' }
  ]);

  const PLACEHOLDERS = Object.freeze({
    path: '输入进程名、路径或通配符（如 game*.exe）…',
    dir: '输入目录路径（如 D:\\Games）或浏览文件夹…',
    path_glob: '输入部分路径或路径通配（如 SteamLibrary/steamapps/common 或 Games/*/app.exe）…',
    regex: '输入正斜杠路径正则（如 /Games/[^/]+/app\\.exe$）…',
    name: '输入精确进程名（如 GameA.exe）…',
    wildcard: '输入进程名通配符（如 game*.exe）…'
  });

  function extractFileName(raw) {
    const s = String(raw || '').trim();
    if (!s) return '';
    const cut = Math.max(s.lastIndexOf('\\'), s.lastIndexOf('/'));
    return (cut >= 0 ? s.slice(cut + 1) : s).trim();
  }

  function hasUnescapedWindowsBackslash(pat) {
    if (OBS?.hasUnescapedWindowsBackslash) return OBS.hasUnescapedWindowsBackslash(pat);
    return Boolean(pat && pat.includes('\\'));
  }

  function convertBackslashesToSlashes(pat) {
    if (OBS?.convertBackslashesToSlashes) return OBS.convertBackslashesToSlashes(pat);
    return String(pat || '').replace(/\\/g, '/').replace(/\/+/g, '/');
  }

  function escapeToPathRegex(raw) {
    if (OBS?.escapeToPathRegex) return OBS.escapeToPathRegex(raw);
    return normalizePathForMatch(raw).replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  }

  // Shared input-driven mode inference with anti-hijack guard for path_glob / regex.
  function inferModeFromInput(rawPattern, currentMode) {
    if (currentMode === 'path_glob' || currentMode === 'regex') return null;
    const p = String(rawPattern || '').trim();
    if (!p) return null;
    const hasWildcard = /[*?]/.test(p);
    const hasSep = /[\\/]/.test(p);
    if (hasWildcard) return hasSep ? 'path_glob' : 'wildcard';
    if (currentMode !== 'dir' && /^[a-z]:[\\/]/i.test(p)) return 'path';
    return null;
  }

  // Shared format conversion when switching match modes on an existing pattern.
  function convertPatternBetweenModes(rawPattern, fromMode, toMode) {
    const p = String(rawPattern || '').trim();
    if (!p || fromMode === toMode) return p;
    if (fromMode === 'path' && toMode === 'dir') {
      return parentDir(p) || p;
    }
    if ((fromMode === 'path' || fromMode === 'dir') && toMode === 'path_glob') {
      return normalizePathForMatch(p) || p;
    }
    if ((fromMode === 'path' || fromMode === 'dir' || fromMode === 'name') && toMode === 'regex') {
      return escapeToPathRegex(p) || p;
    }
    if (fromMode === 'path' && toMode === 'name') {
      const fname = extractFileName(p);
      return fname || p;
    }
    return p;
  }

  // Shared single-condition static validation (used by both primary and extra condition rows).
  function validateSingleCondition(matchMode, rawPattern, opts = {}) {
    const mode = matchMode || 'name';
    const pat = String(rawPattern || '').trim();
    const warnings = [];
    if (!pat) {
      return opts.allowEmpty
        ? { valid: true, error: '', warnings, protectionReason: '' }
        : { valid: false, error: '请指定匹配目标', warnings, protectionReason: '' };
    }
    if (/[\x00-\x1f\x7f]/.test(pat)) {
      return { valid: false, error: '匹配模式不能包含控制字符', warnings, protectionReason: '' };
    }
    const prot = singleConditionProtectionReason(pat, mode, Boolean(opts.forGpu));
    if (prot) {
      return { valid: false, error: prot, warnings, protectionReason: prot };
    }
    if (mode === 'path' && !isLocalExePath(pat)) {
      return {
        valid: false,
        error: '请指定完整的本地 .exe 路径（如 D:\\Games\\App.exe），或切换匹配方式。',
        warnings,
        protectionReason: ''
      };
    }
    if (mode === 'dir') {
      if (/[*?]/.test(pat)) {
        return {
          valid: false,
          error: '目录路径不能包含通配符（* 或 ?），如需路径通配请切换至「部分路径」。',
          warnings,
          protectionReason: ''
        };
      }
      if (!isLocalDirPath(pat)) {
        return {
          valid: false,
          error: '请指定完整的本地目录路径（如 D:\\Games），或浏览文件夹。',
          warnings,
          protectionReason: ''
        };
      }
    }
    if (mode === 'path_glob' || mode === 'regex') {
      if (OBS?.staticValidatePattern) {
        const sv = OBS.staticValidatePattern(mode, pat);
        if (Array.isArray(sv.warnings)) warnings.push(...sv.warnings);
        if (!sv.valid) {
          return { valid: false, error: sv.error || '匹配模式无效', warnings, protectionReason: '' };
        }
      } else if (mode === 'regex' && hasUnescapedWindowsBackslash(pat)) {
        warnings.push('检测到 Windows 反斜杠 `\\`：正则匹配针对正斜杠 `/` 规范路径，建议转为 `/`');
      }
    }
    return { valid: true, error: '', warnings, protectionReason: '' };
  }

  let conditionRowSeq = 0;

  // Compact reusable condition row for extraMatches (PermanentRule / CpuLimiter / Watchdog).
  // Zero native <select>: 100% C12 LixingComponents.Select + C21 LixingComponents.Combobox.
  function mountConditionRow(container, opts = {}) {
    const lx = root.LixingComponents;
    let rowIndex = Number.isInteger(opts.index) && opts.index >= 0 ? opts.index : 0;
    let processes = Array.isArray(opts.processes) ? opts.processes : [];
    let history = Array.isArray(opts.history) ? opts.history : [];
    let pattern = String(opts.pattern ?? opts.value ?? '').trim();
    let matchMode = opts.matchMode || inferModeFromInput(pattern, 'name') || 'name';
    let forGpu = Boolean(opts.forGpu);
    let modeJustSwitched = false;
    let destroyed = false;

    const onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    const onRemove = typeof opts.onRemove === 'function' ? opts.onRemove : null;
    const onValidationChange = typeof opts.onValidationChange === 'function' ? opts.onValidationChange : null;

    const rowUid = `gov-extra-row-${++conditionRowSeq}`;
    const errId = `${rowUid}-err`;

    const modeHost = el('div', 'gov-extra-mode-host');
    const input = el('input', 'lx-input gov-extra-pattern');
    input.type = 'text';
    input.value = pattern;

    const clearBtn = el('button', 'tool-btn gov-extra-clear', '×');
    const inputWrap = el('div', 'gov-extra-input-wrap', null, input, clearBtn);

    const browseBtn = el('button', 'tool-btn gov-extra-browse', '浏览 .exe…');
    const removeBtn = el('button', 'tool-btn gov-extra-remove', '×');

    const mainLine = el('div', 'gov-extra-main', null, modeHost, inputWrap, browseBtn, removeBtn);

    const toGlobBtn = el('button', 'tool-btn re-helper-btn gov-extra-to-glob', '转为部分路径');
    const toRegexBtn = el('button', 'tool-btn re-helper-btn gov-extra-to-regex', '转义为正则');
    const helpersBox = el('div', 'gov-extra-helpers', null, toGlobBtn, toRegexBtn);
    helpersBox.hidden = true;

    const warnText = el('span', 're-regex-warn-text');
    const fixSlashBtn = el('button', 'tool-btn re-helper-btn gov-extra-fix-slash', '一键转为 /');
    const warnBox = el('div', 're-regex-warn gov-extra-warn', null, warnText, fixSlashBtn);
    warnBox.hidden = true;

    const auxBar = el('div', 'gov-extra-aux', null, helpersBox, warnBox);
    auxBar.hidden = true;

    const errEl = el('div', 'gov-extra-row-err');
    errEl.id = errId;
    errEl.setAttribute('role', 'alert');
    errEl.hidden = true;

    const rowRoot = el('div', 'gov-extra-row', null, mainLine, auxBar, errEl);
    rowRoot.dataset.mode = matchMode;

    let modeSelect = null;
    let fallbackModeBtn = null;
    if (lx && lx.Select) {
      modeSelect = new lx.Select(modeHost, {
        label: `附加匹配 ${rowIndex + 1} 方式`,
        options: MATCH_MODE_OPTIONS,
        value: matchMode,
        onChange: nextMode => {
          if (destroyed || !nextMode || nextMode === matchMode) return;
          const prevMode = matchMode;
          matchMode = nextMode;
          if (pattern) {
            const converted = convertPatternBetweenModes(pattern, prevMode, nextMode);
            if (converted !== pattern) {
              pattern = converted;
              input.value = pattern;
              combo?.syncClear();
            }
          }
          modeJustSwitched = Boolean(pattern);
          syncUi();
          emit();
        }
      });
      modeSelect.button.classList.add('gov-extra-mode');
    } else {
      // Zero native <select> fallback even if LixingComponents is unavailable.
      fallbackModeBtn = el('button', 'lx-combobox gov-extra-mode', MATCH_MODE_OPTIONS.find(o => o.value === matchMode)?.label || matchMode);
      modeHost.append(fallbackModeBtn);
    }

    function syncAriaIndex() {
      const n = rowIndex + 1;
      input.setAttribute('aria-label', `附加匹配 ${n} 目标`);
      clearBtn.setAttribute('aria-label', `清除附加匹配 ${n}`);
      removeBtn.setAttribute('aria-label', `删除附加匹配 ${n}`);
      if (modeSelect) {
        modeSelect.button.setAttribute('aria-label', `附加匹配 ${n} 方式`);
        modeSelect.list.setAttribute('aria-label', `附加匹配 ${n} 方式`);
      } else if (fallbackModeBtn) {
        fallbackModeBtn.setAttribute('aria-label', `附加匹配 ${n} 方式`);
      }
    }

    function syncModeSelector() {
      rowRoot.dataset.mode = matchMode;
      if (modeSelect) {
        modeSelect.update(MATCH_MODE_OPTIONS, matchMode);
      } else if (fallbackModeBtn) {
        fallbackModeBtn.textContent = MATCH_MODE_OPTIONS.find(o => o.value === matchMode)?.label || matchMode;
      }
    }

    function updateValidation() {
      const validation = validateSingleCondition(matchMode, pattern, { forGpu, allowEmpty: true });
      if (!validation.valid && validation.error) {
        errEl.textContent = validation.error;
        errEl.hidden = false;
        input.setAttribute('aria-invalid', 'true');
        input.setAttribute('aria-describedby', errId);
      } else {
        errEl.textContent = '';
        errEl.hidden = true;
        input.removeAttribute('aria-invalid');
        input.removeAttribute('aria-describedby');
      }
      return validation;
    }

    function syncUi() {
      const isDir = matchMode === 'dir';
      const picker = isDir ? opts.pickFolder : opts.pickExecutable;
      browseBtn.textContent = isDir ? '浏览文件夹…' : '浏览 .exe…';
      browseBtn.hidden = typeof picker !== 'function';
      input.placeholder = PLACEHOLDERS[matchMode] || PLACEHOLDERS.path;
      rowRoot.dataset.mode = matchMode;

      const hasPathLike = /[\\/]/.test(pattern) || matchMode === 'path' || matchMode === 'dir';
      const showToGlob = Boolean(pattern) && matchMode !== 'path_glob' && (hasPathLike || modeJustSwitched);
      const showToRegex = Boolean(pattern) && matchMode !== 'regex' && (hasPathLike || matchMode === 'path_glob' || modeJustSwitched);
      toGlobBtn.hidden = !showToGlob;
      toGlobBtn.title = '将当前路径规范为正斜杠并切换为部分路径模式';
      toRegexBtn.hidden = !showToRegex;
      toRegexBtn.title = '将当前路径或文本安全转义为正斜杠路径正则';
      helpersBox.hidden = !showToGlob && !showToRegex;

      const showBackslashWarn = matchMode === 'regex' && Boolean(pattern) && hasUnescapedWindowsBackslash(pattern);
      if (showBackslashWarn) {
        warnText.textContent = '检测到 Windows 反斜杠，路径正则针对正斜杠 `/` 匹配';
        fixSlashBtn.hidden = !pattern.includes('\\');
        warnBox.hidden = false;
      } else {
        warnText.textContent = '';
        warnBox.hidden = true;
      }
      auxBar.hidden = helpersBox.hidden && warnBox.hidden;

      if (!combo) clearBtn.disabled = !input.value || input.disabled || input.readOnly;
      return updateValidation();
    }

    let lastValidation = null;
    function emit() {
      const validation = syncUi();
      lastValidation = validation;
      onValidationChange?.(validation);
      onChange({ matchMode, pattern, validation });
    }

    const combo = lx && lx.Combobox ? new lx.Combobox(input, {
      label: `附加匹配 ${rowIndex + 1} 目标`,
      clear: clearBtn,
      openOnFocus: opts.openOnFocus !== false,
      options: buildTargetOptions(processes, history),
      onInput: val => {
        if (destroyed) return;
        pattern = String(val || '').trim();
        if (!pattern) modeJustSwitched = false;
        const inferred = inferModeFromInput(pattern, matchMode);
        if (inferred && inferred !== matchMode) {
          matchMode = inferred;
          syncModeSelector();
        }
        emit();
      },
      onChange: (val, opt) => {
        if (destroyed) return;
        pattern = String(val || '').trim();
        input.value = pattern;
        matchMode = opt?.matchModeHint || (/^[a-z]:[\\/]/i.test(pattern) ? 'path' : 'name');
        modeJustSwitched = false;
        syncModeSelector();
        combo?.syncClear();
        emit();
      }
    }) : null;

    if (!combo) {
      input.addEventListener('input', () => {
        if (destroyed) return;
        pattern = input.value.trim();
        if (!pattern) modeJustSwitched = false;
        const inferred = inferModeFromInput(pattern, matchMode);
        if (inferred && inferred !== matchMode) {
          matchMode = inferred;
          syncModeSelector();
        }
        emit();
      });
      clearBtn.addEventListener('click', () => {
        if (destroyed || input.disabled || input.readOnly) return;
        pattern = '';
        input.value = '';
        modeJustSwitched = false;
        input.focus();
        emit();
      });
    }

    browseBtn.addEventListener('click', async () => {
      if (destroyed) return;
      const isDir = matchMode === 'dir';
      const picker = isDir ? opts.pickFolder : opts.pickExecutable;
      if (typeof picker !== 'function') return;
      browseBtn.disabled = true;
      try {
        const res = await picker();
        if (destroyed) return;
        if (res && !res.canceled && res.path) {
          const chosen = String(res.path);
          if (matchMode === 'path_glob') {
            pattern = normalizePathForMatch(chosen);
          } else if (matchMode === 'regex') {
            pattern = escapeToPathRegex(chosen);
          } else {
            pattern = chosen;
            matchMode = isDir ? 'dir' : 'path';
            syncModeSelector();
          }
          modeJustSwitched = false;
          input.value = pattern;
          combo?.syncClear();
          emit();
        }
      } finally {
        if (!destroyed) browseBtn.disabled = false;
      }
    });

    toGlobBtn.addEventListener('click', () => {
      if (destroyed || matchMode === 'path_glob') return;
      const norm = normalizePathForMatch(pattern);
      matchMode = 'path_glob';
      if (norm) { pattern = norm; input.value = pattern; }
      modeJustSwitched = false;
      syncModeSelector();
      combo?.syncClear();
      emit();
    });

    toRegexBtn.addEventListener('click', () => {
      if (destroyed || matchMode === 'regex') return;
      const escaped = escapeToPathRegex(pattern);
      matchMode = 'regex';
      if (escaped) { pattern = escaped; input.value = pattern; }
      modeJustSwitched = false;
      syncModeSelector();
      combo?.syncClear();
      emit();
    });

    fixSlashBtn.addEventListener('click', () => {
      if (destroyed || !pattern) return;
      pattern = convertBackslashesToSlashes(pattern);
      input.value = pattern;
      combo?.syncClear();
      emit();
    });

    removeBtn.addEventListener('click', () => {
      if (destroyed) return;
      onRemove?.();
    });

    syncAriaIndex();
    lastValidation = syncUi();

    if (container) {
      if (opts.append) container.append(rowRoot);
      else container.replaceChildren(rowRoot);
    }

    return {
      el: rowRoot,
      input,
      getValue: () => ({ matchMode, pattern }),
      getValidation: (vOpts = {}) => validateSingleCondition(matchMode, pattern, {
        forGpu,
        allowEmpty: vOpts.allowEmpty !== false
      }),
      setValue(nextPattern, nextMode, { silent = false } = {}) {
        if (destroyed) return;
        pattern = String(nextPattern ?? '').trim();
        input.value = pattern;
        if (nextMode) {
          matchMode = nextMode;
          syncModeSelector();
        }
        modeJustSwitched = false;
        combo?.syncClear();
        if (silent) {
          lastValidation = syncUi();
        } else {
          emit();
        }
      },
      setMode(nextMode, { convert = true, silent = false } = {}) {
        if (destroyed || !nextMode || nextMode === matchMode) return;
        const prevMode = matchMode;
        matchMode = nextMode;
        if (convert && pattern) {
          const converted = convertPatternBetweenModes(pattern, prevMode, nextMode);
          if (converted !== pattern) {
            pattern = converted;
            input.value = pattern;
            combo?.syncClear();
          }
        }
        syncModeSelector();
        if (silent) {
          lastValidation = syncUi();
        } else {
          emit();
        }
      },
      setForGpu(value) {
        if (destroyed) return;
        const next = Boolean(value);
        if (forGpu === next) return;
        forGpu = next;
        const validation = updateValidation();
        lastValidation = validation;
        onValidationChange?.(validation);
      },
      setIndex(nextIndex) {
        if (destroyed || !Number.isInteger(nextIndex) || nextIndex < 0) return;
        rowIndex = nextIndex;
        syncAriaIndex();
      },
      updateProcesses(list, hist) {
        if (destroyed) return;
        processes = Array.isArray(list) ? list : [];
        if (hist !== undefined) history = Array.isArray(hist) ? hist : [];
        combo?.update(buildTargetOptions(processes, history));
      },
      focus({ open = false } = {}) {
        if (destroyed) return;
        if (combo && !open) {
          combo.suppressFocusOpen = true;
          input.focus();
          combo.suppressFocusOpen = false;
        } else {
          input.focus();
        }
      },
      destroy() {
        if (destroyed) return;
        destroyed = true;
        modeSelect?.destroy();
        combo?.destroy();
        if (opts.append) rowRoot.remove();
      }
    };
  }

  function mountTargetPicker(container, opts = {}) {
    // A source is a one-time hint, not a binding. Never reclaim an edited
    // draft, even if the text was cleared or IME composition has just begun.
    let source = opts.source, sourcePath = source?.exePath || '';
    let loading = Boolean(opts.pending), unavailable = false;
    let processes = opts.processes || [], history = opts.history || [], pattern = String(opts.value || '');
    let extraMatches = Array.isArray(opts.extraMatches) ? opts.extraMatches.filter(m => m && String(m.pattern || '').trim()) : [];
    let matchMode = opts.matchMode || (/[*?]/.test(pattern) ? 'wildcard' : (/^[a-z]:\\/i.test(pattern) ? 'path' : 'name'));
    const originalMode = matchMode, originalPattern = pattern.trim();
    let forGpu = Boolean(opts.forGpu);
    const onChange = typeof opts.onChange === 'function' ? opts.onChange : () => {};
    const onPatternError = typeof opts.onPatternError === 'function' ? opts.onPatternError : () => {};
    const testPatternFn = typeof opts.testPattern === 'function' ? opts.testPattern : null;
    const onLocateInstance = typeof opts.onLocateInstance === 'function' ? opts.onLocateInstance : null;

    const input = el('input', 'lx-input re-target-input');
    input.type = 'text'; input.value = pattern; input.placeholder = '输入进程名、路径或通配符（如 game*.exe）…'; input.setAttribute('aria-label', '目标进程');
    const clearBtn = el('button', 'tool-btn re-clear-btn', '×'); clearBtn.setAttribute('aria-label', '清除目标');
    const browseBtn = el('button', 'tool-btn re-browse-btn', '浏览 .exe…');
    const preview = el('div', 're-preview-pill mono');
    preview.setAttribute('role', 'status');
    const matchesBtn = el('button', 'tool-btn re-matches-toggle', '展开命中程序');
    matchesBtn.hidden = true;
    const matchesPanel = el('div', 're-matches-panel');
    matchesPanel.hidden = true;

    // Pattern conversion helpers + regex backslash warning (never mutates user text unless clicked)
    const regexWarnText = el('span', 're-regex-warn-text');
    const fixSlashBtn = el('button', 'tool-btn re-helper-btn', '一键转为 /');
    const regexWarnBox = el('div', 're-regex-warn', null, regexWarnText, fixSlashBtn);
    regexWarnBox.hidden = true;

    const toGlobBtn = el('button', 'tool-btn re-helper-btn', '转为部分路径');
    const toRegexBtn = el('button', 'tool-btn re-helper-btn', '转义为正则');
    const sandboxBtn = el('button', 'tool-btn re-helper-btn re-sandbox-toggle', '离线路径试匹配演练');
    const helperBar = el('div', 're-pattern-helpers', null, toGlobBtn, toRegexBtn, sandboxBtn);

    // Collapsible C03 Offline Path Match Sandbox (excluded from hasEdits())
    const sandboxInput = el('textarea', 'lx-input mono re-sandbox-input');
    sandboxInput.rows = 3;
    sandboxInput.placeholder = '每行输入 1 条测试路径（最多 20 行），例如：\nE:\\SteamLibrary\\steamapps\\common\\Game\\g.exe\nD:\\Games\\V1\\app.exe';
    sandboxInput.setAttribute('aria-label', '离线路径试匹配示例');
    const sandboxRunBtn = el('button', 'tool-btn re-helper-btn', '运行试匹配');
    const sandboxStatus = el('span', 're-sandbox-status mono');
    const sandboxResults = el('div', 're-sandbox-results');
    const sandboxPanel = el('div', 're-sandbox-panel', null,
      el('div', 're-sandbox-bar', null, el('span', 'gov-note', '仅用于离线测试匹配规则，不计入草稿修改'), sandboxRunBtn, sandboxStatus),
      sandboxInput,
      sandboxResults
    );
    sandboxPanel.hidden = true;

    const lx = root.LixingComponents;
    let lastMatchGroupCount = 0;
    const syncMatchesBtnLabel = expanded => {
      matchesBtn.textContent = (expanded ? '收起命中程序' : '展开命中程序') + (lastMatchGroupCount > 0 ? ` (${lastMatchGroupCount} 项)` : '');
    };
    const matchesFold = lx && lx.Disclosure ? new lx.Disclosure(matchesBtn, matchesPanel, {
      onChange: expanded => syncMatchesBtnLabel(expanded)
    }) : null;
    if (matchesFold) {
      if (!matchesPanel.id) matchesPanel.id = 're-matches-' + Math.random().toString(36).slice(2, 8);
      matchesBtn.id = matchesPanel.id + '-toggle';
      matchesPanel.setAttribute('role', 'region');
      matchesPanel.setAttribute('aria-labelledby', matchesBtn.id);
    }
    const sandboxFold = lx && lx.Disclosure ? new lx.Disclosure(sandboxBtn, sandboxPanel, {
      onChange: expanded => {
        sandboxBtn.textContent = expanded ? '收起离线演练' : '离线路径试匹配演练';
        if (expanded && sandboxInput.value.trim()) scheduleBackendTest(true);
      }
    }) : null;
    if (sandboxFold) {
      if (!sandboxPanel.id) sandboxPanel.id = 're-sandbox-' + Math.random().toString(36).slice(2, 8);
      sandboxBtn.id = sandboxPanel.id + '-toggle';
      sandboxPanel.setAttribute('role', 'region');
      sandboxPanel.setAttribute('aria-labelledby', sandboxBtn.id);
    }

    function syncModeUi() {
      const isDir = matchMode === 'dir';
      browseBtn.textContent = isDir ? '浏览文件夹…' : '浏览 .exe…';
      input.placeholder = PLACEHOLDERS[matchMode] || PLACEHOLDERS.path;
      toGlobBtn.disabled = matchMode === 'path_glob';
      toGlobBtn.title = matchMode === 'path_glob' ? '当前已是部分路径模式' : '将当前路径规范为正斜杠并切换为部分路径模式';
      toRegexBtn.disabled = matchMode === 'regex';
      toRegexBtn.title = matchMode === 'regex' ? '当前已是路径正则模式' : '将当前路径或文本安全转义为正斜杠路径正则';
      updateHelperWarnings();
    }

    function updateHelperWarnings(backendWarnings = null) {
      const msgs = [];
      if (matchMode === 'regex' && OBS?.hasUnescapedWindowsBackslash?.(pattern)) {
        msgs.push('检测到 Windows 反斜杠，路径正则针对正斜杠 `/` 匹配');
      }
      if (Array.isArray(backendWarnings)) {
        for (const w of backendWarnings) {
          if (w && !msgs.includes(w)) msgs.push(w);
        }
      }
      if (msgs.length) {
        regexWarnText.textContent = msgs.join(' · ');
        fixSlashBtn.hidden = matchMode !== 'regex' || !pattern.includes('\\');
        regexWarnBox.hidden = false;
      } else {
        regexWarnBox.hidden = true;
        regexWarnText.textContent = '';
      }
    }

    syncModeUi();
    input.addEventListener('compositionstart', () => { source = null; });

    let testTimer = null;
    let testSeq = 0;
    let destroyed = false;

    const emit = (modeOnly = false) => {
      if (!modeOnly) source = null;
      const stats = renderPreview();
      onChange({ pattern, matchMode, preview: stats });
    };

    const modeSeg = makeSeg([
      ['path', '仅此路径'],
      ['dir', '目录下程序'],
      ['path_glob', '部分路径'],
      ['regex', '路径正则'],
      ['name', '同名程序'],
      ['wildcard', '通配符']
    ], {
      label: '匹配方式', value: matchMode, onChange: v => {
        const prevMode = matchMode;
        if (source) {
          if (v === 'path') pattern = sourcePath;
          else if (v === 'dir') pattern = parentDir(sourcePath);
          else if (v === 'path_glob') pattern = normalizePathForMatch(sourcePath) || source.name;
          else if (v === 'regex') pattern = escapeToPathRegex(sourcePath || source.name) || source.name;
          else pattern = source.name;
          input.value = pattern;
          combo?.syncClear();
        } else if (pattern) {
          const converted = convertPatternBetweenModes(pattern, prevMode, v);
          if (converted !== pattern) {
            pattern = converted;
            input.value = pattern;
            combo?.syncClear();
          }
        }
        matchMode = v;
        syncModeUi();
        emit(true);
      }
    }, 'lx-segments--compact re-mode-seg');

    fixSlashBtn.addEventListener('click', () => {
      if (!pattern) return;
      pattern = OBS?.convertBackslashesToSlashes ? OBS.convertBackslashesToSlashes(pattern) : pattern.replace(/\\/g, '/');
      input.value = pattern;
      combo?.syncClear();
      syncModeUi();
      emit();
    });

    toGlobBtn.addEventListener('click', () => {
      if (matchMode === 'path_glob') return;
      const base = pattern.trim() || sourcePath || '';
      const norm = normalizePathForMatch(base);
      matchMode = 'path_glob';
      if (norm) { pattern = norm; input.value = pattern; }
      modeSeg.inst?.setValue('path_glob');
      combo?.syncClear();
      syncModeUi();
      emit();
    });

    toRegexBtn.addEventListener('click', () => {
      if (matchMode === 'regex') return;
      const base = pattern.trim() || sourcePath || '';
      const escaped = OBS?.escapeToPathRegex ? OBS.escapeToPathRegex(base) : normalizePathForMatch(base).replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
      matchMode = 'regex';
      if (escaped) { pattern = escaped; input.value = pattern; }
      modeSeg.inst?.setValue('regex');
      combo?.syncClear();
      syncModeUi();
      emit();
    });

    const previewRow = el('div', 're-preview-row', null, preview, matchesBtn);
    container.replaceChildren(el('div', 're-target', null,
      el('div', 're-target-row', null, input, clearBtn, browseBtn),
      modeSeg.host,
      helperBar,
      regexWarnBox,
      previewRow,
      matchesPanel,
      sandboxPanel
    ));

    const combo = lx && lx.Combobox ? new lx.Combobox(input, {
      label: '目标进程', clear: clearBtn, openOnFocus: !source, options: buildTargetOptions(processes, history),
      onInput: val => {
        pattern = val.trim();
        // Never hijack user into 'wildcard' when editing path_glob or regex!
        const inferred = inferModeFromInput(pattern, matchMode);
        if (inferred && inferred !== matchMode) {
          matchMode = inferred;
          modeSeg.inst?.setValue(matchMode);
          syncModeUi();
        }
        updateHelperWarnings();
        emit();
      },
      onChange: (val, opt) => {
        pattern = String(val || ''); input.value = pattern;
        matchMode = opt?.matchModeHint || (/^[a-z]:\\/i.test(pattern) ? 'path' : 'name');
        modeSeg.inst?.setValue(matchMode); syncModeUi(); emit();
      }
    }) : null;

    if (combo) {
      input.addEventListener('click', () => {
        if (!input.disabled && !input.readOnly && !combo.opened) combo.open();
      });
    }

    browseBtn.addEventListener('click', async () => {
      const isDir = matchMode === 'dir';
      const picker = isDir ? opts.pickFolder : opts.pickExecutable;
      if (typeof picker !== 'function') return;
      browseBtn.disabled = true;
      try {
        const res = await picker();
        if (res && !res.canceled && res.path) {
          const chosen = String(res.path);
          if (matchMode === 'path_glob') {
            pattern = normalizePathForMatch(chosen);
          } else if (matchMode === 'regex') {
            pattern = OBS?.escapeToPathRegex ? OBS.escapeToPathRegex(chosen) : normalizePathForMatch(chosen);
          } else {
            pattern = chosen;
            matchMode = isDir ? 'dir' : 'path';
            modeSeg.inst?.setValue(matchMode);
          }
          input.value = pattern;
          syncModeUi(); combo?.syncClear(); emit();
        }
      } finally { browseBtn.disabled = false; }
    });

    function hideMatches() {
      matchesBtn.hidden = true;
      matchesFold?.setExpanded(false, { animate: false, scroll: false });
      matchesFold?.cancelScroll?.();
      matchesPanel.hidden = true;
      matchesPanel.replaceChildren();
    }

    function renderMatchesList(st) {
      if (!st || st.matchedCount <= 0) { hideMatches(); return; }
      lastMatchGroupCount = st.actionableGroups.length + st.protectedGroups.length;
      syncMatchesBtnLabel(matchesBtn.getAttribute('aria-expanded') === 'true');
      matchesBtn.hidden = false;
      const makeSection = (title, totalCount, groups, isProt) => {
        const sec = el('div', 're-matches-group');
        if (isProt) sec.dataset.tone = 'protected';
        sec.append(el('div', 're-matches-group-title', `${title}（${totalCount}）`));
        const list = el('div', 're-matches-list');
        for (const g of groups) {
          const head = el('div', 're-matches-head', null,
            el('span', 're-matches-name', g.name),
            el('span', 're-matches-count mono', `×${g.count}`)
          );
          if (onLocateInstance && Array.isArray(g.pids) && g.pids.length > 0 && Array.isArray(g.createTimes) && g.createTimes[0]) {
            const loc = el('button', 'tool-btn re-matches-loc', '定位');
            loc.onclick = () => onLocateInstance({
              name: g.name, pids: g.pids, createTimes: g.createTimes
            }, loc);
            head.append(loc);
          }
          const pathNode = el('div', 're-matches-path mono');
          const displayPath = g.normalizedPath || g.path || '';
          if (displayPath && g.matchSpan && OBS?.renderHighlightedText) {
            OBS.renderHighlightedText(pathNode, displayPath, g.matchSpan);
            pathNode.title = g.path || displayPath;
          } else {
            pathNode.textContent = g.path || '无完整路径';
          }
          const item = el('div', 're-matches-item', null, head, pathNode);
          if (g.reason) item.append(el('div', 're-matches-reason', g.reason));
          list.append(item);
        }
        sec.append(list);
        return sec;
      };
      const sections = [];
      if (st.actionableGroups.length) sections.push(makeSection('将会生效', st.actionableCount, st.actionableGroups, false));
      if (st.protectedGroups.length) sections.push(makeSection('受保护将跳过', st.protectedCount, st.protectedGroups, true));
      matchesPanel.replaceChildren(...sections);
    }

    function parseSampleLines() {
      return sandboxInput.value
        .split(/\r?\n/)
        .map(s => s.trim())
        .filter(Boolean)
        .slice(0, 20)
        .map(s => s.slice(0, 512));
    }

    function renderSandboxResults(results, elapsedMs = null) {
      sandboxResults.replaceChildren();
      if (!results || !results.length) {
        sandboxStatus.textContent = '';
        return;
      }
      const hits = results.filter(r => r.matched).length;
      sandboxStatus.textContent = `命中 ${hits}/${results.length}` + (elapsedMs != null ? ` · ${elapsedMs}ms` : '');
      for (const r of results) {
        const row = el('div', 're-sandbox-row');
        row.dataset.matched = String(Boolean(r.matched));
        const tag = el('span', 're-sandbox-tag', r.timedOut ? '超时' : (r.matched ? '命中' : '未命中'));
        tag.dataset.tone = r.timedOut ? 'danger' : (r.matched ? 'ok' : 'muted');
        const pathEl = el('span', 're-sandbox-path mono');
        const disp = r.normalized || normalizePathForMatch(r.input) || r.input;
        if (r.matched && r.matchSpan && OBS?.renderHighlightedText) {
          OBS.renderHighlightedText(pathEl, disp, r.matchSpan);
        } else {
          pathEl.textContent = disp;
        }
        row.append(tag, pathEl);
        if (r.protectedReason) {
          row.append(el('span', 're-matches-reason', r.protectedReason));
        }
        sandboxResults.append(row);
      }
      if (!sandboxPanel.hidden) {
        sandboxFold?.fold?.show?.(true, null, false);
        sandboxPanel.style.blockSize = '';
        sandboxPanel.style.overflow = '';
      }
    }

    function runLocalSandbox() {
      const lines = parseSampleLines();
      if (!lines.length) { renderSandboxResults([]); return; }
      const results = lines.map(line => {
        const fname = normName(line);
        const m = matchProcessWithSpan({ pattern, matchMode, extraMatches }, { name: fname, exePath: line });
        const prot = isProtectedName(fname) ? `${fname} 受保护` : (forGpu && isProtectedName(fname, true) ? '仅跳过 GPU 优先级' : null);
        return { input: line, normalized: m.normalizedPath || normalizePathForMatch(line), matched: m.matched, matchSpan: m.matchSpan, timedOut: false, protectedReason: m.matched ? prot : null };
      });
      renderSandboxResults(results);
    }

    function applyBackendTestResult(data) {
      updateHelperWarnings(data.warnings);
      if (!data.valid) {
        const msg = data.error || '匹配模式无效';
        onPatternError(msg);
        preview.dataset.tone = 'danger';
        preview.textContent = msg;
        hideMatches();
        renderSandboxResults([]);
        return;
      }
      onPatternError('');
      if (data.timedOut) {
        preview.dataset.tone = 'warning';
        preview.textContent = '本次试匹配已触发超时预算，建议简化正则表达式以防运行态熔断。';
      } else if (data.liveUnavailableReason) {
        const reasonMap = { REPLAY: '回放模式不提供实时进程命中（离线演练仍可用）', PAUSED: '采样已暂停（离线演练仍可用）', NO_SAMPLE: '暂未取得完整进程采样（离线演练仍可用）' };
        preview.dataset.tone = 'muted';
        preview.textContent = reasonMap[data.liveUnavailableReason] || '实时进程暂不可用';
        hideMatches();
      } else {
        const groups = Array.isArray(data.liveMatches) ? data.liveMatches : [];
        const actionableGroups = [], protectedGroups = [];
        let actionableCount = 0, protectedCount = 0, gpuOnlyCount = 0;
        const protectedNames = [];
        for (const g of groups) {
          const item = {
            name: g.name, path: g.path, normalizedPath: g.normalizedPath,
            matchSpan: g.matchSpan, count: g.count || 1,
            pids: g.pids || [], createTimes: g.createTimes || [],
            gpuOnly: g.status === 'gpuOnly', reason: g.reason || ''
          };
          if (g.status === 'protected') {
            protectedCount += item.count;
            protectedGroups.push(item);
            if (!protectedNames.includes(g.name)) protectedNames.push(g.name);
          } else {
            actionableCount += item.count;
            if (g.status === 'gpuOnly') gpuOnlyCount += item.count;
            actionableGroups.push(item);
          }
        }
        const matchedCount = Number(data.liveTotalMatched ?? (actionableCount + protectedCount));
        if (gpuOnlyCount) {
          preview.dataset.tone = 'warning';
          preview.textContent = `当前命中 ${matchedCount} 个` +
            (protectedCount ? ` · 受保护跳过 ${protectedCount} 个` : '') +
            ` · ${gpuOnlyCount} 个 audiodg.exe 仅跳过 GPU 设置。`;
        } else if (protectedCount > 0) {
          preview.dataset.tone = 'warning';
          preview.textContent = `当前命中 ${matchedCount} 个（可执行 ${actionableCount}，受保护跳过 ${protectedCount}：${protectedNames.slice(0, 2).join(', ')}）`;
        } else {
          preview.dataset.tone = matchedCount > 0 ? 'ok' : 'muted';
          preview.textContent = matchedCount > 0 ? `本次采样命中 ${matchedCount} 个可执行实例` : '当前无运行中实例命中（进程启动后自动生效）';
        }
        if (matchMode === 'name') preview.textContent += ' · 包含所有目录下的同名程序';
        renderMatchesList({ matchedCount, actionableCount, protectedCount, gpuOnlyCount, actionableGroups, protectedGroups });
      }
      if (Array.isArray(data.sampleResults) && data.sampleResults.length) {
        renderSandboxResults(data.sampleResults, data.elapsedMs);
      } else if (!parseSampleLines().length) {
        renderSandboxResults([]);
      }
    }

    function scheduleBackendTest(immediate = false) {
      if (testTimer) { clearTimeout(testTimer); testTimer = null; }
      const samples = parseSampleLines();
      const extraHasRegex = extraMatches.some(m => m.matchMode === 'regex');
      const needsBackend = Boolean(testPatternFn) && Boolean(pattern.trim()) &&
        (matchMode === 'regex' || matchMode === 'path_glob' || extraHasRegex || samples.length > 0);
      if (!needsBackend) {
        if (samples.length && matchMode !== 'regex' && !extraHasRegex) runLocalSandbox();
        return;
      }
      const run = async () => {
        const seq = ++testSeq;
        const req = {
          matchMode, pattern: pattern.trim(), forGpu,
          includeLive: true, samplePaths: samples
        };
        if (extraMatches.length) req.extraMatches = extraMatches;
        try {
          const res = await testPatternFn(req);
          if (destroyed || seq !== testSeq) return;
          if (res?.ok && res.data) {
            applyBackendTestResult(res.data);
          } else if (samples.length && matchMode !== 'regex' && !extraHasRegex) {
            runLocalSandbox();
          }
        } catch {
          if (!destroyed && seq === testSeq && samples.length && matchMode !== 'regex' && !extraHasRegex) runLocalSandbox();
        }
      };
      if (immediate) run();
      else testTimer = setTimeout(run, 180);
    }

    sandboxRunBtn.addEventListener('click', () => {
      if (testPatternFn) scheduleBackendTest(true);
      else if (matchMode !== 'regex') runLocalSandbox();
      else sandboxStatus.textContent = '正则试匹配需连接实时后端引擎';
    });
    sandboxInput.addEventListener('input', () => {
      if (testPatternFn) scheduleBackendTest(false);
      else if (matchMode !== 'regex') runLocalSandbox();
    });

    function renderPreview() {
      // Exact targets can be validated without a sample, even while the
      // candidate list is loading or the host cannot supply one.
      const reason = ruleProtectionReason({ pattern, matchMode, extraMatches }, forGpu);
      opts.onProtectionChange?.(reason);
      if (reason) {
        onPatternError('');
        preview.dataset.tone = 'danger';
        preview.textContent = reason;
        hideMatches();
        return;
      }
      if (source && matchMode === 'path' && !pattern) {
        onPatternError('');
        preview.dataset.tone = loading ? 'muted' : 'warning';
        preview.textContent = loading ? '正在查找 ' + source.name + ' 的路径…'
          : '未取得 ' + source.name + ' 的完整路径。请浏览 .exe，或选择「同名程序」匹配所有目录。';
        hideMatches();
        return;
      }
      if (!pattern) {
        onPatternError('');
        if (loading || unavailable) {
          preview.dataset.tone = loading ? 'muted' : 'warning';
          preview.textContent = loading ? '正在读取运行中的进程…' : '暂未取得完整采样，无法预览命中数。仍可输入目标或浏览文件。';
        } else {
          preview.dataset.tone = 'muted';
          preview.textContent = '请选择运行中进程、浏览 .exe 或输入匹配模式';
        }
        hideMatches();
        return;
      }
      if (matchMode === 'path' && !isLocalExePath(pattern)) {
        onPatternError('');
        preview.dataset.tone = 'warning'; preview.textContent = '请指定完整的本地 .exe 路径，或切换到「同名程序」。';
        hideMatches();
        return;
      }
      if (matchMode === 'dir' && !isLocalDirPath(pattern)) {
        onPatternError('');
        preview.dataset.tone = 'warning'; preview.textContent = '请指定完整的本地目录路径（如 D:\\Games），或浏览文件夹。';
        hideMatches();
        return;
      }
      if ((matchMode === 'path_glob' || matchMode === 'regex') && OBS?.staticValidatePattern) {
        const sv = OBS.staticValidatePattern(matchMode, pattern);
        updateHelperWarnings(sv.warnings);
        if (!sv.valid) {
          onPatternError(sv.error || '匹配模式无效');
          preview.dataset.tone = 'danger';
          preview.textContent = sv.error || '匹配模式无效';
          hideMatches();
          return;
        }
      }
      onPatternError('');

      if (matchMode === 'regex') {
        if (testPatternFn) {
          preview.dataset.tone = 'muted';
          preview.textContent = '正在校验路径正则并匹配运行中进程…';
          scheduleBackendTest(false);
        } else {
          preview.dataset.tone = 'muted';
          preview.textContent = '正则语法有效（运行中进程匹配由后台治理引擎求值）';
          hideMatches();
        }
        return;
      }

      if (loading || unavailable) {
        preview.dataset.tone = loading ? 'muted' : 'warning';
        preview.textContent = loading ? '正在读取运行中的进程…' : '暂未取得完整采样，无法预览命中数。仍可输入目标或浏览文件。';
        hideMatches();
        scheduleBackendTest(false);
        return;
      }
      const st = previewMatches({ pattern, matchMode, extraMatches }, processes, { forGpu });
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
      renderMatchesList(st);
      scheduleBackendTest(false);
      return st;
    }
    renderPreview();
    return {
      setForGpu(value) {
        if (forGpu === Boolean(value)) return;
        forGpu = Boolean(value);
        renderPreview();
      },
      setExtraMatches(list) {
        extraMatches = Array.isArray(list) ? list.filter(m => m && String(m.pattern || '').trim()) : [];
        renderPreview();
      },
      updateProcesses(list, hist) {
        loading = false;
        unavailable = !Array.isArray(list);
        processes = list || [];
        if (source?.createTime && !sourcePath) {
          const row = processes.find(p => p.pid === source.pid && String(p.createTime) === String(source.createTime));
          if (isLocalExePath(row?.exePath)) sourcePath = row.exePath;
          if (sourcePath && !pattern && (matchMode === 'path' || matchMode === 'dir')) {
            input.value = pattern = matchMode === 'dir' ? parentDir(sourcePath) : sourcePath;
            combo?.syncClear();
            onChange({ pattern, matchMode });
          }
        }
        if (hist) history = hist;
        combo?.update(buildTargetOptions(processes, history));
        renderPreview();
      },
      // Live observation refresh while editor is open: never overwrite input, focus, selection, IME, or sandbox text.
      refreshLiveMatches(list) {
        if (Array.isArray(list)) {
          loading = false;
          unavailable = false;
          processes = list;
        }
        renderPreview();
      },
      getValue: () => ({ pattern, matchMode }),
      focus({ open = false } = {}) {
        if (!open && combo) {
          const prev = combo.suppressFocusOpen;
          combo.suppressFocusOpen = true;
          try { input.focus(); } finally { combo.suppressFocusOpen = prev; }
        } else {
          input.focus();
          if (open && combo && !combo.opened) combo.open();
        }
      },
      hasEdits() {
        // A resolved source path is the original target, not a manual edit.
        // Offline sandbox input is explicitly excluded from form dirty state.
        const baseline = originalMode === 'path' && !originalPattern ? sourcePath.trim() : originalPattern;
        return matchMode !== originalMode || input.value.trim() !== baseline;
      },
      setValue(p, m) { source = null; pattern = String(p || ''); input.value = pattern; if (m) { matchMode = m; modeSeg.inst?.setValue(m); syncModeUi(); } combo?.syncClear(); renderPreview(); },
      destroy() {
        destroyed = true;
        if (testTimer) clearTimeout(testTimer);
        matchesFold?.destroy();
        sandboxFold?.destroy();
        combo?.destroy();
        modeSeg.inst?.destroy();
      }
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
    let cpuSetPreset = (initial.mode === 'cpusets' && (rule?.cpuSetMode === 'p_cores' || rule?.cpuSetMode === 'e_cores'))
      ? rule.cpuSetMode
      : 'custom';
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
      onChange: (_state, meta) => {
        if (mode === 'cpusets') {
          if (meta?.source === 'preset' && meta.presetId === 'p') cpuSetPreset = 'p_cores';
          else if (meta?.source === 'preset' && meta.presetId === 'e') cpuSetPreset = 'e_cores';
          else cpuSetPreset = 'custom';
        } else {
          cpuSetPreset = 'custom';
        }
        syncUi();
        emit();
      }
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
      cpuSetPreset = 'custom';
      syncUi();
      emit();
    });
    const body = el('div', 're-affinity-body', null, warnBox, gridHost, hexDetails);
    container.replaceChildren(el('div', 're-affinity', null, el('div', 're-section-label', 'CPU 亲和力'), note, modeSeg.host, body));

    function computeState(gs = gridCtrl.getState()) {
      if (mode === 'none' || mode === 'keep') return { mode, cpuSetMode: 'none', cpuSetIds: [], affinityMask: null, affinityGroup: 0, valid: true, error: null };
      if (!gs.count) return { mode, cpuSetMode: mode === 'cpusets' ? cpuSetPreset : 'none', cpuSetIds: [], affinityMask: null, affinityGroup: maskGroup, valid: false, error: '请至少选择一个逻辑处理器' };
      if (mode === 'cpusets') {
        const dynamic = cpuSetPreset === 'p_cores' || cpuSetPreset === 'e_cores';
        return { mode, cpuSetMode: cpuSetPreset, cpuSetIds: dynamic ? [] : gs.cpuSetIds, affinityMask: null, affinityGroup: 0, valid: true, error: null };
      }
      if (gs.groups.length > 1) {
        const error = '硬亲和性仅支持单处理器组（≤64 线程）' + (canUseSets ? '，跨组请切换 CPU Sets' : '，请重新选核');
        return { mode, cpuSetMode: 'none', cpuSetIds: [], affinityMask: null, affinityGroup: gs.group, valid: false, error };
      }
      return { mode, cpuSetMode: 'none', cpuSetIds: [], affinityMask: gs.hexMask, affinityGroup: gs.group, valid: true, error: null };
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
      const presetKey = mode === 'cpusets' ? cpuSetPreset : '';
      return JSON.stringify(st.valid
        ? [mode, presetKey, st.cpuSetIds, st.affinityGroup, st.affinityMask]
        : [mode, presetKey, gs.selectedCores.map(c => c.key), mode === 'hard' ? hexInput.value : '']);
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
    MATCH_MODE_OPTIONS, PLACEHOLDERS,
    isProtectedName, isProcessProtected, instanceProtection, verifiedInstance, gpuProtectionScope,
    isLocalExePath, isLocalDirPath, ensureDirBoundary, isPathUnderDir, isCatchAllWildcard, isCatchAllRule,
    normalizePathForMatch, matchPathGlob, matchProcessWithSpan,
    inferModeFromInput, convertPatternBetweenModes, validateSingleCondition,
    wildcardToRegex, matchProcess, findShadowingRules, previewMatches, ruleProtectionReason,
    formatHexMask, parseMaskBigInt, normalizeCluster, normalizeCores,
    mountTargetPicker, mountConditionRow, mountAffinityMatrix, mountRulePriorityControls
  });
})(window);
