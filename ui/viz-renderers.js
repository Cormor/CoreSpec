/* ==========================================================================
   核鉴 CoreSpec v1.3 — Production 3D Optical & Demand-Driven Canvas Renderers
   Zero CDN · Strict Right-Handed 3D Perspective · 2D Cross-Product Back-Face Culling
   Compact 2D All-Core Micro-Grid · Paired Memory Dials · 30s Wall-Clock Scopes
   ========================================================================== */
(function (root) {
  'use strict';

  function clamp(v, min, max) {
    return Math.max(min, Math.min(max, v));
  }

  function smoothstep(edge0, edge1, x) {
    const t = clamp((x - edge0) / (edge1 - edge0), 0, 1);
    return t * t * (3 - 2 * t);
  }

  function sanitizeDt(rawDt) {
    if (!Number.isFinite(rawDt) || rawDt <= 0) return 0.016;
    return clamp(rawDt, 0.001, 0.1);
  }

  const peakVisibleGap = 1.8;
  function expSmoothingAlpha(dt, tauSec) {
    if (tauSec <= 0) return 1;
    return 1 - Math.exp(-dt / tauSec);
  }

  const globalRgbCache = new Map();

  function parseRgbRaw(color) {
    const s = String(color || '').trim();
    if (!s) return [56, 225, 245];
    const cached = globalRgbCache.get(s);
    if (cached) return cached;

    let res = null;
    const m = /^#?([0-9a-f]{6})$/i.exec(s);
    if (m) {
      const n = parseInt(m[1], 16);
      res = [(n >> 16) & 255, (n >> 8) & 255, n & 255];
    } else {
      const m3 = /^#([0-9a-f]{3})$/i.exec(s);
      if (m3) {
        const h = m3[1];
        res = [
          parseInt(h[0] + h[0], 16),
          parseInt(h[1] + h[1], 16),
          parseInt(h[2] + h[2], 16)
        ];
      } else {
        const rgb = /rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/i.exec(s);
        if (rgb) res = [Number(rgb[1]), Number(rgb[2]), Number(rgb[3])];
      }
    }
    if (!res) res = [56, 225, 245];
    if (globalRgbCache.size < 512) globalRgbCache.set(s, res);
    return res;
  }

  function scaleRgb(rgb, mult) {
    return [
      clamp(Math.round(rgb[0] * mult), 0, 255),
      clamp(Math.round(rgb[1] * mult), 0, 255),
      clamp(Math.round(rgb[2] * mult), 0, 255)
    ];
  }

  const rgbAlphaCache = new WeakMap();

  function rgbaFromRgb(rgb, a) {
    const alphaStep = Math.round(clamp(a, 0, 1) * 200);
    let byAlpha = rgbAlphaCache.get(rgb);
    if (!byAlpha) {
      byAlpha = new Map();
      rgbAlphaCache.set(rgb, byAlpha);
    }
    let hit = byAlpha.get(alphaStep);
    if (hit !== undefined) return hit;
    const alpha = alphaStep / 200;
    hit = `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${alpha})`;
    byAlpha.set(alphaStep, hit);
    return hit;
  }

  function buildFacetEntry(colorHex) {
    const base = parseRgbRaw(colorHex);
    const makeFace = (m) => ({
      solid: scaleRgb(base, m)
    });
    return {
      rgb: base,
      top: scaleRgb(base, 1.24),
      edge: scaleRgb(base, 1.32),
      faces: {
        front: makeFace(0.94),
        back: makeFace(0.72),
        right: makeFace(0.78),
        left: makeFace(0.86)
      }
    };
  }

  let cachedPalette = null;
  let cachedPaletteKey = '';
  const forcedColors = root.matchMedia?.('(forced-colors: active)');
  let systemRevision = 0;

  // System color keywords on CSS variables aren't numeric RGB values. Resolve
  // them once per theme change, before deriving translucent strokes or 3D faces.
  function useSystemColors(palette) {
    const probe = document.createElement('span');
    probe.style.cssText = 'position:fixed;visibility:hidden;forced-color-adjust:none;' +
      'background:Canvas;color:CanvasText;border-color:LinkText ActiveText Highlight VisitedText';
    document.body.append(probe);
    const style = getComputedStyle(probe);
    const canvas = style.backgroundColor, text = style.color;
    const candidates = [style.borderTopColor, style.borderRightColor,
      style.borderBottomColor, style.borderLeftColor];
    probe.remove();

    function luminance(color) {
      const [r,g,b] = parseRgbRaw(color).map(v => v < 11 ? v / 3294.6 : ((v / 255 + .055) / 1.055) ** 2.4);
      return .2126*r + .7152*g + .0722*b;
    }
    const bg = luminance(canvas);
    const readable = candidates.filter(color => {
      const fg = luminance(color);
      return color !== text && color.startsWith('rgb(') &&
        (Math.max(bg,fg) + .05) / (Math.min(bg,fg) + .05) >= 4.5;
    });
    const [primary = text, secondary = text] = [...new Set(readable)];
    Object.assign(palette, {
      canvas, surface:canvas, surfaceRaised:canvas, text, textMuted:text,
      border:text, borderControl:text, accent:text, onAccent:canvas,
      dataTrack:canvas, success:primary, warning:secondary, onWarning:canvas, danger:secondary, info:primary,
      cpuP:primary, cpuE:text, cpuKernel:secondary, memPhys:primary, memCommit:secondary,
      diskRead:primary, diskWrite:text, netDown:primary, netUp:text, netLoopback:secondary,
      isLight:bg > luminance(text), isColorVision:true, forcedColors:true
    });
  }

  function computePaletteKey() {
    const docEl = document.documentElement;
    return `${docEl.getAttribute('data-palette') || ''}|${docEl.getAttribute('data-theme') || ''}|${docEl.getAttribute('data-a11y') || ''}` +
      (forcedColors?.matches ? '|system' + systemRevision : '');
  }

  function invalidatePaletteCache() {
    // Forced dark/light can change without any data-* attribute changing.
    // Invalidate the per-canvas skip keys as well as the shared palette.
    if (forcedColors?.matches) systemRevision++;
    cachedPalette = null;
    cachedPaletteKey = '';
  }

  function getPalette() {
    const key = computePaletteKey();
    if (cachedPalette && cachedPaletteKey === key) return cachedPalette;
    const docEl = document.documentElement;
    const cs = getComputedStyle(docEl);
    const g = (k, fb) => (cs.getPropertyValue(k) || '').trim() || fb;

    const pal = {
      key,
      canvas: g('--canvas', '#070B11'),
      surface: g('--surface', '#0D131D'),
      surfaceRaised: g('--surface-raised', '#151F2E'),
      border: g('--border', '#243142'),
      borderControl: g('--border-control', '#6688AA'),
      text: g('--text', '#EDF4FA'),
      textMuted: g('--text-muted', '#9CB3CA'),
      accent: g('--accent', '#38E1F5'),
      onAccent: g('--on-accent', '#04151D'),
      cpuP: g('--viz-cpu-p', '#38E1F5'),
      cpuE: g('--viz-cpu-e', '#6BA8FF'),
      cpuKernel: g('--viz-cpu-kernel', '#F59E0B'),
      memPhys: g('--viz-mem-phys', '#5EA8FF'),
      memCommit: g('--viz-mem-commit', '#C084FC'),
      diskRead: g('--viz-disk-read', '#34D399'),
      diskWrite: g('--viz-disk-write', '#FBBF24'),
      netDown: g('--viz-net-down', '#2DD4E8'),
      netUp: g('--viz-net-up', '#E879F9'),
      netLoopback: g('--viz-net-loopback', '#8CA6C2'),
      success: g('--success', '#34D399'),
      warning: g('--warning', '#FBBF24'),
      onWarning: g('--on-warning', '#261800'),
      danger: g('--danger', '#FF7D8C'),
      info: g('--info', '#6CB6FF'),
      dataTrack: g('--data-track', '#1C2A3B'),
      isLight: docEl.getAttribute('data-theme') === 'light',
      isColorVision: docEl.getAttribute('data-a11y') === 'color-vision'
    };

    if (forcedColors?.matches) useSystemColors(pal);
    const rgbMap = new Map();
    const colorKeys = [
      'canvas', 'surface', 'surfaceRaised', 'border', 'borderControl',
      'text', 'textMuted', 'accent', 'onAccent',
      'cpuP', 'cpuE', 'cpuKernel', 'memPhys', 'memCommit',
      'diskRead', 'diskWrite', 'netDown', 'netUp', 'netLoopback',
      'success', 'warning', 'onWarning', 'danger', 'info', 'dataTrack'
    ];
    for (const k of colorKeys) {
      const hex = pal[k];
      rgbMap.set(hex, parseRgbRaw(hex));
    }
    rgbMap.set('#1E293B', [30, 41, 59]);
    rgbMap.set('#000000', [0, 0, 0]);

    const facetMap = new Map();
    for (const hex of [pal.cpuP, pal.cpuE, pal.cpuKernel, pal.danger, pal.accent]) {
      if (!facetMap.has(hex)) facetMap.set(hex, buildFacetEntry(hex));
    }

    pal._rgbMap = rgbMap;
    pal._rgbaCache = new Map();
    pal._facetMap = facetMap;
    pal._plateShadowDark = 'rgba(0,0,0,0.36)';
    pal._plateShadowLight = 'rgba(30,41,59,0.08)';

    cachedPaletteKey = key;
    cachedPalette = pal;
    return pal;
  }

  function getRgb(color, palette) {
    if (palette && palette._rgbMap) {
      let rgb = palette._rgbMap.get(color);
      if (rgb) return rgb;
      rgb = parseRgbRaw(color);
      palette._rgbMap.set(color, rgb);
      return rgb;
    }
    return parseRgbRaw(color);
  }

  function rgba(color, a, palette) {
    const aKey = Math.round(clamp(a, 0, 1) * 1000);
    if (palette && palette._rgbaCache) {
      const ck = `${color}|${aKey}`;
      const hit = palette._rgbaCache.get(ck);
      if (hit) return hit;
      const rgb = getRgb(color, palette);
      const val = `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${aKey / 1000})`;
      if (palette._rgbaCache.size < 1024) palette._rgbaCache.set(ck, val);
      return val;
    }
    const rgb = parseRgbRaw(color);
    return `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${aKey / 1000})`;
  }

  function getFacetSpec(color, palette) {
    if (palette && palette._facetMap) {
      let spec = palette._facetMap.get(color);
      if (!spec) {
        spec = buildFacetEntry(color);
        if (palette._facetMap.size < 64) palette._facetMap.set(color, spec);
      }
      return spec;
    }
    return buildFacetEntry(color);
  }

  function createCanvasSizeTracker(canvas, onResize) {
    const tracker = { w: 0, h: 0, ready: false, observer: null };
    if (canvas && typeof ResizeObserver === 'function') {
      const obs = new ResizeObserver((entries) => {
        for (const entry of entries) {
          if (entry.target !== canvas) continue;
          const cw = entry.contentRect ? entry.contentRect.width : 0;
          const ch = entry.contentRect ? entry.contentRect.height : 0;
          if (cw <= 0 || ch <= 0) {
            tracker.w = 0;
            tracker.h = 0;
            tracker.ready = false;
          } else {
            const nw = Math.max(20, Math.floor(cw));
            const nh = Math.max(20, Math.floor(ch));
            const changed = nw !== tracker.w || nh !== tracker.h || !tracker.ready;
            tracker.w = nw;
            tracker.h = nh;
            tracker.ready = true;
            if (changed && typeof onResize === 'function') onResize(nw, nh);
          }
        }
      });
      obs.observe(canvas);
      tracker.observer = obs;
    }
    return tracker;
  }

  function setupCanvas(canvas, tracker, forceMeasure = false) {
    const dpr = Math.min(window.devicePixelRatio || 1, 1.5);
    let w = tracker ? tracker.w : 0;
    let h = tracker ? tracker.h : 0;

    if (forceMeasure || !tracker || !tracker.ready || w <= 0 || h <= 0) {
      const rect = canvas.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) {
        if (tracker) {
          tracker.w = 0;
          tracker.h = 0;
          tracker.ready = false;
        }
        return null;
      }
      w = Math.max(20, Math.floor(rect.width));
      h = Math.max(20, Math.floor(rect.height));
      if (tracker) {
        tracker.w = w;
        tracker.h = h;
        tracker.ready = true;
      }
    }

    const tw = Math.round(w * dpr);
    const th = Math.round(h * dpr);
    let resized = false;
    if (canvas.width !== tw || canvas.height !== th) {
      canvas.width = tw;
      canvas.height = th;
      resized = true;
    }
    let ctx = tracker?._ctx || canvas.__csCtx2d;
    if (!ctx) {
      ctx = canvas.getContext('2d', { alpha: false });
      if (tracker) tracker._ctx = ctx;
      canvas.__csCtx2d = ctx;
    }
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    return { ctx, w, h, dpr, resized };
  }

  // Older WebView2 runtimes lack roundRect. All callers use a single radius.
  function roundedPath(ctx, x, y, w, h, radius) {
    if (ctx.roundRect) return ctx.roundRect(x, y, w, h, radius);
    const r = Math.max(0, Math.min(radius, w / 2, h / 2));
    ctx.moveTo(x + r, y);
    ctx.arcTo(x + w, y, x + w, y + h, r);
    ctx.arcTo(x + w, y + h, x, y + h, r);
    ctx.arcTo(x, y + h, x, y, r);
    ctx.arcTo(x, y, x + w, y, r);
    ctx.closePath();
  }

  function pointInPoly(px, py, pts) {
    let inside = false;
    for (let i = 0, j = pts.length - 1; i < pts.length; j = i++) {
      const xi = pts[i][0], yi = pts[i][1];
      const xj = pts[j][0], yj = pts[j][1];
      if (((yi > py) !== (yj > py)) && (px < ((xj - xi) * (py - yi)) / (yj - yi + 1e-9) + xi)) {
        inside = !inside;
      }
    }
    return inside;
  }

  /* ========================================================================
     1. CoreMatrix3D — 3D Optical Core Matrix + Compact 2D All-Core Micro-Grid
        Exports as CoreMatrix3D for 100% backward compatibility.
        Demand-driven rAF convergence, 1:1 pointer drag, zero-flicker micro-pedestal,
        cached RGB facets & ResizeObserver size cache, 2D peak markers & text gating.
     ======================================================================== */
  class CoreMatrix3D {
    constructor(canvas, callbacks) {
      this.canvas = canvas;
      this.cb = callbacks || {};
      this.yaw = -0.44;
      this.pitch = 0.50;
      this.zoom = 1.0;
      this.targetYaw = this.yaw;
      this.targetPitch = this.pitch;
      this.targetZoom = 1.0;
      this.filterMode = 'all'; // 'all' | 'P' | 'E'
      this.compactMode = false;
      this._lastRendered2D = false;
      this.selectedCore = null;
      this.hoverCore = null;
      this.hitItems = [];
      this.smoothCores = [];
      this.dragging = false;
      this._dragState = { startX: 0, startY: 0, moved: 0, pointerId: null };
      this._layoutCache = null;
      this._sizeTracker = createCanvasSizeTracker(canvas, () => this._notifyWake());
      this._bindEvents();
    }

    _notifyWake(reason) {
      if (this.cb.onWake) this.cb.onWake(reason);
    }

    isCameraMoving() {
      return Math.max(
        Math.abs(this.targetYaw - this.yaw),
        Math.abs(this.targetPitch - this.pitch),
        Math.abs(this.targetZoom - this.zoom)
      ) > 0.0015;
    }

    setCompactMode(isCompact) {
      this.compactMode = Boolean(isCompact);
      this._notifyWake();
    }

    _hitTest(mx, my) {
      for (let i = this.hitItems.length - 1; i >= 0; i--) {
        if (this.hitItems[i].polys.some(poly => pointInPoly(mx, my, poly))) {
          return this.hitItems[i].coreIndex;
        }
      }
      return null;
    }

    _endDrag(e, allowClickSelect = false) {
      if (!this.dragging || (e?.pointerId != null && e.pointerId !== this._dragState.pointerId)) return;
      const moved = this._dragState.moved;
      const pointerId = e && e.pointerId !== undefined ? e.pointerId : this._dragState.pointerId;
      this.dragging = false;
      this._dragState.pointerId = null;

      try {
        if (pointerId !== null && pointerId !== undefined && this.canvas.hasPointerCapture?.(pointerId)) {
          this.canvas.releasePointerCapture(pointerId);
        }
      } catch (_) {}

      this.canvas.style.cursor = this.hoverCore !== null ? 'pointer' : (this._lastRendered2D ? 'default' : 'grab');

      if (!this._lastRendered2D && moved >= 5 && this.cb.onCameraChange) {
        this.cb.onCameraChange({ yaw: this.targetYaw, pitch: this.targetPitch, zoom: this.targetZoom, immediate: false });
      }
      if (allowClickSelect && moved < 5 && e) {
        const rect = this.canvas.getBoundingClientRect();
        const mx = e.clientX - rect.left;
        const my = e.clientY - rect.top;
        const hit = this._hitTest(mx, my);
        this.selectedCore = (hit !== null && this.selectedCore !== hit) ? hit : null;
        if (this.cb.onSelect) this.cb.onSelect(this.selectedCore);
        this._notifyWake();
      }
    }

    _bindEvents() {
      this.canvas.addEventListener('pointerdown', (e) => {
        if (this.dragging || e.button !== 0) return;
        this.dragging = true;
        this._dragState.startX = e.clientX;
        this._dragState.startY = e.clientY;
        this._dragState.moved = 0;
        this._dragState.pointerId = e.pointerId;
        try { this.canvas.setPointerCapture(e.pointerId); } catch (_) {}
        if (!this._lastRendered2D) {
          this.canvas.style.cursor = 'grabbing';
        }
        this._notifyWake();
      });

      this.canvas.addEventListener('pointermove', (e) => {
        if (this.dragging) {
          if (e.pointerId !== this._dragState.pointerId) return;
          const dx = e.clientX - this._dragState.startX;
          const dy = e.clientY - this._dragState.startY;
          this._dragState.moved += Math.hypot(dx, dy);
          this._dragState.startX = e.clientX;
          this._dragState.startY = e.clientY;
          if (!dx && !dy) return;
          if (this.hoverCore !== null) {
            this.hoverCore = null;
            this.cb.onHover?.(null, 0, 0, 0, 0);
            if (this._lastRendered2D) this._notifyWake();
          }
          if (this._lastRendered2D) return;
          this.targetYaw += dx * 0.0085;
          this.targetPitch = clamp(this.targetPitch + dy * 0.0075, 0.24, 1.18);
          // 1:1 zero-lag follow while dragging
          this.yaw = this.targetYaw;
          this.pitch = this.targetPitch;
          if (this.cb.onCameraChange) {
            this.cb.onCameraChange({ yaw: this.targetYaw, pitch: this.targetPitch, zoom: this.targetZoom, immediate: false });
          }
          this._notifyWake();
          return;
        }

        const rect = this.canvas.getBoundingClientRect();
        const mx = e.clientX - rect.left;
        const my = e.clientY - rect.top;
        const hit = this._hitTest(mx, my);
        if (hit !== this.hoverCore) {
          this.hoverCore = hit;
          this.canvas.style.cursor = hit !== null ? 'pointer' : (this._lastRendered2D ? 'default' : 'grab');
          this._notifyWake();
        }
        if (this.cb.onHover) this.cb.onHover(hit, mx, my, e.clientX, e.clientY);
      });

      this.canvas.addEventListener('pointerup', (e) => {
        this._endDrag(e, true);
      });

      this.canvas.addEventListener('pointercancel', (e) => {
        this._endDrag(e, false);
      });

      this.canvas.addEventListener('lostpointercapture', (e) => {
        this._endDrag(e, false);
      });

      this.canvas.addEventListener('pointerleave', () => {
        if (!this.dragging && this.hoverCore !== null) {
          this.hoverCore = null;
          if (this.cb.onHover) this.cb.onHover(null, 0, 0, 0, 0);
          this._notifyWake();
        }
      });

      this.canvas.addEventListener('wheel', (e) => {
        if (this._lastRendered2D) return;
        e.preventDefault();
        this.targetZoom = clamp(this.targetZoom - e.deltaY * 0.0008, 0.76, 1.42);
        if (this.cb.onCameraChange) {
          this.cb.onCameraChange({ yaw: this.targetYaw, pitch: this.targetPitch, zoom: this.targetZoom, immediate: false });
        }
        this._notifyWake();
      }, { passive: false });

      this.canvas.addEventListener('dblclick', () => {
        if (!this._lastRendered2D) this.resetView();
      });
    }

    setCamera(yaw, pitch, zoom, snap = true) {
      if (Number.isFinite(yaw)) this.targetYaw = yaw;
      if (Number.isFinite(pitch)) this.targetPitch = clamp(pitch, 0.24, 1.18);
      if (Number.isFinite(zoom)) this.targetZoom = clamp(zoom, 0.76, 1.42);
      if (snap) {
        this.yaw = this.targetYaw;
        this.pitch = this.targetPitch;
        this.zoom = this.targetZoom;
      }
      this._notifyWake();
    }

    resetView() {
      this.targetYaw = -0.44;
      this.targetPitch = 0.50;
      this.targetZoom = 1.0;
      if (this.cb.onCameraChange) {
        this.cb.onCameraChange({ yaw: this.targetYaw, pitch: this.targetPitch, zoom: this.targetZoom, immediate: true });
      }
      this._notifyWake();
    }

    setFilterMode(mode) {
      this.filterMode = mode;
      this._notifyWake();
    }

    _ensureSmooth(cores) {
      if (this.smoothCores.length !== cores.length ||
          cores.some((c, i) => c.index !== this.smoothCores[i].index || c.cluster !== this.smoothCores[i].cluster)) {
        this._layoutCache = null;
        this.smoothCores = cores.map(c => ({
          index: c.index,
          cluster: c.cluster,
          user: c.userPct || 0,
          kernel: (c.kernelPurePct || 0) + (c.dpcPct || 0) + (c.isrPct || 0),
          total: c.totalPct || 0,
          peak: c.totalPct || 0,
          peakHold: 0.45,
          peakVel: 0,
          peakAlpha: 0,
          lift: 0,
          displayTotal: c.totalPct || 0,
          displayUser: c.userPct || 0,
          displayKernel: (c.kernelPurePct || 0) + (c.dpcPct || 0) + (c.isrPct || 0),
          _textInit: false
        }));
      }
    }

    _stepPeakState(sc, safeDt, snapImmediate, dimmed) {
      if (snapImmediate) {
        sc.peak = sc.total;
        sc.peakHold = 0.45;
        sc.peakVel = 0;
        sc.peakAlpha = 0;
        return;
      }
      // Track rendered smooth bar sc.total (never future targetT) so rising bars never spawn ghost peaks ahead of them.
      if (sc.total >= sc.peak) {
        sc.peak = sc.total;
        sc.peakHold = 0.45;
        sc.peakVel = 0;
      } else if (sc.peakHold > 0) {
        sc.peakHold = Math.max(0, sc.peakHold - safeDt);
      } else {
        sc.peakVel = Math.min(38, (sc.peakVel || 0) + 46 * safeDt);
        sc.peak = Math.max(sc.total, sc.peak - sc.peakVel * safeDt);
        if (sc.peak <= sc.total + 0.05) {
          sc.peak = sc.total;
          sc.peakVel = 0;
        }
      }
      const gap = sc.peak - sc.total;
      let targetAlpha = sc.peakAlpha || 0;
      if (dimmed) {
        targetAlpha = 0;
      } else if (gap > peakVisibleGap) {
        targetAlpha = 1;
      } else if (gap <= 1.2) {
        targetAlpha = 0;
      }
      const tauAlpha = targetAlpha > (sc.peakAlpha || 0) ? 0.16 : 0.36;
      const aStep = expSmoothingAlpha(safeDt, tauAlpha);
      sc.peakAlpha = (sc.peakAlpha || 0) + (targetAlpha - (sc.peakAlpha || 0)) * aStep;
      if (targetAlpha === 0 && sc.peakAlpha < 0.012) sc.peakAlpha = 0;
      if (targetAlpha === 1 && sc.peakAlpha > 0.992) sc.peakAlpha = 1;
    }

    _computeLayout(cores, aspect) {
      // Add column spacing on wide cards without stretching individual cores.
      const extra = clamp((aspect - 1.8) * 1.6, 0, 1.4);
      if (this._layoutCache?.extra === extra) return this._layoutCache;

      const pCores = cores.filter(c => c.cluster === 'P');
      const eCores = cores.filter(c => c.cluster === 'E');
      const isHetero = pCores.length > 0 && eCores.length > 0;
      const positions = new Map();
      const plates = [];

      if (isHetero) {
        const placeCluster = (list, xMin, xMax, zSpan, label, accentKey) => {
          const n = list.length;
          const cols = Math.min(4, Math.max(2, Math.ceil(Math.sqrt(n * 1.4))));
          const rows = Math.max(1, Math.ceil(n / cols));
          const spanX = xMax - xMin;
          const stepX = spanX / Math.max(1, cols);
          const stepZ = (zSpan * 2) / Math.max(1, rows);
          const hw = Math.min(0.44, Math.min(stepX, stepZ) * 0.31);

          plates.push({ x0: xMin - 0.15, x1: xMax + 0.15, z0: -zSpan - 0.15, z1: zSpan + 0.15, cols, rows, label, accentKey });
          list.forEach((c, idx) => {
            const col = idx % cols;
            const row = Math.floor(idx / cols);
            const gx = xMin + (col + 0.5) * stepX;
            const gz = -zSpan + (row + 0.5) * stepZ;
            positions.set(c.index, { gx, gz, halfW: hw });
          });
        };

        placeCluster(pCores, -5.2 - extra, -0.5, 2.0, `P核 · ${pCores.length}`, 'cpuP');
        placeCluster(eCores, 0.5, 5.2 + extra, 2.2, `E核 · ${eCores.length}`, 'cpuE');
      } else {
        const n = Math.max(1, cores.length);
        const cols = Math.min(8, Math.max(2, Math.ceil(Math.sqrt(n * 1.6))));
        const rows = Math.max(1, Math.ceil(n / cols));
        const xSpan = 4.9 + extra;
        const zSpan = 2.15;
        const stepX = (xSpan * 2) / cols;
        const stepZ = (zSpan * 2) / rows;
        const hw = Math.min(0.40, Math.min(stepX, stepZ) * 0.31);

        plates.push({ x0: -xSpan - 0.18, x1: xSpan + 0.18, z0: -zSpan - 0.18, z1: zSpan + 0.18, cols, rows, label: `逻辑核心 · ${n}`, accentKey: 'cpuP' });
        cores.forEach((c, idx) => {
          const col = idx % cols;
          const row = Math.floor(idx / cols);
          positions.set(c.index, {
            gx: -xSpan + (col + 0.5) * stepX,
            gz: -zSpan + (row + 0.5) * stepZ,
            halfW: hw
          });
        });
      }

      this._layoutCache = { positions, plates, extra };
      return this._layoutCache;
    }

    _render2DCompact(ctx, w, h, cores, palette, coreAlpha, safeDt, snapImmediate, updateText, peakThreshold) {
      this._lastRendered2D = true;
      this.hitItems = [];

      let maxCoreDelta = 0;
      let maxPeakGapPct = 0;
      let maxPeakAlpha = 0;
      for (let i = 0; i < cores.length; i++) {
        const c = cores[i];
        const sc = this.smoothCores[i];
        const targetK = (c.kernelPurePct || 0) + (c.dpcPct || 0) + (c.isrPct || 0);
        const targetU = c.userPct || 0;
        const targetT = c.totalPct || 0;
        const isSelected = this.selectedCore === c.index;
        const dimmed = (this.selectedCore !== null && !isSelected) ||
          (this.filterMode === 'P' && c.cluster !== 'P') ||
          (this.filterMode === 'E' && c.cluster !== 'E');
        maxCoreDelta = Math.max(maxCoreDelta, Math.abs(targetT - sc.total), Math.abs(targetK - sc.kernel), Math.abs(targetU - sc.user));
        if (snapImmediate) {
          sc.user = targetU;
          sc.kernel = targetK;
          sc.total = targetT;
        } else {
          sc.user += (targetU - sc.user) * coreAlpha;
          sc.kernel += (targetK - sc.kernel) * coreAlpha;
          sc.total += (targetT - sc.total) * coreAlpha;
        }
        sc.lift = 0;
        this._stepPeakState(sc, safeDt, snapImmediate, dimmed);
        if (!dimmed) maxPeakGapPct = Math.max(maxPeakGapPct, sc.peak - sc.total);
        maxPeakAlpha = Math.max(maxPeakAlpha, sc.peakAlpha || 0);
        if (updateText || !sc._textInit) {
          sc.displayTotal = sc.total;
          sc.displayUser = sc.user;
          sc.displayKernel = sc.kernel;
          sc._textInit = true;
        }
      }

      const n = cores.length;
      const pad = 5;
      const usableW = Math.max(20, w - pad * 2);
      const usableH = Math.max(20, h - pad * 2);
      const gap = usableW < 380 ? 3 : 4;

      let cols, rows;
      if (n <= 24) {
        rows = n <= 4 ? 1 : 2;
        cols = Math.ceil(n / rows);
        const testW = (usableW - gap * (cols - 1)) / cols;
        if (rows === 2 && testW < 30 && n > 6) {
          rows = 3;
          cols = Math.ceil(n / rows);
        }
      } else {
        rows = Math.min(4, Math.max(2, Math.ceil(n / 10)));
        cols = Math.ceil(n / rows);
      }

      const dense = (usableW + gap) / cols < 22 + gap || (usableH + gap) / rows < 18 + gap;
      if (dense) {
        cols = Math.min(n, Math.ceil(Math.sqrt(n * usableW / usableH)));
        rows = Math.ceil(n / cols);
      }
      const spacing = dense ? 1 : gap;
      const cellW = (usableW + spacing) / cols - spacing;
      const cellH = (usableH + spacing) / rows - spacing;

      for (let i = 0; i < n; i++) {
        const c = cores[i];
        const sc = this.smoothCores[i];
        const col = i % cols;
        const row = Math.floor(i / cols);
        const rawX = pad + col * (cellW + spacing);
        const rawY = pad + row * (cellH + spacing);
        const rx = Math.floor(rawX) + 0.5;
        const ry = Math.floor(rawY) + 0.5;
        const rw = Math.max(1, Math.floor(cellW) - (dense ? 0 : 1));
        const rh = Math.max(1, Math.floor(cellH) - (dense ? 0 : 1));

        const isSelected = this.selectedCore === c.index;
        const isHover = this.hoverCore === c.index;
        const dimmed = (this.selectedCore !== null && !isSelected) ||
          (this.filterMode === 'P' && c.cluster !== 'P') ||
          (this.filterMode === 'E' && c.cluster !== 'E');

        const barColor = sc.total >= 88
          ? palette.danger
          : (sc.total >= 65 ? palette.warning : (c.cluster === 'E' ? palette.cpuE : palette.cpuP));
        const fillRatio = clamp(sc.total / 100, 0, 1);

        this.hitItems.push({
          coreIndex: c.index,
          polys: [[[rx, ry], [rx + rw, ry], [rx + rw, ry + rh], [rx, ry + rh]]]
        });

        if (dense) {
          const height = Math.round(rh * fillRatio);
          ctx.fillStyle = dimmed ? palette.surface : palette.dataTrack;
          ctx.fillRect(rx - 0.5, ry - 0.5, rw, rh);
          ctx.fillStyle = dimmed ? rgba(barColor, 0.35, palette) : barColor;
          ctx.fillRect(rx - 0.5, ry + rh - height - 0.5, rw, height);
          if (sc.peakAlpha > 0.01) {
            const peakHeight = Math.max(1, Math.round(rh * clamp(sc.peak / 100, 0, 1)));
            ctx.fillStyle = rgba(palette.accent, sc.peakAlpha, palette);
            ctx.fillRect(rx - 0.5, ry + rh - peakHeight - 0.5, rw, 1);
          }
          if (isSelected || isHover) {
            ctx.strokeStyle = isSelected ? palette.accent : palette.text;
            ctx.lineWidth = 1;
            ctx.strokeRect(rx, ry, rw - 1, rh - 1);
          }
          continue;
        }
        ctx.fillStyle = dimmed ? palette.canvas : palette.surfaceRaised;
        ctx.beginPath();
        roundedPath(ctx, rx, ry, rw, rh, 4);
        ctx.fill();

        ctx.strokeStyle = isSelected
          ? palette.accent
          : (isHover ? palette.borderControl : (dimmed ? rgba(palette.border, 0.5, palette) : palette.border));
        ctx.lineWidth = isSelected ? 1.6 : (isHover ? 1.2 : 1.0);
        ctx.beginPath();
        roundedPath(ctx, rx, ry, rw, rh, 4);
        ctx.stroke();

        const textAlpha = dimmed ? 0.45 : 1.0;
        const shortLabel = c.label || `${c.cluster || 'C'}${c.index}`;
        const pctStr = `${Math.round(sc.displayTotal)}%`;
        const cx = rx + rw * 0.5;
        const barH = rh >= 56 ? 5 : (rh < 26 ? 3 : 4);
        const barPadX = Math.min(4, Math.max(2, rw * 0.08));
        const barY = Math.floor(ry + rh - barH - (rh < 26 ? 2 : 3));
        const upperH = Math.max(10, barY - ry);

        if (rh >= 32 && rw >= 26) {
          const lblFontPx = rh >= 56 ? 10 : 9;
          const valFontPx = rh >= 56 && rw >= 36 ? 12.5 : (rw >= 36 ? 11 : 10);
          const midY = ry + upperH * 0.5;
          const lblY = rh >= 56 ? (midY - 5) : (ry + Math.max(10, upperH * 0.38));
          const valY = rh >= 56 ? (midY + 11) : (ry + Math.max(21, upperH * 0.82));
          ctx.font = `600 ${lblFontPx}px "Cascadia Code", Consolas, monospace`;
          ctx.textAlign = 'center';
          ctx.fillStyle = rgba(palette.textMuted, textAlpha, palette);
          ctx.fillText(shortLabel, cx, lblY, rw - 4);

          ctx.font = `700 ${valFontPx}px "Cascadia Code", Consolas, monospace`;
          ctx.fillStyle = rgba(palette.text, textAlpha, palette);
          ctx.fillText(pctStr, cx, valY, rw - 4);
        } else {
          ctx.font = '700 9.5px "Cascadia Code", Consolas, monospace';
          ctx.textAlign = 'center';
          ctx.fillStyle = rgba(palette.text, textAlpha, palette);
          ctx.fillText(pctStr, cx, ry + upperH * 0.5 + 3.5, rw - 2);
        }

        const trackX = Math.floor(rx + barPadX);
        const trackW = Math.max(4, Math.floor(rw - barPadX * 2));
        ctx.fillStyle = palette.dataTrack;
        ctx.beginPath();
        roundedPath(ctx, trackX, barY, trackW, barH, 2);
        ctx.fill();

        if (fillRatio > 0.004) {
          const fillW = Math.max(2, fillRatio * trackW);
          ctx.fillStyle = dimmed ? rgba(barColor, 0.35, palette) : barColor;
          ctx.beginPath();
          roundedPath(ctx, trackX, barY, fillW, barH, 2);
          ctx.fill();
        }

        const peakVis2D = sc.peakAlpha || 0;
        if (peakVis2D > 0.01) {
          const peakRatio = clamp(Math.max(sc.total, sc.peak) / 100, 0, 1);
          const peakX = Math.floor(clamp(trackX + peakRatio * trackW, trackX + 1, trackX + trackW - 1)) + 0.5;
          ctx.strokeStyle = rgba(palette.accent, 0.88 * peakVis2D, palette);
          ctx.lineWidth = 1.5;
          ctx.beginPath();
          ctx.moveTo(peakX, barY - 1);
          ctx.lineTo(peakX, barY + barH + 1);
          ctx.stroke();
        }
      }
      ctx.textAlign = 'left';

      const stillNeeds = !snapImmediate && (maxCoreDelta > 0.25 || maxPeakGapPct > peakThreshold || maxPeakAlpha > 0.01);
      if (!stillNeeds && !snapImmediate) {
        for (let i = 0; i < n; i++) {
          const c = cores[i];
          const sc = this.smoothCores[i];
          sc.user = c.userPct || 0;
          sc.kernel = (c.kernelPurePct || 0) + (c.dpcPct || 0) + (c.isrPct || 0);
          sc.total = c.totalPct || 0;
          sc.peak = sc.total;
          sc.peakHold = 0.45;
          sc.peakVel = 0;
          sc.peakAlpha = 0;
        }
      }
      return stillNeeds;
    }

    /**
     * Renders one frame and returns `true` if further damping frames are still needed.
     * Supports both (cores, palette, dt, reducedMotion, opts) and (cores, palette, opts).
     */
    render(cores, palette, dt, reducedMotion, opts) {
      if (dt && typeof dt === 'object') {
        opts = dt;
        dt = opts.dt;
        reducedMotion = opts.reducedMotion;
      }
      opts = opts || {};
      const pal = palette || getPalette();
      const safeDt = sanitizeDt(opts.dt !== undefined ? opts.dt : dt);
      const isReduced = Boolean(opts.reducedMotion !== undefined ? opts.reducedMotion : reducedMotion);
      const isSync = Boolean(opts.sync);
      const snapImmediate = isReduced || isSync;
      const updateText = opts.updateText !== false;
      const sampleIntervalMs = clamp(Number(opts.sampleIntervalMs) || 1000, 100, 5000);

      const surface = setupCanvas(this.canvas, this._sizeTracker, isSync || Boolean(opts.forceMeasure));
      if (!surface) return false;
      const { ctx, w, h } = surface;
      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);
      if (!cores || cores.length === 0) {
        ctx.save();
        ctx.fillStyle = pal.textMuted;
        ctx.font = '12px sans-serif';
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.fillText('暂无核心负载数据', w / 2, h / 2);
        ctx.restore();
        this.hitItems = [];
        this.smoothCores = [];
        if (this.hoverCore !== null) this.cb.onHover?.(null, 0, 0, 0, 0);
        this.hoverCore = null;
        return false;
      }

      this._ensureSmooth(cores);

      const tauCoreSec = clamp(sampleIntervalMs * 0.45, 55, 110) / 1000;
      const coreAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, tauCoreSec);
      const camAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.055);
      const liftAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.045);

      // At high cadence several small drops can produce one visible peak
      // inside its 450ms hold. Otherwise an invisible peak needn't keep us awake.
      const peakThreshold = sampleIntervalMs < 500 ? .1 : peakVisibleGap;
      const use2D = this.compactMode || Boolean(opts.compact) || h < 130 || w < 220;
      const prevMode = this.canvas?.dataset.renderMode || '';
      const nextMode = use2D ? '2d' : '3d';
      if (this.canvas && prevMode !== nextMode) {
        this.canvas.dataset.renderMode = nextMode;
        if (!this.dragging) {
          this.canvas.style.cursor = this.hoverCore !== null ? 'pointer' : (use2D ? 'default' : 'grab');
        }
        if (this.cb.onModeChange) this.cb.onModeChange(nextMode);
      }
      if (use2D) {
        return this._render2DCompact(ctx, w, h, cores, pal, coreAlpha, safeDt, snapImmediate, updateText, peakThreshold);
      }

      this._lastRendered2D = false;
      if (this.dragging) {
        this.yaw = this.targetYaw;
        this.pitch = this.targetPitch;
        this.zoom += (this.targetZoom - this.zoom) * camAlpha;
      } else {
        this.yaw += (this.targetYaw - this.yaw) * camAlpha;
        this.pitch += (this.targetPitch - this.pitch) * camAlpha;
        this.zoom += (this.targetZoom - this.zoom) * camAlpha;
      }

      let maxCamDelta = Math.max(
        Math.abs(this.targetYaw - this.yaw),
        Math.abs(this.targetPitch - this.pitch),
        Math.abs(this.targetZoom - this.zoom)
      );
      if (snapImmediate || (!this.dragging && maxCamDelta <= 0.0015)) {
        this.yaw = this.targetYaw;
        this.pitch = this.targetPitch;
        this.zoom = this.targetZoom;
        maxCamDelta = 0;
      }

      const layout = this._computeLayout(cores, w / h);
      const { positions, plates } = layout;
      const maxH = 2.95;
      const hoverLift = 0.13;
      const headerH = 20;
      const cosY = Math.cos(this.yaw), sinY = Math.sin(this.yaw);
      const cosP = Math.cos(this.pitch), sinP = Math.sin(this.pitch);
      const camDist = 17.5;
      let scale = 1, cx = 0, cy = 0;
      const proj = (x, y, z) => {
        const x1 = x * cosY + z * sinY;
        const z1 = -x * sinY + z * cosY;
        const y2 = y * cosP - z1 * sinP;
        const z2 = y * sinP + z1 * cosP;
        const k = scale / (camDist - z2);
        return [cx + x1 * k, cy - y2 * k, z2];
      };

      // Bound the projected hull, not the changing load. The shell bases lie
      // inside the plate; only the lifted tops can extend beyond its footprint.
      let bounds = layout.bounds;
      if (!bounds || bounds.yaw !== this.yaw || bounds.pitch !== this.pitch) {
        let left = Infinity, right = -Infinity, top = Infinity, bottom = -Infinity;
        const include = (x, y, z) => {
          const [px, py] = proj(x, y, z);
          left = Math.min(left, px);
          right = Math.max(right, px);
          top = Math.min(top, py);
          bottom = Math.max(bottom, py);
        };
        for (const pl of plates) {
          for (const x of [pl.x0, pl.x1]) {
            for (const z of [pl.z0, pl.z1]) {
              include(x, -0.14, z);
              include(x, 0, z);
            }
          }
        }
        for (const { gx, gz, halfW } of positions.values()) {
          const r = halfW * 1.04;
          for (const x of [gx - r, gx + r]) {
            include(x, maxH + hoverLift, gz - r);
            include(x, maxH + hoverLift, gz + r);
          }
        }
        bounds = layout.bounds = { yaw: this.yaw, pitch: this.pitch, left, right, top, bottom };
      }
      const { left, right, top, bottom } = bounds;
      scale = this.zoom * Math.min((w - 8) / (right - left), (h - headerH - 8) / (bottom - top));
      cx = (w - scale * (left + right)) / 2;
      cy = (h + headerH - scale * (top + bottom)) / 2;

      const faceCross = (a, b, c) => (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);

      const drawPoly = (pts, fill, stroke, lineWidth = 1) => {
        ctx.beginPath();
        ctx.moveTo(pts[0][0], pts[0][1]);
        for (let i = 1; i < pts.length; i++) ctx.lineTo(pts[i][0], pts[i][1]);
        ctx.closePath();
        if (fill) { ctx.fillStyle = fill; ctx.fill(); }
        if (stroke) { ctx.strokeStyle = stroke; ctx.lineWidth = lineWidth; ctx.stroke(); }
      };

      // 1. Sort and draw CNC Optical Plates back-to-front by projected center camZ
      const sortedPlates = plates.map(pl => ({
        pl,
        camZ: proj((pl.x0 + pl.x1) * 0.5, -0.07, (pl.z0 + pl.z1) * 0.5)[2]
      }));
      sortedPlates.sort((a, b) => a.camZ - b.camZ);

      const plateShadowFill = pal.isLight ? pal._plateShadowLight : pal._plateShadowDark;
      for (const { pl } of sortedPlates) {
        const accentHex = pal[pl.accentKey] || pal.accent;
        const yBase = -0.14;
        const baseQuad = [proj(pl.x0, yBase, pl.z0), proj(pl.x1, yBase, pl.z0), proj(pl.x1, yBase, pl.z1), proj(pl.x0, yBase, pl.z1)];
        drawPoly(baseQuad, plateShadowFill, null);

        const topPts = [proj(pl.x0, 0, pl.z0), proj(pl.x1, 0, pl.z0), proj(pl.x1, 0, pl.z1), proj(pl.x0, 0, pl.z1)];
        const rimEdges = [
          [topPts[3], topPts[2], baseQuad[2], baseQuad[3]],
          [topPts[2], topPts[1], baseQuad[1], baseQuad[2]],
          [topPts[1], topPts[0], baseQuad[0], baseQuad[1]],
          [topPts[0], topPts[3], baseQuad[3], baseQuad[0]]
        ];
        const rimFill = rgba(accentHex, pal.isLight ? 0.20 : 0.16, pal);
        const rimStroke = rgba(accentHex, 0.36, pal);
        for (const q of rimEdges) {
          if (faceCross(q[0], q[1], q[2]) > 0) {
            drawPoly(q, rimFill, rimStroke, 0.8);
          }
        }
        drawPoly(topPts, rgba(accentHex, pal.isLight ? 0.07 : 0.06, pal), rgba(accentHex, 0.42, pal), 1.1);

        ctx.strokeStyle = rgba(accentHex, pal.isLight ? 0.16 : 0.12, pal);
        ctx.lineWidth = 0.7;
        for (let c = 1; c < pl.cols; c++) {
          const gx = pl.x0 + ((pl.x1 - pl.x0) * c) / pl.cols;
          const a = proj(gx, 0.002, pl.z0), b = proj(gx, 0.002, pl.z1);
          ctx.beginPath(); ctx.moveTo(a[0], a[1]); ctx.lineTo(b[0], b[1]); ctx.stroke();
        }
        for (let r = 1; r < pl.rows; r++) {
          const gz = pl.z0 + ((pl.z1 - pl.z0) * r) / pl.rows;
          const a = proj(pl.x0, 0.002, gz), b = proj(pl.x1, 0.002, gz);
          ctx.beginPath(); ctx.moveTo(a[0], a[1]); ctx.lineTo(b[0], b[1]); ctx.stroke();
        }
      }

      // 2. Update smooth core states & sort prisms back-to-front by camera-space Z
      const items = [];
      let maxCoreDelta = 0;
      let maxLiftDelta = 0;
      let maxPeakGapPct = 0;
      let maxPeakAlpha = 0;
      for (let i = 0; i < cores.length; i++) {
        const c = cores[i];
        const sc = this.smoothCores[i];
        const targetK = (c.kernelPurePct || 0) + (c.dpcPct || 0) + (c.isrPct || 0);
        const targetU = c.userPct || 0;
        const targetT = c.totalPct || 0;
        const isSelected = this.selectedCore === c.index;
        const isHover = this.hoverCore === c.index;
        const dimmed = (this.selectedCore !== null && !isSelected) ||
          (this.filterMode === 'P' && c.cluster !== 'P') ||
          (this.filterMode === 'E' && c.cluster !== 'E');
        const targetLift = isHover ? hoverLift : (isSelected ? 0.09 : 0);

        maxCoreDelta = Math.max(maxCoreDelta, Math.abs(targetT - sc.total), Math.abs(targetK - sc.kernel), Math.abs(targetU - sc.user));
        maxLiftDelta = Math.max(maxLiftDelta, Math.abs(targetLift - sc.lift));

        if (snapImmediate) {
          sc.user = targetU;
          sc.kernel = targetK;
          sc.total = targetT;
          sc.lift = targetLift;
        } else {
          sc.user += (targetU - sc.user) * coreAlpha;
          sc.kernel += (targetK - sc.kernel) * coreAlpha;
          sc.total += (targetT - sc.total) * coreAlpha;
          sc.lift += (targetLift - sc.lift) * liftAlpha;
        }
        this._stepPeakState(sc, safeDt, snapImmediate, dimmed);
        if (!dimmed) maxPeakGapPct = Math.max(maxPeakGapPct, sc.peak - sc.total);
        maxPeakAlpha = Math.max(maxPeakAlpha, sc.peakAlpha || 0);
        if (updateText || !sc._textInit) {
          sc.displayTotal = sc.total;
          sc.displayUser = sc.user;
          sc.displayKernel = sc.kernel;
          sc._textInit = true;
        }

        const pos = positions.get(c.index);
        if (!pos) continue;
        const centerProj = proj(pos.gx, 0.8, pos.gz);
        items.push({
          c, sc, targetU, targetK, targetT, targetLift,
          isSelected, isHover,
          gx: pos.gx, gz: pos.gz, halfW: pos.halfW, camZ: centerProj[2]
        });
      }

      items.sort((a, b) => a.camZ - b.camZ);
      this.hitItems = [];

      const baseH = 0.055;
      const availH = maxH - baseH;

      const buildBoxFaces = (gx, gz, hw, y0, y1) => {
        const b = [
          proj(gx - hw, y0, gz - hw),
          proj(gx + hw, y0, gz - hw),
          proj(gx + hw, y0, gz + hw),
          proj(gx - hw, y0, gz + hw)
        ];
        const t = [
          proj(gx - hw, y1, gz - hw),
          proj(gx + hw, y1, gz - hw),
          proj(gx + hw, y1, gz + hw),
          proj(gx - hw, y1, gz + hw)
        ];
        return [
          { name: 'front', pts: [b[3], b[2], t[2], t[3]] },
          { name: 'back',  pts: [b[1], b[0], t[0], t[1]] },
          { name: 'right', pts: [b[2], b[1], t[1], t[2]] },
          { name: 'left',  pts: [b[0], b[3], t[3], t[0]] },
          { name: 'top',   pts: [t[3], t[2], t[1], t[0]] }
        ];
      };

      let floatingBadge = null;

      for (const it of items) {
        const { c, sc, isSelected, isHover, gx, gz, halfW } = it;
        const dimmed = (this.selectedCore !== null && !isSelected) ||
          (this.filterMode === 'P' && c.cluster !== 'P') ||
          (this.filterMode === 'E' && c.cluster !== 'E');

        const alpha = dimmed ? 0.22 : 1.0;
        const lift = sc.lift;

        const kH = (clamp(sc.kernel, 0, 100) / 100) * availH;
        const uH = (clamp(sc.user, 0, 100) / 100) * availH;
        const kDraw = kH > 0.008 ? Math.min(availH, kH) : 0;
        const uDraw = uH > 0.008 ? Math.min(availH - kDraw, uH) : 0;
        const kFade = kDraw > 0 ? smoothstep(0.010, 0.14, kH) : 0;
        const uFade = uDraw > 0 ? smoothstep(0.010, 0.14, uH) : 0;
        const totH = baseH + kDraw + uDraw;
        const peakH = clamp(baseH + (clamp(sc.peak, 0, 100) / 100) * availH, baseH, maxH);
        const userColor = sc.total >= 88 ? pal.danger : (c.cluster === 'E' ? pal.cpuE : pal.cpuP);

        const shellFaces = buildBoxFaces(gx, gz, halfW * 1.04, lift, lift + maxH);
        const shellFrontPolys = [];
        const shellBackStroke = rgba(pal.borderControl, alpha * 0.14, pal);
        for (const f of shellFaces) {
          if (faceCross(f.pts[0], f.pts[1], f.pts[2]) >= 0) {
            drawPoly(f.pts, null, shellBackStroke, 0.65);
          } else {
            shellFrontPolys.push(f.pts);
          }
        }
        this.hitItems.push({ coreIndex: c.index, polys: shellFrontPolys });

        const drawSolid = (y0, y1, colorHex, segAlpha, hasTopCap) => {
          if (y1 - y0 <= 0.006 || segAlpha <= 0.005) return;
          const spec = getFacetSpec(colorHex, pal);
          const edgeStroke = rgbaFromRgb(spec.edge, segAlpha * 0.40);
          const faces = buildBoxFaces(gx, gz, halfW * 0.91, y0, y1);
          for (const f of faces) {
            if (f.name === 'top' && !hasTopCap) continue;
            if (faceCross(f.pts[0], f.pts[1], f.pts[2]) >= 0) continue;

            let fillStyle;
            if (f.name === 'top') {
              fillStyle = rgbaFromRgb(spec.top, Math.min(1, segAlpha * 1.08));
            } else {
              const fSpec = spec.faces[f.name];
              fillStyle = rgbaFromRgb(fSpec.solid, segAlpha);
            }
            drawPoly(f.pts, fillStyle, edgeStroke, 0.7);
          }
        };

        // Always draw consistent micro-pedestal y ∈ [lift, lift + 0.055]; keep top cap until segments fully fade in
        const baseAlpha = alpha * (0.42 + 0.44 * clamp((kH + uH) / 0.14, 0, 1));
        drawSolid(lift, lift + baseH, userColor, baseAlpha, kFade < 0.85 && uFade < 0.85);

        if (kFade > 0.005) {
          drawSolid(lift + baseH, lift + baseH + kDraw, pal.cpuKernel, alpha * 0.92 * kFade, uFade < 0.85);
        }
        if (uFade > 0.005) {
          drawSolid(lift + baseH + kDraw, lift + baseH + kDraw + uDraw, userColor, alpha * 0.90 * uFade, true);
        }

        const peakVis = sc.peakAlpha || 0;
        if (peakVis > 0.01) {
          // Rest cleanly right on top of the pillar cap (+0.008) as it finishes its gentle 360ms dissolve (including dimmed fade-out)
          const py = lift + Math.max(totH + 0.008, peakH);
          const hw = halfW * 0.91;
          const wafer = [
            proj(gx - hw, py, gz + hw),
            proj(gx + hw, py, gz + hw),
            proj(gx + hw, py, gz - hw),
            proj(gx - hw, py, gz - hw)
          ];
          drawPoly(wafer, rgba(pal.accent, 0.20 * peakVis, pal), rgba(pal.accent, 0.80 * peakVis, pal), 1.1);
        }

        const shellFill = rgba(isSelected ? pal.accent : pal.text, (isSelected ? 0.08 : (isHover ? 0.05 : 0.015)) * alpha, pal);
        const shellStroke = rgba(isSelected ? pal.accent : pal.borderControl, alpha * (isSelected ? 0.88 : (isHover ? 0.55 : 0.25)), pal);
        const shellLineW = isSelected ? 1.35 : 0.78;
        for (const pts of shellFrontPolys) {
          drawPoly(pts, shellFill, shellStroke, shellLineW);
        }

        if (isSelected || isHover) {
          const topCenter = proj(gx, lift + maxH + 0.32, gz);
          floatingBadge = {
            x: topCenter[0],
            y: topCenter[1],
            text: `${c.label} ${sc.displayTotal.toFixed(1)}% (用${sc.displayUser.toFixed(1)} 核${sc.displayKernel.toFixed(1)})`
          };
        }
      }

      // Keep labels independent of depth sorting, even when zoomed in.
      if (this.zoom > 1) {
        ctx.fillStyle = pal.canvas;
        ctx.fillRect(0, 0, w, headerH);
      }
      {
        const legendItems = [
          { color: pal.cpuP, label: '用户', line: false },
          { color: pal.cpuKernel, label: '内核', line: false },
          { color: pal.accent, label: '峰值', line: true }
        ];
        ctx.font = '600 9.5px "Segoe UI", "Microsoft YaHei UI", sans-serif';
        ctx.textAlign = 'left';
        let totalW = 0;
        const widths = legendItems.map(li => ctx.measureText(li.label).width);
        for (let i = 0; i < legendItems.length; i++) {
          totalW += widths[i] + 11 + (i > 0 ? 9 : 0);
        }
        const pillPadX = 6;
        const pillX = w - 6 - totalW - pillPadX * 2;
        const pillY = 3;
        const pillW = totalW + pillPadX * 2;
        const labelWidth = (pillX - 8) / plates.length - 12;
        ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
        let labelX = 7;
        for (let pi = 0; pi < plates.length; pi++) {
          const pl = plates[pi];
          const label = w < 280 ? pl.label.replace('核 · ', ' ') : pl.label;
          ctx.fillStyle = pal[pl.accentKey] || pal.accent;
          ctx.fillText(label, labelX, 14, labelWidth);
          labelX += Math.min(labelWidth, ctx.measureText(label).width) + 14;
        }
        ctx.font = '600 9.5px "Segoe UI", "Microsoft YaHei UI", sans-serif';
        const pillH = 16;
        ctx.fillStyle = rgba(pal.surface, 0.72, pal);
        ctx.beginPath();
        roundedPath(ctx, pillX, pillY, pillW, pillH, 4);
        ctx.fill();

        let lx = w - 6 - pillPadX;
        const ly = 11;
        for (let i = legendItems.length - 1; i >= 0; i--) {
          const li = legendItems[i];
          lx -= widths[i];
          ctx.fillStyle = rgba(pal.textMuted, 0.88, pal);
          ctx.fillText(li.label, lx, ly + 3);
          lx -= 11;
          if (li.line) {
            ctx.strokeStyle = rgba(li.color, 0.9, pal);
            ctx.lineWidth = 1.6;
            ctx.beginPath();
            ctx.moveTo(lx, ly);
            ctx.lineTo(lx + 8, ly);
            ctx.stroke();
          } else {
            ctx.fillStyle = li.color;
            ctx.fillRect(lx, ly - 3.5, 7, 7);
          }
          lx -= 9;
        }
      }

      if (floatingBadge) {
        ctx.font = '700 11px "Cascadia Code", Consolas, monospace';
        const tw = Math.min(w - 12, ctx.measureText(floatingBadge.text).width + 12);
        const th = 18;
        const bx = clamp(floatingBadge.x - tw / 2, 6, Math.max(6, w - tw - 6));
        const by = clamp(floatingBadge.y - th / 2, headerH + 1, h - th - 6);
        ctx.fillStyle = pal.surfaceRaised;
        ctx.strokeStyle = pal.accent;
        ctx.lineWidth = 1.1;
        ctx.beginPath();
        roundedPath(ctx, bx, by, tw, th, 5);
        ctx.fill();
        ctx.stroke();
        ctx.fillStyle = pal.text;
        ctx.textAlign = 'center';
        ctx.fillText(floatingBadge.text, bx + tw / 2, by + 12.5, tw - 12);
        ctx.textAlign = 'left';
      }

      const stillNeeds = !snapImmediate && (
        maxCamDelta > 0.0015 ||
        maxCoreDelta > 0.25 ||
        maxLiftDelta > 0.002 ||
        maxPeakGapPct > peakThreshold ||
        maxPeakAlpha > 0.01
      );

      if (!stillNeeds && !snapImmediate) {
        for (const it of items) {
          it.sc.user = it.targetU;
          it.sc.kernel = it.targetK;
          it.sc.total = it.targetT;
          it.sc.lift = it.targetLift;
          it.sc.peak = it.sc.total;
          it.sc.peakHold = 0.45;
          it.sc.peakVel = 0;
          it.sc.peakAlpha = 0;
        }
      }

      return stillNeeds;
    }
  }

  /* ========================================================================
     2. MemoryDualChamberViz — Twin precision dials + compact rails
        Smooths with tau = 90ms. Compare settled boundaries to the actual
        last paint, not to the previous sample: small movements add up.
     ======================================================================== */
  class MemoryDualChamberViz {
    constructor(canvas, opts = {}) {
      this.canvas = canvas;
      this.smoothMem = null;
      this._dispMem = null;
      this._painted = null;
      this._sizeTracker = createCanvasSizeTracker(canvas, opts?.onResize);
    }

    static kernelPoolGb(m) {
      return Number.isFinite(m.kernelPagedGb) && Number.isFinite(m.kernelNonPagedGb)
        ? m.kernelPagedGb + m.kernelNonPagedGb : null;
    }

    _amount(gb, compact = true) {
      return gb == null ? '—' : gb.toFixed(1) + (compact ? 'G' : ' GiB');
    }

    _compressionLabel(m, compact = true) {
      return '压缩 ' + this._amount(m.compressedGb, compact);
    }

    _inversionLabel(ctx, m, room) {
      if (m.inversionCount == null) return '高提交 —';
      if (m.inversionCount === 0) return '高提交 0 项';
      const count = `▲ ${m.inversionCount} 高提交`;
      if (m.topInversionRatio > 0) {
        const full = `${count} (${m.topInversionRatio}×)`;
        if (ctx.measureText(full).width <= room) return full;
      }
      return ctx.measureText(count).width <= room ? count : `高提交 ${m.inversionCount}`;
    }

    _capacity(used, total, compact) {
      if (used == null) return '—';
      const cap = Number.isInteger(total) ? total : total.toFixed(1);
      return compact ? `${used.toFixed(1)}/${cap}G` : `${used.toFixed(1)} / ${cap} GiB`;
    }

    // The physical rail is a composition, not two overlapping percentages.
    // In particular, unavailable compression is already counted as active.
    _bands(m, p) {
      const total = m.physicalTotalGb;
      if (!(total > 0) || m.physicalUsedGb == null) return [];
      const active = m.workingActiveGb ?? Math.max(0, m.physicalUsedGb - (m.compressedGb ?? 0) - (m.modifiedGb ?? 0));
      const standbyColor = p.forcedColors
        ? p.surface
        : rgba(p.isColorVision ? p.cpuE : p.memPhys, p.isLight ? .22 : .28, p);
      const freeColor = p.forcedColors ? p.dataTrack : rgba(p.textMuted, .07, p);
      return [
        [active / total, p.memPhys],
        [(m.compressedGb || 0) / total, p.warning],
        [(m.modifiedGb ?? 0) / total, p.cpuKernel],
        [(m.standbyGb ?? 0) / total, standbyColor, p.forcedColors ? p.text : null],
        [(m.freeGb ?? 0) / total, freeColor]
      ];
    }

    _rails(ctx, w, h, m, label, p, bands) {
      const pad = w < 190 ? 7 : 10;
      const width = w - pad * 2;
      const row = (h - (h >= 117 ? 20 : 0)) / 2;
      const thickness = clamp(Math.floor(row * .17), 5, 7);
      const draw = (i, name, used, total, ink, bands) => {
        const y = Math.min(Math.round((i + (i ? .58 : .62)) * row), h - thickness - 6);
        ctx.font = `600 ${w < 178 ? 10 : 11}px "Segoe UI", "Microsoft YaHei UI", sans-serif`;
        const reading = total > 0 ? `${name} ${this._capacity(used, total, true)}` : `${name} —`;
        const detailRoom = Math.max(width * .43, width - ctx.measureText(reading).width - 7);
        const detail = i ? this._inversionLabel(ctx, label, detailRoom) : this._compressionLabel(label);
        const right = Math.min(detailRoom, ctx.measureText(detail).width);
        ctx.textAlign = 'left';
        ctx.fillStyle = ink;
        ctx.fillText(reading, pad, y - 7, width - right - 5);
        ctx.textAlign = 'right';
        ctx.fillStyle = i && label.inversionCount > 0 ? p.warning : p.textMuted;
        ctx.fillText(detail, w - pad, y - 7, right);
        ctx.save();
        ctx.beginPath();
        roundedPath(ctx, pad, y, width, thickness, thickness / 2);
        ctx.clip();
        ctx.fillStyle = p.dataTrack;
        ctx.fillRect(pad, y, width, thickness);
        let offset = pad;
        for (let bi = 0; bi < bands.length; bi++) {
          const [fraction, color, fcStandby] = bands[bi];
          const size = fraction * width;
          if (!(size > 0)) continue;
          // Clean 1px canvas micro-gap between filled composition segments (no harsh midlines).
          if (bi > 0 && bi < 4 && offset > pad + 0.5 && size >= 1.5) {
            ctx.fillStyle = p.canvas;
            ctx.fillRect(Math.round(offset) - 0.5, y, 1, thickness);
          }
          ctx.fillStyle = color;
          ctx.fillRect(offset, y, size, thickness);
          if (fcStandby) {
            ctx.fillStyle = fcStandby;
            ctx.fillRect(offset, y + (thickness - 1.5) / 2, size, 1.5);
            ctx.strokeStyle = fcStandby;
            ctx.lineWidth = 1;
            ctx.strokeRect(offset + 0.5, y + 0.5, Math.max(0, size - 1), Math.max(0, thickness - 1));
          }
          offset += size;
        }
        if (p.forcedColors) {
          ctx.fillStyle = p.text;
          ctx.fillRect(pad, y, width, 1);
          ctx.fillRect(pad, y + thickness - 1, width, 1);
        }
        ctx.restore();
        if (i && m.physicalTotalGb > 0 && m.commitLimitGb >= m.physicalTotalGb) {
          const x = Math.round(pad + width * m.physicalTotalGb / m.commitLimitGb);
          ctx.fillStyle = p.canvas;
          ctx.fillRect(x - 1.5, y, 3, thickness);
          ctx.fillStyle = p.warning;
          ctx.fillRect(x - 0.75, y - 1, 1.5, thickness + 1);
          const tip = y + thickness;
          ctx.beginPath();
          ctx.moveTo(x, tip);
          ctx.lineTo(x - 3.5, tip + 4.5);
          ctx.lineTo(x + 3.5, tip + 4.5);
          ctx.closePath();
          ctx.fill();
        }
      };
      draw(0, '物理', label.physicalUsedGb, label.physicalTotalGb, p.memPhys, bands);
      const commitColor = label.commitPct >= 82 ? p.danger : p.memCommit;
      draw(1, '提交', label.commitChargeGb, label.commitLimitGb, commitColor,
        m.commitLimitGb > 0 ? [[m.commitChargeGb / m.commitLimitGb, commitColor]] : []);
      if (h >= 117) {
        ctx.textAlign = 'left';
        ctx.fillStyle = p.textMuted;
        const available = !(label.physicalTotalGb > 0) ? '可用 —'
          : label.hasDetailedStandbySplit ? '空闲 ' + this._amount(label.freeGb)
          : '可用 ' + this._amount(label.standbyGb);
        ctx.fillText(`内核 ${this._amount(label.kernelPoolGb)} · ${available}`, pad, h - 7, width);
      }
    }

    _dials(ctx, w, h, m, label, p, bands) {
      const col = w / 2;
      const availTop = 8;
      const availBottom = h - 46;
      const availH = Math.max(40, availBottom - availTop);
      const r = clamp(Math.min((col - 30) / 2, availH / 1.78), 22, 110);
      const band = clamp(r * .145, 5.5, 9.5);
      const topExt = r + band * .5 + 7;
      const botExt = topExt * .613;
      const cy = availTop + (availH - (topExt + botExt)) / 2 + topExt;
      const start = .79 * Math.PI, sweep = 1.42 * Math.PI;
      const at = fraction => start + sweep * clamp(fraction, 0, 1);
      const arc = (cx, radius, a, b, thickness, color) => {
        if (a >= b) return;
        ctx.beginPath();
        ctx.arc(cx, cy, radius, at(a), at(b));
        ctx.lineWidth = thickness;
        ctx.strokeStyle = color;
        ctx.stroke();
      };
      const radial = (cx, fraction, from, to) => {
        const theta = at(fraction), u = Math.cos(theta), v = Math.sin(theta);
        ctx.moveTo(cx + u * from, cy + v * from);
        ctx.lineTo(cx + u * to, cy + v * to);
      };
      const marker = (cx, fraction, color, thick = 1.5, padEdge = 0.5) => {
        ctx.beginPath();
        radial(cx, fraction, r - band * .5 - padEdge, r + band * .5 + padEdge);
        ctx.strokeStyle = p.canvas; ctx.lineWidth = thick + 1.8; ctx.stroke();
        ctx.strokeStyle = color; ctx.lineWidth = thick; ctx.stroke();
      };
      const draw = (cx, physical) => {
        const total = physical ? m.physicalTotalGb : m.commitLimitGb;
        const amount = physical ? m.physicalUsedGb : m.commitChargeGb;
        const fraction = total > 0 ? clamp(amount / total, 0, 1) : 0;
        const color = physical ? p.memPhys : label.commitPct >= 82 ? p.danger : p.memCommit;
        const pct = physical ? label.physicalUsedPct : label.commitPct;
        ctx.lineCap = 'butt';
        // Clean flat backing track
        arc(cx, r, 0, 1, band, p.dataTrack);
        const gapFrac = 1 / Math.max(40, r * sweep);
        if (physical) {
          let cursor = 0;
          for (let bi = 0; bi < bands.length; bi++) {
            const [size, ink, fcStandby] = bands[bi];
            if (size <= 0) continue;
            const segStart = bi > 0 && bi < 4 && cursor > 0 && size > gapFrac * 2 ? cursor + gapFrac * 0.5 : cursor;
            const segEnd = cursor + size;
            if (bi > 0 && bi < 4 && cursor > 0 && size > gapFrac * 2) {
              arc(cx, r, cursor - gapFrac * 0.5, segStart, band, p.canvas);
            }
            arc(cx, r, segStart, segEnd, band, ink);
            if (fcStandby) {
              arc(cx, r, segStart, segEnd, 1.5, fcStandby);
              ctx.beginPath();
              radial(cx, segStart, r - band * .5, r + band * .5);
              radial(cx, segEnd, r - band * .5, r + band * .5);
              ctx.lineWidth = 1;
              ctx.strokeStyle = fcStandby;
              ctx.stroke();
            }
            cursor = segEnd;
          }
        } else {
          arc(cx, r, 0, fraction, band, color);
        }
        if (p.forcedColors) {
          arc(cx, r - band * .5, 0, 1, 1, p.text);
          arc(cx, r + band * .5, 0, 1, 1, p.text);
        }
        // Subtle 21-tick outer micro-scale (5 major at 25% steps, 16 quiet minor)
        for (let major = 0; major < 2; major++) {
          ctx.beginPath();
          for (let i = 0; i <= 20; i++) {
            if (Number(i % 5 === 0) !== major) continue;
            radial(cx, i / 20, r + band / 2 + 2.5, r + band / 2 + (major ? 6.5 : 4.5));
          }
          ctx.lineWidth = major ? 1.15 : 0.9;
          ctx.strokeStyle = p.forcedColors ? p.text : rgba(p.textMuted, major ? .44 : .20, p);
          ctx.stroke();
        }
        // Flush radial leading hairline aligned to actual drawn used-band end
        const leadFraction = physical && bands.length >= 3
          ? clamp((bands[0][0] || 0) + (bands[1][0] || 0) + (bands[2][0] || 0), 0, 1)
          : fraction;
        if (leadFraction > 0 && leadFraction < 1) {
          ctx.beginPath();
          radial(cx, leadFraction, r - band * .5, r + band * .5);
          ctx.strokeStyle = p.forcedColors ? p.text : rgba(p.text, p.isLight ? .82 : .90, p);
          ctx.lineWidth = 1.5;
          ctx.stroke();
        }
        if (!physical && m.physicalTotalGb > 0 && total >= m.physicalTotalGb) {
          const cap = m.physicalTotalGb / total, angle = at(cap);
          marker(cx, cap, p.warning, 1.5, 0.5);
          ctx.save();
          ctx.translate(cx, cy);
          ctx.rotate(angle);
          const x = r + band / 2 + 1.5;
          ctx.beginPath();
          ctx.moveTo(x, 0);
          ctx.lineTo(x + 5, -3.5);
          ctx.lineTo(x + 5, 3.5);
          ctx.closePath();
          ctx.fillStyle = p.warning;
          ctx.fill();
          ctx.restore();
        }
        const inner = (r - band / 2 - 6) * 1.87;
        ctx.textAlign = 'center';
        ctx.font = `600 ${clamp(r * .22, 10, 12)}px "Segoe UI", "Microsoft YaHei UI", sans-serif`;
        ctx.fillStyle = color;
        ctx.fillText(physical ? '物理内存' : '虚拟提交', cx, cy - r * .20, inner);
        ctx.font = `700 ${clamp(r * .38, 14, 24)}px "Segoe UI", "Microsoft YaHei UI", sans-serif`;
        ctx.fillStyle = !physical && label.commitPct >= 82 ? p.danger : p.text;
        ctx.fillText(total > 0 && Number.isFinite(pct) ? pct.toFixed(1) + '%' : '—', cx, cy + r * .24, inner);
        ctx.font = `600 ${col < 139 ? 11 : 12}px "Cascadia Code", Consolas, monospace`;
        ctx.fillStyle = p.text;
        const capacity = this._capacity(physical ? label.physicalUsedGb : label.commitChargeGb,
          physical ? label.physicalTotalGb : label.commitLimitGb, false);
        ctx.fillText(total > 0 ? capacity : physical ? '物理 —' : '提交 —', cx, h - 33, col - 16);
      };
      ctx.fillStyle = p.forcedColors ? p.text : rgba(p.border, .75, p);
      ctx.fillRect(10, h - 24, w - 20, 1);
      draw(col * .5, true);
      draw(col * 1.5, false);
      ctx.font = '600 11px "Segoe UI", "Microsoft YaHei UI", sans-serif';
      const leftGib = this._compressionLabel(label, false);
      const rightGib = this._inversionLabel(ctx, label, w - ctx.measureText(leftGib).width - 24);
      const roomGib = w - 24 - ctx.measureText(rightGib).width;
      const fullGib = leftGib + ' · 内核 ' + this._amount(label.kernelPoolGb, false);
      const leftCompact = this._compressionLabel(label, true);
      const rightCompact = this._inversionLabel(ctx, label, w - ctx.measureText(leftCompact).width - 24);
      const roomCompact = w - 24 - ctx.measureText(rightCompact).width;
      const fullCompact = leftCompact + ' · 内核 ' + this._amount(label.kernelPoolGb, true);
      const useFullGib = ctx.measureText(fullGib).width <= roomGib;
      const left = useFullGib ? leftGib : leftCompact;
      const right = useFullGib ? rightGib : rightCompact;
      const room = useFullGib ? roomGib : roomCompact;
      const bottomText = useFullGib ? fullGib : (ctx.measureText(fullCompact).width <= roomCompact ? fullCompact : leftCompact);
      ctx.fillStyle = p.textMuted;
      ctx.textAlign = 'left';
      ctx.fillText(bottomText, 10, h - 8, room);
      ctx.fillStyle = label.inversionCount > 0 ? p.warning : p.textMuted;
      ctx.textAlign = 'right';
      ctx.fillText(right, w - 10, h - 8, w - 30 - ctx.measureText(left).width);
    }

    render(mem, palette, opts = {}) {
      if (!mem) return false;
      const pal = palette || getPalette();
      const safeDt = sanitizeDt(opts.dt);
      const previous = this.smoothMem;
      const compactReq = Boolean(opts.compact);

      const copyFields = (m) => ({
        workingActiveGb: m.workingActiveGb ?? null,
        compressedGb: m.compressedGb ?? null,
        modifiedGb: m.modifiedGb ?? null,
        // Without a detailed split this band represents ALL available pages.
        standbyGb: (m.hasDetailedStandbySplit === false ? m.physicalAvailableGb : m.standbyGb) ?? null,
        freeGb: m.hasDetailedStandbySplit === false ? null : m.freeGb ?? null,
        physicalUsedGb: m.physicalUsedGb ?? null,
        physicalUsedPct: m.physicalUsedPct ?? (m.physicalTotalGb > 0 && m.physicalUsedGb != null ? m.physicalUsedGb * 100 / m.physicalTotalGb : null),
        physicalTotalGb: m.physicalTotalGb || 0,
        commitChargeGb: m.commitChargeGb ?? null,
        commitLimitGb: m.commitLimitGb || 0,
        kernelPoolGb: MemoryDualChamberViz.kernelPoolGb(m),
        commitPct: m.commitPct ?? (m.commitLimitGb > 0 && m.commitChargeGb != null ? m.commitChargeGb * 100 / m.commitLimitGb : null),
        inversionCount: m.inversionCount ?? null,
        topInversionRatio: Number.isFinite(m.topInversionRatio) && m.topInversionRatio > 0 ? m.topInversionRatio : 0,
        hasDetailedStandbySplit: Boolean(m.hasDetailedStandbySplit)
      });

      const target = copyFields(mem);
      // Unknown compression is already included in active memory. Never tween
      // a partition across a change of accounting basis.
      const tlSurface = setupCanvas(this.canvas, this._sizeTracker, Boolean(opts.sync || opts.forceMeasure));
      if (!tlSurface) return false;
      const { ctx, w, h, dpr, resized } = tlSurface;
      const basisChanged = previous && (
        (target.compressedGb == null) !== (previous.compressedGb == null) ||
        (target.modifiedGb == null) !== (previous.modifiedGb == null) ||
        (target.workingActiveGb == null) !== (previous.workingActiveGb == null) ||
        (target.standbyGb == null) !== (previous.standbyGb == null) ||
        (target.freeGb == null) !== (previous.freeGb == null) ||
        target.hasDetailedStandbySplit !== previous.hasDetailedStandbySplit ||
        (target.physicalUsedGb == null) !== (previous.physicalUsedGb == null) ||
        (target.commitChargeGb == null) !== (previous.commitChargeGb == null) ||
        (target.physicalTotalGb > 0) !== (previous.physicalTotalGb > 0) ||
        (target.commitLimitGb > 0) !== (previous.commitLimitGb > 0));
      const snapImmediate = Boolean(resized || opts.sync || opts.reducedMotion || basisChanged);
      const updateText = opts.updateText !== false ||
        (target.kernelPoolGb == null) !== (this._dispMem?.kernelPoolGb == null) ||
        (target.inversionCount == null) !== (this._dispMem?.inversionCount == null) ||
        (target.topInversionRatio > 0) !== (this._dispMem?.topInversionRatio > 0);
      if (!this.smoothMem || snapImmediate) {
        this.smoothMem = { ...target };
      }

      const alpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.090);
      const sm = this.smoothMem;
      const isCompact = (compactReq && h < 150) || h < 136 || w < 216;
      // Bound motion by the largest actual boundary change in either dial or rail.
      // Absolute GiB thresholds over-animate large-memory machines.
      const ratio = (value, total) => total > 0 ? clamp(value / total, 0, 1) : 0;
      const commitRatio = (m, key) => ratio(m[key], m.commitLimitGb);
      let maxDelta = Math.max(
        Math.abs(ratio(sm.physicalUsedGb, sm.physicalTotalGb) - ratio(target.physicalUsedGb, target.physicalTotalGb)),
        Math.abs(commitRatio(sm, 'commitChargeGb') - commitRatio(target, 'commitChargeGb')),
        Math.abs(commitRatio(sm, 'physicalTotalGb') - commitRatio(target, 'physicalTotalGb')));
      let from = 0, to = 0;
      const segments = target.compressedGb == null
        ? ['workingActiveGb', 'modifiedGb', 'standbyGb', 'freeGb']
        : ['workingActiveGb', 'compressedGb', 'modifiedGb', 'standbyGb', 'freeGb'];
      for (const k of segments) {
        from += sm[k];
        to += target[k];
        maxDelta = Math.max(maxDelta, Math.abs(ratio(from, sm.physicalTotalGb) - ratio(to, target.physicalTotalGb)));
      }
      const settled = snapImmediate || maxDelta * (isCompact ? w : h) * dpr < 0.5;
      if (settled) {
        Object.assign(sm, target);
      } else {
        for (const k of [...segments, 'physicalUsedGb', 'physicalTotalGb', 'commitChargeGb', 'commitLimitGb', 'commitPct']) {
          if (target[k] != null) sm[k] += (target[k] - sm[k]) * alpha;
        }
        sm.hasDetailedStandbySplit = target.hasDetailedStandbySplit;
      }

      if (!this._dispMem || updateText || snapImmediate) {
        this._dispMem = { ...target };
      }
      const disp = this._dispMem;

      const bands = this._bands(sm, pal);
      if (settled) {
        // Labels use one decimal; denominators and the pressure threshold
        // also control the reference marker and ink independently of rounding.
        const sig = [w, h, dpr, isCompact, pal.key, sm.hasDetailedStandbySplit,
          sm.physicalTotalGb, sm.commitLimitGb, disp.physicalTotalGb, disp.commitLimitGb,
          disp.inversionCount, disp.topInversionRatio, disp.commitPct >= 82,
          disp.physicalUsedGb?.toFixed(1), disp.commitChargeGb?.toFixed(1),
          disp.physicalUsedPct?.toFixed(1), disp.commitPct?.toFixed(1),
          disp.compressedGb?.toFixed(1), disp.kernelPoolGb?.toFixed(1),
          disp.standbyGb?.toFixed(1), disp.freeGb?.toFixed(1)].join('|');
        const edges = [ratio(sm.physicalUsedGb, sm.physicalTotalGb), commitRatio(sm, 'commitChargeGb')];
        let end = 0;
        for (const [size] of bands) edges.push(end += Math.max(0, size));
        const last = this._painted;
        if (!resized && !basisChanged && last?.sig === sig && last.palette === pal && edges.length === last.edges.length) {
          // Outer pointer travel is bounded by half a column times the sweep.
          // Sync and reduced-motion paints must land exactly on their targets.
          const travel = dpr * (isCompact ? w : w / 4 * 1.42 * Math.PI);
          const limit = snapImmediate ? 0 : .5 / travel;
          if (edges.every((x, i) => Math.abs(x - last.edges[i]) <= limit &&
              (x > 0) === (last.edges[i] > 0) && (x < 1) === (last.edges[i] < 1))) return false;
        }
        this._painted = { sig, palette: pal, edges };
      } else {
        this._painted = null;
      }

      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);

      const mode = isCompact ? 'rails' : 'dials';
      if (this.canvas.dataset.layout !== mode) this.canvas.dataset.layout = mode;
      ctx.save();
      if (isCompact) this._rails(ctx, w, h, sm, disp, pal, bands);
      else this._dials(ctx, w, h, sm, disp, pal, bands);
      ctx.restore();
      return !settled;
    }
  }

  /* ========================================================================
     3–4. DiskOscilloscopeViz / NetworkSpectrumViz — 30s wall-clock scopes
        Host timestamps, real sample vertices and a damped vertical scale.
     ======================================================================== */
  const validRate = value => Number.isFinite(value) && value >= 0;
  const diskLogVal = mb => validRate(mb) ? Math.log10(1 + mb) : null;
  function diskRateLabel(mb, digits = 1) {
    if (!validRate(mb)) return '—';
    if (mb === 0 || mb * 1024 >= 1024 - .5 * 10 ** -digits) return mb.toFixed(digits) + ' MiB/s';
    const bytes = mb * 1048576;
    if (bytes < 1023.5) return (bytes < .5 ? '<1' : bytes.toFixed(0)) + ' B/s';
    return (mb * 1024).toFixed(digits) + ' KiB/s';
  }
  // Adapters report decimal megabits/s, whereas ETW reports bytes/s.
  // Promote before rounding would produce e.g. "1000.0 KB/s".
  const netBytes = ['B/s', 'KB/s', 'MB/s', 'GB/s'];
  const netBits = ['bps', 'Kbps', 'Mbps', 'Gbps'];
  function formatNetBytes(bytesSec, unit = 'bytes') {
    if (bytesSec == null || bytesSec === '') return '—';
    const rate = Number(bytesSec) * (unit === 'bits' ? 8 : 1);
    if (!Number.isFinite(rate) || rate < 0) return '—';
    const level = rate < 999.5 ? 0 : rate < 999950 ? 1 : rate < 999950000 ? 2 : 3;
    const digits = level === 0 ? 0 : level === 3 ? 2 : 1;
    const step = level === 0 ? 1 : level === 1 ? 100 : level === 2 ? 100000 : 10000000;
    const value = Math.round(rate / step) / (digits === 0 ? 1 : digits === 1 ? 10 : 100);
    const text = value === 0 && rate > 0 ? '<1' : value.toFixed(digits);
    return text + ' ' + (unit === 'bits' ? netBits : netBytes)[level];
  }

  function formatNetMbps(mbps, unit = 'bytes') {
    return mbps == null || mbps === '' ? '—' : formatNetBytes(Number(mbps) * 125000, unit);
  }

  // C38 normally draws a short horizontal tick for a single value. Keep
  // isolated readings for numbers and peak selection, never invent a segment.
  // Callers pass a fresh series and mark breaks explicitly with v: null.
  function connectedRatePath(points, options) {
    for (let i = 0; i < points.length; i++) {
      if (!Number.isFinite(points[i - 1]?.v) && !Number.isFinite(points[i + 1]?.v)) points[i].v = null;
    }
    return root.LixingComponents.sparklinePath(points, options);
  }

  function networkPeak(history, nowMs) {
    let peak = null;
    for (const item of history) {
      if (!(item.t >= nowMs - 60000 && item.t <= nowMs)) continue;
      const down = item.downBytesSec ?? item.d, up = item.upBytesSec ?? item.u;
      if (Number.isFinite(down) && down >= 0 && (peak === null || down > peak)) peak = down;
      if (Number.isFinite(up) && up >= 0 && (peak === null || up > peak)) peak = up;
    }
    return peak;
  }

  const netLogVal = mbps => validRate(mbps) ? Math.log10(1 + mbps * 4) : null;

  // A 30 s window at 100 ms holds 301 observations. Leave room for wakeups
  // and cap both buffers independently of malformed or stalled clocks.
  const SCOPE_WINDOW = 30000;
  const MAX_LIVE_RATES = 384;
  const MAX_EXTRA_RATES = 8; // RateHistory limit per batch
  const HISTORY_GAP_MS = 1500;
  const scopeTime = (source, fallback) => Number.isFinite(source) ? source : fallback;
  function newerRateTick(timeline, frameTime) {
    const last = timeline?.[timeline.length - 1];
    return last?.timestampMs > frameTime ? last : null;
  }
  function scopeLoopback(data) {
    if (data?.loopbackDownMbps === undefined && data?.loopbackUpMbps === undefined) return undefined;
    return validRate(data.loopbackDownMbps) && validRate(data.loopbackUpMbps)
      ? data.loopbackDownMbps + data.loopbackUpMbps : null;
  }

  class RateScope {
    constructor(canvas, opts, network) {
      this.canvas = canvas;
      this.network = network;
      this._sizeTracker = createCanvasSizeTracker(canvas, opts?.onResize);
      this._log = network ? netLogVal : diskLogVal;
      this._live = [];
      this._pts = [];
      this._scalePeak = 1.5;
      this._bounds = { x: 10, width: 0, endTimestampMs: 0 };
    }

    get scopeBounds() {
      return this._bounds.endTimestampMs > 0 ? this._bounds : null;
    }

    interrupt() {
      this._breakNext = true;
    }

    // A forced view reply is not itself a sample. It may, however, carry a
    // newly completed sensor batch that was never pushed to this WebView.
    acceptReading(data) {
      const time = data?.rateTimestampMs;
      const last = this._live[this._live.length - 1];
      if (!Number.isFinite(time) || (last && time <= last.time)) return;
      if (this.network) this.pushSample(data.physicalDownMbps, data.physicalUpMbps, scopeLoopback(data), time);
      else this.pushSample(data.totalReadMbSec, data.totalWriteMbSec, time);
    }

    _push(a, b, loop, time) {
      if (!Number.isFinite(time)) return;
      const live = this._live;
      const last = live[live.length - 1];
      // Frame sequence is checked at the bridge. A clock rollback must not
      // leave a future sample blocking every new measurement.
      if (last && time < last.time) live.length = 0;
      if (last && time === last.time && a === last.a && b === last.b && loop === last.loop) return;
      if (!last || this._breakNext || time < last.time || time - last.time > HISTORY_GAP_MS ||
          validRate(last.a) !== validRate(a) || validRate(last.b) !== validRate(b) ||
          validRate(last.loop) !== validRate(loop)) this._refreshText = true;

      let drop = 0;
      while (drop < live.length && live[drop].time < time - SCOPE_WINDOW) drop++;
      if (drop) live.splice(0, drop);
      if (last && last.time === time) live.pop();
      if (live.length === MAX_LIVE_RATES) live.shift();
      const pauseAfter = this._breakNext ? last?.time : last?.time === time ? last.pauseAfter : undefined;
      live.push({ time, a, b, loop, pauseAfter });
      this._breakNext = false;
    }

    _append(time, a, b, breakBefore) {
      const i = this._count;
      const point = this._pts[i] || (this._pts[i] = {});
      point.time = time;
      point.a = this._log(a);
      point.b = this._log(b);
      point.gap = Boolean(i && (breakBefore || time - this._pts[i - 1].time > HISTORY_GAP_MS));
      this._count++;
    }

    _flushLiveBefore(time) {
      while (this._cursor < this._limit && this._live[this._cursor].time < time) {
        const item = this._live[this._cursor++];
        // A delayed history frame can locate the pause more precisely than
        // the first received push. Split there once, not at both positions.
        this._append(item.time, item.a, item.b, item.pauseAfter != null && item.pauseAfter >= this._historyBreak);
      }
    }

    _mergeReading(time, sample, breakBefore) {
      if (!Number.isFinite(time) || time < this._cutoff || time > this._anchor) return;
      const live = this._live;
      this._flushLiveBefore(time);
      if (breakBefore) this._historyBreak = time;
      // A saved summary is authoritative, even for a measured zero or null.
      if (this._cursor < this._limit && live[this._cursor].time === time) {
        const prior = live[this._cursor++].pauseAfter;
        breakBefore ||= prior != null && prior >= this._historyBreak;
      }
      const prev = this._pts[this._count - 1];
      if (prev && prev.time > time) return;
      if (prev && prev.time === time) {
        this._count--;
        breakBefore ||= prev.gap;
      }
      this._append(time, this.network ? sample.netDownMbps : sample.diskReadMbSec,
        this.network ? sample.netUpMbps : sample.diskWriteMbSec, breakBefore);
    }

    _mergeBatch(samples, through, split) {
      for (let i = 0; i < Math.min(samples.length, MAX_EXTRA_RATES); i++) {
        const sample = samples[i];
        // Pause boundaries apply to both sensors, even when the first
        // completed reading after resume belongs only to the other one.
        split ||= sample.breakBefore === true;
        if ((this.network ? sample.netSampled : sample.diskSampled) === false ||
            !Number.isFinite(sample.timestampMs) || sample.timestampMs > through) continue;
        this._mergeReading(sample.timestampMs, sample, split);
        split = false;
      }
      return split;
    }

    _collect(opts, replay, projection, newer) {
      this._count = 0;
      const ticks = replay ? opts.replayTimeline : opts.timeline;
      const end = replay ? (opts.replayTimestampMs > 0
        ? ticks.findIndex(t => t.timestampMs === opts.replayTimestampMs)
        : ticks.length - 1 - (opts.replayOffsetSec || 0)) : (ticks?.length || 0) - 1;
      const live = this._live;
      const anchor = replay ? ticks[end]?.timestampMs :
        newer?.timestampMs ?? scopeTime(opts.timestampMs, live[live.length - 1]?.time);
      this._anchor = anchor;
      this._cutoff = anchor - SCOPE_WINDOW;
      this._peak = 1.5;
      this._hasLine = false;
      if (!Number.isFinite(anchor)) return null;

      // Both streams are chronological. Merge across the *whole* window;
      // the tray and replay may have filled gaps inside the live stream.
      this._limit = replay || projection ? 0 : live.length;
      this._cursor = 0;
      this._historyBreak = -Infinity;
      while (this._cursor < this._limit && live[this._cursor].time < this._cutoff) this._cursor++;
      let first = Math.max(0, end - 59);
      for (let i = end; i > first; i--) {
        if (ticks[i].timestampMs < ticks[i - 1].timestampMs || ticks[i - 1].timestampMs < this._cutoff) {
          first = i;
          break;
        }
      }
      for (let i = first; i <= end; i++) {
        const tick = ticks[i];
        if (tick.timestampMs > anchor || tick.timestampMs < this._cutoff) continue;
        const time = scopeTime(this.network ? tick.netTimestampMs : tick.diskTimestampMs, tick.timestampMs);
        // Pending pre-pause observations are committed on the next saved
        // tick, but belong to the preceding run, before its break marker.
        let split = tick.priorRateSamples ? this._mergeBatch(tick.priorRateSamples, time, false) : false;
        split ||= tick.breakBefore === true;
        if (tick.rateSamples) split = this._mergeBatch(tick.rateSamples, time, split);
        this._mergeReading(time, tick, split);
      }
      this._flushLiveBefore(anchor + 1);
      for (let i = 0; i < this._count; i++) {
        const p = this._pts[i];
        p.age = anchor - p.time;
        if (p.a > this._peak) this._peak = p.a;
        if (p.b > this._peak) this._peak = p.b;
        if (i && !p.gap && ((p.a !== null && this._pts[i - 1].a !== null) ||
            (p.b !== null && this._pts[i - 1].b !== null))) this._hasLine = true;
      }
      return replay ? ticks[end] : null;
    }

    render(data, palette, opts = {}) {
      const pal = palette || getPalette();
      const replay = Array.isArray(opts.replayTimeline);
      // A process scan and the one-second ring have independent clocks.
      // Display the freshest committed reading without re-dating a live push.
      const newer = replay || opts.frozen ? null : newerRateTick(opts.timeline, opts.timestampMs);
      const snap = Boolean(replay || opts.sync || opts.reducedMotion);
      const dt = sanitizeDt(opts.dt);
      let moving = false, projection = false;
      if (!replay) {
        const a = this.network ? data?.physicalDownMbps : data?.totalReadMbSec;
        const b = this.network ? data?.physicalUpMbps : data?.totalWriteMbSec;
        const loop = this.network ? scopeLoopback(data) : undefined;
        const time = scopeTime(data?.rateTimestampMs, opts.timestampMs);
        if (!opts.frozen) this.acceptReading(data);
        let last = this._live[this._live.length - 1];
        // A cold view and a return from replay may arrive as view.state,
        // without a corresponding push. Never add an ordinary frozen reply.
        if ((!last || (this._returning && time > last.time)) && data && !opts.frozen) {
          this._push(a, b, loop, time);
          last = this._live[this._live.length - 1];
        }
        this._returning = false;
        projection = (a !== undefined || b !== undefined || loop !== undefined) &&
          (!last || time !== last.time || (a !== undefined && a !== last.a) ||
            (b !== undefined && b !== last.b) || (loop !== undefined && loop !== last.loop));
        if (newer || projection || this._refreshText || opts.updateText !== false || snap ||
            validRate(this._iops) !== validRate(data?.totalIops) ||
            validRate(this._latency) !== validRate(data?.maxLatencyMs)) {
          this._refreshText = projection || !!newer;
          this._dispA = newer ? (this.network ? newer.netDownMbps : newer.diskReadMbSec) : a === undefined ? last?.a : a;
          this._dispB = newer ? (this.network ? newer.netUpMbps : newer.diskWriteMbSec) : b === undefined ? last?.b : b;
          this._dispLoop = newer ? newer.netLoopbackMbps : loop === undefined ? last?.loop : loop;
          this._wan = data?.wanConnCount;
          this._lan = data?.lanConnCount;
          const sameDisk = !newer || newer.diskTimestampMs === time;
          this._iops = sameDisk ? data?.totalIops : null;
          this._latency = sameDisk ? data?.maxLatencyMs : null;
        }
      } else {
        this._returning = true;
      }
      const tick = this._collect(opts, replay, projection, newer);
      const scopeSurface = setupCanvas(this.canvas, this._sizeTracker, Boolean(opts.sync || opts.forceMeasure));
      if (!scopeSurface) return false;
      const { ctx, w, h } = scopeSurface;
      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);
      ctx.textAlign = 'left';
      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      this._bounds.endTimestampMs = 0;
      if (replay ? !tick : !this._count && !data) {
        ctx.fillStyle = pal.textMuted;
        ctx.fillText(replay ? '该时刻未记录' : '等待读数', 8, h / 2 + 3);
        return false;
      }
      if (!replay) {
        this._scalePeak += (this._peak - this._scalePeak) *
          (snap || !this._hasLine ? 1 : expSmoothingAlpha(dt, this._peak >= this._scalePeak ? .1 : .9));
        if (Math.abs(this._peak - this._scalePeak) <= .015) this._scalePeak = this._peak;
        else moving = true;
      }
      const compact = opts.compact || h < 66;
      const showNumbers = !compact || opts.narrowCard || h >= 34;
      const top = showNumbers ? (compact ? Math.min(18, h - 10) : 19) : 4;
      const bottom = h - (compact ? 5 : 18);
      const left = this._bounds.x, right = w - 12;
      this._bounds.width = right - left;
      this._bounds.endTimestampMs = this._anchor;
      const base = compact ? bottom : (top + bottom) / 2;
      const amp = (base - top) / (replay ? this._peak : this._scalePeak);

      // One path for all five-second divisions. Short ticks mark individual seconds.
      ctx.strokeStyle = rgba(pal.borderControl, .28, pal);
      ctx.lineWidth = 1;
      ctx.beginPath();
      for (let s = 0; s <= 30; s++) {
        const x = Math.round(right - (right - left) * s / 30) + .5;
        ctx.moveTo(x, s % 5 ? base - 2 : top);
        ctx.lineTo(x, s % 5 ? base + 2 : bottom);
      }
      ctx.stroke();
      // Keep the grid quiet, but make the zero line and the endpoints of
      // each 5s division legible without relying on the curve colors.
      ctx.fillStyle = pal.forcedColors ? pal.text : rgba(pal.textMuted, .72, pal);
      ctx.fillRect(left, Math.floor(base), right - left, 1);
      for (let s = 0; s <= 30; s += 5) {
        const x = Math.round(right - (right - left) * s / 30);
        ctx.fillRect(x, Math.round(top), 1, 3);
        ctx.fillRect(x, Math.round(bottom) - 3, 1, 3);
      }
      const colorA = this.network ? pal.netDown : pal.diskRead;
      const colorB = this.network ? pal.netUp : pal.diskWrite;
      for (let i = 0; i < this._count; i++) {
        const pt = this._pts[i];
        pt.x = right - (right - left) * pt.age / SCOPE_WINDOW;
        pt.yA = pt.a === null ? null : base - Math.min(base - top, pt.a * amp);
        pt.yB = pt.b === null ? null : base + (compact ? -1 : 1) * Math.min(base - top, pt.b * amp);
      }
      this._wave(ctx, 'yA', colorA, base, pal, false);
      this._wave(ctx, 'yB', colorB, base, pal, true);

      if (showNumbers) {
        const a = replay ? (this.network ? tick.netDownMbps : tick.diskReadMbSec) : this._dispA;
        const b = replay ? (this.network ? tick.netUpMbps : tick.diskWriteMbSec) : this._dispB;
        const unit = opts.netRateUnit;
        const first = this.network ? '↓ ' + formatNetMbps(a, unit) : '▲ 读 ' + diskRateLabel(a);
        const second = this.network ? '↑ ' + formatNetMbps(b, unit) : '▼ 写 ' + diskRateLabel(b);
        const room = compact ? Math.max(1, (w - 24) / 2) : w - 16;
        ctx.fillStyle = colorA;
        ctx.fillText(first, 8, 13, room);
        ctx.textAlign = compact ? 'right' : 'left';
        ctx.fillStyle = colorB;
        ctx.fillText(second, compact ? w - 8 : 8, compact ? 13 : h - 5, room);
        if (!compact) {
          ctx.textAlign = 'right';
          ctx.fillStyle = pal.textMuted;
          const loop = replay ? tick.netLoopbackMbps : this._dispLoop;
          const extra = this.network ? '环回 ' + formatNetMbps(loop, unit) +
            (!replay ? ` · 公网:${this._wan ?? '—'} 局域:${this._lan ?? '—'}` : '')
            : replay ? '' : `IOPS ${validRate(this._iops) ? Math.round(this._iops) : '—'} · ${validRate(this._latency) ? this._latency.toFixed(1) + 'ms' : '延迟 —'}`;
          if (extra && ctx.measureText(first).width + ctx.measureText(extra).width + 24 <= w) {
            ctx.fillText(extra, w - 8, 13);
          }
          const label = replay ? '回放 · 30s' : '30s';
          if (ctx.measureText(second).width + ctx.measureText(label).width + 24 <= w) {
            ctx.fillText(label, w - 8, h - 5);
          }
        }
        ctx.textAlign = 'left';
      }
      return moving;
    }

    _wave(ctx, key, color, base, pal, secondary) {
      const points = this._pts;
      ctx.strokeStyle = color;
      ctx.lineWidth = 1.6;
      const fill = rgba(color, secondary ? .14 : .18, pal);
      ctx.fillStyle = fill;
      let start = 0;
      for (let end = 0; end < this._count; end++) {
        if (points[end][key] === null) {
          start = end + 1;
          continue;
        }
        if (end + 1 < this._count && points[end + 1][key] !== null && !points[end + 1].gap) continue;
        const first = points[start], last = points[end];
        if (end > start) {
          ctx.beginPath();
          ctx.moveTo(first.x, first[key]);
          for (let i = start + 1; i <= end; i++) {
            const p = points[i - 1], q = points[i];
            // Dense traces only have a few CSS pixels between samples.
            if (q.x - p.x < 5) ctx.lineTo(q.x, q[key]);
            else {
              const x = (p.x + q.x) / 2;
              ctx.bezierCurveTo(x, p[key], x, q[key], q.x, q[key]);
            }
          }
          ctx.stroke();
          ctx.lineTo(last.x, base);
          ctx.lineTo(first.x, base);
          ctx.closePath();
          ctx.fill();
        }
        start = end + 1;
      }
    }
  }

  class DiskOscilloscopeViz extends RateScope {
    constructor(canvas, opts = {}) {
      super(canvas, opts, false);
    }

    pushSample(readMb, writeMb, tsMs) {
      this._push(readMb, writeMb, 0, tsMs);
    }
  }

  class NetworkSpectrumViz extends RateScope {
    constructor(canvas, opts = {}) {
      super(canvas, opts, true);
    }

    pushSample(downMbps, upMbps, loopMbps, tsMs) {
      this._push(downMbps, upMbps, loopMbps, tsMs);
    }

    _formatRate(mbps, unit) {
      return formatNetMbps(mbps, unit);
    }
  }

  /* ========================================================================
     5. TimelineScrubberViz — 60s 4-Metric Replay Track (cpu | net | mem | disk)
        Fast-attack / slow-decay scale envelope for net & disk to eliminate auto-scale jump,
        pointercancel/lostpointercapture cleanup, state signature exposure for P4 skip.
     ======================================================================== */
  const TIMELINE_PAD = 6;
  // The scrubber keeps one position per saved second. A failed sub-second
  // observation still interrupts its own direction (1 = read/down, 2 = write/up).
  function historyGapMask(ticks, index, metric) {
    if (!index) return 0;
    const tick = ticks[index];
    const dt = tick.timestampMs - ticks[index - 1].timestampMs;
    if (tick.breakBefore || dt <= 0 || dt > HISTORY_GAP_MS) return 3;
    const extra = tick.rateSamples;
    if (!extra || (metric !== 'net' && metric !== 'disk')) return 0;
    let mask = 0;
    const net = metric === 'net';
    for (const sample of extra) {
      if ((net ? sample.netSampled : sample.diskSampled) === false) continue;
      if ((net ? sample.netDownMbps : sample.diskReadMbSec) === null) mask |= 1;
      if ((net ? sample.netUpMbps : sample.diskWriteMbSec) === null) mask |= 2;
    }
    return mask;
  }

  function hasHistoryGap(ticks, index, metric) {
    return historyGapMask(ticks, index, metric) !== 0;
  }

  class TimelineScrubberViz {
    constructor(canvas, onScrub, opts = {}) {
      this.canvas = canvas;
      this.onScrub = onScrub;
      this.timeline = [];
      this.replayOffsetSec = 0;
      this.metric = 'cpu'; // 'cpu' | 'net' | 'mem' | 'disk'
      this._netPeakEnv = 1.2;
      this._diskPeakEnv = 1.0;
      this._lastDrawSig = '';
      this._sizeTracker = createCanvasSizeTracker(canvas, opts?.onResize);
      this._bindEvents();
    }

    setMetric(metric) {
      if (metric === 'cpu' || metric === 'net' || metric === 'mem' || metric === 'disk') {
        this.metric = metric;
      }
    }

    getStateSignature(timeline, replayOffsetSec, metric, palette, replay = false) {
      const tl = timeline || [];
      const n = tl.length;
      const m = metric || this.metric;
      const palKey = palette?.key || computePaletteKey();
      const { w, h } = this._sizeTracker;
      // At most 60 points; key the actual plotted series, not just first/last times.
      let sig = `${w}x${h}@${window.devicePixelRatio}|${n}|${replayOffsetSec || 0}|${replay ? 'R' : ''}|${m}|${palKey}`;
      for (let i = 0; i < n; ++i) {
        const t = tl[i];
        const gaps = historyGapMask(tl, i, m);
        if (gaps) sig += '/' + gaps;
        if (m === 'net') sig += `|${t.netDownMbps},${t.netUpMbps},${t.perProcessNetRecorded === false}`;
        else if (m === 'disk') sig += `|${t.diskReadMbSec},${t.diskWriteMbSec}`;
        else if (m === 'mem') sig += `|${t.physicalUsedPct},${t.commitPct}`;
        else sig += `|${t.cpuTimePct},${t.physicalUsedPct}`;
        if (t.hasSpike) sig += ':' + (t.spikeType || 'CPU');
      }
      return sig;
    }

    indexAt(clientX, count = this.timeline.length) {
      const rect = this.canvas.getBoundingClientRect();
      const width = Math.max(20, Math.floor(rect.width));
      const x = (clientX - rect.left) * width / Math.max(1, rect.width);
      const ratio = (x - TIMELINE_PAD) / Math.max(10, width - 2 * TIMELINE_PAD);
      return Math.round(clamp(ratio, 0, 1) * Math.max(0, count - 1));
    }

    hitMarker(event, index, count) {
      const rect = this.canvas.getBoundingClientRect();
      const y = event.clientY - rect.top;
      if (this.scrubMoved || y < 0 || y > 9 || count < 2) return false;
      const width = Math.max(20, Math.floor(rect.width));
      const x = TIMELINE_PAD + index * (width - 2 * TIMELINE_PAD) / (count - 1);
      return Math.abs(event.clientX - rect.left - x * rect.width / width) <= 5;
    }

    _bindEvents() {
      let dragging = false;
      let activePid = null;
      let lastOffset = null;
      const pick = (clientX) => {
        if (!this.timeline || this.timeline.length < 2) return;
        const offsetFromLatest = this.timeline.length - 1 - this.indexAt(clientX);
        if (offsetFromLatest === lastOffset) return;
        lastOffset = offsetFromLatest;
        if (this.onScrub) this.onScrub(offsetFromLatest);
      };
      const endScrub = (e) => {
        if (!dragging || e.pointerId !== activePid) return;
        dragging = false;
        const pid = e && e.pointerId !== undefined ? e.pointerId : activePid;
        activePid = null;
        try {
          if (pid !== null && pid !== undefined && this.canvas.hasPointerCapture?.(pid)) {
            this.canvas.releasePointerCapture(pid);
          }
        } catch (_) {}
      };

      this.canvas.addEventListener('pointerdown', (e) => {
        if (dragging || e.button !== 0 || this.timeline.length < 2) return;
        lastOffset = null;
        this.scrubMoved = false;
        this.downX = e.clientX;
        this.downY = e.clientY;
        dragging = true;
        activePid = e.pointerId;
        try { this.canvas.setPointerCapture(e.pointerId); } catch (_) {}
        pick(e.clientX);
      });
      this.canvas.addEventListener('pointermove', (e) => {
        if (dragging && e.pointerId === activePid) {
          if (Math.abs(e.clientX - this.downX) > 3 || Math.abs(e.clientY - this.downY) > 3) this.scrubMoved = true;
          pick(e.clientX);
        }
      });
      this.canvas.addEventListener('pointerup', endScrub);
      this.canvas.addEventListener('pointercancel', endScrub);
      this.canvas.addEventListener('lostpointercapture', endScrub);
    }

    _drawSpikeTriangle(ctx, cx, cy, r, fill, haloColor) {
      const halfW = r * 1.05;
      const topY = cy - r * 0.72;
      const tipY = cy + r * 0.88;
      ctx.beginPath();
      ctx.moveTo(cx - halfW, topY);
      ctx.lineTo(cx + halfW, topY);
      ctx.lineTo(cx, tipY);
      ctx.closePath();
      if (haloColor) {
        ctx.strokeStyle = haloColor;
        ctx.lineWidth = 2;
        ctx.lineJoin = 'round';
        ctx.stroke();
      }
      ctx.fillStyle = fill;
      ctx.fill();
    }

    render(timeline, replayOffsetSec, palette, opts = {}) {
      const pal = palette || getPalette();
      this.timeline = timeline || [];
      this.replayOffsetSec = replayOffsetSec || 0;
      const metric = opts.metric ? opts.metric : this.metric;
      const safeDt = sanitizeDt(opts.dt);
      const snapImmediate = Boolean(opts.sync || opts.reducedMotion);

      const n = this.timeline.length;
      let envNeedsMore = false;
      let rateA, rateB;
      if (n >= 2 && (metric === 'net' || metric === 'disk')) {
        const net = metric === 'net';
        rateA = new Array(n);
        rateB = new Array(n);
        let peak = null;
        for (let i = 0; i < n; i++) {
          const tick = this.timeline[i];
          const a = net ? netLogVal(tick.netDownMbps) : diskLogVal(tick.diskReadMbSec);
          const b = net ? netLogVal(tick.netUpMbps) : diskLogVal(tick.diskWriteMbSec);
          rateA[i] = a;
          rateB[i] = b;
          if (a !== null && (peak === null || a > peak)) peak = a;
          if (b !== null && (peak === null || b > peak)) peak = b;
        }
        const floor = net ? 1.2 : 1;
        const target = Math.max(floor, peak ?? floor);
        const previous = net ? this._netPeakEnv : this._diskPeakEnv;
        let scale = target;
        if (!snapImmediate && peak !== null && target < previous) {
          scale = previous + (target - previous) * expSmoothingAlpha(safeDt, 1.2);
          if (scale - target <= .015) scale = target;
          else envNeedsMore = true;
        }
        if (net) this._netPeakEnv = scale;
        else this._diskPeakEnv = scale;
      }

      const tlSurface = setupCanvas(this.canvas, this._sizeTracker, Boolean(opts.sync || opts.forceMeasure));
      if (!tlSurface) return false;
      const { ctx, w, h, dpr, resized } = tlSurface;
      const replay = opts.replay || this.replayOffsetSec > 0;
      const baseSig = this.getStateSignature(this.timeline, this.replayOffsetSec, metric, pal, replay);
      const envSig = metric === 'net'
        ? this._netPeakEnv.toFixed(3)
        : (metric === 'disk' ? this._diskPeakEnv.toFixed(3) : '0');
      const fullSig = `${w}x${h}@${dpr}|${baseSig}|${envSig}`;

      if (!resized && fullSig === this._lastDrawSig) {
        return envNeedsMore;
      }
      this._lastDrawSig = fullSig;

      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);

      if (n < 2) {
        ctx.font = '600 10.5px "Cascadia Code", Consolas, monospace';
        ctx.fillStyle = pal.textMuted;
        ctx.fillText('正在积累 60 秒历史记录...', 10, h / 2 + 3.5);
        return false;
      }

      const padX = TIMELINE_PAD;
      const plotTop = 10;
      const botPad = 4;
      const plotH = Math.max(8, h - plotTop - botPad);
      const baseY = h - botPad;
      const usableW = Math.max(10, w - padX * 2);
      const step = usableW / Math.max(1, n - 1);

      // Anchor ticks to the latest sample. Keep the tiny plot clear of labels.
      const activeIdx = clamp((n - 1) - this.replayOffsetSec, 0, n - 1);
      let markerY = baseY;
      ctx.fillStyle = rgba(pal.textMuted, 0.65, pal);
      for (let i = n - 1; i >= 0; i -= 10) {
        ctx.fillRect(Math.round(padX + i * step), baseY + 1, 1, 3);
      }
      const gaps = this.timeline.map((_, i, ticks) => historyGapMask(ticks, i, metric));
      const plotAreaAndLine = (values, maxVal, color, fillAlpha, lineWidth, channel = 1) => {
        if (fillAlpha && lineWidth) markerY = Number.isFinite(values[activeIdx])
          ? baseY - clamp(values[activeIdx] / maxVal, 0, 1) * plotH : null;
        const denom = Math.max(1e-6, maxVal);
        if (fillAlpha > 0) {
          ctx.beginPath();
          for (let i = 0; i < n; i++) {
            if (!Number.isFinite(values[i])) continue;
            const x = padX + i * step;
            if ((gaps[i] & channel) || !Number.isFinite(values[i - 1])) ctx.moveTo(x, baseY);
            const ratio = clamp(values[i] / denom, 0, 1);
            ctx.lineTo(x, baseY - ratio * plotH);
            if ((gaps[i + 1] & channel) || !Number.isFinite(values[i + 1])) {
              ctx.lineTo(x, baseY);
              ctx.closePath();
            }
          }
          ctx.fillStyle = rgba(color, fillAlpha, pal);
          ctx.fill();
        }
        if (lineWidth > 0) {
          ctx.beginPath();
          for (let i = 0; i < n; i++) {
            if (!Number.isFinite(values[i])) continue;
            const x = padX + i * step;
            const ratio = clamp(values[i] / denom, 0, 1);
            const y = baseY - ratio * plotH;
            if ((gaps[i] & channel) || !Number.isFinite(values[i - 1])) {
              ctx.moveTo(x, y);
              if (metric !== 'disk' && metric !== 'net' && (gaps[i + 1] || !Number.isFinite(values[i + 1]))) ctx.lineTo(x + 1, y);
            }
            else ctx.lineTo(x, y);
          }
          ctx.strokeStyle = color;
          ctx.lineWidth = lineWidth;
          ctx.stroke();
        }
      };

      if (metric === 'net') {
        ctx.save();
        ctx.strokeStyle = rgba(pal.textMuted, 0.32, pal);
        ctx.lineWidth = 1;
        ctx.beginPath();
        for (let i = 0; i < n; i++) {
          if (this.timeline[i].perProcessNetRecorded === false) {
            const x0 = padX + i * step - step * 0.5;
            const x1 = padX + i * step + step * 0.5;
            for (let sx = Math.max(padX, x0); sx < Math.min(w - padX, x1); sx += 4) {
              ctx.moveTo(sx, h - 1);
              ctx.lineTo(sx + 3, h - 6);
            }
          }
        }
        ctx.stroke();
        ctx.restore();

        plotAreaAndLine(rateA, this._netPeakEnv, pal.netDown, 0.24, 1.6);
        plotAreaAndLine(rateB, this._netPeakEnv, pal.netUp, 0, 1.5, 2);
        const domNet = Number.isFinite(rateA[activeIdx]) && Number.isFinite(rateB[activeIdx])
          ? Math.max(rateA[activeIdx], rateB[activeIdx])
          : (Number.isFinite(rateB[activeIdx]) ? rateB[activeIdx] : rateA[activeIdx]);
        markerY = Number.isFinite(domNet)
          ? baseY - clamp(domNet / Math.max(1e-6, this._netPeakEnv), 0, 1) * plotH
          : null;
      } else if (metric === 'mem') {
        const physVals = this.timeline.map(t => t.physicalUsedPct);
        const commitVals = this.timeline.map(t => t.commitPct);
        plotAreaAndLine(physVals, 100, pal.memPhys, 0.24, 1.6);
        if (commitVals.some(Number.isFinite)) {
          plotAreaAndLine(commitVals, 100, pal.memCommit, 0, 1.4);
        }
      } else if (metric === 'disk') {
        plotAreaAndLine(rateA, this._diskPeakEnv, pal.diskRead, 0.22, 1.6);
        plotAreaAndLine(rateB, this._diskPeakEnv, pal.diskWrite, 0, 1.5, 2);
        const domDisk = Number.isFinite(rateA[activeIdx]) && Number.isFinite(rateB[activeIdx])
          ? Math.max(rateA[activeIdx], rateB[activeIdx])
          : (Number.isFinite(rateB[activeIdx]) ? rateB[activeIdx] : rateA[activeIdx]);
        markerY = Number.isFinite(domDisk)
          ? baseY - clamp(domDisk / Math.max(1e-6, this._diskPeakEnv), 0, 1) * plotH
          : null;
      } else {
        const memVals = this.timeline.map(t => t.physicalUsedPct);
        const cpuVals = this.timeline.map(t => t.cpuTimePct);
        plotAreaAndLine(memVals, 100, pal.memPhys, 0.14, 0);
        plotAreaAndLine(cpuVals, 100, pal.cpuP, 0.12, 1.7);
      }

      for (let i = 0; i < n; i++) {
        const t = this.timeline[i];
        if (!t.hasSpike) continue;
        const x = padX + i * step;
        const st = (t.spikeType || '').toUpperCase();
        const col = st === 'NET'
          ? pal.netUp
          : (st === 'DISK'
            ? pal.diskWrite
            : ((st === 'COMMIT' || st === 'MEM') ? pal.memCommit : pal.danger));
        this._drawSpikeTriangle(ctx, x, 4.5, 3.2, col, pal.canvas);
      }

      const cx = padX + activeIdx * step;

      if (replay) {
        if (cx < w - padX) {
          ctx.fillStyle = rgba(pal.canvas, pal.isLight ? 0.45 : 0.52, pal);
          ctx.fillRect(cx, 0, (w - padX) - cx, h);
        }
      }
      const cursorColor = replay ? pal.warning : pal.accent;
      ctx.strokeStyle = cursorColor;
      ctx.lineWidth = 1.8;
      ctx.beginPath();
      ctx.moveTo(cx, this.timeline[activeIdx]?.hasSpike ? plotTop : 2);
      ctx.lineTo(cx, h - 2);
      ctx.stroke();

      if (markerY === null) return envNeedsMore;
      ctx.beginPath();
      ctx.arc(cx, markerY, 2.7, 0, Math.PI * 2);
      ctx.fillStyle = cursorColor;
      ctx.fill();
      ctx.strokeStyle = pal.canvas;
      ctx.lineWidth = 1;
      ctx.stroke();

      return envNeedsMore;
    }
  }

  root.CoreSpecViz = {
    formatNetBytes, formatNetMbps, diskRateLabel, networkPeak, connectedRatePath, hasHistoryGap, newerRateTick,
    getPalette,
    invalidatePaletteCache,
    CoreMatrix3D,
    MemoryDualChamberViz,
    DiskOscilloscopeViz,
    NetworkSpectrumViz,
    TimelineScrubberViz
  };
})(window);
