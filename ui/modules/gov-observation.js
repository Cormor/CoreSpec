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
  const SCOPE_CODES = Object.freeze({
    SELF: 'SCOPE_SELF',
    CRITICAL: 'SCOPE_CRITICAL',
    PROTECTED: 'SCOPE_PROTECTED',
    OTHER_USER: 'SCOPE_OTHER_USER',
    OTHER_SESSION: 'SCOPE_OTHER_SESSION',
    ELEVATED: 'SCOPE_ELEVATED',
    DENIED: 'SCOPE_DENIED',
    NEEDS_ADMIN: 'SCOPE_NEEDS_ADMIN'
  });
  const FORCEABLE_SCOPES = new Set([
    SCOPE_CODES.OTHER_USER,
    SCOPE_CODES.OTHER_SESSION,
    SCOPE_CODES.ELEVATED,
    SCOPE_CODES.DENIED
  ]);
  const HARD_PROTECTED_SCOPES = new Set([
    SCOPE_CODES.SELF,
    SCOPE_CODES.CRITICAL,
    SCOPE_CODES.PROTECTED
  ]);
  const SELF_PROTECTION_DETAIL = '核鉴自身及内嵌界面进程（防界面死锁 · 永久锁定，强制启用不生效）';

  function formatPatternLabel(ruleOrPattern, opts = {}) {
    if (ruleOrPattern == null) return '';
    if (typeof ruleOrPattern === 'string') return ruleOrPattern.trim();
    const base = String(ruleOrPattern.pattern ?? ruleOrPattern.winnerPattern ?? '').trim();
    if (!base) return '';
    if (opts.includeExtras === false) return base;
    const extras = Array.isArray(ruleOrPattern.extraMatches)
      ? ruleOrPattern.extraMatches.filter(m => m && String(m.pattern || '').trim()).length
      : 0;
    return extras > 0 ? `${base} (+${extras})` : base;
  }

  // Single-source rule display title: prefers rule name (note), falls back to formatted pattern.
  // Accepts either a rule/observation metadata object or (noteString, fallbackPattern).
  function formatRuleTitle(ruleOrNote, fallbackPattern = '') {
    if (ruleOrNote && typeof ruleOrNote === 'object') {
      const note = String(
        ruleOrNote.note ?? ruleOrNote.ruleNote ?? ruleOrNote.winnerNote ?? ruleOrNote.conflictNote ?? ''
      ).trim();
      if (note) return note;
      return formatPatternLabel(ruleOrNote) || String(fallbackPattern || '').trim();
    }
    const note = String(ruleOrNote || '').trim();
    return note || String(fallbackPattern || '').trim();
  }

  function describeRuleTitle(ruleOrNote, fallbackPattern = '') {
    let note = '';
    let pattern = '';
    if (ruleOrNote && typeof ruleOrNote === 'object') {
      note = String(
        ruleOrNote.note ?? ruleOrNote.ruleNote ?? ruleOrNote.winnerNote ?? ruleOrNote.conflictNote ?? ''
      ).trim();
      pattern = formatPatternLabel(ruleOrNote) || String(fallbackPattern || '').trim();
    } else {
      note = String(ruleOrNote || '').trim();
      pattern = String(fallbackPattern || '').trim();
    }
    const primary = note || pattern;
    const secondary = note ? pattern : '';
    const quoted = primary ? `「${primary}」` : '';
    const tooltip = note && pattern && note !== pattern ? `${note} · ${pattern}` : primary;
    return { primary, secondary, quoted, tooltip, note, pattern, hasNote: Boolean(note) };
  }

  function computeSkipBreakdown(obs) {
    const skipped = Number(obs?.skippedCount || 0);
    let protectedSkipped = obs?.protectedSkippedCount != null ? Number(obs.protectedSkippedCount || 0) : null;
    let selfSkipped = obs?.selfSkippedCount != null ? Number(obs.selfSkippedCount || 0) : null;
    const insts = Array.isArray(obs?.instances) ? obs.instances : [];
    let calcProt = 0;
    let calcSelf = 0;
    let calcForceable = 0;
    let calcOther = 0;
    let calcSkippedInsts = 0;
    for (const it of insts) {
      if (!it || normalizeStatus(it.status) !== 'skipped_scope') continue;
      calcSkippedInsts++;
      if (it.scopeCode === SCOPE_CODES.SELF) {
        calcSelf++;
        calcProt++;
      } else if (it.isProtected || HARD_PROTECTED_SCOPES.has(it.scopeCode)) {
        calcProt++;
      } else if (FORCEABLE_SCOPES.has(it.scopeCode)) {
        calcForceable++;
      } else {
        calcOther++;
      }
    }
    if (protectedSkipped == null) protectedSkipped = calcProt;
    if (selfSkipped == null) selfSkipped = calcSelf;
    protectedSkipped = Math.max(0, Math.min(skipped, protectedSkipped));
    selfSkipped = Math.max(0, Math.min(protectedSkipped, selfSkipped));
    const nonProtected = Math.max(0, skipped - protectedSkipped);
    let forceableSkipped;
    let otherSkipped;
    if (calcSkippedInsts > 0 && calcSkippedInsts >= skipped) {
      forceableSkipped = Math.min(nonProtected, calcForceable);
      otherSkipped = Math.max(0, nonProtected - forceableSkipped);
    } else if (calcOther > 0 || calcForceable > 0) {
      otherSkipped = Math.min(nonProtected, calcOther);
      forceableSkipped = Math.max(0, nonProtected - otherSkipped);
    } else {
      forceableSkipped = nonProtected;
      otherSkipped = 0;
    }
    const otherProtectedSkipped = Math.max(0, protectedSkipped - selfSkipped);
    return { skipped, protectedSkipped, selfSkipped, forceableSkipped, otherProtectedSkipped, otherSkipped };
  }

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

  const STATUS_ALIASES = Object.freeze({
    effective: 'applied',
    ok: 'applied',
    success: 'applied',
    skipped: 'skipped_scope'
  });

  function normalizeStatus(raw) {
    const k = String(raw || '').trim().toLowerCase();
    return STATUS_ALIASES[k] || k || 'standby';
  }

  function createStatusBadge(status, customLabel, opts = null) {
    const normStatus = normalizeStatus(status);
    const meta = STATUS_META[normStatus] || STATUS_META.standby;
    const scopeCode = opts?.scopeCode || '';
    const isSelf = scopeCode === SCOPE_CODES.SELF;
    const isCritical = scopeCode === SCOPE_CODES.CRITICAL;
    const isHardProt = Boolean(opts?.isProtected || HARD_PROTECTED_SCOPES.has(scopeCode));
    let label = customLabel || meta.label;
    let tone = opts?.tone || meta.tone;
    if (normStatus === 'skipped_scope' && isHardProt) {
      tone = opts?.tone || 'muted';
      if (!customLabel) {
        if (isSelf) label = '自身保护';
        else if (isCritical) label = '系统关键';
        else label = '系统硬锁';
      }
    }
    const badge = el('span', 'gov-inst-status', `${meta.symbol} ${label}`);
    badge.dataset.status = normStatus;
    badge.dataset.tone = tone;
    if (isSelf) badge.dataset.scope = 'self';
    else if (isCritical) badge.dataset.scope = 'critical';
    else if (isHardProt) badge.dataset.scope = 'protected';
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
      const shad = Number(obs.shadowedCount || 0);
      const skipInfo = computeSkipBreakdown(obs);
      const skip = skipInfo.skipped;
      const breakdown = { total, effective: eff, shadowed: shad, ...skipInfo };

      const buildSkipTitle = () => {
        const lines = [`已生效：${eff}`];
        if (skipInfo.forceableSkipped > 0) lines.push(`可强制跳过：${skipInfo.forceableSkipped}`);
        if (skipInfo.otherSkipped > 0) lines.push(`条件/范围跳过：${skipInfo.otherSkipped}`);
        if (skipInfo.protectedSkipped > 0) {
          const selfHint = skipInfo.selfSkipped > 0
            ? `（含核鉴自身 ${skipInfo.selfSkipped}，防界面死锁，强制启用不覆盖）`
            : '（强制启用不覆盖）';
          lines.push(`永久锁定跳过：${skipInfo.protectedSkipped}${selfHint}`);
        } else if (skip > 0 && skipInfo.forceableSkipped === 0 && skipInfo.otherSkipped === 0) {
          lines.push(`跳过：${skip}`);
        }
        if (shad > 0) lines.push(`被遮蔽：${shad}`);
        return `共命中 ${total} 个实例｜` + lines.join('｜');
      };

      const onlySelfSkipped = skip > 0 && skip === skipInfo.selfSkipped && skipInfo.selfSkipped > 0;
      if (eff > 0) {
        const parts = [`生效 ${eff}`];
        if (onlySelfSkipped) parts.push(`自身跳过 ${skipInfo.selfSkipped}`);
        else if (skip > 0) parts.push(`跳过 ${skip}`);
        if (shad > 0) parts.push(`遮蔽 ${shad}`);
        const tone = skipInfo.forceableSkipped > 0 || (skip > 0 && !onlySelfSkipped) ? 'warning' : 'ok';
        return {
          text: parts.join(' · '),
          tone,
          count: total,
          unavailable: false,
          title: skip > 0 ? buildSkipTitle() : `共命中 ${total} 个实例`,
          breakdown
        };
      }
      if (shad > 0) {
        const first = obs.liveShadowedBy?.[0];
        const firstRank = first?.rank;
        const firstTitle = first ? formatRuleTitle(first) : '';
        const suffix = firstRank ? `被 #${firstRank} 遮蔽` : `遮蔽 ${shad}`;
        const title = firstRank && firstTitle
          ? `命中 ${total} 个实例，被第 #${firstRank} 条「${firstTitle}」遮蔽（命中即停）`
          : `命中 ${total} 个实例，被上方规则遮蔽（命中即停）`;
        return { text: `命中 ${total} · ${suffix}`, tone: 'shadowed', count: total, unavailable: false, title, breakdown };
      }
      if (skip > 0) {
        if (onlySelfSkipped) {
          return {
            text: `自身跳过 ${skipInfo.selfSkipped}`,
            tone: 'muted',
            count: total,
            unavailable: false,
            title: buildSkipTitle(),
            breakdown
          };
        }
        return {
          text: `命中 ${total} · 跳过 ${skip}`,
          tone: skipInfo.forceableSkipped > 0 ? 'warning' : 'muted',
          count: total,
          unavailable: false,
          title: buildSkipTitle(),
          breakdown
        };
      }
      return { text: `命中 ${total}`, tone: 'ok', count: total, unavailable: false, title: `当前命中 ${total} 个实例`, breakdown };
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
      isReplay = false, showAll = false, onToggleShowAll, onLocate, onLocateInList, onDerive, onViewWinner, onForceEnable, portal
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
      const summary = obs.liveShadowedBy.map(s => {
        const title = formatRuleTitle(s);
        return `#${s.rank}「${title}」${s.hollow ? '空壳占位' : '遮蔽'} (${s.count})`;
      }).join('、');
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

    if (obs) {
      const skipInfo = computeSkipBreakdown(obs);
      const eff = Number(obs.effectiveCount || 0);
      const shad = Number(obs.shadowedCount || 0);
      if (skipInfo.skipped > 0 || skipInfo.protectedSkipped > 0 || skipInfo.selfSkipped > 0) {
        const breakdownEl = el('div', 'gov-inst-breakdown');
        breakdownEl.setAttribute('role', 'status');
        const addChunk = (text, tone, scope) => {
          if (breakdownEl.childElementCount > 0) {
            breakdownEl.append(el('span', 'gov-inst-breakdown-sep', '·'));
          }
          const span = el('span', 'gov-inst-breakdown-item', text);
          if (tone) span.dataset.tone = tone;
          if (scope) span.dataset.scope = scope;
          breakdownEl.append(span);
        };
        addChunk(`已生效 ${eff}`, eff > 0 ? 'ok' : 'muted');
        if (skipInfo.forceableSkipped > 0) {
          addChunk(`可强制跨边界跳过 ${skipInfo.forceableSkipped}`, 'warning', 'forceable');
        }
        if (skipInfo.otherSkipped > 0) {
          addChunk(`条件/范围跳过 ${skipInfo.otherSkipped}`, 'warning', 'other');
        }
        if (skipInfo.selfSkipped > 0) {
          addChunk(`核鉴自身永久保护 ${skipInfo.selfSkipped}（防界面死锁，强制启用不生效）`, 'muted', 'self');
        }
        if (skipInfo.otherProtectedSkipped > 0) {
          addChunk(`系统硬保护跳过 ${skipInfo.otherProtectedSkipped}（永久锁定，强制启用不生效）`, 'muted', 'protected');
        }
        if (shad > 0) {
          addChunk(`被遮蔽 ${shad}`, 'shadowed');
        }
        wrap.append(breakdownEl);
      }
    }

    const INITIAL_LIMIT = 20;
    const visible = showAll ? instances : instances.slice(0, INITIAL_LIMIT);
    const list = el('div', 'gov-inst-list');

    const canDeriveForRule = kind === 'Rule' && !isReplay && (BROAD_RULE_MODES.has(rule?.matchMode || 'name') || (Array.isArray(rule?.extraMatches) && rule.extraMatches.length > 0));

    for (const inst of visible) {
      const item = el('div', 'gov-inst-item');
      item.dataset.status = inst.status || 'standby';
      const isSelf = inst.scopeCode === SCOPE_CODES.SELF;
      const isHardProtected = Boolean(inst.isProtected || HARD_PROTECTED_SCOPES.has(inst.scopeCode));
      if (isSelf) item.dataset.scope = 'self';
      else if (isHardProtected) item.dataset.scope = 'protected';
      else if (inst.scopeCode) item.dataset.scope = inst.scopeCode;
      const instKey = `${inst.pid}:${String(inst.createTime ?? '')}`;

      const head = el('div', 'gov-inst-head');
      if (root.CoreSpecIcons) {
        head.append(root.CoreSpecIcons.createAppIconSlot({
          size: 14,
          category: isHardProtected ? 'system' : 'app',
          name: inst.name || '',
          riskLevel: isHardProtected ? 'L3' : 'L0',
          iconKey: inst.iconKey || null
        }));
      }
      const nameNode = el('span', 'gov-inst-name', inst.name || `PID ${inst.pid}`);
      nameNode.title = inst.name || `PID ${inst.pid}`;
      head.append(
        nameNode,
        el('span', 'gov-inst-pid mono', `PID ${inst.pid}`),
        createStatusBadge(inst.status, inst.statusLabel || (isSelf ? '自身保护' : ''), {
          scopeCode: inst.scopeCode,
          isProtected: isHardProtected
        })
      );

      if (inst.metricText) {
        head.append(el('span', 'gov-inst-metric mono', inst.metricText));
      }

      const actions = el('div', 'gov-inst-actions');
      const winnerTitle = formatRuleTitle({ note: inst.winnerNote, pattern: inst.winnerPattern });
      if (inst.status === 'shadowed' && inst.winnerRuleId && typeof onViewWinner === 'function') {
        const winLabel = inst.winnerRank != null ? `查看 #${inst.winnerRank}` : '查看胜出规则';
        const winBtn = el('button', 'tool-btn gov-inst-btn gov-inst-winner', winLabel);
        winBtn.dataset.govFocusKey = `inst-win:${kind}:${ruleIdKey}:${instKey}`;
        winBtn.setAttribute('aria-label', `查看胜出规则 ${winnerTitle || winLabel}`);
        winBtn.title = winnerTitle ? `直达第 ${inst.winnerRank || '?'} 条「${winnerTitle}」` : '直达胜出规则';
        winBtn.onclick = () => onViewWinner(inst.winnerRuleId, 'Rule');
        actions.append(winBtn);
      }

      const locateBtn = el('button', 'tool-btn gov-inst-btn', '定位');
      locateBtn.dataset.govFocusKey = `inst-loc:${kind}:${ruleIdKey}:${instKey}`;
      locateBtn.setAttribute('aria-label', `定位进程 ${inst.name || ''} PID ${inst.pid}`);
      locateBtn.onclick = () => onLocate?.(inst, locateBtn);
      actions.append(locateBtn);

      const canForceInstance = kind === 'Rule' && !isReplay &&
        inst.status === 'skipped_scope' && !isSelf && !isHardProtected &&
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
      const allowDerive = canDeriveForRule && !isSelf && !isHardProtected && isLocalExePath(exePath) && typeof onDerive === 'function';

      // R08-B: Only render '...' menu when actionable derive operations actually exist.
      if (allowDerive) {
        const moreBtn = el('button', 'tool-btn gov-inst-btn gov-inst-more', '⋯');
        moreBtn.dataset.govFocusKey = `inst-more:${kind}:${ruleIdKey}:${instKey}`;
        moreBtn.setAttribute('aria-label', `派生规则 ${inst.name || ''} PID ${inst.pid}`);
        moreBtn.onclick = () => {
          const pDir = parentDirFromPath(exePath);
          const items = [
            { info: true, label: `${inst.name || '进程'} · PID ${inst.pid}` },
            { label: '定位进程', onClick: () => onLocate?.(inst, moreBtn) }
          ];
          if (typeof onLocateInList === 'function') {
            items.push({ label: '在进程列表中定位', onClick: () => onLocateInList(inst, moreBtn) });
          }
          items.push(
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
          );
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
      if (inst.detail) {
        details.push(inst.detail);
      } else if (isSelf) {
        details.push(SELF_PROTECTION_DETAIL);
      }
      if (inst.deniedActions?.length) details.push('受拒项：' + inst.deniedActions.join(', '));
      if (inst.status === 'shadowed' && inst.winnerRank != null) {
        const winnerHint = `已被 #${inst.winnerRank}「${winnerTitle}」优先接管`;
        if (!inst.detail || !inst.detail.includes(`#${inst.winnerRank}`)) {
          details.push(winnerHint);
        }
      }
      if (inst.conflictRank != null) {
        const conflictTitle = formatRuleTitle({ note: inst.conflictNote, pattern: inst.conflictPattern });
        details.push(conflictTitle
          ? `受第 ${inst.conflictRank} 条「${conflictTitle}」终止类规则压制`
          : `受第 ${inst.conflictRank} 条终止类规则压制`);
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
    SCOPE_CODES,
    FORCEABLE_SCOPES,
    HARD_PROTECTED_SCOPES,
    MAX_EXTRA_MATCHES,
    getAllRuleMatches,
    formatPatternLabel,
    formatRuleTitle,
    describeRuleTitle,
    computeSkipBreakdown,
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
