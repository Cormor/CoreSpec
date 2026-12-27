/* C40 owns modal focus, composition, selection, activation and motion.
 * Add two bounded, read-only searches: process names, then an instance snapshot,
 * plus a single-source QuickFindSession state machine for multi-result follow-up. */
(function () {
  'use strict';

  const pageSize = 24;
  const cpuText = value => Number.isFinite(value) ? value.toFixed(1) + '%' : '—';
  const label = (className, text) => {
    const span = document.createElement('span');
    span.className = className;
    span.textContent = text;
    return span;
  };
  const normalizeCreateTime = value => {
    if (typeof value === 'string') return value.trim();
    if (typeof value === 'number' && Number.isSafeInteger(value) && value > 0) return String(value);
    return '';
  };
  const instanceKey = row => {
    if (!row || !(row.pid > 0)) return '';
    const ct = normalizeCreateTime(row.createTime);
    return ct ? row.pid + ':' + ct : '';
  };
  const cloneCandidate = row => ({
    pid: row.pid,
    createTime: normalizeCreateTime(row.createTime),
    name: row.name,
    cpuPct: row.cpuPct,
    privateWsMb: row.privateWsMb,
    iconKey: row.iconKey || null,
    category: row.category || '',
    riskLevel: row.riskLevel || 'L0'
  });

  class QuickFind extends window.LixingComponents.CommandPalette {
    constructor(panel, { commands, search, inspect, replay, formatMemory, onSessionChange }) {
      super(panel, { label: '快速定位', emptyText: '没有匹配项。试试 GPU、服务或进程名。' });
      this.destinations = commands;
      this.search = search;
      this.inspect = inspect;
      this.replay = replay;
      this.formatMemory = formatMemory;
      this.onSessionChange = typeof onSessionChange === 'function' ? onSessionChange : null;
      this.status = panel.querySelector('[data-search-status]');
      this.header = panel.querySelector('.cmd-group');
      this.back = panel.querySelector('[data-cmd-back]');
      this.prev = panel.querySelector('[data-cmd-prev]');
      this.next = panel.querySelector('[data-cmd-next]');
      this.clearBtn = this.ensureClearButton(panel);
      this.prompt = this.input.placeholder;
      this.searchLabel = this.input.getAttribute('aria-label');
      this.generation = 0;
      this.sessionSeq = 0;
      this.lastSession = null;
      this.restoredSession = false;
      this._activeSessionId = 0;
      this._restoring = false;
      this.on(this.back, 'click', () => this.returnToResults());
      this.on(this.prev, 'click', () => this.turnPage(-1));
      this.on(this.next, 'click', () => this.turnPage(1));
      this.on(this.clearBtn, 'click', () => this.handleClearClick());
      this.on(this.input, 'compositionstart', () => this.cancelSearch());
      this.on(this.results, 'pointermove', e => {
        const row = e.target.closest('[data-index]');
        if (row && this.active !== Number(row.dataset.index)) this.highlight(Number(row.dataset.index));
      });
    }

    ensureClearButton(panel) {
      let btn = panel.querySelector('[data-cmd-clear]');
      if (!btn) {
        btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'tool-btn cmd-clear-btn';
        btn.setAttribute('data-cmd-clear', '');
        btn.textContent = '清空';
        btn.setAttribute('aria-label', '清空上次检索并重新搜索');
        btn.hidden = true;
        const closeBtn = panel.querySelector('.cmd-query [data-dialog-close]');
        if (closeBtn) closeBtn.before(btn);
        else this.input.after(btn);
      }
      return btn;
    }

    hasActiveSession() {
      return Boolean(this.lastSession && this.lastSession.items.length >= 2);
    }

    getSession() {
      if (!this.hasActiveSession()) return null;
      const s = this.lastSession;
      return {
        id: s.id,
        mode: s.mode,
        query: s.query,
        groupName: s.groupName,
        groupFilter: s.groupFilter,
        label: s.mode === 'group' ? s.groupName : s.query,
        items: s.items,
        activeIndex: s.activeIndex,
        total: s.items.length,
        current: s.items[s.activeIndex] || null,
        canPrev: s.activeIndex > 0,
        canNext: s.activeIndex < s.items.length - 1,
        page: s.page,
        scroll: s.scroll,
        visitedKeys: s.visitedKeys
      };
    }

    emitSessionChange() {
      this.onSessionChange?.(this.getSession());
    }

    syncClearButton() {
      if (!this.clearBtn) return;
      this.clearBtn.hidden = !(this.opened && this.restoredSession && this.hasActiveSession());
    }

    clearSession() {
      const had = Boolean(this.lastSession);
      this.lastSession = null;
      this.restoredSession = false;
      this._activeSessionId = 0;
      this.syncClearButton();
      if (had) this.emitSessionChange();
      return had;
    }

    stepSession(delta, opts = {}) {
      if (!this.hasActiveSession() || this.replay()) return null;
      const s = this.lastSession;
      const len = s.items.length;
      if (!Number.isFinite(delta)) return null;
      const step = Math.trunc(delta);
      const nextIndex = opts.wrap
        ? ((s.activeIndex + step) % len + len) % len
        : Math.max(0, Math.min(len - 1, s.activeIndex + step));
      if (step !== 0 && nextIndex === s.activeIndex) return null;
      s.activeIndex = nextIndex;
      const target = s.items[nextIndex];
      const key = instanceKey(target);
      if (key) s.visitedKeys.add(key);
      if (s.mode === 'group') {
        const nextPage = Math.floor(nextIndex / pageSize);
        if (nextPage !== s.page) {
          s.page = nextPage;
          s.scroll = 0;
        }
      }
      this.emitSessionChange();
      if (!opts.silent) this.inspect(target);
      return target;
    }

    handleClearClick() {
      this.clearSession();
      if (this.group) this.clearGroup();
      this.input.value = '';
      this.render();
      this.input.focus({ preventScroll: true });
    }

    open(from, opts = {}) {
      if (this.opened || this.listeners.signal.aborted) return;
      const fresh = Boolean(opts && opts.fresh);
      if (this.replay() && this.lastSession) this.clearSession();
      const shouldRestore = !fresh && !this.replay() && this.hasActiveSession();
      this._restoring = shouldRestore;
      try {
        super.open(from);
      } finally {
        this._restoring = false;
      }
      if (!this.opened) return;
      if (shouldRestore) {
        this.restoreFromSession();
      } else {
        this.restoredSession = false;
        this._activeSessionId = 0;
        this.syncClearButton();
      }
    }

    restoreFromSession() {
      const s = this.lastSession;
      if (!s || s.items.length < 2) {
        this.restoredSession = false;
        this._activeSessionId = 0;
        this.syncClearButton();
        this.render();
        return;
      }
      this.cancelSearch();
      this.restoredSession = true;
      this._activeSessionId = s.id;
      const activeKey = instanceKey(s.items[s.activeIndex]);
      if (s.mode === 'group') {
        this.group = {
          query: s.query || '',
          results: Array.isArray(s.parentResults) ? s.parentResults : [],
          index: Number.isFinite(s.parentIndex) ? s.parentIndex : 0,
          scroll: Number.isFinite(s.parentScroll) ? s.parentScroll : 0,
          summary: s.parentSummary || '',
          rows: Array.isArray(s.groupRows) ? s.groupRows : s.items,
          cpuMax: s.cpuMax || 0,
          wsMax: s.wsMax || 0,
          page: s.page || 0,
          _sessionId: s.id
        };
        const heading = this.header.querySelector('strong');
        heading.title = heading.textContent = s.groupName;
        this.header.hidden = false;
        this.input.value = s.groupFilter || '';
        this.input.placeholder = '在这些实例中查找 PID';
        this.input.setAttribute('aria-label', s.groupName + ' · ' + this.input.placeholder);
        this.showInstances(s.page || 0, {
          activeKey,
          restoreScroll: s.scroll || 0,
          restored: true
        });
        this.syncClearButton();
        if (this.input.value) this.input.select();
        return;
      }
      this.clearGroup();
      this.input.value = s.query || '';
      const trimmed = this.input.value.trim();
      const liveCommands = /^\d+$/.test(trimmed) ? [] : this.destinations();
      const liveById = new Map(liveCommands.filter(c => c && c.id).map(c => [c.id, c]));
      const cached = Array.isArray(s.cachedMatches) && s.cachedMatches.length
        ? s.cachedMatches.map(item => (!item.process && item.id && liveById.has(item.id)) ? liveById.get(item.id) : item)
        : s.items.map(row => this.processItem(row));
      let highlightIdx = activeKey
        ? cached.findIndex(item => item.process && !item.group && instanceKey(item.process) === activeKey)
        : -1;
      if (highlightIdx < 0) highlightIdx = 0;
      this.replaceOptions(cached, highlightIdx, s.scroll || 0);
      this.status.textContent = '已恢复上次检索 · 直接输入可开始新搜索';
      this.status.title = '';
      this.syncClearButton();
      this.input.select();
    }

    cancelSearch() {
      clearTimeout(this.timer);
      ++this.generation;
    }

    // Patch a live action without restarting a PID query, disturbing input
    // composition or resetting the list saved underneath an instance group.
    refreshCommand(command) {
      if (!this.opened) return;
      const results = this.group?.results || this.matches;
      const index = results.findIndex(item => item.id === command.id);
      if (index < 0) return;
      results[index] = command;
      if (!this.group) this.decorateRow(this.results.children[index], command);
    }

    render() {
      if (this._restoring) return;
      this.cancelSearch();
      if (this.group) {
        const trimmed = this.input.value.trim();
        // Zero-friction breakout: typing non-digit text into a restored group starts a fresh search.
        if (this.restoredSession && trimmed && /\D/.test(trimmed)) {
          this.clearGroup();
          this.restoredSession = false;
          this._activeSessionId = 0;
          this.syncClearButton();
        } else {
          if (this.restoredSession) {
            this.restoredSession = false;
            this.syncClearButton();
          }
          return this.showInstances(0);
        }
      }
      if (this.restoredSession || this._activeSessionId) {
        this.restoredSession = false;
        this._activeSessionId = 0;
        this.syncClearButton();
      }
      const query = this.input.value.trim();
      // A PID must not activate a command just because it has a "60s" or "3D" alias.
      this.commands = /^\d+$/.test(query) && !this.replay() ? [] : this.destinations();
      super.render();
      this.matches.forEach((item, i) => this.decorateRow(this.results.children[i], item));
      this.results.scrollTop = 0;
      if (!query || this.replay()) {
        this.status.textContent = this.replay() ? '回放中 · 仅搜索命令' : '命令与进程';
        return;
      }
      this.status.textContent = this.empty.textContent = '正在查找进程…';
      const generation = this.generation;
      this.timer = setTimeout(async () => {
        const reply = await this.search(query).catch(() => null);
        if (this.generation !== generation || !this.opened || this.composing || this.replay()) return;
        const rows = reply?.ok && Array.isArray(reply.data) ? reply.data : [];
        // Keep command rows attached while a pointer or a key is down.
        this.appendOptions(rows.map(row => this.processItem(row)));
        this.empty.textContent = reply?.ok ? this.emptyText : '进程采样不可用，仍可搜索命令。';
        if (this.active < 0 && rows.length) this.highlight(0);
        this.status.textContent = !reply?.ok ? '进程采样不可用' :
          rows.length === 12 ? '最多显示 12 项进程结果' : '进程结果 ' + rows.length + ' 项';
      }, 100);
    }

    processItem(row) {
      const group = row.count > 1;
      const memory = Number.isFinite(row.privateWsMb) ? this.formatMemory(row.privateWsMb) : '—';
      const stats = (group ? '合计 ' : '') + 'CPU ' + cpuText(row.cpuPct) + ' · ' + memory;
      return {
        label: row.name, kind: group ? '同名组' : '进程', stats,
        key: group ? row.count + ' 个实例 ›' : 'PID ' + row.pid,
        group, process: row,
        run: () => { if (!this.replay()) this.inspect(row); }
      };
    }

    getFilteredGroupHits(group, filterText) {
      const rows = group?.rows || [];
      const filter = (filterText ?? '').trim();
      const pid = /^\d+$/.test(filter) ? Number(filter) : 0;
      const hits = !filter ? rows.slice() : rows.filter(row => row.pid === pid || String(row.pid).includes(filter));
      if (pid) {
        const exact = hits.findIndex(row => row.pid === pid);
        if (exact > 0) hits.unshift(...hits.splice(exact, 1));
      }
      return hits;
    }

    captureSessionOnExecute(item) {
      if (this.replay() || !item?.process || item.group) {
        const had = Boolean(this.lastSession);
        this.lastSession = null;
        return had;
      }
      const key = instanceKey(item.process);
      if (this.group) {
        const allRows = Array.isArray(this.group.rows) ? this.group.rows : [];
        if (allRows.length < 2) {
          const had = Boolean(this.lastSession);
          this.lastSession = null;
          return had;
        }
        const filter = this.input.value.trim();
        const hits = this.getFilteredGroupHits(this.group, filter);
        const sourceItems = hits.length >= 2 ? hits : allRows;
        const items = sourceItems.map(cloneCandidate);
        let activeIndex = key ? items.findIndex(r => instanceKey(r) === key) : -1;
        if (activeIndex < 0) activeIndex = 0;
        const reuse = Boolean(this.lastSession && this.group._sessionId && this.lastSession.id === this.group._sessionId);
        const visitedKeys = reuse ? new Set(this.lastSession.visitedKeys) : new Set();
        if (key) visitedKeys.add(key);
        const groupName = this.header.querySelector('strong')?.textContent || item.label || '';
        const sessionId = reuse ? this.lastSession.id : ++this.sessionSeq;
        this.lastSession = {
          id: sessionId,
          mode: 'group',
          query: this.group.query || '',
          groupName,
          groupFilter: filter,
          items,
          activeIndex,
          page: this.group.page || 0,
          scroll: this.results.scrollTop,
          visitedKeys,
          groupRows: allRows.map(cloneCandidate),
          cpuMax: this.group.cpuMax || 0,
          wsMax: this.group.wsMax || 0,
          parentResults: Array.isArray(this.group.results) ? this.group.results.slice() : [],
          parentIndex: this.group.index || 0,
          parentScroll: this.group.scroll || 0,
          parentSummary: this.group.summary || ''
        };
        return true;
      }

      const processRows = this.matches
        .filter(m => m.process && !m.group)
        .map(m => m.process);
      if (processRows.length < 2) {
        const had = Boolean(this.lastSession);
        this.lastSession = null;
        return had;
      }
      const items = processRows.map(cloneCandidate);
      let activeIndex = key ? items.findIndex(r => instanceKey(r) === key) : -1;
      if (activeIndex < 0) activeIndex = 0;
      const reuse = Boolean(this.lastSession && this._activeSessionId && this.lastSession.id === this._activeSessionId);
      const visitedKeys = reuse ? new Set(this.lastSession.visitedKeys) : new Set();
      if (key) visitedKeys.add(key);
      const sessionId = reuse ? this.lastSession.id : ++this.sessionSeq;
      this.lastSession = {
        id: sessionId,
        mode: 'results',
        query: this.input.value,
        groupName: '',
        groupFilter: '',
        items,
        activeIndex,
        page: 0,
        scroll: this.results.scrollTop,
        visitedKeys,
        cachedMatches: this.matches.slice()
      };
      return true;
    }

    execute(index) {
      if (!this.opened || this.composing) return;
      const item = this.matches[index];
      if (!item || item.disabled) return;
      if (item.group) {
        if (!this.replay()) this.openGroup(item.label, index);
        return;
      }
      const sessionTouched = this.captureSessionOnExecute(item);
      super.execute(index);
      if (sessionTouched) this.emitSessionChange();
    }

    async openGroup(name, index) {
      this.cancelSearch();
      this.restoredSession = false;
      this._activeSessionId = 0;
      this.syncClearButton();
      const group = this.group = {
        query: this.input.value, results: this.matches, index, scroll: this.results.scrollTop,
        summary: this.status.textContent, rows: null
      };
      const heading = this.header.querySelector('strong');
      heading.title = heading.textContent = name;
      this.header.hidden = false;
      this.input.value = '';
      this.input.placeholder = '在这些实例中查找 PID';
      this.input.setAttribute('aria-label', name + ' · ' + this.input.placeholder);
      this.showInstances(0);
      this.input.focus({ preventScroll: true });
      const reply = await this.search(name, true).catch(() => null);
      if (group !== this.group || !this.opened) return;
      group.failed = !reply?.ok || !Array.isArray(reply.data) || this.replay();
      group.rows = group.failed ? [] : reply.data;
      // Keep the scale fixed across pages and filters of the same frozen group.
      group.cpuMax = group.wsMax = 0;
      for (const row of group.rows) {
        group.cpuMax = Math.max(group.cpuMax, row.cpuPct || 0);
        group.wsMax = Math.max(group.wsMax, row.privateWsMb || 0);
      }
      if (!this.composing) this.showInstances(0);
    }

    showInstances(page, opts = {}) {
      const { rows, failed } = this.group;
      const hits = this.getFilteredGroupHits(this.group, this.input.value);
      const maxPage = Math.max(0, Math.ceil(hits.length / pageSize) - 1);
      let targetPage = Math.max(0, Math.min(maxPage, page));
      let highlightIndex = 0;
      if (opts.activeKey && hits.length) {
        const hitIdx = hits.findIndex(row => instanceKey(row) === opts.activeKey);
        if (hitIdx >= 0) {
          targetPage = Math.floor(hitIdx / pageSize);
          highlightIndex = hitIdx - targetPage * pageSize;
        }
      }
      const start = targetPage * pageSize;
      const end = Math.min(hits.length, start + pageSize);
      this.group.page = targetPage;
      this.next.hidden = this.prev.hidden = hits.length <= pageSize;
      this.prev.disabled = targetPage === 0;
      this.next.disabled = end >= hits.length;
      this.empty.textContent = !rows ? '正在读取同名实例…' : failed ? '未能读取进程，请返回后重试。'
        : !rows.length ? '这些进程已退出。' : '本次快照中没有匹配的 PID。';
      const count = hits.length ? (start + 1) + '–' + end + ' / ' + hits.length + ' · ' : '';
      this.status.textContent = opts.restored
        ? count + '已恢复上次检索 · 直接输入可开始新搜索'
        : count + (rows?.length === 512 ? '上限 512 · ' : '') + '条长相对本组各列最大值';
      this.status.title = rows?.length === 512 ? '快照最多收录 512 个实例。可返回上层直查 PID。' : '';
      const scroll = Number.isFinite(opts.restoreScroll) ? opts.restoreScroll : 0;
      this.replaceOptions(hits.slice(start, end).map(row => this.processItem(row)), highlightIndex, scroll);
    }

    turnPage(direction) {
      const button = direction > 0 ? this.next : this.prev;
      if (!this.group || button.hidden || button.disabled) return;
      this.showInstances(this.group.page + direction);
      this.input.focus({ preventScroll: true });
    }

    returnToResults() {
      const group = this.group;
      if (!group) return;
      this.clearGroup();
      this.restoredSession = false;
      this._activeSessionId = 0;
      this.syncClearButton();
      this.input.value = group.query || '';
      if (Array.isArray(group.results) && group.results.length) {
        this.status.textContent = group.summary || '';
        this.replaceOptions(group.results, group.index || 0, group.scroll || 0);
      } else {
        this.render();
      }
      this.input.focus({ preventScroll: true });
    }

    clearGroup() {
      this.group = null;
      this.header.hidden = true;
      const heading = this.header.querySelector('strong');
      heading.title = heading.textContent = '';
      this.status.title = '';
      this.input.placeholder = this.prompt;
      this.input.setAttribute('aria-label', this.searchLabel);
    }

    replaceOptions(options, index, scroll) {
      this.results.replaceChildren();
      this.matches = [];
      this.appendOptions(options);
      this.results.scrollTop = scroll;
      this.highlight(options.length ? index : -1);
    }

    appendOptions(options) {
      const fragment = document.createDocumentFragment();
      for (const item of options) {
        const index = this.matches.push(item) - 1;
        const option = document.createElement('div');
        option.className = 'lx-option';
        option.setAttribute('role', 'option');
        option.setAttribute('aria-selected', 'false');
        option.dataset.index = String(index);
        option.id = this.results.id + '-' + index;
        this.decorateRow(option, item);
        fragment.append(option);
      }
      this.results.append(fragment);
      this.results.hidden = !this.matches.length;
      this.input.setAttribute('aria-expanded', String(!this.results.hidden));
      this.empty.hidden = !this.results.hidden;
    }

    meter(text, value, maximum) {
      const meter = label('cmd-meter mono', text);
      const track = label('lx-meter-track', '');
      if (!Number.isFinite(value)) track.style.visibility = 'hidden';
      const fill = label('lx-meter-fill', '');
      fill.style.transform = 'scaleX(' + (maximum && value > 0 ? value / maximum : 0) + ')';
      track.setAttribute('aria-hidden', 'true');
      track.append(fill);
      meter.append(track);
      return meter;
    }

    isRowVisited(item) {
      if (!item?.process || item.group || !this.lastSession?.visitedKeys?.size) return false;
      const activeId = this.group ? this.group._sessionId : this._activeSessionId;
      if (!activeId || activeId !== this.lastSession.id) return false;
      const key = instanceKey(item.process);
      return Boolean(key && this.lastSession.visitedKeys.has(key));
    }

    decorateRow(row, item) {
      const visited = this.isRowVisited(item);
      if (visited) row.dataset.visited = 'true';
      else delete row.dataset.visited;
      if (this.group) {
        const { cpuPct, privateWsMb } = item.process;
        const cpu = cpuText(cpuPct);
        const memory = Number.isFinite(privateWsMb) ? this.formatMemory(privateWsMb) : '—';
        row.dataset.process = 'instance';
        row.setAttribute('aria-label', item.label + '，' + item.key + '，CPU ' + cpu + '，私有工作集 ' + memory + (visited ? '，已查看' : ''));
        const pidCell = label('cmd-pid mono', item.key);
        if (visited) pidCell.append(label('cmd-visited-tag', '已看'));
        row.replaceChildren(pidCell, this.meter(cpu, cpuPct, this.group.cpuMax),
          this.meter(memory, privateWsMb, this.group.wsMax));
        return;
      }
      const type = label('cmd-kind', item.kind || '命令');
      const name = document.createElement('span');
      name.className = 'cmd-name';
      const Icons = window.CoreSpecIcons;
      if (Icons) {
        if (item.process) {
          name.append(Icons.createAppIconSlot({
            size: 16,
            category: item.process.category || '',
            name: item.process.name || item.label || '',
            riskLevel: item.process.riskLevel || 'L0',
            iconKey: item.process.iconKey || null
          }));
        } else {
          const cmdGlyph = item.icon || (item.kind === '页面' ? 'overview' : 'locate');
          name.append(Icons.createSvg(cmdGlyph, { size: 14, cls: 'cs-icon-muted' }));
        }
      }
      name.append(label('cmd-name-text', item.label));
      const hint = label('cmd-key mono', item.key || '');
      if (!item.process) return row.replaceChildren(type, name, hint);
      row.dataset.process = item.group ? 'group' : 'instance';
      row.title = item.label + (item.group ? ' · 查看同名实例' : '') + ' · 内存为私有工作集' + (visited ? ' · 已查看' : '');
      const statsEl = label('cmd-stats mono', item.stats);
      if (visited) statsEl.append(label('cmd-visited-tag', '已看'));
      row.replaceChildren(type, name, statsEl, hint);
    }

    key(event) {
      if (this.composing || event.isComposing || event.keyCode === 229) return;
      if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        this.close();
      } else if (this.group && event.key === 'Backspace' && !this.input.value) {
        event.preventDefault();
        if (!event.repeat) this.returnToResults();
      } else if (this.group && (event.key === 'PageUp' || event.key === 'PageDown')) {
        event.preventDefault();
        this.turnPage(event.key === 'PageDown' ? 1 : -1);
      } else if ((event.key === 'Home' || event.key === 'End') && !this.input.value && this.matches.length) {
        event.preventDefault();
        this.highlight(event.key === 'Home' ? 0 : this.matches.length - 1);
      } else if (event.key === 'Enter') {
        if (event.repeat) { event.preventDefault(); return; }
        const row = this.results.children[this.active];
        if (row) {
          const item = row.getBoundingClientRect();
          const list = this.results.getBoundingClientRect();
          if (item.bottom <= list.top || item.top >= list.bottom) {
            event.preventDefault();
            this.highlight(this.active);
            return;
          }
        }
        super.key(event);
      } else {
        super.key(event);
      }
    }

    finishClose(animate, notifications) {
      this.cancelSearch();
      super.finishClose(animate, notifications);
      this.clearGroup();
      this.restoredSession = false;
      this._activeSessionId = 0;
      this.syncClearButton();
      this.commands = this.matches = [];
      this.results.replaceChildren();
      this.input.value = '';
      this.composing = false;
    }
  }
  window.CoreSpecQuickFind = QuickFind;
})();
