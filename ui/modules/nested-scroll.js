// Single-Wheel / Single-Gesture Seamless Nested Scroll Relay (L2 Module)
// Overcomes Chromium/WebView2 native scroll-chaining limitations:
//   1. Single-wheel remainder drop when an inner container hits its boundary mid-delta;
//   2. Scroll Latching lock-in during continuous wheel / trackpad gestures.
// Design invariants:
//   - Only intercepts vertical wheel events inside a real nested vertical scroll chain;
//     passes through non-nested single containers, zoom (Ctrl/Meta/Alt), horizontal / Shift+wheel,
//     already defaultPrevented widgets (e.g. 3D canvas zoom), and native <select>.
//   - Strictly enforces overlay/root isolation boundaries (never leaks scroll behind modals,
//     popovers, menus, or the inspector drawer).
//   - Deducts remaining delta using physically measured scrollTop displacement (actual = after - before),
//     making boundary handoff immune to Windows 125%/150%/200% high-DPI subpixel rounding stalls.
//   - Smooth short-tail frame relay for discrete mouse wheel ticks (respecting prefers-reduced-motion
//     and [data-lx-reduced-motion] for instant snap), instant zero-latency pass-through for high-frequency
//     small-step trackpad deltas, and immediate momentum cancellation on direction reversal.
(function (root) {
  'use strict';

  const BOUNDARY_SELECTOR = [
    '.main-area',
    '.nav-rail',
    '.drawer-body',
    '.inspector-drawer',
    '.portal-popover',
    '.portal-menu',
    '.portal-layer',
    '.lx-popover',
    '.lx-listbox',
    'dialog',
    '[role="dialog"]',
    '[role="alertdialog"]'
  ].join(',');

  const SCROLL_OVERFLOW_VALUES = new Set(['auto', 'scroll', 'overlay']);
  const INTERRUPT_KEYS = new Set([
    'ArrowUp', 'ArrowDown', 'PageUp', 'PageDown', 'Home', 'End', ' ', 'Escape'
  ]);

  // Physics tuning for discrete wheel relay:
  // - TAU_MS = 24ms converges 120px in ~105ms (6-7 frames at 60Hz) with crisp deceleration.
  // - SNAP_THRESHOLD_PX snaps tiny tails immediately so motion has a clean end and never stalls on 1x integer rounding.
  // - MIN_FRAME_STEP_PX guarantees each animation step crosses at least 1.5px to avoid integer truncation drops.
  const SMOOTH_TAU_MS = 24;
  const SNAP_THRESHOLD_PX = 2.0;
  const MIN_FRAME_STEP_PX = 1.5;
  const MAX_PENDING_PX = 2800;
  const TRACKPAD_SMALL_STEP_PX = 28;
  const TRACKPAD_RAPID_WINDOW_MS = 32;
  const TRACKPAD_RAPID_MAX_PX = 48;

  function isScrollContainerY(el, cs) {
    if (!el || el.clientHeight <= 0) return false;
    return SCROLL_OVERFLOW_VALUES.has(cs.overflowY);
  }

  function hasScrollRangeY(el) {
    return Boolean(el && el.isConnected && el.clientHeight > 0 && (el.scrollHeight - el.clientHeight) > 0.5);
  }

  function isIsolationBoundary(el, cs) {
    if (!el || el === document.body || el === document.documentElement) return true;
    const obY = cs.overscrollBehaviorY;
    if (obY === 'contain' || obY === 'none') return true;
    return typeof el.matches === 'function' && el.matches(BOUNDARY_SELECTOR);
  }

  function normalizeElementTarget(target) {
    if (!target) return null;
    if (target.nodeType === 1) return target;
    return target.parentElement || null;
  }

  function collectScrollChain(startEl) {
    const chain = [];
    let scrollableCount = 0;
    let el = normalizeElementTarget(startEl);

    while (el && el !== document.body && el !== document.documentElement) {
      const cs = getComputedStyle(el);
      if (isScrollContainerY(el, cs)) {
        chain.push(el);
        if (hasScrollRangeY(el)) scrollableCount++;
      }
      if (isIsolationBoundary(el, cs)) {
        break;
      }
      el = el.parentElement;
    }

    return { chain, scrollableCount };
  }

  function normalizeDeltaY(e, refEl) {
    let dy = e.deltaY;
    if (!Number.isFinite(dy) || dy === 0) return 0;
    if (e.deltaMode === 1) {
      // DOM_DELTA_LINE
      const lh = refEl ? parseFloat(getComputedStyle(refEl).lineHeight) : NaN;
      dy *= (Number.isFinite(lh) && lh > 0) ? lh : 20;
    } else if (e.deltaMode === 2) {
      // DOM_DELTA_PAGE
      const pageH = (refEl && refEl.clientHeight > 0) ? refEl.clientHeight : (window.innerHeight || 600);
      dy *= pageH * 0.85;
    }
    return dy;
  }

  // Advance delta along [c0, c1, ..., cN], deducting ONLY physically measured scrollTop change.
  // Immune to fractional maxScrollTop / subpixel DPR quantization at 125% / 150% / 200%.
  function applyDeltaToChain(chain, delta) {
    let remaining = delta;
    let movedTotal = 0;

    for (let i = 0; i < chain.length; i++) {
      if (Math.abs(remaining) < 0.05) {
        remaining = 0;
        break;
      }
      const el = chain[i];
      if (!el || !el.isConnected || el.clientHeight <= 0) continue;

      const maxTop = el.scrollHeight - el.clientHeight;
      if (maxTop <= 0.5) continue;

      const before = el.scrollTop;
      const dir = remaining > 0 ? 1 : -1;

      if (dir < 0 && before <= 0) continue;
      if (dir > 0 && before >= maxTop + 2) continue;

      const desired = before + remaining;
      // Near-boundary clamp boost (+4px at bottom, 0 at top) lets the browser settle at exact physical max/min
      // instead of stranding 0.25-0.8px short under fractional 125%/150%/200% DPR scaling.
      let writeVal;
      if (dir > 0 && desired >= maxTop - 0.75) {
        writeVal = maxTop + 4;
      } else if (dir < 0 && desired <= 0.75) {
        writeVal = 0;
      } else {
        writeVal = Math.max(0, Math.min(maxTop, desired));
      }

      if (getComputedStyle(el).scrollBehavior === 'smooth' && typeof el.scrollTo === 'function') {
        el.scrollTo({ top: writeVal, behavior: 'instant' });
      } else {
        el.scrollTop = writeVal;
      }
      const after = el.scrollTop;
      const actual = after - before;

      if ((dir > 0 && actual > 0) || (dir < 0 && actual < 0)) {
        const consumed = Math.abs(actual) > Math.abs(remaining) ? remaining : actual;
        remaining -= consumed;
        movedTotal += consumed;
      }
      // If actual === 0 (physically pinned at boundary despite integer scrollHeight - clientHeight > before),
      // remaining is untouched and immediately relays to chain[i + 1] in this exact same turn.
    }

    return { movedTotal, remaining };
  }

  function chainsShareContainer(a, b) {
    if (!a || !b || !a.length || !b.length) return false;
    for (let i = 0; i < a.length; i++) {
      if (b.includes(a[i])) return true;
    }
    return false;
  }

  function createEngine(opts = {}) {
    const targetDoc = opts.document || document;
    const targetWin = opts.window || window;
    const rmQuery = targetWin.matchMedia ? targetWin.matchMedia('(prefers-reduced-motion: reduce)') : null;

    let mounted = false;
    let rafId = 0;
    let activeChain = [];
    let pendingDelta = 0;
    let subpixelCarry = 0;
    let lastTickMs = 0;
    let lastWheelMs = 0;
    let lastWheelWasDirect = false;

    function isReducedMotion() {
      if (typeof opts.isReducedMotion === 'function') {
        if (opts.isReducedMotion()) return true;
      }
      if (targetDoc.documentElement?.hasAttribute('data-lx-reduced-motion')) return true;
      return Boolean(rmQuery && rmQuery.matches);
    }

    function stopRaf() {
      if (rafId) {
        targetWin.cancelAnimationFrame(rafId);
        rafId = 0;
      }
    }

    function cancel() {
      stopRaf();
      pendingDelta = 0;
      subpixelCarry = 0;
      activeChain = [];
      lastTickMs = 0;
    }

    function flush() {
      stopRaf();
      const total = pendingDelta + subpixelCarry;
      const chain = activeChain;
      pendingDelta = 0;
      subpixelCarry = 0;
      activeChain = [];
      lastTickMs = 0;
      if (chain.length && Math.abs(total) >= 0.05) {
        applyDeltaToChain(chain, total);
      }
    }

    function flushFor(containerEl) {
      if (!activeChain.length || (Math.abs(pendingDelta) < 0.05 && Math.abs(subpixelCarry) < 0.05)) {
        return;
      }
      if (!containerEl) {
        flush();
        return;
      }
      const related = activeChain.some(el =>
        el === containerEl ||
        (el && el.isConnected && (containerEl.contains(el) || el.contains(containerEl)))
      );
      if (related) {
        flush();
      }
    }

    function hasLiveChain(chain) {
      for (let i = 0; i < chain.length; i++) {
        const el = chain[i];
        if (el && el.isConnected && el.clientHeight > 0) return true;
      }
      return false;
    }

    function tick(now) {
      rafId = 0;
      if (targetDoc.hidden || !activeChain.length || !hasLiveChain(activeChain)) {
        cancel();
        return;
      }
      if (Math.abs(pendingDelta) < 0.05) {
        cancel();
        return;
      }

      if (isReducedMotion()) {
        flush();
        return;
      }

      const dt = lastTickMs > 0 ? Math.max(8, Math.min(34, now - lastTickMs)) : 16;
      lastTickMs = now;

      let step;
      if (Math.abs(pendingDelta) <= SNAP_THRESHOLD_PX) {
        step = pendingDelta;
      } else {
        const factor = 1 - Math.exp(-dt / SMOOTH_TAU_MS);
        step = pendingDelta * factor;
        if (Math.abs(step) < MIN_FRAME_STEP_PX) {
          step = Math.sign(pendingDelta) * Math.min(Math.abs(pendingDelta), MIN_FRAME_STEP_PX);
        }
      }

      const { movedTotal } = applyDeltaToChain(activeChain, step);
      if (Math.abs(movedTotal) < 0.01) {
        // Every container in the chain is physically pinned at its boundary -> stop immediately (zero idle rAF).
        cancel();
        return;
      }

      // Deduct exact physical movement so any subpixel quantization remainder carries naturally into next frame.
      const prevSign = Math.sign(pendingDelta);
      pendingDelta -= movedTotal;
      if (Math.sign(pendingDelta) !== prevSign || Math.abs(pendingDelta) < 0.25) {
        cancel();
        return;
      }

      rafId = targetWin.requestAnimationFrame(tick);
    }

    function scheduleTick() {
      if (rafId) return;
      lastTickMs = performance.now();
      rafId = targetWin.requestAnimationFrame(tick);
    }

    function cancelIfActive() {
      if (rafId || pendingDelta !== 0 || subpixelCarry !== 0) cancel();
    }

    function onWheel(e) {
      if (e.defaultPrevented) { cancelIfActive(); return; }
      if (e.ctrlKey || e.metaKey || e.altKey) { cancelIfActive(); return; }
      if (e.shiftKey) { cancelIfActive(); return; } // Shift+wheel is native horizontal scroll
      if (Math.abs(e.deltaX) > Math.abs(e.deltaY)) { cancelIfActive(); return; } // Horizontal-dominant scroll -> native

      const targetEl = normalizeElementTarget(e.target);
      if (!targetEl) { cancelIfActive(); return; }
      if (targetEl.closest && targetEl.closest('select')) { cancelIfActive(); return; } // Native <select> -> native

      const { chain, scrollableCount } = collectScrollChain(targetEl);
      // Only intervene when inside a real vertical nested scroll hierarchy (2+ vertical scroll containers
      // within the same isolation boundary, and at least one currently has scrollable overflow).
      // Non-nested single containers keep 100% native browser scrolling, and any active relay cancels cleanly
      // so stale nested momentum never fights native scroll/zoom when the pointer leaves the nested area.
      if (chain.length < 2 || scrollableCount < 1) {
        cancelIfActive();
        return;
      }

      const dy = normalizeDeltaY(e, chain[0]);
      if (dy === 0) { cancelIfActive(); return; }

      // We own this nested vertical wheel gesture: prevent Chromium from dropping remainder or latching.
      e.preventDefault();

      const now = performance.now();
      const dtSinceLast = lastWheelMs > 0 ? (now - lastWheelMs) : Infinity;
      lastWheelMs = now;

      const isRapidSmall = dtSinceLast < TRACKPAD_RAPID_WINDOW_MS && Math.abs(dy) < TRACKPAD_RAPID_MAX_PX;
      const isDirectGesture = isReducedMotion()
        || Math.abs(dy) < TRACKPAD_SMALL_STEP_PX
        || (lastWheelWasDirect && isRapidSmall);
      lastWheelWasDirect = isDirectGesture;

      // Direction reversal or switching to a disjoint scroll hierarchy -> immediately clear stale momentum.
      const reversedPending = pendingDelta !== 0 && Math.sign(pendingDelta) !== Math.sign(dy);
      const reversedCarry = subpixelCarry !== 0 && Math.sign(subpixelCarry) !== Math.sign(dy);
      const switchedChain = activeChain.length > 0 && !chainsShareContainer(activeChain, chain);
      if (reversedPending || switchedChain) {
        stopRaf();
        pendingDelta = 0;
        subpixelCarry = 0;
      } else if (reversedCarry) {
        subpixelCarry = 0;
      }

      activeChain = chain;

      if (isDirectGesture) {
        // High-frequency trackpad or reduced-motion: zero-latency direct relay.
        const combined = pendingDelta + subpixelCarry + dy;
        stopRaf();
        pendingDelta = 0;
        if (Math.abs(combined) < 0.75) {
          subpixelCarry = combined;
          return;
        }
        const { movedTotal, remaining } = applyDeltaToChain(chain, combined);
        // Preserve tiny subpixel quantization remainder (< 1px) only if movement occurred; discard if pinned.
        subpixelCarry = (Math.abs(movedTotal) >= 0.01 && Math.abs(remaining) < 1.0) ? remaining : 0;
        return;
      }

      // Discrete mouse wheel tick: smooth short-tail frame relay across the entire nested chain.
      subpixelCarry = 0;
      pendingDelta = Math.max(-MAX_PENDING_PX, Math.min(MAX_PENDING_PX, pendingDelta + dy));
      scheduleTick();
    }

    function onPointerDown() {
      if (rafId || pendingDelta !== 0 || subpixelCarry !== 0) cancel();
    }

    function onKeyDown(e) {
      if ((rafId || pendingDelta !== 0) && INTERRUPT_KEYS.has(e.key)) {
        cancel();
      }
    }

    function onVisibilityChange() {
      if (targetDoc.hidden) cancel();
    }

    function onBlur() {
      cancel();
    }

    function mount() {
      if (mounted) return api;
      mounted = true;
      // Bubble phase so target-level custom wheel handlers (e.g. canvasCore3D zoom) run first and set defaultPrevented,
      // while capture-phase passive listeners (e.g. revealAdapter / components.js) still observe user wheel immediately.
      targetDoc.addEventListener('wheel', onWheel, { passive: false, capture: false });
      targetDoc.addEventListener('pointerdown', onPointerDown, { passive: true, capture: true });
      targetDoc.addEventListener('keydown', onKeyDown, { passive: true, capture: true });
      targetDoc.addEventListener('visibilitychange', onVisibilityChange, { passive: true });
      targetWin.addEventListener('blur', onBlur, { passive: true });
      targetWin.addEventListener('pagehide', cancel, { passive: true });
      return api;
    }

    function unmount() {
      if (!mounted) return;
      mounted = false;
      cancel();
      targetDoc.removeEventListener('wheel', onWheel, { capture: false });
      targetDoc.removeEventListener('pointerdown', onPointerDown, { capture: true });
      targetDoc.removeEventListener('keydown', onKeyDown, { capture: true });
      targetDoc.removeEventListener('visibilitychange', onVisibilityChange);
      targetWin.removeEventListener('blur', onBlur);
      targetWin.removeEventListener('pagehide', cancel);
    }

    const api = {
      mount,
      unmount,
      cancel,
      flush,
      flushFor,
      isActive: () => Boolean(rafId || Math.abs(pendingDelta) >= 0.05),
      getState: () => ({
        mounted,
        active: Boolean(rafId),
        pendingDelta,
        chainLength: activeChain.length
      })
    };
    return api;
  }

  let singleton = null;

  root.CoreSpecNestedScroll = {
    create: createEngine,
    mount(opts) {
      if (!singleton) singleton = createEngine(opts);
      return singleton.mount();
    },
    cancel() { singleton?.cancel(); },
    flush() { singleton?.flush(); },
    flushFor(el) { singleton?.flushFor(el); },
    isActive() { return Boolean(singleton?.isActive()); },
    getState() { return singleton ? singleton.getState() : { mounted: false, active: false, pendingDelta: 0, chainLength: 0 }; },
    // Pure helpers exposed for diagnostic inspection if needed
    collectScrollChain,
    applyDeltaToChain
  };
})(window);
