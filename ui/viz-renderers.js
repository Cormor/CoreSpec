/* ==========================================================================
   核鉴 CoreSpec v1.1 — Production 3D Optical & Event-Driven Canvas Renderers
   Zero CDN · Strict Right-Handed 3D Perspective · 2D Cross-Product Back-Face Culling
   Compact 2D All-Core Micro-Grid · Zero-Collision Memory Chamber · 4-Metric 60s Replay
   ========================================================================== */
(function (root) {
  'use strict';

  function clamp(v, min, max) {
    return Math.max(min, Math.min(max, v));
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
    cachedPaletteKey = key;
    cachedPalette = {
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
    return cachedPalette;
  }

  function hexToRgb(hex) {
    const s = (hex || '').trim();
    const m = /^#?([0-9a-f]{6})$/i.exec(s);
    if (m) {
      const n = parseInt(m[1], 16);
      return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
    }
    const rgb = /rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/i.exec(s);
    if (rgb) return [Number(rgb[1]), Number(rgb[2]), Number(rgb[3])];
    return [56, 225, 245];
  }

  function rgba(color, a) {
    const [r, g, b] = hexToRgb(color);
    return `rgba(${r},${g},${b},${a})`;
  }

  function shade(color, mult) {
    const [r, g, b] = hexToRgb(color);
    const c = v => Math.max(0, Math.min(255, Math.round(v * mult)));
    return `rgb(${c(r)},${c(g)},${c(b)})`;
  }

  function setupCanvas(canvas) {
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const rect = canvas.getBoundingClientRect();
    const w = Math.max(20, Math.floor(rect.width));
    const h = Math.max(20, Math.floor(rect.height));
    const tw = Math.round(w * dpr);
    const th = Math.round(h * dpr);
    if (canvas.width !== tw || canvas.height !== th) {
      canvas.width = tw;
      canvas.height = th;
    }
    const ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    return { ctx, w, h, dpr };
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
        Auto-lifts 3D pitch when canvas height < 200px to prevent occlusion;
        Switches to interactive 2D all-core thermal micro-grid when compact
        or canvasHeight < 130px, returning identical coreIndex hit targets.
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
      this._bindEvents();
    }

    _notifyWake() {
      if (this.cb.onWake) this.cb.onWake();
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

    _bindEvents() {
      let startX = 0, startY = 0, moved = 0;

      this.canvas.addEventListener('pointerdown', (e) => {
        this.dragging = true;
        startX = e.clientX;
        startY = e.clientY;
        moved = 0;
        this.canvas.setPointerCapture(e.pointerId);
        if (!this._lastRendered2D) {
          this.canvas.style.cursor = 'grabbing';
        }
        this._notifyWake();
      });

      this.canvas.addEventListener('pointermove', (e) => {
        const rect = this.canvas.getBoundingClientRect();
        const mx = e.clientX - rect.left;
        const my = e.clientY - rect.top;

        if (this.dragging && !this._lastRendered2D) {
          const dx = e.clientX - startX;
          const dy = e.clientY - startY;
          moved += Math.hypot(dx, dy);
          startX = e.clientX;
          startY = e.clientY;
          this.targetYaw += dx * 0.0085;
          this.targetPitch = clamp(this.targetPitch + dy * 0.0075, 0.24, 1.18);
          if (this.cb.onCameraChange) {
            this.cb.onCameraChange({ yaw: this.targetYaw, pitch: this.targetPitch, zoom: this.targetZoom, immediate: false });
          }
          this._notifyWake();
          return;
        }

        const hit = this._hitTest(mx, my);
        if (hit !== this.hoverCore) {
          this.hoverCore = hit;
          this.canvas.style.cursor = hit !== null ? 'pointer' : (this._lastRendered2D ? 'default' : 'grab');
          this._notifyWake();
        }
        if (this.cb.onHover) this.cb.onHover(hit, mx, my, e.clientX, e.clientY);
      });

      this.canvas.addEventListener('pointerup', (e) => {
        if (!this.dragging) return;
        this.dragging = false;
        this.canvas.style.cursor = this.hoverCore !== null ? 'pointer' : (this._lastRendered2D ? 'default' : 'grab');
        if (moved >= 5 && this.cb.onCameraChange) {
          this.cb.onCameraChange({ yaw: this.targetYaw, pitch: this.targetPitch, zoom: this.targetZoom, immediate: false });
        }
        if (moved < 5) {
          const rect = this.canvas.getBoundingClientRect();
          const mx = e.clientX - rect.left;
          const my = e.clientY - rect.top;
          const hit = this._hitTest(mx, my);
          this.selectedCore = (hit !== null && this.selectedCore !== hit) ? hit : null;
          if (this.cb.onSelect) this.cb.onSelect(this.selectedCore);
          this._notifyWake();
        }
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
          peak: c.totalPct || 0
        }));
      }
    }

    _computeLayout(cores) {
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

      return { positions, plates };
    }

    _render2DCompact(ctx, w, h, cores, palette, damp, reducedMotion) {
      this._lastRendered2D = true;
      this.hitItems = [];

      let maxCoreDelta = 0;
      for (let i = 0; i < cores.length; i++) {
        const c = cores[i];
        const sc = this.smoothCores[i];
        const targetK = (c.kernelPurePct || 0) + (c.dpcPct || 0) + (c.isrPct || 0);
        const targetU = c.userPct || 0;
        const targetT = c.totalPct || 0;
        maxCoreDelta = Math.max(maxCoreDelta, Math.abs(targetT - sc.total), Math.abs(targetK - sc.kernel));
        sc.user += (targetU - sc.user) * damp;
        sc.kernel += (targetK - sc.kernel) * damp;
        sc.total += (targetT - sc.total) * damp;
      }

      const n = cores.length;
      const pad = 5;
      const usableW = Math.max(20, w - pad * 2);
      const usableH = Math.max(20, h - pad * 2);
      const gap = usableW < 380 ? 3 : 4;

      // Symmetric layout for <=24 cores (e.g., 20 cores -> 10x2), switching to 3 rows only if cells < 30px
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
        const x = pad + col * (cellW + gap);
        const y = pad + row * (cellH + gap);

        const isSelected = this.selectedCore === c.index;
        const isHover = this.hoverCore === c.index;
        const dimmed = (this.selectedCore !== null && !isSelected) ||
          (this.filterMode === 'P' && c.cluster !== 'P') ||
          (this.filterMode === 'E' && c.cluster !== 'E');

        const barColor = sc.total >= 88
          ? palette.danger
          : (sc.total >= 65 ? palette.warning : (c.cluster === 'E' ? palette.cpuE : palette.cpuP));
        const fillRatio = clamp(sc.total / 100, 0, 1);

        // Clean card surface (zero muddy full-cell fill crossing digits)
        ctx.fillStyle = dimmed ? palette.canvas : palette.surfaceRaised;
        ctx.beginPath();
        ctx.roundRect(x, y, cellW, cellH, 4);
        ctx.fill();

        // Cell border
        ctx.strokeStyle = isSelected
          ? palette.accent
          : (isHover ? palette.borderControl : (dimmed ? rgba(palette.border, 0.5) : palette.border));
        ctx.lineWidth = isSelected ? 1.6 : (isHover ? 1.2 : 1.0);
        ctx.beginPath();
        ctx.roundRect(x, y, cellW, cellH, 4);
        ctx.stroke();

        // Upper zone: crisp label & percentage strictly separated from bottom progress bar
        const textAlpha = dimmed ? 0.45 : 1.0;
        const shortLabel = c.label || `${c.cluster || 'C'}${c.index}`;
        const pctStr = `${Math.round(sc.total)}%`;
        const cx = x + cellW * 0.5;
        const barH = cellH >= 56 ? 5 : 4;
        const barPadX = Math.min(4, Math.max(2, cellW * 0.08));
        const barY = y + cellH - barH - 3;
        const upperH = Math.max(10, barY - y);

        if (cellH >= 32 && cellW >= 26) {
          const lblFontPx = cellH >= 56 ? 10 : 9;
          const valFontPx = cellH >= 56 && cellW >= 36 ? 12.5 : (cellW >= 36 ? 11 : 10);
          const midY = y + upperH * 0.5;
          const lblY = cellH >= 56 ? (midY - 5) : (y + Math.max(10, upperH * 0.38));
          const valY = cellH >= 56 ? (midY + 11) : (y + Math.max(21, upperH * 0.82));
          ctx.font = `600 ${lblFontPx}px "Cascadia Code", Consolas, monospace`;
          ctx.textAlign = 'center';
          ctx.fillStyle = rgba(palette.textMuted, textAlpha);
          ctx.fillText(shortLabel, cx, lblY, cellW - 4);

          ctx.font = `700 ${valFontPx}px "Cascadia Code", Consolas, monospace`;
          ctx.fillStyle = rgba(palette.text, textAlpha);
          ctx.fillText(pctStr, cx, valY, cellW - 4);
        } else {
          ctx.font = '700 9.5px "Cascadia Code", Consolas, monospace';
          ctx.textAlign = 'center';
          ctx.fillStyle = rgba(palette.text, textAlpha);
          ctx.fillText(pctStr, cx, y + upperH * 0.5 + 3.5, cellW - 2);
        }

        // Bottom 4px solid load bar (completely below text zone)
        const trackX = x + barPadX;
        const trackW = Math.max(4, cellW - barPadX * 2);
        ctx.fillStyle = palette.dataTrack;
        ctx.beginPath();
        ctx.roundRect(trackX, barY, trackW, barH, 2);
        ctx.fill();

        if (fillRatio > 0.004) {
          const fillW = Math.max(2, fillRatio * trackW);
          ctx.fillStyle = dimmed ? rgba(barColor, 0.35) : barColor;
          ctx.beginPath();
          ctx.roundRect(trackX, barY, fillW, barH, 2);
          ctx.fill();
        }

        this.hitItems.push({
          coreIndex: c.index,
          polys: [[[x, y], [x + cellW, y], [x + cellW, y + cellH], [x, y + cellH]]]
        });
      }
      ctx.textAlign = 'left';

      if (reducedMotion) return false;
      return maxCoreDelta >= 0.35;
    }

    /**
     * Renders one frame and returns `true` if further damping frames are still needed.
     */
    render(cores, palette, dt, reducedMotion, opts) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);
      if (!cores || cores.length === 0) return false;

      this._ensureSmooth(cores);
      const dataDriven = Boolean(opts && opts.dataDriven);
      const camDamp = reducedMotion ? 1 : (1 - Math.exp(-Math.min(0.1, dt) * 11));
      const damp = (reducedMotion || (dataDriven && !this.dragging)) ? 1 : camDamp;

      const use2D = this.compactMode || (opts && opts.compact) || h < 130 || w < 220;
      if (use2D) {
        const more = this._render2DCompact(ctx, w, h, cores, palette, damp, reducedMotion);
        return dataDriven ? false : more;
      }

      this._lastRendered2D = false;
      this.yaw += (this.targetYaw - this.yaw) * camDamp;
      this.pitch += (this.targetPitch - this.pitch) * camDamp;
      this.zoom += (this.targetZoom - this.zoom) * camDamp;

      const maxDelta = Math.max(
        Math.abs(this.targetYaw - this.yaw),
        Math.abs(this.targetPitch - this.pitch),
        Math.abs(this.targetZoom - this.zoom)
      );

      // Auto-lift pitch when canvasHeight < 200 to prevent front prisms occluding rear prisms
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

      // 1. Draw CNC Optical Plates
      for (const pl of plates) {
        const accentHex = palette[pl.accentKey] || palette.accent;
        const yBase = -0.14;
        const baseQuad = [proj(pl.x0, yBase, pl.z0), proj(pl.x1, yBase, pl.z0), proj(pl.x1, yBase, pl.z1), proj(pl.x0, yBase, pl.z1)];
        drawPoly(baseQuad, rgba(palette.isLight ? '#1E293B' : '#000000', palette.isLight ? 0.08 : 0.36), null);

        const topPts = [proj(pl.x0, 0, pl.z0), proj(pl.x1, 0, pl.z0), proj(pl.x1, 0, pl.z1), proj(pl.x0, 0, pl.z1)];
        const rimEdges = [
          [topPts[3], topPts[2], baseQuad[2], baseQuad[3]],
          [topPts[2], topPts[1], baseQuad[1], baseQuad[2]],
          [topPts[1], topPts[0], baseQuad[0], baseQuad[1]],
          [topPts[0], topPts[3], baseQuad[3], baseQuad[0]]
        ];
        for (const q of rimEdges) {
          if (faceCross(q[0], q[1], q[2]) > 0) {
            drawPoly(q, rgba(accentHex, palette.isLight ? 0.20 : 0.16), rgba(accentHex, 0.36), 0.8);
          }
        }
        drawPoly(topPts, rgba(accentHex, palette.isLight ? 0.07 : 0.06), rgba(accentHex, 0.42), 1.1);

        ctx.strokeStyle = rgba(accentHex, palette.isLight ? 0.16 : 0.12);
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

        const lblPt = proj((pl.x0 + pl.x1) * 0.5, -0.05, pl.z1 + 0.55);
        ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
        ctx.textAlign = 'center';
        ctx.fillStyle = accentHex;
        ctx.fillText(pl.label, clamp(lblPt[0], 34, w - 34), clamp(lblPt[1], 14, h - 6));
      }

      // 2. Sort prisms strictly back-to-front by camera-space Z
      const items = [];
      let maxCoreDelta = 0;
      for (let i = 0; i < cores.length; i++) {
        const c = cores[i];
        const sc = this.smoothCores[i];
        const targetK = (c.kernelPurePct || 0) + (c.dpcPct || 0) + (c.isrPct || 0);
        const targetU = c.userPct || 0;
        const targetT = c.totalPct || 0;

        maxCoreDelta = Math.max(maxCoreDelta, Math.abs(targetT - sc.total), Math.abs(targetK - sc.kernel));
        sc.user += (targetU - sc.user) * damp;
        sc.kernel += (targetK - sc.kernel) * damp;
        sc.total += (targetT - sc.total) * damp;
        if (targetT > sc.peak) sc.peak = targetT;
        else sc.peak += (targetT - sc.peak) * (reducedMotion ? 1 : Math.min(1, dt * 0.6));

        const pos = positions.get(c.index);
        if (!pos) continue;
        const centerProj = proj(pos.gx, 0.8, pos.gz);
        items.push({ c, sc, gx: pos.gx, gz: pos.gz, halfW: pos.halfW, camZ: centerProj[2] });
      }

      items.sort((a, b) => a.camZ - b.camZ);
      this.hitItems = [];

      const maxH = 2.95;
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
          { name: 'front', shade: 0.94, pts: [b[3], b[2], t[2], t[3]] },
          { name: 'back',  shade: 0.72, pts: [b[1], b[0], t[0], t[1]] },
          { name: 'right', shade: 0.78, pts: [b[2], b[1], t[1], t[2]] },
          { name: 'left',  shade: 0.86, pts: [b[0], b[3], t[3], t[0]] },
          { name: 'top',   shade: 1.24, pts: [t[3], t[2], t[1], t[0]] }
        ];
      };

      let floatingBadge = null;

      for (const it of items) {
        const { c, sc, gx, gz, halfW } = it;
        const isSelected = this.selectedCore === c.index;
        const isHover = this.hoverCore === c.index;
        const dimmed = (this.selectedCore !== null && !isSelected) ||
          (this.filterMode === 'P' && c.cluster !== 'P') ||
          (this.filterMode === 'E' && c.cluster !== 'E');

        const alpha = dimmed ? 0.22 : 1.0;
        const lift = isHover ? 0.13 : (isSelected ? 0.09 : 0);

        const kH = (Math.min(100, sc.kernel) / 100) * maxH;
        const uH = (Math.min(100, sc.user) / 100) * maxH;
        const totH = Math.max(0.08, Math.min(maxH, kH + uH));
        const peakH = Math.min(maxH, (sc.peak / 100) * maxH);
        const userColor = sc.total >= 88 ? palette.danger : (c.cluster === 'E' ? palette.cpuE : palette.cpuP);

        const shellFaces = buildBoxFaces(gx, gz, halfW * 1.04, lift, lift + maxH);
        const shellFrontPolys = [];
        for (const f of shellFaces) {
          if (faceCross(f.pts[0], f.pts[1], f.pts[2]) >= 0) {
            drawPoly(f.pts, null, rgba(palette.borderControl, alpha * 0.14), 0.65);
          } else {
            shellFrontPolys.push(f.pts);
          }
        }
        this.hitItems.push({ coreIndex: c.index, polys: shellFrontPolys });

        const drawSolid = (y0, y1, colorHex, segAlpha, hasTopCap) => {
          if (y1 - y0 <= 0.015) return;
          const faces = buildBoxFaces(gx, gz, halfW * 0.91, y0, y1);
          for (const f of faces) {
            if (f.name === 'top' && !hasTopCap) continue;
            if (faceCross(f.pts[0], f.pts[1], f.pts[2]) >= 0) continue;

            let fillStyle;
            if (f.name === 'top') {
              fillStyle = rgba(shade(colorHex, 1.24), Math.min(1, segAlpha + 0.08));
            } else {
              const minY = Math.min(f.pts[0][1], f.pts[1][1], f.pts[2][1], f.pts[3][1]);
              const maxY = Math.max(f.pts[0][1], f.pts[1][1], f.pts[2][1], f.pts[3][1]);
              const grad = ctx.createLinearGradient(0, minY, 0, maxY);
              grad.addColorStop(0, rgba(shade(colorHex, f.shade * 1.12), segAlpha));
              grad.addColorStop(1, rgba(shade(colorHex, f.shade * 0.72), segAlpha));
              fillStyle = grad;
            }
            drawPoly(f.pts, fillStyle, rgba(shade(colorHex, 1.32), segAlpha * 0.40), 0.7);
          }
        };

        if (kH > 0.02) drawSolid(lift, lift + kH, palette.cpuKernel, alpha * 0.92, uH <= 0.02);
        if (uH > 0.02) drawSolid(lift + kH, lift + totH, userColor, alpha * 0.90, true);
        else if (kH <= 0.02) drawSolid(lift, lift + 0.08, userColor, alpha * 0.45, true);

        if (peakH > totH + 0.14 && !dimmed) {
          const py = lift + peakH;
          const hw = halfW * 0.91;
          const wafer = [
            proj(gx - hw, py, gz + hw),
            proj(gx + hw, py, gz + hw),
            proj(gx + hw, py, gz - hw),
            proj(gx - hw, py, gz - hw)
          ];
          drawPoly(wafer, rgba(palette.accent, 0.22), rgba(palette.accent, 0.85), 1.1);
        }

        for (const pts of shellFrontPolys) {
          drawPoly(
            pts,
            rgba(isSelected ? palette.accent : palette.text, (isSelected ? 0.08 : (isHover ? 0.05 : 0.015)) * alpha),
            rgba(isSelected ? palette.accent : palette.borderControl, alpha * (isSelected ? 0.88 : (isHover ? 0.55 : 0.25))),
            isSelected ? 1.35 : 0.78
          );
        }

        if (isSelected || isHover) {
          const topCenter = proj(gx, lift + maxH + 0.32, gz);
          floatingBadge = { x: topCenter[0], y: topCenter[1], text: `${c.label} ${Math.round(sc.total)}%` };
        }
      }

      // Draw clamped floating badge last so it is never occluded or clipped
      if (floatingBadge) {
        ctx.font = '700 11px "Cascadia Code", Consolas, monospace';
        const tw = ctx.measureText(floatingBadge.text).width + 12;
        const th = 18;
        const bx = clamp(floatingBadge.x - tw / 2, 6, Math.max(6, w - tw - 6));
        const by = clamp(floatingBadge.y - th / 2, 6, Math.max(6, h - th - 6));
        ctx.fillStyle = palette.surfaceRaised;
        ctx.strokeStyle = palette.accent;
        ctx.lineWidth = 1.1;
        ctx.beginPath();
        ctx.roundRect(bx, by, tw, th, 5);
        ctx.fill();
        ctx.stroke();
        ctx.fillStyle = palette.text;
        ctx.textAlign = 'center';
        ctx.fillText(floatingBadge.text, bx + tw / 2, by + 12.5);
        ctx.textAlign = 'left';
      }

      if (reducedMotion) return false;
      if (opts && opts.dataDriven) {
        return this.dragging || maxDelta >= 0.002;
      }
      return this.dragging || maxDelta >= 0.002 || maxCoreDelta >= 0.35;
    }
  }

  /* ========================================================================
     2. MemoryDualChamberViz — Zero-Collision Dual Chamber + Compact Dual-Track
        Strict 5-segment decoupling for Color-Vision Dark & Light modes:
          活跃=memPhys | 压缩=warning | 已改=cpuKernel | 备用=cpuE(45%)/info(45%) | 空闲=textMuted(16%)
     ======================================================================== */
  class MemoryDualChamberViz {
    constructor(canvas) {
      this.canvas = canvas;
    }

    _getPhysicalSegments(mem, palette) {
      const standbyCol = palette.isColorVision
        ? rgba(palette.cpuE, 0.45)
        : rgba(palette.info, 0.45);
      return [
        { val: mem.workingActiveGb || 0, col: palette.memPhys, label: '活跃' },
        { val: mem.compressedGb || 0, col: palette.warning, label: '压缩' },
        { val: mem.modifiedGb || 0, col: palette.cpuKernel, label: '已改' },
        { val: mem.standbyGb || 0, col: standbyCol, label: mem.hasDetailedStandbySplit ? '备用' : '可用' },
        { val: mem.freeGb || 0, col: rgba(palette.textMuted, 0.16), label: '空闲' }
      ];
    }

    _renderCompactHorizontal(ctx, w, h, mem, palette) {
      const pad = 10;
      const trackW = Math.max(40, w - pad * 2);
      const showFooter = h >= 112;
      const footerReserve = showFooter ? 20 : 6;
      const trackH = clamp(Math.floor((h - 46 - footerReserve) / 2), 10, 22);
      const y1 = showFooter ? Math.max(22, Math.round((h - footerReserve - (trackH * 2 + 24)) * 0.45) + 18) : 22;
      const y2 = y1 + trackH + (showFooter ? 26 : 22);

      ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
      const physLeft = `物理 ${mem.physicalUsedGb.toFixed(1)}/${mem.physicalTotalGb.toFixed(0)}G`;
      const physRight = `压缩 ${mem.compressedGb.toFixed(1)}G`;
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

      // Track 1: Physical segmented horizontal bar
      ctx.fillStyle = palette.dataTrack;
      ctx.strokeStyle = rgba(palette.border, 0.9);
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

      // Track 2: Commit horizontal bar with zero-collision right label fitting
      const comLeft = `提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`;
      const comLeftW = ctx.measureText(comLeft).width;
      ctx.textAlign = 'left';
      ctx.fillStyle = palette.memCommit;
      ctx.fillText(comLeft, pad, y2 - 6, trackW);

      const invCandidates = mem.inversionCount > 0
        ? [
            `▲ ${mem.inversionCount} 高提交 (${mem.topInversionRatio}×)`,
            `▲ ${mem.inversionCount} 高提交`,
            `▲ ${mem.inversionCount}`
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
        ctx.fillStyle = mem.inversionCount > 0 ? palette.warning : palette.success;
        ctx.fillText(fittedRight, w - pad, y2 - 6);
      }
      ctx.textAlign = 'left';

      ctx.fillStyle = palette.dataTrack;
      ctx.strokeStyle = rgba(palette.border, 0.9);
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

      // Physical limit tick on commit track (dual-side surface guard + top anchor)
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
        const footText = `压缩 ${mem.compressedGb.toFixed(1)}G · 内核 ${(mem.kernelPagedGb + mem.kernelNonPagedGb).toFixed(1)}G · 空闲 ${mem.freeGb.toFixed(1)}G`;
        ctx.fillText(footText, pad, Math.min(h - 6, y2 + trackH + 17), trackW);
      }
    }

    render(mem, palette, opts) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);
      if (!mem) return;

      if ((opts && opts.compact && h < 130) || h < 120) {
        this._renderCompactHorizontal(ctx, w, h, mem, palette);
        return;
      }

      const pad = 10;
      const barW = Math.max(40, (w - pad * 3) / 2);
      const lx = pad;
      const rx = pad * 2 + barW;

      // Measure bottom legend to decide 1-line vs 2-line footer (ZERO text collision!)
      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      const leftLegend = `压缩 ${mem.compressedGb.toFixed(1)}G · 内核 ${(mem.kernelPagedGb + mem.kernelNonPagedGb).toFixed(1)}G`;
      const rightLegend = mem.inversionCount > 0
        ? `▲ ${mem.inversionCount} 高提交 (${mem.topInversionRatio}×)`
        : '◆ 物理/提交健康';
      const leftW = ctx.measureText(leftLegend).width;
      const rightW = ctx.measureText(rightLegend).width;
      const twoLineFooter = (leftW + rightW + 14) > (w - pad * 2);

      const topY = 22;
      const footerH = twoLineFooter ? 32 : 20;
      const barH = Math.max(16, h - topY - footerH - 4);

      // Top chamber labels (clamped / ellipsized if narrow)
      ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
      ctx.textAlign = 'left';
      ctx.fillStyle = palette.memPhys;
      ctx.fillText(`物理 ${mem.physicalUsedGb.toFixed(1)}/${mem.physicalTotalGb.toFixed(0)}G`, lx, 14, barW);

      ctx.fillStyle = palette.memCommit;
      ctx.fillText(`提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`, rx, 14, barW);

      // Draw chamber tracks
      const drawTrack = (x) => {
        ctx.fillStyle = palette.dataTrack;
        ctx.strokeStyle = rgba(palette.border, 0.85);
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.roundRect(x, topY, barW, barH, 6);
        ctx.fill();
        ctx.stroke();
      };
      drawTrack(lx);
      drawTrack(rx);

      // Left chamber: Stacked 5 physical segments bottom-to-top
      const physTot = Math.max(0.1, mem.physicalTotalGb);
      const segs = this._getPhysicalSegments(mem, palette);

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

      // Right chamber: Virtual Commit Charge vs Physical Limit
      const comTot = Math.max(0.1, mem.commitLimitGb);
      const comRatio = clamp(mem.commitChargeGb / comTot, 0, 1);
      const comH = comRatio * (barH - 2);
      ctx.save();
      ctx.beginPath();
      ctx.roundRect(rx + 1, topY + 1, barW - 2, barH - 2, 5);
      ctx.clip();
      const grad = ctx.createLinearGradient(0, topY + barH - comH, 0, topY + barH);
      grad.addColorStop(0, mem.commitPct >= 82 ? palette.danger : palette.memCommit);
      grad.addColorStop(1, rgba(palette.memCommit, 0.45));
      ctx.fillStyle = grad;
      ctx.fillRect(rx + 1, topY + barH - 1 - comH, barW - 2, comH);
      ctx.restore();

      // Physical RAM watermark dashed line
      const physLineY = topY + barH - (clamp(mem.physicalTotalGb / comTot, 0, 1) * (barH - 2));
      ctx.save();
      ctx.setLineDash([4, 3]);
      ctx.strokeStyle = palette.warning;
      ctx.lineWidth = 1.2;
      ctx.beginPath();
      ctx.moveTo(rx, physLineY);
      ctx.lineTo(rx + barW, physLineY);
      ctx.stroke();
      ctx.restore();

      // 92% opaque capsule pill for "物理上限线" with adaptive width degradation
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
      ctx.fillStyle = rgba(palette.surface, 0.92);
      ctx.strokeStyle = palette.warning;
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.roundRect(capX, capY, capW, capH, 4);
      ctx.fill();
      ctx.stroke();
      ctx.fillStyle = palette.warning;
      ctx.textAlign = 'left';
      ctx.fillText(capText, capX + 5, capY + 11, capW - 8);

      // Bottom summary legend (guaranteed zero overlap)
      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      if (twoLineFooter) {
        const yLine1 = h - 18;
        const yLine2 = h - 5;
        ctx.textAlign = 'left';
        ctx.fillStyle = palette.textMuted;
        ctx.fillText(leftLegend, lx, yLine1, w - pad * 2);
        ctx.fillStyle = mem.inversionCount > 0 ? palette.warning : palette.success;
        ctx.fillText(rightLegend, lx, yLine2, w - pad * 2);
      } else {
        const yLine = h - 6;
        ctx.textAlign = 'left';
        ctx.fillStyle = palette.textMuted;
        ctx.fillText(leftLegend, lx, yLine);
        ctx.textAlign = 'right';
        ctx.fillStyle = mem.inversionCount > 0 ? palette.warning : palette.success;
        ctx.fillText(rightLegend, w - pad, yLine);
        ctx.textAlign = 'left';
      }
    }
  }

  /* ========================================================================
     3. DiskOscilloscopeViz — Dual-Polar Log Oscilloscope + Compact Trend Line
     ======================================================================== */
  class DiskOscilloscopeViz {
    constructor(canvas) {
      this.canvas = canvas;
      this.readHist = [];
      this.writeHist = [];
    }

    pushSample(readMb, writeMb) {
      this.readHist.push(readMb || 0);
      this.writeHist.push(writeMb || 0);
      if (this.readHist.length > 60) this.readHist.shift();
      if (this.writeHist.length > 60) this.writeHist.shift();
    }

    render(disk, palette, opts) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);

      const logScale = (mb) => Math.min(1, Math.log10(1 + Math.max(0, mb)) / 3.0);
      const compact = (opts && opts.compact) || h < 66;

      if (compact) {
        const topY = 4;
        const botY = h - 4;
        const spanH = Math.max(6, botY - topY);
        const drawLine = (arr, col, fillAlpha) => {
          if (!arr || arr.length === 0) return;
          const pts = arr.length === 1 ? [arr[0], arr[0]] : arr;
          const step = (w - 16) / Math.max(1, pts.length - 1);
          const offset = 8;
          ctx.beginPath();
          ctx.moveTo(offset, botY);
          for (let i = 0; i < pts.length; i++) {
            ctx.lineTo(offset + i * step, botY - logScale(pts[i]) * spanH);
          }
          ctx.lineTo(offset + (pts.length - 1) * step, botY);
          ctx.closePath();
          ctx.fillStyle = rgba(col, fillAlpha);
          ctx.fill();

          ctx.beginPath();
          for (let i = 0; i < pts.length; i++) {
            const x = offset + i * step;
            const y = botY - logScale(pts[i]) * spanH;
            if (i === 0) ctx.moveTo(x, y);
            else ctx.lineTo(x, y);
          }
          ctx.strokeStyle = col;
          ctx.lineWidth = 1.6;
          ctx.stroke();
        };
        drawLine(this.readHist, palette.diskRead, 0.16);
        drawLine(this.writeHist, palette.diskWrite, 0.12);

        if (opts && opts.narrowCard) {
          ctx.font = '600 9.5px "Cascadia Code", Consolas, monospace';
          const rNum = (disk?.totalReadMbSec ?? 0).toFixed(1);
          const wNum = (disk?.totalWriteMbSec ?? 0).toFixed(1);
          const rStr = `读${rNum}`;
          const midStr = ' · ';
          const wStr = `写${wNum} MB/s`;
          const totalW = ctx.measureText(rStr + midStr + wStr).width + 10;
          const pillW = Math.min(w - 12, totalW);
          const px = w - 6 - pillW;
          const py = 3;
          ctx.fillStyle = rgba(palette.surface, 0.86);
          ctx.strokeStyle = rgba(palette.border, 0.8);
          ctx.lineWidth = 1;
          ctx.beginPath();
          ctx.roundRect(px, py, pillW, 14, 4);
          ctx.fill();
          ctx.stroke();
          let tx = px + 5;
          ctx.textAlign = 'left';
          ctx.fillStyle = palette.diskRead;
          ctx.fillText(rStr, tx, py + 10.5);
          tx += ctx.measureText(rStr).width;
          ctx.fillStyle = palette.textMuted;
          ctx.fillText(midStr, tx, py + 10.5);
          tx += ctx.measureText(midStr).width;
          ctx.fillStyle = palette.diskWrite;
          ctx.fillText(wStr, tx, py + 10.5, Math.max(24, px + pillW - tx - 4));
        }
        return;
      }

      const midY = h * 0.52;
      const maxAmp = h * 0.34;

      ctx.strokeStyle = rgba(palette.border, 0.75);
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(8, midY);
      ctx.lineTo(w - 8, midY);
      ctx.stroke();

      const drawWave = (arr, dir, col) => {
        if (!arr || arr.length === 0) return;
        const pts = arr.length === 1 ? [arr[0], arr[0]] : arr;
        const step = (w - 16) / Math.max(1, pts.length - 1);
        const offset = 8;

        ctx.beginPath();
        ctx.moveTo(offset, midY);
        for (let i = 0; i < pts.length; i++) {
          const x = offset + i * step;
          const y = midY + dir * logScale(pts[i]) * maxAmp;
          ctx.lineTo(x, y);
        }
        ctx.lineTo(offset + (pts.length - 1) * step, midY);
        ctx.closePath();
        ctx.fillStyle = rgba(col, 0.22);
        ctx.fill();

        ctx.beginPath();
        for (let i = 0; i < pts.length; i++) {
          const x = offset + i * step;
          const y = midY + dir * logScale(pts[i]) * maxAmp;
          if (i === 0) ctx.moveTo(x, y);
          else ctx.lineTo(x, y);
        }
        ctx.strokeStyle = col;
        ctx.lineWidth = 1.6;
        ctx.stroke();
      };

      drawWave(this.readHist, -1, palette.diskRead);
      drawWave(this.writeHist, +1, palette.diskWrite);

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      const leftTop = `▲ 读 ${(disk?.totalReadMbSec ?? 0).toFixed(1)} MB/s`;
      const rightTop = `IOPS ${Math.round(disk?.totalIops ?? 0)} · ${(disk?.maxLatencyMs ?? 0).toFixed(1)}ms`;
      ctx.textAlign = 'left';
      ctx.fillStyle = palette.diskRead;
      ctx.fillText(leftTop, 8, 13);
      ctx.fillStyle = palette.diskWrite;
      ctx.fillText(`▼ 写 ${(disk?.totalWriteMbSec ?? 0).toFixed(1)} MB/s`, 8, h - 5);

      if (ctx.measureText(leftTop).width + ctx.measureText(rightTop).width + 24 <= w) {
        ctx.textAlign = 'right';
        ctx.fillStyle = palette.textMuted;
        ctx.fillText(rightTop, w - 8, 13);
        ctx.textAlign = 'left';
      }
    }
  }

  /* ========================================================================
     4. NetworkSpectrumViz — Physical vs Loopback Spectrum + Compact Trend Line
     ======================================================================== */
  class NetworkSpectrumViz {
    constructor(canvas) {
      this.canvas = canvas;
      this.downHist = [];
      this.upHist = [];
      this.loopHist = [];
    }

    pushSample(downMbps, upMbps, loopMbps) {
      this.downHist.push(downMbps || 0);
      this.upHist.push(upMbps || 0);
      this.loopHist.push(loopMbps || 0);
      if (this.downHist.length > 60) {
        this.downHist.shift();
        this.upHist.shift();
        this.loopHist.shift();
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

    render(net, palette, opts) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);

      const logScale = (mbps) => Math.min(1, Math.log10(1 + Math.max(0, mbps) * 4) / 3.2);
      const compact = (opts && opts.compact) || h < 66;
      const unit = opts && opts.netRateUnit;

      if (compact) {
        const topY = 4;
        const botY = h - 4;
        const spanH = Math.max(6, botY - topY);
        const drawLine = (arr, col, fillAlpha) => {
          if (!arr || arr.length === 0) return;
          const pts = arr.length === 1 ? [arr[0], arr[0]] : arr;
          const step = (w - 16) / Math.max(1, pts.length - 1);
          const offset = 8;
          ctx.beginPath();
          ctx.moveTo(offset, botY);
          for (let i = 0; i < pts.length; i++) {
            ctx.lineTo(offset + i * step, botY - logScale(pts[i]) * spanH);
          }
          ctx.lineTo(offset + (pts.length - 1) * step, botY);
          ctx.closePath();
          ctx.fillStyle = rgba(col, fillAlpha);
          ctx.fill();

          ctx.beginPath();
          for (let i = 0; i < pts.length; i++) {
            const x = offset + i * step;
            const y = botY - logScale(pts[i]) * spanH;
            if (i === 0) ctx.moveTo(x, y);
            else ctx.lineTo(x, y);
          }
          ctx.strokeStyle = col;
          ctx.lineWidth = 1.6;
          ctx.stroke();
        };
        drawLine(this.downHist, palette.netDown, 0.16);
        drawLine(this.upHist, palette.netUp, 0.12);

        if (opts && opts.narrowCard) {
          ctx.font = '600 9.5px "Cascadia Code", Consolas, monospace';
          const dTxt = `↓${this._formatRate(net?.physicalDownMbps, unit)}`;
          const midStr = ' · ';
          const uTxt = `↑${this._formatRate(net?.physicalUpMbps, unit)}`;
          const totalW = ctx.measureText(dTxt + midStr + uTxt).width + 10;
          const pillW = Math.min(w - 12, totalW);
          const px = w - 6 - pillW;
          const py = 3;
          ctx.fillStyle = rgba(palette.surface, 0.86);
          ctx.strokeStyle = rgba(palette.border, 0.8);
          ctx.lineWidth = 1;
          ctx.beginPath();
          ctx.roundRect(px, py, pillW, 14, 4);
          ctx.fill();
          ctx.stroke();
          let tx = px + 5;
          ctx.textAlign = 'left';
          ctx.fillStyle = palette.netDown;
          ctx.fillText(dTxt, tx, py + 10.5);
          tx += ctx.measureText(dTxt).width;
          ctx.fillStyle = palette.textMuted;
          ctx.fillText(midStr, tx, py + 10.5);
          tx += ctx.measureText(midStr).width;
          ctx.fillStyle = palette.netUp;
          ctx.fillText(uTxt, tx, py + 10.5, Math.max(24, px + pillW - tx - 4));
        }
        return;
      }

      const midY = h * 0.52;
      const maxAmp = h * 0.34;
      ctx.strokeStyle = rgba(palette.border, 0.75);
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(8, midY);
      ctx.lineTo(w - 8, midY);
      ctx.stroke();

      const drawBars = (arr, dir, col) => {
        if (!arr || arr.length === 0) return;
        const step = (w - 16) / Math.max(1, arr.length);
        const start = 8;
        const barW = clamp(step - 1.5, 1.8, 12);
        ctx.fillStyle = rgba(col, 0.85);
        for (let i = 0; i < arr.length; i++) {
          const bh = Math.max(1.5, logScale(arr[i]) * maxAmp);
          const x = start + i * step;
          ctx.fillRect(x, dir < 0 ? midY - bh : midY + 1, barW, bh);
        }
      };

      drawBars(this.downHist, -1, palette.netDown);
      drawBars(this.upHist, +1, palette.netUp);

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      const downLbl = `↓ ${this._formatRate(net?.physicalDownMbps, unit)}`;
      const upLbl = `↑ ${this._formatRate(net?.physicalUpMbps, unit)}`;
      ctx.textAlign = 'left';
      ctx.fillStyle = palette.netDown;
      ctx.fillText(downLbl, 8, 13);
      ctx.fillStyle = palette.netUp;
      ctx.fillText(upLbl, 8, h - 5);

      const lpMbps = (net?.loopbackDownMbps ?? 0) + (net?.loopbackUpMbps ?? 0);
      const rightTop = `环回 ${this._formatRate(lpMbps, unit)} · 公网:${net?.wanConnCount ?? 0} 局域:${net?.lanConnCount ?? 0}`;
      if (ctx.measureText(downLbl).width + ctx.measureText(rightTop).width + 24 <= w) {
        ctx.textAlign = 'right';
        ctx.fillStyle = palette.netLoopback || palette.textMuted;
        ctx.fillText(rightTop, w - 8, 13);
        ctx.textAlign = 'left';
      }
    }
  }

  /* ========================================================================
     5. TimelineScrubberViz — 60s 4-Metric Replay Track (cpu | net | mem | disk)
        - Net mode always plots real host down/up curves + bottom micro-hatch
          for seconds with perProcessNetRecorded === false (never obscures curve)
        - 5px diamond spike anchors (CPU / MEM / DISK / NET)
        - Replay dim overlay to right of cursor + clamped "-Xs" amber pill
     ======================================================================== */
  class TimelineScrubberViz {
    constructor(canvas, onScrub) {
      this.canvas = canvas;
      this.onScrub = onScrub;
      this.timeline = [];
      this.replayOffsetSec = 0;
      this.metric = 'cpu'; // 'cpu' | 'net' | 'mem' | 'disk'
      this._bindEvents();
    }

    setMetric(metric) {
      if (metric === 'cpu' || metric === 'net' || metric === 'mem' || metric === 'disk') {
        this.metric = metric;
      }
    }

    _bindEvents() {
      let dragging = false;
      const pick = (clientX) => {
        if (!this.timeline || this.timeline.length < 2) return;
        const rect = this.canvas.getBoundingClientRect();
        const ratio = clamp((clientX - rect.left) / Math.max(1, rect.width), 0, 1);
        const idx = Math.round(ratio * (this.timeline.length - 1));
        const offsetFromLatest = (this.timeline.length - 1) - idx;
        if (this.onScrub) this.onScrub(offsetFromLatest);
      };

      this.canvas.addEventListener('pointerdown', (e) => {
        dragging = true;
        this.canvas.setPointerCapture(e.pointerId);
        pick(e.clientX);
      });
      this.canvas.addEventListener('pointermove', (e) => {
        if (dragging) pick(e.clientX);
      });
      this.canvas.addEventListener('pointerup', () => { dragging = false; });
      this.canvas.addEventListener('pointercancel', () => { dragging = false; });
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

    render(timeline, replayOffsetSec, palette, opts) {
      this.timeline = timeline || [];
      this.replayOffsetSec = replayOffsetSec || 0;
      const metric = (opts && opts.metric) ? opts.metric : this.metric;

      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);

      const n = this.timeline.length;
      if (n < 2) {
        ctx.font = '600 10.5px "Cascadia Code", Consolas, monospace';
        ctx.fillStyle = palette.textMuted;
        ctx.fillText('正在积累 60 秒历史记录...', 10, h / 2 + 3.5);
        return;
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
          ctx.fillStyle = rgba(color, fillAlpha);
          ctx.fill();
        }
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
      };

      if (metric === 'net') {
        // Gentle bottom micro-hatch for seconds without per-process ETW recording
        // (never obscures real host curve above!)
        ctx.save();
        ctx.strokeStyle = rgba(palette.textMuted, 0.32);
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

        const downVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.netDownMbps || 0) * 4));
        const upVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.netUpMbps || 0) * 4));
        const peakLog = Math.max(1.2, ...downVals, ...upVals);
        plotAreaAndLine(downVals, peakLog, palette.netDown, 0.24, 1.6);
        plotAreaAndLine(upVals, peakLog, palette.netUp, 0, 1.5);
      } else if (metric === 'mem') {
        const physVals = this.timeline.map(t => t.physicalUsedPct || 0);
        const commitVals = this.timeline.map(t => t.commitPct || 0);
        plotAreaAndLine(physVals, 100, palette.memPhys, 0.24, 1.6);
        if (commitVals.some(v => v > 0)) {
          plotAreaAndLine(commitVals, 100, palette.memCommit, 0, 1.4);
        }
      } else if (metric === 'disk') {
        const readVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.diskReadMbSec || 0)));
        const writeVals = this.timeline.map(t => Math.log10(1 + Math.max(0, t.diskWriteMbSec || 0)));
        const peakLog = Math.max(1.0, ...readVals, ...writeVals);
        plotAreaAndLine(readVals, peakLog, palette.diskRead, 0.22, 1.6);
        plotAreaAndLine(writeVals, peakLog, palette.diskWrite, 0, 1.5);
      } else {
        // Default: 'cpu'
        const memVals = this.timeline.map(t => t.physicalUsedPct || 0);
        const cpuVals = this.timeline.map(t => t.cpuTimePct || 0);
        plotAreaAndLine(memVals, 100, palette.memPhys, 0.14, 0);
        plotAreaAndLine(cpuVals, 100, palette.cpuP, 0.12, 1.7);
      }

      // 8px dedicated top spike lane (cy=4.5, inverted triangle + 1px canvas halo)
      for (let i = 0; i < n; i++) {
        const t = this.timeline[i];
        if (!t.hasSpike) continue;
        const x = padX + i * step;
        const st = (t.spikeType || '').toUpperCase();
        const col = st === 'NET'
          ? palette.netUp
          : (st === 'DISK'
            ? palette.diskWrite
            : ((st === 'COMMIT' || st === 'MEM') ? palette.memCommit : palette.danger));
        this._drawSpikeTriangle(ctx, x, 4.5, 3.2, col, palette.canvas);
      }

      // Active scrubber cursor + Replay translucent right mask + clamped "-Xs" amber pill
      const activeIdx = clamp((n - 1) - this.replayOffsetSec, 0, n - 1);
      const cx = padX + activeIdx * step;

      if (this.replayOffsetSec > 0) {
        if (cx < w - padX) {
          ctx.fillStyle = rgba(palette.canvas, palette.isLight ? 0.45 : 0.52);
          ctx.fillRect(cx, 0, (w - padX) - cx, h);
        }

        ctx.strokeStyle = palette.warning;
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
        ctx.fillStyle = palette.warning;
        ctx.beginPath();
        ctx.roundRect(px, py, pillW, pillH, 4);
        ctx.fill();
        ctx.fillStyle = palette.onWarning;
        ctx.textAlign = 'center';
        ctx.fillText(tagText, px + pillW / 2, py + 11);
        ctx.textAlign = 'left';
      } else {
        ctx.strokeStyle = palette.accent;
        ctx.lineWidth = 1.8;
        ctx.beginPath();
        ctx.moveTo(cx, 2);
        ctx.lineTo(cx, h - 2);
        ctx.stroke();
      }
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
