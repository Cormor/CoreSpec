/* CoreSpec v2.6 — Real-time Governance Observation Store, Path Glob Matcher & Out-of-Editor Instance View
 * Exports: window.CoreSpecGovObservation (classic script, zero innerHTML for user/process data)
 */
(function (root) {
  'use strict';

  const STATUS_META = Object.freeze({
    standby:        { label: '待机未执行', symbol: '○', tone: 'muted' },
    applied:        { label: '已生效',     symbol: '●', tone: 'ok' },
    partial_denied: { label: '部分生效',   symbol: '◐', tone: 'warning' },
    skipped_scope:  { label: '范围跳过',   symbol: '⊘', tone: 'warning' },
    shadowed:       { label: '被遮蔽',     symbol: '▾', tone: 'shadowed' },
    temp_or_retry:  { label: '临时调控',   symbol: '↻', tone: 'info' }
  });

  const UNAVAILABLE_LABELS = Object.freeze({
    REPLAY: '回放模式不提供实时命中',
    PAUSED: '实时采样已暂停',
    NO_SAMPLE: '正在等待完整进程采样'
  });

  const BROAD_RULE_MODES = new Set(['dir', 'path_glob', 'regex', 'wildcard', 'name']);
  const MAX_EXTRA_MATCHES = 31;
  const FORCEABLE_SCOPES = new Set(['SCOPE_OTHER_USER', 'SCOPE_OTHER_SESSION', 'SCOPE_ELEVATED', 'SCOPE_DENIED']);

  function getAllRuleMatches(rule) {
    if (!rule) return [];
    const out = [];
    const pPat = String(rule.pattern || '').trim();
    if (pPat) out.push({ matchMode: rule.matchMode || 'name', pattern: pPat });
    if (Array.isArray(rule.extraMatches)) {
      for (const m of rule.extraMatches) {
        if (!m) continue;
        const pat = String(m.pattern || '').trim();
        if (pat) out.push({ matchMode: m.matchMode || 'name', pattern: pat });
      }
    }
    return out;
  }

  function el(tag, cls, text, ...children) {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text != null) n.textContent = String(text);
    if (tag === 'button') n.type = 'button';
    if (children.length) n.append(...children);
    return n;
  }

  // Canonical single target path: trim, strip \\?\ or \??\ (handling UNC\), unify \ -> /, collapse //.
  function normalizePathForMatch(rawPath) {
    if (rawPath == null) return '';
    let s = String(rawPath).trim();
    if (!s) return '';
    if (s.startsWith('\\\\?\\') || s.startsWith('\\??\\')) {
      s = s.slice(4);
      if (/^unc\\/i.test(s)) s = s.slice(3); // keep leading separator -> /server/share/...
    }
    s = s.replace(/\\/g, '/').replace(/\/+/g, '/');
    return s;
  }

  function normalizePatternForPathGlob(rawPattern) {
    if (rawPattern == null) return '';
    return String(rawPattern).trim().replace(/\\/g, '/').replace(/\/+/g, '/');
  }

  function parentDirFromPath(rawPath) {
    const s = String(rawPath || '').trim();
    const cut = Math.max(s.lastIndexOf('\\'), s.lastIndexOf('/'));
    if (cut < 0) return '';
    return cut === 2 && /^[a-z]:/i.test(s) ? s.slice(0, 3) : s.slice(0, cut);
  }

  function isLocalExePath(path) {
    return typeof path === 'string' && /^[a-z]:[\\/][^:*?"\x00-\x1f]+\.exe$/i.test(path.trim());
  }

  // Linear O(N + M) two-pointer wildcard matcher (case-insensitive, '*' matches any char incl. '/').
  function wildcardMatchLinear(patLower, textLower) {
    let i = 0, j = 0, star = -1, retry = 0;
    while (j < textLower.length) {
      if (i < patLower.length && patLower[i] === '*') {
        star = i++;
        retry = j;
      } else if (i < patLower.length && (patLower[i] === '?' || patLower[i] === textLower[j])) {
        i++;
        j++;
      } else if (star >= 0) {
        i = star + 1;
        j = ++retry;
      } else {
        return false;
      }
    }
    while (i < patLower.length && patLower[i] === '*') i++;
    return i === patLower.length;
  }

  function findSegmentAt(textLower, segLower, fromIdx) {
    const limit = textLower.length - segLower.length;
    for (let pos = fromIdx; pos <= limit; pos++) {
      let ok = true;
      for (let k = 0; k < segLower.length; k++) {
        const ch = segLower[k];
        if (ch !== '?' && ch !== textLower[pos + k]) { ok = false; break; }
      }
      if (ok) return pos;
    }
    return -1;
  }

  function computeWildcardSpan(effectivePatLower, normPathLower) {
    const segs = effectivePatLower.split('*').filter(Boolean);
    if (!segs.length) return [0, normPathLower.length];
    const anchoredStart = !effectivePatLower.startsWith('*');
    const anchoredEnd = !effectivePatLower.endsWith('*');
    let firstStart = -1;
    let cursor = 0;
    for (let s = 0; s < segs.length; s++) {
      const seg = segs[s];
      let pos;
      if (s === 0 && anchoredStart) {
        pos = 0;
      } else if (s === segs.length - 1 && anchoredEnd) {
        pos = normPathLower.length - seg.length;
      } else {
        pos = findSegmentAt(normPathLower, seg, cursor);
      }
      if (pos < 0) return [0, normPathLower.length];
      if (firstStart < 0) firstStart = pos;
      cursor = pos + seg.length;
    }
    if (firstStart < 0 || cursor <= firstStart) return [0, normPathLower.length];
    return [firstStart, cursor - firstStart];
  }

  // Frozen spec-v1.1 path_glob semantics (100% aligned with C# GovernanceRuleMatcher):
  // 1) Empty path never matches.
  // 2) No '*'/'?' -> case-insensitive substring indexOf on normalized forward-slash path.
  // 3) With '*'/'?' -> drive-anchored (^[a-z]:/) or leading '*' keeps pattern as-is;
  //    otherwise prepend '*' ONLY (never append trailing '*').
  function matchPathGlob(pattern, rawPath) {
    const normPath = normalizePathForMatch(rawPath);
    if (!normPath) return { matched: false, matchSpan: null, normalizedPath: '' };
    const normPat = normalizePatternForPathGlob(pattern);
    if (!normPat) return { matched: false, matchSpan: null, normalizedPath: normPath };

    const pathLower = normPath.toLowerCase();
    const patLower = normPat.toLowerCase();

    if (!patLower.includes('*') && !patLower.includes('?')) {
      const idx = pathLower.indexOf(patLower);
      return idx >= 0
        ? { matched: true, matchSpan: [idx, normPat.length], normalizedPath: normPath }
        : { matched: false, matchSpan: null, normalizedPath: normPath };
    }

    const driveAnchored = patLower.length >= 3 && /^[a-z]:\//.test(patLower);
    const effectivePat = (driveAnchored || patLower.startsWith('*')) ? patLower : ('*' + patLower);
    if (!wildcardMatchLinear(effectivePat, pathLower)) {
      return { matched: false, matchSpan: null, normalizedPath: normPath };
    }
    return {
      matched: true,
      matchSpan: computeWildcardSpan(effectivePat, pathLower),
      normalizedPath: normPath
    };
  }

  function isCatchAllCondition(mode, rawPat) {
    const pat = String(rawPat || '').trim();
    if (!pat) return false;
    if (mode === 'wildcard') return /^[*]+(?:\.[*]+)?$/.test(pat);
    if (mode === 'path_glob') {
      const norm = normalizePatternForPathGlob(pat);
      if (!norm) return false;
      if (/^[*]+$/.test(norm)) return true;
      if (norm === '*.*' || norm === '*/*' || norm === '**/*') return true;
      const segs = norm.split('/').filter(Boolean);
      return segs.length > 0 && segs.every(seg => seg === '*' || seg === '**' || seg === '*.*' || /^[*]+$/.test(seg));
    }
    if (mode === 'regex') {
      let core = pat;
      while (/^\(\?[imnsx-]+\)/.test(core)) {
        core = core.replace(/^\(\?[imnsx-]+\)/, '').trim();
      }
      return /^(?:\^)?\.(?:\*|\+)(?:\$)?$/.test(core);
    }
    return false;
  }

  function isCatchAllRule(rule) {
    if (!rule) return false;
    const all = getAllRuleMatches(rule);
    return all.some(m => isCatchAllCondition(m.matchMode, m.pattern));
  }

  // Client-side preflight validation (mirrors backend L1 checks; backend remains authoritative for regex).
  const REGEX_META_ESCAPES = new Set(['.', '*', '+', '?', '^', '$', '(', ')', '[', ']', '{', '}', '|', '/', '-']);
  const REGEX_CLASS_ESCAPES = new Set(['d', 'D', 'w', 'W', 's', 'S', 'b', 'B', 'n', 'r', 't', 'f', 'v', '0', 'x', 'u', 'p', 'P', 'k']);

  function isRegexEscapeAt(pat, i) {
    if (pat[i] !== '\\' || i + 1 >= pat.length) return false;
    // Drive root like C:\ is always a Windows path separator
    if (i >= 2 && pat[i - 1] === ':' && /[a-z]/i.test(pat[i - 2])) return false;
    const next = pat[i + 1];
    if (next === '.' && (pat[i + 2] === '*' || pat[i + 2] === '+') && i > 0 && /[a-zA-Z0-9_\])]/.test(pat[i - 1])) {
      // e.g. Games\.* or Games\.+ -> folder separator '\' followed by wildcard '.*' / '.+'
      return false;
    }
    if (REGEX_META_ESCAPES.has(next)) return true;
    if (REGEX_CLASS_ESCAPES.has(next)) {
      const after = pat[i + 2] || '';
      // e.g. \d+, \w*, \s? -> regex escape; \Steam, \Windows, \Desktop -> Windows folder!
      return !/[a-zA-Z]/.test(after);
    }
    return false;
  }

  function hasUnescapedWindowsBackslash(pat) {
    if (!pat || !pat.includes('\\')) return false;
    if (/[a-z]:\\/i.test(pat)) return true;
    for (let i = 0; i < pat.length; i++) {
      if (pat[i] !== '\\') continue;
      if (pat[i + 1] === '\\') return true; // escaped \\ in path regex like C:\\Games
      if (isRegexEscapeAt(pat, i)) { i++; continue; }
      return true;
    }
    return false;
  }

  function hasSuspiciousBacktracking(pat) {
    // Detect obvious nested quantifiers e.g. (.+)+, (\w*)*, ([a-z]+){2,}, (a|aa)+
    if (/\([^()]*[+*][^()]*\)\s*(?:[+*]|\{\s*\d+\s*,)/.test(pat)) return true;
    // Detect excessive explicit repetition {201,} or {,201} or {1,500}
    const reps = pat.matchAll(/\{\s*(\d*)\s*(?:,\s*(\d*)\s*)?\}/g);
    for (const m of reps) {
      const a = m[1] ? Number(m[1]) : 0;
      const b = m[2] ? Number(m[2]) : 0;
      if (a > 200 || b > 200) return true;
    }
    return false;
  }

  function staticValidatePattern(matchMode, pattern) {
    const raw = String(pattern || '').trim();
    const warnings = [];
    if (!raw) return { valid: false, error: '请指定匹配目标', warnings };
    if (/[\x00-\x1f\x7f]/.test(raw)) return { valid: false, error: '匹配模式不能包含控制字符', warnings };

    if (matchMode === 'path_glob') {
      if (raw.length > 260) return { valid: false, error: '部分路径长度不能超过 260 个字符', warnings };
      if (raw.includes('"')) return { valid: false, error: '部分路径/通配模式无效（须非空、不超过 260 字符且不含控制字符或引号）。', warnings };
      return { valid: true, error: null, warnings };
    }
    if (matchMode === 'regex') {
      if (raw.length > 256) return { valid: false, error: '正则表达式长度不能超过 256 个字符', warnings };
      if (hasSuspiciousBacktracking(raw)) {
        return { valid: false, error: '检测到高回溯风险的嵌套量词或过大重复次数（上限 200），请简化表达式', warnings };
      }
      if (hasUnescapedWindowsBackslash(raw)) {
        warnings.push('检测到 Windows 反斜杠 `\\`：正则匹配针对正斜杠 `/` 规范路径，建议转为 `/`');
      }
      // Never block valid .NET regex syntax (e.g. (?n), (?>...) atomic groups) via V8 RegExp;
      // backend governance.testPattern / GovernanceRuleMatcher is the single authoritative syntax arbiter.
      return { valid: true, error: null, warnings };
    }
    return { valid: true, error: null, warnings };
  }

  function convertBackslashesToSlashes(pattern) {
    const src = String(pattern || '');
    let out = '';
    for (let i = 0; i < src.length; i++) {
      if (src[i] !== '\\') { out += src[i]; continue; }
      if (src[i + 1] === '\\') { out += '/'; i++; continue; }
      if (isRegexEscapeAt(src, i)) { out += '\\' + src[i + 1]; i++; continue; }
      out += '/';
    }
    return out.replace(/\/+/g, '/');
  }

  function escapeToPathRegex(raw) {
    const norm = normalizePathForMatch(raw);
    if (!norm) return '';
    return norm.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  }

  // Safe text highlighting with <mark> (strictly DOM text nodes, never innerHTML).
  function renderHighlightedText(container, text, matchSpan) {
    const str = String(text || '');
    container.replaceChildren();
    if (!str) return;
    if (!Array.isArray(matchSpan) || matchSpan.length !== 2) {
      container.textContent = str;
      return;
    }
    const rawStart = Number(matchSpan[0]);
    const rawLen = Number(matchSpan[1]);
    if (!Number.isFinite(rawStart) || !Number.isFinite(rawLen) || rawLen <= 0) {
      container.textContent = str;
      return;
    }
    const start = Math.max(0, Math.min(str.length, Math.trunc(rawStart)));
    const end = Math.max(start, Math.min(str.length, start + Math.trunc(rawLen)));
    if (end <= start) {
      container.textContent = str;
      return;
    }
    const frag = document.createDocumentFragment();
    if (start > 0) frag.append(document.createTextNode(str.slice(0, start)));
    const mark = document.createElement('mark');
    mark.className = 'gov-match-mark';
    mark.textContent = str.slice(start, end);
    frag.append(mark);
    if (end < str.length) frag.append(document.createTextNode(str.slice(end)));
    container.append(frag);
  }

  // Dual-monotonic versioned store guarding against stale/out-of-order IPC frames.
  function createStore() {
    let snapshot = null;
    let byRuleLower = new Map();
    return {
      accept(incoming) {
        if (!incoming || typeof incoming !== 'object') return false;
        const nextRev = Number(incoming.configRevision ?? 0);
        const nextSeq = Number(incoming.sampleSeq ?? 0);
        if (snapshot) {
          const curRev = Number(snapshot.configRevision ?? 0);
          const curSeq = Number(snapshot.sampleSeq ?? 0);
          if (nextRev < curRev) return false;
          if (nextRev === curRev && nextSeq < curSeq) return false;
        }
        snapshot = incoming;
        byRuleLower = new Map();
        if (incoming.byRule && typeof incoming.byRule === 'object') {
          for (const [k, v] of Object.entries(incoming.byRule)) {
            byRuleLower.set(k.toLowerCase(), v);
          }
        }
        return true;
      },
      reset() { snapshot = null; byRuleLower = new Map(); },
      getSnapshot() { return snapshot; },
      hasSnapshot() { return Boolean(snapshot); },
      getRuleObservation(ruleId) {
        if (!snapshot?.byRule || ruleId == null) return null;
        const key = String(ruleId);
        return snapshot.byRule[key] || byRuleLower.get(key.toLowerCase()) || null;
      },
      getProcessObservation(pid, createTime) {
        if (!snapshot?.byProcess || pid == null || createTime == null) return null;
        const key = `${Number(pid)}:${String(createTime)}`;
        return snapshot.byProcess[key] || null;
      }
    };
  }

  function createStatusBadge(status, customLabel) {
    const meta = STATUS_META[status] || STATUS_META.standby;
    const badge = el('span', 'gov-inst-status', `${meta.symbol} ${customLabel || meta.label}`);
    badge.dataset.status = status || 'standby';
    badge.dataset.tone = meta.tone;
    return badge;
  }

  function formatRuleCapsule({ obs, fallbackCount, masterEnabled, enabled, live, reason }) {
    if (obs && obs.quarantined) {
      return { text: '已隔离', tone: 'danger', count: 0, unavailable: false, title: obs.invalidReason || '规则配置校验失败，已隔离停用' };
    }
    if (obs && obs.regexTimeoutTripped) {
      return { text: '正则超时已熔断', tone: 'danger', count: 0, unavailable: false, title: '该正则规则连续超时已熔断，修改保存后恢复' };
    }
    if (live === false && reason) {
      const msg = UNAVAILABLE_LABELS[reason] || '实时命中暂不可用';
      const short = reason === 'REPLAY' ? '回放只读' : reason === 'PAUSED' ? '采样已暂停' : '等待采样';
      return { text: short, tone: 'muted', count: 0, unavailable: true, title: msg };
    }
    if (obs) {
      const total = Number(obs.totalMatchedCount || 0);
      if (total <= 0) {
        return { text: '0 命中', tone: 'muted', count: 0, unavailable: false, title: '当前无运行中实例命中（进程启动后自动生效）' };
      }
      if (!masterEnabled || !obs.enabled) {
        return { text: `待机命中 ${total}`, tone: 'muted', count: total, unavailable: false, title: '总开关关闭或规则停用时的只读预演命中' };
      }
      const eff = Number(obs.effectiveCount || 0);
      const skip = Number(obs.skippedCount || 0);
      const shad = Number(obs.shadowedCount || 0);
      if (eff > 0) {
        const parts = [`生效 ${eff}`];
        if (skip > 0) parts.push(`跳过 ${skip}`);
        if (shad > 0) parts.push(`遮蔽 ${shad}`);
        return { text: parts.join(' · '), tone: skip > 0 ? 'warning' : 'ok', count: total, unavailable: false, title: `共命中 ${total} 个实例` };
      }
      if (shad > 0) {
        const firstRank = obs.liveShadowedBy?.[0]?.rank;
        const suffix = firstRank ? `被 #${firstRank} 遮蔽` : `遮蔽 ${shad}`;
        return { text: `命中 ${total} · ${suffix}`, tone: 'shadowed', count: total, unavailable: false, title: `命中 ${total} 个实例，被上方规则遮蔽（命中即停）` };
      }
      if (skip > 0) {
        return { text: `命中 ${total} · 跳过 ${skip}`, tone: 'warning', count: total, unavailable: false, title: `命中 ${total} 个实例，但均受保护或超出权限范围` };
      }
      return { text: `命中 ${total}`, tone: 'ok', count: total, unavailable: false, title: `当前命中 ${total} 个实例` };
    }
    // Fallback when no backend GovernanceObservationSnapshot has arrived yet (legacy fixtures / tests)
    if (fallbackCount == null) {
      return { text: '等待采样', tone: 'muted', count: 0, unavailable: true, title: '等待实时进程列表' };
    }
    if (fallbackCount <= 0) {
      return { text: '0 命中', tone: 'muted', count: 0, unavailable: false, title: '当前无运行中实例命中' };
    }
    return {
      text: enabled === false || masterEnabled === false ? `待机命中 ${fallbackCount}` : `当前命中 ${fallbackCount} 实例`,
      tone: enabled === false || masterEnabled === false ? 'muted' : 'ok',
      count: fallbackCount,
      unavailable: false,
      title: `点击展开查看 ${fallbackCount} 个命中实例`
    };
  }

  function renderExpandedInstances(host, opts) {
    const {
      rule, kind = 'Rule', obs, fallbackInstances = [], live = true, reason = '',
      isReplay = false, showAll = false, onToggleShowAll, onLocate, onDerive, onViewWinner, onForceEnable, portal
    } = opts || {};

    host.replaceChildren();
    const ruleIdKey = String(rule?.id || '');
    const wrap = el('div', 'gov-inst-panel');
    wrap.dataset.govPanelKey = `${kind}:${ruleIdKey}`;

    if (obs?.quarantined) {
      const b = el('div', 'gov-inst-banner', `规则已隔离停用：${obs.invalidReason || '配置无效，请点击编辑修正后保存以恢复。'}`);
      b.dataset.tone = 'danger';
      wrap.append(b);
    }
    if (obs?.regexTimeoutTripped) {
      const b = el('div', 'gov-inst-banner', '正则超时已熔断：当前配置版本已暂停执行此规则，修改正则表达式并保存后自动恢复。');
      b.dataset.tone = 'danger';
      wrap.append(b);
    }
    if (obs?.hollowShadowWarning) {
      const b = el('div', 'gov-inst-banner', obs.hollowShadowWarning);
      b.dataset.tone = 'warning';
      wrap.append(b);
    }
    if (obs?.liveShadowedBy?.length) {
      const summary = obs.liveShadowedBy.map(s =>
        `#${s.rank}「${s.pattern}」${s.hollow ? '空壳占位' : '遮蔽'} (${s.count})`
      ).join('、');
      const b = el('div', 'gov-inst-banner', `实时交集裁决：受上方 ${summary} 影响`);
      b.dataset.tone = 'warning';
      wrap.append(b);
    }

    if (live === false && reason) {
      wrap.append(el('div', 'gov-inst-empty', UNAVAILABLE_LABELS[reason] || '暂无法获取实时进程命中。'));
      host.append(wrap);
      return;
    }

    const instances = obs ? (obs.instances || []) : fallbackInstances;
    const totalCount = obs ? Number(obs.totalMatchedCount || instances.length) : instances.length;
    const truncated = obs ? Number(obs.truncatedCount || 0) : 0;

    if (!instances.length) {
      wrap.append(el('div', 'gov-inst-empty', '当前无运行中实例命中（进程启动后自动生效）。'));
      host.append(wrap);
      return;
    }

    const INITIAL_LIMIT = 20;
    const visible = showAll ? instances : instances.slice(0, INITIAL_LIMIT);
    const list = el('div', 'gov-inst-list');

    const canDeriveForRule = kind === 'Rule' && !isReplay && (BROAD_RULE_MODES.has(rule?.matchMode || 'name') || (Array.isArray(rule?.extraMatches) && rule.extraMatches.length > 0));

    for (const inst of visible) {
      const item = el('div', 'gov-inst-item');
      item.dataset.status = inst.status || 'standby';
      const instKey = `${inst.pid}:${String(inst.createTime ?? '')}`;

      const head = el('div', 'gov-inst-head');
      const nameNode = el('span', 'gov-inst-name', inst.name || `PID ${inst.pid}`);
      nameNode.title = inst.name || `PID ${inst.pid}`;
      head.append(
        nameNode,
        el('span', 'gov-inst-pid mono', `PID ${inst.pid}`),
        createStatusBadge(inst.status, inst.statusLabel)
      );

      if (inst.metricText) {
        head.append(el('span', 'gov-inst-metric mono', inst.metricText));
      }

      const actions = el('div', 'gov-inst-actions');
      if (inst.status === 'shadowed' && inst.winnerRuleId && typeof onViewWinner === 'function') {
        const winLabel = inst.winnerRank != null ? `查看 #${inst.winnerRank}` : '查看胜出规则';
        const winBtn = el('button', 'tool-btn gov-inst-btn gov-inst-winner', winLabel);
        winBtn.dataset.govFocusKey = `inst-win:${kind}:${ruleIdKey}:${instKey}`;
        winBtn.setAttribute('aria-label', `查看胜出规则 ${inst.winnerPattern || winLabel}`);
        winBtn.title = inst.winnerPattern ? `直达第 ${inst.winnerRank || '?'} 条「${inst.winnerPattern}」` : '直达胜出规则';
        winBtn.onclick = () => onViewWinner(inst.winnerRuleId, 'Rule');
        actions.append(winBtn);
      }

      const locateBtn = el('button', 'tool-btn gov-inst-btn', '定位');
      locateBtn.dataset.govFocusKey = `inst-loc:${kind}:${ruleIdKey}:${instKey}`;
      locateBtn.setAttribute('aria-label', `定位进程 ${inst.name || ''} PID ${inst.pid}`);
      locateBtn.onclick = () => onLocate?.(inst, locateBtn);
      actions.append(locateBtn);

      const canForceInstance = kind === 'Rule' && !isReplay &&
        inst.status === 'skipped_scope' && !inst.isProtected &&
        FORCEABLE_SCOPES.has(inst.scopeCode) && typeof onForceEnable === 'function';
      if (canForceInstance) {
        if (rule?.forceScope) {
          const forcedBtn = el('button', 'tool-btn gov-inst-btn gov-inst-force', '已强制启用');
          forcedBtn.disabled = true;
          forcedBtn.title = '此规则已开启强制启用；若仍跳过，请确认核鉴已提权或目标是否受内核保护';
          actions.append(forcedBtn);
        } else {
          const forceBtn = el('button', 'tool-btn gov-inst-btn gov-inst-force', '强制启用');
          forceBtn.dataset.govFocusKey = `inst-force:${kind}:${ruleIdKey}:${instKey}`;
          forceBtn.setAttribute('aria-label', `强制启用 ${inst.name || ''} PID ${inst.pid}`);
          forceBtn.onclick = () => onForceEnable(rule, inst, forceBtn);
          actions.append(forceBtn);
        }
      }

      const exePath = inst.exePath || '';
      const normPath = inst.normalizedPath || normalizePathForMatch(exePath);
      const allowDerive = canDeriveForRule && !inst.isProtected && isLocalExePath(exePath) && typeof onDerive === 'function';

      // R08-B: Only render '...' menu when actionable derive operations actually exist.
      if (allowDerive) {
        const moreBtn = el('button', 'tool-btn gov-inst-btn gov-inst-more', '⋯');
        moreBtn.dataset.govFocusKey = `inst-more:${kind}:${ruleIdKey}:${instKey}`;
        moreBtn.setAttribute('aria-label', `派生规则 ${inst.name || ''} PID ${inst.pid}`);
        moreBtn.onclick = () => {
          const pDir = parentDirFromPath(exePath);
          const items = [
            { info: true, label: `${inst.name || '进程'} · PID ${inst.pid}` },
            { label: '定位进程', onClick: () => onLocate?.(inst, moreBtn) },
            { separator: true },
            { info: true, label: '派生更高优先级永久规则（自动置顶）' },
            {
              label: '为此路径新建置顶规则…',
              onClick: () => onDerive({
                mode: 'path', pattern: exePath, insertBeforeRuleId: rule.id,
                sourceInstance: inst
              })
            },
            {
              label: '为此路径置顶白名单',
              onClick: () => onDerive({
                mode: 'path', pattern: exePath,
                note: `放行：${inst.name || ''}`.slice(0, 80),
                insertBeforeRuleId: rule.id, sourceInstance: inst
              })
            }
          ];
          if (pDir) {
            items.push({
              label: '为此父目录新建规则…',
              onClick: () => onDerive({
                mode: 'dir', pattern: pDir, insertBeforeRuleId: rule.id,
                sourceInstance: inst
              })
            });
          }
          const openMenu = portal?.openMenu || root.CoreSpecPortal?.openMenu;
          if (openMenu) {
            const popup = openMenu({ anchorEl: moreBtn, className: 'portal-menu gov-menu', items });
            popup?.querySelector('button:not(:disabled)')?.focus({ preventScroll: true });
          }
        };
        actions.append(moreBtn);
      }
      head.append(actions);
      item.append(head);

      const pathLine = el('div', 'gov-inst-path mono');
      if (normPath) {
        renderHighlightedText(pathLine, normPath, inst.matchSpan);
        pathLine.title = exePath || normPath;
      } else {
        pathLine.textContent = '无完整路径';
      }
      item.append(pathLine);

      const details = [];
      if (inst.detail) details.push(inst.detail);
      if (inst.deniedActions?.length) details.push('受拒项：' + inst.deniedActions.join(', '));
      if (inst.status === 'shadowed' && inst.winnerRank != null) {
        const winnerHint = `已被 #${inst.winnerRank}（${inst.winnerPattern || ''}）优先接管`;
        if (!inst.detail || !inst.detail.includes(`#${inst.winnerRank}`)) {
          details.push(winnerHint);
        }
      }
      if (inst.conflictRank != null) {
        details.push(`受第 ${inst.conflictRank} 条终止类规则压制`);
      }
      if (details.length) {
        item.append(el('div', 'gov-inst-detail', details.join(' · ')));
      }

      list.append(item);
    }

    wrap.append(list);

    if (instances.length > INITIAL_LIMIT) {
      const rem = instances.length - INITIAL_LIMIT;
      const moreToggle = el('button', 'tool-btn gov-inst-more-rows',
        showAll ? '收起至前 20 项' : `展开其余 ${rem} 项`);
      moreToggle.dataset.govFocusKey = `inst-more-rows:${kind}:${ruleIdKey}`;
      moreToggle.onclick = () => onToggleShowAll?.();
      wrap.append(moreToggle);
    }

    if (truncated > 0) {
      wrap.append(el('div', 'gov-inst-trunc', `后端最多返回前 ${instances.length} 条明细（已截断 ${truncated} 条，共命中 ${totalCount} 个实例）`));
    }

    host.append(wrap);
  }

  root.CoreSpecGovObservation = Object.freeze({
    STATUS_META,
    UNAVAILABLE_LABELS,
    FORCEABLE_SCOPES,
    MAX_EXTRA_MATCHES,
    getAllRuleMatches,
    normalizePathForMatch,
    normalizePatternForPathGlob,
    parentDirFromPath,
    isLocalExePath,
    wildcardMatchLinear,
    matchPathGlob,
    isCatchAllRule,
    hasUnescapedWindowsBackslash,
    staticValidatePattern,
    convertBackslashesToSlashes,
    escapeToPathRegex,
    renderHighlightedText,
    createStore,
    createStatusBadge,
    formatRuleCapsule,
    renderExpandedInstances
  });
})(window);
