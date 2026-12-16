// The live ledger is authoritative. Suspended flags from an earlier process
// frame can refer to an already resumed, exited or replaced instance.
(function () {
  'use strict';

  window.CoreSpecSuspendedList = function ({ portal, invoke, keyOf, publish, afterAction, ledger, replay, toast, resuming }) {
    let panel = null;
    let rows = [];
    let pending = null;
    let problem = '';

    function collect(result) {
      if (!result?.ok) return null;
      const items = Array.isArray(result.data) ? result.data : result.data?.items ?? result.items;
      if (!Array.isArray(items)) return null;
      const unique = new Map();
      for (const item of items) {
        if (item?.alive === false) continue;
        const key = item && keyOf(item);
        if (!key) return null;
        unique.set(key, { ...item, key, createTime: String(item.createTime) });
      }
      return [...unique.values()];
    }

    function ownsFocus() {
      return panel && (panel.el.contains(document.activeElement) || panel.anchor === document.activeElement);
    }

    function render() {
      if (!panel) return;
      const { el, list, all, status, count, retry } = panel;
      const owned = ownsFocus();
      const selected = owned && document.activeElement.dataset.ledgerKey;
      const locked = replay();
      const priorTop = list.scrollTop;
      el.setAttribute('aria-busy', String(Boolean(pending)));
      count.textContent = problem || !rows.length ? '—' : rows.length + ' 项';
      const reserved = new Set(rows.filter(resuming).map(item => item.key));
      status.textContent = problem || pending?.message || (locked ? '回看中，请返回实时页面再恢复。'
        : reserved.size ? '正在等待挂起或恢复结果…' : '');
      retry.hidden = !problem;
      all.hidden = !rows.length || Boolean(problem);
      const disabled = Boolean(pending) || locked;
      all.setAttribute('aria-disabled', String(disabled || reserved.size > 0));
      // Preserve an active button through a slow command. Rebuild only when
      // the list is replaced, not when the same request changes phase.
      if (panel.items !== rows) {
        panel.items = rows;
        list.replaceChildren(...rows.map(item => {
          const row = document.createElement('div');
          row.className = 'ledger-row';
          row.innerHTML = '<div><strong></strong><span class="mono"></span></div>' +
            '<button type="button" class="tool-btn">恢复</button>';
          const name = row.querySelector('strong');
          name.textContent = item.name || '未命名进程';
          name.onmouseenter = () => { if (name.scrollWidth > name.clientWidth) name.title = name.textContent; };
          row.querySelector('.mono').textContent = 'PID ' + item.pid;
          const button = row.querySelector('button');
          button.dataset.ledgerKey = item.key;
          button.addEventListener('click', () => {
            if (el === panel?.el && rows.includes(item)) resume(item);
          });
          return row;
        }));
        list.scrollTop = priorTop;
      }
      for (const b of list.querySelectorAll('button')) {
        b.setAttribute('aria-disabled', String(disabled || reserved.has(b.dataset.ledgerKey)));
        b.toggleAttribute('data-working', b.dataset.ledgerKey === pending?.key);
      }
      if (owned && (!el.contains(document.activeElement) || document.activeElement.hidden)) {
        const button = Array.from(list.querySelectorAll('button')).find(b => b.dataset.ledgerKey === selected);
        (button || (!retry.hidden ? retry : el)).focus({ preventScroll: true });
      }
    }

    async function read(afterWrite = false) {
      const token = pending = { afterWrite, message: afterWrite ? '正在核对剩余项…' : '正在读取挂起清单…' };
      problem = '';
      render();
      const previous = ledger();
      const result = await invoke('process.suspendedLedger');
      if (token !== pending) return;
      pending = null;
      // A control in another surface changed the ledger after this read
      // started. Never resurrect the earlier list.
      if (previous !== ledger()) {
        if (panel) return read();
        rows = [];
        return;
      }
      if (!panel && !afterWrite) { rows = []; return; }
      const fresh = collect(result);
      if (!fresh) {
        rows = [];
        problem = result?.ok ? '无法核实挂起进程的身份，请重新读取。' : result?.message || '挂起清单读取失败。';
        render();
        return;
      }
      rows = fresh;
      const owned = ownsFocus();
      publish(rows);
      if (!rows.length && panel) {
        portal.closeAllPopups({ restoreFocus: false });
        if (owned) document.getElementById('btnFreeze')?.focus({ preventScroll: true });
      } else render();
    }

    async function resume(item) {
      if (!panel || pending || problem || !rows.length) return;
      if (replay()) { render(); return; }
      const affected = item ? [item] : rows;
      if (affected.some(resuming)) return;
      pending = { afterWrite: true, key: item?.key, message: item ? '正在恢复 PID ' + item.pid + '…' : '正在恢复清单中的进程…' };
      render();
      const result = item
        ? await invoke('process.resume', { pid: item.pid, createTime: item.createTime, name: item.name })
        : await invoke('process.resumeAllLedger', undefined, affected);
      toast(result.message || (result.ok ? '已恢复运行' : result.errorCode), result.ok ? 'ok' : 'err');
      afterAction(affected, result, Boolean(item));
      // PARTIAL_RESUME has no stable identity on each returned detail.
      // Never subtract by PID or infer success from a stale table row.
      await read(true);
    }

    function open(anchor) {
      const wrap = document.createElement('div');
      wrap.className = 'ledger-panel';
      wrap.innerHTML = `
        <header><strong><span class="portal-drag-grip" aria-hidden="true">⠿</span>已挂起进程清单</strong><span class="tag info mono">—</span></header>
        <div class="ledger-items"></div>
        <div class="ledger-status" role="status"></div>
        <button type="button" class="tool-btn ledger-retry" hidden>重新读取</button>
        <button type="button" class="tool-btn primary" hidden>全部恢复</button>`;
      const el = portal.openPopover({
        anchorEl: anchor, triggerEl: anchor, toggle: true, preferX: 'right',
        role: 'dialog', ariaLabel: '已挂起进程清单', content: wrap,
        draggable: true, dragHandle: wrap.querySelector('header'),
        onClose() {
          panel = null;
          // A reopen attaches to the existing request. A late reply
          // cannot close an unrelated portal or use its keyboard focus.
          if (!pending) rows = [];
        }
      });
      if (!el) return;
      const find = s => wrap.querySelector(s);
      panel = { el, anchor, list: find('.ledger-items'), status: find('.ledger-status'),
        retry: find('.ledger-retry'), all: find('.primary'), count: find('.tag') };
      panel.retry.onclick = () => { if (panel?.el === el && !pending) read(); };
      panel.all.onclick = () => { if (panel?.el === el) resume(null); };
      if (pending) render();
      else { rows = []; read(); }
    }
    open.sync = render;
    return open;
  };
})();
