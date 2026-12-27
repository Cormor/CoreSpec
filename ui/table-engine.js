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
      if (rect.width <= 0 || rect.height <= 0 || !el.clientWidth) return false;
      if (el.scrollWidth > el.clientWidth) return true;
      // These two DOM widths round to integers. A 42.19px reading in a
      // 42px cell still paints an ellipsis. Measure only hovered leaf text.
      if (el.childElementCount || !el.firstChild) return false;
      const style = getComputedStyle(el);
      if (style.textOverflow !== 'ellipsis') return false;
      const available = rect.width - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight)
        - parseFloat(style.borderLeftWidth) - parseFloat(style.borderRightWidth);
      const text = document.createRange();
      text.selectNodeContents(el);
      return Array.from(text.getClientRects()).some(run => run.width > available);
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

    function hasPortalPopup() {
      if (activeFloating && activeFloating.el && document.contains(activeFloating.el)) return true;
      if (document.querySelector('.portal-popover, .portal-menu')) return true;
      const openSelect = document.querySelector('.lx-listbox:not([hidden])');
      return Boolean(openSelect);
    }

    function hasOpenPopup() {
      return hasPortalPopup() || Boolean(document.querySelector('.lx-popover:not([hidden])'));
    }

    function visibleTrigger(target) {
      if (!target?.isConnected || target.disabled || target.closest('[inert], [hidden]')) return false;
      const rect = target.getBoundingClientRect();
      if (!rect.width || !rect.height || rect.bottom <= 0 || rect.right <= 0 ||
          rect.top >= window.innerHeight || rect.left >= window.innerWidth) return false;
      return target.checkVisibility?.({ checkOpacity: true, checkVisibilityCSS: true }) ??
        getComputedStyle(target).visibility === 'visible';
    }

    function focusTrigger(target) {
      if (!visibleTrigger(target)) return;
      try { target.focus({ preventScroll: true }); } catch (_) {}
    }

    // Capture only the trigger and its row identity, never the popup or its actions.
    function deferredTriggerFocus(target) {
      const key = target.closest('tr')?.dataset.key;
      return () => {
        if (target.closest('tr')?.dataset.key === key) focusTrigger(target);
      };
    }

    // Retire the same measured surface, not a second live popup. New opens,
    // reduced motion and suspension must never wait for an animation callback.
    let departing = null;
    function retirePopover(el, immediate) {
      if (!el?.isConnected) return;
      if (immediate || document.hidden || !el.getAnimations) {
        el.remove();
        return;
      }
      el.inert = true;
      el.setAttribute('aria-hidden', 'true');
      el.removeAttribute('id');
      el.querySelectorAll('[id]').forEach(node => node.removeAttribute('id'));
      el.classList.add('portal-retiring');
      el.classList.remove('portal-menu', 'portal-popover', 'is-present');
      const moving = el.getAnimations().filter(t => t.transitionProperty === 'opacity' || t.transitionProperty === 'translate');
      if (!moving.length) {
        el.remove();
        return;
      }
      departing = el;
      Promise.allSettled(moving.map(t => t.finished)).then(() => {
        if (departing === el) departing = null;
        el.remove();
      });
    }

    function closeAllPopups(opts = {}) {
      let deferredFocus;
      departing?.remove();
      departing = null;
      hideTooltip();
      const core3dTip = document.getElementById('core3dTooltip');
      if (core3dTip) core3dTip.style.display = 'none';

      if (activeFloating) {
        const closing = activeFloating;
        if (opts.deferFocus && closing.triggerEl && closing.el.contains(document.activeElement)) {
          deferredFocus = deferredTriggerFocus(closing.triggerEl);
        }
        activeFloating = null;
        reserveToastLane(null);
        if (closing.dragCtrl) {
          try { closing.dragCtrl.destroy(); } catch (_) {}
        }
        if (closing.outsideTimer) {
          clearTimeout(closing.outsideTimer);
        }
        if (closing.outsideHandler) {
          document.removeEventListener('pointerdown', closing.outsideHandler, true);
        }
        retirePopover(closing.el, opts.immediate || opts.deferFocus);
        if (typeof closing.onClose === 'function') {
          try { closing.onClose(); } catch (_) {}
        }
        if (opts.restoreFocus) focusTrigger(closing.triggerEl);
      }

      document.querySelectorAll('.portal-popover, .portal-menu').forEach(node => {
        if (node.parentNode) node.parentNode.removeChild(node);
      });

      try {
        root.LixingComponents?.closePopups?.(document);
      } catch (_) {}
      return deferredFocus;
    }

    // The portal lives after the entire workspace in DOM order. A non-modal
    // panel must instead behave as if it immediately followed its trigger.
    function enterPanel(el, readFirst) {
      const stops = () => [...el.querySelectorAll('button,input,select,textarea,a[href],[tabindex]')]
        .filter(node => node.tabIndex >= 0 && !node.matches(':disabled') && !node.closest('[inert],[hidden]') &&
          node.getClientRects().length && getComputedStyle(node).visibility === 'visible');
      el.addEventListener('focusout', e => {
        const next = e.relatedTarget;
        if (activeFloating?.el === el && next && next !== activeFloating.triggerEl && !el.contains(next))
          closeAllPopups({ restoreFocus: false });
      });
      el.addEventListener('keydown', e => {
        if (e.key !== 'Tab' || e.defaultPrevented || e.isComposing || e.ctrlKey || e.altKey || e.metaKey ||
            activeFloating?.el !== el) return;
        // Refresh the boundary after an async read or a change in permissions.
        const items = stops();
        if (e.shiftKey) {
          if (e.target !== el && e.target !== items[0]) return;
          e.preventDefault(); // Shift+Tab lands on the trigger, not the one before it.
        } else if (items.length && e.target !== items[items.length - 1]) return;
        closeAllPopups({ restoreFocus: true });
        // Forward Tab continues natively from the restored trigger.
      });
      const first = !readFirst && stops()[0];
      (first || el).focus({ preventScroll: true });
    }

    function reserveToastLane(popup) {
      const host = document.getElementById('toastStack');
      if (!host) return;
      if (!popup) {
        delete host.dataset.lane;
        host.style.removeProperty('--toast-lane');
        return;
      }
      // Use the placed rect, not the trigger: a header menu can flip sides.
      const left = popup.x, right = window.innerWidth - popup.x - popup.width;
      host.dataset.lane = left > right ? 'left' : 'right';
      host.style.setProperty('--toast-lane', Math.max(left, right) + 'px');
    }

    const DRAG_IGNORE_SELECTOR = 'button, input, select, textarea, a, [role="button"], [role="checkbox"], [role="switch"]';

    function makeDraggable(panelEl, handleEl, opts = {}) {
      if (!panelEl || !handleEl) {
        return { clamp() { return null; }, reset() {}, destroy() {} };
      }

      const isDialog = Boolean(opts.isDialog);
      const pad = typeof opts.pad === 'number' ? opts.pad : 8;
      const onMove = typeof opts.onMove === 'function' ? opts.onMove : null;
      const onReset = typeof opts.onReset === 'function' ? opts.onReset : null;

      handleEl.classList.add('portal-drag-handle');
      handleEl.title = handleEl.title || '按住拖动移动，双击复位';

      let activePointerId = null;
      let startX = 0;
      let startY = 0;
      let origLeft = 0;
      let origTop = 0;
      let panelWidth = 0;
      let panelHeight = 0;
      let dialogDetached = false;

      const isIgnoredTarget = (target) => Boolean(target && target.closest && target.closest(DRAG_IGNORE_SELECTOR));

      const applyPosition = (x, y, width, height) => {
        if (isDialog && !dialogDetached) {
          panelEl.style.margin = '0';
          panelEl.style.inset = 'auto';
          panelEl.style.right = 'auto';
          panelEl.style.bottom = 'auto';
          dialogDetached = true;
        }
        panelEl.style.left = `${x}px`;
        panelEl.style.top = `${y}px`;
        panelEl.dataset.portalDragged = 'true';
        const rect = { x, y, width, height };
        if (onMove) onMove(rect);
        return rect;
      };

      const onPointerMove = (e) => {
        if (e.pointerId !== activePointerId) return;
        const vw = window.innerWidth || document.documentElement.clientWidth || 1280;
        const vh = window.innerHeight || document.documentElement.clientHeight || 720;
        const maxX = Math.max(pad, vw - panelWidth - pad);
        const maxY = Math.max(pad, vh - panelHeight - pad);
        const x = clamp(Math.round(origLeft + (e.clientX - startX)), pad, maxX);
        const y = clamp(Math.round(origTop + (e.clientY - startY)), pad, maxY);
        applyPosition(x, y, panelWidth, panelHeight);
      };

      const finishDrag = (e) => {
        if (e && e.type !== 'blur' && e.pointerId !== activePointerId) return;
        const pid = activePointerId;
        activePointerId = null;
        window.removeEventListener('pointermove', onPointerMove);
        window.removeEventListener('pointerup', finishDrag);
        window.removeEventListener('pointercancel', finishDrag);
        window.removeEventListener('blur', finishDrag);
        handleEl.removeEventListener('lostpointercapture', finishDrag);
        panelEl.classList.remove('is-dragging');
        if (pid !== null) {
          try {
            if (handleEl.hasPointerCapture?.(pid)) handleEl.releasePointerCapture(pid);
          } catch (_) {}
        }
      };

      const onPointerDown = (e) => {
        if (e.button !== 0 || isIgnoredTarget(e.target)) return;
        e.preventDefault();
        try { handleEl.setPointerCapture?.(e.pointerId); } catch (_) {}

        const rect = panelEl.getBoundingClientRect();
        activePointerId = e.pointerId;
        startX = e.clientX;
        startY = e.clientY;
        origLeft = rect.left;
        origTop = rect.top;
        panelWidth = rect.width;
        panelHeight = rect.height;

        panelEl.classList.add('is-dragging');
        window.addEventListener('pointermove', onPointerMove);
        window.addEventListener('pointerup', finishDrag);
        window.addEventListener('pointercancel', finishDrag);
        window.addEventListener('blur', finishDrag);
        handleEl.addEventListener('lostpointercapture', finishDrag);
      };

      const clampToViewport = () => {
        if (!panelEl.isConnected) return null;
        if (isDialog && panelEl.dataset.portalDragged !== 'true') return null;
        const rect = panelEl.getBoundingClientRect();
        if (rect.width <= 0 || rect.height <= 0) return null;
        const vw = window.innerWidth || document.documentElement.clientWidth || 1280;
        const vh = window.innerHeight || document.documentElement.clientHeight || 720;
        const maxX = Math.max(pad, vw - rect.width - pad);
        const maxY = Math.max(pad, vh - rect.height - pad);
        const x = clamp(Math.round(rect.left), pad, maxX);
        const y = clamp(Math.round(rect.top), pad, maxY);
        panelEl.style.left = `${x}px`;
        panelEl.style.top = `${y}px`;
        const nextRect = { x, y, width: rect.width, height: rect.height };
        if (onMove) onMove(nextRect);
        return nextRect;
      };

      const reset = () => {
        finishDrag(null);
        delete panelEl.dataset.portalDragged;
        dialogDetached = false;
        if (isDialog) {
          panelEl.style.removeProperty('left');
          panelEl.style.removeProperty('top');
          panelEl.style.removeProperty('right');
          panelEl.style.removeProperty('bottom');
          panelEl.style.removeProperty('margin');
          panelEl.style.removeProperty('inset');
        }
        if (onReset) onReset();
      };

      const onDblClick = (e) => {
        if (isIgnoredTarget(e.target)) return;
        reset();
      };

      const destroy = () => {
        finishDrag(null);
        handleEl.removeEventListener('pointerdown', onPointerDown);
        handleEl.removeEventListener('dblclick', onDblClick);
      };

      handleEl.addEventListener('pointerdown', onPointerDown);
      handleEl.addEventListener('dblclick', onDblClick);

      return { clamp: clampToViewport, reset, destroy };
    }

    function openPopover(opts = {}) {
      const prevTrigger = activeFloating?.triggerEl;
      const sameTrigger = opts.toggle && opts.triggerEl && prevTrigger === opts.triggerEl;
      closeAllPopups({ restoreFocus: false, immediate: !sameTrigger });
      if (sameTrigger) return null;

      const rootEl = getPortalRoot();
      const el = document.createElement('div');
      el.className = opts.className || 'portal-popover';
      el.classList.add('portal-layer');
      el.setAttribute('tabindex', '-1');
      const { role = 'dialog' } = opts;
      if (role) el.setAttribute('role', role);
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

      const placed = placeFloatingRect(el, anchorRect, {
        mode: opts.mode || 'element',
        preferY: opts.preferY || 'bottom',
        preferX: opts.preferX || 'left',
        offset: typeof opts.offset === 'number' ? opts.offset : 8,
        pad: typeof opts.pad === 'number' ? opts.pad : 10
      });

      reserveToastLane(placed);
      if (placed.y < (anchorRect.top ?? anchorRect.y)) el.style.setProperty('--portal-rise', '5px');
      el.classList.add('is-present');
      const triggerEl = opts.triggerEl || opts.anchorEl || document.activeElement;
      if (triggerEl && triggerEl.hasAttribute?.('aria-expanded')) {
        triggerEl.setAttribute('aria-expanded', 'true');
      }

      const ownsDialog = role === 'dialog' && triggerEl?.getAttribute?.('aria-haspopup') === 'dialog' &&
        !triggerEl.hasAttribute('aria-controls');
      if (ownsDialog) {
        el.id = 'portal-active-dialog';
        triggerEl.setAttribute('aria-controls', el.id);
      }

      let dragCtrl = null;
      if (opts.draggable) {
        let handle = null;
        if (opts.dragHandle instanceof Element) {
          handle = opts.dragHandle;
        } else if (typeof opts.dragHandle === 'string') {
          handle = el.querySelector(opts.dragHandle);
        } else {
          handle = el.querySelector('.portal-drag-handle, header, .col-config-title')
            || (opts.content instanceof Element ? opts.content.firstElementChild : el.firstElementChild);
        }
        if (handle) {
          dragCtrl = makeDraggable(el, handle, {
            pad: typeof opts.pad === 'number' ? opts.pad : 8,
            onMove: (rect) => reserveToastLane(rect),
            onReset: () => {
              const freshAnchor = opts.anchorEl?.isConnected
                ? opts.anchorEl.getBoundingClientRect()
                : anchorRect;
              const p = placeFloatingRect(el, freshAnchor, {
                mode: opts.mode || 'element',
                preferY: opts.preferY || 'bottom',
                preferX: opts.preferX || 'left',
                offset: typeof opts.offset === 'number' ? opts.offset : 8,
                pad: typeof opts.pad === 'number' ? opts.pad : 10
              });
              reserveToastLane(p);
            }
          });
        }
      }

      const outsideHandler = (e) => {
        if (!activeFloating || activeFloating.el !== el) {
          document.removeEventListener('pointerdown', outsideHandler, true);
          return;
        }
        if (el.contains(e.target)) return;
        if (triggerEl && triggerEl.contains && triggerEl.contains(e.target)) {
          // The click handles toggling. A timer can run between press and
          // release and turn an intended close into a second open.
          if (opts.toggle) return;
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
        triggerRect: triggerEl?.getBoundingClientRect?.(),
        outsideHandler,
        outsideTimer,
        draggable: Boolean(opts.draggable),
        dragCtrl,
        onClose: () => {
          if (triggerEl && triggerEl.hasAttribute?.('aria-expanded')) {
            triggerEl.setAttribute('aria-expanded', 'false');
          }
          if (ownsDialog && triggerEl.getAttribute('aria-controls') === 'portal-active-dialog')
            triggerEl.removeAttribute('aria-controls');
          if (typeof opts.onClose === 'function') opts.onClose();
        }
      };

      if (role === 'dialog') enterPanel(el, opts.readFirst);
      return el;
    }

    function openMenu(opts = {}) {
      const container = document.createElement('div');
      container.setAttribute('role', 'menu');

      const items = opts.items || [];
      const buttons = [];

      const resolveMenuIcon = (item) => {
        if (item.icon === false) return '';
        if (typeof item.icon === 'string' && item.icon) return item.icon;
        if (item.checked !== undefined || item.pressed !== undefined) return '';
        const txt = String(item.label || '');
        if (/结束进程树/.test(txt)) return 'treeKill';
        if (/结束|终止|停止|删除|移除|清空|舍弃/.test(txt)) return 'stop';
        if (/挂起|暂停/.test(txt)) return 'pauseCircle';
        if (/恢复|启动|启用/.test(txt)) return 'play';
        if (/禁用|停用/.test(txt)) return 'close';
        if (/打开.*位置|打开.*目录|文件夹/.test(txt)) return 'folder';
        if (/复制/.test(txt)) return 'copy';
        if (/编辑|重命名|修改/.test(txt)) return 'edit';
        if (/新建|派生|规则|限流|看门狗/.test(txt)) return 'rules';
        if (/定位|检查|查看|详情/.test(txt)) return 'locate';
        if (/刷新/.test(txt)) return 'refresh';
        if (/效率模式/.test(txt)) return 'leaf';
        if (/修剪|清理/.test(txt)) return 'trim';
        if (/优先级/.test(txt)) return 'sliders';
        if (/亲和性|CPU Sets/.test(txt)) return 'cpu';
        if (/动态提升|高性能/.test(txt)) return 'bolt';
        if (/豁免|ProBalance/.test(txt)) return 'shieldCheck';
        if (/禁止运行/.test(txt)) return 'ban';
        if (/快捷键|键盘/.test(txt)) return 'info';
        if (/管理员|提权/.test(txt)) return 'shield';
        return '';
      };

      const hasAnyMenuIcon = Boolean(window.CoreSpecIcons) && items.some(
        it => !it.info && !it.separator && Boolean(resolveMenuIcon(it))
      );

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
        if (item.command) btn.dataset.command = item.command;
        btn.tabIndex = -1;
        btn.setAttribute('role', item.role || (item.checked !== undefined ? 'menuitemcheckbox' : 'menuitem'));
        if (item.checked !== undefined) {
          btn.setAttribute('aria-checked', String(Boolean(item.checked)));
        }
        if (item.pressed !== undefined) {
          btn.setAttribute('aria-pressed', String(Boolean(item.pressed)));
        }
        if (item.disabled) {
          btn.disabled = true;
          btn.style.opacity = '0.5';
          btn.style.cursor = 'var(--lx-cursor-not-allowed, not-allowed)';
        }

        if (item.danger) btn.classList.add('danger');

        const leadSpan = document.createElement('span');
        leadSpan.className = 'portal-menu-item__lead';
        const iconName = resolveMenuIcon(item);
        if (hasAnyMenuIcon) {
          const gutter = document.createElement('span');
          gutter.className = 'portal-menu-item__gutter';
          gutter.setAttribute('aria-hidden', 'true');
          if (iconName && window.CoreSpecIcons) {
            gutter.appendChild(window.CoreSpecIcons.createSvg(iconName, { size: 14 }));
          }
          leadSpan.appendChild(gutter);
        }
        const leftSpan = document.createElement('span');
        leftSpan.textContent = item.label || '';
        leadSpan.appendChild(leftSpan);
        btn.appendChild(leadSpan);

        if (item.rightText) {
          const rightSpan = document.createElement('span');
          rightSpan.className = 'mono';
          rightSpan.style.fontSize = '11px';
          rightSpan.style.color = 'var(--text-muted)';
          rightSpan.textContent = item.rightText;
          btn.appendChild(rightSpan);
        }

        btn.addEventListener('click', () => {
          if (item.disabled || btn.getAttribute('aria-disabled') === 'true') return;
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
        role: null, // The inner container owns menu semantics and roving focus.
        className: opts.className || 'portal-menu',
        content: container
      });

      if (el) {
        el.addEventListener('focusout', e => {
          const target = e.relatedTarget;
          if (activeFloating?.el === el && target && !el.contains(target) && target !== activeFloating.triggerEl)
            closeAllPopups({ restoreFocus: false });
        });
        el.addEventListener('keydown', (e) => {
          if (e.isComposing || e.defaultPrevented || e.ctrlKey || e.altKey || e.metaKey) return;
          if (e.key === 'Escape' || e.key === 'Tab') {
            // Native Tab continues in document order from the restored trigger.
            if (e.key === 'Escape') e.preventDefault();
            closeAllPopups({ restoreFocus: true });
          } else if (e.repeat && (e.key === 'Enter' || e.key === ' ')) {
            e.preventDefault();
          } else if (buttons.length && ['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(e.key)) {
            e.preventDefault();
            const cur = buttons.indexOf(document.activeElement);
            const dir = e.key === 'ArrowDown' ? 1 : -1;
            const next = e.key === 'Home' ? 0 : e.key === 'End' ? buttons.length - 1 :
              cur === -1 ? (dir > 0 ? 0 : buttons.length - 1) : (cur + dir + buttons.length) % buttons.length;
            buttons[next].focus();
          }
        });
        const checked = opts.focusChecked && buttons.find(btn => btn.getAttribute('aria-checked') === 'true');
        (checked || buttons[0] || el).focus({ preventScroll: true });
      }

      return el;
    }

    // Layout changes invalidate positioning. A queued scroll from the old
    // view can arrive *after* a new popup opens; only a moved anchor matters.
    window.addEventListener('resize', () => {
      if (activeFloating?.draggable && activeFloating.el?.isConnected) {
        hideTooltip();
        const clamped = activeFloating.dragCtrl?.clamp();
        if (clamped) reserveToastLane(clamped);
        return;
      }
      if (hasPortalPopup()) closeAllPopups({ restoreFocus: false, immediate: true });
      else hideTooltip();
    });

    document.addEventListener('scroll', (e) => {
      const target = e.target;
      if (target && target.closest && target.closest('.portal-popover, .portal-menu, .lx-listbox, .lx-popover')) {
        return;
      }
      if (activeFloating?.el?.isConnected &&
          (activeFloating.draggable || activeFloating.el.dataset.portalDragged === 'true')) {
        hideTooltip();
        return;
      }
      if (activeFloating?.triggerEl?.isConnected && activeFloating.triggerRect) {
        const { triggerEl, triggerRect } = activeFloating;
        if (!target.contains?.(triggerEl)) return;
        const rect = triggerEl.getBoundingClientRect();
        if (rect.width && rect.height && rect.left === triggerRect.left && rect.top === triggerRect.top) return;
      }
      if (hasPortalPopup()) closeAllPopups({ restoreFocus: false, immediate: true });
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
      makeDraggable,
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

      // applyPref renders once after restoring order, visibility and sort.
      if (opts.initialPref && typeof opts.initialPref === 'object') {
        this.applyPref(opts.initialPref, { silent: true });
      } else {
        this.renderHeader();
      }
      this._bindResizeObserver();
    }

    _bindResizeObserver() {
      if (!this.scrollEl || typeof ResizeObserver !== 'function') return;
      this._resizeObserver = new ResizeObserver(entries => {
        // display:none reports zero, not a new compact layout. Preserve
        // the live widths until this scrollport is measurable again.
        if (entries[0]?.contentRect.width > 0) this.applyColWidths();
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
      // An inactive page can retain its grid while its contents are skipped.
      // A DOM measurement here would resume layout for the entire table.
      if (!this.scrollEl || this.scrollEl.closest('.view-section:not(.active)')) return 0;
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
      // Both suspension and pagehide drain this queue. Untouched tables
      // must not rewrite another window's preferences on either event.
      if (!this._persistTimer) return null;
      clearTimeout(this._persistTimer);
      this._persistTimer = 0;
      return this.onPersist(this.tableId, this.getPref());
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
        if (!opts.deferLayout) this.applyColWidths();
        if (!opts.skipPersist) this.schedulePersist();
      }
    }

    autoFitAllColumns() {
      this._freezeRenderedWidths();
      if (typeof this.onBeforeAutoFit === 'function') {
        this.onBeforeAutoFit(null, this);
      }
      const vis = this.getVisibleColumns();
      vis.forEach(c => this.autoFitColumn(c.id, { skipPersist: true, skipFreeze: true, skipBeforeAutoFit: true, deferLayout: true }));
      this.applyColWidths();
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
        const hasAppIcon = Boolean(procCell.querySelector('.app-icon-slot'));
        return 22 + 18 + (hasAppIcon ? 22 : 0) + textW + tagW;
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

    // Grow toward readable widths, then comfort widths. Proportional rounding
    // uses the remaining budget, so the last column never causes overflow.
    _growColumns(vis, widths, extra) {
      for (let stage = 0; stage < 2 && extra > 0; stage++) {
        const room = vis.map((c, i) => Math.max(0, Math.min(c.growTo?.[stage] || 0, c.maxWidth) - widths[i]));
        let demand = room.reduce((a, b) => a + b, 0);
        for (let i = 0; i < room.length && demand > 0; i++) {
          if (!room[i]) continue;
          const add = Math.min(room[i], Math.round(extra * room[i] / demand));
          widths[i] += add;
          extra -= add;
          demand -= room[i];
        }
      }
    }

    // An unusually long value may need more room than the normal minimum.
    // Only grow within a session; never persist this as a manual resize.
    reserveAutoWidth(id, px) {
      const col = this.columnsById.get(id);
      if (!col || px <= (col.contentFloor || col.minWidth)) return;
      col.contentFloor = Math.min(col.maxWidth, Math.ceil(px));
      if (col.visible && !this._userCustomizedWidths) this.applyColWidths();
    }

    applyColWidths() {
      if (!this.colGroupEl || !this.tableEl) return;
      const containerW = this._getContainerWidth();
      if (this.scrollEl && containerW <= 0) return;
      const vis = this.getVisibleColumns();
      if (!this._userCustomizedWidths) {
        for (let i = 0; i < vis.length; i++) {
          const col = vis[i];
          if (col.contentFloor)
            vis[i] = { ...col, minWidth:col.contentFloor, widthPx:Math.max(col.widthPx, col.contentFloor) };
        }
      }
      const baseTotalW = vis.reduce((s, c) => s + Math.round(c.widthPx), 0);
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
        if (!this._userCustomizedWidths && containerW > baseTotalW && vis.some(c => c.growTo)) {
          this._growColumns(vis, widths, containerW - baseTotalW);
        }
      }

      const dataTotalW = widths.reduce((a, b) => a + b, 0);
      const hasXOverflow = containerW > 0 && dataTotalW > containerW;

      const totalWidth = hasXOverflow ? `${dataTotalW}px` : '100%';
      if (this.tableEl.style.getPropertyValue('--table-total-w') !== totalWidth)
        this.tableEl.style.setProperty('--table-total-w', totalWidth);

      // Layout already knows the actual widths. Avoid per-row measurements,
      // including while the user is resizing a column.
      const compact = [];
      for (let i = 0; i < vis.length; i++) {
        const colEl = cols[i];
        const w = widths[i];
        if (w < vis[i].compactBelow) compact.push(vis[i].id);
        this._lastRenderedWidths.set(vis[i].id, w);
        if (colEl && colEl.style.width !== `${w}px`) {
          colEl.style.width = `${w}px`;
        }
      }

      const compactIds = compact.join(' ');
      if ((this.tableEl.dataset.compactCols || '') !== compactIds) {
        this.tableEl.dataset.compactCols = compactIds;
      }
      const fillerCol = cols[vis.length];
      if (fillerCol && fillerCol.classList.contains('col-filler')) {
        const fill = hasXOverflow ? '0px' : 'auto';
        if (fillerCol.style.width !== fill) fillerCol.style.width = fill;
      }

      if (this.scrollEl && this.scrollEl.dataset.xOverflow !== String(hasXOverflow)) {
        this.scrollEl.dataset.xOverflow = String(hasXOverflow);
        if (!hasXOverflow) this.scrollEl.scrollLeft = 0;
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

      const previous = this.headRowEl.querySelector('th[tabindex="0"]');
      const restore = previous && previous === document.activeElement;
      const index = vis.findIndex(c => c.id === previous?.dataset.colId);
      const tabIndex = index >= 0 ? index : Math.min(previous?.cellIndex || 0, vis.length - 1);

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
        th.tabIndex = visIdx === tabIndex ? 0 : -1;
        th.style.outlineOffset = '-3px';
        th.setAttribute('aria-label', c.label);
        th.setAttribute('aria-description', (c.sortable !== false ? '回车排序，' : '') +
          '左右切列，Shift 加左右键调宽，Shift 加 F10 打开列菜单');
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
      if (restore && tabIndex >= 0) thNodes[tabIndex].focus();
    }

    _bindResizer(resizer, th, col) {
      resizer.addEventListener('pointerdown', (e) => {
        if (e.button !== 0) return;
        e.stopPropagation();
        e.preventDefault();

        if (resizer.dataset.resizing) return;
        const startX = e.clientX;
        let startWidth = null;
        let frame = null;
        let latestX = startX;
        resizer.classList.add('resizing');
        resizer.dataset.resizing = 'true';
        try { resizer.setPointerCapture(e.pointerId); } catch (_) {}

        const applyLatest = () => {
          frame = null;
          if (startWidth === null) {
            if (Math.round(latestX - startX) === 0) return;
            this._freezeRenderedWidths();
            startWidth = col.widthPx;
          }
          const width = clamp(Math.round(startWidth + latestX - startX), col.minWidth, col.maxWidth);
          if (width === col.widthPx) return;
          col.widthPx = width;
          this._userCustomizedWidths = true;
          this.applyColWidths();
        };

        const onMove = (me) => {
          if (me.pointerId !== e.pointerId) return;
          latestX = me.clientX;
          if (frame === null) frame = requestAnimationFrame(applyLatest);
        };

        const finish = (event) => {
          if (event.type !== 'blur' && event.pointerId !== e.pointerId) return;
          window.removeEventListener('pointermove', onMove);
          window.removeEventListener('pointerup', finish);
          window.removeEventListener('pointercancel', finish);
          window.removeEventListener('blur', finish);
          resizer.removeEventListener('lostpointercapture', finish);
          resizer.classList.remove('resizing');
          delete resizer.dataset.resizing;
          if (frame !== null) cancelAnimationFrame(frame);
          if (event.type === 'pointerup') latestX = event.clientX;
          applyLatest();
          this._suppressSortUntil = performance.now() + 250;
          if (startWidth !== null) this.schedulePersist();
        };

        window.addEventListener('pointermove', onMove);
        window.addEventListener('pointerup', finish);
        window.addEventListener('pointercancel', finish);
        window.addEventListener('blur', finish);
        resizer.addEventListener('lostpointercapture', finish);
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
      // A single tab stop keeps dense tables traversable, even with all columns visible.
      th.addEventListener('focus', () => {
        const previous = this.headRowEl.querySelector('th[tabindex="0"]');
        if (previous && previous !== th) previous.tabIndex = -1;
        th.tabIndex = 0;
      });
      th.addEventListener('keydown', (e) => {
        if (e.ctrlKey || e.metaKey || e.altKey || e.isComposing) return;
        const step = e.key === 'ArrowLeft' ? -1 : e.key === 'ArrowRight' ? 1 : 0;
        if (step && e.shiftKey) {
          this._freezeRenderedWidths();
          this.setColumnWidth(col.id, col.widthPx + step * 8, { skipFreeze: true });
        } else if (step || e.key === 'Home' || e.key === 'End') {
          const cells = this.headRowEl.cells;
          const last = cells.length - 2; // trailing filler is not interactive
          const next = step ? clamp(visIdx + step, 0, last) : e.key === 'Home' ? 0 : last;
          cells[next].focus();
        } else if (e.key === 'Enter' || e.key === ' ') {
          if (!e.repeat) this.sortByColumn(col.id, th);
        } else if ((e.key === 'F10' && e.shiftKey) || e.key === 'ContextMenu') {
          const rect = th.getBoundingClientRect();
          this.openHeaderContextMenu(col, rect.left, rect.bottom, th)
            ?.querySelector('button:not(:disabled)')?.focus({ preventScroll: true });
        } else return;
        e.preventDefault();
        e.stopPropagation();
      });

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
          if (me.pointerId !== e.pointerId) return;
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

        const cleanup = (event) => {
          if (event && event.type !== 'blur' && event.pointerId !== e.pointerId) return;
          window.removeEventListener('blur', cleanup);
          th.removeEventListener('lostpointercapture', cleanup);
          window.removeEventListener('pointermove', onMove);
          window.removeEventListener('pointerup', onUp);
          window.removeEventListener('pointercancel', cleanup);
          th.classList.remove('col-dragging');
          if (indicator && indicator.parentNode) indicator.parentNode.removeChild(indicator);
          if (dragging) {
            this._suppressSortUntil = performance.now() + 250;
          }
        };

        const onUp = (event) => {
          if (event.pointerId !== e.pointerId) return;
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
        window.addEventListener('blur', cleanup);
        th.addEventListener('lostpointercapture', cleanup);
      });
    }

    openHeaderContextMenu(col, clientX, clientY, thEl) {
      const items = [];
      if (col.sortable !== false) {
        items.push({
          label: `按「${col.label}」升序排列`,
          role: 'menuitemradio',
          checked: this.sortBy === col.id && !this.sortDesc,
          onClick: () => this.sortByColumn(col.id, thEl, false)
        });
        items.push({
          label: `按「${col.label}」降序排列`,
          role: 'menuitemradio',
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

      return CoreSpecPortal.openMenu({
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
      // Respect the portal's own viewport constraints even when presets wrap.
      wrap.style.maxHeight = 'calc(100vh - 24px - 2 * 9px)';
      wrap.style.display = 'flex';
      wrap.style.flexDirection = 'column';
      wrap.style.gap = '8px';

      const titleBar = document.createElement('div');
      titleBar.className = 'portal-drag-handle';
      titleBar.style.display = 'flex';
      titleBar.style.alignItems = 'center';
      titleBar.style.justifyContent = 'space-between';
      titleBar.innerHTML = `<strong style="font-size:13px;display:inline-flex;align-items:center;gap:4px;"><span class="portal-drag-grip" aria-hidden="true">⠿</span>列显示与顺序配置</strong><span class="mono" style="font-size:11px;color:var(--text-muted);">${this.getVisibleColumns().length} / ${this.orderedIds.length} 列</span>`;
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
        searchInput.setAttribute('aria-label', '筛选列名或分组');
        searchInput.addEventListener('keydown', e => {
          if (e.key === 'ArrowDown' && !e.isComposing && !e.ctrlKey && !e.altKey && !e.metaKey && !e.shiftKey) {
            e.preventDefault();
            focusItem(listBox.firstElementChild);
          }
        });
        searchInput.addEventListener('input', (e) => {
          query = (e.target.value || '').trim().toLowerCase();
          renderRows();
        });
        wrap.appendChild(searchInput);
      }

      const listBox = document.createElement('div');
      listBox.style.maxHeight = '290px';
      listBox.style.minHeight = '0';
      listBox.style.overscrollBehaviorY = 'auto';
      listBox.style.overscrollBehaviorX = 'contain';
      listBox.style.overflowY = 'auto';
      listBox.style.overflowX = 'hidden';
      listBox.style.display = 'flex';
      listBox.style.flexDirection = 'column';
      listBox.style.gap = '2px';
      listBox.style.paddingRight = '2px';
      wrap.appendChild(listBox);

      const focusItem = (row, action) => {
        if (!row) return;
        const button = action && row.querySelector(`[data-col-action="${action}"]`);
        // A move can reach a limit. Keep focus on the group, not the opposite
        // action or the visibility control: another press must not undo it.
        const target = button ? (button.disabled ? row : button) : row.querySelector('[role="checkbox"]');
        target?.focus({ preventScroll: true });
      };
      const revealRow = row => {
        if (!row) return;
        const box = listBox.getBoundingClientRect();
        const rect = row.getBoundingClientRect();
        if (rect.top < box.top) listBox.scrollTop += Math.floor(rect.top - box.top);
        else if (rect.bottom > box.bottom) listBox.scrollTop += Math.ceil(rect.bottom - box.bottom);
        return rect.bottom <= box.top || rect.top >= box.bottom;
      };
      listBox.addEventListener('focusin', e => revealRow(e.target.closest('.portal-check-row')));
      // A wheel scroll can leave focus completely out of view. Reveal it on
      // the first key press rather than changing an unseen column.
      listBox.addEventListener('keydown', e => {
        if (e.key !== ' ' && e.key !== 'Enter') return;
        const row = e.target.closest('.portal-check-row');
        if (e.repeat || row === e.target || revealRow(row)) {
          e.preventDefault();
          e.stopPropagation();
        }
      }, true);
      listBox.addEventListener('keydown', e => {
        if (e.isComposing || e.ctrlKey || e.altKey || e.metaKey || e.shiftKey) return;
        const row = e.target.closest('.portal-check-row');
        if (!row) return;
        const rows = listBox.children;
        const index = Array.prototype.indexOf.call(rows, row);
        let next;
        switch (e.key) {
          case 'Home': next = 0; break;
          case 'End': next = rows.length - 1; break;
          case 'ArrowUp': next = index - 1; break;
          case 'ArrowDown': next = index + 1; break;
          case 'PageUp':
          case 'PageDown': {
            const page = Math.max(1, Math.floor(listBox.clientHeight / row.offsetHeight) - 1);
            next = index + (e.key === 'PageUp' ? -page : page);
            break;
          }
          default: return;
        }
        e.preventDefault();
        e.stopPropagation();
        focusItem(rows[clamp(next, 0, rows.length - 1)], e.target.dataset.colAction);
      });

      const updateCount = () => {
        const cntSpan = titleBar.querySelector('span.mono');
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
          row.tabIndex = -1;
          row.setAttribute('role', 'group');
          row.setAttribute('aria-label', col.label);
          row.style.flexShrink = '0';
          row.style.outlineOffset = '-2px';
          row.style.justifyContent = 'space-between';

          const left = document.createElement('div');
          left.tabIndex = 0;
          left.setAttribute('role', 'checkbox');
          left.setAttribute('aria-label', col.label);
          left.setAttribute('aria-checked', String(col.visible || col.locked));
          if (col.locked) left.setAttribute('aria-disabled', 'true');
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

          const toggle = () => {
            if (col.locked) return;
            this.setColumnVisible(col.id, !col.visible);
            renderRows({ colId: col.id });
            updateCount();
          };

          row.addEventListener('click', (e) => {
            if (e.target.closest('button')) return;
            toggle();
          });

          left.addEventListener('keydown', (e) => {
            if (e.key === ' ' || e.key === 'Enter') {
              e.preventDefault();
              e.stopPropagation();
              toggle();
            }
          });

          row.appendChild(left);
          row.appendChild(ctrl);
          return row;
        }));

        if (!filtered.length) {
          const empty = document.createElement('div');
          empty.setAttribute('role', 'status');
          empty.className = 'portal-menu-info';
          empty.textContent = '未找到匹配的列';
          listBox.appendChild(empty);
        }
        if (focusRestore) {
          const target = Array.from(listBox.children).find(n => n.dataset.colId === focusRestore.colId);
          focusItem(target, focusRestore.role);
        } else {
          listBox.scrollTop = 0;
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
      for (const child of wrap.children) {
        if (child !== listBox) child.style.flexShrink = '0';
      }

      const popup = CoreSpecPortal.openPopover({
        anchorEl,
        triggerEl: anchorEl,
        toggle: true,
        preferY: 'bottom',
        preferX: 'right',
        offset: 8,
        pad: 10,
        ariaLabel: '列配置',
        role: 'group',
        content: wrap,
        draggable: true,
        dragHandle: titleBar
      });
      if (!popup) return;
      popup.addEventListener('focusout', e => {
        if (popup.isConnected && e.relatedTarget && e.relatedTarget !== anchorEl && !popup.contains(e.relatedTarget)) {
          CoreSpecPortal.closeAllPopups({ restoreFocus: false });
        }
      });
      popup.addEventListener('keydown', e => {
        if (e.isComposing || e.defaultPrevented || e.ctrlKey || e.altKey || e.metaKey) return;
        if (e.key === 'Tab') {
          const edge = e.shiftKey ? wrap.querySelector('button:enabled, input, [role="checkbox"]') : btnReset;
          if (e.target !== edge) return;
        } else if (e.key === 'Escape') {
          e.preventDefault();
        } else return;
        // Continue native Tab from the trigger, including rebuilt headers.
        CoreSpecPortal.closeAllPopups({ restoreFocus: true });
        if (!anchorEl.isConnected && anchorEl.matches('th')) {
          this.headRowEl?.querySelector('th[tabindex="0"]')?.focus({ preventScroll: true });
        }
      });
      wrap.querySelector('.col-config-search, [role="checkbox"]')?.focus({ preventScroll: true });
    }
  }

  root.CoreSpecPortal = CoreSpecPortal;
  root.DataTableController = DataTableController;
})(window);
