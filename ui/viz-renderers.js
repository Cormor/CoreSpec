/* ==========================================================================
   核鉴 CoreSpec v1.3 — Production 3D Optical & Demand-Driven Canvas Renderers
   Zero CDN · Strict Right-Handed 3D Perspective · 2D Cross-Product Back-Face Culling
   Compact 2D All-Core Micro-Grid · Zero-Collision Memory Chamber · 30s Wall-Clock Scopes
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
    return clamp(rawDt, 0.001, 0.05);
  }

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

  function computePaletteKey() {
    const docEl = document.documentElement;
    return `${docEl.getAttribute('data-palette') || ''}|${docEl.getAttribute('data-theme') || ''}|${docEl.getAttribute('data-a11y') || ''}`;
  }

  function invalidatePaletteCache() {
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
      w = Math.max(20, Math.floor(rect.width));
      h = Math.max(20, Math.floor(rect.height));
      if (tracker && rect.width > 0 && rect.height > 0) {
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

  function drawSmoothCurve(ctx, pts, smooth, count = pts ? pts.length : 0) {
    if (!pts || count <= 0) return;
    ctx.moveTo(pts[0].x, pts[0].y);
    if (!smooth || count <= 2) {
      for (let i = 1; i < count; i++) ctx.lineTo(pts[i].x, pts[i].y);
      return;
    }
    for (let i = 0; i < count - 1; i++) {
      const p0 = pts[i];
      const p1 = pts[i + 1];
      const mx = (p0.x + p1.x) * 0.5;
      const my = (p0.y + p1.y) * 0.5;
      if (i === 0) {
        ctx.lineTo(mx, my);
      } else {
        ctx.quadraticCurveTo(p0.x, p0.y, mx, my);
      }
    }
    const last = pts[count - 1];
    ctx.lineTo(last.x, last.y);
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
      this._layoutCacheKey = '';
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
      if (!this.dragging) return;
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

      if (moved >= 5 && this.cb.onCameraChange) {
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
        if (e.button !== 0 && e.pointerType === 'mouse') return;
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
        if (this.dragging && !this._lastRendered2D) {
          const dx = e.clientX - this._dragState.startX;
          const dy = e.clientY - this._dragState.startY;
          this._dragState.moved += Math.hypot(dx, dy);
          this._dragState.startX = e.clientX;
          this._dragState.startY = e.clientY;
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
      if (this.smoothCores.length !== cores.length) {
        this.smoothCores = cores.map(c => ({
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
      } else if (gap > 1.8) {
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

    _computeLayout(cores) {
      let sig = String(cores.length) + '|';
      for (let i = 0; i < cores.length; i++) sig += (cores[i].cluster || 'U');
      if (this._layoutCache && this._layoutCacheKey === sig) {
        return this._layoutCache;
      }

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
          const hw = Math.min(0.38, Math.min(stepX, stepZ) * 0.31);

          plates.push({ x0: xMin - 0.15, x1: xMax + 0.15, z0: -zSpan - 0.15, z1: zSpan + 0.15, cols, rows, label, accentKey });
          list.forEach((c, idx) => {
            const col = idx % cols;
            const row = Math.floor(idx / cols);
            const gx = xMin + (col + 0.5) * stepX;
            const gz = -zSpan + (row + 0.5) * stepZ;
            positions.set(c.index, { gx, gz, halfW: hw });
          });
        };

        placeCluster(pCores, -5.2, -0.5, 2.0, `P核 · ${pCores.length}`, 'cpuP');
        placeCluster(eCores, 0.5, 5.2, 2.2, `E核 · ${eCores.length}`, 'cpuE');
      } else {
        const n = Math.max(1, cores.length);
        const cols = Math.min(8, Math.max(2, Math.ceil(Math.sqrt(n * 1.6))));
        const rows = Math.max(1, Math.ceil(n / cols));
        const xSpan = 4.9;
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

      this._layoutCacheKey = sig;
      this._layoutCache = { positions, plates };
      return this._layoutCache;
    }

    _render2DCompact(ctx, w, h, cores, palette, coreAlpha, safeDt, snapImmediate, updateText) {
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
        maxPeakGapPct = Math.max(maxPeakGapPct, Math.max(0, sc.peak - sc.total));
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

      const cellW = Math.max(18, (usableW - gap * (cols - 1)) / cols);
      const cellH = Math.max(18, (usableH - gap * (rows - 1)) / rows);

      for (let i = 0; i < n; i++) {
        const c = cores[i];
        const sc = this.smoothCores[i];
        const col = i % cols;
        const row = Math.floor(i / cols);
        const rawX = pad + col * (cellW + gap);
        const rawY = pad + row * (cellH + gap);
        const rx = Math.floor(rawX) + 0.5;
        const ry = Math.floor(rawY) + 0.5;
        const rw = Math.max(16, Math.floor(cellW) - 1);
        const rh = Math.max(16, Math.floor(cellH) - 1);

        const isSelected = this.selectedCore === c.index;
        const isHover = this.hoverCore === c.index;
        const dimmed = (this.selectedCore !== null && !isSelected) ||
          (this.filterMode === 'P' && c.cluster !== 'P') ||
          (this.filterMode === 'E' && c.cluster !== 'E');

        const barColor = sc.total >= 88
          ? palette.danger
          : (sc.total >= 65 ? palette.warning : (c.cluster === 'E' ? palette.cpuE : palette.cpuP));
        const fillRatio = clamp(sc.total / 100, 0, 1);

        ctx.fillStyle = dimmed ? palette.canvas : palette.surfaceRaised;
        ctx.beginPath();
        ctx.roundRect(rx, ry, rw, rh, 4);
        ctx.fill();

        ctx.strokeStyle = isSelected
          ? palette.accent
          : (isHover ? palette.borderControl : (dimmed ? rgba(palette.border, 0.5, palette) : palette.border));
        ctx.lineWidth = isSelected ? 1.6 : (isHover ? 1.2 : 1.0);
        ctx.beginPath();
        ctx.roundRect(rx, ry, rw, rh, 4);
        ctx.stroke();

        const textAlpha = dimmed ? 0.45 : 1.0;
        const shortLabel = c.label || `${c.cluster || 'C'}${c.index}`;
        const pctStr = `${Math.round(sc.displayTotal)}%`;
        const cx = rx + rw * 0.5;
        const barH = rh >= 56 ? 5 : 4;
        const barPadX = Math.min(4, Math.max(2, rw * 0.08));
        const barY = Math.floor(ry + rh - barH - 3);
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
        ctx.roundRect(trackX, barY, trackW, barH, 2);
        ctx.fill();

        if (fillRatio > 0.004) {
          const fillW = Math.max(2, fillRatio * trackW);
          ctx.fillStyle = dimmed ? rgba(barColor, 0.35, palette) : barColor;
          ctx.beginPath();
          ctx.roundRect(trackX, barY, fillW, barH, 2);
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

        this.hitItems.push({
          coreIndex: c.index,
          polys: [[[rx, ry], [rx + rw, ry], [rx + rw, ry + rh], [rx, ry + rh]]]
        });
      }
      ctx.textAlign = 'left';

      const stillNeeds = !snapImmediate && (maxCoreDelta > 0.25 || maxPeakGapPct > 0.1 || maxPeakAlpha > 0.01);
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

      const { ctx, w, h } = setupCanvas(this.canvas, this._sizeTracker, isSync);
      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);
      if (!cores || cores.length === 0) return false;

      this._ensureSmooth(cores);

      const tauCoreSec = clamp(sampleIntervalMs * 0.45, 55, 110) / 1000;
      const coreAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, tauCoreSec);
      const camAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.055);
      const liftAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.045);

      const use2D = this.compactMode || Boolean(opts.compact) || h < 130 || w < 220;
      if (use2D) {
        return this._render2DCompact(ctx, w, h, cores, pal, coreAlpha, safeDt, snapImmediate, updateText);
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

      const minPitchForHeight = h < 200 ? clamp(0.50 + (200 - h) * 0.0042, 0.50, 0.84) : 0.24;
      const effectivePitch = Math.max(this.pitch, minPitchForHeight);

      const cosY = Math.cos(this.yaw), sinY = Math.sin(this.yaw);
      const cosP = Math.cos(effectivePitch), sinP = Math.sin(effectivePitch);
      const camDist = 17.5;
      const fov = 16.5;
      const scale = Math.min(w / 500, h / 255) * 37.5 * this.zoom;
      const cx = w * 0.50;
      const cy = h * 0.58;

      const proj = (x, y, z) => {
        const x1 = x * cosY + z * sinY;
        const z1 = -x * sinY + z * cosY;
        const y2 = y * cosP - z1 * sinP;
        const z2 = y * sinP + z1 * cosP;
        const dist = Math.max(2.5, camDist - z2);
        const k = (fov / dist) * scale;
        return [cx + x1 * k, cy - y2 * k, z2];
      };

      const faceCross = (a, b, c) => (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);

      const drawPoly = (pts, fill, stroke, lineWidth = 1) => {
        ctx.beginPath();
        ctx.moveTo(pts[0][0], pts[0][1]);
        for (let i = 1; i < pts.length; i++) ctx.lineTo(pts[i][0], pts[i][1]);
        ctx.closePath();
        if (fill) { ctx.fillStyle = fill; ctx.fill(); }
        if (stroke) { ctx.strokeStyle = stroke; ctx.lineWidth = lineWidth; ctx.stroke(); }
      };

      const { positions, plates } = this._computeLayout(cores);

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

        // Always place plate label on the camera-front edge (larger screen Y) so rotating 180 deg never buries it behind pillars
        const lblFront = proj((pl.x0 + pl.x1) * 0.5, -0.05, pl.z1 + 0.55);
        const lblBack = proj((pl.x0 + pl.x1) * 0.5, -0.05, pl.z0 - 0.55);
        const lblPt = lblFront[1] >= lblBack[1] ? lblFront : lblBack;
        ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
        ctx.textAlign = 'center';
        ctx.fillStyle = accentHex;
        ctx.fillText(pl.label, clamp(lblPt[0], 34, w - 34), clamp(lblPt[1], 14, h - 6));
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
        const targetLift = isHover ? 0.13 : (isSelected ? 0.09 : 0);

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
        maxPeakGapPct = Math.max(maxPeakGapPct, Math.max(0, sc.peak - sc.total));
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

      const maxH = 2.95;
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
            text: `${c.label} ${Math.round(sc.displayTotal)}% (用${Math.round(sc.displayUser)} 核${Math.round(sc.displayKernel)})`
          };
        }
      }

      // Subtle top-right micro-legend with translucent pill backing so users immediately recognize User / Kernel / Peak
      if (w >= 260 && h >= 135) {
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
        const pillH = 16;
        ctx.fillStyle = rgba(pal.surface, 0.72, pal);
        ctx.beginPath();
        ctx.roundRect(pillX, pillY, pillW, pillH, 4);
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
        const tw = ctx.measureText(floatingBadge.text).width + 12;
        const th = 18;
        const bx = clamp(floatingBadge.x - tw / 2, 6, Math.max(6, w - tw - 6));
        const by = clamp(floatingBadge.y - th / 2, 6, Math.max(6, h - th - 6));
        ctx.fillStyle = pal.surfaceRaised;
        ctx.strokeStyle = pal.accent;
        ctx.lineWidth = 1.1;
        ctx.beginPath();
        ctx.roundRect(bx, by, tw, th, 5);
        ctx.fill();
        ctx.stroke();
        ctx.fillStyle = pal.text;
        ctx.textAlign = 'center';
        ctx.fillText(floatingBadge.text, bx + tw / 2, by + 12.5);
        ctx.textAlign = 'left';
      }

      const stillNeeds = !snapImmediate && (
        this.dragging ||
        maxCamDelta > 0.0015 ||
        maxCoreDelta > 0.25 ||
        maxLiftDelta > 0.002 ||
        maxPeakGapPct > 0.1 ||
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
     2. MemoryDualChamberViz — Zero-Collision Dual Chamber + Compact Dual-Track
        Smooths mem metrics with tau = 90ms; dirty-skips when < 0.005 GB and
        dimensions/theme/compact/text unchanged. Returns boolean stillNeeds.
     ======================================================================== */
  class MemoryDualChamberViz {
    constructor(canvas, opts = {}) {
      this.canvas = canvas;
      this.smoothMem = null;
      this._dispMem = null;
      this._lastSig = '';
      this._gradCache = null;
      this._sizeTracker = createCanvasSizeTracker(canvas, opts?.onResize);
    }

    _getPhysicalSegments(mem, palette) {
      const standbyCol = palette.isColorVision
        ? rgba(palette.cpuE, 0.45, palette)
        : rgba(palette.info, 0.45, palette);
      return [
        { val: mem.workingActiveGb || 0, col: palette.memPhys, label: '活跃' },
        { val: mem.compressedGb || 0, col: palette.warning, label: '压缩' },
        { val: mem.modifiedGb || 0, col: palette.cpuKernel, label: '已改' },
        { val: mem.standbyGb || 0, col: standbyCol, label: mem.hasDetailedStandbySplit ? '备用' : '可用' },
        { val: mem.freeGb || 0, col: rgba(palette.textMuted, 0.16, palette), label: '空闲' }
      ];
    }

    _renderCompactHorizontal(ctx, w, h, mem, disp, palette) {
      const pad = 10;
      const trackW = Math.max(40, w - pad * 2);
      const showFooter = h >= 112;
      const footerReserve = showFooter ? 20 : 6;
      const trackH = clamp(Math.floor((h - 46 - footerReserve) / 2), 10, 22);
      const y1 = showFooter ? Math.max(22, Math.round((h - footerReserve - (trackH * 2 + 24)) * 0.45) + 18) : 22;
      const y2 = y1 + trackH + (showFooter ? 26 : 22);

      ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
      const physLeft = `物理 ${disp.physicalUsedGb.toFixed(1)}/${disp.physicalTotalGb.toFixed(0)}G`;
      const physRight = `压缩 ${disp.compressedGb.toFixed(1)}G`;
      const physLeftW = ctx.measureText(physLeft).width;
      const physRightW = ctx.measureText(physRight).width;

      ctx.textAlign = 'left';
      ctx.fillStyle = palette.memPhys;
      ctx.fillText(physLeft, pad, y1 - 6, trackW);

      if (physLeftW + physRightW + 8 <= trackW) {
        ctx.textAlign = 'right';
        ctx.fillStyle = palette.textMuted;
        ctx.fillText(physRight, w - pad, y1 - 6);
      }

      ctx.fillStyle = palette.dataTrack;
      ctx.strokeStyle = rgba(palette.border, 0.9, palette);
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.roundRect(pad, y1, trackW, trackH, 4);
      ctx.fill();
      ctx.stroke();

      const physTot = Math.max(0.1, mem.physicalTotalGb);
      const segs = this._getPhysicalSegments(mem, palette).filter(s => s.val > 0.01);
      ctx.save();
      ctx.beginPath();
      ctx.roundRect(pad + 1, y1 + 1, trackW - 2, trackH - 2, 3);
      ctx.clip();
      let curX = pad + 1;
      for (let i = 0; i < segs.length; i++) {
        const s = segs[i];
        const sw = (s.val / physTot) * (trackW - 2);
        ctx.fillStyle = s.col;
        ctx.fillRect(curX, y1 + 1, sw + 0.5, trackH - 2);
        curX += sw;
        if (i < segs.length - 1 && sw >= 3) {
          ctx.fillStyle = palette.surface;
          ctx.fillRect(Math.round(curX) - 0.5, y1 + 1, 1, trackH - 2);
        }
      }
      ctx.restore();

      const comLeft = `提交 ${disp.commitChargeGb.toFixed(1)}/${disp.commitLimitGb.toFixed(0)}G`;
      const comLeftW = ctx.measureText(comLeft).width;
      ctx.textAlign = 'left';
      ctx.fillStyle = palette.memCommit;
      ctx.fillText(comLeft, pad, y2 - 6, trackW);

      const invCandidates = disp.inversionCount > 0
        ? [
            `▲ ${disp.inversionCount} 高提交 (${disp.topInversionRatio}×)`,
            `▲ ${disp.inversionCount} 高提交`,
            `▲ ${disp.inversionCount}`
          ]
        : ['◆ 状态健康', '◆ 健康'];
      let fittedRight = null;
      for (const cand of invCandidates) {
        if (comLeftW + ctx.measureText(cand).width + 8 <= trackW) {
          fittedRight = cand;
          break;
        }
      }
      if (fittedRight) {
        ctx.textAlign = 'right';
        ctx.fillStyle = disp.inversionCount > 0 ? palette.warning : palette.success;
        ctx.fillText(fittedRight, w - pad, y2 - 6);
      }
      ctx.textAlign = 'left';

      ctx.fillStyle = palette.dataTrack;
      ctx.strokeStyle = rgba(palette.border, 0.9, palette);
      ctx.beginPath();
      ctx.roundRect(pad, y2, trackW, trackH, 4);
      ctx.fill();
      ctx.stroke();

      const comTot = Math.max(0.1, mem.commitLimitGb);
      const comW = clamp(mem.commitChargeGb / comTot, 0, 1) * (trackW - 2);
      ctx.save();
      ctx.beginPath();
      ctx.roundRect(pad + 1, y2 + 1, trackW - 2, trackH - 2, 3);
      ctx.clip();
      ctx.fillStyle = mem.commitPct >= 82 ? palette.danger : palette.memCommit;
      ctx.fillRect(pad + 1, y2 + 1, comW, trackH - 2);
      ctx.restore();

      const physTickX = Math.round(pad + 1 + clamp(mem.physicalTotalGb / comTot, 0, 1) * (trackW - 2));
      ctx.fillStyle = palette.surface;
      ctx.fillRect(physTickX - 1.5, y2, 3, trackH);
      ctx.strokeStyle = palette.warning;
      ctx.lineWidth = 1.6;
      ctx.beginPath();
      ctx.moveTo(physTickX, y2 - 1);
      ctx.lineTo(physTickX, y2 + trackH + 1);
      ctx.stroke();
      ctx.fillStyle = palette.warning;
      ctx.beginPath();
      ctx.moveTo(physTickX - 3, y2 - 4);
      ctx.lineTo(physTickX + 3, y2 - 4);
      ctx.lineTo(physTickX, y2);
      ctx.closePath();
      ctx.fill();

      if (showFooter) {
        ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
        ctx.textAlign = 'left';
        ctx.fillStyle = palette.textMuted;
        const footText = `压缩 ${disp.compressedGb.toFixed(1)}G · 内核 ${(disp.kernelPagedGb + disp.kernelNonPagedGb).toFixed(1)}G · 空闲 ${disp.freeGb.toFixed(1)}G`;
        ctx.fillText(footText, pad, Math.min(h - 6, y2 + trackH + 17), trackW);
      }
    }

    render(mem, palette, opts = {}) {
      if (!mem) return false;
      const pal = palette || getPalette();
      const safeDt = sanitizeDt(opts.dt);
      const snapImmediate = Boolean(opts.sync || opts.reducedMotion);
      const updateText = opts.updateText !== false;
      const compactReq = Boolean(opts.compact);

      const copyFields = (m) => ({
        workingActiveGb: m.workingActiveGb || 0,
        compressedGb: m.compressedGb || 0,
        modifiedGb: m.modifiedGb || 0,
        standbyGb: m.standbyGb || 0,
        freeGb: m.freeGb || 0,
        physicalUsedGb: m.physicalUsedGb || 0,
        physicalTotalGb: m.physicalTotalGb || 0,
        commitChargeGb: m.commitChargeGb || 0,
        commitLimitGb: m.commitLimitGb || 0,
        kernelPagedGb: m.kernelPagedGb || 0,
        kernelNonPagedGb: m.kernelNonPagedGb || 0,
        commitPct: m.commitPct || 0,
        inversionCount: m.inversionCount || 0,
        topInversionRatio: m.topInversionRatio || 0,
        hasDetailedStandbySplit: Boolean(m.hasDetailedStandbySplit)
      });

      const target = copyFields(mem);
      if (!this.smoothMem || snapImmediate) {
        this.smoothMem = { ...target };
      }

      const alpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.090);
      const sm = this.smoothMem;
      const numKeys = [
        'workingActiveGb', 'compressedGb', 'modifiedGb', 'standbyGb', 'freeGb',
        'physicalUsedGb', 'physicalTotalGb', 'commitChargeGb', 'commitLimitGb',
        'kernelPagedGb', 'kernelNonPagedGb', 'commitPct'
      ];
      let maxDeltaGb = 0;
      for (const k of numKeys) {
        const diff = Math.abs(target[k] - sm[k]);
        if (k !== 'commitPct') maxDeltaGb = Math.max(maxDeltaGb, diff);
        sm[k] += (target[k] - sm[k]) * alpha;
      }
      sm.inversionCount = target.inversionCount;
      sm.topInversionRatio = target.topInversionRatio;
      sm.hasDetailedStandbySplit = target.hasDetailedStandbySplit;

      const settled = snapImmediate || maxDeltaGb < 0.005;
      if (settled) {
        Object.assign(sm, target);
      }

      if (!this._dispMem || updateText || snapImmediate) {
        this._dispMem = { ...target };
      }
      const disp = this._dispMem;

      const { ctx, w, h, dpr, resized } = setupCanvas(this.canvas, this._sizeTracker, Boolean(opts.sync));
      const isCompact = (compactReq && h < 130) || h < 120;
      const sig = `${w}x${h}@${dpr}|${pal.key}|${isCompact}|` +
        `${sm.workingActiveGb.toFixed(3)}|${sm.compressedGb.toFixed(3)}|${sm.modifiedGb.toFixed(3)}|` +
        `${sm.standbyGb.toFixed(3)}|${sm.freeGb.toFixed(3)}|${sm.commitChargeGb.toFixed(3)}|${sm.commitLimitGb.toFixed(3)}|` +
        `${disp.physicalUsedGb.toFixed(1)}|${disp.commitChargeGb.toFixed(1)}|${disp.compressedGb.toFixed(1)}|` +
        `${disp.inversionCount}|${disp.topInversionRatio}|${sm.hasDetailedStandbySplit}`;

      if (!resized && sig === this._lastSig) {
        return !settled;
      }
      this._lastSig = sig;

      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);

      if (isCompact) {
        this._renderCompactHorizontal(ctx, w, h, sm, disp, pal);
        return !settled;
      }

      const pad = 10;
      const barW = Math.max(40, (w - pad * 3) / 2);
      const lx = pad;
      const rx = pad * 2 + barW;

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      const leftLegend = `压缩 ${disp.compressedGb.toFixed(1)}G · 内核 ${(disp.kernelPagedGb + disp.kernelNonPagedGb).toFixed(1)}G`;
      const rightLegend = disp.inversionCount > 0
        ? `▲ ${disp.inversionCount} 高提交 (${disp.topInversionRatio}×)`
        : '◆ 物理/提交健康';
      const leftW = ctx.measureText(leftLegend).width;
      const rightW = ctx.measureText(rightLegend).width;
      const twoLineFooter = (leftW + rightW + 14) > (w - pad * 2);

      const topY = 22;
      const footerH = twoLineFooter ? 32 : 20;
      const barH = Math.max(16, h - topY - footerH - 4);

      ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
      ctx.textAlign = 'left';
      ctx.fillStyle = pal.memPhys;
      ctx.fillText(`物理 ${disp.physicalUsedGb.toFixed(1)}/${disp.physicalTotalGb.toFixed(0)}G`, lx, 14, barW);

      ctx.fillStyle = pal.memCommit;
      ctx.fillText(`提交 ${disp.commitChargeGb.toFixed(1)}/${disp.commitLimitGb.toFixed(0)}G`, rx, 14, barW);

      const drawTrack = (x) => {
        ctx.fillStyle = pal.dataTrack;
        ctx.strokeStyle = rgba(pal.border, 0.85, pal);
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.roundRect(x, topY, barW, barH, 6);
        ctx.fill();
        ctx.stroke();
      };
      drawTrack(lx);
      drawTrack(rx);

      const physTot = Math.max(0.1, sm.physicalTotalGb);
      const segs = this._getPhysicalSegments(sm, pal);

      let curY = topY + barH;
      ctx.save();
      ctx.beginPath();
      ctx.roundRect(lx + 1, topY + 1, barW - 2, barH - 2, 5);
      ctx.clip();
      for (const s of segs) {
        if (s.val <= 0.01) continue;
        const sh = (s.val / physTot) * (barH - 2);
        curY -= sh;
        ctx.fillStyle = s.col;
        ctx.fillRect(lx + 1, curY, barW - 2, sh + 0.5);
      }
      ctx.restore();

      const comTot = Math.max(0.1, sm.commitLimitGb);
      const comRatio = clamp(sm.commitChargeGb / comTot, 0, 1);
      const comH = comRatio * (barH - 2);
      ctx.save();
      ctx.beginPath();
      ctx.roundRect(rx + 1, topY + 1, barW - 2, barH - 2, 5);
      ctx.clip();
      if (opts.hardwareGpuAccel) {
        const gradKey = `${pal.key}|${h}|${topY}|${barH}`;
        if (!this._gradCache || this._gradCache.key !== gradKey) {
          const normalGrad = ctx.createLinearGradient(0, topY, 0, topY + barH);
          normalGrad.addColorStop(0, pal.memCommit);
          normalGrad.addColorStop(1, rgba(pal.memCommit, 0.45, pal));
          const dangerGrad = ctx.createLinearGradient(0, topY, 0, topY + barH);
          dangerGrad.addColorStop(0, pal.danger);
          dangerGrad.addColorStop(1, rgba(pal.memCommit, 0.45, pal));
          this._gradCache = { key: gradKey, normalGrad, dangerGrad };
        }
        ctx.fillStyle = sm.commitPct >= 82 ? this._gradCache.dangerGrad : this._gradCache.normalGrad;
      } else {
        ctx.fillStyle = sm.commitPct >= 82 ? pal.danger : rgba(pal.memCommit, 0.85, pal);
      }
      ctx.fillRect(rx + 1, topY + barH - 1 - comH, barW - 2, comH);
      ctx.restore();

      const physLineY = topY + barH - (clamp(sm.physicalTotalGb / comTot, 0, 1) * (barH - 2));
      ctx.save();
      ctx.setLineDash([4, 3]);
      ctx.strokeStyle = pal.warning;
      ctx.lineWidth = 1.2;
      ctx.beginPath();
      ctx.moveTo(rx, physLineY);
      ctx.lineTo(rx + barW, physLineY);
      ctx.stroke();
      ctx.restore();

      ctx.font = '700 9.5px "Cascadia Code", Consolas, monospace';
      const capCandidates = ['物理上限线', '物理上限', '物理线', '上限'];
      let capText = capCandidates[capCandidates.length - 1];
      for (const cand of capCandidates) {
        if (ctx.measureText(cand).width + 10 <= barW - 8) {
          capText = cand;
          break;
        }
      }
      const capW = Math.min(barW - 8, ctx.measureText(capText).width + 10);
      const capH = 15;
      const capX = rx + 4;
      const capY = clamp(physLineY - capH - 3, topY + 3, topY + barH - capH - 3);
      ctx.fillStyle = rgba(pal.surface, 0.92, pal);
      ctx.strokeStyle = pal.warning;
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.roundRect(capX, capY, capW, capH, 4);
      ctx.fill();
      ctx.stroke();
      ctx.fillStyle = pal.warning;
      ctx.textAlign = 'left';
      ctx.fillText(capText, capX + 5, capY + 11, capW - 8);

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      if (twoLineFooter) {
        const yLine1 = h - 18;
        const yLine2 = h - 5;
        ctx.textAlign = 'left';
        ctx.fillStyle = pal.textMuted;
        ctx.fillText(leftLegend, lx, yLine1, w - pad * 2);
        ctx.fillStyle = disp.inversionCount > 0 ? pal.warning : pal.success;
        ctx.fillText(rightLegend, lx, yLine2, w - pad * 2);
      } else {
        const yLine = h - 6;
        ctx.textAlign = 'left';
        ctx.fillStyle = pal.textMuted;
        ctx.fillText(leftLegend, lx, yLine);
        ctx.textAlign = 'right';
        ctx.fillStyle = disp.inversionCount > 0 ? pal.warning : pal.success;
        ctx.fillText(rightLegend, w - pad, yLine);
        ctx.textAlign = 'left';
      }

      return !settled;
    }
  }

  /* ========================================================================
     3. DiskOscilloscopeViz — Constant 30s Wall-Clock Dual-Polar Smooth Scope
        250ms per bucket * 120 buckets = 30s physical time window (rate-independent).
        Tip smoothing tau = 120ms, EMA scale damping, smooth spline curves.
     ======================================================================== */
  const SCOPE_BUCKET_MS = 250;
  const SCOPE_MAX_BUCKETS = 120; // 120 * 250ms = 30.0s constant wall-clock window
  const diskLogVal = (mb) => Math.log10(1 + Math.max(0, mb));
  const netLogVal = (mbps) => Math.log10(1 + Math.max(0, mbps) * 4);

  class DiskOscilloscopeViz {
    constructor(canvas, opts = {}) {
      this.canvas = canvas;
      this.readHist = [];
      this.writeHist = [];
      this._buckets = [];
      this._pts = Array.from({ length: SCOPE_MAX_BUCKETS + 1 }, () => ({ x: 0, y: 0 }));
      this._lastBucketMs = 0;
      this._hasSample = false;
      this._targetRead = 0;
      this._targetWrite = 0;
      this._smoothRead = 0;
      this._smoothWrite = 0;
      this._scalePeak = 2.0;
      this._dispData = null;
      this._sizeTracker = createCanvasSizeTracker(canvas, opts?.onResize);
    }

    _pushBucket(r, w) {
      const rLog = diskLogVal(r);
      const wLog = diskLogVal(w);
      this._buckets.push({ r, w, rSum: r, wSum: w, count: 1, rLog, wLog, maxLog: Math.max(rLog, wLog) });
      this.readHist.push(r);
      this.writeHist.push(w);
      if (this._buckets.length > SCOPE_MAX_BUCKETS) {
        this._buckets.shift();
        this.readHist.shift();
        this.writeHist.shift();
      }
    }

    pushSample(readMb, writeMb, tsMs) {
      const nowMs = Number.isFinite(tsMs) ? tsMs : performance.now();
      const r = Math.max(0, Number(readMb) || 0);
      const w = Math.max(0, Number(writeMb) || 0);
      this._targetRead = r;
      this._targetWrite = w;

      if (!this._hasSample || this._buckets.length === 0) {
        this._hasSample = true;
        this._lastBucketMs = nowMs;
        this._smoothRead = r;
        this._smoothWrite = w;
        this._pushBucket(r, w);
        return;
      }

      const elapsed = Math.max(0, nowMs - this._lastBucketMs);
      if (elapsed < SCOPE_BUCKET_MS) {
        const idx = this._buckets.length - 1;
        const cur = this._buckets[idx];
        cur.rSum += r;
        cur.wSum += w;
        cur.count += 1;
        cur.r = cur.rSum / cur.count;
        cur.w = cur.wSum / cur.count;
        cur.rLog = diskLogVal(cur.r);
        cur.wLog = diskLogVal(cur.w);
        cur.maxLog = Math.max(cur.rLog, cur.wLog);
        this.readHist[idx] = cur.r;
        this.writeHist[idx] = cur.w;
      } else {
        let steps = Math.floor(elapsed / SCOPE_BUCKET_MS);
        if (steps > 24) {
          steps = 1;
          this._lastBucketMs = nowMs;
        } else {
          this._lastBucketMs += steps * SCOPE_BUCKET_MS;
        }
        const prev = this._buckets[this._buckets.length - 1];
        for (let s = 1; s <= steps; s++) {
          const t = s / steps;
          this._pushBucket(prev.r + (r - prev.r) * t, prev.w + (w - prev.w) * t);
        }
      }
    }

    render(disk, palette, opts = {}) {
      const pal = palette || getPalette();
      const safeDt = sanitizeDt(opts.dt);
      const snapImmediate = Boolean(opts.sync || opts.reducedMotion);
      const updateText = opts.updateText !== false;

      if (!this._hasSample && disk) {
        this.pushSample(disk.totalReadMbSec || 0, disk.totalWriteMbSec || 0);
      }
      if (!this._dispData || updateText || snapImmediate) {
        this._dispData = {
          readMbSec: disk?.totalReadMbSec ?? this._targetRead ?? 0,
          writeMbSec: disk?.totalWriteMbSec ?? this._targetWrite ?? 0,
          totalIops: disk?.totalIops ?? 0,
          maxLatencyMs: disk?.maxLatencyMs ?? 0
        };
      }
      const disp = this._dispData;

      const tipAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.120);
      this._smoothRead += (this._targetRead - this._smoothRead) * tipAlpha;
      this._smoothWrite += (this._targetWrite - this._smoothWrite) * tipAlpha;
      if (snapImmediate) {
        this._smoothRead = this._targetRead;
        this._smoothWrite = this._targetWrite;
      }

      const tipReadLog = diskLogVal(this._smoothRead);
      const tipWriteLog = diskLogVal(this._smoothWrite);
      let rawMaxLog = Math.max(1.5, tipReadLog, tipWriteLog);
      for (let i = 0; i < this._buckets.length; i++) {
        const m = this._buckets[i].maxLog;
        if (m > rawMaxLog) rawMaxLog = m;
      }

      const scaleTau = rawMaxLog >= this._scalePeak ? 0.10 : 0.90;
      const scaleAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, scaleTau);
      this._scalePeak += (rawMaxLog - this._scalePeak) * scaleAlpha;
      if (snapImmediate) this._scalePeak = rawMaxLog;

      const tipDelta = Math.max(Math.abs(this._targetRead - this._smoothRead), Math.abs(this._targetWrite - this._smoothWrite));
      const scaleDelta = Math.abs(rawMaxLog - this._scalePeak);
      const stillNeeds = !snapImmediate && (tipDelta > 0.02 || scaleDelta > 0.015);
      if (!stillNeeds && !snapImmediate) {
        this._smoothRead = this._targetRead;
        this._smoothWrite = this._targetWrite;
        this._scalePeak = rawMaxLog;
      }

      const { ctx, w, h } = setupCanvas(this.canvas, this._sizeTracker, Boolean(opts.sync));
      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);

      const denom = Math.max(1.2, this._scalePeak);
      const scaleLogRatio = (lv) => clamp(lv / denom, 0, 1);
      const compact = Boolean(opts.compact) || h < 66;
      const plotW = Math.max(10, w - 16);
      const rightX = w - 8;
      const pxPerBucket = plotW / Math.max(1, SCOPE_MAX_BUCKETS - 1);

      const buildPoints = (isRead, mapY) => {
        const len = this._buckets.length;
        if (len === 0) return 0;
        const pts = this._pts;
        const lastTipLog = isRead ? tipReadLog : tipWriteLog;
        if (len === 1) {
          const y0 = mapY(scaleLogRatio(lastTipLog));
          pts[0].x = Math.max(8, rightX - pxPerBucket);
          pts[0].y = y0;
          pts[1].x = rightX;
          pts[1].y = y0;
          return 2;
        }
        for (let i = 0; i < len; i++) {
          const lv = (i === len - 1)
            ? lastTipLog
            : (isRead ? this._buckets[i].rLog : this._buckets[i].wLog);
          pts[i].x = rightX - (len - 1 - i) * pxPerBucket;
          pts[i].y = mapY(scaleLogRatio(lv));
        }
        return len;
      };

      if (compact) {
        const topY = 4;
        const botY = h - 4;
        const spanH = Math.max(6, botY - topY);
        const pts = this._pts;
        const drawLine = (isRead, col, fillAlpha) => {
          const count = buildPoints(isRead, ratio => botY - ratio * spanH);
          if (count < 2) return;
          ctx.beginPath();
          ctx.moveTo(pts[0].x, botY);
          ctx.lineTo(pts[0].x, pts[0].y);
          drawSmoothCurve(ctx, pts, true, count);
          ctx.lineTo(pts[count - 1].x, botY);
          ctx.closePath();
          ctx.fillStyle = rgba(col, fillAlpha, pal);
          ctx.fill();

          ctx.beginPath();
          drawSmoothCurve(ctx, pts, true, count);
          ctx.strokeStyle = col;
          ctx.lineWidth = 1.6;
          ctx.stroke();
        };
        drawLine(true, pal.diskRead, 0.16);
        drawLine(false, pal.diskWrite, 0.12);

        if (opts.narrowCard) {
          ctx.font = '600 9.5px "Cascadia Code", Consolas, monospace';
          const rNum = (disp.readMbSec || 0).toFixed(1);
          const wNum = (disp.writeMbSec || 0).toFixed(1);
          const rStr = `读${rNum}`;
          const midStr = ' · ';
          const wStr = `写${wNum} MB/s`;
          const totalW = ctx.measureText(rStr + midStr + wStr).width + 10;
          const pillW = Math.min(w - 12, totalW);
          const px = w - 6 - pillW;
          const py = 3;
          ctx.fillStyle = rgba(pal.surface, 0.86, pal);
          ctx.strokeStyle = rgba(pal.border, 0.8, pal);
          ctx.lineWidth = 1;
          ctx.beginPath();
          ctx.roundRect(px, py, pillW, 14, 4);
          ctx.fill();
          ctx.stroke();
          let tx = px + 5;
          ctx.textAlign = 'left';
          ctx.fillStyle = pal.diskRead;
          ctx.fillText(rStr, tx, py + 10.5);
          tx += ctx.measureText(rStr).width;
          ctx.fillStyle = pal.textMuted;
          ctx.fillText(midStr, tx, py + 10.5);
          tx += ctx.measureText(midStr).width;
          ctx.fillStyle = pal.diskWrite;
          ctx.fillText(wStr, tx, py + 10.5, Math.max(24, px + pillW - tx - 4));
        }
        return stillNeeds;
      }

      const midY = h * 0.52;
      const maxAmp = h * 0.34;

      ctx.strokeStyle = rgba(pal.border, 0.75, pal);
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(8, midY);
      ctx.lineTo(w - 8, midY);
      ctx.stroke();

      const pts = this._pts;
      const drawWave = (isRead, dir, col) => {
        const count = buildPoints(isRead, ratio => midY + dir * ratio * maxAmp);
        if (count < 2) return;

        ctx.beginPath();
        ctx.moveTo(pts[0].x, midY);
        ctx.lineTo(pts[0].x, pts[0].y);
        drawSmoothCurve(ctx, pts, true, count);
        ctx.lineTo(pts[count - 1].x, midY);
        ctx.closePath();
        ctx.fillStyle = rgba(col, 0.22, pal);
        ctx.fill();

        ctx.beginPath();
        drawSmoothCurve(ctx, pts, true, count);
        ctx.strokeStyle = col;
        ctx.lineWidth = 1.6;
        ctx.stroke();
      };

      drawWave(true, -1, pal.diskRead);
      drawWave(false, +1, pal.diskWrite);

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      const leftTop = `▲ 读 ${(disp.readMbSec || 0).toFixed(1)} MB/s`;
      const rightTop = `IOPS ${Math.round(disp.totalIops || 0)} · ${(disp.maxLatencyMs || 0).toFixed(1)}ms`;
      ctx.textAlign = 'left';
      ctx.fillStyle = pal.diskRead;
      ctx.fillText(leftTop, 8, 13);
      ctx.fillStyle = pal.diskWrite;
      ctx.fillText(`▼ 写 ${(disp.writeMbSec || 0).toFixed(1)} MB/s`, 8, h - 5);

      if (ctx.measureText(leftTop).width + ctx.measureText(rightTop).width + 24 <= w) {
        ctx.textAlign = 'right';
        ctx.fillStyle = pal.textMuted;
        ctx.fillText(rightTop, w - 8, 13);
        ctx.textAlign = 'left';
      }

      return stillNeeds;
    }
  }

  /* ========================================================================
     4. NetworkSpectrumViz — Constant 30s Wall-Clock Dual-Polar Smooth Spectrum
        250ms per bucket * 120 buckets = 30s physical time window (rate-independent).
        Tip smoothing tau = 120ms, EMA scale damping, smooth spline curves.
     ======================================================================== */
  class NetworkSpectrumViz {
    constructor(canvas, opts = {}) {
      this.canvas = canvas;
      this.downHist = [];
      this.upHist = [];
      this.loopHist = [];
      this._buckets = [];
      this._pts = Array.from({ length: SCOPE_MAX_BUCKETS + 1 }, () => ({ x: 0, y: 0 }));
      this._lastBucketMs = 0;
      this._hasSample = false;
      this._targetDown = 0;
      this._targetUp = 0;
      this._targetLoop = 0;
      this._smoothDown = 0;
      this._smoothUp = 0;
      this._smoothLoop = 0;
      this._scalePeak = 2.0;
      this._dispData = null;
      this._sizeTracker = createCanvasSizeTracker(canvas, opts?.onResize);
    }

    _pushBucket(d, u, l) {
      const dLog = netLogVal(d);
      const uLog = netLogVal(u);
      this._buckets.push({ d, u, l, dSum: d, uSum: u, lSum: l, count: 1, dLog, uLog, maxLog: Math.max(dLog, uLog) });
      this.downHist.push(d);
      this.upHist.push(u);
      this.loopHist.push(l);
      if (this._buckets.length > SCOPE_MAX_BUCKETS) {
        this._buckets.shift();
        this.downHist.shift();
        this.upHist.shift();
        this.loopHist.shift();
      }
    }

    pushSample(downMbps, upMbps, loopMbps, tsMs) {
      const nowMs = Number.isFinite(tsMs) ? tsMs : performance.now();
      const d = Math.max(0, Number(downMbps) || 0);
      const u = Math.max(0, Number(upMbps) || 0);
      const l = Math.max(0, Number(loopMbps) || 0);
      this._targetDown = d;
      this._targetUp = u;
      this._targetLoop = l;

      if (!this._hasSample || this._buckets.length === 0) {
        this._hasSample = true;
        this._lastBucketMs = nowMs;
        this._smoothDown = d;
        this._smoothUp = u;
        this._smoothLoop = l;
        this._pushBucket(d, u, l);
        return;
      }

      const elapsed = Math.max(0, nowMs - this._lastBucketMs);
      if (elapsed < SCOPE_BUCKET_MS) {
        const idx = this._buckets.length - 1;
        const cur = this._buckets[idx];
        cur.dSum += d;
        cur.uSum += u;
        cur.lSum += l;
        cur.count += 1;
        cur.d = cur.dSum / cur.count;
        cur.u = cur.uSum / cur.count;
        cur.l = cur.lSum / cur.count;
        cur.dLog = netLogVal(cur.d);
        cur.uLog = netLogVal(cur.u);
        cur.maxLog = Math.max(cur.dLog, cur.uLog);
        this.downHist[idx] = cur.d;
        this.upHist[idx] = cur.u;
        this.loopHist[idx] = cur.l;
      } else {
        let steps = Math.floor(elapsed / SCOPE_BUCKET_MS);
        if (steps > 24) {
          steps = 1;
          this._lastBucketMs = nowMs;
        } else {
          this._lastBucketMs += steps * SCOPE_BUCKET_MS;
        }
        const prev = this._buckets[this._buckets.length - 1];
        for (let s = 1; s <= steps; s++) {
          const t = s / steps;
          this._pushBucket(
            prev.d + (d - prev.d) * t,
            prev.u + (u - prev.u) * t,
            prev.l + (l - prev.l) * t
          );
        }
      }
    }

    _formatRate(mbps, unit) {
      if (unit === 'bytes') {
        const mbs = (mbps || 0) / 8;
        if (mbs >= 1) return `${mbs.toFixed(1)} MB/s`;
        return `${(mbs * 1024).toFixed(0)} KB/s`;
      }
      return `${(mbps || 0).toFixed(1)} Mbps`;
    }

    render(net, palette, opts = {}) {
      const pal = palette || getPalette();
      const safeDt = sanitizeDt(opts.dt);
      const snapImmediate = Boolean(opts.sync || opts.reducedMotion);
      const updateText = opts.updateText !== false;
      const compact = Boolean(opts.compact);
      const unit = opts.netRateUnit;

      if (!this._hasSample && net) {
        this.pushSample(
          net.physicalDownMbps || 0,
          net.physicalUpMbps || 0,
          (net.loopbackDownMbps || 0) + (net.loopbackUpMbps || 0)
        );
      }

      if (!this._dispData || updateText || snapImmediate) {
        this._dispData = {
          physicalDownMbps: net?.physicalDownMbps ?? this._targetDown ?? 0,
          physicalUpMbps: net?.physicalUpMbps ?? this._targetUp ?? 0,
          loopbackTotalMbps: ((net?.loopbackDownMbps ?? 0) + (net?.loopbackUpMbps ?? 0)) || this._targetLoop || 0,
          wanConnCount: net?.wanConnCount ?? 0,
          lanConnCount: net?.lanConnCount ?? 0
        };
      }
      const disp = this._dispData;

      const tipAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, 0.120);
      this._smoothDown += (this._targetDown - this._smoothDown) * tipAlpha;
      this._smoothUp += (this._targetUp - this._smoothUp) * tipAlpha;
      this._smoothLoop += (this._targetLoop - this._smoothLoop) * tipAlpha;
      if (snapImmediate) {
        this._smoothDown = this._targetDown;
        this._smoothUp = this._targetUp;
        this._smoothLoop = this._targetLoop;
      }

      const tipDownLog = netLogVal(this._smoothDown);
      const tipUpLog = netLogVal(this._smoothUp);
      let rawMaxLog = Math.max(1.5, tipDownLog, tipUpLog);
      for (let i = 0; i < this._buckets.length; i++) {
        const m = this._buckets[i].maxLog;
        if (m > rawMaxLog) rawMaxLog = m;
      }

      const scaleTau = rawMaxLog >= this._scalePeak ? 0.10 : 0.90;
      const scaleAlpha = snapImmediate ? 1 : expSmoothingAlpha(safeDt, scaleTau);
      this._scalePeak += (rawMaxLog - this._scalePeak) * scaleAlpha;
      if (snapImmediate) this._scalePeak = rawMaxLog;

      const tipDelta = Math.max(
        Math.abs(this._targetDown - this._smoothDown),
        Math.abs(this._targetUp - this._smoothUp)
      );
      const scaleDelta = Math.abs(rawMaxLog - this._scalePeak);
      const stillNeeds = !snapImmediate && (tipDelta > 0.02 || scaleDelta > 0.015);
      if (!stillNeeds && !snapImmediate) {
        this._smoothDown = this._targetDown;
        this._smoothUp = this._targetUp;
        this._smoothLoop = this._targetLoop;
        this._scalePeak = rawMaxLog;
      }

      const { ctx, w, h } = setupCanvas(this.canvas, this._sizeTracker, Boolean(opts.sync));
      ctx.fillStyle = pal.canvas;
      ctx.fillRect(0, 0, w, h);

      const denom = Math.max(1.2, this._scalePeak);
      const scaleLogRatio = (lv) => clamp(lv / denom, 0, 1);
      const isCompact = compact || h < 66;
      const plotW = Math.max(10, w - 16);
      const rightX = w - 8;
      const pxPerBucket = plotW / Math.max(1, SCOPE_MAX_BUCKETS - 1);

      const buildPoints = (channel, mapY) => {
        const len = this._buckets.length;
        if (len === 0) return 0;
        const pts = this._pts;
        const isDown = channel === 'd';
        const lastTipLog = isDown ? tipDownLog : tipUpLog;
        if (len === 1) {
          const y0 = mapY(scaleLogRatio(lastTipLog));
          pts[0].x = Math.max(8, rightX - pxPerBucket);
          pts[0].y = y0;
          pts[1].x = rightX;
          pts[1].y = y0;
          return 2;
        }
        for (let i = 0; i < len; i++) {
          const lv = (i === len - 1)
            ? lastTipLog
            : (isDown ? this._buckets[i].dLog : this._buckets[i].uLog);
          pts[i].x = rightX - (len - 1 - i) * pxPerBucket;
          pts[i].y = mapY(scaleLogRatio(lv));
        }
        return len;
      };

      if (isCompact) {
        const topY = 4;
        const botY = h - 4;
        const spanH = Math.max(6, botY - topY);
        const pts = this._pts;
        const drawLine = (channel, col, fillAlpha) => {
          const count = buildPoints(channel, ratio => botY - ratio * spanH);
          if (count < 2) return;
          ctx.beginPath();
          ctx.moveTo(pts[0].x, botY);
          ctx.lineTo(pts[0].x, pts[0].y);
          drawSmoothCurve(ctx, pts, true, count);
          ctx.lineTo(pts[count - 1].x, botY);
          ctx.closePath();
          ctx.fillStyle = rgba(col, fillAlpha, pal);
          ctx.fill();

          ctx.beginPath();
          drawSmoothCurve(ctx, pts, true, count);
          ctx.strokeStyle = col;
          ctx.lineWidth = 1.6;
          ctx.stroke();
        };
        drawLine('d', pal.netDown, 0.16);
        drawLine('u', pal.netUp, 0.12);

        if (opts.narrowCard) {
          ctx.font = '600 9.5px "Cascadia Code", Consolas, monospace';
          const dTxt = `↓${this._formatRate(disp.physicalDownMbps, unit)}`;
          const midStr = ' · ';
          const uTxt = `↑${this._formatRate(disp.physicalUpMbps, unit)}`;
          const totalW = ctx.measureText(dTxt + midStr + uTxt).width + 10;
          const pillW = Math.min(w - 12, totalW);
          const px = w - 6 - pillW;
          const py = 3;
          ctx.fillStyle = rgba(pal.surface, 0.86, pal);
          ctx.strokeStyle = rgba(pal.border, 0.8, pal);
          ctx.lineWidth = 1;
          ctx.beginPath();
          ctx.roundRect(px, py, pillW, 14, 4);
          ctx.fill();
          ctx.stroke();
          let tx = px + 5;
          ctx.textAlign = 'left';
          ctx.fillStyle = pal.netDown;
          ctx.fillText(dTxt, tx, py + 10.5);
          tx += ctx.measureText(dTxt).width;
          ctx.fillStyle = pal.textMuted;
          ctx.fillText(midStr, tx, py + 10.5);
          tx += ctx.measureText(midStr).width;
          ctx.fillStyle = pal.netUp;
          ctx.fillText(uTxt, tx, py + 10.5, Math.max(24, px + pillW - tx - 4));
        }
        return stillNeeds;
      }

      const midY = h * 0.52;
      const maxAmp = h * 0.34;
      ctx.strokeStyle = rgba(pal.border, 0.75, pal);
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(8, midY);
      ctx.lineTo(w - 8, midY);
      ctx.stroke();

      const pts = this._pts;
      const drawWave = (channel, dir, col) => {
        const count = buildPoints(channel, ratio => midY + dir * ratio * maxAmp);
        if (count < 2) return;

        ctx.beginPath();
        ctx.moveTo(pts[0].x, midY);
        ctx.lineTo(pts[0].x, pts[0].y);
        drawSmoothCurve(ctx, pts, true, count);
        ctx.lineTo(pts[count - 1].x, midY);
        ctx.closePath();
        ctx.fillStyle = rgba(col, 0.22, pal);
        ctx.fill();

        ctx.beginPath();
        drawSmoothCurve(ctx, pts, true, count);
        ctx.strokeStyle = col;
        ctx.lineWidth = 1.6;
        ctx.stroke();
      };

      drawWave('d', -1, pal.netDown);
      drawWave('u', +1, pal.netUp);

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      const downLbl = `↓ ${this._formatRate(disp.physicalDownMbps, unit)}`;
      const upLbl = `↑ ${this._formatRate(disp.physicalUpMbps, unit)}`;
      ctx.textAlign = 'left';
      ctx.fillStyle = pal.netDown;
      ctx.fillText(downLbl, 8, 13);
      ctx.fillStyle = pal.netUp;
      ctx.fillText(upLbl, 8, h - 5);

      const rightTop = `环回 ${this._formatRate(disp.loopbackTotalMbps, unit)} · 公网:${disp.wanConnCount} 局域:${disp.lanConnCount}`;
      if (ctx.measureText(downLbl).width + ctx.measureText(rightTop).width + 24 <= w) {
        ctx.textAlign = 'right';
        ctx.fillStyle = pal.netLoopback || pal.textMuted;
        ctx.fillText(rightTop, w - 8, 13);
        ctx.textAlign = 'left';
      }

      return stillNeeds;
    }
  }

  /* ========================================================================
     5. TimelineScrubberViz — 60s 4-Metric Replay Track (cpu | net | mem | disk)
        Fast-attack / slow-decay scale envelope for net & disk to eliminate auto-scale jump,
        pointercancel/lostpointercapture cleanup, state signature exposure for P4 skip.
     ======================================================================== */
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

    getStateSignature(timeline, replayOffsetSec, metric, palette) {
      const tl = timeline || [];
      const n = tl.length;
      const first = n > 0 ? tl[0] : null;
      const last = n > 0 ? tl[n - 1] : null;
      const m = metric || this.metric;
      const palKey = palette?.key || computePaletteKey();
      const sizeSig = this._sizeTracker ? `${this._sizeTracker.w || 0}x${this._sizeTracker.h || 0}` : '0x0';
      const tailVal = last
        ? `${last.timeLabel || ''}|${(last.cpuTimePct || 0).toFixed(2)}|${(last.physicalUsedPct || 0).toFixed(2)}|${(last.netDownMbps || 0).toFixed(3)}|${(last.diskReadMbSec || 0).toFixed(3)}|${last.hasSpike ? 1 : 0}`
        : 'empty';
      const headVal = first ? `${first.timeLabel || ''}|${first.hasSpike ? 1 : 0}` : 'empty';
      return `${sizeSig}|${n}|${replayOffsetSec || 0}|${m}|${palKey}|${headVal}|${tailVal}`;
    }

    _bindEvents() {
      let dragging = false;
      let activePid = null;
      const pick = (clientX) => {
        if (!this.timeline || this.timeline.length < 2) return;
        const rect = this.canvas.getBoundingClientRect();
        const ratio = clamp((clientX - rect.left) / Math.max(1, rect.width), 0, 1);
        const idx = Math.round(ratio * (this.timeline.length - 1));
        const offsetFromLatest = (this.timeline.length - 1) - idx;
        if (this.onScrub) this.onScrub(offsetFromLatest);
      };
      const endScrub = (e) => {
        if (!dragging) return;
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
        dragging = true;
        activePid = e.pointerId;
        try { this.canvas.setPointerCapture(e.pointerId); } catch (_) {}
        pick(e.clientX);
      });
      this.canvas.addEventListener('pointermove', (e) => {
        if (dragging) pick(e.clientX);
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
      let rawPeak = 1.0;
      let envNeedsMore = false;
      let netDownVals = null, netUpVals = null;
      let diskReadVals = null, diskWriteVals = null;

      if (n >= 2) {
        if (metric === 'net') {
          netDownVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.netDownMbps || 0) * 4));
          netUpVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.netUpMbps || 0) * 4));
          rawPeak = Math.max(1.2, ...netDownVals, ...netUpVals);
          if (snapImmediate || rawPeak >= this._netPeakEnv) {
            this._netPeakEnv = rawPeak;
          } else {
            this._netPeakEnv += (rawPeak - this._netPeakEnv) * expSmoothingAlpha(safeDt, 1.2);
            if (Math.abs(rawPeak - this._netPeakEnv) <= 0.015) this._netPeakEnv = rawPeak;
            else envNeedsMore = true;
          }
        } else if (metric === 'disk') {
          diskReadVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.diskReadMbSec || 0)));
          diskWriteVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.diskWriteMbSec || 0)));
          rawPeak = Math.max(1.0, ...diskReadVals, ...diskWriteVals);
          if (snapImmediate || rawPeak >= this._diskPeakEnv) {
            this._diskPeakEnv = rawPeak;
          } else {
            this._diskPeakEnv += (rawPeak - this._diskPeakEnv) * expSmoothingAlpha(safeDt, 1.2);
            if (Math.abs(rawPeak - this._diskPeakEnv) <= 0.015) this._diskPeakEnv = rawPeak;
            else envNeedsMore = true;
          }
        }
      }

      const { ctx, w, h, dpr, resized } = setupCanvas(this.canvas, this._sizeTracker, Boolean(opts.sync));
      const baseSig = this.getStateSignature(this.timeline, this.replayOffsetSec, metric, pal);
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

      const padX = 6;
      const plotTop = 10;
      const botPad = 4;
      const plotH = Math.max(8, h - plotTop - botPad);
      const baseY = h - botPad;
      const usableW = Math.max(10, w - padX * 2);
      const step = usableW / Math.max(1, n - 1);

      const plotAreaAndLine = (values, maxVal, color, fillAlpha, lineWidth) => {
        const denom = Math.max(1e-6, maxVal);
        if (fillAlpha > 0) {
          ctx.beginPath();
          ctx.moveTo(padX, baseY);
          for (let i = 0; i < n; i++) {
            const x = padX + i * step;
            const ratio = clamp((values[i] || 0) / denom, 0, 1);
            ctx.lineTo(x, baseY - ratio * plotH);
          }
          ctx.lineTo(padX + (n - 1) * step, baseY);
          ctx.closePath();
          ctx.fillStyle = rgba(color, fillAlpha, pal);
          ctx.fill();
        }
        if (lineWidth > 0) {
          ctx.beginPath();
          for (let i = 0; i < n; i++) {
            const x = padX + i * step;
            const ratio = clamp((values[i] || 0) / denom, 0, 1);
            const y = baseY - ratio * plotH;
            if (i === 0) ctx.moveTo(x, y);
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
        for (let i = 0; i < n; i++) {
          if (this.timeline[i].perProcessNetRecorded === false) {
            const x0 = padX + i * step - step * 0.5;
            const x1 = padX + i * step + step * 0.5;
            for (let sx = Math.max(padX, x0); sx < Math.min(w - padX, x1); sx += 4) {
              ctx.beginPath();
              ctx.moveTo(sx, h - 1);
              ctx.lineTo(sx + 3, h - 6);
              ctx.stroke();
            }
          }
        }
        ctx.restore();

        plotAreaAndLine(netDownVals, this._netPeakEnv, pal.netDown, 0.24, 1.6);
        plotAreaAndLine(netUpVals, this._netPeakEnv, pal.netUp, 0, 1.5);
      } else if (metric === 'mem') {
        const physVals = this.timeline.map(t => t.physicalUsedPct || 0);
        const commitVals = this.timeline.map(t => t.commitPct || 0);
        plotAreaAndLine(physVals, 100, pal.memPhys, 0.24, 1.6);
        if (commitVals.some(v => v > 0)) {
          plotAreaAndLine(commitVals, 100, pal.memCommit, 0, 1.4);
        }
      } else if (metric === 'disk') {
        plotAreaAndLine(diskReadVals, this._diskPeakEnv, pal.diskRead, 0.22, 1.6);
        plotAreaAndLine(diskWriteVals, this._diskPeakEnv, pal.diskWrite, 0, 1.5);
      } else {
        const memVals = this.timeline.map(t => t.physicalUsedPct || 0);
        const cpuVals = this.timeline.map(t => t.cpuTimePct || 0);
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

      const activeIdx = clamp((n - 1) - this.replayOffsetSec, 0, n - 1);
      const cx = padX + activeIdx * step;

      if (this.replayOffsetSec > 0) {
        if (cx < w - padX) {
          ctx.fillStyle = rgba(pal.canvas, pal.isLight ? 0.45 : 0.52, pal);
          ctx.fillRect(cx, 0, (w - padX) - cx, h);
        }

        ctx.strokeStyle = pal.warning;
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.moveTo(cx, 1);
        ctx.lineTo(cx, h - 1);
        ctx.stroke();

        const tagText = `-${this.replayOffsetSec}s`;
        ctx.font = '700 10px "Cascadia Code", Consolas, monospace';
        const pillW = ctx.measureText(tagText).width + 10;
        const pillH = 15;
        const px = clamp(cx - pillW / 2, 6, Math.max(6, w - pillW - 6));
        const py = 2;
        ctx.fillStyle = pal.warning;
        ctx.beginPath();
        ctx.roundRect(px, py, pillW, pillH, 4);
        ctx.fill();
        ctx.fillStyle = pal.onWarning;
        ctx.textAlign = 'center';
        ctx.fillText(tagText, px + pillW / 2, py + 11);
        ctx.textAlign = 'left';
      } else {
        ctx.strokeStyle = pal.accent;
        ctx.lineWidth = 1.8;
        ctx.beginPath();
        ctx.moveTo(cx, 2);
        ctx.lineTo(cx, h - 2);
        ctx.stroke();
      }

      return envNeedsMore;
    }
  }

  root.CoreSpecViz = {
    getPalette,
    invalidatePaletteCache,
    CoreMatrix3D,
    MemoryDualChamberViz,
    DiskOscilloscopeViz,
    NetworkSpectrumViz,
    TimelineScrubberViz
  };
})(window);
