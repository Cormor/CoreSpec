/* ==========================================================================
   核鉴 CoreSpec — Production 3D Optical & Event-Driven Canvas Renderers
   Zero CDN · Strict Right-Handed 3D Perspective · 2D Cross-Product Back-Face Culling
   Event-driven 0-idle static charts + Capped <=30fps On-Demand rAF for 3D damping
   ========================================================================== */
(function (root) {
  'use strict';

  function getPalette() {
    const cs = getComputedStyle(document.documentElement);
    const g = (k, fb) => (cs.getPropertyValue(k) || '').trim() || fb;
    return {
      canvas: g('--canvas', '#0F181A'),
      surface: g('--surface', '#172225'),
      surfaceRaised: g('--surface-raised', '#202E32'),
      border: g('--border', '#3E575C'),
      borderControl: g('--border-control', '#7F9FA1'),
      text: g('--text', '#E7F6F5'),
      textMuted: g('--text-muted', '#AFC8C8'),
      accent: g('--accent', '#64D6C9'),
      cpuP: g('--viz-cpu-p', '#75D9CB'),
      cpuE: g('--viz-cpu-e', '#91B9FF'),
      cpuKernel: g('--viz-cpu-kernel', '#F6B479'),
      memPhys: g('--viz-mem-phys', '#91B9FF'),
      memCommit: g('--viz-mem-commit', '#E2A4E5'),
      diskRead: g('--viz-disk-read', '#72D6A4'),
      diskWrite: g('--viz-disk-write', '#FFD27A'),
      netDown: g('--viz-net-down', '#75D9CB'),
      netUp: g('--viz-net-up', '#E2A4E5'),
      success: g('--success', '#72D6A4'),
      warning: g('--warning', '#FFD27A'),
      danger: g('--danger', '#FF8F86'),
      info: g('--info', '#8CCBFF'),
      dataTrack: g('--data-track', '#202E32'),
      isLight: document.documentElement.getAttribute('data-theme') === 'light'
    };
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
    return [100, 214, 201];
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
     1. CoreMatrix3D — Dynamic Heterogeneous/Homogeneous Optical Core Matrix
        Right-handed (+X right, +Y up, +Z toward camera), true perspective,
        strict painter's sort, 2D cross-product back-face culling, double-layer glass shell.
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

    _bindEvents() {
      let startX = 0, startY = 0, moved = 0;

      this.canvas.addEventListener('pointerdown', (e) => {
        this.dragging = true;
        startX = e.clientX;
        startY = e.clientY;
        moved = 0;
        this.canvas.setPointerCapture(e.pointerId);
        this.canvas.style.cursor = 'grabbing';
        this._notifyWake();
      });

      this.canvas.addEventListener('pointermove', (e) => {
        const rect = this.canvas.getBoundingClientRect();
        const mx = e.clientX - rect.left;
        const my = e.clientY - rect.top;

        if (this.dragging) {
          const dx = e.clientX - startX;
          const dy = e.clientY - startY;
          moved += Math.hypot(dx, dy);
          startX = e.clientX;
          startY = e.clientY;
          this.targetYaw += dx * 0.0085;
          this.targetPitch = Math.max(0.24, Math.min(1.18, this.targetPitch + dy * 0.0075));
          this._notifyWake();
          return;
        }

        let hit = null;
        for (let i = this.hitItems.length - 1; i >= 0; i--) {
          if (this.hitItems[i].polys.some(poly => pointInPoly(mx, my, poly))) {
            hit = this.hitItems[i].coreIndex;
            break;
          }
        }
        if (hit !== this.hoverCore) {
          this.hoverCore = hit;
          this.canvas.style.cursor = hit !== null ? 'pointer' : 'grab';
          this._notifyWake();
        }
        if (this.cb.onHover) this.cb.onHover(hit, mx, my);
      });

      this.canvas.addEventListener('pointerup', (e) => {
        if (!this.dragging) return;
        this.dragging = false;
        this.canvas.style.cursor = this.hoverCore !== null ? 'pointer' : 'grab';
        if (moved < 5) {
          const rect = this.canvas.getBoundingClientRect();
          const mx = e.clientX - rect.left;
          const my = e.clientY - rect.top;
          let hit = null;
          for (let i = this.hitItems.length - 1; i >= 0; i--) {
            if (this.hitItems[i].polys.some(poly => pointInPoly(mx, my, poly))) {
              hit = this.hitItems[i].coreIndex;
              break;
            }
          }
          this.selectedCore = (hit !== null && this.selectedCore !== hit) ? hit : null;
          if (this.cb.onSelect) this.cb.onSelect(this.selectedCore);
          this._notifyWake();
        }
      });

      this.canvas.addEventListener('pointerleave', () => {
        if (!this.dragging && this.hoverCore !== null) {
          this.hoverCore = null;
          if (this.cb.onHover) this.cb.onHover(null, 0, 0);
          this._notifyWake();
        }
      });

      this.canvas.addEventListener('wheel', (e) => {
        e.preventDefault();
        this.targetZoom = Math.max(0.76, Math.min(1.42, this.targetZoom - e.deltaY * 0.0008));
        this._notifyWake();
      }, { passive: false });

      this.canvas.addEventListener('dblclick', () => this.resetView());
    }

    resetView() {
      this.targetYaw = -0.44;
      this.targetPitch = 0.50;
      this.targetZoom = 1.0;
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

        placeCluster(pCores, -5.2, -0.5, 2.0, `P-CORE · ${pCores.length}核`, 'cpuP');
        placeCluster(eCores, 0.5, 5.2, 2.2, `E-CORE · ${eCores.length}核`, 'cpuE');
      } else {
        const n = Math.max(1, cores.length);
        const cols = Math.min(8, Math.max(2, Math.ceil(Math.sqrt(n * 1.6))));
        const rows = Math.max(1, Math.ceil(n / cols));
        const xSpan = 4.9;
        const zSpan = 2.15;
        const stepX = (xSpan * 2) / cols;
        const stepZ = (zSpan * 2) / rows;
        const hw = Math.min(0.40, Math.min(stepX, stepZ) * 0.31);

        plates.push({ x0: -xSpan - 0.18, x1: xSpan + 0.18, z0: -zSpan - 0.18, z1: zSpan + 0.18, cols, rows, label: `LOGICAL CORES · ${n}核`, accentKey: 'cpuP' });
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

    /**
     * Renders one frame and returns `true` if further damping frames are still needed.
     */
    render(cores, palette, dt, reducedMotion) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);
      if (!cores || cores.length === 0) return false;

      this._ensureSmooth(cores);
      const damp = reducedMotion ? 1 : (1 - Math.exp(-Math.min(0.1, dt) * 11));
      this.yaw += (this.targetYaw - this.yaw) * damp;
      this.pitch += (this.targetPitch - this.pitch) * damp;
      this.zoom += (this.targetZoom - this.zoom) * damp;

      let maxDelta = Math.max(
        Math.abs(this.targetYaw - this.yaw),
        Math.abs(this.targetPitch - this.pitch),
        Math.abs(this.targetZoom - this.zoom)
      );

      const cosY = Math.cos(this.yaw), sinY = Math.sin(this.yaw);
      const cosP = Math.cos(this.pitch), sinP = Math.sin(this.pitch);
      const camDist = 17.5;
      const fov = 16.5;
      const scale = Math.min(w / 500, h / 255) * 37.0 * this.zoom;
      const cx = w * 0.50;
      const cy = h * 0.59;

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

        const lblPt = proj((pl.x0 + pl.x1) * 0.5, -0.05, pl.z1 + 0.58);
        ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
        ctx.textAlign = 'center';
        ctx.fillStyle = accentHex;
        ctx.fillText(pl.label, lblPt[0], lblPt[1]);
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

        // Glass shell back edges first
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

        // Peak hold wafer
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

        // Glass shell front bevel edges last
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
          const tagText = `${c.label} ${Math.round(sc.total)}%`;
          ctx.font = '700 11px "Cascadia Code", Consolas, monospace';
          const tw = ctx.measureText(tagText).width + 10;
          ctx.fillStyle = palette.surfaceRaised;
          ctx.strokeStyle = palette.accent;
          ctx.lineWidth = 1.1;
          ctx.beginPath();
          ctx.roundRect(topCenter[0] - tw / 2, topCenter[1] - 11, tw, 17, 5);
          ctx.fill();
          ctx.stroke();
          ctx.fillStyle = palette.text;
          ctx.textAlign = 'center';
          ctx.fillText(tagText, topCenter[0], topCenter[1] + 1);
        }
      }

      if (reducedMotion) return false;
      return this.dragging || maxDelta >= 0.002 || maxCoreDelta >= 0.35;
    }
  }

  /* ========================================================================
     2. MemoryDualChamberViz — Event-Driven Physical 6-Part vs Virtual Commit
     ======================================================================== */
  class MemoryDualChamberViz {
    constructor(canvas) {
      this.canvas = canvas;
    }

    render(mem, palette) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);
      if (!mem) return;

      const pad = 12;
      const barW = Math.max(40, (w - pad * 3) / 2);
      const topY = 26;
      const barH = Math.max(12, h - topY - 40);

      // Left chamber: Physical RAM Ledger
      const lx = pad;
      const rx = pad * 2 + barW;

      ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
      ctx.textAlign = 'left';
      ctx.fillStyle = palette.memPhys;
      ctx.fillText(`物理 ${mem.physicalUsedGb.toFixed(1)}/${mem.physicalTotalGb.toFixed(0)}G`, lx, 16);

      ctx.fillStyle = palette.memCommit;
      ctx.fillText(`提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`, rx, 16);

      // Draw chamber tracks
      const drawTrack = (x) => {
        ctx.fillStyle = palette.dataTrack;
        ctx.strokeStyle = rgba(palette.border, 0.8);
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.roundRect(x, topY, barW, barH, 6);
        ctx.fill();
        ctx.stroke();
      };
      drawTrack(lx);
      drawTrack(rx);

      // Stacked physical segments bottom-to-top
      const physTot = Math.max(0.1, mem.physicalTotalGb);
      const segs = [
        { val: mem.workingActiveGb, col: palette.memPhys, label: '活跃' },
        { val: mem.compressedGb, col: palette.warning, label: '压缩' },
        { val: mem.modifiedGb, col: palette.cpuKernel, label: '已改' },
        { val: mem.standbyGb, col: rgba(palette.info, 0.45), label: mem.hasDetailedStandbySplit ? '备用' : '可用' },
        { val: mem.freeGb, col: rgba(palette.success, 0.25), label: '空闲' }
      ];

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

      // Right chamber: Virtual Commit Charge vs Physical Line + Commit Limit
      const comTot = Math.max(0.1, mem.commitLimitGb);
      const comRatio = Math.min(1, mem.commitChargeGb / comTot);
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

      // Physical RAM watermark line on Commit Chamber (shows commit exceeding physical RAM)
      const physLineY = topY + barH - (Math.min(1, mem.physicalTotalGb / comTot) * (barH - 2));
      ctx.save();
      ctx.setLineDash([4, 3]);
      ctx.strokeStyle = palette.warning;
      ctx.lineWidth = 1.2;
      ctx.beginPath();
      ctx.moveTo(rx, physLineY);
      ctx.lineTo(rx + barW, physLineY);
      ctx.stroke();
      ctx.restore();

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      ctx.fillStyle = palette.warning;
      ctx.fillText('物理上限线', rx + 5, Math.max(topY + 12, physLineY - 4));

      // Bottom summary legend (compact so left & right never collide)
      const fy = h - 22;
      ctx.fillStyle = palette.textMuted;
      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      ctx.fillText(`压缩 ${mem.compressedGb.toFixed(1)}G · 内核 ${(mem.kernelPagedGb + mem.kernelNonPagedGb).toFixed(1)}G`, lx, fy + 10);

      ctx.fillStyle = mem.inversionCount > 0 ? palette.warning : palette.success;
      const invTxt = mem.inversionCount > 0
        ? `▲ ${mem.inversionCount} 倒挂 (${mem.topInversionRatio}×)`
        : '◆ 物理/提交健康';
      ctx.fillText(invTxt, rx, fy + 10);
    }
  }

  /* ========================================================================
     3. DiskOscilloscopeViz — Event-Driven Dual-Polar Log Oscilloscope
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

    render(disk, palette) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);

      const midY = h * 0.52;
      const maxAmp = h * 0.36;

      // Center zero axis
      ctx.strokeStyle = rgba(palette.border, 0.7);
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(8, midY);
      ctx.lineTo(w - 8, midY);
      ctx.stroke();

      const logScale = (mb) => Math.min(1, Math.log10(1 + Math.max(0, mb)) / 3.0); // 0..1000 MB/s

      const drawWave = (arr, dir, col) => {
        if (arr.length < 2) return;
        const step = (w - 16) / 59;
        const offset = 8 + (60 - arr.length) * step;

        ctx.beginPath();
        ctx.moveTo(offset, midY);
        for (let i = 0; i < arr.length; i++) {
          const x = offset + i * step;
          const y = midY + dir * logScale(arr[i]) * maxAmp;
          ctx.lineTo(x, y);
        }
        ctx.lineTo(offset + (arr.length - 1) * step, midY);
        ctx.closePath();
        ctx.fillStyle = rgba(col, 0.22);
        ctx.fill();

        ctx.beginPath();
        for (let i = 0; i < arr.length; i++) {
          const x = offset + i * step;
          const y = midY + dir * logScale(arr[i]) * maxAmp;
          if (i === 0) ctx.moveTo(x, y);
          else ctx.lineTo(x, y);
        }
        ctx.strokeStyle = col;
        ctx.lineWidth = 1.6;
        ctx.stroke();
      };

      drawWave(this.readHist, -1, palette.diskRead);
      drawWave(this.writeHist, +1, palette.diskWrite);

      ctx.font = '600 10.5px "Cascadia Code", Consolas, monospace';
      ctx.fillStyle = palette.diskRead;
      ctx.fillText(`▲ 读 ${(disk?.totalReadMbSec ?? 0).toFixed(1)} MB/s`, 10, 14);
      ctx.fillStyle = palette.diskWrite;
      ctx.fillText(`▼ 写 ${(disk?.totalWriteMbSec ?? 0).toFixed(1)} MB/s`, 10, h - 6);

      ctx.textAlign = 'right';
      ctx.fillStyle = palette.textMuted;
      ctx.fillText(`IOPS ${Math.round(disk?.totalIops ?? 0)} · 延迟 ${(disk?.maxLatencyMs ?? 0).toFixed(1)} ms`, w - 10, 14);
      ctx.textAlign = 'left';
    }
  }

  /* ========================================================================
     4. NetworkSpectrumViz — Event-Driven Physical vs Loopback Spectrum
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

    render(net, palette) {
      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);

      const midY = h * 0.52;
      const maxAmp = h * 0.36;
      ctx.strokeStyle = rgba(palette.border, 0.7);
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(8, midY);
      ctx.lineTo(w - 8, midY);
      ctx.stroke();

      const logScale = (mbps) => Math.min(1, Math.log10(1 + Math.max(0, mbps) * 4) / 3.2);

      const drawBars = (arr, dir, col) => {
        if (arr.length === 0) return;
        const step = (w - 16) / 60;
        const start = 8 + (60 - arr.length) * step;
        ctx.fillStyle = rgba(col, 0.85);
        for (let i = 0; i < arr.length; i++) {
          const bh = Math.max(1, logScale(arr[i]) * maxAmp);
          const x = start + i * step;
          ctx.fillRect(x, dir < 0 ? midY - bh : midY + 1, Math.max(1.5, step - 1.2), bh);
        }
      };

      drawBars(this.downHist, -1, palette.netDown);
      drawBars(this.upHist, +1, palette.netUp);

      ctx.font = '600 10px "Cascadia Code", Consolas, monospace';
      ctx.fillStyle = palette.netDown;
      ctx.fillText(`↓ ${(net?.physicalDownMbps ?? 0).toFixed(1)} Mbps`, 10, 14);
      ctx.fillStyle = palette.netUp;
      ctx.fillText(`↑ ${(net?.physicalUpMbps ?? 0).toFixed(1)} Mbps`, 10, h - 6);

      ctx.textAlign = 'right';
      ctx.fillStyle = palette.textMuted;
      const lp = ((net?.loopbackDownMbps ?? 0) + (net?.loopbackUpMbps ?? 0)).toFixed(1);
      ctx.fillText(`环回 ${lp}M · W:${net?.wanConnCount ?? 0} L:${net?.lanConnCount ?? 0}`, w - 10, 14);
      ctx.textAlign = 'left';
    }
  }

  /* ========================================================================
     5. TimelineScrubberViz — Event-Driven 60s Native History Scrubber
     ======================================================================== */
  class TimelineScrubberViz {
    constructor(canvas, onScrub) {
      this.canvas = canvas;
      this.onScrub = onScrub;
      this.timeline = [];
      this.replayOffsetSec = 0;
      this._bindEvents();
    }

    _bindEvents() {
      let dragging = false;
      const pick = (clientX) => {
        if (!this.timeline || this.timeline.length < 2) return;
        const rect = this.canvas.getBoundingClientRect();
        const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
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

    render(timeline, replayOffsetSec, palette) {
      this.timeline = timeline || [];
      this.replayOffsetSec = replayOffsetSec || 0;

      const { ctx, w, h } = setupCanvas(this.canvas);
      ctx.clearRect(0, 0, w, h);

      const n = this.timeline.length;
      if (n < 2) {
        ctx.font = '600 11px "Cascadia Code", Consolas, monospace';
        ctx.fillStyle = palette.textMuted;
        ctx.fillText('正在积累 60 秒原生环形历史缓冲...', 12, h / 2 + 4);
        return;
      }

      const padX = 8;
      const usableW = w - padX * 2;
      const step = usableW / Math.max(1, n - 1);

      // Physical memory baseline area
      ctx.beginPath();
      ctx.moveTo(padX, h - 4);
      for (let i = 0; i < n; i++) {
        const x = padX + i * step;
        const y = h - 4 - (Math.min(100, this.timeline[i].physicalUsedPct || 0) / 100) * (h - 12);
        ctx.lineTo(x, y);
      }
      ctx.lineTo(padX + (n - 1) * step, h - 4);
      ctx.closePath();
      ctx.fillStyle = rgba(palette.memPhys, 0.14);
      ctx.fill();

      // CPU time line
      ctx.beginPath();
      for (let i = 0; i < n; i++) {
        const x = padX + i * step;
        const y = h - 4 - (Math.min(100, this.timeline[i].cpuTimePct || 0) / 100) * (h - 12);
        if (i === 0) ctx.moveTo(x, y);
        else ctx.lineTo(x, y);
      }
      ctx.strokeStyle = palette.cpuP;
      ctx.lineWidth = 1.8;
      ctx.stroke();

      // Spike markers
      for (let i = 0; i < n; i++) {
        if (this.timeline[i].hasSpike) {
          const x = padX + i * step;
          ctx.fillStyle = palette.danger;
          ctx.beginPath();
          ctx.arc(x, 8, 3.2, 0, Math.PI * 2);
          ctx.fill();
        }
      }

      // Active scrubber cursor
      const activeIdx = Math.max(0, Math.min(n - 1, (n - 1) - this.replayOffsetSec));
      const cx = padX + activeIdx * step;
      ctx.strokeStyle = this.replayOffsetSec > 0 ? palette.warning : palette.accent;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.moveTo(cx, 2);
      ctx.lineTo(cx, h - 2);
      ctx.stroke();

      ctx.font = '700 10.5px "Cascadia Code", Consolas, monospace';
      ctx.fillStyle = this.replayOffsetSec > 0 ? palette.warning : palette.textMuted;
      const lbl = this.replayOffsetSec > 0
        ? `REPLAY -${this.replayOffsetSec}s (${this.timeline[activeIdx].timeLabel})`
        : `LIVE ${this.timeline[n - 1].timeLabel} · 点击任意处回放`;
      ctx.fillText(lbl, 10, 13);
    }
  }

  root.CoreSpecViz = {
    getPalette,
    CoreMatrix3D,
    MemoryDualChamberViz,
    DiskOscilloscopeViz,
    NetworkSpectrumViz,
    TimelineScrubberViz
  };
})(window);
