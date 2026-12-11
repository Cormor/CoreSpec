/* ==========================================================================
   核鉴 CoreSpec v1.1 — Unified Portal & DataTable Engine
   Exports: window.CoreSpecPortal, window.DataTableController
   Features:
   - Zero-clipping Portal positioning (flip + clamp + dynamic maxWidth/maxHeight)
   - Unified popup lifecycle cleanup & 500ms delayed Portal Tooltips
   - Fixed-layout <colgroup> tables for all 6+1 site tables
   - Column resize with 250ms suppressSortClick lock & dblclick auto-fit
   - Pointer-based column reorder (no HTML5 draggable) with col 0 locked
   - Header right-click menu & searchable keyboard-accessible Column Config Popover
   - 250ms debounced per-table settings persistence
   ========================================================================== */
(function (root) {
  'use strict';

  function clamp(v, min, max) {
    return Math.max(min, Math.min(max, v));
  }

  function escHtml(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  /* ========================================================================
     1. CoreSpecPortal — Zero-Clipping Floating Layer & Tooltip Manager
     ======================================================================== */
  const CoreSpecPortal = (() => {
    let activeFloating = null; // { el, triggerEl, onClose, outsideHandler }
    let tooltipTimer = 0;
    let activeTooltipTarget = null;
    const tooltipRegistry = new WeakMap();
    let globalTooltipBound = false;

    function getPortalRoot() {
      return document.getElementById('floating-portal') || document.body;
    }

    function placeFloatingRect(el, anchorRect, opts = {}) {
      if (!el || !anchorRect) return { x: 0, y: 0, width: 0, height: 0 };

      const rootEl = getPortalRoot();
      if (el.parentNode !== rootEl) {
        rootEl.appendChild(el);
      }

      const mode = opts.mode || 'element';
      const preferY = opts.preferY || 'bottom';
      const preferX = opts.preferX || 'left';
      const offset = typeof opts.offset === 'number' ? opts.offset : 8;
      const pad = typeof opts.pad === 'number' ? opts.pad : 10;

      const vw = window.innerWidth || document.documentElement.clientWidth || 1280;
      const vh = window.innerHeight || document.documentElement.clientHeight || 720;
      const maxW = Math.max(80, vw - 2 * pad);
      const maxH = Math.max(60, vh - 2 * pad);

      const prevVis = el.style.visibility;
      const prevDisp = el.style.display;
      if (getComputedStyle(el).display === 'none') {
        el.style.display = 'block';
      }
      el.style.visibility = 'hidden';
      el.style.left = '0px';
      el.style.top = '0px';
      el.style.maxWidth = `${maxW}px`;
      el.style.maxHeight = `${maxH}px`;

      const rect = el.getBoundingClientRect();
      const w = Math.min(Math.ceil(rect.width), maxW);
      const h = Math.min(Math.ceil(rect.height), maxH);

      const aLeft = typeof anchorRect.left === 'number' ? anchorRect.left : (anchorRect.x || 0);
      const aTop = typeof anchorRect.top === 'number' ? anchorRect.top : (anchorRect.y || 0);
      const aRight = typeof anchorRect.right === 'number' ? anchorRect.right : aLeft;
      const aBottom = typeof anchorRect.bottom === 'number' ? anchorRect.bottom : aTop;

      let x = aLeft;
      let y = aBottom + offset;

      if (mode === 'cursor') {
        const spaceRight = vw - pad - (aLeft + offset);
        const spaceLeft = (aLeft - offset) - pad;
        if (preferX === 'right') {
          x = (w <= spaceLeft || spaceLeft >= spaceRight) ? (aLeft - offset - w) : (aLeft + offset);
        } else {
          x = (w <= spaceRight || spaceRight >= spaceLeft) ? (aLeft + offset) : (aLeft - offset - w);
        }

        const spaceBelow = vh - pad - (aTop + offset);
        const spaceAbove = (aTop - offset) - pad;
        if (preferY === 'top') {
          y = (h <= spaceAbove || spaceAbove >= spaceBelow) ? (aTop - offset - h) : (aTop + offset);
        } else {
          y = (h <= spaceBelow || spaceBelow >= spaceAbove) ? (aTop + offset) : (aTop - offset - h);
        }
      } else {
        const spaceBelow = vh - pad - (aBottom + offset);
        const spaceAbove = (aTop - offset) - pad;
        if (preferY === 'top') {
          y = (h <= spaceAbove || spaceAbove >= spaceBelow) ? (aTop - offset - h) : (aBottom + offset);
        } else {
          y = (h <= spaceBelow || spaceBelow >= spaceAbove) ? (aBottom + offset) : (aTop - offset - h);
        }

        if (preferX === 'right') {
          const rightAlignedX = aRight - w;
          if (rightAlignedX >= pad || (aLeft + w > vw - pad && rightAlignedX > aLeft - (vw - pad - w))) {
            x = rightAlignedX;
          } else {
            x = aLeft;
          }
        } else {
          if (aLeft + w <= vw - pad) {
            x = aLeft;
          } else {
            const rightAlignedX = aRight - w;
            x = rightAlignedX >= pad ? rightAlignedX : aLeft;
          }
        }
      }

      x = clamp(Math.round(x), pad, Math.max(pad, vw - w - pad));
      y = clamp(Math.round(y), pad, Math.max(pad, vh - h - pad));

      el.style.left = `${x}px`;
      el.style.top = `${y}px`;
      el.style.visibility = prevVis || '';
      if (prevDisp === 'none') {
        // Leave visible when explicitly opened via placeFloatingRect
      }

      return { x, y, width: w, height: h };
    }

    function hideTooltip() {
      clearTimeout(tooltipTimer);
      tooltipTimer = 0;
      activeTooltipTarget = null;
      const tip = document.getElementById('portalTooltip');
      if (tip) tip.style.display = 'none';
    }

    function isElementTruncated(el) {
      if (!el || !el.isConnected) return false;
      const rect = el.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) return false;
      return el.scrollWidth > el.clientWidth + 1;
    }

    function isTargetInVisibleScrollport(target) {
      const scrollParent = target.closest?.('.table-scroll');
      if (!scrollParent) return true;
      const sr = scrollParent.getBoundingClientRect();
      const tr = target.getBoundingClientRect();
      if (sr.width <= 0 || sr.height <= 0 || tr.width <= 0 || tr.height <= 0) return false;
      return tr.right > sr.left + 1 && tr.left < sr.right - 1 && tr.bottom > sr.top + 1 && tr.top < sr.bottom - 1;
    }

    function detachTooltip(el) {
      if (!el) return;
      tooltipRegistry.delete(el);
      if (activeTooltipTarget === el) {
        hideTooltip();
      }
    }

    function showTooltipNow(target, spec, clientX, clientY) {
      const tip = document.getElementById('portalTooltip');
      if (!tip || !target || !target.isConnected || target.hidden || target.closest?.('[hidden]')) return;
      if (!isTargetInVisibleScrollport(target)) return;
      if (spec.shouldShow && !spec.shouldShow(target)) return;

      const content = typeof spec.getContent === 'function' ? spec.getContent(target) : spec.text;
      if (!content) return;

      if (typeof content === 'object' && content.html) {
        tip.innerHTML = content.html;
      } else {
        tip.textContent = String(content);
      }

      tip.style.display = 'block';
      const rect = target.getBoundingClientRect();
      const mode = spec.mode || 'element';
      const anchor = mode === 'cursor'
        ? { left: clientX, top: clientY, right: clientX, bottom: clientY, width: 0, height: 0 }
        : rect;

      placeFloatingRect(tip, anchor, {
        mode,
        preferY: spec.preferY || 'bottom',
        preferX: spec.preferX || 'left',
        offset: typeof spec.offset === 'number' ? spec.offset : 8,
        pad: 10
      });
    }

    function bindGlobalTooltipEvents() {
      if (globalTooltipBound) return;
      globalTooltipBound = true;

      document.addEventListener('pointerdown', hideTooltip, true);
      window.addEventListener('blur', hideTooltip);
    }

    function attachTooltip(el, getContent, opts = {}) {
      if (!el) return;
      if (getContent === null || opts === false) {
        detachTooltip(el);
        return;
      }
      bindGlobalTooltipEvents();

      const delayMs = typeof opts.delayMs === 'number' ? opts.delayMs : 500;
      const spec = {
        getContent,
        mode: opts.mode || 'element',
        preferY: opts.preferY || 'bottom',
        preferX: opts.preferX || 'left',
        offset: opts.offset,
        shouldShow: typeof opts.shouldShow === 'function' ? opts.shouldShow : null
      };

      if (tooltipRegistry.has(el)) {
        tooltipRegistry.set(el, spec);
        return;
      }
      tooltipRegistry.set(el, spec);

      let lastX = 0;
      let lastY = 0;

      el.addEventListener('pointerenter', (e) => {
        const curSpec = tooltipRegistry.get(el);
        if (!curSpec) return;
        if (curSpec.shouldShow && !curSpec.shouldShow(el)) {
          if (activeTooltipTarget === el) hideTooltip();
          return;
        }
        lastX = e.clientX;
        lastY = e.clientY;
        clearTimeout(tooltipTimer);
        activeTooltipTarget = el;
        tooltipTimer = setTimeout(() => {
          if (activeTooltipTarget === el) {
            const latestSpec = tooltipRegistry.get(el);
            if (latestSpec) showTooltipNow(el, latestSpec, lastX, lastY);
          }
        }, delayMs);
      });

      el.addEventListener('pointermove', (e) => {
        lastX = e.clientX;
        lastY = e.clientY;
        if (activeTooltipTarget === el) {
          const curSpec = tooltipRegistry.get(el);
          if (curSpec && curSpec.shouldShow && !curSpec.shouldShow(el)) {
            hideTooltip();
          }
        }
      });

      el.addEventListener('pointerleave', () => {
        if (activeTooltipTarget === el) {
          hideTooltip();
        }
      });

      el.addEventListener('focusin', () => {
        const curSpec = tooltipRegistry.get(el);
        if (!curSpec || !el.matches(':focus-visible')) return;
        if (curSpec.shouldShow && !curSpec.shouldShow(el)) return;
        clearTimeout(tooltipTimer);
        activeTooltipTarget = el;
        const r = el.getBoundingClientRect();
        tooltipTimer = setTimeout(() => {
          if (activeTooltipTarget === el) {
            const latestSpec = tooltipRegistry.get(el);
            if (latestSpec) showTooltipNow(el, latestSpec, r.left + r.width / 2, r.bottom);
          }
        }, delayMs);
      });

      el.addEventListener('focusout', () => {
        if (activeTooltipTarget === el) {
          hideTooltip();
        }
      });
    }

    function triggerTooltip(target, spec, clientX, clientY) {
      if (!target || !spec) return;
      bindGlobalTooltipEvents();
      if (spec.shouldShow && !spec.shouldShow(target)) {
        if (activeTooltipTarget) hideTooltip();
        return;
      }
      const delayMs = typeof spec.delayMs === 'number' ? spec.delayMs : 500;
      clearTimeout(tooltipTimer);
      activeTooltipTarget = target;
      tooltipTimer = setTimeout(() => {
        if (activeTooltipTarget === target) {
          showTooltipNow(target, spec, clientX, clientY);
        }
      }, delayMs);
    }

    function cancelTooltip(target) {
      if (!target || activeTooltipTarget === target) {
        hideTooltip();
      }
    }

    function hasOpenPopup() {
      if (activeFloating && activeFloating.el && document.contains(activeFloating.el)) return true;
      if (document.querySelector('.portal-popover, .portal-menu')) return true;
      const openSelect = document.querySelector('.lx-listbox:not([hidden])');
      return Boolean(openSelect);
    }

    function closeAllPopups(opts = {}) {
      hideTooltip();
      const core3dTip = document.getElementById('core3dTooltip');
      if (core3dTip) core3dTip.style.display = 'none';

      if (activeFloating) {
        const closing = activeFloating;
        activeFloating = null;
        if (closing.outsideTimer) {
          clearTimeout(closing.outsideTimer);
        }
        if (closing.outsideHandler) {
          document.removeEventListener('pointerdown', closing.outsideHandler, true);
        }
        if (closing.el && closing.el.parentNode) {
          closing.el.parentNode.removeChild(closing.el);
        }
        if (typeof closing.onClose === 'function') {
          try { closing.onClose(); } catch (_) {}
        }
        if (opts.restoreFocus && closing.triggerEl && typeof closing.triggerEl.focus === 'function' && document.contains(closing.triggerEl)) {
          try { closing.triggerEl.focus({ preventScroll: true }); } catch (_) {}
        }
      }

      document.querySelectorAll('.portal-popover, .portal-menu').forEach(node => {
        if (node.parentNode) node.parentNode.removeChild(node);
      });

      try {
        root.LixingComponents?.closePopups?.(document);
      } catch (_) {}
    }

    function openPopover(opts = {}) {
      const prevTrigger = activeFloating?.triggerEl;
      const sameTrigger = opts.toggle && opts.triggerEl && prevTrigger === opts.triggerEl;
      closeAllPopups({ restoreFocus: false });
      if (sameTrigger) return null;

      const rootEl = getPortalRoot();
      const el = document.createElement('div');
      el.className = opts.className || 'portal-popover';
      el.setAttribute('tabindex', '-1');
      if (opts.role) el.setAttribute('role', opts.role);
      if (opts.ariaLabel) el.setAttribute('aria-label', opts.ariaLabel);

      if (typeof opts.content === 'string') {
        el.innerHTML = opts.content;
      } else if (opts.content instanceof Node) {
        el.appendChild(opts.content);
      }

      rootEl.appendChild(el);

      const anchorRect = opts.anchorRect || (opts.anchorEl ? opts.anchorEl.getBoundingClientRect() : {
        left: 16, top: 48, right: 16, bottom: 48, width: 0, height: 0
      });

      placeFloatingRect(el, anchorRect, {
        mode: opts.mode || 'element',
        preferY: opts.preferY || 'bottom',
        preferX: opts.preferX || 'left',
        offset: typeof opts.offset === 'number' ? opts.offset : 8,
        pad: typeof opts.pad === 'number' ? opts.pad : 10
      });

      const triggerEl = opts.triggerEl || opts.anchorEl || document.activeElement;
      if (triggerEl && triggerEl.hasAttribute?.('aria-expanded')) {
        triggerEl.setAttribute('aria-expanded', 'true');
      }

      const outsideHandler = (e) => {
        if (!activeFloating || activeFloating.el !== el) {
          document.removeEventListener('pointerdown', outsideHandler, true);
          return;
        }
        if (el.contains(e.target)) return;
        if (triggerEl && triggerEl.contains && triggerEl.contains(e.target)) {
          // Let trigger click handle toggle cleanly without flicker
          setTimeout(() => {
            if (activeFloating && activeFloating.el === el) {
              closeAllPopups({ restoreFocus: false });
            }
          }, 0);
          return;
        }
        closeAllPopups({ restoreFocus: false });
      };

      const outsideTimer = setTimeout(() => {
        if (!activeFloating || activeFloating.el !== el) return;
        document.addEventListener('pointerdown', outsideHandler, true);
      }, 0);

      activeFloating = {
        el,
        triggerEl,
        outsideHandler,
        outsideTimer,
        onClose: () => {
          if (triggerEl && triggerEl.hasAttribute?.('aria-expanded')) {
            triggerEl.setAttribute('aria-expanded', 'false');
          }
          if (typeof opts.onClose === 'function') opts.onClose();
        }
      };

      return el;
    }

    function openMenu(opts = {}) {
      const container = document.createElement('div');
      container.setAttribute('role', 'menu');

      const items = opts.items || [];
      const buttons = [];

      items.forEach(item => {
        if (item.info) {
          const infoBox = document.createElement('div');
          infoBox.className = 'portal-menu-info mono';
          infoBox.textContent = item.label || '';
          container.appendChild(infoBox);
          return;
        }
        if (item.separator) {
          const sep = document.createElement('div');
          sep.className = 'portal-menu-sep';
          sep.setAttribute('role', 'separator');
          container.appendChild(sep);
          return;
        }

        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'portal-menu-item';
        btn.setAttribute('role', item.role || 'menuitem');
        if (item.checked !== undefined) {
          btn.setAttribute('aria-checked', String(Boolean(item.checked)));
        }
        if (item.pressed !== undefined) {
          btn.setAttribute('aria-pressed', String(Boolean(item.pressed)));
        }
        if (item.disabled) {
          btn.disabled = true;
          btn.style.opacity = '0.5';
          btn.style.cursor = 'not-allowed';
        }

        const leftSpan = document.createElement('span');
        leftSpan.textContent = item.label || '';
        btn.appendChild(leftSpan);

        if (item.rightText) {
          const rightSpan = document.createElement('span');
          rightSpan.className = 'mono';
          rightSpan.style.fontSize = '11px';
          rightSpan.style.color = 'var(--text-muted)';
          rightSpan.textContent = item.rightText;
          btn.appendChild(rightSpan);
        }

        btn.addEventListener('click', () => {
          if (item.disabled) return;
          const keepOpen = Boolean(item.keepOpen);
          if (!keepOpen) {
            closeAllPopups({ restoreFocus: !item.noRestoreFocus });
          }
          if (typeof item.onClick === 'function') {
            item.onClick(btn);
          }
        });

        container.appendChild(btn);
        if (!item.disabled) buttons.push(btn);
      });

      const el = openPopover({
        ...opts,
        className: opts.className || 'portal-menu',
        content: container
      });

      if (el && buttons.length > 0) {
        el.addEventListener('keydown', (e) => {
          if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const cur = buttons.indexOf(document.activeElement);
            const dir = e.key === 'ArrowDown' ? 1 : -1;
            const next = cur === -1 ? (dir > 0 ? 0 : buttons.length - 1) : (cur + dir + buttons.length) % buttons.length;
            buttons[next].focus();
          }
        });
      }

      return el;
    }

    // Automatic cleanup on window resize or non-popup scroll
    window.addEventListener('resize', () => {
      if (hasOpenPopup()) closeAllPopups({ restoreFocus: false });
      else hideTooltip();
    });

    document.addEventListener('scroll', (e) => {
      const target = e.target;
      if (target && target.closest && target.closest('.portal-popover, .portal-menu, .lx-listbox')) {
        return;
      }
      if (hasOpenPopup()) closeAllPopups({ restoreFocus: false });
      else hideTooltip();
    }, true);

    return {
      getPortalRoot,
      placeFloatingRect,
      attachTooltip,
      detachTooltip,
      triggerTooltip,
      cancelTooltip,
      isElementTruncated,
      hideTooltip,
      hasOpenPopup,
      openPopover,
      openMenu,
      closeAllPopups
    };
  })();

  /* ========================================================================
     2. DataTableController — Unified Resizable / Reorderable / Sortable Engine
     ======================================================================== */
  class DataTableController {
    constructor(opts) {
      this.tableId = opts.tableId;
      this.tableEl = opts.tableEl;
      this.scrollEl = opts.scrollEl;
      this.colGroupEl = opts.colGroupEl || this.tableEl?.querySelector('colgroup');
      this.headRowEl = opts.headRowEl || this.tableEl?.querySelector('thead tr');
      this.columnsDef = opts.columns || [];
      this.presets = opts.presets || [];
      this.defaultSortBy = opts.defaultSortBy || (this.columnsDef[0]?.id || 'name');
      this.defaultSortDesc = opts.defaultSortDesc !== undefined ? Boolean(opts.defaultSortDesc) : true;
      this.onSortChange = opts.onSortChange || (() => {});
      this.onHiddenSortedFallback = opts.onHiddenSortedFallback || null;
      this.onBeforeSort = opts.onBeforeSort || null;
      this.onBeforeAutoFit = opts.onBeforeAutoFit || null;
      this.onLayoutChange = opts.onLayoutChange || (() => {});
      this.onPersist = opts.onPersist || (() => {});

      this.sortBy = this.defaultSortBy;
      this.sortDesc = this.defaultSortDesc;
      this._suppressSortUntil = 0;
      this._persistTimer = 0;
      this._resizeObserver = null;
      this._userCustomizedWidths = false;
      this._lastRenderedWidths = new Map();

      this.columnsById = new Map();
      this.columnsDef.forEach((def, idx) => {
        const minW = Math.max(44, def.minWidth || 44);
        const maxW = Math.min(800, Math.max(minW, def.maxWidth || 800));
        this.columnsById.set(def.id, {
          ...def,
          locked: idx === 0 || Boolean(def.locked),
          visible: idx === 0 ? true : def.defaultVisible !== false,
          widthPx: clamp(def.defaultWidth || 96, minW, maxW),
          minWidth: minW,
          maxWidth: maxW,
          order: idx
        });
      });

      this.orderedIds = this.columnsDef.map(c => c.id);

      if (opts.initialPref) {
        this.applyPref(opts.initialPref, { silent: true });
      }

      this._bindResizeObserver();
      this.renderHeader();
    }

    _bindResizeObserver() {
      if (!this.scrollEl || typeof ResizeObserver !== 'function') return;
      this._resizeObserver = new ResizeObserver(() => {
        this.applyColWidths();
      });
      this._resizeObserver.observe(this.scrollEl);
    }

    getPrimaryId() {
      return this.columnsDef[0]?.id || this.orderedIds[0];
    }

    getColumn(colId) {
      return this.columnsById.get(colId) || null;
    }

    isColumnVisible(colId) {
      const col = this.columnsById.get(colId);
      return Boolean(col && (col.visible || col.locked));
    }

    _getContainerWidth() {
      if (!this.scrollEl) return 0;
      const rect = this.scrollEl.getBoundingClientRect();
      if (!rect || rect.width <= 0) return 0;
      const cs = getComputedStyle(this.scrollEl);
      const borderX = (parseFloat(cs.borderLeftWidth) || 0) + (parseFloat(cs.borderRightWidth) || 0);
      const vScrollW = Math.max(0, Math.round(this.scrollEl.offsetWidth - this.scrollEl.clientWidth - borderX));
      return Math.max(0, Math.floor(rect.width - borderX - vScrollW));
    }

    _findFallbackSortColumn(excludeId = null) {
      const defCol = this.columnsById.get(this.defaultSortBy);
      if (defCol && defCol.id !== excludeId && (defCol.visible || defCol.locked) && defCol.sortable !== false) {
        return defCol;
      }
      const vis = this.getVisibleColumns();
      for (const c of vis) {
        if (c.id !== excludeId && c.sortable !== false) return c;
      }
      return this.columnsById.get(this.getPrimaryId()) || null;
    }

    getAllColumnsOrdered() {
      return this.orderedIds.map(id => this.columnsById.get(id)).filter(Boolean);
    }

    getVisibleColumns() {
      return this.getAllColumnsOrdered().filter(c => c.visible || c.locked);
    }

    getPref() {
      return {
        sortBy: this.sortBy,
        sortDesc: this.sortDesc,
        widthsCustomized: Boolean(this._userCustomizedWidths),
        columns: this.orderedIds.map((id, idx) => {
          const c = this.columnsById.get(id);
          return {
            id: c.id,
            visible: c.locked ? true : Boolean(c.visible),
            widthPx: clamp(Math.round(c.widthPx), c.minWidth, c.maxWidth),
            order: idx
          };
        })
      };
    }

    applyPref(pref, opts = {}) {
      if (!pref || typeof pref !== 'object') return;
      const primaryId = this.getPrimaryId();

      if (typeof pref.sortBy === 'string' && this.columnsById.has(pref.sortBy)) {
        this.sortBy = pref.sortBy;
      }
      if (typeof pref.sortDesc === 'boolean') {
        this.sortDesc = pref.sortDesc;
      }

      if (Array.isArray(pref.columns) && pref.columns.length > 0) {
        const prefMap = new Map();
        pref.columns.forEach((cp, i) => {
          if (!cp || !this.columnsById.has(cp.id)) return;
          prefMap.set(cp.id, {
            visible: cp.id === primaryId ? true : Boolean(cp.visible),
            widthPx: typeof cp.widthPx === 'number' ? cp.widthPx : undefined,
            order: typeof cp.order === 'number' ? cp.order : i
          });
        });

        let customWidth = false;
        for (const [id, col] of this.columnsById.entries()) {
          const p = prefMap.get(id);
          if (p) {
            col.visible = col.locked ? true : p.visible;
            if (p.widthPx !== undefined) {
              const clampedW = clamp(Math.round(p.widthPx), col.minWidth, col.maxWidth);
              col.widthPx = clampedW;
              const def = this.columnsDef.find(d => d.id === id);
              if (def && clampedW !== clamp(def.defaultWidth || 96, col.minWidth, col.maxWidth)) {
                customWidth = true;
              }
            }
            col.order = id === primaryId ? -1 : p.order;
          } else {
            col.order = id === primaryId ? -1 : 10000 + this.columnsDef.findIndex(d => d.id === id);
          }
        }
        this._userCustomizedWidths = typeof pref.widthsCustomized === 'boolean'
          ? pref.widthsCustomized
          : customWidth;

        const sorted = Array.from(this.columnsById.values()).sort((a, b) => a.order - b.order);
        this.orderedIds = sorted.map(c => c.id);
        this._normalizePrimaryFirst();
      } else if (typeof pref.widthsCustomized === 'boolean') {
        this._userCustomizedWidths = pref.widthsCustomized;
      }

      let sortFellBack = false;
      const activeSortCol = this.columnsById.get(this.sortBy);
      if (!activeSortCol || (!activeSortCol.visible && !activeSortCol.locked) || activeSortCol.sortable === false) {
        const fb = this._findFallbackSortColumn(null);
        if (fb && fb.id !== this.sortBy) {
          this.sortBy = fb.id;
          this.sortDesc = fb.defaultSortDesc !== undefined ? Boolean(fb.defaultSortDesc) : this.defaultSortDesc;
          sortFellBack = true;
        }
      }

      this.renderHeader();
      if (!opts.silent) {
        this.onLayoutChange(this);
        if (sortFellBack) {
          const fbCol = this.columnsById.get(this.sortBy);
          this.onSortChange(this.sortBy, this.sortDesc, fbCol, { reason: 'hidden_sorted_column' });
        }
      }
    }

    _normalizePrimaryFirst() {
      const primaryId = this.getPrimaryId();
      const idx = this.orderedIds.indexOf(primaryId);
      if (idx > 0) {
        this.orderedIds.splice(idx, 1);
        this.orderedIds.unshift(primaryId);
      }
      const primaryCol = this.columnsById.get(primaryId);
      if (primaryCol) primaryCol.visible = true;
    }

    schedulePersist() {
      clearTimeout(this._persistTimer);
      this._persistTimer = setTimeout(() => {
        this.flushPersist();
      }, 250);
    }

    flushPersist() {
      clearTimeout(this._persistTimer);
      this._persistTimer = 0;
      const pref = this.getPref();
      this.onPersist(this.tableId, pref);
      return pref;
    }

    setSortState(sortBy, sortDesc, opts = {}) {
      if (!this.columnsById.has(sortBy)) return;
      this.sortBy = sortBy;
      this.sortDesc = Boolean(sortDesc);
      this.updateSortIndicators();
      if (opts.persist) this.schedulePersist();
    }

    sortByColumn(colId, thEl = null, forceDesc = null) {
      const col = this.columnsById.get(colId);
      if (!col || col.sortable === false) return false;

      if (this.onBeforeSort) {
        const anchorEl = thEl || this.headRowEl?.querySelector(`th[data-col-id="${colId}"]`);
        const allowed = this.onBeforeSort(colId, anchorEl, this);
        if (allowed === false) return false;
      }

      if (typeof forceDesc === 'boolean') {
        this.sortBy = colId;
        this.sortDesc = forceDesc;
      } else if (this.sortBy === colId) {
        this.sortDesc = !this.sortDesc;
      } else {
        this.sortBy = colId;
        this.sortDesc = col.defaultSortDesc !== undefined ? Boolean(col.defaultSortDesc) : true;
      }

      this.updateSortIndicators();
      this.onSortChange(this.sortBy, this.sortDesc, col);
      this.schedulePersist();
      return true;
    }

    setColumnWidth(colId, widthPx, opts = {}) {
      const col = this.columnsById.get(colId);
      if (!col) return;
      if (!opts.skipFreeze) {
        this._freezeRenderedWidths();
      }
      col.widthPx = clamp(Math.round(widthPx), col.minWidth, col.maxWidth);
      this._userCustomizedWidths = true;
      this.applyColWidths();
      if (!opts.skipPersist) this.schedulePersist();
    }

    setColumnVisible(colId, visible, opts = {}) {
      const col = this.columnsById.get(colId);
      if (!col || col.locked) return false;
      const next = Boolean(visible);
      if (col.visible === next) return false;
      col.visible = next;

      let sortChanged = false;
      const prevSortBy = this.sortBy;
      if (!next && this.sortBy === colId) {
        const fb = this._findFallbackSortColumn(colId);
        if (fb && fb.id !== this.sortBy) {
          this.sortBy = fb.id;
          this.sortDesc = fb.defaultSortDesc !== undefined ? Boolean(fb.defaultSortDesc) : this.defaultSortDesc;
          sortChanged = true;
        }
      }

      this.renderHeader();
      this.onLayoutChange(this);
      if (sortChanged) {
        const fbCol = this.columnsById.get(this.sortBy);
        this.onSortChange(this.sortBy, this.sortDesc, fbCol, {
          reason: 'hidden_sorted_column',
          previousSortBy: prevSortBy
        });
        if (typeof this.onHiddenSortedFallback === 'function') {
          this.onHiddenSortedFallback(this.sortBy, this.sortDesc, fbCol, prevSortBy);
        }
      }
      if (!opts.skipPersist) this.schedulePersist();
      return true;
    }

    setColumnHidden(colId, hidden = true, opts = {}) {
      return this.setColumnVisible(colId, !Boolean(hidden), opts);
    }

    moveColumn(colId, targetIndex, opts = {}) {
      const primaryId = this.getPrimaryId();
      if (colId === primaryId) return false;
      const fromIdx = this.orderedIds.indexOf(colId);
      if (fromIdx <= 0) return false;
      const clampedTarget = clamp(targetIndex, 1, this.orderedIds.length - 1);
      if (clampedTarget === fromIdx) return false;

      this.orderedIds.splice(fromIdx, 1);
      this.orderedIds.splice(clampedTarget, 0, colId);
      this._normalizePrimaryFirst();

      this.renderHeader();
      this.onLayoutChange(this);
      if (!opts.skipPersist) this.schedulePersist();
      return true;
    }

    moveColumnInVisible(colId, delta, opts = {}) {
      const primaryId = this.getPrimaryId();
      if (colId === primaryId) return false;
      const visIds = this.getVisibleColumns().map(c => c.id);
      const visIdx = visIds.indexOf(colId);
      if (visIdx <= 0) return false;

      const targetVisIdx = clamp(visIdx + delta, 1, visIds.length - 1);
      if (targetVisIdx === visIdx) return false;

      const neighborId = visIds[targetVisIdx];
      const fullTargetIdx = this.orderedIds.indexOf(neighborId);
      return this.moveColumn(colId, fullTargetIdx, opts);
    }

    applyPreset(presetId) {
      const preset = this.presets.find(p => p.id === presetId);
      if (!preset) return false;
      const primaryId = this.getPrimaryId();
      const wanted = preset.columns.filter(id => this.columnsById.has(id));
      if (!wanted.includes(primaryId)) wanted.unshift(primaryId);

      const rest = this.orderedIds.filter(id => !wanted.includes(id));
      this.orderedIds = [...wanted, ...rest];
      this._normalizePrimaryFirst();

      for (const [id, col] of this.columnsById.entries()) {
        col.visible = col.locked || wanted.includes(id);
        if (preset.resetWidths) {
          const def = this.columnsDef.find(d => d.id === id);
          if (def) col.widthPx = clamp(def.defaultWidth || 96, col.minWidth, col.maxWidth);
        }
      }
      if (preset.resetWidths) {
        this._userCustomizedWidths = false;
      }

      let sortTriggered = false;
      if (preset.sortBy && this.columnsById.has(preset.sortBy)) {
        this.sortBy = preset.sortBy;
        this.sortDesc = preset.sortDesc !== undefined ? Boolean(preset.sortDesc) : true;
        sortTriggered = true;
      } else {
        const curSortCol = this.columnsById.get(this.sortBy);
        if (!curSortCol || (!curSortCol.visible && !curSortCol.locked) || curSortCol.sortable === false) {
          const fb = this._findFallbackSortColumn(null);
          if (fb && fb.id !== this.sortBy) {
            this.sortBy = fb.id;
            this.sortDesc = fb.defaultSortDesc !== undefined ? Boolean(fb.defaultSortDesc) : this.defaultSortDesc;
            sortTriggered = true;
          }
        }
      }

      this.renderHeader();
      this.onLayoutChange(this);
      if (sortTriggered) {
        this.onSortChange(this.sortBy, this.sortDesc, this.columnsById.get(this.sortBy), { reason: 'preset_sort' });
      }
      this.schedulePersist();
      return true;
    }

    resetToDefaults() {
      this.orderedIds = this.columnsDef.map(c => c.id);
      this.columnsDef.forEach((def, idx) => {
        const col = this.columnsById.get(def.id);
        if (!col) return;
        col.visible = idx === 0 ? true : def.defaultVisible !== false;
        col.widthPx = clamp(def.defaultWidth || 96, col.minWidth, col.maxWidth);
      });
      this._userCustomizedWidths = false;
      this.sortBy = this.defaultSortBy;
      this.sortDesc = this.defaultSortDesc;
      this.renderHeader();
      this.onLayoutChange(this);
      this.onSortChange(this.sortBy, this.sortDesc, this.columnsById.get(this.sortBy));
      this.schedulePersist();
    }

    _freezeRenderedWidths() {
      const containerW = this._getContainerWidth();
      if (containerW <= 0) return;
      const vis = this.getVisibleColumns();
      for (const col of vis) {
        let w = this._lastRenderedWidths.get(col.id);
        if (!Number.isFinite(w) || w <= 0) {
          const th = this.headRowEl?.querySelector(`th[data-col-id="${col.id}"]`);
          w = th ? Math.round(th.getBoundingClientRect().width) : col.widthPx;
        }
        col.widthPx = clamp(Math.round(w), col.minWidth, col.maxWidth);
      }
      this._userCustomizedWidths = true;
    }

    autoFitColumn(colId, opts = {}) {
      const col = this.columnsById.get(colId);
      if (!col || !this.tableEl) return;

      if (!opts.skipFreeze) {
        this._freezeRenderedWidths();
      }

      const visCols = this.getVisibleColumns();
      const colIdx = visCols.findIndex(c => c.id === colId);
      if (colIdx === -1) return;

      const th = this.headRowEl?.querySelector(`th[data-col-id="${colId}"]`) || this.headRowEl?.children[colIdx];
      let maxContentW = 0;

      if (th) {
        const labelEl = th.querySelector('.th-label');
        if (labelEl) {
          const isLast = th.classList.contains('is-last-data-col');
          maxContentW = Math.max(maxContentW, this._measureTextPx(labelEl.textContent || col.label, '700 11.5px "Segoe UI", sans-serif') + (isLast ? 30 : 26));
        }
      }

      if (typeof this.onBeforeAutoFit === 'function' && !opts.skipBeforeAutoFit) {
        this.onBeforeAutoFit(colId, this);
      }

      const tbody = this.tableEl.querySelector('tbody');
      if (tbody) {
        const rows = tbody.rows;
        const limit = Math.min(rows.length, 60);
        for (let i = 0; i < limit; i++) {
          const td = rows[i].cells[colIdx];
          if (!td || td.classList.contains('col-filler') || td.colSpan > 1) continue;
          if (colId === 'spark') {
            maxContentW = Math.max(maxContentW, 76);
            continue;
          }
          const cloneLen = this._measureCellContentPx(td);
          if (cloneLen > maxContentW) maxContentW = cloneLen;
        }
      }

      if (maxContentW > 0) {
        col.widthPx = clamp(Math.ceil(maxContentW), col.minWidth, col.maxWidth);
        this._userCustomizedWidths = true;
        this.applyColWidths();
        if (!opts.skipPersist) this.schedulePersist();
      }
    }

    autoFitAllColumns() {
      this._freezeRenderedWidths();
      if (typeof this.onBeforeAutoFit === 'function') {
        this.onBeforeAutoFit(null, this);
      }
      const vis = this.getVisibleColumns();
      vis.forEach(c => this.autoFitColumn(c.id, { skipPersist: true, skipFreeze: true, skipBeforeAutoFit: true }));
      this.schedulePersist();
    }

    _measureTextPx(text, font) {
      if (!this._measureCtx) {
        const cvs = document.createElement('canvas');
        this._measureCtx = cvs.getContext('2d');
      }
      this._measureCtx.font = font;
      return this._measureCtx.measureText(String(text || '')).width;
    }

    _isElVisible(el) {
      if (!el || el.hidden || el.style.display === 'none') return false;
      if (el.nodeType === 1 && el.isConnected) {
        return getComputedStyle(el).display !== 'none';
      }
      return true;
    }

    _getVisibleText(node) {
      if (!node) return '';
      if (node.nodeType === 3) return node.nodeValue || '';
      if (node.nodeType !== 1 || !this._isElVisible(node)) return '';
      let out = '';
      for (const child of node.childNodes) {
        out += this._getVisibleText(child);
      }
      return out;
    }

    _measureCellContentPx(td) {
      const procCell = td.querySelector('.proc-name-cell');
      if (procCell) {
        const nameMain = procCell.querySelector('.proc-name-main')?.textContent || '';
        const svcEl = procCell.querySelector('.proc-svc-inline');
        const svc = this._isElVisible(svcEl) ? (svcEl.textContent || '') : '';
        const tag = procCell.querySelector('.tag');
        const tagW = this._isElVisible(tag)
          ? (this._measureTextPx(tag.textContent, '700 10.5px "Segoe UI", sans-serif') + 16)
          : 0;
        const textW = this._measureTextPx(nameMain + (svc ? ' ' + svc : ''), '600 12.5px "Segoe UI", sans-serif');
        return 22 + 18 + textW + tagW;
      }

      const meterCell = td.querySelector('.lx-meter-cell');
      if (meterCell) {
        const readout = meterCell.querySelector('.lx-meter-readout');
        const txt = this._getVisibleText(readout || meterCell);
        const glyphEl = meterCell.querySelector('.heat-glyph');
        const iconEl = meterCell.querySelector('.meter-icon-micro');
        const hasIconOrHeat = this._isElVisible(iconEl) || this._isElVisible(glyphEl) || td.hasAttribute('data-heat');
        const font = '600 12px "Cascadia Code", Consolas, monospace';
        return this._measureTextPx(txt, font) + (hasIconOrHeat ? 16 : 0) + 24;
      }

      const btns = Array.from(td.querySelectorAll('button, .tool-btn')).filter(b => this._isElVisible(b));
      if (btns.length > 0) {
        let sumW = 20;
        btns.forEach((btn, idx) => {
          const bw = btn.getBoundingClientRect().width;
          sumW += bw > 0 ? Math.ceil(bw) : (this._measureTextPx(btn.textContent || '', '600 11.5px "Segoe UI", sans-serif') + 18);
          if (idx > 0) sumW += 4;
        });
        return sumW;
      }

      const stackedChildren = Array.from(td.children).filter(el => {
        if (!this._isElVisible(el)) return false;
        const disp = getComputedStyle(el).display;
        return disp === 'block' || disp === 'flex';
      });
      if (stackedChildren.length >= 2) {
        let maxLineW = 0;
        for (const child of stackedChildren) {
          const isMonoChild = child.classList.contains('mono') || Boolean(child.querySelector('.mono'));
          const font = isMonoChild ? '600 11.5px "Cascadia Code", Consolas, monospace' : '600 12.5px "Segoe UI", sans-serif';
          const tag = child.querySelector?.('.tag');
          const tagExtra = this._isElVisible(tag) ? 16 : 0;
          maxLineW = Math.max(maxLineW, this._measureTextPx(this._getVisibleText(child), font) + tagExtra);
        }
        return maxLineW + 24;
      }

      const txt = this._getVisibleText(td);
      const isMono = td.classList.contains('num-col') || td.classList.contains('mono') || td.querySelector('.mono');
      const font = isMono ? '600 12px "Cascadia Code", Consolas, monospace' : '400 12.5px "Segoe UI", sans-serif';
      const tag = td.querySelector('.tag');
      return this._measureTextPx(txt, font) + (this._isElVisible(tag) ? 16 : 0) + 24;
    }

    applyColWidths() {
      if (!this.colGroupEl || !this.tableEl) return;
      const vis = this.getVisibleColumns();
      const baseTotalW = vis.reduce((s, c) => s + Math.round(c.widthPx), 0);
      const containerW = this._getContainerWidth();
      const cols = this.colGroupEl.children;

      let widths;
      if (containerW > 0 && containerW < baseTotalW && !this._userCustomizedWidths) {
        const minTotalW = vis.reduce((s, c) => s + Math.round(c.minWidth), 0);
        if (containerW >= minTotalW) {
          const shrinkNeeded = baseTotalW - containerW;
          const shrinkAvail = baseTotalW - minTotalW;
          const ratio = shrinkAvail > 0 ? Math.min(1, shrinkNeeded / shrinkAvail) : 0;
          let assigned = 0;
          widths = vis.map(c => {
            const w = Math.floor(c.widthPx - (c.widthPx - c.minWidth) * ratio);
            assigned += w;
            return w;
          });
          let rem = containerW - assigned;
          for (let i = 0; i < widths.length && rem > 0; i++) {
            widths[i] += 1;
            rem -= 1;
          }
        } else {
          widths = vis.map(c => Math.round(c.minWidth));
        }
      } else {
        widths = vis.map(c => Math.round(c.widthPx));
      }

      const dataTotalW = widths.reduce((a, b) => a + b, 0);
      const hasXOverflow = containerW > 0 && dataTotalW > containerW;

      this.tableEl.style.setProperty('--table-total-w', hasXOverflow ? `${Math.round(dataTotalW)}px` : '100%');

      for (let i = 0; i < vis.length; i++) {
        const colEl = cols[i];
        const w = widths[i];
        this._lastRenderedWidths.set(vis[i].id, w);
        if (colEl) {
          colEl.style.width = `${w}px`;
        }
      }

      const fillerCol = cols[vis.length];
      if (fillerCol && fillerCol.classList.contains('col-filler')) {
        fillerCol.style.width = hasXOverflow ? '0px' : 'auto';
      }

      if (this.scrollEl) {
        this.scrollEl.dataset.xOverflow = hasXOverflow ? 'true' : 'false';
        if (!hasXOverflow && this.scrollEl.scrollLeft !== 0) {
          this.scrollEl.scrollLeft = 0;
        }
      }
    }

    updateSortIndicators() {
      if (!this.headRowEl) return;
      const ths = this.headRowEl.querySelectorAll('th[data-col-id]');
      ths.forEach(th => {
        const colId = th.dataset.colId;
        const col = this.columnsById.get(colId);
        if (!col) return;
        const isSorted = this.sortBy === colId;
        th.classList.toggle('sorted', isSorted);
        th.setAttribute('aria-sort', isSorted ? (this.sortDesc ? 'descending' : 'ascending') : 'none');
        const labelEl = th.querySelector('.th-label');
        if (labelEl) {
          const arrow = isSorted ? (this.sortDesc ? ' ▼' : ' ▲') : '';
          labelEl.textContent = `${col.label}${arrow}`;
        }
      });
    }

    renderHeader() {
      if (!this.colGroupEl || !this.headRowEl) return;
      const vis = this.getVisibleColumns();

      const colNodes = vis.map(c => {
        const colEl = document.createElement('col');
        colEl.dataset.colId = c.id;
        colEl.style.width = `${c.widthPx}px`;
        return colEl;
      });
      const fillerCol = document.createElement('col');
      fillerCol.className = 'col-filler';
      fillerCol.style.width = '0px';
      colNodes.push(fillerCol);
      this.colGroupEl.replaceChildren(...colNodes);

      const thNodes = vis.map((c, visIdx) => {
        const th = document.createElement('th');
        th.dataset.colId = c.id;
        if (c.sortable !== false) th.dataset.sort = c.id;

        const classes = [];
        if (c.sortable !== false) classes.push('sortable');
        if (c.align === 'right') classes.push('num-col');
        if (this.sortBy === c.id) classes.push('sorted');
        if (visIdx === vis.length - 1) classes.push('is-last-data-col');
        th.className = classes.join(' ');
        th.setAttribute('aria-sort', this.sortBy === c.id ? (this.sortDesc ? 'descending' : 'ascending') : 'none');

        const lbl = document.createElement('span');
        lbl.className = 'th-label';
        const arrow = this.sortBy === c.id ? (this.sortDesc ? ' ▼' : ' ▲') : '';
        lbl.textContent = `${c.label}${arrow}`;
        th.appendChild(lbl);

        const resizer = document.createElement('span');
        resizer.className = 'col-resizer lx-col-resizer';
        resizer.dataset.resizerFor = c.id;
        this._bindResizer(resizer, th, c);
        th.appendChild(resizer);

        this._bindHeaderInteractions(th, c, visIdx);
        return th;
      });
      const fillerTh = document.createElement('th');
      fillerTh.className = 'col-filler';
      fillerTh.setAttribute('aria-hidden', 'true');
      thNodes.push(fillerTh);
      this.headRowEl.replaceChildren(...thNodes);

      this.applyColWidths();
    }

    _bindResizer(resizer, th, col) {
      resizer.addEventListener('pointerdown', (e) => {
        if (e.button !== 0) return;
        e.stopPropagation();
        e.preventDefault();

        this._freezeRenderedWidths();
        const startX = e.clientX;
        const startWidth = col.widthPx;
        resizer.classList.add('resizing');
        resizer.dataset.resizing = 'true';
        try { resizer.setPointerCapture(e.pointerId); } catch (_) {}

        const onMove = (me) => {
          const delta = me.clientX - startX;
          col.widthPx = clamp(Math.round(startWidth + delta), col.minWidth, col.maxWidth);
          this._userCustomizedWidths = true;
          this.applyColWidths();
        };

        const finish = () => {
          resizer.classList.remove('resizing');
          delete resizer.dataset.resizing;
          resizer.removeEventListener('pointermove', onMove);
          resizer.removeEventListener('pointerup', finish);
          resizer.removeEventListener('pointercancel', finish);
          this._suppressSortUntil = performance.now() + 250;
          this.schedulePersist();
        };

        resizer.addEventListener('pointermove', onMove);
        resizer.addEventListener('pointerup', finish);
        resizer.addEventListener('pointercancel', finish);
      });

      resizer.addEventListener('click', (e) => {
        e.stopPropagation();
        e.preventDefault();
        this._suppressSortUntil = performance.now() + 250;
      });

      resizer.addEventListener('dblclick', (e) => {
        e.stopPropagation();
        e.preventDefault();
        this._suppressSortUntil = performance.now() + 250;
        this.autoFitColumn(col.id);
      });
    }

    _bindHeaderInteractions(th, col, visIdx) {
      // Sort on click (guarded by 250ms suppressSortClick lock)
      th.addEventListener('click', (e) => {
        if (e.target.closest('.lx-col-resizer, .col-resizer')) return;
        if (performance.now() < this._suppressSortUntil) return;
        this.sortByColumn(col.id, th);
      });

      // Header right-click context menu
      th.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        e.stopPropagation();
        this.openHeaderContextMenu(col, e.clientX, e.clientY, th);
      });

      // Pointer-based column reorder (NEVER HTML5 draggable="true")
      if (col.locked || visIdx === 0) return;

      th.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || e.target.closest('.lx-col-resizer, .col-resizer')) return;
        const startX = e.clientX;
        const startY = e.clientY;
        let dragging = false;
        let indicator = null;
        let targetInsertIdx = -1;

        const onMove = (me) => {
          const dist = Math.hypot(me.clientX - startX, me.clientY - startY);
          if (!dragging && dist >= 6) {
            dragging = true;
            this._suppressSortUntil = performance.now() + 250;
            th.classList.add('col-dragging');
            try { th.setPointerCapture(e.pointerId); } catch (_) {}

            if (this.scrollEl) {
              indicator = document.createElement('div');
              indicator.className = 'col-drop-indicator lx-col-drop-indicator';
              const theadH = this.headRowEl?.getBoundingClientRect().height || 30;
              indicator.style.top = `${this.scrollEl.scrollTop}px`;
              indicator.style.height = `${theadH}px`;
              this.scrollEl.appendChild(indicator);
            }
          }

          if (!dragging || !this.headRowEl || !this.scrollEl) return;

          const ths = Array.from(this.headRowEl.querySelectorAll('th[data-col-id]'));
          const scrollRect = this.scrollEl.getBoundingClientRect();
          const scrollLeft = this.scrollEl.scrollLeft;

          // Determine insertion gap between visible columns (never before index 0!)
          let bestIdx = 1;
          let bestDist = Infinity;
          let indicatorX = 0;

          for (let i = 1; i < ths.length; i++) {
            const r = ths[i].getBoundingClientRect();
            const dLeft = Math.abs(me.clientX - r.left);
            if (dLeft < bestDist) {
              bestDist = dLeft;
              bestIdx = i;
              indicatorX = (r.left - scrollRect.left) + scrollLeft;
            }
            if (i === ths.length - 1) {
              const dRight = Math.abs(me.clientX - r.right);
              if (dRight < bestDist) {
                bestDist = dRight;
                bestIdx = ths.length;
                indicatorX = (r.right - scrollRect.left) + scrollLeft - 3;
              }
            }
          }

          targetInsertIdx = bestIdx;
          if (indicator) {
            indicator.style.left = `${Math.max(0, Math.round(indicatorX))}px`;
          }
        };

        const cleanup = () => {
          window.removeEventListener('pointermove', onMove);
          window.removeEventListener('pointerup', onUp);
          window.removeEventListener('pointercancel', cleanup);
          th.classList.remove('col-dragging');
          if (indicator && indicator.parentNode) indicator.parentNode.removeChild(indicator);
          if (dragging) {
            this._suppressSortUntil = performance.now() + 250;
          }
        };

        const onUp = () => {
          const didDrag = dragging;
          const insertVisIdx = targetInsertIdx;
          cleanup();
          if (!didDrag || insertVisIdx < 1) return;

          const visIds = this.getVisibleColumns().map(c => c.id);
          const currentVisIdx = visIds.indexOf(col.id);
          if (currentVisIdx <= 0) return;

          let destFullIdx;
          if (insertVisIdx >= visIds.length) {
            const lastVisId = visIds[visIds.length - 1];
            destFullIdx = this.orderedIds.indexOf(lastVisId);
          } else {
            const targetVisId = visIds[insertVisIdx];
            const targetFullIdx = this.orderedIds.indexOf(targetVisId);
            const curFullIdx = this.orderedIds.indexOf(col.id);
            destFullIdx = curFullIdx < targetFullIdx ? targetFullIdx - 1 : targetFullIdx;
          }

          this.moveColumn(col.id, destFullIdx);
        };

        window.addEventListener('pointermove', onMove);
        window.addEventListener('pointerup', onUp);
        window.addEventListener('pointercancel', cleanup);
      });
    }

    openHeaderContextMenu(col, clientX, clientY, thEl) {
      const items = [];
      if (col.sortable !== false) {
        items.push({
          label: `按「${col.label}」升序排列`,
          checked: this.sortBy === col.id && !this.sortDesc,
          onClick: () => this.sortByColumn(col.id, thEl, false)
        });
        items.push({
          label: `按「${col.label}」降序排列`,
          checked: this.sortBy === col.id && this.sortDesc,
          onClick: () => this.sortByColumn(col.id, thEl, true)
        });
        items.push({ separator: true });
      }
      items.push({
        label: '自动适应此列宽',
        onClick: () => this.autoFitColumn(col.id)
      });
      items.push({
        label: '自动适应全部列宽',
        onClick: () => this.autoFitAllColumns()
      });
      items.push({
        label: col.locked ? '固定主列（不可隐藏）' : '隐藏此列',
        disabled: col.locked,
        onClick: () => this.setColumnVisible(col.id, false)
      });
      items.push({ separator: true });
      items.push({
        label: '打开列配置面板...',
        noRestoreFocus: true,
        onClick: () => {
          const targetTh = this.headRowEl?.querySelector(`th[data-col-id="${col.id}"]`) || thEl;
          this.openColumnConfigPopover(targetTh);
        }
      });
      items.push({
        label: '恢复默认列布局',
        onClick: () => this.resetToDefaults()
      });

      CoreSpecPortal.openMenu({
        anchorRect: { left: clientX, top: clientY, right: clientX, bottom: clientY, width: 0, height: 0 },
        mode: 'cursor',
        preferY: 'bottom',
        preferX: 'left',
        offset: 4,
        items,
        triggerEl: thEl
      });
    }

    openColumnConfigPopover(anchorEl) {
      const wrap = document.createElement('div');
      wrap.style.width = '332px';
      wrap.style.display = 'flex';
      wrap.style.flexDirection = 'column';
      wrap.style.gap = '8px';

      const titleBar = document.createElement('div');
      titleBar.style.display = 'flex';
      titleBar.style.alignItems = 'center';
      titleBar.style.justifyContent = 'space-between';
      titleBar.innerHTML = `<strong style="font-size:13px;">列显示与顺序配置</strong><span class="mono" style="font-size:11px;color:var(--text-muted);">${this.getVisibleColumns().length} / ${this.orderedIds.length} 列</span>`;
      wrap.appendChild(titleBar);

      if (this.presets.length > 0) {
        const presetRow = document.createElement('div');
        presetRow.style.display = 'flex';
        presetRow.style.flexWrap = 'wrap';
        presetRow.style.gap = '4px';
        this.presets.forEach(p => {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'pill-chip';
          btn.style.height = '24px';
          btn.style.fontSize = '11px';
          btn.textContent = p.label;
          btn.addEventListener('click', () => {
            this.applyPreset(p.id);
            renderRows();
            updateCount();
          });
          presetRow.appendChild(btn);
        });
        wrap.appendChild(presetRow);
      }

      let query = '';
      if (this.orderedIds.length > 6) {
        const searchInput = document.createElement('input');
        searchInput.type = 'search';
        searchInput.className = 'lx-input search-input col-config-search';
        searchInput.placeholder = '筛选列名或分组...';
        searchInput.addEventListener('input', (e) => {
          query = (e.target.value || '').trim().toLowerCase();
          renderRows();
        });
        wrap.appendChild(searchInput);
        setTimeout(() => searchInput.focus({ preventScroll: true }), 10);
      }

      const listBox = document.createElement('div');
      listBox.style.maxHeight = '290px';
      listBox.style.overflowY = 'auto';
      listBox.style.overflowX = 'hidden';
      listBox.style.display = 'flex';
      listBox.style.flexDirection = 'column';
      listBox.style.gap = '2px';
      listBox.style.paddingRight = '2px';
      wrap.appendChild(listBox);

      const updateCount = () => {
        const cntSpan = titleBar.querySelector('span');
        if (cntSpan) cntSpan.textContent = `${this.getVisibleColumns().length} / ${this.orderedIds.length} 列`;
      };

      const renderRows = (focusRestore = null) => {
        const ordered = this.getAllColumnsOrdered();
        const filtered = ordered.filter(c => {
          if (!query) return true;
          return c.label.toLowerCase().includes(query) ||
            (c.group || '').toLowerCase().includes(query) ||
            c.id.toLowerCase().includes(query);
        });

        listBox.replaceChildren(...filtered.map((col) => {
          const fullIdx = this.orderedIds.indexOf(col.id);
          const row = document.createElement('div');
          row.className = 'portal-check-row';
          row.dataset.colId = col.id;
          row.setAttribute('role', 'checkbox');
          row.setAttribute('tabindex', '0');
          row.setAttribute('aria-checked', String(col.visible || col.locked));
          if (col.locked) row.setAttribute('aria-disabled', 'true');
          row.style.justifyContent = 'space-between';

          const left = document.createElement('div');
          left.style.display = 'flex';
          left.style.alignItems = 'center';
          left.style.gap = '8px';
          left.style.minWidth = '0';
          left.style.flex = '1 1 auto';

          const box = document.createElement('span');
          box.style.width = '15px';
          box.style.height = '15px';
          box.style.borderRadius = '3px';
          box.style.border = `1px solid ${(col.visible || col.locked) ? 'var(--accent-edge)' : 'var(--border-control)'}`;
          box.style.background = (col.visible || col.locked) ? 'var(--choice-fill)' : 'var(--canvas)';
          box.style.color = 'var(--on-choice-fill)';
          box.style.display = 'inline-flex';
          box.style.alignItems = 'center';
          box.style.justifyContent = 'center';
          box.style.fontSize = '11px';
          box.style.flex = 'none';
          box.textContent = (col.visible || col.locked) ? '✓' : '';

          const nameSpan = document.createElement('span');
          nameSpan.style.overflow = 'hidden';
          nameSpan.style.textOverflow = 'ellipsis';
          nameSpan.style.whiteSpace = 'nowrap';
          nameSpan.textContent = col.label;

          left.appendChild(box);
          left.appendChild(nameSpan);

          if (col.group) {
            const grpSpan = document.createElement('span');
            grpSpan.style.fontSize = '10.5px';
            grpSpan.style.color = 'var(--text-muted)';
            grpSpan.style.flexShrink = '0';
            grpSpan.textContent = col.group;
            left.appendChild(grpSpan);
          }

          const ctrl = document.createElement('div');
          ctrl.style.display = 'inline-flex';
          ctrl.style.alignItems = 'center';
          ctrl.style.gap = '3px';
          ctrl.style.flexShrink = '0';

          if (col.locked) {
            const lockTxt = document.createElement('span');
            lockTxt.style.fontSize = '10.5px';
            lockTxt.style.color = 'var(--text-muted)';
            lockTxt.textContent = '固定';
            ctrl.appendChild(lockTxt);
          } else {
            const btnUp = document.createElement('button');
            btnUp.type = 'button';
            btnUp.className = 'tool-btn';
            btnUp.dataset.colAction = 'up';
            btnUp.style.height = '22px';
            btnUp.style.padding = '0 6px';
            btnUp.style.fontSize = '11px';
            btnUp.textContent = '↑';
            btnUp.setAttribute('aria-label', `上移 ${col.label}`);
            btnUp.disabled = fullIdx <= 1;
            btnUp.addEventListener('click', (e) => {
              e.stopPropagation();
              if (this.moveColumn(col.id, fullIdx - 1)) {
                renderRows({ colId: col.id, role: 'up' });
              }
            });

            const btnDown = document.createElement('button');
            btnDown.type = 'button';
            btnDown.className = 'tool-btn';
            btnDown.dataset.colAction = 'down';
            btnDown.style.height = '22px';
            btnDown.style.padding = '0 6px';
            btnDown.style.fontSize = '11px';
            btnDown.textContent = '↓';
            btnDown.setAttribute('aria-label', `下移 ${col.label}`);
            btnDown.disabled = fullIdx >= this.orderedIds.length - 1;
            btnDown.addEventListener('click', (e) => {
              e.stopPropagation();
              if (this.moveColumn(col.id, fullIdx + 1)) {
                renderRows({ colId: col.id, role: 'down' });
              }
            });

            ctrl.appendChild(btnUp);
            ctrl.appendChild(btnDown);
          }

          const toggle = (restoreFocus = false) => {
            if (col.locked) return;
            this.setColumnVisible(col.id, !col.visible);
            renderRows(restoreFocus ? { colId: col.id, role: 'row' } : null);
            updateCount();
          };

          row.addEventListener('click', (e) => {
            if (e.target.closest('button')) return;
            toggle(document.activeElement === row);
          });

          row.addEventListener('keydown', (e) => {
            if (e.key === ' ' || e.key === 'Enter') {
              e.preventDefault();
              e.stopPropagation();
              toggle(true);
            }
          });

          row.appendChild(left);
          row.appendChild(ctrl);
          return row;
        }));

        if (focusRestore && focusRestore.colId) {
          const targetRow = Array.from(listBox.children).find(n => n.dataset?.colId === focusRestore.colId);
          if (targetRow) {
            let focusTarget = targetRow;
            if (focusRestore.role === 'up') {
              const upBtn = targetRow.querySelector('[data-col-action="up"]');
              const downBtn = targetRow.querySelector('[data-col-action="down"]');
              if (upBtn && !upBtn.disabled) focusTarget = upBtn;
              else if (downBtn && !downBtn.disabled) focusTarget = downBtn;
            } else if (focusRestore.role === 'down') {
              const downBtn = targetRow.querySelector('[data-col-action="down"]');
              const upBtn = targetRow.querySelector('[data-col-action="up"]');
              if (downBtn && !downBtn.disabled) focusTarget = downBtn;
              else if (upBtn && !upBtn.disabled) focusTarget = upBtn;
            }
            if (typeof focusTarget.focus === 'function') {
              focusTarget.focus({ preventScroll: true });
            }
          }
        }
      };

      renderRows();

      const footer = document.createElement('div');
      footer.style.display = 'flex';
      footer.style.justifyContent = 'space-between';
      footer.style.gap = '8px';
      footer.style.paddingTop = '6px';
      footer.style.borderTop = '1px solid var(--border)';

      const btnAutoFit = document.createElement('button');
      btnAutoFit.type = 'button';
      btnAutoFit.className = 'tool-btn';
      btnAutoFit.style.height = '26px';
      btnAutoFit.textContent = '自动适应列宽';
      btnAutoFit.addEventListener('click', () => this.autoFitAllColumns());

      const btnReset = document.createElement('button');
      btnReset.type = 'button';
      btnReset.className = 'tool-btn';
      btnReset.style.height = '26px';
      btnReset.textContent = '恢复默认';
      btnReset.addEventListener('click', () => {
        this.resetToDefaults();
        renderRows();
        updateCount();
      });

      footer.appendChild(btnAutoFit);
      footer.appendChild(btnReset);
      wrap.appendChild(footer);

      CoreSpecPortal.openPopover({
        anchorEl,
        triggerEl: anchorEl,
        toggle: true,
        preferY: 'bottom',
        preferX: 'right',
        offset: 8,
        pad: 10,
        ariaLabel: '列配置',
        content: wrap
      });
    }
  }

  root.CoreSpecPortal = CoreSpecPortal;
  root.DataTableController = DataTableController;
})(window);
