/* C40 owns modal focus, composition, selection, activation and motion.
 * Add two bounded, read-only searches: process names, then an instance snapshot. */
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

  class QuickFind extends window.LixingComponents.CommandPalette {
    constructor(panel, { commands, search, inspect, replay, formatMemory }) {
      super(panel, { label: '快速定位', emptyText: '没有匹配项。试试 GPU、服务或进程名。' });
      this.destinations = commands;
      this.search = search;
      this.inspect = inspect;
      this.replay = replay;
      this.formatMemory = formatMemory;
      this.status = panel.querySelector('[data-search-status]');
      this.header = panel.querySelector('.cmd-group');
      this.back = panel.querySelector('[data-cmd-back]');
      this.prev = panel.querySelector('[data-cmd-prev]');
      this.next = panel.querySelector('[data-cmd-next]');
      this.prompt = this.input.placeholder;
      this.searchLabel = this.input.getAttribute('aria-label');
      this.generation = 0;
      this.on(this.back, 'click', () => this.returnToResults());
      this.on(this.prev, 'click', () => this.turnPage(-1));
      this.on(this.next, 'click', () => this.turnPage(1));
      this.on(this.input, 'compositionstart', () => this.cancelSearch());
      this.on(this.results, 'pointermove', e => {
        const row = e.target.closest('[data-index]');
        if (row && this.active !== Number(row.dataset.index)) this.highlight(Number(row.dataset.index));
      });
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
      this.cancelSearch();
      if (this.group) return this.showInstances(0);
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

    execute(index) {
      if (!this.opened || this.composing) return;
      const item = this.matches[index];
      if (item?.group) {
        if (!this.replay()) this.openGroup(item.label, index);
        return;
      }
      super.execute(index);
    }

    async openGroup(name, index) {
      this.cancelSearch();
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

    showInstances(page) {
      const { rows, failed } = this.group;
      const filter = this.input.value.trim();
      const pid = /^\d+$/.test(filter) ? Number(filter) : 0;
      const hits = !filter ? rows || [] : (rows || []).filter(row => row.pid === pid || String(row.pid).includes(filter));
      if (pid) {
        const exact = hits.findIndex(row => row.pid === pid);
        if (exact > 0) hits.unshift(...hits.splice(exact, 1));
      }
      const start = page * pageSize;
      const end = Math.min(hits.length, start + pageSize);
      this.group.page = page;
      this.next.hidden = this.prev.hidden = hits.length <= pageSize;
      this.prev.disabled = page === 0;
      this.next.disabled = end >= hits.length;
      this.empty.textContent = !rows ? '正在读取同名实例…' : failed ? '未能读取进程，请返回后重试。'
        : !rows.length ? '这些进程已退出。' : '本次快照中没有匹配的 PID。';
      const count = hits.length ? (start + 1) + '–' + end + ' / ' + hits.length + ' · ' : '';
      this.status.textContent = count + (rows?.length === 512 ? '上限 512 · ' : '') + '条长相对本组各列最大值';
      this.status.title = rows?.length === 512 ? '快照最多收录 512 个实例。可返回上层直查 PID。' : '';
      this.replaceOptions(hits.slice(start, end).map(row => this.processItem(row)), 0, 0);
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
      this.input.value = group.query;
      this.status.textContent = group.summary;
      this.replaceOptions(group.results, group.index, group.scroll);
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

    decorateRow(row, item) {
      if (this.group) {
        const { cpuPct, privateWsMb } = item.process;
        const cpu = cpuText(cpuPct);
        const memory = Number.isFinite(privateWsMb) ? this.formatMemory(privateWsMb) : '—';
        row.dataset.process = 'instance';
        row.setAttribute('aria-label', item.label + '，' + item.key + '，CPU ' + cpu + '，私有工作集 ' + memory);
        row.replaceChildren(label('cmd-pid mono', item.key), this.meter(cpu, cpuPct, this.group.cpuMax),
          this.meter(memory, privateWsMb, this.group.wsMax));
        return;
      }
      const type = label('cmd-kind', item.kind || '命令');
      const name = label('cmd-name', item.label);
      const hint = label('cmd-key mono', item.key || '');
      if (!item.process) return row.replaceChildren(type, name, hint);
      row.dataset.process = item.group ? 'group' : 'instance';
      row.title = item.label + (item.group ? ' · 查看同名实例' : '') + ' · 内存为私有工作集';
      row.replaceChildren(type, name, label('cmd-stats mono', item.stats), hint);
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
      this.commands = this.matches = [];
      this.results.replaceChildren();
      this.input.value = '';
      this.composing = false;
    }
  }
  window.CoreSpecQuickFind = QuickFind;
})();
