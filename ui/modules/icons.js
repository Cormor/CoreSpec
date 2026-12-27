/* CoreSpec v2.7.4 — Unified Semantic SVG Iconography & Zero-CLS Native App Icon Slots
 * Exports: window.CoreSpecIcons (classic IIFE, zero innerHTML for user/process data)
 * All functional SVG icons share viewBox="0 0 16 16", fill="none", stroke="currentColor",
 * stroke-width="1.5", stroke-linecap="round", stroke-linejoin="round" for full theme,
 * color-vision, and Windows forced-colors compatibility.
 */
(function (root) {
  'use strict';

  const SVG_NS = 'http://www.w3.org/2000/svg';
  const ICON_KEY_RE = /^[0-9a-f]{16}$/;

  // Unified 16x16 precision line icons (every glyph aligned to pixel grid)
  const GLYPHS = Object.freeze({
    // Hardware & telemetry instruments
    cpu: '<rect x="4" y="4" width="8" height="8" rx="1.4"/><path d="M6 1.5V4M10 1.5V4M6 12v2.5M10 12v2.5M1.5 6H4M1.5 10H4M12 6h2.5M12 10h2.5"/>',
    memory: '<rect x="2" y="3" width="12" height="8" rx="1.4"/><path d="M5.5 5.8v2.4M10.5 5.8v2.4M5 11v2.5M8 11v2.5M11 11v2.5"/>',
    disk: '<ellipse cx="8" cy="4.2" rx="5" ry="2"/><path d="M3 4.2v7.6c0 1.1 2.2 2 5 2s5-.9 5-2V4.2M3 8c0 1.1 2.2 2 5 2s5-.9 5-2"/>',
    network: '<path d="M5 13V3M2.5 5.5 5 3l2.5 2.5M11 3v10M8.5 10.5 11 13l2.5-2.5"/>',
    gpu: '<rect x="2" y="4" width="12" height="8" rx="1.5"/><circle cx="6.2" cy="8" r="2"/><path d="M10.8 6.5h1.4M10.8 9.5h1.4M4.5 12v1.8M7.5 12v1.8"/>',
    thermometer: '<path d="M9.5 9.2V3.5a1.5 1.5 0 0 0-3 0v5.7a2.6 2.6 0 1 0 3 0Z"/><path d="M8 6.5v4.2"/>',
    overview: '<rect x="2.2" y="2.2" width="4.8" height="4.8" rx="1"/><rect x="9" y="2.2" width="4.8" height="3.2" rx="1"/><rect x="9" y="7.4" width="4.8" height="6.4" rx="1"/><rect x="2.2" y="9" width="4.8" height="4.8" rx="1"/>',

    // Adapters & network domains (consolidated from app.js)
    adapterPhys: '<rect x="2" y="3.2" width="12" height="8" rx="1.4"/><path d="M5.2 13.2h5.6M8 11.2v2M5.2 6.2h5.6M5.2 8.4h3.2"/>',
    adapterWifi: '<path d="M2 6.2a8.5 8.5 0 0 1 12 0M4.5 8.8a5 5 0 0 1 7 0M6.8 11.4a1.8 1.8 0 0 1 2.4 0"/><circle cx="8" cy="13.2" r="0.8" fill="currentColor" stroke="none"/>',
    adapterVirt: '<path d="M4.2 11.5h7.6a2.3 2.3 0 0 0 .4-4.5A3.4 3.4 0 0 0 5.6 6a2.6 2.6 0 0 0-1.4 5.5Z"/>',
    adapterLoop: '<path d="M12.2 6.6A4.5 4.5 0 1 0 12.5 9.8"/><path d="M10.2 6.6h2.4V4.2"/>',
    domainWan: '<circle cx="8" cy="8" r="5.6"/><path d="M2.4 8h11.2M8 2.4c1.8 1.8 1.8 9.4 0 11.2M8 2.4c-1.8 1.8-1.8 9.4 0 11.2"/>',
    domainLan: '<rect x="6" y="2" width="4" height="3" rx="0.7"/><rect x="2" y="10.8" width="4" height="3" rx="0.7"/><rect x="10" y="10.8" width="4" height="3" rx="0.7"/><path d="M8 5v3M4 10.8V8h8v2.8"/>',
    domainListen: '<circle cx="8" cy="8" r="1.6"/><path d="M5.2 5.2a4 4 0 0 0 0 5.6M10.8 5.2a4 4 0 0 1 0 5.6M3.1 3.4a6.6 6.6 0 0 0 0 9.2M12.9 3.4a6.6 6.6 0 0 1 0 9.2"/>',

    // Playback, search & toolbar controls
    pause: '<path d="M5.5 3.2v9.6M10.5 3.2v9.6"/>',
    play: '<path d="M4.8 3.2 12.5 8l-7.7 4.8V3.2Z"/>',
    pauseCircle: '<circle cx="8" cy="8" r="5.8"/><path d="M6.4 5.6v4.8M9.6 5.6v4.8"/>',
    search: '<circle cx="7" cy="7" r="4.6"/><path d="m10.4 10.4 3.4 3.4"/>',
    columns: '<rect x="2.2" y="2.8" width="11.6" height="10.4" rx="1.3"/><path d="M6.2 2.8v10.4M10 2.8v10.4"/>',
    reset: '<path d="M3.4 6.5A5 5 0 1 1 4.2 11"/><path d="M3.2 3.2v3.5h3.5"/>',
    lock: '<rect x="3.5" y="7.2" width="9" height="6.2" rx="1.3"/><path d="M5.5 7.2V5.3a2.5 2.5 0 0 1 5 0v1.9"/>',
    history: '<path d="M3.2 7.5A5.2 5.2 0 1 1 4.4 11.4"/><path d="M3 4.2v3.5h3.5M8.2 5.4V8l2 1.4"/>',
    liveReturn: '<path d="M3 8h9.5M8.8 4.4 12.5 8l-3.7 3.6"/>',
    refresh: '<path d="M12.8 6.5A5 5 0 1 0 12 11"/><path d="M13 3.2v3.5H9.5"/>',
    filter: '<path d="M2.5 3.5h11l-4.2 4.8v4.2l-2.6-1.3V8.3L2.5 3.5Z"/>',
    locate: '<circle cx="8" cy="8" r="4.2"/><path d="M8 1.8V4M8 12v2.2M1.8 8H4M12 8h2.2"/><circle cx="8" cy="8" r="1.1"/>',
    folder: '<path d="M2.2 4.4a1.2 1.2 0 0 1 1.2-1.2h3l1.4 1.5h4.8a1.2 1.2 0 0 1 1.2 1.2v5.7a1.2 1.2 0 0 1-1.2 1.2H3.4a1.2 1.2 0 0 1-1.2-1.2V4.4Z"/>',
    trash: '<path d="M3 4.5h10M6 4.5V3h4v1.5M4.5 4.5l.6 8.3a1.1 1.1 0 0 0 1.1 1h3.6a1.1 1.1 0 0 0 1.1-1l.6-8.3"/>',
    copy: '<rect x="5.5" y="5.5" width="7.8" height="7.8" rx="1.2"/><path d="M10.5 5.5V3.8a1.1 1.1 0 0 0-1.1-1.1H3.8a1.1 1.1 0 0 0-1.1 1.1v5.6a1.1 1.1 0 0 0 1.1 1.1h1.7"/>',
    plus: '<path d="M8 3.2v9.6M3.2 8h9.6"/>',
    check: '<path d="M3.2 8.4 6.4 11.6 12.8 4.8"/>',
    undo: '<path d="M4.2 6.5H10a3.2 3.2 0 1 1 0 6.4H7"/><path d="M6.4 4.2 4 6.5l2.4 2.3"/>',
    close: '<path d="m4.2 4.2 7.6 7.6M11.8 4.2l-7.6 7.6"/>',
    download: '<path d="M8 2.6v7.6M5 7.4 8 10.4l3-3M3 12.8h10"/>',
    external: '<path d="M9.4 2.8h3.8v3.8M13.2 2.8 7.5 8.5M11.6 9v3a1.2 1.2 0 0 1-1.2 1.2H4a1.2 1.2 0 0 1-1.2-1.2V5.6A1.2 1.2 0 0 1 4 4.4h3"/>',

    // Shield, governance, startup, services & inspector tabs
    shield: '<path d="M8 1.8 2.8 3.8v3.9c0 3.4 2.2 6 5.2 6.9 3-.9 5.2-3.5 5.2-6.9V3.8L8 1.8Z"/>',
    shieldCheck: '<path d="M8 1.8 2.8 3.8v3.9c0 3.4 2.2 6 5.2 6.9 3-.9 5.2-3.5 5.2-6.9V3.8L8 1.8Z"/><path d="M5.7 8.1 7.3 9.7 10.5 6.3"/>',
    shieldPulse: '<path d="M8 1.8 2.8 3.8v3.9c0 3.4 2.2 6 5.2 6.9 3-.9 5.2-3.5 5.2-6.9V3.8L8 1.8Z"/><path d="M4.2 8.2h2l1-2.5 1.5 4.8 1-2.3h2.1"/>',
    startup: '<path d="M8 2.4v5.6"/><path d="M4.8 4.6a5.4 5.4 0 1 0 6.4 0"/>',
    service: '<circle cx="8" cy="8" r="2.2"/><path d="M8 2v1.8M8 12.2V14M2 8h1.8M12.2 8H14M3.8 3.8l1.3 1.3M10.9 10.9l1.3 1.3M12.2 3.8l-1.3 1.3M5.1 10.9l-1.3 1.3"/>',
    rules: '<path d="M3 4.2h10M3 8h7.2M3 11.8h5"/><path d="m11.2 10.5 1.4 1.4 2.2-2.6"/>',
    bolt: '<path d="M8.8 1.8 3.6 8.6h4l-.8 5.6 5.6-6.8h-4l.4-5.6Z"/>',
    gauge: '<path d="M2.6 11.2a5.8 5.8 0 1 1 10.8 0"/><path d="m8 9.2 2.8-3"/><circle cx="8" cy="9.6" r="1"/>',
    trim: '<path d="M3 5.2h10M3 10.8h10M6.2 2.8 8 5.2l1.8-2.4M6.2 13.2 8 10.8l1.8 2.4"/>',
    log: '<rect x="3" y="2.2" width="10" height="11.6" rx="1.4"/><path d="M5.6 5.6h4.8M5.6 8.2h4.8M5.6 10.8h3.2"/>',
    preset: '<path d="M8 2.2 9.7 5.8l3.8.5-2.8 2.6.7 3.8L8 10.9 4.6 12.7l.7-3.8-2.8-2.6 3.8-.5L8 2.2Z"/>',
    sliders: '<path d="M2.5 4.5h11M2.5 8h11M2.5 11.5h11"/><circle cx="5.5" cy="4.5" r="1.4"/><circle cx="10.5" cy="8" r="1.4"/><circle cx="7" cy="11.5" r="1.4"/>',
    info: '<circle cx="8" cy="8" r="5.8"/><path d="M8 7.4v3.4M8 5.2h.01"/>',
    alert: '<path d="M8 2.2 14 13H2L8 2.2Z"/><path d="M8 6.4v3.2M8 11.2h.01"/>',
    stop: '<circle cx="8" cy="8" r="5.6"/><path d="m5.8 5.8 4.4 4.4M10.2 5.8l-4.4 4.4"/>',
    ban: '<circle cx="8" cy="8" r="5.6"/><path d="M4.1 11.9 11.9 4.1"/>',
    treeKill: '<circle cx="4.2" cy="4.2" r="1.6"/><circle cx="11.8" cy="6.2" r="1.6"/><circle cx="11.8" cy="11.8" r="1.6"/><path d="M5.8 4.2h2.4v7.6h2M8.2 6.2h2"/>',
    edit: '<path d="M10.8 2.8 13.2 5.2 6.2 12.2l-3 .6.6-3 7-7Z"/>',
    leaf: '<path d="M12.8 3.2C8.4 3.2 4.6 5.6 3.6 10.2c-.3 1.2.4 2.2 1.6 2.2 4.6 0 7.6-3.6 7.6-9.2Z"/><path d="M4.2 12.2 9 7.4"/>',
    heart: '<path d="M8 13.2 3.2 8.6a3.1 3.1 0 0 1 4.4-4.4L8 4.6l.4-.4a3.1 3.1 0 0 1 4.4 4.4L8 13.2Z"/>',
    fileBroken: '<path d="M4 2.2h5.2l3 3v8.6H4V2.2Z"/><path d="m6.4 8.2 3.2 3.2M9.6 8.2l-3.2 3.2"/>',

    // Fallback category app icons
    catApp: '<rect x="2.4" y="3" width="11.2" height="10" rx="1.6"/><path d="M2.4 6h11.2M4.6 4.5h.01M6.6 4.5h.01"/>',
    catBrowser: '<circle cx="8" cy="8" r="5.6"/><path d="M2.4 8h11.2M8 2.4c1.6 1.8 1.6 9.4 0 11.2"/>',
    catDev: '<path d="M5.5 5 2.5 8l3 3M10.5 5l3 3-3 3M9 3.6 7 12.4"/>',
    catSystem: '<path d="M8 2 3 4.2v3.8c0 3 2.1 5.4 5 6.2 2.9-.8 5-3.2 5-6.2V4.2L8 2Z"/><circle cx="8" cy="7.8" r="1.5"/>',
    catService: '<circle cx="8" cy="8" r="2.2"/><path d="M8 2.2v1.6M8 12.2v1.6M2.2 8h1.6M12.2 8h1.6M3.9 3.9l1.2 1.2M10.9 10.9l1.2 1.2M12.1 3.9l-1.2 1.2M5.1 10.9l-1.2 1.2"/>',
    catGpu: '<rect x="2.2" y="4" width="11.6" height="8" rx="1.5"/><circle cx="6.2" cy="8" r="1.9"/><path d="M10.8 6.5h1.2M10.8 9.5h1.2"/>'
  });

  // Strict host-only native icon readiness registry (zero network calls in offline/Playwright tests)
  const readyKeys = new Set();
  const failedKeys = new Set();

  function canLoadNativeIcons() {
    try {
      const bridge = root.CoreSpecBridge || root.Bridge;
      return Boolean(bridge?.hasHost?.() && root.location && root.location.origin === 'https://corespec.localhost');
    } catch {
      return false;
    }
  }

  function svgMarkup(name, { size = 14, cls = '' } = {}) {
    const body = GLYPHS[name] || GLYPHS.catApp;
    const clsAttr = cls ? ` class="cs-icon ${cls}"` : ' class="cs-icon"';
    return `<svg${clsAttr} width="${size}" height="${size}" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;
  }

  function createSvg(name, { size = 14, cls = '' } = {}) {
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('class', cls ? `cs-icon ${cls}` : 'cs-icon');
    svg.setAttribute('width', String(size));
    svg.setAttribute('height', String(size));
    svg.setAttribute('viewBox', '0 0 16 16');
    svg.setAttribute('fill', 'none');
    svg.setAttribute('stroke', 'currentColor');
    svg.setAttribute('stroke-width', '1.5');
    svg.setAttribute('stroke-linecap', 'round');
    svg.setAttribute('stroke-linejoin', 'round');
    svg.setAttribute('aria-hidden', 'true');
    // Only trusted static constant glyph fragments are ever written here.
    svg.innerHTML = GLYPHS[name] || GLYPHS.catApp;
    return svg;
  }

  function inferCategoryFromName(name) {
    const raw = String(name || '').trim().toLowerCase();
    if (!raw) return '';
    const base = raw.split(/[\\/]/).pop().replace(/["']/g, '').split(/\s+/)[0];
    if (/(chrome|msedge|firefox|brave|opera|vivaldi|safari|browser|webview2)/.test(base)) return 'browser';
    if (/(^|[^a-z])(code|devenv|rider|idea|pycharm|webstorm|clion|node|python|dotnet|msbuild|rustc|cargo|gcc|clang|git|bash|pwsh|powershell|cmd|wt|terminal|buildworker|compiler)([^a-z]|$)/.test(base)) return 'dev';
    if (/(svchost|spoolsv|services\.exe|taskhost)/.test(base)) return 'service';
    if (/^(system|csrss|lsass|smss|wininit|winlogon|dwm|ntoskrnl|registry|audiodg|explorer)(\.exe)?$/.test(base)) return 'system';
    return '';
  }

  function fallbackGlyphFor({ category, riskLevel, kind, name } = {}) {
    if (kind === 'startup_missing') return 'fileBroken';
    if (kind === 'startup') return 'startup';
    if (kind === 'service') return 'catService';
    if (kind === 'command') return 'locate';
    const rawCat = String(category || '').toLowerCase();
    const cat = (rawCat && rawCat !== 'app' && rawCat !== 'other') ? rawCat : (inferCategoryFromName(name) || rawCat);
    if (cat === 'browser') return 'catBrowser';
    if (cat === 'dev') return 'catDev';
    if (cat === 'gpu') return 'catGpu';
    if (cat === 'service') return 'catService';
    if (cat === 'system' || riskLevel === 'L3') return 'catSystem';
    return 'catApp';
  }

  function createAppIconSlot({ size = 16, category = 'app', riskLevel = 'L0', kind = '', name = '', iconKey = null, cls = '' } = {}) {
    const slot = document.createElement('span');
    slot.className = cls ? `app-icon-slot ${cls}` : 'app-icon-slot';
    slot.style.setProperty('--app-icon-sz', `${size}px`);
    slot.setAttribute('aria-hidden', 'true');
    slot._iconSize = size;
    updateAppIconSlot(slot, { category, riskLevel, kind, name, iconKey });
    return slot;
  }

  function mountNativeImg(slot, key) {
    let img = slot._nativeImg;
    const expectedSrc = `https://corespec.localhost/api/app-icon?k=${key}`;
    if (!img) {
      img = document.createElement('img');
      img.className = 'app-icon-img';
      img.alt = '';
      img.decoding = 'async';
      img.setAttribute('aria-hidden', 'true');
      img.addEventListener('load', () => {
        const bound = img.dataset.boundKey;
        if (bound && slot.dataset.iconKey === bound && img.naturalWidth > 0) {
          slot.classList.add('has-native-icon');
        }
      });
      img.addEventListener('error', () => {
        const bound = img.dataset.boundKey;
        if (bound) failedKeys.add(bound);
        delete img.dataset.boundKey;
        slot.classList.remove('has-native-icon');
      });
      slot._nativeImg = img;
      slot.appendChild(img);
    }
    if (img.dataset.boundKey !== key) {
      slot.classList.remove('has-native-icon');
      img.dataset.boundKey = key;
      img.src = expectedSrc;
      if (img.complete && img.naturalWidth > 0) {
        slot.classList.add('has-native-icon');
      }
    }
  }

  function updateAppIconSlot(slot, { category = 'app', riskLevel = 'L0', kind = '', name = '', iconKey = null } = {}) {
    if (!slot) return;
    const glyph = fallbackGlyphFor({ category, riskLevel, kind, name });
    if (slot._glyphName !== glyph) {
      slot._glyphName = glyph;
      const size = Math.max(12, (slot._iconSize || 16) - 2);
      const nextSvg = createSvg(glyph, { size, cls: 'app-icon-fallback' });
      if (slot._fallbackSvg) {
        slot._fallbackSvg.replaceWith(nextSvg);
      } else {
        slot.prepend(nextSvg);
      }
      slot._fallbackSvg = nextSvg;
    }

    const validKey = typeof iconKey === 'string' && ICON_KEY_RE.test(iconKey) ? iconKey : '';
    if (validKey) {
      if (slot.dataset.iconKey !== validKey) slot.dataset.iconKey = validKey;
    } else if (slot.dataset.iconKey) {
      delete slot.dataset.iconKey;
    }

    if (validKey && canLoadNativeIcons() && readyKeys.has(validKey) && !failedKeys.has(validKey)) {
      mountNativeImg(slot, validKey);
    } else {
      slot.classList.remove('has-native-icon');
      if (slot._nativeImg && slot._nativeImg.dataset.boundKey) {
        delete slot._nativeImg.dataset.boundKey;
      }
    }
  }

  function markReadyKeys(keys) {
    if (!Array.isArray(keys) || keys.length === 0) return;
    const newlyReady = [];
    for (const raw of keys) {
      if (typeof raw === 'string' && ICON_KEY_RE.test(raw)) {
        const wasFailed = failedKeys.delete(raw);
        if (wasFailed || !readyKeys.has(raw)) {
          readyKeys.add(raw);
          newlyReady.push(raw);
        }
      }
    }
    if (newlyReady.length === 0 || !canLoadNativeIcons()) return;
    for (const key of newlyReady) {
      const slots = document.querySelectorAll(`.app-icon-slot[data-icon-key="${key}"]`);
      for (const slot of slots) {
        mountNativeImg(slot, key);
      }
    }
  }

  function ruleModeIcon(mode) {
    switch (String(mode || '').toLowerCase()) {
      case 'dir': return 'folder';
      case 'path_glob':
      case 'wildcard': return 'filter';
      case 'regex': return 'catDev';
      default: return 'rules';
    }
  }

  function logCategoryIcon(cat) {
    switch (String(cat || '').toLowerCase()) {
      case 'probalance': return 'shieldPulse';
      case 'smarttrim': return 'trim';
      case 'cpulimiter': return 'gauge';
      case 'watchdog': return 'alert';
      case 'performance': return 'bolt';
      case 'config': return 'sliders';
      default: return 'rules';
    }
  }

  function spikeKindIcon(kind) {
    switch (String(kind || '').toUpperCase()) {
      case 'CPU': return 'cpu';
      case 'MEMORY':
      case 'COMMIT': return 'memory';
      case 'DISK': return 'disk';
      case 'NET': return 'network';
      default: return 'alert';
    }
  }

  root.CoreSpecIcons = Object.freeze({
    GLYPHS,
    svgMarkup,
    createSvg,
    createAppIconSlot,
    updateAppIconSlot,
    markReadyKeys,
    canLoadNativeIcons,
    fallbackGlyphFor,
    ruleModeIcon,
    logCategoryIcon,
    spikeKindIcon
  });
})(window);
