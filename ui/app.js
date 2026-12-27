/* ==========================================================================
   核鉴 CoreSpec v1.1 — Main Console Application Controller
   Orthogonal 3-State Machine (Stream / OrderLock / Risk Guardrail)
   Unified 6+1 DataTable Engine · Keyed DOM Patch · 60s Multi-Metric Replay
   Full LixingComponents C19 / C12 / C20 Integration · Zero-Jargon Chinese Copy
   ========================================================================== */
(function () {
  'use strict';

  const Bridge = window.CoreSpecBridge;
  const Viz = window.CoreSpecViz;
  const Portal = window.CoreSpecPortal;
  const DataTableController = window.DataTableController;

  const FILETIME_EPOCH_DIFF_MS = 11644473600000;
  const REPLAY_UNSUPPORTED_COLS = new Set([
    'ruleBadge',
    'publisher', 'exePath', 'services'
  ]);

  const STARTUP_SCOPE_LABELS = {
    HKCU_RUN: '当前用户',
    HKLM_RUN: '所有用户',
    HKLM_RUN32: '32 位兼容',
    USER_STARTUP: '用户启动文件夹',
    COMMON_STARTUP: '公共启动文件夹'
  };

  const SERVICE_STATUS_LABELS = {
    Running: '运行中',
    Stopped: '已停止',
    StartPending: '正在启动',
    StopPending: '正在停止',
    ContinuePending: '正在恢复',
    PausePending: '正在暂停',
    Paused: '已暂停',
    Unknown: '未知'
  };

  const SPIKE_KIND_LABELS = {
    CPU: '处理器',
    MEMORY: '内存',
    COMMIT: '高提交',
    DISK: '磁盘',
    NET: '网络'
  };

  const NET_DOMAIN_LABELS = {
    WAN: '公网',
    LAN: '局域网',
    LOOPBACK: '本机环回',
    LISTEN: '监听中'
  };

  const NET_DOMAIN_SHORT_LABELS = {
    WAN: '公网',
    LAN: '局域网',
    LOOPBACK: '环回',
    LISTEN: '监听'
  };

  const PRIORITY_LABELS = {
    idle: '低',
    below_normal: '低于标准',
    normal: '标准',
    above_normal: '高于标准',
    high: '高'
  };
  const GPU_PRIORITY_LABELS = ['空闲', '低于正常', '正常', '高于正常', '高', '实时'];

  const Icons = window.CoreSpecIcons;
  const SHIELD_HOLLOW_SVG = Icons ? Icons.svgMarkup('shield', { size: 14 }) : '<svg width="14" height="14" viewBox="0 0 16 16" fill="none"><path d="M8 1.6L2.8 3.6V7.5C2.8 11 5 13.7 8 14.7C11 13.7 13.2 11 13.2 7.5V3.6L8 1.6Z" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/></svg>';
  const SHIELD_SOLID_CHECK_SVG = '<svg width="14" height="14" viewBox="0 0 16 16" fill="none"><path d="M8 1.4L2.6 3.5V7.5C2.6 11.1 4.9 13.9 8 14.9C11.1 13.9 13.4 11.1 13.4 7.5V3.5L8 1.4Z" fill="currentColor"/><path d="M5.4 8.2L7.2 10L10.8 6.1" stroke="var(--surface)" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const SHIELD_SMALL_SVG = Icons ? Icons.svgMarkup('shield', { size: 12 }) : '<svg width="12" height="12" viewBox="0 0 16 16" fill="none"><path d="M8 1.6L2.8 3.6V7.5C2.8 11 5 13.7 8 14.7C11 13.7 13.2 11 13.2 7.5V3.6L8 1.6Z" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/></svg>';

  const METER_SVG_DISK = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><path d="M4.5 12V4m0 0L2.5 6m2-2 2 2M11.5 4v8m0 0-2-2m2 2 2-2" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const METER_SVG_NET = Icons ? Icons.svgMarkup('network', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><path d="M5 12V3.5m0 0L2.8 5.7M5 3.5l2.2 2.2M11 4v8.5m0 0-2.2-2.2M11 12.5l2.2-2.2" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const METER_SVG_VOL = Icons ? Icons.svgMarkup('disk', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><ellipse cx="8" cy="4.2" rx="5" ry="2"/><path d="M3 4.2v7.6c0 1.1 2.2 2 5 2s5-.9 5-2V4.2"/></svg>';
  const METER_SVG_CPU = Icons ? Icons.svgMarkup('cpu', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><rect x="4" y="4" width="8" height="8" rx="1.2"/><path d="M6 2v2M10 2v2M6 12v2M10 12v2M2 6h2M2 10h2M12 6h2M12 10h2"/></svg>';
  const METER_SVG_MEM = Icons ? Icons.svgMarkup('memory', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><rect x="2" y="4.5" width="12" height="6" rx="1"/><path d="M5 7v1.5M8 7v1.5M11 7v1.5M4.5 10.5V12.5M8 10.5V12.5M11.5 10.5V12.5"/></svg>';
  const METER_SVG_COMMIT = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><rect x="2.5" y="3" width="11" height="4" rx="1"/><rect x="2.5" y="9" width="11" height="4" rx="1"/></svg>';
  const ADAPTER_SVG_PHYS = Icons ? Icons.svgMarkup('adapterPhys', { size: 14 }) : '<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><rect x="2" y="3" width="12" height="8" rx="1.5"/><path d="M5 13h6M8 11v2" stroke-linecap="round"/></svg>';
  const ADAPTER_SVG_WIFI = Icons ? Icons.svgMarkup('adapterWifi', { size: 14 }) : ADAPTER_SVG_PHYS;
  const ADAPTER_SVG_VIRT = Icons ? Icons.svgMarkup('adapterVirt', { size: 14 }) : '<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><rect x="2" y="2.5" width="7" height="7" rx="1.2"/><rect x="7" y="6.5" width="7" height="7" rx="1.2"/></svg>';
  const ADAPTER_SVG_LOOP = Icons ? Icons.svgMarkup('adapterLoop', { size: 14 }) : '<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><path d="M4.5 6.5A4 4 0 0 1 11.5 5M11.5 5h-2M11.5 5v2M11.5 9.5A4 4 0 0 1 4.5 11M4.5 11h2M4.5 11V9" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const DOMAIN_SVG_WAN = Icons ? Icons.svgMarkup('domainWan', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><circle cx="8" cy="8" r="5.5"/><path d="M2.5 8h11M8 2.5c1.8 1.8 1.8 9.2 0 11M8 2.5c-1.8 1.8-1.8 9.2 0 11"/></svg>';
  const DOMAIN_SVG_LAN = Icons ? Icons.svgMarkup('domainLan', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><rect x="2" y="3" width="5" height="4" rx="0.8"/><rect x="9" y="9" width="5" height="4" rx="0.8"/><path d="M7 5h3v4M9 11H6V7"/></svg>';
  const DOMAIN_SVG_LOOP = Icons ? Icons.svgMarkup('adapterLoop', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><path d="M4.5 6A3.8 3.8 0 0 1 11.5 5M11.5 10A3.8 3.8 0 0 1 4.5 11" stroke-linecap="round"/></svg>';
  const DOMAIN_SVG_LISTEN = Icons ? Icons.svgMarkup('domainListen', { size: 12, cls: 'meter-icon-micro' }) : '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><circle cx="8" cy="8" r="2"/><path d="M4.8 4.8a4.5 4.5 0 0 0 0 6.4M11.2 4.8a4.5 4.5 0 0 1 0 6.4" stroke-linecap="round"/></svg>';

  const HEAT_RULES = {
    cpu:         { t1: 10,   t2: 25,   t3: 50 },
    mem:         { t1: 1536, t2: 4096, t3: 12288 },
    commitRatio: { t1: 3.0,  t2: 6.0,  t3: 20.0 },
    disk:        { t1: 20,   t2: 100,  t3: 400 },
    netRate:     { t1: 1,    t2: 10,   t3: 50 },
    coreLoad:    { t1: 50,   t2: 70,   t3: 85 },
    coreDpc:     { t1: 3,    t2: 6,    t3: 10 },
    coreTemp:    { t1: 65,   t2: 78,   t3: 88 },
    diskBw:      { t1: 20,   t2: 100,  t3: 400 },
    diskLat:     { t1: 10,   t2: 25,   t3: 80 },
    diskQueue:   { t1: 1.5,  t2: 4.0,  t3: 8.0 },
    volUsedPct:  { t1: 80,   t2: 90,   t3: 95 },
    connRate:    { t1: 1,    t2: 10,   t3: 50 },
    threads:     { t1: 100,  t2: 250,  t3: 500 },
    handles:     { t1: 2000, t2: 5000, t3: 10000 }
  };

  const SAMPLE_PRESET_MS = [100, 250, 500, 1000, 2000, 5000];
  const AUTOSTART_MODE_LABELS = {
    off: '关闭',
    standard: '标准权限（静默驻留）',
    elevated: '管理员权限（免确认弹窗）'
  };

  // ---------- Reduced Motion & Application State ----------
  const contrast = window.matchMedia?.('(forced-colors: active)');
  const rmMediaQuery = window.matchMedia ? window.matchMedia('(prefers-reduced-motion: reduce)') : null;

  const state = {
    activeView: 'overview',
    governance: null, govSubTab: 'overview',
    hwSubTab: 'all',           // 'all' | 'cpu' | 'memory' | 'gpu' | 'disk'
    diskViewMode: 'physical',  // 'physical' | 'logical'
    startupSubTab: 'startup',  // 'startup' | 'services'
    hideMsSigned: false,
    netShowAllAdapters: false,
    streamState: 'LIVE',       // 'LIVE' | 'FROZEN' | 'REPLAY'
    backendPaused: false,
    orderState: 'AUTO',        // 'AUTO' | 'HOVER_LOCKED'
    replayOffsetSec: 0,
    replayTimestampMs: 0,
    timelineMetric: 'cpu',     // 'cpu' | 'net' | 'mem' | 'disk'
    lifecyclePaused: false,
    reducedMotion: Boolean(rmMediaQuery && rmMediaQuery.matches),
    isElevated: false,
    selfSessionId: null,
    elevationCapability: 'can_elevate_same_user',
    elevationInFlight: false,
    autoStartInFlight: false,
    autoStartPromptDismissed: false,
    autoStartPathDismissed: false,
    autoStartTempDismissed: false,
    drawerRecovery: null,
    startupRecovery: null,
    serviceRecovery: null,
    serviceGuidanceDismissed: false,
    pendingHighlightTarget: null,
    perProcessNetStatus: 'elevation_required',
    perProcessNetError: '',
    browserHardwareAccel: null,
    effectiveTheme: 'dark',
    suspendedLedgerCount: 0,
    suspendedLedger: [],
    hwCoreTempAutoHidden: false,
    userForcedHwCoreTempCol: false,
    settings: {
      palette: 'telemetry',
      theme: 'dark',
      a11y: 'standard',
      reducedMotion: false,
      trayStyle: 'bars',
      l2IdleDisposeSec: 20,
      hardwareGpuAccel: false,
      preferEfficiencyCores: true,
      minimizeToTrayOnClose: true,
      tablePrefsVersion: 2,
      tablePrefs: {},
      netTraceMode: 'tier1_only',
      trayFollowUp: true,
      netRateUnit: 'bytes',
      sampleIntervalMs: 1000,
      overviewHeaderMode: 'auto',
      overviewHeaderHeightPx: 248,
      themeFollowMode: 'manual',
      autoElevateOnManualLaunch: false
    },
    autoStart: {
      mode: 'off',
      enabled: false,
      pathMatches: true,
      registeredFileExists: true,
      registeredDirHint: '',
      hasConflict: false,
      currentExecutablePath: '',
      isInUserWritableDir: false,
      isVolatileTempLocation: false,
      elevatedSupported: true
    },
    topology: null,
    snapshot: null,
    lastFullFrameSeq: 0,
    lastFastFrameSeq: 0,
    lastDigitalTextMs: 0,
    lastFullTextMs: 0,
    lastCanvasTextMs: 0,
    sortBy: 'cpu',
    sortDesc: true,
    search: '',
    category: 'all',
    clusterFilter: null,
    coreFilterIndex: null,
    netDomain: 'ALL',
    netSearch: '',
    serviceSearch: '',
    aboutTechExpanded: false,
    restoredFilters: {
      proc: false,
      net: false,
      service: false
    },
    startupItems: [],
    services: [],
    // Drawer state
    selectedKey: null,
    selectedProc: null,
    selectedDetail: null,
    drawerFromHistory: false,
    detailLoading: false,
    drawerTab: 'overview',
    drawerFocusGpu: false,
    gpuPrevPriority: null,
    affinityDraftMask: 0n,
    drawerReturnFocusEl: null,
    // Hover order lock & termination state
    lockedOrderKeys: [],
    unlockTimer: 0,
    hoverEnterTimer: 0,
    terminatedKeys: new Map(),
    railCollapsedOverride: null
  };

  function isReducedMotionEffective() {
    return Boolean(state.settings.reducedMotion || (rmMediaQuery && rmMediaQuery.matches));
  }

  function isMotionEnabled() {
    return !isReducedMotionEffective() && !contrast?.matches && !document.hidden;
  }

  function getCompactOverviewHeightPx() {
    return window.innerWidth <= 680 ? 168 : 146;
  }

  function triggerOneShotClass(el, className, fallbackMs = 220) {
    if (!el || !isMotionEnabled()) return;
    el.classList.remove(className);
    void el.offsetWidth;
    el.classList.add(className);
    clearTimeout(el._oneShotTimers?.[className]);
    el._oneShotTimers = el._oneShotTimers || {};
    el._oneShotTimers[className] = setTimeout(() => {
      el.classList.remove(className);
    }, fallbackMs);
  }

  let suppressBannerMotion = false;

  function setBannerHiddenAnimated(el, shouldHide) {
    if (!el) return;
    const wasHidden = el.hidden;
    el.hidden = shouldHide;
    if (shouldHide) {
      el._heightFoldAnim?.cancel();
      el._heightFoldAnim = null;
      return;
    }
    if (!suppressBannerMotion && wasHidden && !shouldHide && isMotionEnabled() && el.closest?.('.view-section.active, .inspector-drawer.open')) {
      el._heightFoldAnim?.cancel();
      const targetH = el.scrollHeight;
      if (targetH <= 0) return;
      el.style.overflow = 'hidden';
      const anim = el.animate([
        { height: '0px', opacity: 0 },
        { height: targetH + 'px', opacity: 1 }
      ], { duration: 160, easing: 'cubic-bezier(0.22, 1, 0.36, 1)' });
      el._heightFoldAnim = anim;
      const done = () => {
        if (el._heightFoldAnim === anim) {
          el._heightFoldAnim = null;
          el.style.overflow = '';
        }
      };
      anim.onfinish = done;
      anim.oncancel = done;
    }
  }

  function animateHeightFold(el, mutate) {
    if (!el || typeof mutate !== 'function') return;
    if (!isMotionEnabled() || !el.closest?.('.view-section.active')) {
      el._heightFoldAnim?.cancel();
      el._heightFoldAnim = null;
      mutate();
      return;
    }
    el._heightFoldAnim?.cancel();
    const startH = el.getBoundingClientRect().height;
    mutate();
    const endH = el.getBoundingClientRect().height;
    if (Math.abs(endH - startH) < 1) return;
    el.style.overflow = 'hidden';
    const anim = el.animate([
      { height: startH + 'px' },
      { height: endH + 'px' }
    ], { duration: 180, easing: 'cubic-bezier(0.22, 1, 0.36, 1)' });
    el._heightFoldAnim = anim;
    const done = () => {
      if (el._heightFoldAnim === anim) {
        el._heightFoldAnim = null;
        el.style.overflow = '';
      }
    };
    anim.onfinish = done;
    anim.oncancel = done;
  }

  // ---------- Table Definitions (6 + 1 Tables) ----------
  const PROCESS_COLUMNS = [
    { id: 'name', label: '进程名称', group: '核心标识', align: 'left', defaultVisible: true, defaultWidth: 220, growTo: [272, 390], compactBelow: 248, minWidth: 150, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', group: '核心标识', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'cpu', label: 'CPU', group: '处理器', align: 'right', defaultVisible: true, defaultWidth: 112, growTo: [128, 154], minWidth: 94, maxWidth: 800, defaultSortDesc: true },
    { id: 'mem', label: '物理内存', group: '内存', align: 'right', defaultVisible: true, defaultWidth: 88, growTo: [98, 114], minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'commit', label: '虚拟提交', group: '内存', align: 'right', defaultVisible: true, defaultWidth: 94, growTo: [100, 114], minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'disk', label: '磁盘读写', group: '磁盘', align: 'right', defaultVisible: true, defaultWidth: 96, growTo: [128, 150], minWidth: 96, maxWidth: 800, defaultSortDesc: true },
    { id: 'netTotal', label: '网速', group: '网络', align: 'right', defaultVisible: true, defaultWidth: 104, growTo: [118, 142], minWidth: 96, maxWidth: 800, defaultSortDesc: true },
    { id: 'netConns', label: '连接与端口', group: '网络', align: 'right', defaultVisible: true, defaultWidth: 148, compactBelow: 128, minWidth: 96, maxWidth: 800, defaultSortDesc: true },
    // Optional 20 columns (total 28)
    { id: 'ruleBadge', label: '命中规则', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 120, minWidth: 86, maxWidth: 800, defaultSortDesc: false },
    { id: 'spark', label: '15s 趋势', group: '处理器', align: 'left', defaultVisible: false, defaultWidth: 72, minWidth: 64, maxWidth: 800, defaultSortDesc: true },
    { id: 'cpuUtil', label: '估算效用', group: '处理器', align: 'right', defaultVisible: false, defaultWidth: 86, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'workingSet', label: '总工作集', group: '内存', align: 'right', defaultVisible: false, defaultWidth: 92, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'commitRatio', label: '提交倍率', group: '内存', align: 'right', defaultVisible: false, defaultWidth: 84, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'ioRead', label: '读取速率', group: '磁盘', align: 'right', defaultVisible: false, defaultWidth: 92, growTo: [114, 132], minWidth: 76, maxWidth: 800, defaultSortDesc: true },
    { id: 'ioWrite', label: '写入速率', group: '磁盘', align: 'right', defaultVisible: false, defaultWidth: 92, growTo: [114, 132], minWidth: 76, maxWidth: 800, defaultSortDesc: true },
    { id: 'netDown', label: '下载网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, growTo: [114, 132], minWidth: 80, maxWidth: 800, defaultSortDesc: true },
    { id: 'netUp', label: '上传网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, growTo: [114, 132], minWidth: 80, maxWidth: 800, defaultSortDesc: true },
    { id: 'netLoopback', label: '环回网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, growTo: [114, 132], minWidth: 80, maxWidth: 800, defaultSortDesc: true },
    { id: 'threads', label: '线程数', group: '状态与诊断', align: 'right', defaultVisible: false, defaultWidth: 72, minWidth: 64, maxWidth: 800, defaultSortDesc: true },
    { id: 'handles', label: '句柄数', group: '状态与诊断', align: 'right', defaultVisible: false, defaultWidth: 78, minWidth: 62, maxWidth: 800, defaultSortDesc: true },
    { id: 'status', label: '运行状态', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 78, minWidth: 66, maxWidth: 800, defaultSortDesc: true },
    { id: 'risk', label: '防护等级', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 88, minWidth: 72, maxWidth: 800, defaultSortDesc: true },
    { id: 'priority', label: '优先级', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 82, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'startTime', label: '启动时间', group: '溯源', align: 'right', defaultVisible: false, defaultWidth: 112, minWidth: 92, maxWidth: 800, defaultSortDesc: true },
    { id: 'ppid', label: '父 PID', group: '溯源', align: 'right', defaultVisible: false, defaultWidth: 68, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'publisher', label: '发布者', group: '溯源', align: 'left', defaultVisible: false, defaultWidth: 148, minWidth: 90, maxWidth: 800, defaultSortDesc: false },
    { id: 'services', label: '承载服务', group: '溯源', align: 'left', defaultVisible: false, defaultWidth: 156, minWidth: 96, maxWidth: 800, defaultSortDesc: false },
    { id: 'exePath', label: '可执行路径', group: '溯源', align: 'left', defaultVisible: false, defaultWidth: 220, minWidth: 120, maxWidth: 800, defaultSortDesc: false }
  ];

  const PROCESS_PRESETS = [
    {
      id: 'standard',
      label: '标准总览',
      columns: ['name', 'pid', 'cpu', 'mem', 'commit', 'disk', 'netTotal', 'netConns'],
      resetWidths: true
    },
    {
      id: 'network',
      label: '网络排障',
      columns: ['name', 'pid', 'netTotal', 'netDown', 'netUp', 'netLoopback', 'netConns', 'cpu']
    },
    {
      id: 'memDisk',
      label: '内存与磁盘',
      columns: ['name', 'pid', 'mem', 'workingSet', 'commit', 'commitRatio', 'disk', 'ioRead', 'ioWrite']
    },
    {
      id: 'diag',
      label: '完整诊断',
      columns: [
        'name', 'pid', 'cpu', 'mem', 'commit', 'disk', 'netTotal', 'netConns',
        'status', 'risk', 'threads', 'handles', 'priority', 'startTime', 'publisher', 'services', 'exePath'
      ]
    }
  ];

  const NET_CONN_COLUMNS = [
    { id: 'processName', label: '进程', align: 'left', defaultVisible: true, defaultWidth: 168, growTo: [268, 336], minWidth: 92, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'protocol', label: '协议', align: 'left', defaultVisible: true, defaultWidth: 68, minWidth: 48, maxWidth: 800, defaultSortDesc: false },
    { id: 'state', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 102, minWidth: 66, maxWidth: 800, defaultSortDesc: false },
    { id: 'domain', label: '网络域', align: 'left', defaultVisible: true, defaultWidth: 94, compactBelow: 94, minWidth: 64, maxWidth: 800, defaultSortDesc: false },
    { id: 'downBytesSec', label: '下载速率', align: 'right', defaultVisible: true, defaultWidth: 98, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'upBytesSec', label: '上传速率', align: 'right', defaultVisible: true, defaultWidth: 98, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'localEndpoint', label: '本地地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 176, growTo: [196, 360], minWidth: 108, maxWidth: 800, defaultSortDesc: false },
    { id: 'remoteEndpoint', label: '远端地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 186, growTo: [208, 360], minWidth: 108, maxWidth: 800, defaultSortDesc: false }
  ];

  const HW_CORE_COLUMNS = [
    { id: 'label', label: '核心', align: 'left', defaultVisible: true, defaultWidth: 92, growTo: [104, 122], minWidth: 72, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'cluster', label: '类型', align: 'left', defaultVisible: true, defaultWidth: 78, growTo: [84, 94], minWidth: 64, maxWidth: 800, defaultSortDesc: false },
    { id: 'totalPct', label: '总负载', align: 'right', defaultVisible: true, defaultWidth: 82, growTo: [112, 148], minWidth: 64, maxWidth: 800, defaultSortDesc: true },
    { id: 'userPct', label: '用户', align: 'right', defaultVisible: true, defaultWidth: 68, growTo: [92, 116], minWidth: 56, maxWidth: 800, defaultSortDesc: true },
    { id: 'kernelPurePct', label: '内核', align: 'right', defaultVisible: true, defaultWidth: 68, growTo: [92, 116], minWidth: 56, maxWidth: 800, defaultSortDesc: true },
    { id: 'dpcPct', label: 'DPC', align: 'right', defaultVisible: true, defaultWidth: 64, growTo: [84, 108], minWidth: 52, maxWidth: 800, defaultSortDesc: true },
    { id: 'isrPct', label: 'ISR', align: 'right', defaultVisible: true, defaultWidth: 64, growTo: [84, 108], minWidth: 52, maxWidth: 800, defaultSortDesc: true },
    { id: 'freqMhz', label: '估算频率', align: 'right', defaultVisible: true, defaultWidth: 98, growTo: [116, 136], minWidth: 78, maxWidth: 800, defaultSortDesc: true },
    { id: 'tempC', label: '温度', align: 'right', defaultVisible: true, defaultWidth: 76, growTo: [84, 96], minWidth: 58, maxWidth: 800, defaultSortDesc: true }
  ];

  const HW_DISK_COLUMNS = [
    { id: 'drive', label: '盘符', align: 'left', defaultVisible: true, defaultWidth: 80, growTo: [130, 196], compactBelow: 100, minWidth: 68, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'readMbSec', label: '读取', align: 'right', defaultVisible: true, defaultWidth: 88, growTo: [130, 148], compactBelow: 97, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'writeMbSec', label: '写入', align: 'right', defaultVisible: true, defaultWidth: 88, growTo: [130, 148], compactBelow: 97, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'iops', label: 'IOPS', align: 'right', defaultVisible: true, defaultWidth: 54, growTo: [84, 98], compactBelow: 55, minWidth: 46, maxWidth: 800, defaultSortDesc: true },
    { id: 'latencyMs', label: '延迟', align: 'right', defaultVisible: true, defaultWidth: 74, growTo: [102, 114], compactBelow: 78, minWidth: 58, maxWidth: 800, defaultSortDesc: true },
    { id: 'queueDepth', label: '队列', align: 'right', defaultVisible: true, defaultWidth: 50, growTo: [74, 86], minWidth: 44, maxWidth: 800, defaultSortDesc: true },
    { id: 'activePct', label: '活动时间', align: 'right', defaultVisible: true, defaultWidth: 68, growTo: [86, 110], minWidth: 58, maxWidth: 800, defaultSortDesc: true },
    { id: 'tempC', label: '温度', align: 'right', defaultVisible: true, defaultWidth: 58, growTo: [68, 80], minWidth: 50, maxWidth: 800, defaultSortDesc: true },
    { id: 'capacity', label: '可用 / 总容量', align: 'right', defaultVisible: true, defaultWidth: 162, growTo: [184, 232], compactBelow: 140, minWidth: 112, maxWidth: 800, defaultSortDesc: true }
  ];

  const STARTUP_COLUMNS = [
    { id: 'name', label: '名称与路径', align: 'left', defaultVisible: true, defaultWidth: 320, growTo: [647, 700], minWidth: 160, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'publisher', label: '发布者与签名', align: 'left', defaultVisible: true, defaultWidth: 210, growTo: [236, 284], minWidth: 120, maxWidth: 800, defaultSortDesc: false },
    { id: 'scope', label: '作用域', align: 'left', defaultVisible: true, defaultWidth: 104, growTo: [110, 130], compactBelow: 110, minWidth: 72, maxWidth: 800, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 88, minWidth: 66, maxWidth: 800, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 116, minWidth: 104, maxWidth: 800, sortable: false, defaultSortDesc: true }
  ];

  const SERVICE_COLUMNS = [
    { id: 'name', label: '服务名称与说明', align: 'left', defaultVisible: true, defaultWidth: 300, growTo: [414, 536], minWidth: 160, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'startType', label: '启动类型', align: 'left', defaultVisible: true, defaultWidth: 128, growTo: [204, 224], minWidth: 86, maxWidth: 800, defaultSortDesc: false },
    { id: 'publisher', label: '签名与目标', align: 'left', defaultVisible: true, defaultWidth: 200, growTo: [244, 288], minWidth: 120, maxWidth: 800, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 72, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 86, minWidth: 66, maxWidth: 800, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 116, minWidth: 104, maxWidth: 800, sortable: false, defaultSortDesc: true }
  ];

  const SPIKE_COLUMNS = [
    { id: 'time', label: '时间', align: 'left', defaultVisible: true, defaultWidth: 92, minWidth: 72, maxWidth: 800, locked: true, defaultSortDesc: true },
    { id: 'type', label: '类型', align: 'left', defaultVisible: true, defaultWidth: 74, minWidth: 60, maxWidth: 800, defaultSortDesc: false },
    { id: 'summary', label: '触发摘要', align: 'left', defaultVisible: true, defaultWidth: 210, growTo: [210, 516], minWidth: 120, maxWidth: 800, defaultSortDesc: false },
    { id: 'process', label: '关联进程', align: 'right', defaultVisible: true, defaultWidth: 140, growTo: [204, 316], minWidth: 96, maxWidth: 800, defaultSortDesc: false }
  ];

  // ---------- Controllers & Renderers ----------
  let core3D = null;
  let refreshCoreCursor;
  let tooltipCore = null;
  let tooltipSample = null;
  let memViz = null;
  let diskViz = null;
  let netViz = null;
  let timelineViz = null;
  let refreshTimelineTooltip;
  let updateHistoryTools;
  let idleDisposeSelect = null;
  let gpuCtrl = null;
  const tabCtrls = {};
  function syncTab(control, value) {
    // C25 updates its own selection before notifying us. Writing that same
    // value back would interrupt the indicator and reset keyboard navigation.
    if (control && control.value !== value) control.setValue(value);
  }
  const drawerSegs = [];
  const destroyDrawerSegs = () => { while (drawerSegs.length) drawerSegs.pop()?.destroy?.(); };
  const switchInstances = {
    autoElevate: null,
    gpuAccel: null,
    netTrace: null,
    minToTray: null
  };

  const tables = {};
  const rowDomMap = new Map(); // process key -> { tr, cells, fillerTd, _dirty, _rowIndex, ... }
  const keyedTableRows = new Map(); // tableId -> Map(rowKey -> { tr, cells, fillerTd })
  const heatStateMap = new Map(); // tablePrefix -> Map(rowKey -> Map(colId -> { level, upTarget, upSince, downSince }))
  const hwMemGridMap = new Map(); // key -> { box, labelEl, valEl }
  const hwCpuTileMap = new Map(); // coreIndex -> { tile, lblEl, typeEl, valEl, fill }
  const netAdapterCardMap = new Map(); // key -> { box, iconWrap, nameEl, tagEl, descEl, downFill, downValEl, upFill, upValEl, footEl }
  const serviceActionInFlight = new Set();
  const startupActionInFlight = new Set();
  let serviceRefreshTimers = [];
  let inspectRequestSeq = 0;
  // A read can be superseded by any newer read. Writes, in contrast, finish
  // independently per group and each success warrants a fresh inspection.
  const priorityWrites = new Map();
  // Per-group readback: true = observed on the write handle, false = only
  // a previous reading. Neither can be saved until the full recheck returns.
  const priorityRechecks = new Map();
  const priorityGroups = {
    'process.setPriority': 'drawerCpuPrioGroup',
    'process.setIoPriority': 'drawerIoPrioGroup',
    'process.setMemoryPriority': 'drawerMemPrioGroup',
    'process.setGpuPriority': 'drawerGpuPrioGroup'
  };
  let inspectionIssue = '';
  let inspectionLock = '';
  let readOnlyOrigin = false;

  function instanceTime(value) {
    const text = normalizeCreateTime(value);
    return (typeof value === 'string' || Number.isSafeInteger(value)) && /^[1-9]\d*$/.test(text) ? text : '';
  }

  function sameProcess(a, b) {
    const ct = instanceTime(a?.createTime);
    return Boolean(ct && a.pid === b?.pid && ct === instanceTime(b.createTime));
  }

  // Only positive restrictions survive a drawer close. No paths, readings,
  // permissions or "safe" decisions are cached; never join on a numeric PID.
  const inspectedRestrictions = new Map();
  function recordRestrictions(d, allowClear = true) {
    const key = makeProcessKey(d.pid, d.createTime);
    if (d.readReason === 'exited') {
      if (allowClear) inspectedRestrictions.delete(key);
      return;
    }
    const flags = inspectedRestrictions.get(key) || {};
    const verified = allowClear && d.readReason === 'ok';
    for (const field of ['isWindowsProtected', 'isSelfOrOwned', 'isCritical', 'gpuPriorityReadOnly']) {
      if (d[field] === true) flags[field] = true;
      else if (d[field] === false && verified) delete flags[field];
    }
    if (d.riskLevel === 'L3') flags.riskLevel = 'L3';
    else if (verified && ['L0','L1','L2'].includes(d.riskLevel)) delete flags.riskLevel;
    inspectedRestrictions.delete(key);
    if (Object.keys(flags).length) {
      inspectedRestrictions.set(key, flags);
      if (inspectedRestrictions.size > 512) inspectedRestrictions.delete(inspectedRestrictions.keys().next().value);
    }
  }

  function protectionDetail(p, d) {
    const flags = inspectedRestrictions.size && inspectedRestrictions.get(makeProcessKey(p.pid, p.createTime));
    return flags ? (d ? { ...d, ...flags } : flags) : d;
  }

  function projectedProcess(p) {
    const selected = state.snapshot?.selectedProcess;
    if (selected?.pid === p.pid && sameProcess(selected, p)) return selected;
    return state.snapshot?.processes?.find(x => x.pid === p.pid && sameProcess(x, p));
  }

  // A filtered page is not a liveness check. The host can identify an
  // ended selection from a complete scan even when neither row is visible.
  // Before the selection reaches it, a newer owner visible here is also
  // positive evidence. Compare decimal FILETIMEs without losing low bits.
  function observeSelectionEnd(frame) {
    const p = state.selectedProc;
    if (!p || frame.isReplay || govReplay() || state.drawerFromHistory ||
        state.terminatedKeys.has(state.selectedKey) || p.pid <= 4) return;
    const ct = instanceTime(p.createTime);
    if (!ct) return;
    const end = frame.selectionEnd;
    if (end?.key === makeProcessKey(p.pid, ct) && acknowledgeExit(p, end.reason)) return;
    if (sameProcess(p, frame.selectedProcess)) return;
    const newer = row => {
      if (row?.pid !== p.pid || row.rowState === 'grace_exited') return false;
      const other = instanceTime(row.createTime);
      return other && (other.length > ct.length || (other.length === ct.length && other > ct));
    };
    if (newer(frame.selectedProcess) || frame.processes?.some(newer)) acknowledgeExit(p, 'PID_REUSED');
  }

  function gpuScope(p, d) {
    return window.CoreSpecRuleEditor.gpuProtectionScope(p, protectionDetail(p, d));
  }

  function reasonText(reason) {
    switch (String(reason || '').toLowerCase()) {
      case 'access_denied': return '权限不足';
      case 'unsupported': return '系统或接口不支持';
      case 'kernel_pseudo': return '内核对象不适用';
      case 'exited': case 'not_found': return '进程已退出';
      case 'detail_mismatch': return '返回的详情与所选实例不符';
      case 'pid_reused': return 'PID 已复用';
      case 'unverified': return '实例身份未核实';
      case 'timeout': return '读取超时';
      case 'protected': return '受系统保护';
      default: return '未获取读数';
    }
  }

  function missingRead(d, field) {
    if (!d && state.detailLoading) return '读取中…';
    const reason = d?.readFailures?.[field] ||
      (field === 'gpuPriority' && d?.gpuPriorityReason !== 'unknown' && d?.gpuPriorityReason) ||
      d?.readReason || inspectionIssue;
    return '— · ' + reasonText(reason);
  }

  function readSwitch(d, field, inverted = false) {
    return typeof d?.[field] !== 'boolean' ? missingRead(d, field) : d[field] !== inverted ? '已开启' : '已关闭';
  }
  let lastInspectPromise = Promise.resolve();
  let lastDrawerControlPromise = Promise.resolve();
  let lastIncludeCpuHist = false;
  let syncingHwCoreTempCol = false;
  let lastHwCoreTempColVisible = true;

  const SLIMMED_PROCESS_COLS = ['spark', 'exePath', 'publisher', 'description'];
  let lastVisibleProcessCols = new Set(PROCESS_COLUMNS.filter(c => c.defaultVisible !== false).map(c => c.id));

  // Cached static DOM refs & ResizeObserver layout metrics (zero forced reflow / zero getElementById in rAF)
  const uiRefs = {};
  const layoutCache = {
    procScrollClientH: 0,
    procRowH: 0,
    memCardNarrow: false,
    memBtnTight: false,
    diskCardNarrow: false,
    diskCardConciseMini: false,
    netCardNarrow: false
  };
  let procWinStart = 0;
  let procWinEnd = 30;
  let procScrollRaf = 0;
  let visibleKeyAtScroll = '';
  const shortProcessRows = window.matchMedia('(max-height: 700px)');

  // Hidden-tab snapshot coalescing
  let pendingHiddenFull = false;
  let pendingHiddenFast = false;

  // Unified single on-demand rAF scheduler + 5-canvas independent dirty mask
  const canvasDirty = { core: true, mem: true, disk: true, net: true, timeline: true };
  let rafId = 0;
  let lastRafTs = 0;
  let overviewPendingForceText = false;
  let overviewPendingForceMeasure = false;
  let lastTimelineSig = '';
  let timelineLastNeedsMore = false;
  let hasInitialTelemetryPainted = false;

  function markAllCanvasesDirty() {
    canvasDirty.core = true;
    canvasDirty.mem = true;
    canvasDirty.disk = true;
    canvasDirty.net = true;
    canvasDirty.timeline = true;
  }

  function isOverviewCollapsed() {
    return getEffectiveHeaderMode() === 'collapsed';
  }

  function isCompactCanvasMode() {
    return getEffectiveHeaderMode() === 'compact';
  }

  function getOverviewMinFrameMs() {
    if (core3D?.dragging || core3D?.isCameraMoving?.()) return 16.6;
    const intervalMs = Number(state.settings.sampleIntervalMs) || 1000;
    if (intervalMs < 500) return state.browserHardwareAccel ? 31 : 47;
    return state.browserHardwareAccel ? 40.0 : 62.0;
  }

  function initUiRefs() {
    const ids = [
      'cpuEquivTag', 'kpiCpuTime', 'kpiCpuSub', 'collapsedCpuVal', 'collapsedCpuFill',
      'kpiMemPhys', 'kpiMemSub', 'kpiMemAvailable', 'kpiMemRemaining', 'memChamberWrap',
      'collapsedMemVal', 'collapsedMemFill', 'btnFilterInversion',
      'kpiDiskMini', 'collapsedDiskVal', 'collapsedDiskFill',
      'kpiNetMini', 'collapsedNetVal', 'collapsedNetFill',
      'procTableBody', 'procTableScroll', 'procEmptyState', 'procEmptyMessage',
      'procEmptyHint', 'btnKeepCoreOnly',
      'btnClearProcFilters', 'procFooterSummary', 'procRowLocator', 'btnUnlockNetSpeed',
      'railHealthTitle', 'railHealthDesc', 'selfCpuVal', 'selfTotalMemVal',
      'badgeProcCount', 'badgeCoreCount', 'badgeNetConn', 'badgeSpikes',
      'cpuBrandLabel', 'netAdapterSummary', 'netFooterSummary'
    ];
    for (const id of ids) {
      uiRefs[id] = document.getElementById(id) || null;
    }
    if (uiRefs.railHealthTitle) {
      uiRefs.railHealthSym = uiRefs.railHealthTitle.querySelector('.health-symbol');
      uiRefs.railHealthText = uiRefs.railHealthTitle.querySelector('.health-text');
    }
    uiRefs.memCardEl = uiRefs.kpiMemSub?.closest('.card') || null;
    uiRefs.diskCardEl = uiRefs.kpiDiskMini?.closest('.card') || null;
    uiRefs.netCardEl = uiRefs.kpiNetMini?.closest('.card') || null;
  }

  function getProcRowHeightPx() {
    return shortProcessRows.matches ? 32 : 36;
  }

  function computeProcViewportRange(scrollEl, total) {
    if (total <= 0) return { firstIdx: 0, lastIdx: -1 };
    const rowH = getProcRowHeightPx();
    const clientH = layoutCache.procScrollClientH > 0
      ? layoutCache.procScrollClientH
      : Math.max(480, window.innerHeight || 720);
    const rawScrollTop = scrollEl ? scrollEl.scrollTop : 0;
    const maxScrollTop = Math.max(0, total * rowH - clientH + 40);
    const scrollTop = Math.min(rawScrollTop, maxScrollTop);
    const firstIdx = Math.max(0, Math.floor(scrollTop / rowH) - 5);
    const lastIdx = Math.min(total - 1, Math.ceil((scrollTop + clientH) / rowH) + 5);
    return { firstIdx, lastIdx };
  }

  function shouldUpdateDigitalText(nowMs, force, clock = 'lastDigitalTextMs') {
    const intervalMs = Number(state.settings.sampleIntervalMs) || 1000;
    if (!force && state.streamState === 'LIVE' && intervalMs < 250 &&
        state[clock] && nowMs - state[clock] < 250) return false;
    state[clock] = nowMs;
    return true;
  }

  function shouldUpdateCanvasText(nowMs = performance.now(), force = false) {
    const intervalMs = Number(state.settings.sampleIntervalMs) || 1000;
    if (force || state.streamState !== 'LIVE' || intervalMs >= 250 || state.lastCanvasTextMs === 0) {
      state.lastCanvasTextMs = nowMs;
      return true;
    }
    if (nowMs - state.lastCanvasTextMs >= 250) {
      state.lastCanvasTextMs = nowMs;
      return true;
    }
    return false;
  }

  function updateMeterTransitionMs() {
    const rootStyle = document.documentElement.style;
    if (!hasInitialTelemetryPainted || isReducedMotionEffective() || state.streamState === 'REPLAY') {
      rootStyle.setProperty('--meter-transition-ms', '0ms');
      return;
    }
    const ms = clamp(Number(state.settings.sampleIntervalMs) || 1000, 100, 5000);
    const dur = ms <= 150 ? '90ms' : (ms <= 350 ? '140ms' : '180ms');
    rootStyle.setProperty('--meter-transition-ms', dur);
  }

  function stopOverviewAnimRaf() {
    if (rafId) {
      cancelAnimationFrame(rafId);
      rafId = 0;
    }
    lastRafTs = 0;
  }

  function stop3DRaf() {
    stopOverviewAnimRaf();
  }

  // Processor time, utility and clock estimates are independent sources.
  // Older snapshots omit timeAvailable; a measured zero is still valid.
  const hasCpuTime = cpu => cpu?.timeAvailable !== false && Number.isFinite(cpu?.timePct);
  const cpuPercent = (value, digits = 1) => Number.isFinite(value) ? value.toFixed(digits) + '%' : '—';
  const cpuGhz = value => Number.isFinite(value) && value > 0 ? value.toFixed(2) + ' GHz' : '—';
  const cpuAvailabilityChanged = (before, after) =>
    hasCpuTime(before) !== hasCpuTime(after) ||
    Number.isFinite(before?.utilityPct) !== Number.isFinite(after?.utilityPct) ||
    (before?.currentFreqGhz > 0) !== (after?.currentFreqGhz > 0) ||
    (before?.baseClockGhz > 0) !== (after?.baseClockGhz > 0);

  function refreshCoreTooltip(index = tooltipCore) {
    if (index === null && tooltipCore === null) return;
    tooltipCore = index;
    const c = state.snapshot?.cpu?.cores?.find(x => x.index === index);
    if (c && c === tooltipSample) return;
    const tip = document.getElementById('core3dTooltip');
    tooltipSample = c;
    if (!c) { tip.style.display = 'none'; tooltipCore = null; return; }
    const cluster = c.cluster === 'P' ? '性能核' : c.cluster === 'E' ? '能效核' : '逻辑核';
    const lines = [
      c.label, ' (' + cluster + ')',
      `总 ${c.totalPct.toFixed(1)}% · 用户 ${c.userPct.toFixed(1)}% · 内核 ${c.kernelPurePct.toFixed(1)}% · DPC ${c.dpcPct.toFixed(1)}%`,
      `估算频率 ${cpuGhz(c.freqGhz)} · 温度 ${c.tempC != null ? c.tempC + '°C' : '—'}`
    ];
    lines.forEach((line, i) => {
      const field = tip.children[i];
      if (field.textContent !== line) field.textContent = line;
    });
    if (tip.style.display !== 'block') tip.style.display = 'block';
  }

  function renderAllOverviewCanvases(dtSec, opts = {}) {
    if (!state.snapshot || state.activeView !== 'overview') return false;
    const pal = Viz.getPalette();
    const effReduced = isReducedMotionEffective();
    const isSync = Boolean(opts.sync);
    const forceMeasure = Boolean(opts.forceMeasure);
    const updateText = opts.updateText !== false;
    const collapsed = isOverviewCollapsed();
    const compactPanels = getEffectiveHeaderMode() === 'compact';
    const compact3D = isCompactCanvasMode();
    const sampleIntervalMs = clamp(Number(state.settings.sampleIntervalMs) || 1000, 100, 5000);
    const hardwareGpuAccel = state.browserHardwareAccel;

    let anyStillNeeds = false;

    if (!collapsed) {
      if (canvasDirty.core && core3D && state.snapshot.cpu?.cores) {
        if (updateText) {
          refreshCoreCursor?.();
          refreshCoreTooltip();
        }
        core3D.compactMode = Boolean(compact3D);
        const needs3D = Boolean(core3D.render(state.snapshot.cpu.cores, pal, dtSec, effReduced, {
          dt: dtSec,
          sync: isSync,
          forceMeasure,
          reducedMotion: effReduced,
          updateText,
          sampleIntervalMs,
          hardwareGpuAccel,
          compact: compact3D
        }));
        syncReset3DButton();
        canvasDirty.core = needs3D && !isSync && !effReduced;
        if (canvasDirty.core) anyStillNeeds = true;
      }

      if (canvasDirty.mem && memViz && state.snapshot.memory) {
        const needsMem = Boolean(memViz.render(state.snapshot.memory, pal, {
          dt: dtSec,
          sync: isSync,
          forceMeasure,
          reducedMotion: effReduced,
          updateText,
          compact: compactPanels,
          hardwareGpuAccel
        }));
        canvasDirty.mem = needsMem && !isSync && !effReduced;
        if (canvasDirty.mem) anyStillNeeds = true;
      }

      const scopeOptions = (canvasDirty.disk || canvasDirty.net) && {
        timeline: state.snapshot.timeline,
        timestampMs: state.snapshot.timestampMs,
        frozen: state.streamState === 'FROZEN',
        replayTimeline: state.snapshot.isReplay ? state.snapshot.timeline || [] : null,
        replayTimestampMs: state.snapshot.isReplay ? state.snapshot.timestampMs : 0,
        replayOffsetSec: state.replayOffsetSec,
        dt: dtSec, sync: isSync, forceMeasure, reducedMotion: effReduced, updateText, compact: compactPanels
      };
      if (canvasDirty.disk && diskViz && state.snapshot.disk) {
        const needsDisk = Boolean(diskViz.render(state.snapshot.disk, pal, {
          ...scopeOptions,
          narrowCard: layoutCache.diskCardNarrow
        }));
        canvasDirty.disk = needsDisk && !isSync && !effReduced;
        if (canvasDirty.disk) anyStillNeeds = true;
      }

      if (canvasDirty.net && netViz && state.snapshot.network) {
        const needsNet = Boolean(netViz.render(state.snapshot.network, pal, {
          ...scopeOptions,
          narrowCard: layoutCache.netCardNarrow,
          netRateUnit: state.settings.netRateUnit
        }));
        canvasDirty.net = needsNet && !isSync && !effReduced;
        if (canvasDirty.net) anyStillNeeds = true;
      }
      if (scopeOptions) updateHistoryTools?.refreshScopes();
    }

    if (canvasDirty.timeline && timelineViz) {
      updateHistoryTools?.();
      refreshTimelineTooltip?.();
      timelineViz.setMetric(state.timelineMetric);
      const sig = typeof timelineViz.getStateSignature === 'function'
        ? timelineViz.getStateSignature(state.snapshot.timeline, state.replayOffsetSec, state.timelineMetric, pal, state.streamState === 'REPLAY')
        : '';
      if (isSync || forceMeasure || sig !== lastTimelineSig || timelineLastNeedsMore) {
        const needsTl = Boolean(timelineViz.render(state.snapshot.timeline, state.replayOffsetSec, pal, {
          replay: state.streamState === 'REPLAY',
          dt: dtSec,
          sync: isSync,
          forceMeasure,
          reducedMotion: effReduced,
          metric: state.timelineMetric
        }));
        lastTimelineSig = sig;
        timelineLastNeedsMore = needsTl;
        canvasDirty.timeline = needsTl && !isSync && !effReduced;
        if (canvasDirty.timeline) anyStillNeeds = true;
      } else {
        canvasDirty.timeline = false;
      }
    }

    return anyStillNeeds && !isSync && !effReduced;
  }

  function hasAnyDirtyOverviewCanvas() {
    if (canvasDirty.timeline) return true;
    if (isOverviewCollapsed()) return false;
    return canvasDirty.core || canvasDirty.mem || canvasDirty.disk || canvasDirty.net;
  }

  function wake3D(opts = {}) {
    if (document.hidden || state.lifecyclePaused || state.activeView !== 'overview' || !state.snapshot) {
      stopOverviewAnimRaf();
      return;
    }

    if (opts.forceText) {
      overviewPendingForceText = true;
    }
    if (opts.forceMeasure) {
      overviewPendingForceMeasure = true;
    }

    if (!hasAnyDirtyOverviewCanvas()) {
      return;
    }

    if (isReducedMotionEffective() || opts.sync === true) {
      stopOverviewAnimRaf();
      const allowText = overviewPendingForceText || shouldUpdateCanvasText(performance.now(), true);
      const forceMeasure = overviewPendingForceMeasure;
      overviewPendingForceText = false;
      overviewPendingForceMeasure = false;
      renderAllOverviewCanvases(0.016, { sync: Boolean(opts.sync), forceMeasure, updateText: allowText });
      return;
    }

    if (!rafId) {
      lastRafTs = 0;
      rafId = requestAnimationFrame(onOverviewAnimRaf);
    }
  }

  function onOverviewAnimRaf(ts) {
    rafId = 0;
    if (document.hidden || state.lifecyclePaused || state.activeView !== 'overview' || !state.snapshot) {
      lastRafTs = 0;
      return;
    }

    const minFrameMs = getOverviewMinFrameMs();
    if (lastRafTs > 0 && (ts - lastRafTs) < minFrameMs) {
      rafId = requestAnimationFrame(onOverviewAnimRaf);
      return;
    }

    const dtSec = lastRafTs > 0
      ? clamp((ts - lastRafTs) / 1000, 0.004, 0.1)
      : 0.016;
    lastRafTs = ts;

    const allowText = overviewPendingForceText || shouldUpdateCanvasText(ts, false);
    const forceMeasure = overviewPendingForceMeasure;
    overviewPendingForceText = false;
    overviewPendingForceMeasure = false;

    const stillNeeds = renderAllOverviewCanvases(dtSec, { sync: false, forceMeasure, updateText: allowText });
    if (stillNeeds) {
      rafId = requestAnimationFrame(onOverviewAnimRaf);
    } else {
      lastRafTs = 0;
    }
  }

  // ---------- Utility & Formatting Helpers ----------
  function clamp(v, min, max) {
    return Math.max(min, Math.min(max, v));
  }

  function esc(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function setText(id, text) {
    const el = uiRefs[id] || document.getElementById(id);
    if (el && el.textContent !== text) el.textContent = text;
  }

  function fmtMb(mb) {
    const v = Number(mb) || 0;
    if (v >= 1023.95) return `${(v / 1024).toFixed(2)} GiB`;
    if (v > 0 && v < 0.05) return '<0.1 MiB';
    return `${v.toFixed(v >= 100 ? 0 : 1)} MiB`;
  }

  function fmtCommitRatio(ratio, digits = 2) {
    if (!Number.isFinite(ratio)) return '—';
    const threshold = 0.5 * Math.pow(10, -digits);
    if (ratio > 0 && ratio < threshold) return `<${(1 / Math.pow(10, digits)).toFixed(digits)}×`;
    return ratio.toFixed(ratio >= 1000 ? 0 : digits) + '×';
  }

  function sumRates(a, b) {
    return Number.isFinite(a) && Number.isFinite(b) ? a + b : null;
  }

  function driveIops(d) {
    return d.iops === undefined ? sumRates(d.readIops, d.writeIops) : d.iops;
  }

  const fmtDiskRate = Viz.diskRateLabel;

  function fmtDiskPair(read, write) {
    const a = fmtDiskRate(read), b = fmtDiskRate(write);
    const cut = a.indexOf(' ');
    return '读 ' + (cut > 0 && b.endsWith(a.slice(cut)) ? a.slice(0, cut) : a) + ' / 写 ' + b;
  }

  function setRateMeter(fill, value, scale, prop = '_qFill') {
    const missing = !Number.isFinite(value);
    setElHidden(fill, missing);
    quantizeMeter(fill, missing ? 0 : scale(value), prop);
  }

  const netRateScale = mbps => logScaleNetBytes(mbps * 125000);
  const availabilityChanged = (a, b) => Number.isFinite(a) !== Number.isFinite(b);

  const memoryRateScale = pct => pct / 100;
  function memoryAvailabilityChanged(a, b) {
    return (a?.physicalTotalGb > 0) !== (b?.physicalTotalGb > 0) ||
      availabilityChanged(a?.commitPct, b?.commitPct) ||
      availabilityChanged(a?.commitChargeGb, b?.commitChargeGb) ||
      (a?.commitLimitGb > 0) !== (b?.commitLimitGb > 0) ||
      availabilityChanged(a?.physicalAvailableGb, b?.physicalAvailableGb) ||
      availabilityChanged(a?.kernelPagedGb, b?.kernelPagedGb) ||
      availabilityChanged(a?.kernelNonPagedGb, b?.kernelNonPagedGb) ||
      availabilityChanged(a?.modifiedGb, b?.modifiedGb) ||
      availabilityChanged(a?.compressedGb, b?.compressedGb) ||
      availabilityChanged(a?.inversionCount, b?.inversionCount) ||
      availabilityChanged(a?.commitPeakGb, b?.commitPeakGb) ||
      availabilityChanged(a?.pagefileLimitGb, b?.pagefileLimitGb) ||
      a?.hasDetailedStandbySplit !== b?.hasDetailedStandbySplit;
  }

  function overviewRatesChanged(before, after) {
    const d = before?.disk, disk = after.disk;
    return availabilityChanged(d?.totalReadMbSec, disk?.totalReadMbSec) ||
      availabilityChanged(d?.totalWriteMbSec, disk?.totalWriteMbSec) ||
      availabilityChanged(d?.maxLatencyMs, disk?.maxLatencyMs) ||
      networkRatesChanged(before?.network, after.network) ||
      memoryAvailabilityChanged(before?.memory, after.memory);
  }

  function networkRatesChanged(n, net) {
    return availabilityChanged(n?.physicalDownMbps, net?.physicalDownMbps) ||
      availabilityChanged(n?.physicalUpMbps, net?.physicalUpMbps) ||
      availabilityChanged(n?.loopbackDownMbps, net?.loopbackDownMbps) ||
      availabilityChanged(n?.loopbackUpMbps, net?.loopbackUpMbps);
  }

  // Fast ticks normally leave the slower detail tables alone. Repaint only
  // when a visible counter enters or leaves a gap, not on every rate change.
  function diskAvailabilityChanged(before, after) {
    if (!before || !after) return before !== after;
    if (availabilityChanged(before.totalReadMbSec, after.totalReadMbSec) ||
        availabilityChanged(before.totalWriteMbSec, after.totalWriteMbSec) ||
        availabilityChanged(before.totalIops, after.totalIops)) return true;
    const a = before.drives || [], b = after.drives || [];
    if (a.length !== b.length) return true;
    for (let i = 0; i < a.length; i++) {
      const old = a[i], row = b[i];
      if (old.name !== row.name || availabilityChanged(old.readMbSec, row.readMbSec) ||
          availabilityChanged(old.writeMbSec, row.writeMbSec) ||
          availabilityChanged(driveIops(old), driveIops(row)) ||
          availabilityChanged(old.avgLatencyMs, row.avgLatencyMs) ||
          availabilityChanged(old.queueDepth, row.queueDepth) ||
          availabilityChanged(old.activePct, row.activePct)) return true;
    }
    return false;
  }

  function adapterAvailabilityChanged(before, after) {
    const a = before?.adapters || [], b = after?.adapters || [];
    return a.length !== b.length || b.some((row, i) =>
      a[i].name !== row.name || availabilityChanged(a[i].downMbps, row.downMbps) ||
      availabilityChanged(a[i].upMbps, row.upMbps));
  }

  function fmtNetRateBytes(bytesSec, unit = state.settings.netRateUnit) {
    return Viz.formatNetBytes(bytesSec, unit);
  }

  function fmtNetRateMbps(mbps, unit = state.settings.netRateUnit) {
    return Viz.formatNetMbps(mbps, unit);
  }

  function normalizeCreateTime(ct) {
    if (ct === null || ct === undefined) return '';
    const s = String(ct).trim();
    if (!s || s === '0') return '';
    return s;
  }

  function parseBigIntSafe(v) {
    if (typeof v === 'bigint') return v;
    if (typeof v === 'number') {
      return Number.isFinite(v) && v >= 0 ? BigInt(Math.trunc(v)) : 0n;
    }
    const s = String(v ?? '').trim();
    if (!s) return 0n;
    try {
      return BigInt(s);
    } catch (_) {
      return 0n;
    }
  }

  function makeProcessKey(pid, createTime) {
    return `${pid}:${normalizeCreateTime(createTime) || '0'}`;
  }

  function fmtSampleIntervalLabel(ms) {
    const sec = clamp(Number(ms) || 1000, 100, 5000) / 1000;
    return sec + 's';
  }

  function formatSampleSec(ms) {
    const sec = clamp(Number(ms) || 1000, 100, 5000) / 1000;
    return Number.isInteger(sec) ? sec.toFixed(1) : String(sec);
  }

  let sampleTextDirty = false;
  let sampleSliderDraft = null;

  function intervalMsToSliderPos(ms) {
    const v = clamp(Number(ms) || 1000, 100, 5000);
    return Math.round(1000 * (Math.log(v / 100) / Math.log(50)));
  }

  function sliderPosToIntervalMs(pos) {
    const p = clamp(Number(pos) || 0, 0, 1000) / 1000;
    const raw = 100 * Math.pow(50, p);
    return clamp(Math.round(raw / 50) * 50, 100, 5000);
  }

  function evalHeatRaw(rule, val) {
    if (!Number.isFinite(val) || val < rule.t1) return 0;
    if (val >= rule.t3) return 3;
    if (val >= rule.t2) return 2;
    return 1;
  }

  function getHeatState(prefix, rowKey, colId) {
    let tableBucket = heatStateMap.get(prefix);
    if (!tableBucket) {
      tableBucket = new Map();
      heatStateMap.set(prefix, tableBucket);
    }
    const rk = String(rowKey);
    let rowBucket = tableBucket.get(rk);
    if (!rowBucket) {
      rowBucket = new Map();
      tableBucket.set(rk, rowBucket);
    }
    let st = rowBucket.get(colId);
    if (!st) {
      st = { level: 0, upTarget: 0, upSince: 0, downSince: 0 };
      rowBucket.set(colId, st);
    }
    return st;
  }

  function deleteHeatRow(prefix, rowKey) {
    heatStateMap.get(prefix)?.delete(String(rowKey));
  }

  function clearHeatBucket(prefix) {
    if (prefix) heatStateMap.delete(prefix);
  }

  function applyHeatHysteresis(prefix, rowKey, colId, raw, belowCurrentThreshold, isReplay, nowMs) {
    if (isReplay) return raw;

    const st = getHeatState(prefix, rowKey, colId);

    if (raw > st.level) {
      st.downSince = 0;
      if (st.upTarget !== raw) {
        st.upTarget = raw;
        st.upSince = nowMs;
      }
      const holdMs = raw === 3 ? 300 : 600;
      if (nowMs - st.upSince >= holdMs) {
        st.level = raw;
        st.upTarget = 0;
        st.upSince = 0;
      }
    } else {
      st.upTarget = 0;
      st.upSince = 0;
      if (st.level > 0) {
        if (belowCurrentThreshold(st.level)) {
          if (st.downSince === 0) st.downSince = nowMs;
          if (nowMs - st.downSince >= 1500) {
            st.level = raw;
            st.downSince = 0;
          }
        } else {
          st.downSince = 0;
        }
      }
    }
    return st.level;
  }

  function evalCellHeat(prefix, rowKey, colId, ruleKeyOrObj, val, isReplay, nowMs) {
    const rule = typeof ruleKeyOrObj === 'object' && ruleKeyOrObj ? ruleKeyOrObj : HEAT_RULES[ruleKeyOrObj];
    if (!rule || !Number.isFinite(val)) return 0;
    const raw = evalHeatRaw(rule, val);
    return applyHeatHysteresis(prefix, rowKey, colId, raw, (lvl) => {
      const thresh = lvl === 3 ? rule.t3 : (lvl === 2 ? rule.t2 : rule.t1);
      return val < thresh * 0.95;
    }, isReplay, nowMs);
  }

  function evalCommitInversionHeat(prefix, rowKey, colId, ratio, commitMb, isReplay, nowMs) {
    const r = Number(ratio) || 0;
    const c = Number(commitMb) || 0;
    let raw = 0;
    if ((r >= 20 && c >= 1024) || c >= 12288) raw = 3;
    else if ((r >= 6 && c >= 500) || c >= 4096) raw = 2;
    else if (r >= 3 && c >= 500) raw = 1;

    return applyHeatHysteresis(prefix, rowKey, colId, raw, (lvl) => {
      if (lvl === 3) return !((r >= 19 && c >= 972.8) || c >= 11673.6);
      if (lvl === 2) return !((r >= 5.7 && c >= 475) || c >= 3891.2);
      return !(r >= 2.85 && c >= 475);
    }, isReplay, nowMs);
  }

  function applyHeatAttrAndGlyph(td, glyphEl, heatLevel) {
    const lvl = heatLevel | 0;
    if (td) {
      if (td._cachedHeat !== lvl) {
        td._cachedHeat = lvl;
        if (lvl > 0) td.setAttribute('data-heat', String(lvl));
        else td.removeAttribute('data-heat');
      }
    }
    if (glyphEl) {
      const ch = lvl >= 3 ? '●' : (lvl === 2 ? '▲' : '');
      if (glyphEl.textContent !== ch) glyphEl.textContent = ch;
      setElHidden(glyphEl, !ch);
    }
  }

  function quantizeProcessMeter(el, ratio, propName) {
    quantizeMeter(el, ratio, propName, true);
  }

  function quantizeMeter(el, ratio, propName, processCell = false) {
    if (!el) return;
    const q = Math.round(clamp(Number(ratio) || 0, 0, 1) * 200);
    if (el[propName] !== q) {
      if (processCell) {
        // On software compositing even tiny transform transitions wake the whole table.
        const animate = Math.abs(q - el[propName]) >= 8 && state.settings.sampleIntervalMs >= 250;
        if (animate !== el._animateMeter) {
          el._animateMeter = animate;
          el.style.setProperty('--process-meter-cap', animate ? '65ms' : '0ms');
        }
      }
      el[propName] = q;
      el.style.transform = `scaleX(${(q / 200).toFixed(3)})`;
    }
  }

  function createMeterCellDom(opts = {}) {
    const cell = document.createElement('div');
    cell.className = 'lx-meter-cell';

    const readout = document.createElement('div');
    readout.className = 'lx-meter-readout';

    let iconEl = null;
    if (opts.iconHtml) {
      const iconWrap = document.createElement('span');
      iconWrap.style.display = 'inline-flex';
      iconWrap.style.alignItems = 'center';
      iconWrap.style.flex = 'none';
      iconWrap.innerHTML = opts.iconHtml;
      iconEl = iconWrap;
      readout.appendChild(iconWrap);
    }

    let dirEl = null;
    if (opts.dirArrow) {
      dirEl = document.createElement('span');
      dirEl.className = 'meter-dir-arrow mono';
      dirEl.hidden = true;
      readout.appendChild(dirEl);
    }

    const textEl = document.createElement('span');
    textEl.className = 'mono';
    textEl.style.overflow = 'hidden';
    textEl.style.textOverflow = 'ellipsis';

    const glyphEl = document.createElement('span');
    glyphEl.className = 'heat-glyph';
    glyphEl.hidden = true;

    readout.append(textEl, glyphEl);

    const track = document.createElement('div');
    track.className = 'lx-meter-track';

    const fill = document.createElement('div');
    fill.className = 'lx-meter-fill';
    if (opts.fillColor) fill.style.setProperty('--lx-meter-fill-color', opts.fillColor);

    let fillSec = null;
    if (opts.dual) {
      fillSec = document.createElement('div');
      fillSec.className = 'lx-meter-fill-sec';
      if (opts.secColor) fillSec.style.setProperty('--lx-meter-fill-sec-color', opts.secColor);
      track.appendChild(fillSec);
    }

    let fillTert = null;
    if (opts.triple) {
      fillTert = document.createElement('div');
      fillTert.className = 'lx-meter-fill-tert';
      if (opts.tertColor) fillTert.style.setProperty('--lx-meter-fill-tert-color', opts.tertColor);
      track.appendChild(fillTert);
    }

    track.appendChild(fill);
    cell.append(readout, track);
    return { cell, readout, iconEl, dirEl, textEl, glyphEl, track, fill, fillSec, fillTert };
  }

  function logScaleDiskMb(mbSec) {
    return clamp(Math.log10(1 + Math.max(0, mbSec)) / 2.8, 0, 1);
  }

  function logScaleNetBytes(bytesSec) {
    return clamp(Math.log10(1 + Math.max(0, bytesSec) / 1000) / 5.2, 0, 1);
  }

  function filetimeToUnixMs(fileTime) {
    const bi = parseBigIntSafe(fileTime);
    if (bi <= 0n) return null;
    const ms = Number(bi / 10000n) - FILETIME_EPOCH_DIFF_MS;
    return Number.isFinite(ms) && ms >= 946684800000 ? ms : null;
  }

  function fmtFileTime(fileTime) {
    const ms = filetimeToUnixMs(fileTime);
    if (ms == null) return '-';
    const d = new Date(ms);
    if (Number.isNaN(d.getTime())) return '-';
    const now = new Date();
    const pad2 = (n) => String(n).padStart(2, '0');
    const timeStr = `${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`;
    if (d.getFullYear() === now.getFullYear() && d.getMonth() === now.getMonth() && d.getDate() === now.getDate()) {
      return timeStr;
    }
    return `${pad2(d.getMonth() + 1)}-${pad2(d.getDate())} ${pad2(d.getHours())}:${pad2(d.getMinutes())}`;
  }

  let notifications;
  const notificationTones = { ok: 'success', warn: 'warning', err: 'danger', info: 'info' };
  function showToast(message, tone = 'ok') {
    if (!message) return;
    notifications ??= new window.LixingComponents.ToastManager(
      document.getElementById('toastStack'), { placement: 'bottom' });
    notifications.show(message, { tone: notificationTones[tone] || 'info' });
  }

  // ---------- Three-Axis Theme Engine & System Theme Sync ----------
  function resolveEffectiveTheme(themeArg) {
    if (state.settings.themeFollowMode === 'system') {
      if (state.effectiveTheme === 'light' || state.effectiveTheme === 'dark') {
        return state.effectiveTheme;
      }
      if (window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches) {
        return 'light';
      }
      return 'dark';
    }
    return themeArg === 'light' ? 'light' : 'dark';
  }

  let hasAppliedThemeOnce = false;
  let themeSwitchSeq = 0;

  function applyTheme(palette, theme, a11y, reducedMotion, opts = {}) {
    let p = palette || 'telemetry';
    let t = resolveEffectiveTheme(theme || 'dark');
    const a = a11y === 'color-vision' ? 'color-vision' : 'standard';

    // Lossless migration: gold + light -> telemetry + light
    if (p === 'gold' && t === 'light') {
      p = 'telemetry';
      t = 'light';
      if (state.settings.palette === 'gold' && state.settings.theme === 'light') {
        state.settings.palette = 'telemetry';
        state.settings.theme = 'light';
      }
    }

    const root = document.documentElement;
    const effReduced = Boolean(reducedMotion || (rmMediaQuery && rmMediaQuery.matches));
    if (
      hasAppliedThemeOnce &&
      !opts.force &&
      root.getAttribute('data-palette') === p &&
      root.getAttribute('data-theme') === t &&
      root.getAttribute('data-a11y') === a &&
      state.reducedMotion === effReduced &&
      !root.style.background &&
      !(opts.sync && root.classList.contains('theme-switching'))
    ) {
      return;
    }

    hasAppliedThemeOnce = true;
    if (root.style.background) root.style.background = '';
    if (!opts.sync) {
      root.classList.add('theme-switching');
    }
    root.setAttribute('data-palette', p);
    root.setAttribute('data-theme', t);
    root.setAttribute('data-a11y', a);
    state.reducedMotion = effReduced;
    if (effReduced || contrast?.matches) {
      streamFeedback?.cancel();
      adapterFold?.cancel();
      cancelOverviewHeaderMotion();
    }
    Viz.invalidatePaletteCache?.();
    window.LixingComponents?.setReducedMotion?.(effReduced, document);
    updateMeterTransitionMs();

    const seq = ++themeSwitchSeq;
    if (opts.sync) {
      root.classList.remove('theme-switching');
      markAllCanvasesDirty();
      markOffscreenProcRowsDirtyAndFlushVisible(true);
      wake3D({ sync: true, forceText: true });
    } else {
      requestAnimationFrame(() => {
        if (seq !== themeSwitchSeq) return;
        requestAnimationFrame(() => {
          if (seq !== themeSwitchSeq) return;
          root.classList.remove('theme-switching');
          markAllCanvasesDirty();
          markOffscreenProcRowsDirtyAndFlushVisible(true);
          wake3D({ forceText: true });
        });
      });
    }
  }

  const VISUAL_SETTING_KEYS = ['palette', 'theme', 'a11y', 'reducedMotion', 'themeFollowMode'];
  const settingWrites = new window.CoreSpecSettingWrites(state.settings);

  function applySettingValues(patch, opts = {}) {
    Object.assign(state.settings, patch);
    const hasVisualPatch = Boolean(
      patch &&
      typeof patch === 'object' &&
      VISUAL_SETTING_KEYS.some(k => Object.prototype.hasOwnProperty.call(patch, k))
    );
    if (patch.themeFollowMode === 'system') {
      state.effectiveTheme = (window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches) ? 'light' : 'dark';
    } else if (patch.theme) {
      state.effectiveTheme = patch.theme;
    }
    if (hasVisualPatch) {
      applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, isReducedMotionEffective());
    }
    if (patch && Object.prototype.hasOwnProperty.call(patch, 'sampleIntervalMs')) {
      updateMeterTransitionMs();
      markAllCanvasesDirty();
      wake3D({ forceText: true });
    }
    if ('overviewHeaderMode' in patch || 'overviewHeaderHeightPx' in patch) {
      applyOverviewHeaderMode({ animate: Boolean(opts.animate) });
    }
    if ('netRateUnit' in patch && state.snapshot) onTelemetrySnapshot(state.snapshot, false, { forceTextUpdate: true });
    syncSettingsControls();
  }

  function settingsSessionNotice(sessionOnly) {
    document.getElementById('settingsSessionNotice').hidden = !sessionOnly;
  }

  async function saveSettingsPatch(patch, opts = {}) {
    const finish = settingWrites.begin(patch);
    applySettingValues(patch, opts);
    const reply = await Bridge.invoke('settings.save', patch);
    const { current, effective } = finish(reply);
    const corrections = {};
    for (const [key, value] of Object.entries(effective)) {
      if (state.settings[key] !== value) corrections[key] = value;
    }
    if (Object.keys(corrections).length) applySettingValues(corrections);
    else if (Object.keys(effective).length) syncSettingsControls();
    if (!current) return reply;
    const sessionOnly = reply.errorCode === 'SESSION_ONLY';
    if (reply.ok) settingsSessionNotice(sessionOnly);
    if (!opts.silent) {
      if (!reply.ok) showToast(reply.message || '保存设置失败', 'err');
      else if (sessionOnly) showToast(reply.message || '设置仅本次有效', 'warn');
      else if (opts.success) showToast(opts.success, 'ok');
    }
    return reply;
  }

  function isElevatableError(res) {
    if (state.isElevated || !res) return false;
    return res.errorCode === 'ACCESS_DENIED' ||
      res.errorCode === 'ELEVATION_REQUIRED' ||
      res.win32Error === 5 ||
      res.data?.downgraded === true ||
      res.data?.commandLineDenyReason === 'access_denied';
  }

  function isElevatedKernelProtectedError(res) {
    if (!state.isElevated || !res) return false;
    return res.errorCode === 'ACCESS_DENIED' ||
      res.errorCode === 'ELEVATION_REQUIRED' ||
      res.win32Error === 5;
  }

  function populateRecoveryBar(el, opts) {
    if (!el) return;
    if (!opts) {
      el.hidden = true;
      el.replaceChildren();
      return;
    }

    el.setAttribute('data-tone', opts.tone || 'warning');
    el.setAttribute('role', opts.role || 'alert');
    el.hidden = false;

    const msg = document.createElement('span');
    msg.className = 'elev-recovery-msg';
    msg.textContent = opts.message || '';

    const actions = document.createElement('div');
    actions.className = 'elev-recovery-actions';

    if (opts.extraBtn) {
      const extra = document.createElement('button');
      extra.type = 'button';
      extra.className = 'tool-btn';
      extra.textContent = opts.extraBtn.label;
      if (opts.extraBtn.disabled) extra.disabled = true;
      extra.addEventListener('click', opts.extraBtn.onClick);
      actions.appendChild(extra);
    }

    if (!state.isElevated && opts.showElevate !== false) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'tool-btn';
      btn.textContent = opts.ctaLabel || '切换为管理员继续';
      btn.addEventListener('click', () => {
        if (typeof opts.onElevate === 'function') opts.onElevate();
        else triggerElevatedRelaunch(opts.handoffOverrides || {});
      });
      actions.appendChild(btn);
    }

    if (opts.dismissible) {
      const closeBtn = document.createElement('button');
      closeBtn.type = 'button';
      closeBtn.className = 'elev-recovery-close';
      closeBtn.setAttribute('aria-label', '关闭提示');
      closeBtn.textContent = '×';
      closeBtn.addEventListener('click', () => {
        if (typeof opts.onDismiss === 'function') opts.onDismiss();
        else {
          el.hidden = true;
          el.replaceChildren();
        }
      });
      actions.appendChild(closeBtn);
    }

    el.replaceChildren(msg, actions);
  }

  function resolveAutoStartMode() {
    const m = (state.autoStart?.mode || '').toLowerCase();
    if (m === 'off' || m === 'standard' || m === 'elevated') return m;
    return state.autoStart?.enabled ? 'standard' : 'off';
  }

  function focusAutoStartSetting() {
    const seg = document.getElementById('segAutoStartMode');
    if (seg) {
      seg.scrollIntoView({ behavior: state.reducedMotion ? 'auto' : 'smooth', block: 'center' });
      const checked = seg.querySelector('input[type="radio"]:checked') || seg.querySelector('input[type="radio"]');
      checked?.focus({ preventScroll: true });
    }
  }

  function syncIdleSummary(minToTray, gpuOn, netAlwaysOn) {
    const seconds = Number(state.settings.l2IdleDisposeSec);
    const effect = document.getElementById('idleCloseEffect');
    const saving = ['minimizeToTrayOnClose', 'hardwareGpuAccel', 'l2IdleDisposeSec']
      .some(key => settingWrites.busy(key));
    let copy;
    let detail = '';
    if (!minToTray) copy = '关闭将退出核鉴，不驻留托盘。';
    else if (state.browserHardwareAccel === null) copy = '当前加速状态未确认，收起时可能立即释放界面。';
    else if (gpuOn !== state.browserHardwareAccel) {
      copy = '因加速变更，本次收起立即释放，再打开时重建。';
      detail = '重新打开后使用新的界面加速设置。所选的空闲释放策略不变。';
    } else if (seconds === 0) copy = '收起到托盘后立即释放界面。';
    else {
      detail = '在托盘菜单选择「释放已收起的主控台」，仅释放本次界面，不退出核鉴或更改设置。';
      copy = seconds < 0 ? '收起后保留界面，不自动释放。可在托盘单次释放。'
        : `收起 ${seconds} 秒后释放界面，可在托盘提前释放。`;
    }
    setText('idleCloseEffect', (saving ? '保存中 · ' : '') + copy);
    effect.title = detail;
    const policy = netAlwaysOn ? '持续' : '按需';
    setText('idleNetPolicy', minToTray
      ? `进程网速：${settingWrites.busy('netTraceMode') ? '保存中 · ' : ''}${policy}模式（需管理员权限和可用通道）` : '');
  }

  function hasEfficiencyCores() {
    const isHetero = state.topology?.isHeterogeneous ?? state.snapshot?.cpu?.isHeterogeneous;
    if (!isHetero) return false;
    const eCount = state.topology?.eCoreCount ?? state.snapshot?.cpu?.eCoreCount;
    const pCount = state.topology?.pCoreCount ?? state.snapshot?.cpu?.pCoreCount;
    if ((eCount != null && eCount <= 0) || (pCount != null && pCount <= 0)) return false;
    const cores = state.topology?.cores;
    if (Array.isArray(cores) && cores.length > 0) {
      const hasVerifiedECore = cores.some(c =>
        (c.cluster === 'E' || c.cluster === 2) && Number(c.cpuSetId || 0) > 0);
      if (!hasVerifiedECore) return false;
    }
    return true;
  }

  function syncSettingsControls() {
    const stdUser = state.elevationCapability === 'standard_user_no_auto_elevate';
    const elevSupported = !stdUser && state.autoStart?.elevatedSupported !== false;
    const mode = resolveAutoStartMode();

    // C20 LixingSegments: 开机自动启动（关闭 / 标准权限 / 管理员权限）
    const segAuto = document.getElementById('segAutoStartMode');
    if (segAuto) {
      segAuto.setAttribute('aria-busy', String(Boolean(state.autoStartInFlight)));
      segAuto.querySelectorAll('input[type="radio"][name="autoStartMode"]').forEach(r => {
        r.checked = r.value === mode;
        const disableElev = r.value === 'elevated' && !elevSupported;
        r.disabled = Boolean(state.autoStartInFlight || disableElev);
      });
    }

    const descAuto = document.getElementById('autoStartModeDesc');
    if (descAuto) {
      let text = '开机登录后不自动启动，仅在您手动打开时运行';
      if (mode === 'standard') {
        text = '开机登录后以标准权限静默驻留托盘，无需确认弹窗';
      } else if (mode === 'elevated') {
        text = '开机登录后以管理员权限静默驻留托盘，免确认弹窗';
      }
      if (!elevSupported) {
        text = mode === 'standard'
          ? '已开启标准权限开机自启；当前为标准系统账户，不支持免确认管理员自启'
          : '当前为标准系统账户，无法开启免确认管理员权限自启；如需开机驻留请选择「标准权限」';
      } else if (mode === 'elevated' && state.autoStart?.isInUserWritableDir && !state.autoStart?.isVolatileTempLocation) {
        text += '（提示：当前程序位于用户可写目录，移动或删除文件会影响自启）';
      }
      descAuto.textContent = text;
    }

    const promptBar = document.getElementById('autoStartElevatePrompt');
    if (mode === 'elevated' && !state.isElevated && !state.autoStartPromptDismissed) {
      populateRecoveryBar(promptBar, {
        tone: 'info',
        message: '管理员权限开机自启已开启（下次登录自动生效，无需确认）。当前窗口仍为标准权限，如需立即体验完整功能可马上切换。',
        ctaLabel: '立即切换为管理员',
        dismissible: true,
        handoffOverrides: { activeView: 'settings' },
        onDismiss: () => {
          state.autoStartPromptDismissed = true;
          populateRecoveryBar(promptBar, null);
        }
      });
    } else {
      populateRecoveryBar(promptBar, null);
    }

    const pathBar = document.getElementById('autoStartPathWarn');
    const pathMismatch = Boolean(state.autoStart?.enabled && state.autoStart?.pathMatches === false);
    const hasConflict = Boolean(state.autoStart?.hasConflict);
    if ((pathMismatch || hasConflict) && !state.autoStartPathDismissed) {
      const hint = state.autoStart?.registeredDirHint ? `（原位置：${state.autoStart.registeredDirHint}）` : '';
      let msg;
      if (hasConflict) {
        msg = '检测到同时存在多条开机自启记录，建议点击右侧按钮清理并统一为当前程序位置。';
      } else if (state.autoStart?.registeredFileExists === false) {
        msg = `开机自启指向的程序文件已移动或不存在${hint}，下次登录将无法启动。`;
      } else {
        msg = `当前运行的程序与已设置的开机自启位置不同${hint}。`;
      }
      populateRecoveryBar(pathBar, {
        tone: 'warning',
        message: msg,
        showElevate: false,
        dismissible: true,
        extraBtn: {
          label: '更新为当前位置',
          disabled: Boolean(state.autoStartInFlight),
          onClick: () => setAutoStartMode(mode === 'off' ? 'standard' : mode, true)
        },
        onDismiss: () => {
          state.autoStartPathDismissed = true;
          populateRecoveryBar(pathBar, null);
        }
      });
    } else {
      populateRecoveryBar(pathBar, null);
    }

    const tempBar = document.getElementById('autoStartTempWarn');
    if (mode === 'elevated' && state.autoStart?.isVolatileTempLocation && !state.autoStartTempDismissed) {
      populateRecoveryBar(tempBar, {
        tone: 'info',
        role: 'status',
        message: '当前程序位于系统临时目录，清理临时文件后可能无法开机自启，建议将程序放到固定常用目录后再开启。',
        showElevate: false,
        dismissible: true,
        onDismiss: () => {
          state.autoStartTempDismissed = true;
          populateRecoveryBar(tempBar, null);
        }
      });
    } else {
      populateRecoveryBar(tempBar, null);
    }

    // C19 LixingSwitch: 手动打开时默认以管理员权限运行
    const btnAutoElev = document.getElementById('btnToggleAutoElevate');
    const descAutoElev = document.getElementById('autoElevateDesc');
    const autoElevOn = Boolean(state.settings.autoElevateOnManualLaunch);
    const effAutoElev = !stdUser && autoElevOn;
    if (btnAutoElev) {
      btnAutoElev.disabled = stdUser;
      btnAutoElev.setAttribute('aria-disabled', String(stdUser));
    }
    if (switchInstances.autoElevate) switchInstances.autoElevate.setChecked(effAutoElev);
    else if (btnAutoElev) btnAutoElev.setAttribute('aria-checked', String(effAutoElev));
    setText('autoElevateStateLabel', settingWrites.busy('autoElevateOnManualLaunch') ? '保存中' : effAutoElev ? '已开启' : '已关闭');
    if (descAutoElev) {
      descAutoElev.textContent = stdUser
        ? '当前为标准系统账户，不支持启动时自动切换管理员权限，请改用右键「以管理员身份运行」'
        : '手动打开主界面或托盘程序时自动请求管理员权限以开启完整功能（初始关闭）';
    }

    // C19 LixingSwitch: 界面硬件加速
    const btnGpu = document.getElementById('btnToggleGpuAccel');
    const gpuOn = Boolean(state.settings.hardwareGpuAccel);
    if (switchInstances.gpuAccel) switchInstances.gpuAccel.setChecked(gpuOn);
    else if (btnGpu) btnGpu.setAttribute('aria-checked', String(gpuOn));
    setText('gpuAccelStateLabel', settingWrites.busy('hardwareGpuAccel') ? '保存中'
      : state.browserHardwareAccel === null ? (gpuOn ? '设为开启' : '设为关闭')
      : gpuOn === state.browserHardwareAccel ? (gpuOn ? '已开启' : '已关闭') : (gpuOn ? '下次开启' : '下次关闭'));

    // C19 LixingSwitch: 锁定运行在能效核（E 核）
    const btnEffCores = document.getElementById('btnTogglePreferEfficiencyCores');
    const descEffCores = document.getElementById('preferEfficiencyCoresDesc');
    const isHybridCpu = hasEfficiencyCores();
    const effOn = state.settings.preferEfficiencyCores !== false;
    const displayEffChecked = isHybridCpu ? effOn : false;
    if (switchInstances.preferEfficiencyCores) switchInstances.preferEfficiencyCores.setChecked(displayEffChecked);
    else if (btnEffCores) btnEffCores.setAttribute('aria-checked', String(displayEffChecked));
    if (btnEffCores) {
      btnEffCores.disabled = !isHybridCpu;
      btnEffCores.setAttribute('aria-disabled', String(!isHybridCpu));
    }
    setText('preferEfficiencyCoresStateLabel', !isHybridCpu ? '不适用'
      : settingWrites.busy('preferEfficiencyCores') ? '保存中'
      : effOn ? '已开启' : '已关闭');
    if (descEffCores) {
      descEffCores.textContent = !isHybridCpu
        ? '当前处理器无 P/E 混合大小核，已自动跳过 E 核硬亲和绑定（保持系统默认全核调度）。'
        : state.topology?.clusterFilterSupported === false
          ? '混合架构多处理器组 CPU 上默认通过 CPU Sets 将核鉴及子进程调度至 E 核，避免占用性能核（P 核）。'
          : '混合架构 CPU 上默认以硬亲和性将核鉴及子进程锁定在 E 核，避免占用性能核（P 核）。';
    }

    const followUpOn = state.settings.trayFollowUp !== false;
    if (switchInstances.trayFollowUp) switchInstances.trayFollowUp.setChecked(followUpOn);
    else document.getElementById('btnTrayFollowUp').setAttribute('aria-checked', String(followUpOn));
    setText('trayFollowUpLabel', settingWrites.busy('trayFollowUp') ? '保存中' : followUpOn ? '已开启' : '已关闭');

    // C19 LixingSwitch: 后台持续记录 60s 网速
    const btnNetTrace = document.getElementById('btnToggleNetTraceMode');
    const netAlwaysOn = state.settings.netTraceMode === 'always_on';
    if (switchInstances.netTrace) switchInstances.netTrace.setChecked(netAlwaysOn);
    else if (btnNetTrace) btnNetTrace.setAttribute('aria-checked', String(netAlwaysOn));
    setText('netTraceStateLabel', settingWrites.busy('netTraceMode') ? '保存中' : netAlwaysOn ? '后台持续' : '仅开窗');
    const netTraceDesc = btnNetTrace?.querySelector('.setting-desc');
    if (netTraceDesc) {
      netTraceDesc.textContent = state.isElevated
        ? '需要可用的采集通道。关闭此选项后，主窗口与快览都收起 20 秒即停止记录。'
        : '当前是标准权限。可以预设，但需要管理员权限和可用的采集通道才能记录。';
    }

    // C19 LixingSwitch: 关闭窗口时最小化到托盘
    const btnMinToTray = document.getElementById('btnToggleMinToTray');
    const minToTrayOn = state.settings.minimizeToTrayOnClose !== false;
    if (switchInstances.minToTray) switchInstances.minToTray.setChecked(minToTrayOn);
    else if (btnMinToTray) btnMinToTray.setAttribute('aria-checked', String(minToTrayOn));
    setText('minToTrayStateLabel', settingWrites.busy('minimizeToTrayOnClose') ? '保存中' : minToTrayOn ? '已开启' : '已关闭');

    // C12 LixingSelect: 空闲界面自动释放
    syncIdleSummary(minToTrayOn, gpuOn, netAlwaysOn);
    if (idleDisposeSelect) {
      idleDisposeSelect.update(undefined, Number(state.settings.l2IdleDisposeSec));
    } else {
      const selIdle = document.getElementById('selIdleDispose');
      if (selIdle) selIdle.value = String(state.settings.l2IdleDisposeSec);
    }

    // C07 LixingRangePreset: 刷新频率 (0.1s - 5.0s)
    const intervalMs = sampleSliderDraft ?? clamp(Number(state.settings.sampleIntervalMs) || 1000, 100, 5000);
    document.querySelectorAll('#sampleIntervalPills .lx-range-preset__pill').forEach(btn => {
      const val = Number(btn.dataset.intervalMs);
      btn.setAttribute('aria-pressed', String(val === intervalMs));
    });
    const rangeEl = document.getElementById('rangeSampleInterval');
    if (rangeEl) {
      const nextPos = String(intervalMsToSliderPos(intervalMs));
      if (sampleSliderDraft === null && rangeEl.value !== nextPos) rangeEl.value = nextPos;
      rangeEl.setAttribute('aria-valuetext', formatSampleSec(intervalMs) + ' 秒');
    }
    const secInput = document.getElementById('inputSampleIntervalSec');
    if (secInput && !sampleTextDirty) {
      const text = formatSampleSec(intervalMs);
      if (secInput.value !== text) secInput.value = text;
    }
    const selfNoteEl = document.getElementById('sampleIntervalSelfNote');
    if (selfNoteEl) {
      selfNoteEl.textContent = intervalMs < 500
        ? '高频模式（< 0.5s）：以极轻快照刷新 60s 波形与速率，完整进程树仍按稳态节奏采集以控制自耗'
        : (intervalMs <= 1000
          ? '标准节奏：兼顾全量进程细节与极低后台占用'
          : '低功耗节奏：进一步降低采样与界面重绘频率');
    }

    // C20 LixingSegments: 网速单位 / 主题预设 / 托盘图标样式
    const setRadio = (name, val) => {
      document.querySelectorAll(`input[type="radio"][name="${name}"]`).forEach(r => {
        r.checked = String(r.value) === String(val);
      });
    };

    setRadio('netRateUnit', state.settings.netRateUnit || 'bytes');
    setRadio('themePreset', currentThemeChoice());
    setRadio('trayStyle', state.settings.trayStyle || 'bars');
    updateStreamBadge();
  }

  let autoStartRevision = 0;

  function refreshAutoStartStatus() {
    if (state.autoStartInFlight) return;
    const read = ++autoStartRevision;
    Bridge.invoke('autostart.status').then(r => {
      if (read !== autoStartRevision || !r.ok || !r.data) return;
      state.autoStart = r.data;
      syncSettingsControls();
    });
  }

  function setAutoStartMode(mode, repairPath = false) {
    if (state.autoStartInFlight) return;
    if (mode === 'elevated' && state.elevationCapability === 'standard_user_no_auto_elevate') {
      showToast('当前为标准系统账户，无法开启免确认管理员权限自启。', 'warn');
      syncSettingsControls();
      return;
    }

    const write = ++autoStartRevision;
    state.autoStartInFlight = true;
    state.autoStartPathDismissed = false;
    state.autoStartTempDismissed = false;
    if (mode === 'elevated') state.autoStartPromptDismissed = false;
    syncSettingsControls();

    Bridge.invoke('autostart.set', { mode, repairPath }, 180000).then(res => {
      state.autoStartInFlight = false;
      if (write !== autoStartRevision) {
        // A simultaneous tray edit can finish on either side of this write.
        refreshAutoStartStatus();
      } else if (res.data) {
        state.autoStart = res.data;
      }
      syncSettingsControls();

      if (res.ok) {
        showToast(res.message || '已更新开机自动启动设置', 'ok');
      } else if (res.errorCode === 'UAC_CANCELLED' || res.win32Error === 1223) {
        showToast(res.message || '已取消系统权限确认，原有开机自启设置保持不变。', 'warn');
      } else {
        showToast(res.message || '更新开机自动启动失败', 'err');
      }
    });
  }

  // ---------- Overview Header 3-State & Resizer & Nav Rail ----------
  function getEffectiveHeaderMode() {
    const m = state.settings.overviewHeaderMode || 'auto';
    if (m === 'auto') {
      return (window.innerHeight >= 740 && window.innerWidth >= 1140) ? 'standard' : 'compact';
    }
    if (m === 'standard' || m === 'compact' || m === 'collapsed') return m;
    return 'standard';
  }

  function initLayoutObserver() {
    if (typeof ResizeObserver !== 'function') return;
    const procScroll = uiRefs.procTableScroll || document.getElementById('procTableScroll');
    const mainArea = document.getElementById('mainArea');
    const cards = Array.from(document.querySelectorAll('.overview-top-grid > .card, .overview-top-grid .viz-stack > .card'));
    // Tab releases the disclosure's title tracking. Keep only an action
    // that was in view before a resize, not one the reader scrolled past.
    const visibleActions = new WeakSet();
    const watchActions = new IntersectionObserver(entries => {
      for (const entry of entries) {
        if (entry.intersectionRatio >= .99) visibleActions.add(entry.target);
        else visibleActions.delete(entry.target);
      }
    }, { root: mainArea, threshold: .99, rootMargin: '1px' });
    document.querySelectorAll('#view-about button:not([aria-expanded]), #view-about a[href]')
      .forEach(el => watchActions.observe(el));
    const obs = new ResizeObserver((entries) => {
      let procHeightChanged = false;
      let kpiNarrowChanged = false;
      for (const entry of entries) {
        const target = entry.target;
        if (target === mainArea) {
          // Observe the scrollport, not the animated content. User scroll or
          // another interaction revokes C03's permission to follow the panel.
          const active = document.activeElement;
          if (state.activeView === 'about' && !document.hidden && visibleActions.has(active))
            active.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
          else revealAboutFold();
          continue;
        }
        if (state.activeView !== 'overview' || !entry.contentRect.width) continue;
        if (target === procScroll) {
          const h = procScroll.clientHeight, rowH = getProcRowHeightPx();
          if (h > 0 && (h !== layoutCache.procScrollClientH || rowH !== layoutCache.procRowH)) {
            layoutCache.procScrollClientH = h;
            layoutCache.procRowH = rowH;
            procHeightChanged = true;
          }
          continue;
        }
        const rawW = entry.borderBoxSize?.[0]?.inlineSize;
        const w = rawW ? Math.round(rawW - 2) : Math.round((entry.contentRect?.width || 0) + 20);
        const isNarrow = w > 0 && w < 275;
        target.classList.toggle('is-narrow-card', isNarrow);
        if (target === uiRefs.memCardEl) {
          const nextTight = w > 0 && w < 215;
          if (layoutCache.memCardNarrow !== isNarrow || layoutCache.memBtnTight !== nextTight) kpiNarrowChanged = true;
          layoutCache.memCardNarrow = isNarrow;
          layoutCache.memBtnTight = nextTight;
        } else if (target === uiRefs.diskCardEl) {
          const nextConcise = w > 0 && w < 340;
          if (layoutCache.diskCardNarrow !== isNarrow || layoutCache.diskCardConciseMini !== nextConcise) {
            kpiNarrowChanged = true;
          }
          layoutCache.diskCardNarrow = isNarrow;
          layoutCache.diskCardConciseMini = nextConcise;
        } else if (target === uiRefs.netCardEl) {
          if (layoutCache.netCardNarrow !== isNarrow) kpiNarrowChanged = true;
          layoutCache.netCardNarrow = isNarrow;
        }
      }
      if (kpiNarrowChanged && state.snapshot && state.activeView === 'overview' && !document.hidden) {
        updateOverviewKpis(state.snapshot, { updateText: true });
      }
      if (procHeightChanged && state.snapshot && state.activeView === 'overview' && !document.hidden) {
        const row = document.activeElement;
        if (row.parentNode === uiRefs.procTableBody && row.dataset.key === visibleKeyAtScroll &&
            row.matches(':focus-visible') && !processRowInView(row)) {
          row.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }
        flushVisibleDirtyProcessRows(true);
      }
    });
    if (procScroll) obs.observe(procScroll);
    obs.observe(mainArea);
    for (const c of cards) obs.observe(c);
  }

  const coreCandidates = '按已知进程亲和性和近期活动筛选，不能证明实际在哪个核心运行';
  const topologyOnly = '此拓扑无法精确映射进程亲和性，仅查看核心负载。';
  const canSelectCore = index => state.topology?.affinityFilterSupported === true &&
    Number.isInteger(index) && index >= 0 && index < 64 &&
    state.topology.cores.some(core => core.logicalIndex === index);

  function updateCoreFilterBadge() {
    const badge = document.getElementById('btnCoreFilterBadge');
    if (!badge) return;
    const label = canSelectCore(state.coreFilterIndex)
      ? state.topology.cores.find(core => core.logicalIndex === state.coreFilterIndex).label
      : state.clusterFilter && state.topology?.clusterFilterSupported ? state.clusterFilter + ' 核' : '';
    const text = label ? label + ' 候选 ×' : '';
    if (badge.textContent !== text) {
      const wasHidden = badge.hidden;
      badge.textContent = text;
      badge.hidden = !label;
      if (wasHidden && label) triggerOneShotClass(badge, 'chip-arrive', 180);
      badge.title = label ? label + ' · ' + coreCandidates + '。点击清除。' : '';
      badge.setAttribute('aria-label', '清除' + label + '候选进程筛选');
      layoutCategoryPills?.();
    }
  }

  function syncCoreClusterButtonsVisibility(isHetero) {
    const canvas = core3D?.canvas;
    const desc = state.topology?.affinityFilterSupported
      ? '浏览逻辑核心，方向键移动，回车切换候选进程' : '浏览逻辑核心，方向键移动';
    if (canvas && canvas.getAttribute('aria-label') !== desc) canvas.setAttribute('aria-label', desc);
    const seg = document.getElementById('coreClusterSeg');
    if (!seg) return;
    const hetero = Boolean(isHetero);
    seg.querySelectorAll('[data-cluster="P"], [data-cluster="E"]').forEach(btn => {
      if (btn.hidden === hetero) btn.hidden = !hetero;
      const title = state.topology?.clusterFilterSupported ? coreCandidates : topologyOnly;
      if (btn.title !== title) btn.title = title;
    });
    if (!hetero && (state.clusterFilter === 'P' || state.clusterFilter === 'E')) {
      state.clusterFilter = null;
      if (core3D) core3D.setFilterMode('all');
      seg.querySelectorAll('[data-cluster]').forEach(b => {
        b.setAttribute('aria-pressed', String(b.dataset.cluster === 'all'));
      });
    }
  }

  function syncReset3DButton() {
    const btnReset3D = document.getElementById('btnReset3D');
    if (!btnReset3D) return;
    const is2D = isOverviewCollapsed() || isCompactCanvasMode() || core3D?.canvas?.dataset.renderMode === '2d';
    btnReset3D.hidden = Boolean(is2D);
  }

  let headerMotionRaf = 0;
  let headerMotionTimer = 0;
  let headerMotionEndHandler = null;

  function cancelOverviewHeaderMotion(settle = false) {
    const view = document.getElementById('view-overview');
    if (headerMotionRaf) {
      cancelAnimationFrame(headerMotionRaf);
      headerMotionRaf = 0;
    }
    if (headerMotionTimer) {
      clearTimeout(headerMotionTimer);
      headerMotionTimer = 0;
    }
    if (view && headerMotionEndHandler) {
      view.removeEventListener('transitionend', headerMotionEndHandler);
      headerMotionEndHandler = null;
    }
    if (view) {
      view.classList.remove('header-motion', 'header-collapsing');
    }
    if (settle) {
      markAllCanvasesDirty();
      wake3D({ sync: true, forceMeasure: true, forceText: true });
    }
  }

  function applyOverviewHeaderMode(opts = {}) {
    const view = document.getElementById('view-overview');
    if (!view) return;

    const eff = getEffectiveHeaderMode();
    const prevMode = view.dataset.headerMode || '';
    const modeChanged = prevMode !== eff;
    const switchingGroups = (prevMode === 'collapsed') !== (eff === 'collapsed');
    const followControl = switchingGroups && view.contains(document.activeElement) &&
      document.activeElement.matches('button[data-header-mode], .collapsed-metric-btn');
    const shouldAnimate = Boolean(opts.animate && modeChanged && state.activeView === 'overview' && isMotionEnabled() && !view.classList.contains('is-resizing-header'));
    const hPx = clamp(Number(state.settings.overviewHeaderHeightPx) || 248, 148, 360);

    if (!opts.animate) {
      cancelOverviewHeaderMotion(false);
    } else if (shouldAnimate) {
      cancelOverviewHeaderMotion(false);
      view.classList.add('header-motion');
      if (eff === 'collapsed') view.classList.add('header-collapsing');
      // Force initial row track commitment before updating data-header-mode so grid-template-rows interpolates.
      void view.offsetHeight;
    }

    view.setAttribute('data-header-mode', eff);
    view.style.setProperty('--overview-top-custom-h', `${hPx}px`);

    const syncSegs = (selector) => {
      document.querySelectorAll(`${selector} [data-header-mode]`).forEach(btn => {
        btn.setAttribute('aria-pressed', String(btn.dataset.headerMode === eff));
      });
    };
    syncSegs('#overviewHeaderModeSeg');
    syncSegs('#overviewCollapsedModeSeg');
    if (followControl) {
      const group = eff === 'collapsed' ? 'overviewCollapsedModeSeg' : 'overviewHeaderModeSeg';
      document.getElementById(group).querySelector('[aria-pressed="true"]')?.focus({ preventScroll:true });
    }

    if (core3D) {
      core3D.setCompactMode(isCompactCanvasMode());
    }
    syncReset3DButton();

    updateCoreFilterBadge();
    markAllCanvasesDirty();
    markOffscreenProcRowsDirtyAndFlushVisible(true);
    if (state.snapshot) updateOverviewKpis(state.snapshot, { updateText: true });
    wake3D({ sync: Boolean(opts.sync), forceMeasure: Boolean(modeChanged || opts.forceMeasure), forceText: true });

    if (shouldAnimate) {
      const targetIsCollapsed = eff === 'collapsed';
      const settle = () => cancelOverviewHeaderMotion(true);
      headerMotionEndHandler = (e) => {
        if (e.target === view && e.propertyName === 'grid-template-rows') settle();
      };
      view.addEventListener('transitionend', headerMotionEndHandler);
      headerMotionTimer = setTimeout(settle, 120);
      if (!targetIsCollapsed) {
        const tick = () => {
          if (!view.classList.contains('header-motion')) { headerMotionRaf = 0; return; }
          markAllCanvasesDirty();
          wake3D({ forceMeasure: true });
          headerMotionRaf = requestAnimationFrame(tick);
        };
        headerMotionRaf = requestAnimationFrame(tick);
      }
    }
  }

  function isRailCollapsed() {
    const shell = document.getElementById('appShell');
    if (!shell) return false;
    if (shell.classList.contains('rail-collapsed')) return true;
    if (window.innerWidth <= 1360 && !shell.classList.contains('rail-expanded')) return true;
    return false;
  }

  let compactRailOpen = false;
  function dismissCompactRail() {
    if (!compactRailOpen) return;
    compactRailOpen = false;
    updateRailLayout(true);
  }

  function updateRailLayout(animate = false) {
    const shell = document.getElementById('appShell');
    const btn = document.getElementById('btnToggleRail');
    if (!shell) return;
    const isNarrow = window.innerWidth <= 1360;
    const overlay = window.innerWidth < 960;
    if (!overlay) compactRailOpen = false;
    const collapsed = overlay ? !compactRailOpen : (state.railCollapsedOverride ?? isNarrow);

    shell.classList.toggle('rail-motion', animate);
    shell.classList.toggle('rail-collapsed', collapsed);
    shell.classList.toggle('rail-expanded', isNarrow && !collapsed);
    if (btn) {
      btn.setAttribute('aria-expanded', String(!collapsed));
      btn.setAttribute('aria-label', collapsed ? '展开导航栏' : '收起导航栏');
    }
    govSummary();

    // Only the rail slides. Its grid column has already assumed the final
    // width, so the chart backing stores and column widths settle in one pass.
    requestAnimationFrame(() => {
      Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
      markAllCanvasesDirty();
      if (state.snapshot && state.activeView === 'overview') {
        updateOverviewKpis(state.snapshot, { updateText: true });
      }
      wake3D({ sync: true, forceText: true });
    });
  }

  // ---------- Privilege Pill, Handoff Relaunch & Suspended Pill ----------
  function updatePrivilegePill() {
    const readSwitch = document.querySelector('#drawerBody :is(#btnDrawerNetElev,#btnDrawerCmdElev):not([hidden])');
    if (readSwitch) patchReadSwitch(readSwitch);
    const pill = document.getElementById('btnPrivilegePill');
    if (!pill) return;
    const iconEl = pill.querySelector('.priv-pill-icon');
    const labelEl = pill.querySelector('.priv-pill-label');

    if (state.isElevated) {
      pill.className = 'priv-pill elevated';
      pill.disabled = false;
      pill.setAttribute('aria-busy', 'false');
      pill.setAttribute('aria-label', '当前为管理员权限运行，点击查看已解锁能力与自启配置');
      if (iconEl) iconEl.innerHTML = SHIELD_SOLID_CHECK_SVG;
      if (labelEl) labelEl.textContent = '管理员';
    } else {
      pill.className = 'priv-pill standard';
      pill.disabled = Boolean(state.elevationInFlight);
      pill.setAttribute('aria-busy', String(Boolean(state.elevationInFlight)));
      pill.setAttribute('aria-label', '切换为管理员权限运行');
      if (iconEl) iconEl.innerHTML = SHIELD_HOLLOW_SVG;
      if (labelEl) labelEl.textContent = state.elevationInFlight ? '正在授权…' : '切换管理员';
    }
  }

  function openPrivilegePopover(anchorEl) {
    const targetAnchor = anchorEl || document.getElementById('btnPrivilegePill');
    const wrap = document.createElement('div');
    wrap.style.width = '296px';
    wrap.style.display = 'flex';
    wrap.style.flexDirection = 'column';
    wrap.style.gap = '10px';

    if (state.isElevated) {
      const title = document.createElement('div');
      title.style.display = 'flex';
      title.style.alignItems = 'center';
      title.style.justifyContent = 'space-between';
      title.innerHTML = `<strong style="font-size:13px;">已启用管理员权限</strong><span class="tag ok">完整能力</span>`;

      const list = document.createElement('div');
      list.style.display = 'flex';
      list.style.flexDirection = 'column';
      list.style.gap = '4px';
      list.style.fontSize = '12px';
      list.style.color = 'var(--text)';
      const caps = [
        '单进程与单连接实时网速追踪',
        '系统服务启动与停止控制',
        '所有用户开机启动项管理',
        '高权限进程信息与控制操作'
      ];
      caps.forEach(c => {
        const row = document.createElement('div');
        row.innerHTML = `<span style="color:var(--success);font-weight:700;">✓</span> ${esc(c)}`;
        list.appendChild(row);
      });

      const mode = resolveAutoStartMode();
      const autoNote = document.createElement('div');
      autoNote.className = 'portal-menu-info';
      autoNote.textContent = `开机自动启动：${AUTOSTART_MODE_LABELS[mode] || '关闭'}${state.autoStart?.enabled && !state.autoStart?.pathMatches ? '（路径待更新）' : ''}`;

      const btnAutoCfg = document.createElement('button');
      btnAutoCfg.type = 'button';
      btnAutoCfg.className = 'tool-btn primary';
      btnAutoCfg.style.width = '100%';
      btnAutoCfg.textContent = '配置开机自动启动';
      btnAutoCfg.addEventListener('click', () => {
        Portal.closeAllPopups({ restoreFocus: false });
        switchView('settings');
        focusAutoStartSetting();
      });

      wrap.append(title, list, autoNote, btnAutoCfg);
    } else {
      const title = document.createElement('div');
      title.style.fontWeight = '700';
      title.style.fontSize = '13px';
      title.textContent = '当前为标准系统账户';

      const desc = document.createElement('div');
      desc.style.fontSize = '12px';
      desc.style.color = 'var(--text-muted)';
      desc.style.lineHeight = '1.55';
      desc.textContent = '标准系统账户无法在当前窗口内直接切换为管理员。如需查看单进程网速或管理受限系统项，请先右键屏幕右下角托盘区的核鉴图标选择「退出核鉴」，再右键程序选择「以管理员身份运行」。';

      const actions = document.createElement('div');
      actions.style.display = 'flex';
      actions.style.justifyContent = 'flex-end';
      actions.style.gap = '6px';

      const btnKeep = document.createElement('button');
      btnKeep.type = 'button';
      btnKeep.className = 'tool-btn primary';
      btnKeep.textContent = '继续标准权限';
      btnKeep.addEventListener('click', () => {
        Portal.closeAllPopups({ restoreFocus: true });
      });

      actions.appendChild(btnKeep);
      wrap.append(title, desc, actions);
    }

    Portal.openPopover({
      anchorEl: targetAnchor,
      triggerEl: targetAnchor,
      toggle: true,
      draggable: true,
      preferY: 'bottom',
      preferX: 'left',
      offset: 8,
      pad: 10,
      ariaLabel: state.isElevated ? '管理员权限状态' : '标准账户提权说明',
      content: wrap
    });
  }

  function buildHandoffPayload(overrides = {}) {
    return {
      activeView: overrides.activeView || state.activeView,
      governanceSubTab: state.govSubTab,
      sortBy: overrides.desiredSortBy || overrides.sortBy || state.sortBy,
      sortDesc: typeof overrides.desiredSortDesc === 'boolean'
        ? overrides.desiredSortDesc
        : (typeof overrides.sortDesc === 'boolean' ? overrides.sortDesc : state.sortDesc),
      search: state.search || '',
      category: state.category || 'all',
      clusterFilter: state.clusterFilter || '',
      coreFilterIndex: typeof state.coreFilterIndex === 'number' ? state.coreFilterIndex : null,
      netDomain: state.netDomain || 'ALL',
      netSearch: state.netSearch || '',
      serviceSearch: state.serviceSearch || '',
      selectedPid: overrides.selectedPid ?? (state.selectedProc?.pid || 0),
      selectedCreateTime: normalizeCreateTime(overrides.selectedCreateTime ?? state.selectedProc?.createTime),
      drawerTab: overrides.drawerTab || state.drawerTab || 'overview',
      wasReplayReset: state.streamState === 'REPLAY',
      highlightTarget: overrides.highlightTarget || null
    };
  }

  function triggerElevatedRelaunch(overrides = {}, stillCurrent) {
    if (state.isElevated || state.elevationInFlight) return;
    if (state.elevationCapability === 'standard_user_no_auto_elevate') {
      openPrivilegePopover(document.getElementById('btnPrivilegePill'));
      return;
    }
    leaveGuard().confirm('elevate', () => {
      if (stillCurrent && !stillCurrent()) return showToast('查看目标已变化，未切换权限。', 'info');
      requestElevatedRelaunch(overrides);
    });
  }

  function requestElevatedRelaunch(overrides) {
    if (state.isElevated || state.elevationInFlight || state.lifecyclePaused) return;
    Portal.closeAllPopups({ restoreFocus: false });
    state.elevationInFlight = true;
    updatePrivilegePill();

    Bridge.invoke('app.relaunchElevated', buildHandoffPayload(overrides), 180000).then(res => {
      if (res.ok) {
        showToast(res.message || '正在切换为管理员权限...', 'ok');
        setTimeout(() => {
          if (state.elevationInFlight && !state.isElevated) {
            state.elevationInFlight = false;
            updatePrivilegePill();
          }
        }, 12000);
      } else {
        state.elevationInFlight = false;
        updatePrivilegePill();
        if (res.errorCode === 'UAC_CANCELLED' || res.win32Error === 1223 || res.data?.code === 'UAC_CANCELLED') {
          showToast(res.message || '已取消管理员授权，继续以当前权限运行。', 'warn');
        } else if (res.errorCode === 'STANDARD_USER_NOT_SUPPORTED') {
          state.elevationCapability = 'standard_user_no_auto_elevate';
          syncSettingsControls();
          if (state.drawerTab === 'net' && state.selectedProc)
            patchDrawerNetLive(state.selectedProc, state.snapshot);
          else if (state.drawerTab === 'files' && document.getElementById('btnDrawerCmdElev'))
            renderDrawerTabContent();
          else openPrivilegePopover(document.getElementById('btnPrivilegePill'));
        } else {
          showToast(res.message || '切换管理员权限失败', 'err');
        }
      }
    });
  }

  function updateSuspendedPill(count, ledgerList) {
    if (typeof count === 'number') state.suspendedLedgerCount = count;
    if (Array.isArray(ledgerList)) {
      state.suspendedLedger = ledgerList;
      if (typeof count !== 'number') state.suspendedLedgerCount = ledgerList.length;
    }
    const pill = document.getElementById('btnSuspendedPill');
    const cntEl = document.getElementById('suspendedPillCount');
    if (!pill || !cntEl) return;

    const effectiveCount = Math.max(0, state.suspendedLedgerCount || 0);
    const wasHidden = pill.hidden;
    cntEl.textContent = String(effectiveCount);
    pill.hidden = effectiveCount <= 0;
    if (wasHidden && !pill.hidden) triggerOneShotClass(pill, 'chip-arrive', 180);
  }

  function syncLocalSuspendedLedger(proc, suspended) {
    if (!proc) return;
    const pid = Number(proc.pid) || 0;
    const ct = normalizeCreateTime(proc.createTime);
    const existing = Array.isArray(state.suspendedLedger) ? state.suspendedLedger.slice() : [];
    const filtered = existing.filter(x => !(Number(x?.pid) === pid && (!ct || normalizeCreateTime(x?.createTime) === ct)));
    const hadEntry = filtered.length !== existing.length;
    if (suspended && pid > 0) {
      filtered.push({
        pid,
        createTime: ct,
        name: proc.name || `PID ${pid}`,
        alive: true,
        suspendedAtIso: new Date().toISOString()
      });
    }
    const ledgerInSync = existing.length === (state.suspendedLedgerCount || 0);
    const nextCount = ledgerInSync
      ? filtered.length
      : (suspended
        ? (hadEntry ? state.suspendedLedgerCount : (state.suspendedLedgerCount || 0) + 1)
        : Math.max(0, (state.suspendedLedgerCount || 0) - 1));
    updateSuspendedPill(nextCount, filtered);
  }

  const processActions = window.CoreSpecProcessActions({
    invoke: (cmd, payload) => Bridge.invoke(cmd, payload),
    keyOf: p => makeProcessKey(p.pid, instanceTime(p.createTime)),
    changed() {
      syncActionButtons();
      openSuspendedPopover.sync();
    }
  });

  const actionButtons = {
    actKill: 'process.terminate', actKillTree: 'process.terminateTree', actRestartExplorer: 'process.restartExplorer',
    actEco: 'process.setEcoMode', actBoost: 'process.setPriorityBoost', actTrim: 'process.trimWorkingSet',
    actSuspend: 'process.suspend'
  };

  function syncActionButtons() {
    // aria-disabled leaves the original Tab stop in place. The reservation
    // lives outside these nodes, including while the drawer is closed.
    if (state.selectedProc && document.getElementById('drawerActions')) {
      for (const [id, cmd] of Object.entries(actionButtons)) {
        const btn = document.getElementById(id);
        if (!btn || btn.disabled) continue;
        const pending = processActions.pending(cmd, state.selectedProc);
        if (pending) {
          btn.setAttribute('aria-disabled', 'true');
          btn.setAttribute('aria-busy', 'true');
          btn.dataset.applying = pending === cmd || pending.startsWith('process.resume') ? '处理中…' : '等待结果…';
        } else if (btn.hasAttribute('data-applying')) {
          btn.removeAttribute('aria-disabled');
          btn.removeAttribute('aria-busy');
          delete btn.dataset.applying;
        }
      }
    }
    const menu = document.querySelector('.gov-menu.is-present');
    if (menu?._actionOwner) {
      for (const btn of menu.querySelectorAll('button[data-command]:enabled')) {
        const busy = Boolean(processActions.pending(btn.dataset.command, menu._actionOwner));
        btn.setAttribute('aria-disabled', String(busy));
        btn.setAttribute('aria-busy', String(busy));
      }
    }
  }

  // Menu and drawer must retire the exact same instance, even when a
  // different drawer was opened between submission and acknowledgement.
  function applyTermination(p) {
    state.terminatedKeys.set(p.key, performance.now());
    // The historical row belongs to the instant being read. A live success
    // must not detach it, reset the replay projection, or take keyboard focus.
    if (govReplay()) return;
    state.lockedOrderKeys = state.lockedOrderKeys.filter(k => k !== p.key);
    const row = rowDomMap.get(p.key)?.tr;
    const focused = row?.contains(document.activeElement);
    row?.remove();
    rowDomMap.delete(p.key);
    deleteHeatRow('proc', p.key);
    if (sameProcess(p, state.selectedProc)) {
      closeInspectorDrawer(document.getElementById('inspectorDrawer').contains(document.activeElement));
    }
    if (focused) restoreProcessRow(row);
    syncHostViewState({ resetStabilizer: true });
  }

  const openSuspendedPopover = window.CoreSpecSuspendedList({
    portal: Portal, invoke: processActions.submit,
    resuming: item => Boolean(processActions.pending('process.resume', item)),
    replay: govReplay, toast: showToast,
    ledger: () => state.suspendedLedger,
    keyOf(item) {
      const ct = instanceTime(item.createTime);
      return Number.isInteger(item.pid) && item.pid > 4 && ct && makeProcessKey(item.pid, ct);
    },
    publish: entries => updateSuspendedPill(entries.length, entries),
    afterAction(entries, result, single) {
      if (single && !result.ok && acknowledgeExit(entries[0], result.errorCode)) return;
      // The host publishes a post-control frame. Re-read the inspector only
      // if this operation concerns the exact instance still open in it.
      if (!govReplay() && entries.some(item => sameProcess(item, state.selectedProc)))
        refreshSelectedDrawerDetail();
    }
  });

  // ---------- Hover Order Lock & View State Sync ----------
  function getRenderedProcessKeys() {
    const tbody = document.getElementById('procTableBody');
    if (!tbody) return [];
    const keys = [];
    for (let i = 0; i < tbody.rows.length; i++) {
      const k = tbody.rows[i].dataset.key;
      if (k && !state.terminatedKeys.has(k)) keys.push(k);
    }
    return keys;
  }

  function scheduleHoverLock() {
    if (processFilter.pending || state.streamState === 'REPLAY' || state.orderState === 'HOVER_LOCKED') return;
    if (state.hoverEnterTimer) return;
    state.hoverEnterTimer = setTimeout(() => {
      state.hoverEnterTimer = 0;
      enterHoverLock();
    }, 100);
  }

  function cancelPendingHoverLock() {
    if (state.hoverEnterTimer) {
      clearTimeout(state.hoverEnterTimer);
      state.hoverEnterTimer = 0;
    }
  }

  function enterHoverLock() {
    if (processFilter.pending || state.streamState === 'REPLAY') return;
    cancelPendingHoverLock();
    clearTimeout(state.unlockTimer);
    state.unlockTimer = 0;
    if (state.orderState === 'HOVER_LOCKED') return;

    const pinned = getRenderedProcessKeys();
    if (pinned.length === 0) return;

    state.orderState = 'HOVER_LOCKED';
    state.lockedOrderKeys = pinned;
    document.getElementById('btnOrderLockChip')?.classList.add('visible');
    syncHostViewState({ pinnedKeys: pinned });
  }

  function scheduleHoverUnlock() {
    cancelPendingHoverLock();
    if (state.orderState !== 'HOVER_LOCKED') return;
    clearTimeout(state.unlockTimer);
    state.unlockTimer = setTimeout(() => {
      if (document.activeElement?.matches('#procTableBody tr:focus-visible')) return;
      unlockOrderLock(false);
    }, 400);
  }

  function clearOrderLock() {
    cancelPendingHoverLock();
    clearTimeout(state.unlockTimer);
    state.unlockTimer = 0;
    const wasLocked = state.orderState === 'HOVER_LOCKED';
    state.orderState = 'AUTO';
    state.lockedOrderKeys = [];
    document.getElementById('btnOrderLockChip')?.classList.remove('visible');
    return wasLocked;
  }

  function unlockOrderLock(resetStabilizer = true) {
    if (clearOrderLock() && (resetStabilizer || state.snapshot))
      syncHostViewState({ resetStabilizer, pinnedKeys: [] });
  }

  let viewSyncSeq = 0;
  const processFilter = { pending: false, inFlight: false, focusFirst: false, timer: 0 };

  // The debounced query and the first row on screen may refer to different processes.
  // Retire row interaction immediately, not just after the next host request is sent.
  function requestProcessFilter(debounce = false) {
    clearOrderLock();
    ++viewSyncSeq;
    processFilter.pending = true;
    processFilter.focusFirst = processFilter.inFlight = false;
    const body = document.getElementById('procTableBody');
    body.inert = true;
    body.setAttribute('aria-busy', 'true');
    clearTimeout(processFilter.timer);
    if (debounce) processFilter.timer = setTimeout(flushProcessFilter, 120);
    else return flushProcessFilter();
  }

  function flushProcessFilter() {
    clearTimeout(processFilter.timer);
    processFilter.timer = 0;
    return syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
  }

  function finishProcessFilter(ok) {
    const body = document.getElementById('procTableBody');
    const focusFirst = processFilter.focusFirst;
    processFilter.focusFirst = processFilter.inFlight = false;
    body.removeAttribute('aria-busy');
    if (!ok) {
      showToast('未收到筛选结果，可在搜索框按 ↓ 重试。', 'warn');
      return;
    }
    processFilter.pending = false;
    body.inert = false;
    if (focusFirst && !document.hidden && document.activeElement?.id === 'procSearch')
      focusProcessRow(body.rows[0]);
  }

  const DISCRETE_WS_KEYS = new Set([
    'activeView', 'hardwareSubTab', 'diskViewMode', 'railCollapsed', 'clusterFilter', 'coreFilterIndex',
    'governanceSubTab',
    'timelineMetric', 'processCategory', 'netDomain', 'aboutTechExpanded',
    'drawerTab', 'flyoutSortBy', 'flyoutPinned'
  ]);
  let wsDebounceTimer = 0;
  let wsPendingPatch = {};
  let layoutWriteSerial = 0;
  let layoutWriteFailure = false;

  async function saveLayout(command, payload) {
    const id = ++layoutWriteSerial;
    const reply = await Bridge.invoke(command, payload);
    if (id !== layoutWriteSerial) return reply;
    if (reply.ok) {
      layoutWriteFailure = false;
      settingsSessionNotice(reply.errorCode === 'SESSION_ONLY');
    } else if (!layoutWriteFailure) {
      layoutWriteFailure = true;
      showToast('布局未能保存，下次打开可能恢复原来的布局。', 'warn');
    }
    return reply;
  }

  function flushPendingWorkspacePatch() {
    clearTimeout(wsDebounceTimer);
    wsDebounceTimer = 0;
    if (Object.keys(wsPendingPatch).length === 0) return Promise.resolve({ ok: true });
    const payload = { ...wsPendingPatch, immediate: true };
    wsPendingPatch = {};
    if (!Bridge.hasHost()) return Promise.resolve({ ok: true });
    return saveLayout('workspace.save', payload);
  }

  function saveWorkspacePatch(patch, opts = {}) {
    if (!patch || typeof patch !== 'object') return Promise.resolve({ ok: true });
    const isDiscrete = opts.immediate === true || Object.keys(patch).some(k => DISCRETE_WS_KEYS.has(k));
    if (isDiscrete) {
      const merged = { ...wsPendingPatch, ...patch, immediate: true };
      wsPendingPatch = {};
      clearTimeout(wsDebounceTimer);
      wsDebounceTimer = 0;
      if (!Bridge.hasHost()) return Promise.resolve({ ok: true });
      return saveLayout('workspace.save', merged);
    }
    Object.assign(wsPendingPatch, patch);
    clearTimeout(wsDebounceTimer);
    wsDebounceTimer = setTimeout(() => {
      flushPendingWorkspacePatch();
    }, 300);
    return Promise.resolve({ ok: true });
  }

  function updateSearchClearButtons() {
    const toggleClear = (btnId, val) => {
      const b = document.getElementById(btnId);
      if (b) b.hidden = !(val && String(val).length > 0);
    };
    toggleClear('btnClearProcSearch', state.search);
    toggleClear('btnClearNetSearch', state.netSearch);
    toggleClear('btnClearServiceSearch', state.serviceSearch);

    document.getElementById('procSearchWrap')?.classList.toggle('is-restored-filter', Boolean(state.restoredFilters.proc && state.search));
    document.getElementById('categoryPills')?.classList.toggle('is-restored-filter', Boolean(state.restoredFilters.proc && state.category !== 'all'));
    document.getElementById('netSearchWrap')?.classList.toggle('is-restored-filter', Boolean(state.restoredFilters.net && state.netSearch));
    document.getElementById('netDomainPills')?.classList.toggle('is-restored-filter', Boolean(state.restoredFilters.net && state.netDomain !== 'ALL'));
    document.getElementById('serviceSearchWrap')?.classList.toggle('is-restored-filter', Boolean(state.restoredFilters.service && state.serviceSearch));
  }

  function isSparkColumnVisible() {
    return Boolean(tables.process?.isColumnVisible?.('spark'));
  }

  function getVisibleProcessColumnIds() {
    return tables.process
      ? tables.process.getVisibleColumns().map(c => c.id)
      : PROCESS_COLUMNS.filter(c => c.defaultVisible !== false).map(c => c.id);
  }

  function currentNetworkFocus() {
    if (!state.selectedProc || state.drawerTab !== 'net' || govReplay() ||
        state.selectedProc.rowState === 'grace_exited' || state.terminatedKeys.has(state.selectedKey)) return null;
    const ct = instanceTime(state.selectedProc.createTime);
    return state.selectedProc.pid > 0 && ct ? { pid: state.selectedProc.pid, createTime: ct } : null;
  }

  function syncHostViewState(opts = {}) {
    const seq = ++viewSyncSeq;
    const refreshingProcesses = processFilter.pending && state.activeView === 'overview';
    if (refreshingProcesses) {
      clearTimeout(processFilter.timer);
      processFilter.timer = 0;
      processFilter.inFlight = true;
      opts = { ...opts, resetStabilizer: true, pinnedKeys: [] };
    }
    const pinnedKeys = Array.isArray(opts.pinnedKeys)
      ? opts.pinnedKeys
      : (state.orderState === 'HOVER_LOCKED' ? state.lockedOrderKeys : []);
    const netCtrl = tables.networkConn;
    const visibleColumns = getVisibleProcessColumnIds();
    // Request existing metadata in the regular view projection, never inspect a row for a badge.
    if (visibleColumns.includes('ruleBadge') && !visibleColumns.includes('exePath')) visibleColumns.push('exePath');
    const includeCpuHist = visibleColumns.includes('spark');
    lastIncludeCpuHist = includeCpuHist;

    return Bridge.invoke('view.state', {
      activeView: state.activeView,
      sortBy: state.sortBy,
      sortDesc: state.sortDesc,
      search: state.search,
      category: state.category,
      selectedKey: state.selectedKey,
      selectedPid: state.selectedProc?.pid || 0,
      selectedCreateTime: normalizeCreateTime(state.selectedProc?.createTime),
      drawerTab: state.drawerTab,
      networkFocus: currentNetworkFocus(),
      clusterFilter: state.topology?.clusterFilterSupported ? state.clusterFilter : null,
      coreFilterIndex: state.coreFilterIndex,
      // Positive offsets gate push delivery in the host. The timestamp can
      // identify the latest *committed* tick (actual offset zero) in replay.
      replayOffsetSec: state.streamState === 'REPLAY' ? Math.max(1, state.replayOffsetSec) : 0,
      replayTimestampMs: state.replayTimestampMs,
      netDomain: state.netDomain,
      netSearch: state.netSearch,
      netSortBy: netCtrl?.sortBy || 'downBytesSec',
      netSortDesc: netCtrl?.sortDesc ?? true,
      includeCpuHist,
      visibleColumns,
      pinnedKeys,
      locateKey: typeof opts.locateKey === 'string' && opts.locateKey ? opts.locateKey : null,
      resetStabilizer: Boolean(opts.resetStabilizer)
    }).then(res => {
      if (seq !== viewSyncSeq) return res;
      if (state.streamState === 'REPLAY' && (!res.ok || !res.data?.isReplay)) {
        showToast(res.ok ? '该采样已不在历史窗口内，正在返回最新采样。' : '无法读取历史采样，正在退出回放。', 'warn');
        // The host also gates live delivery on its replay offset. Clear both ends.
        return exitReplay();
      }
      if (res.ok && res.data) {
        if (res.data.isReplay && state.streamState === 'REPLAY') {
          state.replayTimestampMs = res.data.timestampMs || state.replayTimestampMs;
          state.replayOffsetSec = res.data.replayOffsetSec ?? state.replayOffsetSec;
        }
        if (state.streamState !== 'REPLAY' && res.data.isReplay) return res;
        const replySeq = Number(res.data.frameSeq ?? res.data.FrameSeq ?? 0);
        const suppliesOmittedDetails = Boolean(state.snapshot?.detailsOmitted) && res.data.detailsOmitted !== true;
        const staleLiveReply = !refreshingProcesses && !suppliesOmittedDetails &&
          state.streamState !== 'REPLAY' && !res.data.isReplay && !state.snapshot?.isReplay &&
          replySeq > 0 && state.lastFullFrameSeq > 0 && replySeq < state.lastFullFrameSeq;
        if (!staleLiveReply) {
          onTelemetrySnapshot(res.data, false, { forceTextUpdate: true });
        }
        if (res.data.isReplay) updateStreamBadge();
      } else if (state.snapshot?.isReplay) {
        state.streamState = 'REPLAY';
        state.replayOffsetSec = state.snapshot.replayOffsetSec;
        state.replayTimestampMs = state.snapshot.timestampMs;
        updateStreamBadge();
        showToast('未能恢复最新采样，请重试退出回放。', 'warn');
      }
      if (refreshingProcesses && seq === viewSyncSeq) finishProcessFilter(res.ok && Array.isArray(res.data?.processes));
      return res;
    });
  }

  let streamFeedback = null;
  function updateStreamBadge() {
    const shell = document.getElementById('appShell');
    const pill = document.getElementById('streamStatusPill');
    const btnFreeze = document.getElementById('btnFreeze');
    const btnExitReplay = document.getElementById('btnExitReplay');
    const timelineHint = document.getElementById('timelineHint');

    const streamAttr = state.streamState === 'REPLAY' ? 'replay' : (state.streamState === 'FROZEN' ? 'paused' : 'live');
    const changed = shell && shell.dataset.streamMode !== streamAttr;
    if (changed) shell.dataset.streamMode = streamAttr;
    updateMeterTransitionMs();

    const rateLbl = fmtSampleIntervalLabel(state.settings.sampleIntervalMs);
    if (pill) {
      const mode = state.streamState.toLowerCase();
      if (!pill.classList.contains(mode)) {
        pill.classList.remove('live', 'frozen', 'replay');
        pill.classList.add(mode);
      }
      if (changed) {
        streamFeedback?.cancel();
        if (!isReducedMotionEffective() && !contrast?.matches && pill.animate) {
          const from = mode === 'replay' ? 'translateX(5px)' : mode === 'live' ? 'translateY(3px)' : 'translateY(-3px)';
          streamFeedback = pill.animate([{ transform: from, opacity: .72 }, { transform: 'none', opacity: 1 }],
            { duration: 205, easing: 'cubic-bezier(.16,.8,.24,1)' });
        }
      }
      if (state.streamState === 'REPLAY') {
        const ticks = state.snapshot?.timeline || [];
        const tick = ticks[ticks.length - 1 - state.replayOffsetSec];
        const time = tick?.timestampMs === state.replayTimestampMs ? window.CoreSpecHistory.timeLabel(tick)
          : state.snapshot?.timestampMs === state.replayTimestampMs ? window.CoreSpecHistory.timeLabel(state.snapshot) : '';
        pill.textContent = time ? `◀ 已定格 · ${time}（历史只读）` : '◀ 已定格（历史只读）';
      } else if (state.streamState === 'FROZEN') {
        pill.textContent = '❚❚ 已暂停 ▾';
      } else {
        pill.textContent = `● 实时 · ${rateLbl} ▾`;
      }
    }

    if (btnFreeze) {
      btnFreeze.setAttribute('aria-pressed', String(state.streamState === 'FROZEN'));
      const freezeIcon = document.getElementById('btnFreezeIcon');
      if (freezeIcon && Icons) {
        const nextGlyph = state.streamState === 'REPLAY' ? 'liveReturn' : state.streamState === 'FROZEN' ? 'play' : 'pause';
        if (freezeIcon.dataset.glyph !== nextGlyph) {
          freezeIcon.dataset.glyph = nextGlyph;
          freezeIcon.replaceChildren(Icons.createSvg(nextGlyph, { size: 13 }));
        }
      }
      const freezeLbl = document.getElementById('btnFreezeLabel');
      const lblTxt = state.streamState === 'REPLAY' ? '返回实时' : state.streamState === 'FROZEN' ? '恢复' : '暂停';
      if (freezeLbl) freezeLbl.textContent = lblTxt;
      else btnFreeze.textContent = `${lblTxt} Space`;
    }

    if (btnExitReplay) {
      btnExitReplay.hidden = state.streamState !== 'REPLAY';
    }
    if (timelineHint) {
      timelineHint.textContent = state.streamState === 'REPLAY'
        ? (state.backendPaused ? 'Esc 回到暂停' : 'Esc 退出回放')
        : '点击或拖动回溯';
    }
  }

  const selfCpuText = s => s.cpuPending ? '—' : cpuPercent(s.selfCpuPct, 2);
  const selfMemoryText = s => ((s.hostPrivateWsMb || 0) + (s.webViewPrivateWsMb || 0)).toFixed(0) + ' MiB';
  function selfSummary(s, includeSample) {
    if (!s) return '正在采集自耗指标...';
    const prefix = includeSample ? '自身 CPU ' : '自身占用：CPU ';
    const duration = includeSample ? ' · 采样 ' + s.sampleDurationMs.toFixed(1) + ' ms' : '';
    return prefix + selfCpuText(s) + ' · 内存 ' + selfMemoryText(s) + duration;
  }

  function selfTooltipFields(s) {
    return [
      ['selfTooltipCpu', '处理器占比', selfCpuText(s)],
      ['selfTooltipHost', '宿主与采集器私有工作集', s.hostPrivateWsMb.toFixed(1) + ' MiB'],
      ['selfTooltipWeb', '界面私有工作集', s.webViewPrivateWsMb.toFixed(0) + ' MiB（' + s.webViewProcessCount + ' 个进程）'],
      ['selfTooltipTime', '采样耗时', s.sampleDurationMs.toFixed(1) + ' ms (P95 ' + s.sampleP95Ms.toFixed(1) + ' ms)'],
      ['selfTooltipHandles', '句柄 / GDI', s.handleCount + ' / ' + s.gdiObjects]
    ];
  }

  function renderSelfReadings(s) {
    setText('selfCpuVal', selfCpuText(s));
    setText('selfTotalMemVal', selfMemoryText(s));
    // Only update existing surfaces. Never reopen a menu or restart its focus.
    if (document.getElementById('selfStreamNote')) setText('selfStreamNote', selfSummary(s, true));
    if (document.getElementById('selfMenuNote')) setText('selfMenuNote', selfSummary(s, false));
    const marker = document.getElementById('selfTooltipCpu');
    if (marker && marker.parentElement.style.display === 'block') {
      for (const [id, , value] of selfTooltipFields(s)) setText(id, value);
    }
  }

  function openStreamStatusPopover(anchorEl) {
    const targetAnchor = anchorEl || document.getElementById('streamStatusPill');
    const wrap = document.createElement('div');
    wrap.style.width = '286px';
    wrap.style.display = 'flex';
    wrap.style.flexDirection = 'column';
    wrap.style.gap = '10px';

    const curMs = clamp(Number(state.settings.sampleIntervalMs) || 1000, 100, 5000);
    const head = document.createElement('div');
    head.style.display = 'flex';
    head.style.alignItems = 'center';
    head.style.justifyContent = 'space-between';
    head.innerHTML = `<strong style="font-size:13px;">采样状态与频率</strong><span class="tag mono">${esc(fmtSampleIntervalLabel(curMs))}</span>`;

    const actionRow = document.createElement('div');
    actionRow.style.display = 'flex';
    actionRow.style.gap = '6px';
    const pauseBtn = document.createElement('button');
    pauseBtn.type = 'button';
    pauseBtn.className = 'tool-btn';
    pauseBtn.style.flex = '1';
    pauseBtn.textContent = state.streamState === 'REPLAY'
      ? '返回实时波形'
      : (state.streamState === 'FROZEN' ? '▶ 恢复实时采集' : '❚❚ 暂停实时采集');
    pauseBtn.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: true });
      toggleFreeze();
    });
    actionRow.appendChild(pauseBtn);

    const pillsLabel = document.createElement('div');
    pillsLabel.style.fontSize = '11.5px';
    pillsLabel.style.color = 'var(--text-muted)';
    pillsLabel.textContent = '快捷刷新间隔';

    const pillsGrid = document.createElement('div');
    pillsGrid.className = 'lx-range-preset__pills';
    SAMPLE_PRESET_MS.forEach(ms => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'lx-range-preset__pill';
      btn.setAttribute('aria-pressed', String(ms === curMs));
      btn.textContent = fmtSampleIntervalLabel(ms);
      btn.addEventListener('click', () => {
        saveSettingsPatch({ sampleIntervalMs: ms });
        Portal.closeAllPopups({ restoreFocus: true });
      });
      pillsGrid.appendChild(btn);
    });

    const note = document.createElement('div');
    note.className = 'portal-menu-info mono';
    note.id = 'selfStreamNote';
    note.textContent = selfSummary(state.snapshot?.self, true);

    const btnMore = document.createElement('button');
    btnMore.type = 'button';
    btnMore.className = 'tool-btn';
    btnMore.textContent = '前往性能设置（支持 0.1–5.0s 微调）';
    btnMore.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: false });
      switchView('settings');
      const control = document.getElementById('rangeSampleInterval');
      control?.scrollIntoView({ block: 'center', behavior: state.reducedMotion ? 'auto' : 'smooth' });
      control?.focus({ preventScroll: true });
    });

    wrap.append(head, actionRow, pillsLabel, pillsGrid, note, btnMore);
    Portal.openPopover({
      anchorEl: targetAnchor,
      triggerEl: targetAnchor,
      toggle: true,
      draggable: true,
      preferY: 'bottom',
      preferX: 'left',
      offset: 8,
      pad: 10,
      ariaLabel: '采样频率与自耗状态',
      content: wrap
    });
  }

  const aboutFolds = new Map();
  function revealAboutFold() {
    if (state.activeView === 'about' && !document.hidden)
      aboutFolds.get(document.activeElement?.id)?.reveal();
  }

  function cancelAboutScroll() {
    for (const fold of aboutFolds.values()) fold.cancelScroll?.();
  }

  // Read the outgoing height *before* cancelling a previous fold, then let
  // the new cards lay out at their natural size for scroll targeting. Only
  // the scrollport changes height; never scale or stretch the retained rows.
  let adapterFold;
  function animateAdapterFold(grid, previousHeight) {
    if (!grid.animate || isReducedMotionEffective() || contrast?.matches) return;
    const height = grid.getBoundingClientRect().height;
    if (Math.abs(height - previousHeight) < 1) return;
    const zoom = grid.currentCSSZoom || 1;
    const overflowY = grid.scrollHeight > grid.clientHeight ? 'auto' : 'hidden';
    adapterFold = grid.animate([previousHeight, height].map(h => ({ height: h / zoom + 'px', overflowY })), {
      duration: height > previousHeight ? 210 : 175,
      easing: 'cubic-bezier(.22,.75,.28,1)'
    });
  }

  // Keep a single, short-lived owner for this scrollport. Native smooth
  // scrolling can commit a queued compositor delta *after* Escape or focus
  // moves to a dialog. Drive only the list position and stop on the same turn.
  let adapterReveal;
  function cancelNetAdapterScroll() {
    adapterReveal?.abort();
    adapterReveal = null;
  }
  function revealAdapter(grid, card) {
    const zoom = grid.currentCSSZoom || 1;
    const rect = card.getBoundingClientRect();
    const top = grid.getBoundingClientRect().top + grid.clientTop * zoom;
    const height = grid.clientHeight * zoom;
    const dy = rect.top < top || rect.height >= height ? rect.top - top :
      Math.max(0, rect.bottom - top - height);
    const from = grid.scrollTop;
    const to = Math.min(grid.scrollHeight - grid.clientHeight, Math.max(0, from + dy / zoom));
    if (Math.abs(to - from) < .5) return;
    const controller = adapterReveal = new AbortController();
    const {signal} = controller;
    for (const type of ['wheel','touchmove','pointerdown','keydown','focusin','focusout','visibilitychange']) {
      document.addEventListener(type, cancelNetAdapterScroll, {capture:true, passive:true, signal});
    }
    window.addEventListener('blur', cancelNetAdapterScroll, {signal});
    const start = performance.now();
    let raf;
    signal.addEventListener('abort', () => cancelAnimationFrame(raf), {once:true});
    function step(now) {
      if (!grid.contains(card) || state.lifecyclePaused) return cancelNetAdapterScroll();
      const t = contrast?.matches || isReducedMotionEffective() ? 1 : Math.min(1, Math.max(0, now - start) / 210);
      grid.scrollTop = from + (to - from) * (1 - (1 - t) ** 3);
      if (t < 1) raf = requestAnimationFrame(step);
      else cancelNetAdapterScroll();
    }
    step(start);
  }

  function switchView(viewName, opts = {}) {
    dismissCompactRail();
    Portal.closeAllPopups({ restoreFocus: false });
    if (state.selectedKey && !opts.skipSave) closeInspectorDrawer(false, true);
    const prevView = state.activeView;
    state.activeView = viewName;

    const mainArea = document.getElementById('mainArea');
    const refocusNav = document.activeElement?.closest('#navRail') ||
      (prevView !== viewName && mainArea.contains(document.activeElement));
    if (prevView !== viewName) {
      window.LixingComponents?.NestedScroll?.cancel();
      if (prevView === 'about') cancelAboutScroll();
      if (prevView === 'network') {
        cancelNetAdapterScroll();
        adapterFold?.cancel();
      }
      // The main scrollport is shared; never carry the last page's offset across.
      mainArea.scrollTop = 0;
    }
    if (mainArea) mainArea.classList.toggle('is-overview', viewName === 'overview');

    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      if (btn.dataset.view === viewName) {
        btn.setAttribute('aria-current', 'page');
        if (refocusNav) btn.focus();
      } else btn.removeAttribute('aria-current');
    });
    document.querySelectorAll('.view-section').forEach(sec => {
      sec.classList.toggle('active', sec.id === `view-${viewName}`);
    });

    if (prevView === 'hardware' && viewName !== 'hardware') {
      gpuCtrl?.reset();
    }
    if (prevView === 'network' && viewName !== 'network') {
      const netBody = document.getElementById('netConnTableBody');
      if (netBody) netBody.replaceChildren();
      netTabStop = null;
      keyedTableRows.delete('netConnTableBody');
      clearHeatBucket('conn');
    }

    if (prevView === 'startup' && viewName !== 'startup') {
      clearServiceRefreshTimers();
      const startupBody = document.getElementById('startupTableBody');
      if (startupBody) startupBody.replaceChildren();
      keyedTableRows.delete('startupTableBody');
      const serviceBody = document.getElementById('serviceTableBody');
      if (serviceBody) serviceBody.replaceChildren();
      keyedTableRows.delete('serviceTableBody');
      state.startupItems = [];
      state.services = [];
    }

    if (viewName !== 'overview') {
      stopOverviewAnimRaf();
    } else {
      markAllCanvasesDirty();
      if (state.snapshot) updateOverviewKpis(state.snapshot, { updateText: true });
      flushVisibleDirtyProcessRows(true);
      wake3D({ sync: true, forceText: true });
    }

    requestAnimationFrame(() => {
      if (state.activeView !== viewName) return;
      const visible = Object.values(tables).filter(ctrl =>
        ctrl?.tableEl?.closest('.view-section.active') && ctrl.tableEl.getClientRects().length);
      visible.forEach(ctrl => ctrl.applyColWidths());
    });

    if (!opts.skipSave) {
      saveWorkspacePatch({ activeView: viewName });
    }
    if (!opts.deferProjection) syncHostViewState();

    const prevSuppressBanner = suppressBannerMotion;
    suppressBannerMotion = true;
    try {
      if (viewName === 'startup') {
        setStartupSubTab(state.startupSubTab, { skipRender: true });
        renderServiceElevationBar();
        renderStartupElevationBar();
        loadStartupAndServices();
      } else if (viewName === 'hardware' && state.snapshot) {
        renderHardwareView(state.snapshot);
      } else if (viewName === 'network' && state.snapshot) {
        renderNetworkView(state.snapshot);
      } else if (viewName === 'governance') {
        renderGovernance();
        if (!opts.skipSave) refreshGovTab();
      } else if (viewName === 'settings') {
        if (state.snapshot) renderSpikesTable(state.snapshot.spikes || []);
        syncSettingsControls();
        refreshAutoStartStatus();
      } else if (viewName === 'about' && state.snapshot) {
        updateAboutDiagnostics(state.snapshot);
      }
    } finally {
      suppressBannerMotion = prevSuppressBanner;
    }
  }

  // ---------- Telemetry Ingestion ----------
  const liveSamples = new window.CoreSpecLiveSamples();
  const applyFastNetRate = window.CoreSpecLiveSamples.applyRate;

  function interruptLiveScopes() {
    diskViz?.interrupt();
    netViz?.interrupt();
    drawerNetwork.interrupt();
  }

  function appendLiveRateSample(snap, source = snap) {
    if (!snap || snap.isReplay || state.streamState !== 'LIVE') return;
    const { disk, network } = snap;
    if (source.disk && diskViz) diskViz.pushSample(disk.totalReadMbSec, disk.totalWriteMbSec,
      disk.rateTimestampMs ?? snap.timestampMs);
    if (source.network && netViz) {
      netViz.pushSample(network.physicalDownMbps, network.physicalUpMbps,
        sumRates(network.loopbackDownMbps, network.loopbackUpMbps), network.rateTimestampMs ?? snap.timestampMs);
    }
  }

  function renderMetricFlow(elOrId, chunks, { showSep = true } = {}) {
    const el = typeof elOrId === 'string' ? (uiRefs[elOrId] || document.getElementById(elOrId)) : elOrId;
    if (!el) return;
    const list = (chunks || []).map(x => String(x || '').trim()).filter(Boolean);
    const sig = (showSep ? '1:' : '0:') + list.join('\u0001');
    if (el._metricFlowSig === sig) return;
    el._metricFlowSig = sig;
    el.classList.add('metric-flow');
    if (!list.length) { el.replaceChildren(); return; }
    const nodes = [];
    list.forEach((chunk, idx) => {
      const span = document.createElement('span');
      span.className = 'metric-chunk';
      span.textContent = chunk;
      if (showSep && idx > 0) {
        const item = document.createElement('span');
        item.className = 'metric-item';
        const sep = document.createElement('span');
        sep.className = 'metric-sep';
        sep.setAttribute('aria-hidden', 'true');
        sep.textContent = ' · ';
        item.append(sep, span);
        nodes.push(item);
      } else {
        if (idx > 0) nodes.push(document.createTextNode(' '));
        nodes.push(span);
      }
    });
    el.replaceChildren(...nodes);
  }

  function formatHealthChunks(reason, titleLabel) {
    let raw = String(reason || '').trim();
    if (!raw) return [];
    const prefix = titleLabel + '（';
    if (raw.startsWith(prefix) && raw.endsWith('）')) {
      raw = raw.slice(prefix.length, -1).trim();
    }
    return raw.split(/\s*[·，,]\s*/).filter(Boolean);
  }

  function renderRailHealth(snap) {
    const title = uiRefs.railHealthTitle;
    if (!title) return;
    const level = snap.healthLevel || (hasCpuTime(snap.cpu) ? 'healthy' : 'unknown');
    const cls = 'health-line health-' + level;
    if (title.className !== cls) title.className = cls;
    const icon = level === 'crit' ? '●' : level === 'warn' ? '▲' : level === 'unknown' ? '◇' : '◆';
    const label = level === 'crit' ? '负载较高' : level === 'warn' ? '压力上升' : level === 'unknown' ? '数据不全' : '运行平稳';
    if (uiRefs.railHealthSym.textContent !== icon) uiRefs.railHealthSym.textContent = icon;
    if (uiRefs.railHealthText.textContent !== label) uiRefs.railHealthText.textContent = label;
    const descEl = document.getElementById('railHealthDesc');
    if (descEl) {
      const reason = snap.healthReason || '';
      if (descEl.title !== reason) descEl.title = reason;
      renderMetricFlow(descEl, formatHealthChunks(reason, label), { showSep: false });
    }
  }

  function onTelemetrySnapshot(snap, pushHistoryCharts = true, opts = {}) {
    if (!snap) return;
    const previous = state.snapshot;
    // Compare full-frame sequences before liveSamples.full merges a newer
    // fast frame. A repaint of the current snapshot isn't a new observation.
    const seq = Number(snap.frameSeq ?? snap.FrameSeq ?? 0);
    if (state.selectedProc && (snap !== previous || opts.incomingFrame) && seq >= state.lastFullFrameSeq)
      observeSelectionEnd(snap);
    // History advances independently of frameSeq and wall time. A late view
    // reply can still supply rows, but must not replace the next delta's base.
    const olderHistory = !snap.isReplay && !previous?.isReplay &&
      Number.isSafeInteger(previous?.timelineVersion) && Number.isSafeInteger(snap.timelineVersion) &&
      snap.timelineVersion >= 0 && snap.timelineVersion < previous.timelineVersion;
    const preserveTimeline = olderHistory || ((opts.timelineUnchanged === true || snap.timelineUnchanged === true)
      && Boolean(previous?.timeline?.length));
    if (snap !== previous) {
      if (seq > state.lastFullFrameSeq) state.lastFullFrameSeq = seq;
      // Force refresh controls painting only. A slow sensor reply must not
      // rewind live meters or add a second chart point for a previous tick.
      if (snap.isReplay || (seq > 0 && !previous?.isReplay && seq <= (previous?.frameSeq ?? 0))) {
        pushHistoryCharts = false;
      }
      snap = liveSamples.full(previous, snap, seq);
      if (olderHistory) {
        snap = { ...snap, timeline: previous.timeline, timelineVersion: previous.timelineVersion, spikes: previous.spikes };
      } else if (preserveTimeline) snap = { ...snap, timeline: previous.timeline };
      state.snapshot = snap;
    }
    const activeSnap = state.snapshot;

    // Retain in-flight readings even if the WebView hides before paint.
    // Visibility restoration must not enqueue the snapshot a second time.
    if (pushHistoryCharts) appendLiveRateSample(activeSnap);
    else if (activeSnap !== previous && !activeSnap.isReplay && state.streamState === 'LIVE') {
      diskViz?.acceptReading(activeSnap.disk);
      netViz?.acceptReading(activeSnap.network);
    }
    if (document.hidden) {
      pendingHiddenFull = true;
      return;
    }

    if (!activeSnap.isReplay && activeSnap.governance) {
      const prev = gov.activeSummary;
      const next = activeSnap.governance;
      gov.activeSummary = next;
      if (state.activeView === 'governance' && prev && (prev.activeRestrainedCount !== next.activeRestrainedCount ||
          prev.totalProBalanceEvents !== next.totalProBalanceEvents || prev.actionLogCount !== next.actionLogCount ||
          prev.performanceModeActive !== next.performanceModeActive || prev.masterEnabled !== next.masterEnabled)) {
        govRead('governance.getState');
      }
    }
    govSummary();
    if (activeSnap.cpu?.cores) canvasDirty.core = true;
    if (activeSnap.memory) canvasDirty.mem = true;
    if (activeSnap.disk) canvasDirty.disk = true;
    if (activeSnap.network) canvasDirty.net = true;
    if (!preserveTimeline || opts.forceTextUpdate || snap.isReplay || !hasInitialTelemetryPainted) {
      canvasDirty.timeline = true;
    }

    if (typeof activeSnap.selfSessionId === 'number' && Number.isFinite(activeSnap.selfSessionId)) {
      state.selfSessionId = activeSnap.selfSessionId;
    }

    if (snap.network) {
      const prevElev = state.isElevated;
      state.isElevated = Boolean(snap.network.isElevated);
      state.perProcessNetStatus = snap.network.perProcessNetStatus || (state.isElevated ? 'paused_tier0' : 'elevation_required');
      state.perProcessNetError = snap.network.perProcessNetError || '';
      if (prevElev !== state.isElevated) {
        updatePrivilegePill();
        govEl('govAdminSkip').hidden = state.isElevated;
        if (state.isElevated) {
          state.elevationInFlight = false;
          state.serviceRecovery = null;
          state.startupRecovery = null;
          state.drawerRecovery = null;
        }
        syncSettingsControls();
        if (state.activeView === 'startup') {
          renderServiceElevationBar();
          renderStartupElevationBar();
        }
      }
    }
    if (typeof snap.suspendedLedgerCount === 'number') {
      updateSuspendedPill(snap.suspendedLedgerCount);
    }

    const brandEl = uiRefs.cpuBrandLabel || document.getElementById('cpuBrandLabel');
    if (brandEl && activeSnap.cpu) {
      const topoStr = activeSnap.cpu.isHeterogeneous
        ? `${activeSnap.cpu.pCoreCount}P+${activeSnap.cpu.eCoreCount}E (${activeSnap.cpu.logicalCores}核)`
        : `${activeSnap.cpu.logicalCores} 逻辑核`;
      const brandName = activeSnap.cpu.brand || state.topology?.cpuBrand;
      const brandTxt = brandName ? `${brandName} · ${topoStr}` : topoStr;
      if (brandEl.textContent !== brandTxt) brandEl.textContent = brandTxt;
      syncCoreClusterButtonsVisibility(activeSnap.cpu.isHeterogeneous);
      updateCoreFilterBadge();
    }

    const nowMs = performance.now();
    const forceText = Boolean(opts.forceTextUpdate || snap.isReplay || !hasInitialTelemetryPainted || state.streamState !== 'LIVE');
    const allowDigitalText = shouldUpdateDigitalText(nowMs, forceText || cpuAvailabilityChanged(previous?.cpu, activeSnap.cpu));
    // The fast tick can arrive just before every process scan. Sharing its
    // clock would indefinitely suppress digits that only the scan supplies.
    const allowFullText = shouldUpdateDigitalText(nowMs, forceText, 'lastFullTextMs');

    if (snap.self && (allowFullText || previous?.self?.cpuPending !== snap.self.cpuPending)) {
      renderSelfReadings(snap.self);
    }

    setText('badgeProcCount', String(snap.totalProcessCount ?? '—'));
    setText('badgeCoreCount', activeSnap.cpu?.logicalCores ? `${activeSnap.cpu.logicalCores}核` : '—');
    const counts = snap.network;
    setText('badgeNetConn', String(counts?.totalConnectionCount ??
      (Number.isFinite(counts?.activeTcpCount) && Number.isFinite(counts?.activeUdpCount)
        ? counts.activeTcpCount + counts.activeUdpCount : '—')));
    setText('badgeSpikes', String((snap.spikes || []).length));

    renderRailHealth(activeSnap);

    updateAboutDiagnostics(activeSnap);

    if (state.activeView === 'overview') {
      updateOverviewKpis(activeSnap, { updateText: allowDigitalText || overviewRatesChanged(previous, activeSnap) });
      wake3D({ sync: !hasInitialTelemetryPainted, forceText: allowDigitalText });
      patchProcessTable(snap, { updateText: allowFullText });
    } else if (state.activeView === 'hardware') {
      renderHardwareView(activeSnap);
    } else if (state.activeView === 'network') {
      renderNetworkView(activeSnap);
    } else if (state.activeView === 'settings') {
      renderSpikesTable(snap.spikes || []);
    }

    if (!hasInitialTelemetryPainted) {
      hasInitialTelemetryPainted = true;
      requestAnimationFrame(() => updateMeterTransitionMs());
    }

    if (state.selectedKey) {
      let updated = (snap.processes || []).find(p => p.key === state.selectedKey && sameProcess(state.selectedProc, p));
      if (state.drawerFromHistory && !govReplay()) {
        const original = state.selectedProc;
        const ct = normalizeCreateTime(original?.createTime);
        const sameInstance = row => ct && row?.pid === original.pid &&
          normalizeCreateTime(row.createTime) === ct &&
          row.rowState !== 'grace_exited' && row.rowState !== 'grace_leaving';
        const live = sameInstance(snap.selectedProcess) ? snap.selectedProcess : updated;
        if (!sameInstance(live) || state.terminatedKeys.has(state.selectedKey)) {
          closeInspectorDrawer(true);
          showToast('最新采样未找到原进程实例，已收起历史详情。', 'info');
          return;
        }
        state.drawerFromHistory = false;
        state.selectedProc = live;
        updateDrawerHeader(live);
        fetchInspectorDetail(live);
        if (state.drawerTab === 'net') syncHostViewState();
        return;
      }
      if ((!updated || updated.rowState === 'grace_exited') && snap.selectedProcess) {
        const sp = snap.selectedProcess;
        const spKey = sp.key || makeProcessKey(sp.pid, sp.createTime);
        if (sameProcess(state.selectedProc, sp)) {
          updated = sp;
          if (spKey && spKey !== state.selectedKey) {
            state.selectedKey = spKey;
          }
        }
      }
      if (snap.isReplay) {
        if (updated) state.selectedProc = updated;
        renderDrawerTabContent();
        return;
      }
      // The full frame may have been projected before inspect confirmed the exit.
      if (state.terminatedKeys.has(state.selectedKey)) return;
      if (updated) {
        const prev = state.selectedProc;
        const graceChanged = (prev?.rowState === 'grace_exited') !== (updated.rowState === 'grace_exited');
        state.selectedProc = updated;
        if (graceChanged || prev?.projectionPending || prev?.name !== updated.name ||
            prev?.riskLevel !== updated.riskLevel || prev?.isCritical !== updated.isCritical ||
            prev?.isSelfOrOwned !== updated.isSelfOrOwned || prev?.iconKey !== updated.iconKey ||
            prev?.isSuspended !== updated.isSuspended || prev?.isEcoMode !== updated.isEcoMode) {
          if (updated.rowState === 'grace_exited') drawerNetwork.retire();
          updateDrawerHeader(updated);
          renderDrawerTabContent();
          // A pinned placeholder can precede an authoritative exit. Stop
          // reading it now, but allow a matching live projection to recover.
          if (graceChanged && state.drawerTab === 'net') syncHostViewState();
        } else {
          const ratesChanged = Boolean(prev?.ratesPending) !== Boolean(updated.ratesPending) ||
            Number.isFinite(prev?.cpuUtilityPct) !== Number.isFinite(updated.cpuUtilityPct);
          patchOpenDrawerLiveNumbers(updated, allowFullText || ratesChanged, activeSnap);
        }
      }
    }
  }

  function onFastTelemetry(fast) {
    if (state.streamState !== 'LIVE' || state.snapshot?.isReplay || state.lifecyclePaused || !fast) return;
    const seq = Number(fast.frameSeq ?? 0);
    if (seq > 0 && seq <= Math.max(state.lastFastFrameSeq, state.lastFullFrameSeq)) return;
    state.lastFastFrameSeq = seq;

    const previous = state.snapshot;
    const activeSnap = liveSamples.fast(state.snapshot || {}, fast, seq);
    state.snapshot = activeSnap;
    appendLiveRateSample(activeSnap, fast);
    const pidRates = activeSnap.network?.perProcessNetStatus === 'active' && fast.pidNetRates;
    if (pidRates && state.selectedKey && applyFastNetRate(state.selectedProc, fast)) {
      window.CoreSpecLiveSamples.applyFocus(activeSnap.network, state.selectedProc, fast);
    }
    if (document.hidden) {
      if (pidRates && typeof pidRates === 'object') {
        for (const entry of rowDomMap.values()) {
          if (applyFastNetRate(entry.tr._lastProc, fast)) entry._dirty = true;
        }
      }
      pendingHiddenFast = true;
      return;
    }

    if (fast.cpu) canvasDirty.core = true;
    if (fast.memory) canvasDirty.mem = true;
    if (fast.disk) canvasDirty.disk = true;
    if (fast.network) canvasDirty.net = true;

    renderRailHealth(activeSnap);

    const nowMs = performance.now();
    const allowDigitalText = shouldUpdateDigitalText(nowMs, cpuAvailabilityChanged(previous?.cpu, activeSnap.cpu));

    if (state.activeView === 'overview') {
      updateOverviewKpis(activeSnap, { updateText: allowDigitalText || overviewRatesChanged(previous, activeSnap) });
      wake3D({ forceText: allowDigitalText });

      // Patch only visible & clean rowDomMap network rates in-place; offscreen rows only update _lastProc & keep _dirty = true
      if (pidRates && typeof pidRates === 'object') {
        const netActive = activeSnap.network?.perProcessNetStatus === 'active';
        const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
        const visNetCols = visCols.filter(c => c.id === 'netTotal' || c.id === 'netDown' || c.id === 'netUp' || c.id === 'netLoopback');
        if (visNetCols.length > 0 && netActive) {
          for (const entry of rowDomMap.values()) {
            const p = entry.tr._lastProc;
            if (!applyFastNetRate(p, fast)) continue;
            const inWin = entry._rowIndex >= procWinStart && entry._rowIndex <= procWinEnd;
            if (inWin && !entry._dirty) {
              for (const col of visNetCols) {
                const td = entry.cells.get(col.id);
                if (td) updateCellContent(col.id, td, p, false, true, true, nowMs, allowDigitalText);
              }
            } else {
              entry._dirty = true;
            }
          }
        }
      }
    } else if (state.activeView === 'hardware') {
      patchHardwareFromFast(activeSnap, allowDigitalText, memoryAvailabilityChanged(previous?.memory, activeSnap.memory));
      if (fast.disk && (state.hwSubTab === 'all' || state.hwSubTab === 'disk') &&
          diskAvailabilityChanged(previous?.disk, activeSnap.disk)) renderVisibleDiskRows(activeSnap);
    } else if (state.activeView === 'network' && fast.network &&
        (networkRatesChanged(previous?.network, activeSnap.network) || adapterAvailabilityChanged(previous?.network, activeSnap.network))) {
      renderNetworkView(activeSnap);
    }

    if (state.selectedKey && state.selectedProc) {
      patchOpenDrawerLiveNumbers(state.selectedProc, allowDigitalText);
    }
  }

  function updateAboutDiagnostics(snap) {
    if (!snap) return;
    if (snap.self) {
      setText('diagSampleStats', `${snap.self.sampleDurationMs.toFixed(1)} ms (P95 ${snap.self.sampleP95Ms.toFixed(1)} ms)`);
      setText('diagIpcStats', `界面占用 ${snap.self.webViewPrivateWsMb.toFixed(0)} MiB (${snap.self.webViewProcessCount} 进程) · 句柄 ${snap.self.handleCount} · GDI ${snap.self.gdiObjects}`);
    }
    if (snap.network) {
      const st = snap.network.perProcessNetStatus;
      const etwTxt = st === 'active'
        ? `运行中 · ${(snap.network.etwEventsPerSec || 0).toFixed(0)} 事件/秒 · 丢失 ${snap.network.etwEventsLost || 0}`
        : (st === 'elevation_required' ? '未开启（需管理员权限）' : (st === 'paused_tier0' ? '后台已休眠' : (snap.network.perProcessNetError || '未启用')));
      setText('diagEtwStats', etwTxt);
      const pausedSuffix = (state.backendPaused || state.streamState === 'FROZEN') ? ' · 采样已暂停' : '';
      setText('diagRuntimeStats', `${snap.network.isElevated ? '管理员权限' : '标准用户权限'} · 采样间隔 ${fmtSampleIntervalLabel(state.settings.sampleIntervalMs)}${pausedSuffix}`);
    }
  }

  function updateOverviewKpis(snap, opts = {}) {
    const updateText = opts.updateText !== false;
    const newer = state.streamState === 'LIVE' && !snap.isReplay
      ? Viz.newerRateTick(snap.timeline, snap.timestampMs) : null;
    const cpu = snap.cpu;
    const mem = snap.memory;
    const disk = snap.disk;
    const net = snap.network;

    if (cpu) {
      const available = hasCpuTime(cpu);
      quantizeMeter(uiRefs.collapsedCpuFill || document.getElementById('collapsedCpuFill'), available ? cpu.timePct / 100 : 0, '_qMeter');
      if (updateText) {
        const time = available ? cpuPercent(cpu.timePct) : '—';
        const utility = '效用 ' + cpuPercent(cpu.utilityPct, 0);
        setText('cpuEquivTag', available && Number.isFinite(cpu.equivCores)
          ? `${cpu.equivCores.toFixed(2)} / ${cpu.logicalCores} 核` : `${cpu.logicalCores} 逻辑核`);
        setText('kpiCpuTime', time);
        const cpuChunks = [utility, `用户 ${cpuPercent(cpu.userPct)}`, `内核 ${cpuPercent(cpu.kernelPurePct)}`, `DPC ${cpuPercent(cpu.dpcPct)}`];
        if (Number.isFinite(cpu.isrPct) && cpu.isrPct >= 0.05) {
          cpuChunks.push(`中断 ${cpuPercent(cpu.isrPct)}`);
        }
        renderMetricFlow('kpiCpuSub', available ? cpuChunks : ['CPU 时间未采集', utility]);
        setText('collapsedCpuVal', time);
      }
    }

    if (mem) {
      setRateMeter(uiRefs.collapsedMemFill || document.getElementById('collapsedMemFill'),
        mem.physicalTotalGb > 0 ? mem.physicalUsedPct : null, memoryRateScale, '_qMeter');
      if (updateText) {
        const physical = mem.physicalTotalGb > 0 && Number.isFinite(mem.physicalUsedPct)
          ? mem.physicalUsedPct.toFixed(1) + '%' : '—';
        setText('kpiMemPhys', physical);
        const isNarrowMem = window.innerWidth <= 1060 || layoutCache.memCardNarrow;
        const commit = mem.commitLimitGb > 0 && Number.isFinite(mem.commitPct) ? mem.commitPct.toFixed(1) + '%' : '—';
        const memSubChunks = [`提交 ${commit}`];
        if (!isNarrowMem && mem.physicalTotalGb > 0 && Number.isFinite(mem.physicalAvailableGb)) {
          memSubChunks.push(`可用 ${mem.physicalAvailableGb.toFixed(1)} GiB`);
        }
        renderMetricFlow('kpiMemSub', memSubChunks);
        setText('kpiMemAvailable', mem.physicalTotalGb > 0 && Number.isFinite(mem.physicalAvailableGb)
          ? mem.physicalAvailableGb.toFixed(1) + ' GiB' : '—');
        setText('kpiMemRemaining', mem.commitLimitGb > 0 && Number.isFinite(mem.commitChargeGb)
          ? Math.max(0, mem.commitLimitGb - mem.commitChargeGb).toFixed(1) + ' GiB' : '—');
        setText('collapsedMemVal', physical);
        const label = `物理内存 ${physical}，虚拟提交 ${commit}。查看内存详情`;
        if (uiRefs.memChamberWrap?.getAttribute('aria-label') !== label)
          uiRefs.memChamberWrap?.setAttribute('aria-label', label);
        const tip = document.getElementById('memoryTipTitle')?.parentElement;
        if (tip?.style.display === 'block') {
          const { html } = memoryTooltip();
          if (tip.innerHTML !== html) {
            tip.innerHTML = html;
            Portal.placeFloatingRect(tip, uiRefs.memChamberWrap.getBoundingClientRect(), { preferY:'bottom' });
          }
        }

        const high = mem.inversionCount > 0 ? ` (${mem.inversionCount})` : '';
        setText('btnFilterInversion', layoutCache.memBtnTight ? '高虚拟提交' : '高虚拟提交' + high);
      }
    }

    if (disk) {
      const diskRate = newer ? sumRates(newer.diskReadMbSec, newer.diskWriteMbSec)
        : sumRates(disk.totalReadMbSec, disk.totalWriteMbSec);
      setRateMeter(uiRefs.collapsedDiskFill, diskRate, logScaleDiskMb, '_qMeter');
      if (updateText || newer) {
        const diskStr = fmtDiskRate(diskRate);
        const effMode = getEffectiveHeaderMode();
        const conciseDiskMini = effMode === 'compact' || layoutCache.diskCardConciseMini;
        const sameDisk = !newer || newer.diskTimestampMs === (disk.rateTimestampMs ?? snap.timestampMs);
        const latency = sameDisk && Number.isFinite(disk.maxLatencyMs) ? disk.maxLatencyMs.toFixed(1) + 'ms' : '—';
        renderMetricFlow('kpiDiskMini', conciseDiskMini ? [diskStr] : [diskStr, latency]);
        setText('collapsedDiskVal', diskStr);
      }
    }

    if (net) {
      const physMbps = newer ? sumRates(newer.netDownMbps, newer.netUpMbps)
        : sumRates(net.physicalDownMbps, net.physicalUpMbps);
      setRateMeter(uiRefs.collapsedNetFill, physMbps, netRateScale, '_qMeter');
      if (updateText || newer) {
        const physStr = fmtNetRateMbps(physMbps, state.settings.netRateUnit);
        const loopStr = fmtNetRateMbps(newer ? newer.netLoopbackMbps : sumRates(net.loopbackDownMbps, net.loopbackUpMbps), state.settings.netRateUnit);
        const effMode = getEffectiveHeaderMode();
        renderMetricFlow('kpiNetMini', effMode === 'compact' ? [physStr] : [physStr, `环回接口 ${loopStr}`]);
        setText('collapsedNetVal', physStr);
      }
    }
  }

  function redrawEventDrivenCanvases(opts = {}) {
    markAllCanvasesDirty();
    wake3D({ sync: Boolean(opts.sync), forceText: opts.updateText !== false });
  }

  // ---------- Main Process Table: 27-Col Keyed DOM Patch ----------
  function buildSparklinePoints(arr) {
    if (!arr || arr.length < 2) return '';
    const maxV = Math.max(10, ...arr);
    const step = 56 / Math.max(1, arr.length - 1);
    const pts = [];
    for (let i = 0; i < arr.length; i++) {
      const x = (i * step).toFixed(1);
      const y = (16 - Math.min(1, (arr[i] || 0) / maxV) * 14).toFixed(1);
      pts.push(`${x},${y}`);
    }
    return pts.join(' ');
  }

  function createCellForColumn(colId) {
    const td = document.createElement('td');
    const colDef = PROCESS_COLUMNS.find(c => c.id === colId);
    if (colDef && colDef.align === 'right') td.className = 'num-col';
    // Preserve the row and identity. Build meters, labels and sparklines
    // on the first visible update (or when auto-fit measures this row).
    if (colId === 'name' || colId === 'pid' || colId === 'ppid') mountProcCell(td, colId);
    else td._deferred = true;
    return td;
  }

  function mountProcCell(td, colId) {
    if (colId === 'name') {
      const wrap = document.createElement('div');
      wrap.className = 'proc-name-cell';
      const dot = document.createElement('span');
      dot.className = 'risk-dot risk-L0';
      const iconSlot = Icons ? Icons.createAppIconSlot({ size: 16, category: 'app', riskLevel: 'L0' }) : null;
      const nameSpan = document.createElement('span');
      nameSpan.className = 'proc-name-main';
      const svcSpan = document.createElement('span');
      svcSpan.className = 'proc-svc-inline';
      svcSpan.hidden = true;
      const badge = document.createElement('span');
      badge.className = 'tag';
      badge.hidden = true;
      const badgeLabel = document.createElement('span');
      badgeLabel.className = 'tag-label';
      badgeLabel.hidden = true;
      const badgeVal = document.createElement('span');
      badgeVal.className = 'tag-val';
      badge.append(badgeLabel, badgeVal);
      if (iconSlot) wrap.append(dot, iconSlot, nameSpan, svcSpan, badge);
      else wrap.append(dot, nameSpan, svcSpan, badge);
      td.appendChild(wrap);
      td._refs = { dot, iconSlot, nameSpan, svcSpan, badge, badgeLabel, badgeVal };
    } else if (colId === 'pid' || colId === 'ppid') {
      td.classList.add('instance-number');
      td.dataset.procTipCol = colId;
    } else if (colId === 'cpuUtil' || colId === 'publisher' || colId === 'services' || colId === 'exePath' || colId === 'netConns') {
      td.dataset.procTipCol = colId;
    } else if (colId === 'spark') {
      const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      svg.setAttribute('class', 'spark-svg');
      svg.setAttribute('viewBox', '0 0 56 18');
      const poly = document.createElementNS('http://www.w3.org/2000/svg', 'polyline');
      poly.setAttribute('fill', 'none');
      poly.setAttribute('stroke', 'var(--accent)');
      poly.setAttribute('stroke-width', '1.6');
      svg.appendChild(poly);
      td.appendChild(svg);
      td._refs = { poly };
    } else if (colId === 'status' || colId === 'risk') {
      const tag = document.createElement('span');
      tag.className = 'tag';
      td.appendChild(tag);
      td._refs = { tag };
    } else if (colId === 'cpu') {
      const m = createMeterCellDom({ fillColor: 'var(--viz-cpu-p)' });
      td.appendChild(m.cell);
      td._refs = m;
    } else if (colId === 'mem') {
      const m = createMeterCellDom({ fillColor: 'var(--viz-mem-phys)' });
      td.appendChild(m.cell);
      td._refs = m;
    } else if (colId === 'commit') {
      const m = createMeterCellDom({
        dual: true,
        fillColor: 'var(--viz-mem-phys)',
        secColor: 'var(--viz-mem-commit)'
      });
      td.appendChild(m.cell);
      td._refs = m;
    } else if (colId === 'disk' || colId === 'ioRead' || colId === 'ioWrite') {
      const m = createMeterCellDom({
        iconHtml: colId === 'disk' ? null : METER_SVG_DISK,
        dirArrow: colId === 'disk',
        dual: colId === 'disk',
        fillColor: colId === 'ioWrite' ? 'var(--viz-disk-write)' : 'var(--viz-disk-read)',
        secColor: colId === 'disk' ? 'var(--viz-disk-write)' : undefined
      });
      td.appendChild(m.cell);
      td._refs = m;
    } else if (colId === 'netTotal' || colId === 'netDown' || colId === 'netUp' || colId === 'netLoopback') {
      const col = colId === 'netUp' ? 'var(--viz-net-up)' : (colId === 'netLoopback' ? 'var(--viz-net-loopback)' : 'var(--viz-net-down)');
      const m = createMeterCellDom({
        iconHtml: colId === 'netTotal' ? null : METER_SVG_NET,
        dirArrow: colId === 'netTotal',
        dual: colId === 'netTotal',
        fillColor: col,
        secColor: colId === 'netTotal' ? 'var(--viz-net-up)' : undefined
      });
      td.appendChild(m.cell);
      td._refs = m;
    }
    if (td._refs?.textEl) {
      td.classList.add('proc-meter');
      if (td._refs.dirEl || td._refs.iconEl) td.classList.add('proc-rate');
      td._refs.textEl.dataset.procTipCol = colId;
    }
  }

  function createProcessRow(p) {
    const tr = document.createElement('tr');
    tr.tabIndex = -1;
    tr.dataset.key = p.key;
    const cells = new Map();
    const fillerTd = document.createElement('td');
    fillerTd.className = 'col-filler';
    fillerTd.setAttribute('aria-hidden', 'true');
    tr.appendChild(fillerTd);

    const entry = {
      tr,
      cells,
      fillerTd,
      _dirty: true,
      _rowIndex: -1,
      _sel: false,
      _susp: false,
      _leaving: false,
      _exited: false
    };
    syncRowVisibleColumns(entry);
    return entry;
  }

  const PROC_TIP_NAME = {
    getContent: (el) => el.closest('tr')?._lastProc?.name || '',
    shouldShow: Portal.isElementTruncated,
    preferY: 'bottom',
    delayMs: 500
  };
  const PROC_TIP_SVC = {
    getContent: (el) => el.closest('tr')?._lastProc?.servicesSummary || '',
    shouldShow: Portal.isElementTruncated,
    preferY: 'bottom',
    delayMs: 500
  };
  const utilityExplanation = '估算效用 = 进程 CPU 时间占比 ×（整机效用率 ÷ 整机 CPU 时间占比）。系数限制在 0.5–2，结果最高 100%。整机 CPU 时间占比不超过 1% 或缺少读数时不估算。';
  const PROC_TIP_UTILITY = {
    getContent: () => utilityExplanation,
    preferY: 'bottom',
    delayMs: 500
  };
  const PROC_TIP_CELL = {
    getContent: (el) => (el.textContent && el.textContent !== '-' ? el.textContent : ''),
    shouldShow: Portal.isElementTruncated,
    preferY: 'bottom',
    delayMs: 500
  };

  function findProcTooltipTarget(node) {
    if (!node || node.nodeType !== 1) return null;
    return node.closest?.('.proc-name-main, .proc-svc-inline, [data-proc-tip-col]') || null;
  }

  function getProcTooltipSpec(target) {
    if (target.classList.contains('proc-name-main')) return PROC_TIP_NAME;
    if (target.classList.contains('proc-svc-inline')) return PROC_TIP_SVC;
    return target.dataset.procTipCol === 'cpuUtil' ? PROC_TIP_UTILITY : PROC_TIP_CELL;
  }

  let processTabStop;
  let netTabStop = null;

  function setConnectionTabStop(row) {
    if (netTabStop === row) return;
    if (netTabStop?.hasAttribute('tabindex')) netTabStop.tabIndex = -1;
    netTabStop = row;
    if (row) row.tabIndex = 0;
  }

  function setProcessTabStop(row) {
    if (row === processTabStop) return;
    if (processTabStop) processTabStop.tabIndex = -1;
    if (row) row.tabIndex = 0;
    processTabStop = row;
  }

  function processRowInView(row) {
    const rect = row.getBoundingClientRect();
    const scroll = uiRefs.procTableScroll;
    return rect.top >= row.closest('table').tHead.querySelector('th').getBoundingClientRect().bottom - 1 &&
      rect.bottom <= scroll.getBoundingClientRect().top + (scroll.clientTop + scroll.clientHeight) * (scroll.currentCSSZoom || 1) + 1;
  }

  function revealProcessRow(row) {
    visibleKeyAtScroll = row.dataset.key;
    row.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    flushVisibleDirtyProcessRows(true);
  }

  function focusProcessRow(row) {
    if (!row) return;
    setProcessTabStop(row);
    enterHoverLock();
    row.focus({ preventScroll: true });
    revealProcessRow(row);
  }

  function restoreProcessRow(row) {
    if (state.activeView !== 'overview') return;
    if (row?.parentNode === uiRefs.procTableBody && !uiRefs.procTableBody.inert) {
      setProcessTabStop(row);
      row.focus({ preventScroll: true });
      if (row.matches(':focus-visible')) {
        enterHoverLock();
        revealProcessRow(row);
      } else if (!uiRefs.procTableScroll.matches(':hover')) {
        scheduleHoverUnlock();
      }
    } else {
      document.getElementById('procSearch').focus({ preventScroll: true });
    }
  }

  function updateRowLocator(pointerRow) {
    const locator = uiRefs.procRowLocator;
    const body = uiRefs.procTableBody;
    const focused = body.contains(document.activeElement) && document.activeElement.closest('tr[data-key]');
    const row = focused || (pointerRow && uiRefs.procTableScroll.scrollLeft > 0 ? pointerRow : null);
    const p = row?._lastProc;
    if (locator.hidden === !p && locator.dataset.key === (row?.dataset?.key || '')) return;
    const wasHidden = locator.hidden;
    locator.hidden = !p;
    locator.dataset.key = p ? row.dataset.key : '';
    locator.firstElementChild.textContent = p ? 'PID ' + p.pid : '';
    locator.lastElementChild.textContent = p?.name || '';
    if (wasHidden && !locator.hidden) triggerOneShotClass(locator, 'chip-arrive', 180);
  }

  function bindProcessTableDelegation() {
    const procTbody = uiRefs.procTableBody || document.getElementById('procTableBody');
    if (!procTbody || procTbody._delegatedBound) return;
    procTbody._delegatedBound = true;
    let activeProcTipEl = null;
    applyTruncatedTooltip(uiRefs.procFooterSummary);
    applyTruncatedTooltip(uiRefs.procRowLocator.lastElementChild);

    const search = document.getElementById('procSearch');
    search.addEventListener('blur', () => { processFilter.focusFirst = false; });
    search.addEventListener('keydown', e => {
      if (e.isComposing || e.keyCode === 229 || e.key !== 'ArrowDown' || e.altKey || e.metaKey || e.ctrlKey) return;
      e.preventDefault();
      if (processFilter.pending) {
        processFilter.focusFirst = true;
        if (!processFilter.inFlight) flushProcessFilter();
        return;
      }
      focusProcessRow(procTbody.rows[0]);
    });
    procTbody.addEventListener('keydown', e => {
      const row = e.target;
      if (!row.matches('tr[data-key]') || e.altKey || e.metaKey || e.ctrlKey || e.isComposing) return;
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        if (!e.repeat) {
          revealProcessRow(row);
          row.click();
        }
        return;
      }
      const last = procTbody.rows.length - 1;
      const at = row.sectionRowIndex;
      let to;
      switch (e.key) {
        case 'ArrowUp':
          if (at === 0) { e.preventDefault(); search.focus({ preventScroll: true }); return; }
          to = at - 1;
          break;
        case 'ArrowDown': to = at + 1; break;
        case 'Home': to = 0; break;
        case 'End': to = last; break;
        case 'PageUp': case 'PageDown': {
          const page = Math.max(1, Math.floor(uiRefs.procTableScroll.clientHeight / Math.max(1, row.offsetHeight)) - 1);
          to = at + (e.key === 'PageUp' ? -page : page);
          break;
        }
        default: return;
      }
      e.preventDefault();
      focusProcessRow(procTbody.rows[clamp(to, 0, last)]);
    });
    procTbody.addEventListener('focusout', e => {
      if (!procTbody.contains(e.relatedTarget) && !procTbody.matches(':hover')) scheduleHoverUnlock();
    });

    procTbody.addEventListener('pointerdown', e => {
      if (e.isPrimary && e.target.closest('tr[data-key]')) enterHoverLock();
    });
    procTbody.addEventListener('click', (e) => {
      const tr = e.target?.closest?.('tr');
      if (!tr || !procTbody.contains(tr)) return;
      const key = tr.dataset.key;
      if (!key) return;
      const current = (state.snapshot?.processes || []).find(x => x.key === key) || tr._lastProc;
      if (!current) return;
      if (current.rowState === 'grace_exited') {
        showToast(`进程「${current.name}」已退出，仅作悬停锁定期间展示。`, 'warn');
        return;
      }
      openInspectorDrawer(current, tr);
    });

    procTbody.addEventListener('contextmenu', (e) => {
      const tr = e.target?.closest?.('tr');
      if (!tr || !procTbody.contains(tr)) return;
      e.preventDefault();
      e.stopPropagation();
      const key = tr.dataset.key;
      if (!key) return;
      const current = (state.snapshot?.processes || []).find(x => x.key === key) || tr._lastProc;
      if (!current) return;
      procMenu(e, tr, current);
    });

    procTbody.addEventListener('pointerover', (e) => {
      if (uiRefs.procTableScroll.scrollLeft > 0) updateRowLocator(e.target.closest('tr[data-key]'));
      const target = findProcTooltipTarget(e.target);
      if (!target) {
        if (activeProcTipEl) {
          Portal.cancelTooltip(activeProcTipEl);
          activeProcTipEl = null;
        }
        return;
      }
      if (target === activeProcTipEl && e.relatedTarget && target.contains(e.relatedTarget)) return;
      if (activeProcTipEl && activeProcTipEl !== target) {
        Portal.cancelTooltip(activeProcTipEl);
      }
      activeProcTipEl = target;
      Portal.triggerTooltip(target, getProcTooltipSpec(target), e.clientX, e.clientY);
    });

    procTbody.addEventListener('pointerout', (e) => {
      if (!procTbody.contains(e.relatedTarget)) updateRowLocator(null);
      if (!activeProcTipEl) return;
      const nextTarget = findProcTooltipTarget(e.relatedTarget);
      if (nextTarget === activeProcTipEl) return;
      if (e.relatedTarget && activeProcTipEl.contains(e.relatedTarget)) return;
      Portal.cancelTooltip(activeProcTipEl);
      activeProcTipEl = null;
    });

    procTbody.addEventListener('focusin', (e) => {
      // Tab can enter directly from a column header, bypassing the arrow
      // handler. Do not interpret pointer focus or a reinsert as navigation.
      if (e.relatedTarget && !procTbody.contains(e.relatedTarget) && state.orderState !== 'HOVER_LOCKED' &&
          e.target.matches('tr[data-key]:focus-visible')) {
        setProcessTabStop(e.target);
        enterHoverLock();
        revealProcessRow(e.target);
      }
      updateRowLocator(null);
      const target = findProcTooltipTarget(e.target);
      if (!target || !target.matches?.(':focus-visible')) return;
      activeProcTipEl = target;
      const r = target.getBoundingClientRect();
      Portal.triggerTooltip(target, getProcTooltipSpec(target), r.left + r.width / 2, r.bottom);
    });

    procTbody.addEventListener('focusout', (e) => {
      updateRowLocator(procTbody.querySelector('tr[data-key]:hover'));
      const target = findProcTooltipTarget(e.target);
      if (target && (!e.relatedTarget || !target.contains(e.relatedTarget))) {
        Portal.cancelTooltip(target);
        if (activeProcTipEl === target) activeProcTipEl = null;
      }
    });
  }

  function syncRowVisibleColumns(entry) {
    const { tr, cells, fillerTd } = entry;
    const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
    const visSet = new Set(visCols.map(c => c.id));

    for (const [id, td] of cells.entries()) {
      if (!visSet.has(id)) {
        if (td.parentNode === tr) tr.removeChild(td);
        cells.delete(id);
      }
    }

    if (fillerTd.parentNode !== tr || tr.lastElementChild !== fillerTd) {
      tr.appendChild(fillerTd);
    }

    for (const col of visCols) {
      let td = cells.get(col.id);
      if (!td) {
        td = createCellForColumn(col.id);
        cells.set(col.id, td);
      }
      tr.insertBefore(td, fillerTd);
    }
  }

  function setStyleColor(el, color) {
    if (el._cachedColor !== color) {
      el._cachedColor = color;
      el.style.color = color;
    }
  }

  function setStyleOpacity(el, opacity) {
    if (el._cachedOpacity !== opacity) {
      el._cachedOpacity = opacity;
      el.style.opacity = opacity;
    }
  }

  function setElHidden(el, hidden) {
    if (el && el.hidden !== hidden) el.hidden = hidden;
  }

  function setElClassName(el, cls) {
    if (el && el.className !== cls) el.className = cls;
  }

  // Hide the fills immediately, including any transform still in transition.
  // Keep the track in layout so missing rates never move a row under the pointer.
  function clearProcessRateCell(td) {
    const { textEl, fill, fillSec, iconEl, dirEl, glyphEl } = td._refs;
    setStyleColor(td, '');
    applyHeatAttrAndGlyph(td, glyphEl, 0);
    setElHidden(fill, true);
    setElHidden(fillSec, true);
    quantizeProcessMeter(fill, 0, '_qFill');
    if (fillSec) quantizeProcessMeter(fillSec, 0, '_qSec');
    setElHidden(iconEl, true);
    setElHidden(dirEl, true);
    if (dirEl?.textContent) dirEl.textContent = '';
    if (textEl.textContent !== '—') textEl.textContent = '—';
    td._hasTextInit = false; // First measured value bypasses the text throttle.
  }

  function updateCellContent(colId, td, p, isReplay, netActive, replayNetRecorded, nowMs = performance.now(), allowText = true) {
    if (td._deferred) {
      mountProcCell(td, colId);
      td._deferred = false;
      allowText = true;
    }
    if (isReplay && REPLAY_UNSUPPORTED_COLS.has(colId)) {
      if (colId === 'ruleBadge') td.removeAttribute('title');
      applyHeatAttrAndGlyph(td, td._refs?.glyphEl, 0);
      if (colId === 'status' || colId === 'risk') {
        setElClassName(td._refs.tag, 'tag');
        if (td._refs.tag.textContent !== '-') td._refs.tag.textContent = '-';
      } else if (td._refs?.textEl) {
        if (td._refs.textEl.textContent !== '-') td._refs.textEl.textContent = '-';
        setStyleColor(td, 'var(--text-muted)');
        quantizeProcessMeter(td._refs.fill, 0, '_qFill');
        if (td._refs.fillSec) quantizeProcessMeter(td._refs.fillSec, 0, '_qSec');
      } else {
        if (td.textContent !== '-') td.textContent = '-';
        setStyleColor(td, 'var(--text-muted)');
      }
      return;
    }

    const shouldWriteText = allowText || !td._hasTextInit;
    td._hasTextInit = true;

    switch (colId) {
      case 'name': {
        const { dot, iconSlot, nameSpan, svcSpan, badge, badgeLabel, badgeVal } = td._refs;
        setElClassName(dot, `risk-dot risk-${p.riskLevel || 'L0'}`);
        if (iconSlot && Icons) {
          Icons.updateAppIconSlot(iconSlot, {
            category: p.category || 'app',
            name: p.name || '',
            riskLevel: p.riskLevel || 'L0',
            iconKey: p.iconKey || null
          });
        }
        if (nameSpan.textContent !== p.name) nameSpan.textContent = p.name;

        if (p.servicesSummary) {
          const svcTxt = `· ${p.servicesSummary}`;
          if (svcSpan.textContent !== svcTxt) svcSpan.textContent = svcTxt;
          setElHidden(svcSpan, false);
        } else {
          setElHidden(svcSpan, true);
        }

        if (p.rowState === 'grace_exited') {
          setElHidden(badge, false);
          setElClassName(badge, 'tag warn');
          setElHidden(badgeLabel, true);
          if (badgeLabel.textContent !== '') badgeLabel.textContent = '';
          if (badgeVal.textContent !== '已退出') badgeVal.textContent = '已退出';
          if (badge.hasAttribute('title')) badge.removeAttribute('title');
        } else if (p.rowState === 'grace_leaving') {
          setElHidden(badge, false);
          setElClassName(badge, 'tag');
          setElHidden(badgeLabel, true);
          if (badgeLabel.textContent !== '') badgeLabel.textContent = '';
          if (badgeVal.textContent !== '静默') badgeVal.textContent = '静默';
          if (badge.hasAttribute('title')) badge.removeAttribute('title');
        } else if (p.isSuspended) {
          setElHidden(badge, false);
          setElClassName(badge, 'tag info');
          setElHidden(badgeLabel, true);
          if (badgeLabel.textContent !== '') badgeLabel.textContent = '';
          if (badgeVal.textContent !== '已挂起') badgeVal.textContent = '已挂起';
          if (badge.hasAttribute('title')) badge.removeAttribute('title');
        } else if (p.isCommitInversion) {
          const ratioTxt = Number.isFinite(p.commitRatio) ? fmtCommitRatio(p.commitRatio, 1) : '未驻留';
          const fullTitle = Number.isFinite(p.commitRatio) ? `高提交 ${ratioTxt}` : '高提交 · 私有工作集为零，无法计算倍率';
          setElHidden(badge, false);
          setElClassName(badge, 'tag warn');
          setElHidden(badgeLabel, false);
          if (badgeLabel.textContent !== '高提交 ') badgeLabel.textContent = '高提交 ';
          if (badgeVal.textContent !== ratioTxt) badgeVal.textContent = ratioTxt;
          if (badge.title !== fullTitle) badge.title = fullTitle;
        } else {
          setElHidden(badge, true);
          setElHidden(badgeLabel, true);
          if (badgeLabel.textContent !== '') badgeLabel.textContent = '';
          if (badgeVal.textContent !== '') badgeVal.textContent = '';
          if (badge.hasAttribute('title')) badge.removeAttribute('title');
        }
        break;
      }
      case 'pid':
        if (td.textContent !== String(p.pid)) td.textContent = String(p.pid);
        break;
      case 'ppid':
        if (td.textContent !== String(p.parentPid || '-')) td.textContent = String(p.parentPid || '-');
        break;
      case 'cpu': {
        if (p.ratesPending) { clearProcessRateCell(td); break; }
        setElHidden(td._refs.fill, false);
        const pct = p.cpuPct || 0;
        const heat = evalCellHeat('proc', p.key, 'cpu', 'cpu', pct, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        quantizeProcessMeter(td._refs.fill, pct / 100, '_qFill');
        if (shouldWriteText) {
          const txt = `${pct.toFixed(1)}% (${(p.equivCores || 0).toFixed(1)}核)`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
        }
        break;
      }
      case 'cpuUtil': {
        const valid = !p.ratesPending && Number.isFinite(p.cpuUtilityPct);
        if (shouldWriteText || td._hasUtility !== valid) {
          td._hasUtility = valid;
          const txt = valid ? cpuPercent(p.cpuUtilityPct) : '—';
          if (td.textContent !== txt) td.textContent = txt;
        }
        break;
      }
      case 'spark': {
        const pts = p.ratesPending ? '' : buildSparklinePoints(p.cpuHist);
        if (td._cachedPoints !== pts) {
          td._cachedPoints = pts;
          td._refs.poly.setAttribute('points', pts);
        }
        break;
      }
      case 'mem': {
        const wsMb = p.privateWsMb || 0;
        const hostMb = Math.max(1024, (state.snapshot?.memory?.physicalTotalGb || 16) * 1024);
        const memRule = {
          t1: Math.max(hostMb * 0.08, 1536),
          t2: Math.max(hostMb * 0.15, 4096),
          t3: Math.max(hostMb * 0.30, 12288)
        };
        const heat = evalCellHeat('proc', p.key, 'mem', memRule, wsMb, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        const rawRatio = clamp(wsMb / hostMb, 0, 1);
        const barRatio = hostMb >= 32768 ? Math.sqrt(rawRatio) : Math.min(1, wsMb / Math.min(hostMb, 8192));
        quantizeProcessMeter(td._refs.fill, barRatio, '_qFill');
        if (shouldWriteText) {
          const txt = fmtMb(wsMb);
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
        }
        break;
      }
      case 'workingSet': {
        if (shouldWriteText) {
          const txt = fmtMb(p.workingSetMb);
          if (td.textContent !== txt) td.textContent = txt;
        }
        break;
      }
      case 'commit': {
        const wsRatio = clamp(Math.log10(1 + (p.privateWsMb || 0) / 64) / 2.6, 0, 1);
        const comRatio = clamp(Math.log10(1 + (p.commitMb || 0) / 64) / 2.6, 0, 1);
        const heat = evalCommitInversionHeat('proc', p.key, 'commitRatio', p.commitRatio, p.commitMb || 0, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        quantizeProcessMeter(td._refs.fill, wsRatio, '_qFill');
        quantizeProcessMeter(td._refs.fillSec, Math.max(wsRatio, comRatio), '_qSec');
        if (shouldWriteText) {
          const txt = fmtMb(p.commitMb);
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
        }
        break;
      }
      case 'commitRatio': {
        const txt = fmtCommitRatio(p.commitRatio);
        if (td.textContent !== txt) td.textContent = txt;
        setStyleColor(td, p.isCommitInversion ? 'var(--warning)' : '');
        break;
      }
      case 'disk':
      case 'ioRead':
      case 'ioWrite': {
        if (p.ratesPending) { clearProcessRateCell(td); break; }
        setElHidden(td._refs.fill, false);
        setElHidden(td._refs.fillSec, false);
        const rRate = p.ioReadMbSec || 0;
        const wRate = p.ioWriteMbSec || 0;
        const rate = colId === 'ioRead' ? rRate : (colId === 'ioWrite' ? wRate : (rRate + wRate));
        const heat = evalCellHeat('proc', p.key, colId, 'disk', rate, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        const totScale = logScaleDiskMb(rate);
        if (colId === 'disk' && td._refs.fillSec) {
          const rShare = rate > 0.001 ? (rRate / rate) : 0;
          quantizeProcessMeter(td._refs.fill, totScale * rShare, '_qFill');
          quantizeProcessMeter(td._refs.fillSec, totScale, '_qSec');
        } else {
          quantizeProcessMeter(td._refs.fill, totScale, '_qFill');
        }
        setElHidden(td._refs.iconEl, rate < 0.05);
        if (td._refs.dirEl) {
          let arrow = '';
          if (rate >= 0.05) {
            arrow = wRate > rRate * 1.5 && wRate >= 0.05 ? '↗' : (rRate > wRate * 1.5 && rRate >= 0.05 ? '↘' : '⇅');
          }
          if (td._refs.dirEl.textContent !== arrow) td._refs.dirEl.textContent = arrow;
          setElHidden(td._refs.dirEl, !arrow);
        }
        if (shouldWriteText) {
          const txt = fmtDiskRate(rate);
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
        }
        setStyleColor(td, (rate < 0.05 && heat === 0) ? 'var(--text-muted)' : '');
        break;
      }
      case 'netTotal':
      case 'netDown':
      case 'netUp':
      case 'netLoopback': {
        const recorded = isReplay ? replayNetRecorded : netActive;
        const canShowRate = recorded && normalizeCreateTime(p.createTime);
        if (!canShowRate) {
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
          quantizeProcessMeter(td._refs.fill, 0, '_qFill');
          if (td._refs.fillSec) quantizeProcessMeter(td._refs.fillSec, 0, '_qSec');
          setElHidden(td._refs.iconEl, true);
          setElHidden(td._refs.dirEl, true);
          const fallbackTxt = isReplay && !recorded ? '未记录' : '—';
          if (td._refs.textEl.textContent !== fallbackTxt) td._refs.textEl.textContent = fallbackTxt;
          const hint = recorded ? '采样未确认进程身份' : isReplay ? '该时刻没有记录单进程网速'
            : state.isElevated ? '采集暂不可用，详见网络活动' : '标准权限不显示单进程网速，请点击底栏切换管理员';
          if (td.title !== hint) td.title = hint;
          setStyleColor(td, 'var(--text-muted)');
          setStyleOpacity(td, '1');
        } else {
          if (td.hasAttribute('title')) td.removeAttribute('title');
          const dVal = p.netDownBytesSec || 0;
          const uVal = p.netUpBytesSec || 0;
          const val = colId === 'netDown' ? dVal
            : (colId === 'netUp' ? uVal
              : (colId === 'netLoopback' ? (p.netLoopbackBytesSec || 0) : (p.netTotalBytesSec || 0)));
          const mbSec = val / 1_000_000;
          const heat = evalCellHeat('proc', p.key, colId, 'netRate', mbSec, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          const totScale = logScaleNetBytes(val);
          if (colId === 'netTotal' && td._refs.fillSec) {
            const du = dVal + uVal;
            const dShare = du > 0 ? (dVal / du) : 0;
            quantizeProcessMeter(td._refs.fill, totScale * dShare, '_qFill');
            quantizeProcessMeter(td._refs.fillSec, totScale, '_qSec');
          } else {
            quantizeProcessMeter(td._refs.fill, totScale, '_qFill');
          }
          setElHidden(td._refs.iconEl, val < 1000);
          if (td._refs.dirEl) {
            let arrow = '';
            if (val >= 1000) {
              arrow = dVal > uVal * 1.5 && dVal >= 1000 ? '↓' : (uVal > dVal * 1.5 && uVal >= 1000 ? '↑' : '⇅');
            }
            if (td._refs.dirEl.textContent !== arrow) td._refs.dirEl.textContent = arrow;
            setElHidden(td._refs.dirEl, !arrow);
          }
          if (shouldWriteText) {
            const txt = fmtNetRateBytes(val, state.settings.netRateUnit);
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          setStyleColor(td, (val < 1000 && heat === 0) ? 'var(--text-muted)' : '');
          setStyleOpacity(td, '');
        }
        break;
      }
      case 'netConns': {
        let txt = '-';
        if (p.activeConnections > 0) {
          const domLbl = NET_DOMAIN_SHORT_LABELS[p.primaryNetDomain] || NET_DOMAIN_LABELS[p.primaryNetDomain] || p.primaryNetDomain || '';
          const parts = [String(p.activeConnections)];
          if (domLbl) parts.push(`· ${domLbl}`);
          if (p.portsSummary) parts.push(p.portsSummary);
          txt = parts.join(' ');
        }
        if (td.textContent !== txt) td.textContent = txt;
        setStyleColor(td, p.activeConnections > 0 ? '' : 'var(--text-muted)');
        break;
      }
      case 'threads': {
        const thHeat = evalCellHeat('proc', p.key, 'threads', 'threads', p.threads || 0, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, null, thHeat);
        if (td.textContent !== String(p.threads || 0)) td.textContent = String(p.threads || 0);
        break;
      }
      case 'handles': {
        const hHeat = evalCellHeat('proc', p.key, 'handles', 'handles', p.handles || 0, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, null, hHeat);
        if (td.textContent !== String(p.handles || 0)) td.textContent = String(p.handles || 0);
        break;
      }
      case 'status': {
        const tag = td._refs.tag;
        let cls, txt;
        if (p.rowState === 'grace_exited') {
          cls = 'tag warn'; txt = '已退出';
        } else if (p.rowState === 'grace_leaving') {
          cls = 'tag'; txt = '静默';
        } else if (p.isSuspended) {
          cls = 'tag info'; txt = '已挂起';
        } else if (p.isEcoMode) {
          cls = 'tag ok'; txt = '效率模式';
        } else {
          cls = 'tag'; txt = '运行中';
        }
        setElClassName(tag, cls);
        if (tag.textContent !== txt) tag.textContent = txt;
        break;
      }
      case 'risk': {
        const tag = td._refs.tag;
        const lv = p.riskLevel || 'L0';
        const lbl = lv === 'L3' ? '● 核心保护' : (lv === 'L2' ? '▲ 系统服务' : (lv === 'L1' ? '■ 桌面外壳' : '◆ 普通应用'));
        const cls = `tag ${lv === 'L3' ? 'danger' : (lv === 'L2' ? 'warn' : (lv === 'L1' ? 'info' : 'ok'))}`;
        setElClassName(tag, cls);
        if (tag.textContent !== lbl) tag.textContent = lbl;
        break;
      }
      case 'priority': {
        const bp = p.basePriority;
        const lbl = bp == null ? '—' : bp >= 13 ? '高' : (bp >= 10 ? '高于标准' : (bp <= 4 ? '低' : (bp <= 6 ? '低于标准' : '标准')));
        if (td.textContent !== lbl) td.textContent = lbl;
        break;
      }
      case 'startTime': {
        const txt = fmtFileTime(p.createTime);
        if (td.textContent !== txt) td.textContent = txt;
        break;
      }
      case 'ruleBadge': {
        const OBS = window.CoreSpecGovObservation;
        const entries = matchingRuleEntries(p).filter(e => e.stateTag !== 'overridden');
        const rulesById = new Map(
          ['Rule', 'Limiter', 'Watchdog'].flatMap(k => governanceRules(k).map(r => [String(r.id).toLowerCase(), r]))
        );
        const displayLabels = entries.map(e => {
          const ruleObj = rulesById.get(String(e.ruleId || e.id || '').toLowerCase());
          const note = (e.note || ruleObj?.note || '').trim();
          return note || (OBS?.formatRuleTitle ? OBS.formatRuleTitle(ruleObj || e, e.label) : e.label);
        });
        const label = displayLabels.join(' / ');
        const fullTitle = entries.map(e => {
          const ruleObj = rulesById.get(String(e.ruleId || e.id || '').toLowerCase());
          const note = (e.note || ruleObj?.note || '').trim();
          return note ? `${note} · ${e.label}` : e.label;
        }).join(' / ');
        if (td.textContent !== (label || '-')) td.textContent = label || '-';
        if (td.title !== fullTitle) td.title = fullTitle;
        setStyleColor(td, label ? 'var(--accent)' : 'var(--text-muted)');
        break;
      }
      case 'publisher': {
        const txt = p.publisher || '-';
        if (td.textContent !== txt) td.textContent = txt;
        setStyleColor(td, p.publisher ? '' : 'var(--text-muted)');
        break;
      }
      case 'services': {
        const txt = p.servicesSummary || '-';
        if (td.textContent !== txt) td.textContent = txt;
        setStyleColor(td, p.servicesSummary ? '' : 'var(--text-muted)');
        break;
      }
      case 'exePath': {
        const txt = p.exePath || '-';
        if (td.textContent !== txt) td.textContent = txt;
        setStyleColor(td, p.exePath ? '' : 'var(--text-muted)');
        break;
      }
      default:
        break;
    }
  }

  function updateProcessRowContent(entry, p, visCols, isReplay, netActive, replayNetRecorded, nowMs, allowText) {
    const { tr, cells } = entry;
    tr._lastProc = p;
    const isSel = state.selectedKey === p.key;
    const isSusp = Boolean(p.isSuspended);
    const isLeaving = p.rowState === 'grace_leaving';
    const isExited = p.rowState === 'grace_exited';

    if (entry._sel !== isSel) { entry._sel = isSel; tr.classList.toggle('selected', isSel); }
    if (entry._susp !== isSusp) { entry._susp = isSusp; tr.classList.toggle('suspended-row', isSusp); }
    if (entry._leaving !== isLeaving) { entry._leaving = isLeaving; tr.classList.toggle('row-grace-leaving', isLeaving); }
    if (entry._exited !== isExited) { entry._exited = isExited; tr.classList.toggle('row-grace-exited', isExited); }

    for (const col of visCols) {
      const td = cells.get(col.id);
      if (td) updateCellContent(col.id, td, p, isReplay, netActive, replayNetRecorded, nowMs, allowText);
    }
  }

  function getProcessReplayNetFlags(snap) {
    const isReplay = Boolean(snap?.isReplay);
    const netActive = snap?.network?.perProcessNetStatus === 'active';
    let replayNetRecorded = false;
    if (isReplay && Array.isArray(snap.timeline) && snap.timeline.length > 0) {
      const idx = clamp((snap.timeline.length - 1) - (snap.ReplayOffsetSec ?? snap.replayOffsetSec ?? state.replayOffsetSec), 0, snap.timeline.length - 1);
      replayNetRecorded = Boolean(snap.timeline[idx]?.perProcessNetRecorded);
    }
    return { isReplay, netActive, replayNetRecorded };
  }

  function flushVisibleDirtyProcessRows(forceText = true, refreshAll = false) {
    if (!state.snapshot || state.activeView !== 'overview') return;
    const tbody = uiRefs.procTableBody || document.getElementById('procTableBody');
    const scrollEl = uiRefs.procTableScroll || document.getElementById('procTableScroll');
    if (!tbody) return;
    const rows = tbody.rows;
    const total = rows.length;
    if (total === 0) return;
    const { firstIdx, lastIdx } = computeProcViewportRange(scrollEl, total);
    procWinStart = firstIdx;
    procWinEnd = lastIdx;
    const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
    const { isReplay, netActive, replayNetRecorded } = getProcessReplayNetFlags(state.snapshot);
    const nowMs = performance.now();
    for (let i = firstIdx; i <= lastIdx; i++) {
      const key = rows[i]?.dataset?.key;
      if (!key) continue;
      const entry = rowDomMap.get(key);
      if (!entry || (!entry._dirty && !refreshAll) || !entry.tr._lastProc) continue;
      updateProcessRowContent(entry, entry.tr._lastProc, visCols, isReplay, netActive, replayNetRecorded, nowMs, forceText);
      entry._dirty = false;
    }
  }

  function flushTopDirtyProcessRows(limit = 60) {
    if (!state.snapshot) return;
    const tbody = uiRefs.procTableBody || document.getElementById('procTableBody');
    if (!tbody) return;
    const rows = tbody.rows;
    const maxN = Math.min(rows.length, limit);
    if (maxN === 0) return;
    const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
    const { isReplay, netActive, replayNetRecorded } = getProcessReplayNetFlags(state.snapshot);
    const nowMs = performance.now();
    for (let i = 0; i < maxN; i++) {
      const key = rows[i]?.dataset?.key;
      if (!key) continue;
      const entry = rowDomMap.get(key);
      if (!entry || !entry._dirty || !entry.tr._lastProc) continue;
      updateProcessRowContent(entry, entry.tr._lastProc, visCols, isReplay, netActive, replayNetRecorded, nowMs, true);
      entry._dirty = false;
    }
  }

  function markOffscreenProcRowsDirtyAndFlushVisible(forceText = true) {
    if (rowDomMap.size === 0) return;
    for (const entry of rowDomMap.values()) {
      entry._dirty = true;
    }
    if (state.snapshot && state.activeView === 'overview' && !document.hidden) {
      flushVisibleDirtyProcessRows(forceText);
    }
  }

  function bindProcScrollLazyPatch() {
    const scrollEl = uiRefs.procTableScroll || document.getElementById('procTableScroll');
    if (!scrollEl || scrollEl._lazyScrollBound) return;
    scrollEl._lazyScrollBound = true;
    scrollEl.addEventListener('scroll', () => {
      if (procScrollRaf) return;
      procScrollRaf = requestAnimationFrame(() => {
        procScrollRaf = 0;
        if (state.activeView !== 'overview') return;
        // A resize can clamp scrollTop before ResizeObserver sees the new
        // dimensions. Only a scroll in the existing layout changes intent.
        const row = document.activeElement;
        if (row.parentNode === uiRefs.procTableBody && scrollEl.clientHeight === layoutCache.procScrollClientH &&
            getProcRowHeightPx() === layoutCache.procRowH) {
          visibleKeyAtScroll = processRowInView(row) ? row.dataset.key : '';
        }
        flushVisibleDirtyProcessRows(true);
        updateRowLocator(scrollEl.scrollLeft > 0 && uiRefs.procTableBody.querySelector('tr[data-key]:hover'));
      });
    }, { passive: true });
  }

  function syncAllProcessRowColumns() {
    for (const entry of rowDomMap.values()) {
      syncRowVisibleColumns(entry);
      entry._dirty = true;
    }
    if (state.snapshot && state.activeView === 'overview') {
      patchProcessTable(state.snapshot, { updateText: true });
    }
  }

  // Preserve the longest run of rows still in relative order (LIS of old
  // indices). A single hot process dropping to the bottom then moves once,
  // not once for every other row. New rows have no previous position.
  function placeProcessRows(tbody, entries, start) {
    const tails = [], predecessor = [];
    for (let i = 0; i < entries.length; i++) {
      const old = entries[i]._rowIndex;
      if (old < 0) continue;
      let lo = 0, hi = tails.length;
      while (lo < hi) {
        const mid = (lo + hi) >> 1;
        if (entries[tails[mid]]._rowIndex < old) lo = mid + 1;
        else hi = mid;
      }
      predecessor[i] = tails[lo - 1];
      tails[lo] = i;
    }

    // Walk backwards so the next row is already a valid insertion anchor.
    let keep = tails[tails.length - 1], anchor = null;
    const focused = document.activeElement;
    for (let i = entries.length - 1; i >= 0; i--) {
      const { tr } = entries[i];
      entries[i]._rowIndex = start + i;
      if (i === keep) keep = predecessor[i];
      else if (tr === focused && tbody.moveBefore) tbody.moveBefore(tr, anchor);
      else {
        tbody.insertBefore(tr, anchor);
        if (tr === focused && document.activeElement === document.body) tr.focus({ preventScroll: true });
      }
      anchor = tr;
    }
  }

  // Six digits fit the base column. Reserve extra space only for longer
  // identifiers, without measuring individual cells or resizing every tick.
  function largestPid(rows) {
    let max = 0;
    for (const row of rows) if (row.pid > max) max = row.pid;
    return max;
  }

  function fitLongId(table, id, value) {
    if (value >= 1000000) table?.reserveAutoWidth(id, 10 + 8 * String(value).length);
  }

  function patchProcessTable(snap, opts = {}) {
    const tbody = uiRefs.procTableBody || document.getElementById('procTableBody');
    const scrollEl = uiRefs.procTableScroll || document.getElementById('procTableScroll');
    const emptyEl = uiRefs.procEmptyState || document.getElementById('procEmptyState');
    if (!tbody || !snap) return;

    const nowMs = performance.now();
    const allowText = opts.updateText !== false;
    const rows = snap.processes || [];
    if (state.terminatedKeys.size && !snap.isReplay && state.streamState === 'LIVE') {
      for (const [key, since] of state.terminatedKeys) {
        if (nowMs - since > 30000 && key !== state.selectedKey && !rows.some(row => row.key === key))
          state.terminatedKeys.delete(key);
      }
    }
    const rawProcs = rows.filter(p => snap.isReplay || !state.terminatedKeys.has(p.key));
    if (state.sortBy === 'ruleBadge' && !snap.isReplay) {
      const rank = new Map(rawProcs.map(p => [p, matchingRules(p).join(' / ')]));
      rawProcs.sort((a,b) => (state.sortDesc ? -1 : 1) * rank.get(a).localeCompare(rank.get(b), 'zh-CN'));
    }
    const byKey = new Map();
    let pid = 0, parent = 0;
    for (const p of rawProcs) {
      byKey.set(p.key, p);
      if (p.pid > pid) pid = p.pid;
      if (p.parentPid > parent) parent = p.parentPid;
    }
    fitLongId(tables.process, 'pid', pid);
    fitLongId(tables.process, 'ppid', parent);

    const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
    const { isReplay, netActive, replayNetRecorded } = getProcessReplayNetFlags(snap);

    let orderedProcs, activeKeys;
    const isLocked = !snap.isReplay && state.orderState === 'HOVER_LOCKED' && state.lockedOrderKeys.length > 0;

    if (isLocked) {
      const seen = new Set();
      activeKeys = seen;
      orderedProcs = [];
      for (const k of state.lockedOrderKeys) {
        if (state.terminatedKeys.has(k)) continue;
        const p = byKey.get(k);
        if (p) {
          orderedProcs.push(p);
          seen.add(k);
        }
      }
      for (const p of rawProcs) {
        if (!seen.has(p.key)) {
          orderedProcs.push(p);
          seen.add(p.key);
        }
      }
    } else {
      orderedProcs = rawProcs;
      activeKeys = byKey;
      state.lockedOrderKeys = rawProcs.map(p => p.key);
    }

    const { firstIdx, lastIdx } = computeProcViewportRange(scrollEl, orderedProcs.length);
    procWinStart = firstIdx;
    procWinEnd = lastIdx;

    // Lock grace entries are already present in the ordered set above.
    // Removing expired rows leaves all surviving indices in relative order.
    const focused = document.activeElement;
    const pinnedFocus = isLocked && focused?.parentNode === tbody && activeKeys.has(focused.dataset.key)
      ? rowDomMap.get(focused.dataset.key) : null;
    let followFocus;
    for (const [key, entry] of rowDomMap) {
      if (activeKeys.has(key)) continue;
      // Only measure on a deletion above a pinned row. A user who scrolled
      // away must not be pulled back on the next projection.
      if (pinnedFocus && followFocus === undefined && entry._rowIndex < pinnedFocus._rowIndex) {
        followFocus = focused.matches(':focus-visible') && processRowInView(focused);
      }
      if (focused === entry.tr) document.getElementById('procSearch').focus({ preventScroll: true });
      if (state.drawerReturnFocusEl === entry.tr) state.drawerReturnFocusEl = document.getElementById('procSearch');
      if (entry.tr.parentNode === tbody) tbody.removeChild(entry.tr);
      rowDomMap.delete(key);
      if (uiRefs.procRowLocator.dataset.key === key) updateRowLocator(null);
      deleteHeatRow('proc', key);
    }

    let changedTail = null;
    for (let idx = 0; idx < orderedProcs.length; idx++) {
      const p = orderedProcs[idx];
      let entry = rowDomMap.get(p.key);
      const isNew = !entry;
      if (isNew) {
        entry = createProcessRow(p);
        rowDomMap.set(p.key, entry);
      }
      // Stable order, including hover lock, needs no reorder buffer.
      if (changedTail || entry._rowIndex !== idx) (changedTail ??= []).push(entry);
      if (p.ratesPending && !entry.tr._lastProc?.ratesPending) {
        const heat = heatStateMap.get('proc')?.get(String(p.key));
        if (heat) for (const id of ['cpu', 'disk', 'ioRead', 'ioWrite']) heat.delete(id);
      }

      if (idx >= firstIdx && idx <= lastIdx) {
        const rowAllowText = allowText || Boolean(entry._dirty);
        updateProcessRowContent(entry, p, visCols, isReplay, netActive, replayNetRecorded, nowMs, rowAllowText);
        entry._dirty = false;
      } else {
        entry.tr._lastProc = p;
        entry._dirty = true;
        if (isNew) {
          const nameTd = entry.cells.get('name');
          if (nameTd?._refs?.nameSpan && nameTd._refs.nameSpan.textContent !== p.name) {
            nameTd._refs.nameSpan.textContent = p.name;
          }
          const pidTd = entry.cells.get('pid');
          if (pidTd && pidTd.textContent !== String(p.pid)) {
            pidTd.textContent = String(p.pid);
          }
        }
      }
    }
    if (changedTail) placeProcessRows(tbody, changedTail, orderedProcs.length - changedTail.length);
    if (followFocus && focused === document.activeElement) revealProcessRow(focused);

    if (processTabStop?.parentNode !== tbody) setProcessTabStop(tbody.rows[0]);

    // The scrollport opts out of CSS scroll anchoring. Reading scrollTop
    // again after moving cells would force layout and undo keyboard reveal.
    if (emptyEl) {
      setElHidden(emptyEl, orderedProcs.length > 0);
      if (orderedProcs.length === 0) {
        const msgEl = uiRefs.procEmptyMessage || document.getElementById('procEmptyMessage');
        if (msgEl) {
          const msgTxt = state.restoredFilters.proc
            ? '当前显示的是上次保存的筛选条件，未匹配到进程'
            : '没有匹配的进程';
          if (msgEl.textContent !== msgTxt) msgEl.textContent = msgTxt;
        }
        const hintEl = uiRefs.procEmptyHint || document.getElementById('procEmptyHint');
        const keepCoreBtn = uiRefs.btnKeepCoreOnly || document.getElementById('btnKeepCoreOnly');
        const coreLabel = canSelectCore(state.coreFilterIndex)
          ? (state.topology.cores.find(core => core.logicalIndex === state.coreFilterIndex)?.label || '')
          : (state.clusterFilter && state.topology?.clusterFilterSupported ? `${state.clusterFilter} 核` : '');
        const hasCoreFilter = Boolean(coreLabel);
        const catMeta = state.category && state.category !== 'all'
          ? (CATEGORY_LABELS[state.category] || state.category)
          : '';
        const hasExtraCond = Boolean(catMeta || (state.search || '').trim());
        if (hintEl) {
          let hintTxt = '';
          if (hasCoreFilter && hasExtraCond) {
            const parts = [];
            if (catMeta) parts.push(`分类「${catMeta}」`);
            if ((state.search || '').trim()) parts.push(`搜索「${state.search.trim()}」`);
            parts.push(`核心「${coreLabel} 候选」`);
            hintTxt = `当前组合：${parts.join(' · ')}。按已知亲和性且近期活跃（CPU ≥ 0.05%）筛选，该核心负载可能来自其他分类进程。`;
          } else if (hasCoreFilter) {
            hintTxt = `当前按「${coreLabel} 候选」筛选（已知亲和性且近期活跃 CPU ≥ 0.05%），暂未发现符合条件的活跃进程。`;
          }
          if (hintEl.textContent !== hintTxt) hintEl.textContent = hintTxt;
          hintEl.hidden = !hintTxt;
        }
        if (keepCoreBtn) {
          const showKeepCore = hasCoreFilter && hasExtraCond;
          keepCoreBtn.hidden = !showKeepCore;
          if (showKeepCore) {
            const keepTxt = `仅看 ${coreLabel} 候选`;
            if (keepCoreBtn.textContent !== keepTxt) keepCoreBtn.textContent = keepTxt;
          }
        }
        const clearBtn = uiRefs.btnClearProcFilters || document.getElementById('btnClearProcFilters');
        if (clearBtn) clearBtn.classList.toggle('primary', Boolean(state.restoredFilters.proc));
      }
    }

    const tail = snap.tail || {};
    const shown = orderedProcs.length;
    const matched = Number.isInteger(tail.filteredMatchedCount) && tail.filteredMatchedCount >= 0
      ? tail.filteredMatchedCount
      : shown + (tail.processCount || 0);

    const footerChunks = [`列表 ${shown}`, `匹配 ${matched}`, `整机 ${snap.totalProcessCount || 0}`];
    if ((tail.processCount || 0) > 0) {
      footerChunks.push(`未列出 ${tail.processCount} 项合计：CPU ${tail.ratesPending ? '—' : cpuPercent(tail.cpuPct)}`);
      footerChunks.push(`内存 ${fmtMb(tail.privateWsMb || 0)}`);
      if (netActive) {
        footerChunks.push(`网速 ${fmtNetRateBytes((tail.netDownBytesSec || 0) + (tail.netUpBytesSec || 0), state.settings.netRateUnit)}`);
      }
    }
    if (isReplay && REPLAY_UNSUPPORTED_COLS.has(state.sortBy)) {
      footerChunks.push('回放快照按 CPU 排序');
    }
    renderMetricFlow('procFooterSummary', footerChunks);

    const btnUnlock = uiRefs.btnUnlockNetSpeed || document.getElementById('btnUnlockNetSpeed');
    if (btnUnlock) {
      setElHidden(btnUnlock, state.isElevated || netActive);
    }
  }

  function showNetSortElevationPopover(anchorEl, targetColId = 'netTotal', isNetView = false) {
    if (state.isElevated) return;
    const wrap = document.createElement('div');
    wrap.style.width = '284px';
    wrap.style.display = 'flex';
    wrap.style.flexDirection = 'column';
    wrap.style.gap = '10px';

    const title = document.createElement('div');
    title.style.fontWeight = '700';
    title.style.fontSize = '13px';
    title.textContent = isNetView ? '按连接实时网速排序需要管理员权限' : '查看单进程网速需要管理员权限';

    const desc = document.createElement('div');
    desc.style.fontSize = '12px';
    desc.style.color = 'var(--text-muted)';
    desc.style.lineHeight = '1.5';
    desc.textContent = isNetView
      ? '当前为标准权限，系统未按连接采集实时吞吐速率。切换为管理员后将恢复按带宽排序，或暂按 PID 排序。'
      : '当前为标准权限，系统未采集单进程实时网速。切换为管理员后将自动按此列降序排列，或暂按活跃连接数排行。';

    const actions = document.createElement('div');
    actions.style.display = 'flex';
    actions.style.gap = '6px';
    actions.style.justifyContent = 'flex-end';

    const btnConnSort = document.createElement('button');
    btnConnSort.type = 'button';
    btnConnSort.className = 'tool-btn';
    btnConnSort.textContent = isNetView ? '暂按 PID 排序' : '暂按连接数排序';
    btnConnSort.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: true });
      if (isNetView) {
        tables.networkConn?.sortByColumn('pid', null, false);
      } else {
        tables.process?.setColumnVisible('netConns', true);
        tables.process?.sortByColumn('netConns', null, true);
      }
    });

    const btnElevate = document.createElement('button');
    btnElevate.type = 'button';
    btnElevate.className = 'tool-btn primary';
    btnElevate.textContent = '切换为管理员继续';
    btnElevate.addEventListener('click', () => {
      triggerElevatedRelaunch(isNetView ? {
        activeView: 'network'
      } : {
        desiredSortBy: targetColId || 'netTotal',
        desiredSortDesc: true,
        highlightTarget: { kind: 'sort', id: targetColId || 'netTotal', label: '单进程网速排序' }
      });
    });

    actions.append(btnConnSort, btnElevate);
    wrap.append(title, desc, actions);

    Portal.openPopover({
      anchorEl,
      triggerEl: anchorEl,
      draggable: true,
      preferY: 'bottom',
      preferX: 'right',
      offset: 6,
      pad: 10,
      ariaLabel: '需要管理员权限提示',
      content: wrap
    });
  }

  // ---------- 5-Tab Process Deep Inspector Drawer ----------
  function priorityNameMatchesLevel(priorityName, lv) {
    if (!priorityName) return false;
    switch (lv) {
      case 'idle': return priorityName === '低' || priorityName === '低 / 效率';
      case 'below_normal': return priorityName === '低于标准' || priorityName === '低于正常';
      case 'normal': return priorityName === '标准' || priorityName === '正常';
      case 'above_normal': return priorityName === '高于标准' || priorityName === '高于正常';
      case 'high': return priorityName === '高';
      default: return false;
    }
  }

  // The draft belongs to this drawer session, not to the current tab or its DOM.
  // Null selection means "follow the reading"; [] explicitly clears CPU Sets.
  let affinityDraft = null;
  const sameCpuSets = (a, b) => a === b || (a && b && a.length === b.length && a.every(id => b.includes(id)));

  function ownsAffinityDraft(draft) {
    const p = state.selectedProc;
    return draft && draft === affinityDraft && draft.key === state.selectedKey &&
      p?.pid === draft.pid && normalizeCreateTime(p.createTime) === draft.createTime;
  }

  function hasAffinityDraftEdits() {
    const draft = affinityDraft;
    const pending = draft?.saving;
    return Boolean(ownsAffinityDraft(draft) &&
      (state.affinityDraftMask !== draft.mask || !sameCpuSets(draft.ids, draft.appliedIds) ||
        (pending && (pending.soft ? !sameCpuSets(draft.ids, pending.sent) : state.affinityDraftMask !== pending.sent))));
  }

  function readCpuSets(detail) {
    if (Array.isArray(detail.defaultCpuSetIds)) return detail.defaultCpuSetIds;
    if (detail.readReason || detail.readFailures?.defaultCpuSetIds) return null;
    const indices = detail.defaultCpuSetLogicalIndices;
    const cores = state.topology?.cores || [];
    if (!Array.isArray(indices) || cores.some(c => c.group) ||
        new Set(cores.map(c => c.logicalIndex)).size !== cores.length) return null;
    const ids = indices.map(index => cores.find(c => c.logicalIndex === index)?.cpuSetId);
    return ids.every(id => id > 0) ? ids : null;
  }

  function singleMaskGroup(topo, mask) {
    if (!window.CoreSpecCorePicker.selectionSupport(state.topology, topo).mapped || topo.some(c => c.group !== 0))
      return false;
    const available = topo.reduce((bits, c) => bits | (1n << BigInt(c.logicalProcessorIndex)), 0n);
    return (mask & ~available) === 0n;
  }

  function canMapCpuSets(topo, ...selections) {
    const { canUseSets, ids } = window.CoreSpecCorePicker.selectionSupport(state.topology, topo);
    return canUseSets && selections.every(selection => !selection || selection.every(id => ids.has(id)));
  }

  function acceptAffinityDetail(detail, priorVersion) {
    const draft = affinityDraft;
    if (!ownsAffinityDraft(draft)) {
      state.affinityDraftMask = parseBigIntSafe(detail.affinityMask);
      return detail;
    }
    // A refresh requested before a write completed cannot undo that reply.
    if (draft.version !== priorVersion && state.selectedDetail) {
      const { affinityMask, systemAffinityMask, defaultCpuSetIds, defaultCpuSetLogicalIndices } = state.selectedDetail;
      return { ...detail, affinityMask, systemAffinityMask, defaultCpuSetIds, defaultCpuSetLogicalIndices };
    }
    const mask = parseBigIntSafe(detail.affinityMask);
    if (mask && !draft.saving) {
      if (!draft.maskUnverified && state.affinityDraftMask === draft.mask) state.affinityDraftMask = mask;
      draft.mask = mask;
      draft.maskUnverified = false;
    }
    const ids = readCpuSets(detail);
    if (ids && !draft.saving) {
      if (!draft.setsUnverified && sameCpuSets(draft.ids, draft.appliedIds) && !sameCpuSets(ids, draft.appliedIds)) {
        draft.ids = ids;
        draft.mode = 'custom';
      }
      draft.appliedIds = ids;
      draft.setsUnverified = false;
    }
    return detail;
  }

  function syncAffinityAction(button, draft, soft, unavailable = button.disabled) {
    const pending = Boolean(draft?.saving && draft.saving.soft === soft);
    // Native disabling the focused submitter drops focus on the next frame.
    // Leave that one focusable; the shared draft prevents duplicate writes.
    button.disabled = Boolean(unavailable || (draft?.saving && !pending));
    if (!pending || unavailable || button.hasAttribute('aria-busy')) return;
    button.setAttribute('aria-busy', 'true');
    button.setAttribute('aria-disabled', 'true');
    button.setAttribute('aria-label', button.textContent + '，应用中');
    button.dataset.applying = '应用中…';
  }

  async function applyAffinitySelection(p, draft, soft, onOutcome) {
    if (!ownsAffinityDraft(draft) || draft.saving || procGuard(state.selectedProc, state.selectedDetail)) return;
    const sent = soft ? draft.ids : state.affinityDraftMask;
    if (soft ? !sent : !sent || sent <= 0n) return;
    draft.saving = { soft, sent };
    syncAffinityAction(govEl('affApply'), draft, false);
    syncAffinityAction(govEl('applySets'), draft, true);
    const res = await Bridge.invoke(soft ? 'process.setCpuSets' : 'process.setAffinity', {
      pid: draft.pid, createTime: draft.createTime, name: p.name,
      ...(soft ? { cpuSetIds: sent } : { mask: sent.toString(), affinityGroup: 0 })
    });
    draft.saving = false;
    const current = ownsAffinityDraft(draft) && !state.terminatedKeys.has(state.selectedKey);
    if (!res.ok && acknowledgeExit(p, res.errorCode)) {
      if (current) showToast(res.message || reasonText(inspectionIssue), 'err');
      return;
    }
    if (!current) return;
    const data = res.data;
    const valid = res.ok && data?.pid === draft.pid &&
      (data.createTime == null || normalizeCreateTime(data.createTime) === draft.createTime);
    if (valid && soft && Array.isArray(data.cpuSetIds)) {
      draft.appliedIds = data.cpuSetIds;
      draft.setsUnverified = !data.readbackVerified;
      if (state.selectedDetail) {
        state.selectedDetail.defaultCpuSetIds = data.cpuSetIds;
        state.selectedDetail.defaultCpuSetLogicalIndices = state.topology.cores
          .filter(c => data.cpuSetIds.includes(c.cpuSetId)).map(c => c.logicalIndex);
      }
      draft.version++;
    } else if (valid && !soft && parseBigIntSafe(data.affinityMask)) {
      draft.mask = parseBigIntSafe(data.affinityMask);
      draft.maskUnverified = !data.readbackVerified;
      if (state.selectedDetail) {
        state.selectedDetail.affinityMask = data.affinityMask;
        state.selectedDetail.systemAffinityMask = data.systemAffinityMask ?? state.selectedDetail.systemAffinityMask;
      }
      draft.version++;
    }
    showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
    if (govReplay()) return;
    onOutcome(res);
    if (state.drawerTab === 'affinity') renderDrawerTabContent();
  }

  // Only an explicit instance verdict retires the old (PID, creation time)
  // pair. Permission errors and timeouts are not proof of exit.
  function acknowledgeExit(proc, code) {
    if (code !== 'PROCESS_NOT_FOUND' && code !== 'PID_REUSED') return false;
    const key = makeProcessKey(proc.pid, proc.createTime);
    if (!instanceTime(proc.createTime)) return false;
    const releaseNetwork = sameProcess(proc, state.selectedProc) && currentNetworkFocus();
    state.terminatedKeys.set(key, performance.now());
    inspectedRestrictions.delete(key);
    if (govReplay() || !sameProcess(state.selectedProc, proc)) return true;
    state.selectedKey = key;
    inspectRequestSeq++;
    priorityWrites.clear();
    state.detailLoading = false;
    inspectionIssue = code === 'PID_REUSED' ? 'pid_reused' : 'not_found';
    inspectionLock = reasonText(inspectionIssue);
    // Keep the last trusted readings for copying. Ignore any projections
    // already in flight, including rows with the same PID but a new owner.
    state.selectedProc = { ...state.selectedProc, key, rowState: 'grace_exited' };
    state.gpuPrevPriority = state.drawerRecovery = null;
    drawerNetwork.retire();
    updateDrawerHeader(state.selectedProc);
    renderDrawerTabContent();
    if (releaseNetwork) syncHostViewState();
    return true;
  }

  function fetchInspectorDetail(proc, { openNotice = true } = {}) {
    if (!proc?.pid || govReplay() || proc.rowState === 'grace_exited' || state.terminatedKeys.has(proc.key))
      return Promise.resolve();
    const curKey = proc.key;
    const reqSeq = ++inspectRequestSeq;
    const affinityVersion = affinityDraft?.version ?? 0;
    state.detailLoading = true;
    renderDrawerTabContent();

    const current = () => reqSeq === inspectRequestSeq && state.selectedKey === curKey &&
      sameProcess(proc, state.selectedProc) && !govReplay();
    const failed = reason => {
      if (!current()) return;
      inspectionIssue = String(reason || 'unknown').toLowerCase();
      if (sameProcess(proc, state.selectedDetail) && inspectionIssue !== 'detail_mismatch') {
        // These are last known values of this exact instance, not permission
        // to write. A failed refresh must not discard unrelated readings.
        inspectionLock = reasonText(inspectionIssue) + ' · 保留上次读数，请刷新重试';
        return;
      }
      state.selectedDetail = null;
      if (['pid_reused', 'unverified', 'access_denied', 'exited', 'not_found'].includes(inspectionIssue))
        inspectionLock = reasonText(inspectionIssue);
      else if (inspectionIssue === 'detail_mismatch') inspectionLock ||= reasonText(inspectionIssue);
    };
    const promise = Bridge.invoke('process.inspect', {
      pid: proc.pid,
      createTime: instanceTime(proc.createTime)
    }).then(res => {
      // A stale reading cannot update the drawer, but a definitive end
      // belongs to the original lifetime even after its panel was closed.
      const selected = current();
      const detail = res?.ok ? res.data : null;
      if (!res?.ok && acknowledgeExit(proc, res?.errorCode === 'NOT_FOUND' ? 'PROCESS_NOT_FOUND' : res?.errorCode)) {
        if (selected && openNotice) showToast(`进程「${proc.name}」已退出，仅展示保留摘要。`, 'warn');
        return;
      }
      if (detail && sameProcess(proc, detail) &&
          (detail.readReason === 'exited' || detail.commandLineDenyReason === 'exited' || detail.readReason === 'pid_reused')) {
        acknowledgeExit(proc, detail.readReason === 'pid_reused' ? 'PID_REUSED' : 'PROCESS_NOT_FOUND');
        return;
      }
      if (!selected) return;
      if (detail) {
        if (!sameProcess(proc, detail)) {
          failed(detail.pid === proc.pid && instanceTime(detail.createTime) ? 'detail_mismatch' : 'unverified');
          return;
        }
        if (detail.readReason && detail.readReason !== 'ok' && sameProcess(proc, state.selectedDetail)) {
          recordRestrictions(detail, false);
          failed(detail.readReason);
          return;
        }
        const restore = state.gpuPrevPriority;
        if (restore?.key === curKey && detail.gpuPrioritySupported &&
            Number.isInteger(detail.gpuPriority) && detail.gpuPriority !== restore.applied)
          state.gpuPrevPriority = null;
        priorityRechecks.clear();
        inspectionIssue = '';
        recordRestrictions(detail);
        inspectionLock = detailLock(detail);
        state.selectedDetail = acceptAffinityDetail(detail, affinityVersion);
      } else failed(res?.errorCode);
    }).catch(() => failed('unknown')).finally(() => {
      if (current()) {
        state.detailLoading = false;
        if (state.selectedProc && state.selectedProc.pid === proc.pid) {
          updateDrawerHeader(state.selectedProc);
          renderDrawerTabContent();
          if (state.activeView === 'hardware' && gpuCtrl) renderHardwareGpuSection(state.snapshot);
        }
      }
    });

    lastInspectPromise = promise;
    return promise;
  }

  function refreshSelectedDrawerDetail() {
    if (!state.selectedProc) return Promise.resolve();
    state.drawerFocusGpu = false;
    if (state.selectedProc.projectionPending) requestDrawerProjection(state.selectedProc);
    return fetchInspectorDetail(state.selectedProc, { openNotice: false });
  }

  function requestDrawerProjection(proc) {
    // view.state also carries the selected instance, drawer tab and network focus.
    // Unlike an inspection it includes the real control flags and live readings.
    if (proc.projectionPending) proc.projectionMissing = false;
    syncHostViewState().then(() => {
      if (!proc.projectionPending || state.selectedProc !== proc || govReplay()) return;
      proc.projectionMissing = true;
      renderDrawerTabContent();
    });
  }

  function inspectCapturedOwner(item, trigger) {
    if (govReplay()) return showToast('回放中不读取实时进程，请先返回现场。', 'info');
    const ct = instanceTime(item.createTime);
    if (!ct) return showToast('暂未取得进程的创建时间，无法确认是否为同一实例。请稍后刷新。', 'info');
    openProcessByPid(item.pid, ct, item.processName, trigger);
  }

  function inspectSpike(spike, trigger) {
    const ct = normalizeCreateTime(spike.culpritCreateTime);
    if (!ct || ct === '0') {
      showToast('未记录该进程的创建时间，无法核实是否为同一实例。', 'info');
      return;
    }
    openProcessByPid(spike.culpritPid, ct, spike.culpritName, trigger);
  }

  function openProcessByPid(pid, createTime = '', fallbackName = '', triggerEl = null, options) {
    const numPid = Number(pid || 0);
    if (!Number.isFinite(numPid) || numPid <= 0) {
      showToast('System Idle (PID 0) 为内核空闲占位进程，无独立控制上下文。', 'info');
      return false;
    }
    const targetCt = instanceTime(createTime);
    if (!targetCt) {
      showToast('尚未核实进程创建时间，无法定位实例。', 'info');
      return false;
    }
    const found = projectedProcess({ pid: numPid, createTime: targetCt });
    if (found) return openInspectorDrawer(found, triggerEl, options);
    // Search, GPU and tray results can be outside the current page. A name
    // and a PID are not an L0 decision or zero-usage telemetry.
    return openInspectorDrawer({
      key: makeProcessKey(numPid, targetCt),
      pid: numPid,
      createTime: targetCt,
      name: fallbackName || (numPid === 4 ? 'System' : `PID ${numPid}`),
      projectionPending: true
    }, triggerEl, options);
  }

  function setDrawerVisibility(visible) {
    document.getElementById('drawerBackdrop').classList.toggle('open', visible);
    const panel = document.getElementById('inspectorDrawer');
    // Logical closure is immediate even while the same surface is sliding out.
    panel.inert = !visible;
    panel.classList.toggle('open', visible);
    for (const id of ['mainArea', 'navRail']) document.getElementById(id).inert = visible;
    if (visible) {
      document.getElementById('drawerBody').scrollTop = 0;
      panel.focus({ preventScroll: true });
    }
  }

  function openInspectorDrawer(proc, triggerEl = null, { tab, readOnly = false, focusGpuPriority = false } = {}) {
    if (!proc) return false;
    if (!govReplay() && (!Number.isInteger(proc.pid) || proc.pid <= 0 || !instanceTime(proc.createTime))) {
      showToast('缺少可靠的进程身份，当前仅能查看列表读数。', 'info');
      return false;
    }
    if (proc.rowState === 'grace_exited' || (!govReplay() && state.terminatedKeys.has(proc.key))) {
      showToast(`进程「${proc.name}」已退出，无法打开操作面板。`, 'warn');
      return false;
    }

    // A rejected target must not disturb another drawer or its subscription.
    if (tab) state.drawerTab = tab;
    Portal.closeAllPopups({ restoreFocus: false });
    if (triggerEl && !state.selectedKey) {
      state.drawerReturnFocusEl = triggerEl;
    } else if (!state.selectedKey) {
      state.drawerReturnFocusEl = document.activeElement;
    }

    if (state.selectedKey !== proc.key) {
      priorityWrites.clear();
      priorityRechecks.clear();
      state.drawerRecovery = null;
      affinityDraft = null;
      state.affinityDraftMask = 0n;
      drawerNetwork.retire();
      state.gpuPrevPriority = null;
    }
    if (state.selectedKey !== proc.key) inspectionLock = '';
    inspectionIssue = '';
    readOnlyOrigin = readOnly;
    state.drawerFocusGpu = focusGpuPriority && !govReplay();
    state.selectedKey = proc.key;
    state.selectedProc = proc;
    state.selectedDetail = null;
    state.drawerFromHistory = govReplay();

    setDrawerVisibility(true);
    syncTab(tabCtrls.drawer, 'dtab-' + state.drawerTab);
    document.querySelectorAll('.drawer-tab[data-dtab]').forEach(t => {
      t.setAttribute('aria-selected', String(t.dataset.dtab === state.drawerTab));
    });
    updateDrawerHeader(proc);
    syncQuickFindSessionUi();

    if (govReplay()) {
      renderDrawerTabContent();
      syncHostViewState();
      return true;
    }
    fetchInspectorDetail(proc, { openNotice: true });
    saveWorkspacePatch({ drawerTab: state.drawerTab });
    requestDrawerProjection(proc);
    return true;
  }

  function switchDrawerTab(tab, opts = {}) {
    const norm = ['overview', 'affinity', 'net', 'svc', 'files', 'diag'].includes(tab) ? tab : 'overview';
    const prev = state.drawerTab;
    if (prev !== norm) {
      window.LixingComponents?.NestedScroll?.cancel();
      document.getElementById('drawerBody').scrollTop = 0;
    }
    if (norm !== 'overview') state.drawerFocusGpu = false;
    state.drawerTab = norm;
    syncTab(tabCtrls.drawer, 'dtab-' + norm);
    document.querySelectorAll('.drawer-tab[data-dtab]').forEach(t => t.setAttribute('aria-selected', String(t.dataset.dtab === norm)));
    if (prev === 'net' && norm !== 'net') drawerNetwork.retire();
    renderDrawerTabContent();
    if (prev !== norm) {
      const panel = document.getElementById('drawerBody');
      // Only deliberate tab changes play this cue. Detail replies, fast
      // samples and rerendered controls do not own the panel transition.
      panel.classList.add('pane-arrival');
      const cue = panel.getAnimations().find(a => a.animationName === 'detail-arrive');
      if (!cue) panel.classList.remove('pane-arrival');
      else {
        cue.currentTime = 0;
        cue.oncancel = cue.onfinish = () => panel.classList.remove('pane-arrival');
      }
    }
    if (!opts.skipSave) saveWorkspacePatch({ drawerTab: norm });
    if (prev !== norm && (prev === 'net' || norm === 'net')) syncHostViewState();
  }

  function closeInspectorDrawer(restoreFocus = false, viewChange = false) {
    priorityWrites.clear();
    priorityRechecks.clear();
    const wasNet = state.drawerTab === 'net';
    inspectRequestSeq++;
    inspectionIssue = inspectionLock = '';
    readOnlyOrigin = false;
    destroyDrawerSegs();
    window.LixingComponents?.NestedScroll?.cancel();
    window.CoreSpecInfoTips?.dismiss(document.getElementById('inspectorDrawer'));
    state.selectedKey = null;
    state.selectedProc = null;
    state.selectedDetail = null;
    state.drawerFromHistory = false;
    state.drawerRecovery = null;
    state.drawerFocusGpu = false;
    drawerNetwork.retire();
    state.gpuPrevPriority = null;
    affinityDraft = null;
    state.affinityDraftMask = 0n;
    state.detailLoading = false;
    setDrawerVisibility(false);
    syncQuickFindSessionUi();
    if (!viewChange && state.activeView === 'hardware' && gpuCtrl) renderHardwareGpuSection(state.snapshot);
    // Clearing the live detail may itself replace the GPU action. Resolve its
    // current same-device/same-lifetime successor before restoring focus.
    const returnEl = state.drawerReturnFocusEl;
    state.drawerReturnFocusEl = null;

    const syncBeforeReturn = viewSyncSeq;
    if (restoreFocus && returnEl?._lastProc && state.activeView === 'overview') {
      restoreProcessRow(returnEl);
    } else if (restoreFocus && returnEl?._serviceOwner && state.activeView === 'startup') {
      const owner = returnEl._serviceOwner;
      const link = Array.from(document.querySelectorAll('#serviceTableBody .service-owner')).find(el =>
        el._serviceOwner.name === owner.name && sameProcess(el._serviceOwner, owner) && el.getClientRects().length);
      const available = link && !state.terminatedKeys.has(makeProcessKey(owner.pid, owner.createTime));
      const target = available ? link : document.getElementById('serviceSearch');
      target?.focus({ preventScroll: true });
      target?.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
    } else if (restoreFocus) {
      const target = returnEl?.isConnected && returnEl !== document.body &&
        !returnEl.closest('.view-section:not(.active)') && returnEl.getClientRects().length
        ? returnEl : document.querySelector('.nav-item[aria-current="page"]');
      target?.focus({ preventScroll: true });
      if (document.activeElement !== target) document.getElementById('btnCmdPalette').focus({ preventScroll: true });
    }
    // Entering a row lock already requested the projection without the drawer.
    if (!viewChange && syncBeforeReturn === viewSyncSeq && (wasNet || Bridge.hasHost())) syncHostViewState();
  }

  function inspectedRisk(p, d) {
    if (p.isSelfOrOwned || d?.isSelfOrOwned || p.isCritical || d?.isCritical ||
        p.riskLevel === 'L3' || d?.riskLevel === 'L3') return 'L3';
    // An older host can attach L0 to a placeholder even though no row matched.
    if (p.projectionPending && (!d?.riskLevel || d.riskLevel === 'L0')) return '未核实';
    return p.riskLevel || d?.riskLevel || '未核实';
  }

  function inspectedName(p, d) {
    return d?.readReason === 'ok' && sameProcess(p, d) && d.name && d.name !== 'PID ' + p.pid ? d.name : '';
  }

  // The tray sends only PID + creation time. Never replace the selection
  // object awaited by view.state, or treat a partial read as a live row.
  function drawerPresentation(p) {
    const d = state.selectedDetail;
    if (!p?.projectionPending || !sameProcess(p, d) || govReplay()) return p;
    return { ...p, name: inspectedName(p, d) || p.name, isSuspended: d.isSuspended === true };
  }

  function updateDrawerLocateButton(proc, detail) {
    const btn = document.getElementById('btnLocateInList');
    if (!btn) return;
    const isReplay = govReplay();
    const ct = instanceTime(proc?.createTime);
    const exited = !isReplay && Boolean(
      !proc || proc.rowState === 'grace_exited' || state.terminatedKeys.has(proc.key) ||
      detail?.readReason === 'exited' || detail?.commandLineDenyReason === 'exited'
    );
    const valid = Boolean(proc && Number(proc.pid) > 0 && ct);
    btn.disabled = !valid || exited;
    if (!valid || exited) {
      btn.title = '该进程实例已退出或身份未核实，无法定位';
    } else if (isReplay) {
      btn.title = '在当前回放帧的进程列表中定位该实例';
    } else {
      btn.title = '关闭检查器并在进程总览列表中滚动定位此进程';
    }
  }

  function updateDrawerHeader(proc) {
    const p = drawerPresentation(proc);
    setText('drawerProcName', p.name);
    const name = document.getElementById('drawerProcName');
    if (name.title !== p.name) name.title = p.name;
    const detail = sameProcess(p, state.selectedDetail) ? state.selectedDetail : null;
    const drawerAppIcon = document.getElementById('drawerAppIcon');
    if (drawerAppIcon && Icons) {
      drawerAppIcon._iconSize = 20;
      Icons.updateAppIconSlot(drawerAppIcon, {
        category: p.category || 'app',
        name: p.name || '',
        riskLevel: inspectedRisk(p, detail) || p.riskLevel || 'L0',
        iconKey: detail?.iconKey || p.iconKey || null
      });
    }
    updateDrawerLocateButton(p, detail);
    if (p.projectionPending) {
      const exited = p.rowState === 'grace_exited' || state.selectedDetail?.readReason === 'exited';
      const subEl = document.getElementById('drawerProcSub');
      if (subEl) subEl._metricFlowSig = '';
      setText('drawerProcSub', 'PID ' + p.pid + (exited ? ' · 已退出' : p.isSuspended ? ' · 已挂起' : ''));
      return;
    }
    const lv = inspectedRisk(p, detail);
    const dot = document.getElementById('drawerRiskDot');
    if (dot) dot.className = `risk-dot risk-${lv}`;
    const tag = document.getElementById('drawerRiskTag');
    if (tag) {
      tag.textContent = lv;
      tag.className = `tag mono ${lv === 'L3' ? 'danger' : (lv === 'L2' ? 'warn' : (lv === 'L1' ? 'info' : 'ok'))}`;
    }
    const subParts = [`PID ${p.pid}`];
    if (!state.snapshot?.isReplay || p.parentPid > 0) subParts.push(`PPID ${p.parentPid}`);
    if (!state.snapshot?.isReplay || p.threads > 0) subParts.push(`${p.threads} 线程`);
    if (!state.snapshot?.isReplay || p.handles > 0) subParts.push(`${p.handles} 句柄`);
    if (p.rowState === 'grace_exited' || detail?.readReason === 'exited' || detail?.commandLineDenyReason === 'exited') subParts.push('已退出');
    else if (p.isSuspended) subParts.push('已挂起');
    renderMetricFlow('drawerProcSub', subParts);
  }

  function drawerNetReady(snap) {
    return !govReplay() && snap?.network?.perProcessNetStatus === 'active' &&
      Boolean(instanceTime(state.selectedProc?.createTime));
  }

  const drawerNetwork = window.CoreSpecInspectorNet({
    sameProcess, instanceTime, setText, format: fmtNetRateBytes, labels: NET_DOMAIN_LABELS
  });

  // Switching the observer's privileges is not a write to the process.
  // It does restart the observer, so its own instances cannot be handed off.
  function readSwitchLimit(p) {
    if (state.elevationCapability === 'standard_user_no_auto_elevate')
      return '标准账户无法在当前窗口切换为管理员。';
    const d = protectionDetail(p, state.selectedDetail);
    if (p.isSelfOrOwned || d?.isSelfOrOwned)
      return '切换权限会重启核鉴，无法继续跟踪自身进程。';
    if (p.projectionPending) {
      // A denied OpenProcess may only echo the identity. Even a successful
      // inspection doesn't establish the browser tree after a tray trim.
      if (!sameProcess(p, d) || d.readReason !== 'ok')
        return '尚未核实这个进程实例，请刷新后重试。';
      const name = inspectedName(p, d);
      if (d.isSelfOrOwned == null && (!name || /^(corespec|msedgewebview2)\.exe$/i.test(name)))
        return '进程归属待确认，取得下一次采样后可再试。';
    }
    return '';
  }

  function commandReason(detail) {
    return detail?.commandLineDenyReason || (detail?.commandLineAccessDenied ? 'access_denied' : 'none');
  }

  function commandRetryTarget(p, d) {
    if (govReplay() || state.detailLoading || !sameProcess(p, d) || p.pid <= 4 ||
        p.rowState === 'grace_exited' || state.terminatedKeys.has(state.selectedKey)) return false;
    // A failed refresh retains the last trusted fields. Only the latest
    // failure can authorize offering a retry, never a stale denial.
    if (inspectionIssue) return inspectionIssue === 'access_denied';
    return (!d.readReason || d.readReason === 'ok' || d.readReason === 'access_denied') &&
      commandReason(d) === 'access_denied';
  }

  function switchForRead(p, tab) {
    if (state.elevationInFlight) return;
    const current = () => {
      const target = state.selectedProc;
      if (state.drawerTab !== tab || !sameProcess(p, target)) return false;
      return tab === 'files' ? commandRetryTarget(target, state.selectedDetail) && !readSwitchLimit(target)
        : !drawerNetNotice(target, state.snapshot) && !drawerNetReady(state.snapshot);
    };
    if (!current()) return;
    triggerElevatedRelaunch({
      selectedPid:p.pid, selectedCreateTime:instanceTime(p.createTime), drawerTab:tab,
      highlightTarget:tab === 'files' ? {kind:'process', id:String(p.pid), label:p.name} : null
    }, current);
  }

  function drawerNetNotice(p, snap) {
    if (govReplay()) return '回放不查询实时连接和网速。';
    if (!currentNetworkFocus()) return '采样未确认进程身份，无法核对网速。';
    if (state.isElevated)
      return snap?.network?.perProcessNetError || '单进程网速尚未就绪，仍可查看连接。';
    const limit = readSwitchLimit(p);
    return limit ? '当前可查看连接。' + limit : '';
  }

  function patchReadSwitch(button) {
    const busy = state.elevationInFlight;
    if (button.getAttribute('aria-busy') !== String(busy)) {
      // Preserve keyboard focus while the native authorization UI is away.
      button.setAttribute('aria-busy', String(busy));
      button.setAttribute('aria-disabled', String(busy));
    }
    setText(button.id, busy ? '正在授权…' : '切换管理员');
  }

  function patchDrawerNetLive(p, snap, allowText = true) {
    if (!p || state.drawerTab !== 'net' || !document.getElementById('dNetChartBox')) return;
    const ended = p.rowState === 'grace_exited';
    const etwOk = !ended && drawerNetReady(snap);
    const button = document.getElementById('btnDrawerNetElev');
    const notice = ended || etwOk ? '' : drawerNetNotice(p, snap);
    if ((ended || etwOk || notice) && document.activeElement === button)
      document.getElementById('dtabNet').focus({preventScroll:true});
    setElHidden(document.getElementById('drawerNetNotice'), ended || etwOk);
    if (!ended && !etwOk) {
      setText('drawerNetReason', notice || '当前可查看连接。切换为管理员后可采集单进程网速。');
      setElHidden(button, Boolean(notice));
      if (!notice) patchReadSwitch(button);
    }
    drawerNetwork.patch(p, snap, state.selectedDetail, etwOk, state.settings.netRateUnit, allowText, state.backendPaused);
  }

  function patchDrawerRates(p, allowText) {
    const cpu = document.getElementById('dLiveCpuBar');
    const io = document.getElementById('dLiveIoBar');
    if (!cpu || !io) return;
    const pending = p.ratesPending === true;
    if (allowText) {
      setText('dLiveCpu', pending ? '—' : `${(p.cpuPct || 0).toFixed(2)}% (${(p.equivCores || 0).toFixed(2)} 核)`);
      setText('dLiveCpuUtil', pending ? '—' : cpuPercent(p.cpuUtilityPct));
      setText('dLiveIo', pending ? '读 — / 写 —' : `读 ${(p.ioReadMbSec || 0).toFixed(2)} / 写 ${(p.ioWriteMbSec || 0).toFixed(2)} MiB/s`);
    }
    setElHidden(cpu, pending);
    setElHidden(io, pending);
    quantizeMeter(cpu, pending ? 0 : (p.cpuPct || 0) / 100, '_qMeter');
    quantizeMeter(io, pending ? 0 : logScaleDiskMb((p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0)), '_qMeter');
  }

  function patchOpenDrawerLiveNumbers(p, allowText = true, snap = state.snapshot) {
    if (!p) return;
    if (state.drawerTab === 'net') patchDrawerNetLive(p, snap, allowText);
    if (p.projectionPending) return;
    if (allowText !== false) {
      updateDrawerHeader(p);
      setText('dLiveWs', `${fmtMb(p.privateWsMb)} · 提交 ${fmtMb(p.commitMb)}`);
      const netOk = drawerNetReady(snap);
      const totNet = (p.netDownBytesSec || 0) + (p.netUpBytesSec || 0);
      setText('dLiveNet', netOk ? `${fmtNetRateBytes(totNet, state.settings.netRateUnit)} · 详情 →` : '— · 查看连接 →');
    }
    patchDrawerRates(p, allowText);
    const hostMb = Math.max(1024, (snap?.memory?.physicalTotalGb || 16) * 1024);
    quantizeMeter(document.getElementById('dLiveWsBar'), Math.min(1, (p.privateWsMb || 0) / Math.min(hostMb, 8192)), '_qMeter');
    quantizeMeter(document.getElementById('dLiveNetBar'), drawerNetReady(snap) ? logScaleNetBytes((p.netDownBytesSec || 0) + (p.netUpBytesSec || 0)) : 0, '_qMeter');
  }

  function bindHoldButton(btn, holdMs, onComplete) {
    if (!btn || btn.disabled) return;
    let raf = 0;
    let start = 0;
    const bar = btn.querySelector('.hold-progress');
    const owner = state.selectedKey;

    const cancel = () => {
      if (raf) cancelAnimationFrame(raf);
      raf = 0;
      window.removeEventListener('blur', cancel);
      document.removeEventListener('visibilitychange', cancel);
      if (bar) bar.style.transform = 'scaleX(0)';
    };

    const startHold = () => {
      if (btn.disabled || btn.hasAttribute('aria-busy') || raf || !owner) return;
      window.addEventListener('blur', cancel);
      document.addEventListener('visibilitychange', cancel);
      start = performance.now();
      const tick = (now) => {
        if (btn.disabled || btn.hasAttribute('aria-busy') || !btn.isConnected || state.selectedKey !== owner ||
            state.drawerTab !== 'overview' || govReplay() || document.hidden) {
          cancel();
          return;
        }
        const pct = Math.min(1, (now - start) / holdMs);
        if (bar) bar.style.transform = 'scaleX(' + pct.toFixed(3) + ')';
        if (pct >= 1) {
          cancel();
          onComplete();
        } else {
          raf = requestAnimationFrame(tick);
        }
      };
      raf = requestAnimationFrame(tick);
    };

    btn.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || btn.disabled) return;
      startHold();
    });
    btn.addEventListener('pointerup', cancel);
    btn.addEventListener('pointerleave', cancel);
    btn.addEventListener('pointercancel', cancel);
    btn.addEventListener('keydown', (e) => {
      if (e.key === ' ' || e.key === 'Enter') {
        e.preventDefault();
        if (!e.repeat) startHold();
      }
    });
    btn.addEventListener('keyup', (e) => {
      if (e.key === ' ' || e.key === 'Enter') cancel();
    });
    btn.addEventListener('blur', cancel);
  }

  function renderDrawerLoadingSkeleton(msg = '正在读取进程详细信息...') {
    return `
      <div class="drawer-loading-box detail-loading-placeholder" role="status" aria-live="polite">
        <span>${esc(msg)}</span>
        <div class="drawer-skeleton-line"></div>
        <div class="drawer-skeleton-line short"></div>
      </div>
    `;
  }

  function renderHistoryDrawer(body, proc) {
    state.drawerFromHistory = true;
    const frame = state.snapshot;
    const ready = frame?.isReplay && (!state.replayTimestampMs || frame.timestampMs === state.replayTimestampMs);
    const row = ready && (frame.selectedProcess?.key === proc.key
      ? frame.selectedProcess : frame.processes?.find(p => p.key === proc.key));
    updateDrawerLocateButton(proc, null);
    setText('drawerProcName', proc.name);
    setText('drawerProcSub', 'PID ' + proc.pid + ' · ' + (ready ? window.CoreSpecHistory.timeLabel(frame) : '正在定位历史采样'));
    if (!row) {
      body.innerHTML = '<div class="inline-guide-bar">' +
        (ready ? '这次采样没有记录该进程。历史仅保留部分进程，不能据此判定它已退出。' : '正在读取历史采样…') + '</div>';
      return;
    }
    const liveAlive = ready && frame.selectedProcess?.key === proc.key
      ? frame.selectedLiveAlive
      : (ready && typeof frame.selectedLiveAlive === 'boolean' ? frame.selectedLiveAlive : null);
    const liveSwitchHtml = liveAlive === true
      ? '<div class="inline-guide-bar drawer-live-switch-bar"><span>历史快照 · 只读，该进程当前仍在运行。</span><button type="button" class="tool-btn primary" id="btnSwitchToLiveProc">切回实时查看此进程</button></div>'
      : liveAlive === false
        ? '<div class="inline-guide-bar">历史快照 · 只读。<div class="drawer-live-exited-note">该实例在最新采样中已退出</div></div>'
        : '<div class="inline-guide-bar">历史快照 · 只读，返回现场后可查看详情和操作。</div>';
    const items = [
      ['CPU 时间', row.ratesPending ? '—' : row.cpuPct.toFixed(2) + '%'],
      ['等效核心', row.ratesPending ? '—' : row.equivCores.toFixed(2)],
      ['估算效用', row.ratesPending ? '—' : cpuPercent(row.cpuUtilityPct), utilityExplanation],
      ['专用工作集', fmtMb(row.privateWsMb)],
      ['虚拟提交', fmtMb(row.commitMb)],
      ['提交倍率', fmtCommitRatio(row.commitRatio)],
      ['非环回收发', getProcessReplayNetFlags(frame).replayNetRecorded && normalizeCreateTime(row.createTime)
        ? fmtNetRateBytes(row.netDownBytesSec + row.netUpBytesSec) : '未记录'],
      ['读取', row.ratesPending ? '—' : row.ioReadMbSec.toFixed(2) + ' MiB/s'],
      ['写入', row.ratesPending ? '—' : row.ioWriteMbSec.toFixed(2) + ' MiB/s'],
      ['线程', row.threads], ['句柄', row.handles]
    ];
    body.innerHTML = liveSwitchHtml +
      '<div class="kv-grid">' + items.map(([label, value, hint]) =>
        '<div class="kv-box"' + (hint ? ' title="' + esc(hint) + '"' : '') +
        '><div class="kv-label">' + label + '</div><div class="kv-val mono">' +
        esc(String(value)) + '</div></div>').join('') + '</div>' +
      (row.description ? '<p class="mono">' + esc(row.description) + '</p>' : '');
    const switchBtn = document.getElementById('btnSwitchToLiveProc');
    if (switchBtn) {
      switchBtn.onclick = async () => {
        const pid = proc.pid;
        const ct = instanceTime(proc.createTime);
        const name = proc.name;
        await exitReplay({ resumeLive: true });
        if (pid > 0 && ct) openProcessByPid(pid, ct, name);
      };
    }
  }

  function renderDrawerTabContent() {
    const body = document.getElementById('drawerBody');
    const active = document.activeElement;
    const sameOwner = body?.dataset.ownerKey === state.selectedKey;
    const inside = sameOwner && body?.contains(active);
    const group = inside && active.closest('#drawerPriorityCard .prio-group')?.id;
    const grid = inside && active.closest('#softSets, #affGrid')?.id;
    const cell = grid && (active.dataset.coreKey ? '[data-core-key="' + CSS.escape(active.dataset.coreKey) + '"]' :
      active.dataset.preset ? '[data-preset="' + CSS.escape(active.dataset.preset) + '"]' : '');
    if (body) body.dataset.ownerKey = state.selectedKey || '';
    renderDrawerBody(sameOwner);
    // Keep keyboard navigation in the inspector if the focused control was
    // rebuilt, disabled or removed. Never pull focus back from another view.
    if (!inside || document.activeElement !== document.body || !state.selectedKey) return;
    const host = group && document.getElementById(group);
    const candidates = [
      // A rebuilt info badge returns to its own replacement; otherwise badges
      // are not priority controls and never take the group's fallback.
      active.dataset?.info && body.querySelector('.info-tip[data-info="' + CSS.escape(active.dataset.info) + '"]'),
      host && host.querySelector('[data-pending], [aria-checked="true"]'),
      host && host.querySelector('[tabindex="0"]:not(.info-tip), button:enabled:not(.info-tip)'),
      cell && document.getElementById(grid)?.querySelector(cell),
      active.id && document.getElementById(active.id),
      active.id === 'btnDrawerCmdElev' && document.getElementById('dtabFiles'),
      document.getElementById('copyScheduling'), document.getElementById('copyAffinity'),
      document.getElementById('btnRefreshDrawer'),
      document.getElementById('btnCloseDrawer'), document.getElementById('inspectorDrawer')
    ];
    for (const el of candidates) {
      if (!el || el.disabled || !el.getClientRects().length) continue;
      el.focus({ preventScroll: true });
      if (document.activeElement !== el) continue;
      if (body.contains(el)) el.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
      break;
    }
  }

  function renderDrawerBody(sameOwner) {
    destroyDrawerSegs();
    window.CoreSpecInfoTips?.dismiss(document.getElementById('drawerBody'));
    const body = document.getElementById('drawerBody');
    const p = drawerPresentation(state.selectedProc);
    const d = state.selectedDetail;
    if (!body || !p) return;

    const isReplay = govReplay();
    const detailOnly = p.projectionPending && p.projectionMissing && sameProcess(p, d);
    for (const id of ['drawerTabs', 'drawerRiskTag', 'drawerRiskDot']) {
      document.getElementById(id).hidden = isReplay || Boolean(p.projectionPending && !(detailOnly && id === 'drawerTabs'));
    }
    body.setAttribute('aria-busy', String(!isReplay && state.detailLoading));
    const refresh = document.getElementById('btnRefreshDrawer');
    const retired = p.rowState === 'grace_exited' || state.terminatedKeys.has(p.key);
    if ((isReplay || retired) && document.activeElement === refresh)
      document.getElementById('btnCloseDrawer').focus({ preventScroll:true });
    refresh.hidden = isReplay;
    refresh.disabled = retired;
    // The last confirmed detail can survive a failed refresh. Never make it
    // look current on another tab, even if no privilege switch is possible.
    const stale = !retired && !isReplay && inspectionIssue && sameProcess(p, d);
    const reason = inspectionIssue === 'access_denied' ? '系统拒绝本次读取' : reasonText(inspectionIssue);
    const staleNotice = stale ? reason + '，进程详情保留上次读数。' : '';
    setText('drawerReadStatus', staleNotice);
    setBannerHiddenAnimated(document.getElementById('drawerReadStatus'), !stale);
    if (isReplay) {
      renderHistoryDrawer(body, p);
      return;
    }
    if (p.projectionPending && !detailOnly) {
      const message = p.rowState === 'grace_exited' ? '该进程实例已退出。' :
        p.projectionMissing && !state.detailLoading ? (inspectionIssue ? reasonText(inspectionIssue) + '。' : '') +
          '当前采样没有匹配的进程实例。可点右上角刷新，再次核对。' : '';
      body.innerHTML = message ? `<div class="inline-guide-bar" role="status">${message}</div>` :
        renderDrawerLoadingSkeleton('正在核对进程实例、占用和保护状态…');
      return;
    }
    const isExited = p.rowState === 'grace_exited' || d?.readReason === 'exited' || d?.commandLineDenyReason === 'exited';
    const guard = procGuard(p, d);
    const ctrlDisabled = Boolean(guard) || !d;
    const procObs = gov.obsStore?.getProcessObservation?.(p.pid, p.createTime) || null;
    const ruleElig = ruleCreationEligibility(p, d, procObs);
    const permanentBlocked = !ruleElig.allowed;
    const permanentNote = permanentBlocked
      ? `<div class="drawer-rule-elig-note">${esc(ruleElig.reason || '该目标受保护，无法新建自动治理规则。')}</div>`
      : ruleElig.recommendForceScope
        ? `<div class="drawer-rule-elig-note">${esc(ruleElig.reason || '该进程位于跨会话或需高权限边界，支持通过强制管理规则接管。')}${ruleElig.needsAdminHint ? '（保存后需以管理员身份运行核鉴方可生效）' : ''}</div>`
        : '';
    // A mismatched reply cannot supply a path. Only an empty editor remains
    // available, and only for a previously verified ordinary row.
    const blankDraft = inspectionIssue === 'detail_mismatch' && inspectionLock === reasonText(inspectionIssue) && !readOnlyOrigin &&
      p.riskLevel === 'L0' && !p.isCritical && !p.isSelfOrOwned && !p.projectionPending &&
      !isExited && !state.terminatedKeys.has(p.key) && p.pid > 4;
    const canNewPathRule = !govReadOnlyReason() && Boolean(state.governance) && (
      (ruleElig.allowed && (ruleElig.recommendForceScope || !ctrlDisabled)) ||
      (blankDraft && !window.CoreSpecRuleEditor.isProtectedName(p.name))
    );
    const newPathRuleLabel = ruleElig.allowed && ruleElig.recommendForceScope ? '新建强制管理规则…' : '按路径新建…';
    const eco = d?.isEcoMode;
    const ecoText = typeof eco === 'boolean' ? (eco ? '已开启' : '已关闭') : missingRead(d, 'isEcoMode');
    const boostText = readSwitch(d, 'priorityBoostDisabled', true);
    const readNotice = guard
      ? `<div class="inspect-readonly-note"><b>只读</b><span>${esc(guard)}${detailOnly ? ' · 缺少占用快照' : ''}</span></div>`
      : inspectionIssue ? `<div class="inspect-readonly-note"><span>详情${esc(reasonText(inspectionIssue))}，可刷新重试。</span></div>` : '';
    const needHold = !ctrlDisabled && [p.riskLevel, d?.riskLevel].some(level => level === 'L1' || level === 'L2');
    const drawerRecSlotHtml = '<div class="lx-status elev-recovery-bar" id="drawerRecoveryBar" role="alert" hidden></div>';
    const loadingBoxHtml = (state.detailLoading && !d)
      ? renderDrawerLoadingSkeleton('正在读取进程权限、线程、连接与命令行详情...')
      : '';

    if (state.drawerTab === 'overview') {
      body.innerHTML = `
        ${drawerRecSlotHtml}
        ${loadingBoxHtml}
        <div class="kv-grid">
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_CPU}<span title="${utilityExplanation}">CPU 时间 · 估算效用 <span id="dLiveCpuUtil"></span></span></div>
            <div class="kv-val mono" id="dLiveCpu"></div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveCpuBar" style="--lx-meter-fill-color:var(--viz-cpu-p)"></div></div>
          </div>
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_MEM}<span>物理内存 · 虚拟提交</span></div>
            <div class="kv-val mono" id="dLiveWs">${fmtMb(p.privateWsMb)} · 提交 ${fmtMb(p.commitMb)}</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveWsBar" style="--lx-meter-fill-color:var(--viz-mem-phys);transform:scaleX(${clamp((p.privateWsMb || 0) / Math.min(Math.max(1024, (state.snapshot?.memory?.physicalTotalGb || 16) * 1024), 8192), 0, 1).toFixed(3)})"></div></div>
          </div>
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_VOL}<span>磁盘 / 文件读写</span></div>
            <div class="kv-val mono" id="dLiveIo"></div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveIoBar" style="--lx-meter-fill-color:var(--viz-disk-read)"></div></div>
          </div>
          <button type="button" class="kv-box drawer-kpi-box" id="dKpiNetJump" style="text-align:left;cursor:pointer;" title="点击打开进程网络与连接详情">
            <div class="drawer-kpi-head">${METER_SVG_NET}<span>网络</span></div>
            <div class="kv-val mono" id="dLiveNet">${drawerNetReady(state.snapshot) ? `${fmtNetRateBytes((p.netDownBytesSec || 0) + (p.netUpBytesSec || 0), state.settings.netRateUnit)} · 详情 →` : '— · 查看连接 →'}</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveNetBar" style="--lx-meter-fill-color:var(--accent);transform:scaleX(${drawerNetReady(state.snapshot) ? logScaleNetBytes((p.netDownBytesSec || 0) + (p.netUpBytesSec || 0)).toFixed(3) : '0'})"></div></div>
          </button>
        </div>
        ${readNotice}
        <div id="drawerActions" class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">进程操作</div>
          <div class="card-sub">操作前会核对进程启动时间，防止误操作同名新进程</div>
          <div class="action-grid action-grid--3" style="margin-top:6px;">
            <button type="button" class="tool-btn" id="actSuspend" title="${p.isSuspended ? '恢复已挂起进程' : '挂起试探（可逆）'}" ${ctrlDisabled ? 'disabled' : ''}>${p.isSuspended ? (Icons ? Icons.svgMarkup('play', { size: 13 }) : '') + '恢复运行' : (Icons ? Icons.svgMarkup('pauseCircle', { size: 13 }) : '') + '挂起试探'}</button>
            <button type="button" class="tool-btn" id="actEco" ${ctrlDisabled || typeof eco !== 'boolean' ? 'disabled' : ''}>${typeof eco !== 'boolean' ? '效率模式待核实' : eco ? '关闭效率模式' : '开启效率模式'}</button>
            <button type="button" class="tool-btn" id="actTrim" ${ctrlDisabled ? 'disabled' : ''}>立即修剪工作集</button>
          </div>
          <div class="action-grid action-grid--danger">
            ${p.riskLevel === 'L1' && !isExited ? `<button type="button" class="tool-btn primary" id="actRestartExplorer" style="grid-column:1/-1;" ${ctrlDisabled ? 'disabled' : ''}>↻ 安全重启桌面外壳 (explorer.exe)</button>` : ''}
            <button type="button" class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKill" ${ctrlDisabled ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2 秒结束进程' : '结束进程'}</span>
            </button>
            <button type="button" class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKillTree" ${ctrlDisabled ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2 秒结束进程树' : '结束进程树'}</span>
            </button>
          </div>
          <div class="card-sub drawer-rules-divider">命中永久规则</div>
          <div class="gov-buttons gov-note" id="drawerRules"></div>
          ${permanentNote}
          <div class="gov-buttons">
            <button type="button" class="tool-btn" id="saveInstance" ${permanentBlocked || ctrlDisabled || !d || state.detailLoading ? 'disabled' : ''}>保存为同名永久规则</button>
            <button type="button" class="tool-btn" id="newPathRule" ${!canNewPathRule ? 'disabled' : ''}>${newPathRuleLabel}</button>
            <button type="button" class="tool-btn" id="manageRules">前往规则管理</button>
          </div>
        </div>
        <div class="card inspect-priority" id="drawerPriorityCard">
          <div class="inspect-priority-title"><strong>调度状态</strong><button type="button" id="copyScheduling" class="tool-btn">复制读数</button></div>
          <div class="prio-group" id="drawerCpuPrioGroup"></div>
          <div class="prio-group" id="drawerIoPrioGroup"></div>
          <div class="prio-group" id="drawerMemPrioGroup"></div>
          <div class="prio-group" id="drawerGpuPrioGroup"></div>
          <div class="inspect-modes"><span class="inspect-mode">效率模式 · ${esc(ecoText)}<i data-info-slot="drawer.eco"></i></span><span class="inspect-mode">动态优先级提升 · ${esc(boostText)}<i data-info-slot="drawer.boost"></i></span></div>
          <div class="gov-tools">
          <button type="button" class="tool-btn" id="actBoost" ${ctrlDisabled || d?.priorityBoostDisabled == null ? 'disabled' : ''}>切换动态提升</button></div>
        </div>
      `;

      if (detailOnly) body.querySelector('.kv-grid').remove();
      else patchDrawerRates(p, true);
      body.querySelectorAll('[data-info-slot]').forEach(slot => {
        const tip = window.CoreSpecInfoTips?.create(slot.dataset.infoSlot);
        if (tip) slot.replaceWith(tip); else slot.remove();
      });
      const priorityCard = document.getElementById('drawerPriorityCard');
      priorityCard.dataset.key = p.key;
      if (guard) {
        priorityCard.classList.add('inspect-priority-readonly');
        const actions = document.getElementById('drawerActions');
        actions.before(priorityCard);
        actions.classList.add('inspect-disabled-actions');
      }
      document.getElementById('copyScheduling').onclick = () => {
        const lines = Array.from(priorityCard.querySelectorAll('.prio-group-head'),
          head => head.firstElementChild.textContent + '：' + head.lastElementChild.textContent);
        const note = staleNotice ? [staleNotice] : inspectionIssue && guard ? [guard] : [];
        copyTextWithToast([`${p.name} · PID ${p.pid}`, ...note, ...lines, '效率模式：' + ecoText,
          '动态优先级提升：' + boostText].join('\n'));
      };
      populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);

      const handleDrawerControlOutcome = (res) => {
        if (isElevatableError(res)) {
          state.drawerRecovery = {
            tone: 'warning',
            message: res.message || `对「${p.name}」执行此操作需要管理员权限。`,
            ctaLabel: '切换为管理员继续',
            showElevate: true,
            dismissible: true,
            handoffOverrides: {
              selectedPid: p.pid,
              selectedCreateTime: normalizeCreateTime(p.createTime),
              drawerTab: state.drawerTab,
              highlightTarget: { kind: 'process', id: String(p.pid), label: p.name }
            },
            onDismiss: () => {
              state.drawerRecovery = null;
              populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
            }
          };
          populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);
          return true;
        }
        if (isElevatedKernelProtectedError(res)) {
          state.drawerRecovery = {
            tone: 'info',
            message: '当前已为管理员权限，该对象受系统内核级保护，无法修改或结束',
            showElevate: false,
            dismissible: true,
            onDismiss: () => {
              state.drawerRecovery = null;
              populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
            }
          };
          populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);
          return true;
        }
        return false;
      };

      const runCtrl = (cmd, payload, { restoringGpu = false } = {}) => {
        if (!sameProcess(p, state.selectedProc) || d !== state.selectedDetail) return;
        const guard = procGuard(state.selectedProc, d);
        if (guard) return showToast(guard, 'warn');
        if (cmd === 'process.setGpuPriority' && (d?.gpuPriorityReadOnly || !d)) return;
        if (processActions.pending(cmd, p)) return;
        const isTermination = processActions.terminating(cmd);
        const request = inspectRequestSeq;
        const group = priorityGroups[cmd];
        const write = group && beginPriorityWrite(group, payload.level ?? payload.priority);
        if (group && !write) return;
        const ctrlPromise = processActions.submit(cmd, payload).then(res => {
          const currentRequest = group ? finishPriorityWrite(group, write) : request === inspectRequestSeq;
          const stillCurrent = currentRequest && sameProcess(p, state.selectedProc) && !govReplay();
          // A submitted SET whose GET failed isn't a rejected SET. A bridge
          // timeout also leaves the outcome unknown. Never retry the write.
          const uncertain = group && ['READBACK_UNVERIFIED', 'TIMEOUT'].includes(res.errorCode);
          if (stillCurrent && group && (res.ok || uncertain))
            recordPriorityReadback(cmd, p, res, restoringGpu);
          const origin = !sameProcess(p, state.selectedProc) ? `${p.name} · PID ${p.pid}：` : '';
          const tone = uncertain || res.errorCode === 'TIMEOUT' || (res.ok && (res.data?.downgraded || res.data?.readbackVerified === false))
            ? 'warn' : res.ok ? 'ok' : 'err';
          showToast(origin + (res.message || (res.ok ? '操作成功' : res.errorCode)), tone);
          if (!res.ok) {
            if (uncertain && stillCurrent) refreshSelectedDrawerDetail();
            else if (!acknowledgeExit(p, res.errorCode) && stillCurrent) handleDrawerControlOutcome(res);
            return res;
          }

          if (stillCurrent && res.data?.downgraded === true) {
            handleDrawerControlOutcome(res);
          } else if (stillCurrent) {
            state.drawerRecovery = null;
            populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
          }

          if (isTermination) {
            applyTermination(p);
          } else {
            if (cmd === 'process.suspend') {
              p.isSuspended = true;
              if (!govReplay() && sameProcess(p, state.selectedProc)) state.selectedProc.isSuspended = true;
              syncLocalSuspendedLedger(p, true);
            } else if (cmd === 'process.resume') {
              p.isSuspended = false;
              if (!govReplay() && sameProcess(p, state.selectedProc)) state.selectedProc.isSuspended = false;
              syncLocalSuspendedLedger(p, false);
            } else if (cmd === 'process.setEcoMode') {
              p.isEcoMode = Boolean(payload.enable);
              if (!govReplay() && sameProcess(p, state.selectedProc)) state.selectedProc.isEcoMode = p.isEcoMode;
            }

            if (stillCurrent) {
              updateDrawerHeader(state.selectedProc);
              refreshSelectedDrawerDetail();
            }
            syncHostViewState();
          }
          return res;
        });
        lastDrawerControlPromise = ctrlPromise;
        return ctrlPromise;
      };

      document.getElementById('dKpiNetJump')?.addEventListener('click', () => switchDrawerTab('net'));
      bindAdvanced(body, p, d, ctrlDisabled, runCtrl);
      syncActionButtons();
      const ct = normalizeCreateTime(p.createTime);
      const btnSusp = document.getElementById('actSuspend');
      if (btnSusp && !ctrlDisabled) {
        btnSusp.addEventListener('click', () => runCtrl(p.isSuspended ? 'process.resume' : 'process.suspend', { pid: p.pid, createTime: ct, name: p.name }));
      }
      const btnEco = document.getElementById('actEco');
      if (btnEco && !ctrlDisabled && typeof eco === 'boolean') {
        btnEco.addEventListener('click', () => runCtrl('process.setEcoMode', { pid: p.pid, createTime: ct, name: p.name, enable: !eco }));
      }
      const btnExp = document.getElementById('actRestartExplorer');
      if (btnExp && !ctrlDisabled) {
        btnExp.addEventListener('click', () => confirmGovAction(btnExp,
          '确定安全重启桌面外壳（explorer.exe）？任务栏将短暂刷新，已打开的文件夹窗口会关闭。',
          '确认重启外壳', () => runCtrl('process.restartExplorer', { pid: p.pid, createTime: ct })));
      }

      const btnKill = document.getElementById('actKill');
      const btnKillTree = document.getElementById('actKillTree');
      if (needHold) {
        bindHoldButton(btnKill, 1200, () => runCtrl('process.terminate', { pid: p.pid, createTime: ct, name: p.name }));
        bindHoldButton(btnKillTree, 1200, () => runCtrl('process.terminateTree', { pid: p.pid, createTime: ct, name: p.name }));
      } else if (!ctrlDisabled) {
        btnKill?.addEventListener('click', () => runCtrl('process.terminate', { pid: p.pid, createTime: ct, name: p.name }));
        btnKillTree?.addEventListener('click', () => runCtrl('process.terminateTree', { pid: p.pid, createTime: ct, name: p.name }));
      }
    } else if (state.drawerTab === 'affinity') {
      if (state.detailLoading && !d) {
        body.innerHTML = `
          ${drawerRecSlotHtml}
          ${renderDrawerLoadingSkeleton('正在读取处理器亲和性掩码...')}
        `;
        populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);
        return;
      }

      const topo = getNormalizedTopology();
      const cores = state.snapshot?.cpu?.cores || [];
      const coreCount = topo.length || cores.length;
      const validDetail = sameProcess(p, d);
      if (validDetail && !ownsAffinityDraft(affinityDraft)) {
        const ids = readCpuSets(d);
        state.affinityDraftMask = parseBigIntSafe(d.affinityMask);
        affinityDraft = { key:p.key, pid:p.pid, createTime:normalizeCreateTime(p.createTime),
          mask:state.affinityDraftMask, ids, appliedIds:ids, mode:'custom', version:0 };
      }
      const draft = affinityDraft;
      const measured = parseBigIntSafe(d?.affinityMask);
      const sysMask = parseBigIntSafe(d?.systemAffinityMask);
      const maskUnavailable = !validDetail || !measured || !sysMask;
      const groupUnknown = !maskUnavailable && !singleMaskGroup(topo, measured | sysMask);
      const affDisabled = ctrlDisabled || maskUnavailable || groupUnknown;
      const mask = affDisabled ? measured : state.affinityDraftMask || measured;
      const displayMask = value => value > 0n ? '0x' + value.toString(16).toUpperCase() : missingRead(d, 'affinityMask');
      const setIds = validDetail ? readCpuSets(d) : null;

      body.innerHTML = `
        ${drawerRecSlotHtml}
        ${readNotice}
        ${permanentNote}
        <div class="card" id="softSets"></div>
        <div class="card">
          <div class="card-title">CPU 硬亲和性 · 强制核心掩码</div>
          <div class="card-sub">硬亲和性优先级高于 CPU Sets 软亲和性。</div>
          ${groupUnknown ? '<div class="code-box">单个掩码无法确认处理器组，可查看 CPU Sets。</div>' : ''}
          <div class="card-sub">共 ${coreCount} 个逻辑核心 · 系统允许 <span class="mono">${esc(displayMask(sysMask))}</span></div>
          <div class="card-sub">${affDisabled ? '当前掩码' : '当前选择'} <span class="mono" id="affMaskLabel">${esc(displayMask(mask))}</span>${!affDisabled && draft?.maskUnverified ? ' · 提交后未核验' : ''}</div>
          <div class="cp-host" id="affGrid"></div>
          <div class="gov-buttons">
            <button type="button" class="tool-btn primary" id="affApply" ${affDisabled ? 'disabled' : ''}>应用设定</button>
            <button type="button" class="tool-btn" id="saveHardMask" ${permanentBlocked || affDisabled ? 'disabled' : ''}>保存硬掩码到同名规则</button>
          </div>
        </div>
      `;

      const note = body.querySelector('.inspect-readonly-note');
      if (note && ctrlDisabled && validDetail) {
        const copy = document.createElement('button');
        copy.type = 'button';
        copy.id = 'copyAffinity';
        copy.className = 'tool-btn';
        copy.textContent = '复制读数';
        copy.onclick = () => copyTextWithToast([
          p.name + ' · PID ' + p.pid, ...(staleNotice ? [staleNotice] : []),
          'CPU Sets ID：' + (setIds ? setIds.join(', ') || '未绑定' : missingRead(d, 'defaultCpuSetIds')),
          '当前掩码：' + displayMask(measured), '系统允许：' + displayMask(sysMask)
        ].join('\n'));
        note.append(copy);
      }

      const applyAffinityRecovery = (res, fallbackMsg) => {
        if (res.ok) {
          state.drawerRecovery = null;
          populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
          return;
        }
        if (isElevatableError(res)) {
          state.drawerRecovery = {
            tone: 'warning',
            message: res.message || fallbackMsg,
            ctaLabel: '切换为管理员继续',
            showElevate: true,
            dismissible: true,
            handoffOverrides: {
              selectedPid: p.pid,
              selectedCreateTime: normalizeCreateTime(p.createTime),
              drawerTab: 'affinity',
              highlightTarget: { kind: 'process', id: String(p.pid), label: p.name }
            },
            onDismiss: () => {
              state.drawerRecovery = null;
              populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
            }
          };
          populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);
        } else if (isElevatedKernelProtectedError(res)) {
          state.drawerRecovery = {
            tone: 'info',
            message: '当前已为管理员权限，该对象受系统内核级保护，无法修改或结束',
            showElevate: false,
            dismissible: true,
            onDismiss: () => {
              state.drawerRecovery = null;
              populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
            }
          };
          populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);
        }
      };

      bindSoftSets(p, draft, topo, ctrlDisabled || !validDetail || !setIds, setIds, res => applyAffinityRecovery(res, `调整「${p.name}」CPU Sets 软亲和性需要管理员权限。`));

      if (!maskUnavailable && !groupUnknown) {
        window.CoreSpecCorePicker?.mountCoreGrid(document.getElementById('affGrid'), {
          topology: topo,
          selectedMask: mask,
          allowedMask: sysMask,
          disabled: affDisabled, readOnly: affDisabled,
          minSelected: 1,
          showPresets: true,
          showClear: false,
          presetIds: { all: 'affAll', p: 'affOnlyP', e: 'affOnlyE' },
          showSummary: true,
          showMaskInSummary: true,
          onMinSelectedReject: () => showToast('至少保留 1 颗核心，不能全部取消勾选', 'warn'),
          onChange: st => {
            if (ownsAffinityDraft(draft) && st.mask != null && st.mask > 0n) {
              state.affinityDraftMask = st.mask;
              setText('affMaskLabel', st.hexMask);
            }
          }
        });
      }

      if (!permanentBlocked && !affDisabled) govEl('saveHardMask').onclick = () => {
        const curMask = state.affinityDraftMask || mask;
        saveInstanceRule(p, { affinityMask: '0x' + curMask.toString(16).toUpperCase(), affinityGroup: 0 });
      };
      populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);

      syncAffinityAction(govEl('affApply'), draft, false, affDisabled);
      if (!affDisabled) {
        govEl('affApply').onclick = () => applyAffinitySelection(p, draft, false,
          res => applyAffinityRecovery(res, `调整「${p.name}」核心亲和性需要管理员权限。`));
      }
    } else if (state.drawerTab === 'net') {
      // A late inspection or a pause must not replace the focused scroller.
      if (!sameOwner || !body.querySelector('.drawer-net-pane')) {
        body.innerHTML = drawerNetwork.pane;
        document.getElementById('btnDrawerNetElev').addEventListener('click', () => switchForRead(p, 'net'));
      }
      patchDrawerNetLive(p, state.snapshot, true);
    } else if (state.drawerTab === 'svc') {
      if (state.detailLoading && !d) {
        body.innerHTML = `${renderDrawerLoadingSkeleton('正在读取进程承载的系统服务...')}`;
        return;
      }
      if (!Array.isArray(d?.services) || d.readReason === 'exited' || d.readReason === 'unverified') {
        body.innerHTML = '<div class="code-box">系统服务 ' + esc(missingRead(d, 'services')) + '</div>';
        return;
      }
      const svcs = d.services;
      body.innerHTML = `
        <div class="card" style="padding:10px 12px;display:flex;flex-direction:column;gap:8px;">
          <div class="card-title" style="font-size:12.5px;">承载的系统服务 (${svcs.length})</div>
          ${svcs.length ? svcs.map(name => `<div class="gov-tools" style="padding:4px 0;border-top:1px solid var(--border);">
            <span class="mono">${esc(name)}</span>
            <button type="button" class="tool-btn" data-jump-svc="${esc(name)}">在服务页查看 →</button>
          </div>`).join('') : '<div class="code-box">该进程未承载独立 Windows 系统服务</div>'}
        </div>
      `;
      body.querySelectorAll('[data-jump-svc]').forEach(btn => btn.addEventListener('click', () => {
        const sName = btn.dataset.jumpSvc || '';
        closeInspectorDrawer(false);
        state.serviceSearch = sName;
        const se = document.getElementById('serviceSearch');
        if (se) se.value = sName;
        switchView('startup');
        setStartupSubTab('services');
        se?.focus({ preventScroll: true });
        se?.select();
      }));
    } else if (state.drawerTab === 'files') {
      if (state.detailLoading && !d) {
        body.innerHTML = `
          ${renderDrawerLoadingSkeleton('正在读取可执行文件路径与命令行参数...')}
        `;
        return;
      }
      const exePath = d?.exePath || p.exePath || '';
      const denyReason = commandReason(d);
      let cmdLine = d?.commandLine || (d?.commandLine === '' && denyReason === 'none' && d.readReason === 'ok'
        ? '此进程的启动命令行为空。' : missingRead(d, 'commandLine'));
      if (denyReason === 'kernel_pseudo') cmdLine = '系统内核进程，无磁盘启动命令行';
      else if (denyReason === 'exited') cmdLine = '进程已退出，命令行已不可读取';
      else if (denyReason === 'access_denied') {
        cmdLine = state.isElevated
          ? '已使用管理员权限，系统仍拒绝读取启动命令行。'
          : '当前权限无法读取启动命令行。';
      }

      body.innerHTML = `
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">发布者与文件描述</div>
          <div class="kv-grid" style="margin-top:6px;">
            <div class="kv-box"><div class="kv-label">发布者</div><div class="kv-val" style="font-size:12.5px;">${esc(d?.publisher || p.publisher || '未知')}</div></div>
            <div class="kv-box"><div class="kv-label">文件描述</div><div class="kv-val" style="font-size:12.5px;">${esc(d?.description || p.description || '-')}</div></div>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">可执行文件完整路径</div>
          <div class="code-box">${esc(exePath || missingRead(d, 'exePath'))}</div>
          <div style="display:flex;gap:8px;margin-top:6px;">
            <button type="button" class="tool-btn" id="btnOpenLoc" ${!exePath ? 'disabled' : ''}>在文件资源管理器中打开</button>
            <button type="button" class="tool-btn" id="btnCopyCmd" ${!d?.commandLine || denyReason !== 'none' ? 'disabled' : ''}>复制命令行</button>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">启动命令行</div>
          <div class="code-box">${esc(cmdLine || '(空)')}</div>
          <div class="lx-status elev-recovery-bar" id="drawerCmdElevateBar" role="alert" style="margin-top:6px;" hidden></div>
        </div>
      `;

      const cmdBar = document.getElementById('drawerCmdElevateBar');
      if (!state.isElevated && commandRetryTarget(p, d)) {
        const limit = readSwitchLimit(p);
        populateRecoveryBar(cmdBar, {
          tone:'info', role:'status', showElevate:!limit,
          message:limit || '切换后会重启核鉴并重试，系统仍可能拒绝。',
          onElevate:() => switchForRead(p, 'files')
        });
        if (!limit) {
          const button = cmdBar.querySelector('button');
          button.id = 'btnDrawerCmdElev';
          patchReadSwitch(button);
        }
      }

      document.getElementById('btnOpenLoc')?.addEventListener('click', () => {
        Bridge.invoke('process.openLocation', { exePath }).then(res => showToast(res.message, res.ok ? 'ok' : 'err'));
      });
      document.getElementById('btnCopyCmd')?.addEventListener('click', () => {
        if (navigator.clipboard && d?.commandLine) {
          navigator.clipboard.writeText(d.commandLine).then(() => showToast('已复制命令行至剪贴板', 'ok')).catch(() => showToast('复制失败', 'warn'));
        }
      });
    } else {
      const critical = d?.isCritical;
      const critText = typeof critical === 'boolean' ? (critical ? '是' : '否') : missingRead(d, 'isCritical');
      body.innerHTML = `
        ${loadingBoxHtml}
        <div class="kv-grid">
          <div class="kv-box"><div class="kv-label">进程标识</div><div class="kv-val mono" style="font-size:12px;">PID ${p.pid} · 启动 ${fmtFileTime(p.createTime)}</div></div>
          <div class="kv-box"><div class="kv-label">风险等级 / 系统关键进程</div><div class="kv-val">${esc(inspectedRisk(p,d))} · ${esc(critText)}</div></div>
          <div class="kv-box"><div class="kv-label">Windows 进程保护</div><div class="kv-val">${esc(readSwitch(d,'isWindowsProtected'))}</div></div>
          <div class="kv-box"><div class="kv-label">物理内存 / 总工作集</div><div class="kv-val mono">${detailOnly ? '—' : fmtMb(p.privateWsMb) + ' / ' + fmtMb(p.workingSetMb)}</div></div>
          <div class="kv-box"><div class="kv-label">虚拟提交 / 提交倍率</div><div class="kv-val mono">${detailOnly ? '—' : fmtMb(p.commitMb) + ' (' + fmtCommitRatio(p.commitRatio) + ')'}</div></div>
          <div class="kv-box"><div class="kv-label">线程 / 句柄 / 基础优先级</div><div class="kv-val mono">${p.threads ?? '—'} / ${p.handles ?? '—'} / ${p.basePriority ?? '—'}</div></div>
          <div class="kv-box"><div class="kv-label">当前运行状态</div><div class="kv-val">${isExited ? '已退出' : p.isSuspended ? '已挂起' : '效率模式 · ' + esc(ecoText)}</div></div>
        </div>
      `;
    }
  }

  // ---------- Secondary Tables Rendering via DataTableController (Keyed Patch + .col-filler) ----------
  function syncSecondaryRowColumns(entry, visCols, createCellFn) {
    const { tr, cells, fillerTd } = entry;
    const visSet = new Set(visCols.map(c => c.id));
    for (const [id, td] of cells.entries()) {
      if (!visSet.has(id)) {
        if (td.parentNode === tr) tr.removeChild(td);
        cells.delete(id);
      }
    }
    if (fillerTd.parentNode !== tr || tr.lastElementChild !== fillerTd) {
      tr.appendChild(fillerTd);
    }
    let expected = tr.firstElementChild;
    for (const col of visCols) {
      let td = cells.get(col.id);
      if (!td) {
        td = createCellFn(col);
        if (col.align === 'right' && !td.classList.contains('num-col')) td.classList.add('num-col');
        cells.set(col.id, td);
      }
      if (td !== expected) {
        tr.insertBefore(td, expected || fillerTd);
      } else {
        expected = expected.nextElementSibling;
      }
    }
  }

  function patchKeyedTableBody(tbodyId, tableCtrl, rowsData, keyFn, createCellFn, updateCellFn, opts = {}) {
    const tbody = document.getElementById(tbodyId);
    if (!tbody || !tableCtrl) return;
    const visCols = tableCtrl.getVisibleColumns();
    const list = Array.isArray(rowsData) ? rowsData : [];

    let rowMap = keyedTableRows.get(tbodyId);
    if (!rowMap) {
      rowMap = new Map();
      keyedTableRows.set(tbodyId, rowMap);
    }

    if (list.length === 0) {
      rowMap.clear();
      if (opts.heatPrefix) clearHeatBucket(opts.heatPrefix);
      if (opts.externalEmptyEl) {
        tbody.replaceChildren();
        opts.externalEmptyEl.hidden = false;
        if (opts.emptyMsgEl) opts.emptyMsgEl.textContent = opts.emptyText || '';
        if (opts.clearBtnEl) opts.clearBtnEl.classList.toggle('primary', Boolean(opts.restored));
      } else {
        tbody.innerHTML = `<tr><td colspan="${Math.max(1, visCols.length + 1)}" style="color:var(--text-muted);">${esc(opts.emptyText || '暂无数据')}</td></tr>`;
      }
      return;
    }

    if (opts.externalEmptyEl) opts.externalEmptyEl.hidden = true;
    const stalePlaceholder = tbody.querySelector('tr > td[colspan]')?.parentNode;
    if (stalePlaceholder) tbody.removeChild(stalePlaceholder);

    const activeKeys = new Set();
    let prevNode = null;

    for (let idx = 0; idx < list.length; idx++) {
      const item = list[idx];
      const rKey = String(keyFn(item, idx));
      activeKeys.add(rKey);

      let entry = rowMap.get(rKey);
      if (!entry) {
        const tr = document.createElement('tr');
        const fillerTd = document.createElement('td');
        fillerTd.className = 'col-filler';
        fillerTd.setAttribute('aria-hidden', 'true');
        tr.appendChild(fillerTd);
        entry = { tr, cells: new Map(), fillerTd };
        rowMap.set(rKey, entry);
      }
      entry.tr._item = item;
      if (opts.onRowBind) opts.onRowBind(entry.tr, item, idx);

      syncSecondaryRowColumns(entry, visCols, createCellFn);
      for (const col of visCols) {
        const td = entry.cells.get(col.id);
        if (td) updateCellFn(col.id, td, item, idx, entry.tr);
      }

      const expectedNext = prevNode ? prevNode.nextSibling : tbody.firstChild;
      if (entry.tr !== expectedNext) {
        tbody.insertBefore(entry.tr, expectedNext);
      }
      prevNode = entry.tr;
    }

    for (const [k, entry] of rowMap.entries()) {
      if (!activeKeys.has(k)) {
        if (entry.tr.parentNode === tbody) tbody.removeChild(entry.tr);
        rowMap.delete(k);
        if (opts.heatPrefix) deleteHeatRow(opts.heatPrefix, k);
      }
    }
  }

  function sortItems(items, sortBy, sortDesc, getters) {
    const getter = getters[sortBy];
    if (!getter) return items.slice();
    const dir = sortDesc ? -1 : 1;
    return items.slice().sort((a, b) => {
      const va = getter(a);
      const vb = getter(b);
      if (va == null || vb == null) return Number(va == null) - Number(vb == null);
      if (typeof va === 'number' && typeof vb === 'number') {
        return (va - vb) * dir;
      }
      return String(va ?? '').localeCompare(String(vb ?? ''), 'zh-CN', { numeric: true }) * dir;
    });
  }

  function copyTextWithToast(text, label = '已复制到剪贴板') {
    if (!text) return;
    if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
      navigator.clipboard.writeText(String(text))
        .then(() => showToast(label, 'ok'))
        .catch(() => showToast('复制到剪贴板失败', 'warn'));
    } else {
      showToast('当前环境不支持剪贴板写入', 'warn');
    }
  }

  function clearServiceRefreshTimers() {
    if (serviceRefreshTimers.length) {
      serviceRefreshTimers.forEach(t => clearTimeout(t));
      serviceRefreshTimers = [];
    }
  }

  function scheduleServiceRefreshBackoff() {
    clearServiceRefreshTimers();
    [300, 700, 1400].forEach(delay => {
      const tid = setTimeout(() => {
        if (state.activeView === 'startup') loadStartupAndServices();
      }, delay);
      serviceRefreshTimers.push(tid);
    });
  }

  function applyTruncatedTooltip(el, getText) {
    if (!el || el._truncTooltipBound) return;
    el._truncTooltipBound = true;
    Portal.attachTooltip(el, getText || (() => el.textContent || ''), {
      shouldShow: (target) => Portal.isElementTruncated(target),
      delayMs: 360,
      preferY: 'top'
    });
  }

  function updateHardwareThermalSummary(snap) {
    if (!snap) return;
    const gpuEl = document.getElementById('hwThermalGpuVal');
    const diskEl = document.getElementById('hwThermalDiskVal');
    const cpuEl = document.getElementById('hwThermalCpuVal');
    const srcTag = document.getElementById('hwThermalSourceTag');
    const helpBtn = document.getElementById('btnHwThermalHelp');
    if (helpBtn) helpBtn.hidden = false;

    const gpus = snap.gpu?.devices || [];
    const gpuTemps = gpus.map(g => g.sensors?.tempC ?? g.tempC).filter(v => v != null && Number.isFinite(v));
    const maxGpuTemp = gpuTemps.length ? Math.max(...gpuTemps) : null;
    if (gpuEl) {
      const txt = maxGpuTemp != null ? `${Math.round(maxGpuTemp)} °C` : '—';
      if (gpuEl.textContent !== txt) gpuEl.textContent = txt;
      gpuEl.style.color = maxGpuTemp == null ? 'var(--text-muted)'
        : (maxGpuTemp >= 85 ? 'var(--danger)' : (maxGpuTemp >= 75 ? 'var(--warning)' : ''));
    }

    const drives = snap.disk?.drives || [];
    const diskTemps = drives.filter(d => d.tempC != null && Number.isFinite(d.tempC));
    const maxDisk = diskTemps.length ? diskTemps.reduce((a, b) => (b.tempC > a.tempC ? b : a), diskTemps[0]) : null;
    const hasDiskElevReq = canOfferDiskElevation(snap) && drives.some(diskNeedsElevation);
    if (diskEl) {
      const txt = maxDisk ? `${Math.round(maxDisk.tempC)} °C` : (hasDiskElevReq ? '需提权' : '—');
      if (diskEl.textContent !== txt) diskEl.textContent = txt;
      if (maxDisk) {
        const crit = maxDisk.tempCriticalC || 70;
        const warn = maxDisk.tempWarningC || 55;
        diskEl.style.color = maxDisk.tempC >= crit ? 'var(--danger)' : (maxDisk.tempC >= warn ? 'var(--warning)' : '');
      } else {
        diskEl.style.color = hasDiskElevReq ? 'var(--warning)' : 'var(--text-muted)';
      }
    }

    const cpu = snap.cpu;
    const coreTemps = (cpu?.cores || []).map(c => c.tempC).filter(v => v != null && Number.isFinite(v));
    const maxCpuTemp = coreTemps.length ? Math.max(...coreTemps)
      : (cpu?.packageTempC != null && Number.isFinite(cpu.packageTempC) ? cpu.packageTempC : null);
    if (cpuEl) {
      const txt = maxCpuTemp != null ? `${Math.round(maxCpuTemp)} °C` : '—';
      if (cpuEl.textContent !== txt) cpuEl.textContent = txt;
      cpuEl.style.color = maxCpuTemp == null ? 'var(--text-muted)'
        : (maxCpuTemp >= 90 ? 'var(--danger)' : (maxCpuTemp >= 78 ? 'var(--warning)' : ''));
    }

    if (srcTag) {
      const parts = [];
      const hasNvml = gpus.some(g => g.sensors?.source === 'nvml' || g.tempSource === 'nvml' || (g.tempC != null && /nvml/i.test(g.source || '')));
      if (gpuTemps.length) parts.push(hasNvml ? 'NVML' : 'GPU 只读');
      if (diskTemps.length) parts.push('Windows 盘温');
      else if (hasDiskElevReq) parts.push('盘温需提权');
      if (cpu?.tempSource === 'hwinfo') parts.push('HWiNFO 共享内存');
      else if (cpu?.tempSource === 'afterburner') parts.push('MSI Afterburner 共享内存');
      else if (cpu?.tempSource === 'acpi_zone') parts.push('ACPI 热区');
      else parts.push('零驱动策略');
      const nextSrc = parts.join(' · ');
      if (srcTag.textContent !== nextSrc) srcTag.textContent = nextSrc;
    }
  }

  function canOfferDiskElevation(snap) {
    return !state.isElevated && !snap?.isReplay && state.streamState !== 'REPLAY';
  }

  function diskNeedsElevation(drive) {
    return drive.tempStatus === 'elevation_required' && !Number.isFinite(drive.tempC);
  }

  function openHwThermalHelpPopover(anchorEl) {
    if (!anchorEl) return;
    const drives = state.snapshot?.disk?.drives || [];
    const hasDiskElevReq = canOfferDiskElevation(state.snapshot) && drives.some(diskNeedsElevation);
    const cpuSrc = state.snapshot?.cpu?.tempSource || 'unavailable';
    const wrap = document.createElement('div');
    wrap.style.cssText = 'width:348px;display:flex;flex-direction:column;gap:8px;font-size:12px;line-height:1.55;';
    wrap.innerHTML = `
      <div style="font-weight:600;color:var(--text);">温度读数从哪里来？</div>
      <div style="color:var(--text-muted);">
        核鉴不安装额外的内核驱动。读数取决于设备、驱动和权限；回放只显示当时采到的数据。
      </div>
      <div class="code-box" style="font-size:11.5px;line-height:1.55;">
        <div><strong>处理器</strong>：优先使用 HWiNFO 共享读数，其次尝试 MSI Afterburner（<span class="mono">MAHMSharedMemory</span>）只读共享内存，最后显示 Windows ACPI 热区。热区不是单个核心温度。当前来源：<span class="mono">${esc(cpuSrc)}</span>。</div>
        <div style="margin-top:4px;"><strong>磁盘</strong>：通过 Windows 读取设备或控制器报告的温度。部分设备需要管理员权限，也有设备不提供读数。</div>
        <div style="margin-top:4px;"><strong>显卡</strong>：仅显示能匹配到当前显卡的传感器读数。没有温度时，利用率仍可单独显示。</div>
      </div>
      ${hasDiskElevReq ? `<div style="display:flex;justify-content:flex-end;"><button type="button" class="tool-btn primary" id="popBtnElevTemp">切换为管理员读取盘温</button></div>` : ''}
    `;
    wrap.querySelector('#popBtnElevTemp')?.addEventListener('click', () => {
      if (!canOfferDiskElevation(state.snapshot) ||
          !state.snapshot?.disk?.drives?.some(diskNeedsElevation)) return;
      Portal.closeAllPopups({ restoreFocus: false });
      triggerElevatedRelaunch({ activeView: 'hardware' });
    });
    Portal.openPopover({
      anchorEl,
      triggerEl: anchorEl,
      toggle: true,
      draggable: true,
      preferY: 'bottom',
      preferX: 'right',
      offset: 8,
      pad: 12,
      readFirst: true,
      ariaLabel: '温度读数来源',
      content: wrap
    });
  }

  function syncHwCoreTempColumnVisibility(cpu) {
    const coreCtrl = tables.hwCores;
    if (!coreCtrl || typeof coreCtrl.setColumnHidden !== 'function') return;
    const cores = cpu?.cores || [];
    const hasAnyCoreTemp = cores.some(c => c.tempC != null && Number.isFinite(c.tempC));
    const hasSource = Boolean(cpu?.tempSource && cpu.tempSource !== 'unavailable');
    const shouldHide = cores.length > 0 && !hasAnyCoreTemp && !hasSource;

    syncingHwCoreTempCol = true;
    try {
      if (shouldHide) {
        if (!state.userForcedHwCoreTempCol && coreCtrl.isColumnVisible('tempC')) {
          coreCtrl.setColumnHidden('tempC', true, { skipPersist: true });
          state.hwCoreTempAutoHidden = true;
        }
      } else if (hasAnyCoreTemp || hasSource) {
        if (state.hwCoreTempAutoHidden && !state.userHidHwCoreTempCol && !coreCtrl.isColumnVisible('tempC')) {
          coreCtrl.setColumnHidden('tempC', false, { skipPersist: true });
          state.hwCoreTempAutoHidden = false;
        }
      }
    } finally {
      lastHwCoreTempColVisible = coreCtrl.isColumnVisible('tempC');
      syncingHwCoreTempCol = false;
    }
  }

  function renderHardwareCpuSection(snap, allowDigitalText = true) {
    const cpu = snap.cpu;
    if (!cpu) return;
    if (allowDigitalText) {
      renderMetricFlow('hwCpuSummary', [`基准 ${cpuGhz(cpu.baseClockGhz)}`, `估算均值 ${cpuGhz(cpu.currentFreqGhz)}`, `效用 ${cpuPercent(cpu.utilityPct, 0)}`]);
    }

    const nowMs = performance.now();
    const isReplay = Boolean(snap.isReplay);
    if (state.hwSubTab === 'all') return;
    syncHwCoreTempColumnVisibility(cpu);
    const maxTurboGhz = Math.max(4.5, cpu.baseClockGhz > 0 ? cpu.baseClockGhz * 1.45 : 0);
    const coreCtrl = tables.hwCores;
    const sortedCores = coreCtrl ? sortItems(cpu.cores || [], coreCtrl.sortBy, coreCtrl.sortDesc, {
      label: c => c.index,
      cluster: c => c.cluster,
      totalPct: c => c.totalPct,
      userPct: c => c.userPct,
      kernelPurePct: c => c.kernelPurePct,
      dpcPct: c => c.dpcPct,
      isrPct: c => c.isrPct,
      freqMhz: c => c.freqGhz,
      tempC: c => c.tempC ?? -999
    }) : (cpu.cores || []);

    patchKeyedTableBody('hwCoreTableBody', coreCtrl, sortedCores, c => c.index, (col) => {
      const td = document.createElement('td');
      if (col.id === 'totalPct') {
        const m = createMeterCellDom({
          dual: true,
          triple: true,
          fillColor: 'var(--viz-cpu-p)',
          secColor: 'var(--viz-cpu-kernel)',
          tertColor: 'var(--danger)'
        });
        td.appendChild(m.cell);
        td._refs = m;
      } else if (col.id === 'userPct' || col.id === 'kernelPurePct' || col.id === 'dpcPct' || col.id === 'isrPct' || col.id === 'freqMhz' || col.id === 'tempC') {
        const colTok = col.id === 'kernelPurePct' ? 'var(--viz-cpu-kernel)'
          : ((col.id === 'dpcPct' || col.id === 'isrPct' || col.id === 'tempC') ? 'var(--warning)' : 'var(--viz-cpu-p)');
        const m = createMeterCellDom({ fillColor: colTok });
        td.appendChild(m.cell);
        td._refs = m;
      } else if (col.id === 'label') {
        td.className = 'mono';
      }
      return td;
    }, (colId, td, c) => {
      const canSetText = allowDigitalText || !td._hasText;
      switch (colId) {
        case 'label': {
          const txt = `${c.label} (#${c.index})`;
          if (td._cachedTxt !== txt) {
            td._cachedTxt = txt;
            td.innerHTML = `<strong>${esc(c.label)}</strong> (#${c.index})`;
          }
          break;
        }
        case 'cluster': {
          const key = c.cluster || 'U';
          if (td._cachedCluster !== key) {
            td._cachedCluster = key;
            const txt = c.cluster === 'P' ? '性能核' : (c.cluster === 'E' ? '能效核' : '统一核');
            td.innerHTML = `<span class="tag ${c.cluster === 'P' ? 'info' : 'ok'}">${txt}</span>`;
          }
          break;
        }
        case 'totalPct': {
          const u = c.userPct || 0;
          const k = c.kernelPurePct || 0;
          const d = (c.dpcPct || 0) + (c.isrPct || 0);
          const tot = c.totalPct || 0;
          const heat = evalCellHeat('core', String(c.index), 'load', 'coreLoad', tot, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, u / 100, '_qFill');
          quantizeMeter(td._refs.fillSec, (u + k) / 100, '_qSec');
          quantizeMeter(td._refs.fillTert, (u + k + d) / 100, '_qTert');
          if (canSetText) {
            td._hasText = true;
            const txt = `${tot.toFixed(1)}%`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'userPct': {
          const v = c.userPct || 0;
          quantizeMeter(td._refs.fill, v / 100, '_qFill');
          if (canSetText) {
            td._hasText = true;
            const txt = `${v.toFixed(1)}%`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'kernelPurePct': {
          const v = c.kernelPurePct || 0;
          quantizeMeter(td._refs.fill, v / 100, '_qFill');
          if (canSetText) {
            td._hasText = true;
            const txt = `${v.toFixed(1)}%`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'dpcPct':
        case 'isrPct': {
          const v = colId === 'dpcPct' ? (c.dpcPct || 0) : (c.isrPct || 0);
          const heat = evalCellHeat('core', String(c.index), colId, 'coreDpc', v, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, Math.min(1, v / 15), '_qFill');
          if (canSetText) {
            td._hasText = true;
            const txt = `${v.toFixed(1)}%`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'freqMhz': {
          const valid = Number.isFinite(c.freqGhz) && c.freqGhz > 0;
          quantizeMeter(td._refs.fill, valid ? c.freqGhz / maxTurboGhz : 0, '_qFill');
          if (canSetText || td._freqValid !== valid) {
            td._freqValid = valid;
            td._hasText = true;
            const txt = cpuGhz(c.freqGhz);
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'tempC': {
          if (c.tempC != null) {
            const heat = evalCellHeat('core', String(c.index), 'temp', 'coreTemp', c.tempC, isReplay, nowMs);
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
            quantizeMeter(td._refs.fill, c.tempC / 105, '_qFill');
            td.style.color = '';
            if (canSetText) {
              td._hasText = true;
              const txt = `${c.tempC}°C`;
              if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
            }
            td.title = '';
          } else {
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
            quantizeMeter(td._refs.fill, 0, '_qFill');
            td.style.color = 'var(--text-muted)';
            if (canSetText) {
              td._hasText = true;
              if (td._refs.textEl.textContent !== '-') td._refs.textEl.textContent = '-';
            }
            td.title = '未检测到核心温度传感器';
          }
          break;
        }
      }
    }, { emptyText: '暂无核心采样数据', heatPrefix: 'core' });
  }

  function renderHardwareCpuMatrix(cpu, allowDigitalText = true) {
    if (!cpu) return;
    const barsEl = document.getElementById('hwCpuOverviewBars');
    const matrixEl = document.getElementById('hwCpuCoreMatrix');
    if (!barsEl || !matrixEl) return;

    if (!barsEl._init) {
      barsEl._init = true;
      const makeCard = (title, idPrefix, colorVar) => {
        const card = document.createElement('div');
        card.className = 'hw-cpu-bar-card';
        const top = document.createElement('div');
        top.className = 'hw-cpu-bar-top';
        const lbl = document.createElement('span');
        lbl.className = 'kv-label';
        lbl.textContent = title;
        const val = document.createElement('span');
        val.className = 'kv-val mono';
        top.append(lbl, val);
        const trk = document.createElement('div');
        trk.className = 'hw-gpu-track';
        const fill = document.createElement('span');
        fill.className = 'lx-meter-fill';
        fill.style.setProperty('--lx-meter-fill-color', colorVar);
        trk.appendChild(fill);
        card.append(top, trk);
        barsEl.appendChild(card);
        return { val, fill };
      };
      barsEl._tot = makeCard('总负载 / 等效核数', 'tot', 'var(--viz-cpu-p)');
      barsEl._util = makeCard('效用率 / 估算主频', 'util', 'var(--accent)');
    }

    const available = hasCpuTime(cpu);
    const timePct = available ? clamp(cpu.timePct, 0, 100) : 0;
    const utilPct = clamp(cpu.utilityPct || 0, 0, 100);
    quantizeMeter(barsEl._tot.fill, timePct / 100, '_qFill');
    barsEl._tot.fill.style.setProperty('--lx-meter-fill-color', timePct >= 85 ? 'var(--danger)' : (timePct >= 65 ? 'var(--warning)' : 'var(--viz-cpu-p)'));
    quantizeMeter(barsEl._util.fill, utilPct / 100, '_qFill');
    if (allowDigitalText || !barsEl._hasText) {
      barsEl._hasText = true;
      const totTxt = !available ? '暂无读数' : Number.isFinite(cpu.equivCores)
        ? `${cpuPercent(timePct)} (${cpu.equivCores.toFixed(2)}/${cpu.logicalCores}核)` : cpuPercent(timePct);
      if (barsEl._tot.val.textContent !== totTxt) barsEl._tot.val.textContent = totTxt;
      const utilTxt = `${cpuPercent(cpu.utilityPct, 0)} · ${cpuGhz(cpu.currentFreqGhz)}`;
      if (barsEl._util.val.textContent !== utilTxt) barsEl._util.val.textContent = utilTxt;
    }

    const cores = cpu.cores || [];
    const activeIdx = new Set();
    let prevTile = null;
    for (const c of cores) {
      const idx = c.index;
      activeIdx.add(idx);
      let entry = hwCpuTileMap.get(idx);
      if (!entry) {
        const tile = document.createElement('div');
        tile.className = 'hw-core-tile';
        tile.title = '点击查看全部核心明细表';
        tile.addEventListener('click', () => setHardwareSubTab('cpu'));

        const head = document.createElement('div');
        head.className = 'hw-core-tile-head mono';
        const lblEl = document.createElement('span');
        const typeEl = document.createElement('span');
        head.append(lblEl, typeEl);

        const valEl = document.createElement('div');
        valEl.className = 'hw-core-tile-val mono';

        const trk = document.createElement('div');
        trk.className = 'hw-gpu-track';
        const fill = document.createElement('span');
        fill.className = 'lx-meter-fill';
        trk.appendChild(fill);

        tile.append(head, valEl, trk);
        entry = { tile, lblEl, typeEl, valEl, fill, _hasText: false };
        hwCpuTileMap.set(idx, entry);
      }

      const tot = clamp(c.totalPct || 0, 0, 100);
      const heat = tot >= 90 ? 2 : (tot >= 65 ? 1 : 0);
      if (entry.tile.dataset.heat !== String(heat)) entry.tile.dataset.heat = String(heat);
      const barCol = heat === 2 ? 'var(--danger)' : (heat === 1 ? 'var(--warning)' : (c.cluster === 'P' ? 'var(--viz-cpu-p)' : 'var(--viz-cpu-e)'));
      entry.fill.style.setProperty('--lx-meter-fill-color', barCol);
      quantizeMeter(entry.fill, tot / 100, '_qFill');

      if (allowDigitalText || !entry._hasText) {
        entry._hasText = true;
        const lblTxt = c.label || `C${idx}`;
        if (entry.lblEl.textContent !== lblTxt) entry.lblEl.textContent = lblTxt;
        const hasPrefix = /^[PE]\d/i.test(lblTxt);
        const clTxt = hasPrefix ? '' : (c.cluster === 'P' ? 'P' : (c.cluster === 'E' ? 'E' : ''));
        if (entry.typeEl.textContent !== clTxt) entry.typeEl.textContent = clTxt;
        entry.typeEl.hidden = !clTxt;
        const valTxt = `${tot.toFixed(0)}%`;
        if (entry.valEl.textContent !== valTxt) entry.valEl.textContent = valTxt;
      }

      const expectedNext = prevTile ? prevTile.nextSibling : matrixEl.firstChild;
      if (entry.tile !== expectedNext) matrixEl.insertBefore(entry.tile, expectedNext);
      prevTile = entry.tile;
    }

    for (const [idx, entry] of hwCpuTileMap.entries()) {
      if (!activeIdx.has(idx)) {
        if (entry.tile.parentNode === matrixEl) matrixEl.removeChild(entry.tile);
        hwCpuTileMap.delete(idx);
      }
    }
  }

  const expandedPhysicalDisks = new Set();
  const justExpandedDisks = new Set();
  let diskViewModeCtrl = null;

  function buildDiskDisplayModel(snap) {
    const drives = snap?.disk?.drives || [];
    const phys = Array.isArray(snap?.disk?.physicalDisks) ? snap.disk.physicalDisks : [];
    const driveByName = new Map();
    const physCounts = new Map();
    for (const d of drives) {
      if (d?.name) driveByName.set(String(d.name).toUpperCase(), d);
      if (Number.isInteger(d?.physicalDiskIndex)) {
        physCounts.set(d.physicalDiskIndex, (physCounts.get(d.physicalDiskIndex) || 0) + 1);
      }
    }
    const sharedPhysIndices = new Set();
    for (const [idx, cnt] of physCounts) {
      if (cnt > 1) sharedPhysIndices.add(idx);
    }
    const usePhysical = state.diskViewMode === 'physical' && phys.length > 0;
    if (!usePhysical) {
      return { mode: 'logical', drives, phys, sharedPhysIndices, physicalRows: [] };
    }
    const coveredLetters = new Set();
    const physicalRows = phys.map(p => {
      const letters = Array.isArray(p.driveLetters) ? p.driveLetters.filter(Boolean) : [];
      for (const l of letters) coveredLetters.add(String(l).toUpperCase());
      const childDrives = letters.map(l => driveByName.get(String(l).toUpperCase())).filter(Boolean);
      const isMulti = letters.length > 1;
      const singleDrive = !isMulti && childDrives.length === 1 ? childDrives[0] : null;
      const totalGb = Number.isFinite(p.totalGb) && p.totalGb > 0
        ? p.totalGb
        : childDrives.reduce((s, d) => s + (Number.isFinite(d.totalGb) && d.totalGb > 0 ? d.totalGb : 0), 0);
      const freeGb = Number.isFinite(p.freeGb) && (p.totalGb > 0 || p.freeGb > 0)
        ? p.freeGb
        : childDrives.reduce((s, d) => s + (Number.isFinite(d.freeGb) && d.freeGb >= 0 ? d.freeGb : 0), 0);
      const primaryTitle = isMulti
        ? `Disk ${p.diskIndex} · ${letters.join(' ')}`
        : (singleDrive ? singleDrive.name : (letters[0] || `Disk ${p.diskIndex}`));
      const primarySub = isMulti
        ? (p.model || '')
        : (singleDrive?.label || '');
      return {
        kind: isMulti ? 'phys' : 'single',
        key: `phys:${p.diskIndex}`,
        diskIndex: p.diskIndex,
        isMulti,
        letters,
        childDrives,
        model: p.model || '',
        name: primaryTitle,
        label: primarySub,
        readMbSec: p.readMbSec,
        writeMbSec: p.writeMbSec,
        readIops: p.readIops,
        writeIops: p.writeIops,
        avgLatencyMs: p.avgLatencyMs,
        queueDepth: p.queueDepth,
        activePct: p.activePct,
        totalGb,
        freeGb,
        tempC: p.tempC,
        tempStatus: p.tempStatus,
        tempWarningC: p.tempWarningC,
        tempCriticalC: p.tempCriticalC
      };
    });
    // Include logical drives not mapped to any single physical disk (dynamic/spanned volumes, RAM/virtual disks).
    for (const d of drives) {
      const key = String(d.name || '').toUpperCase();
      if (!key || coveredLetters.has(key)) continue;
      physicalRows.push({
        kind: 'single',
        key: `log:${key}`,
        diskIndex: null,
        isMulti: false,
        letters: [d.name],
        childDrives: [d],
        model: '',
        name: d.name,
        label: d.label || '',
        readMbSec: d.readMbSec,
        writeMbSec: d.writeMbSec,
        readIops: d.readIops,
        writeIops: d.writeIops,
        avgLatencyMs: d.avgLatencyMs,
        queueDepth: d.queueDepth,
        activePct: d.activePct,
        totalGb: d.totalGb,
        freeGb: d.freeGb,
        tempC: d.tempC,
        tempStatus: d.tempStatus,
        tempWarningC: d.tempWarningC,
        tempCriticalC: d.tempCriticalC
      });
    }
    return { mode: 'physical', drives, phys, sharedPhysIndices, physicalRows };
  }

  function togglePhysicalDiskExpand(diskIndex) {
    if (expandedPhysicalDisks.has(diskIndex)) {
      expandedPhysicalDisks.delete(diskIndex);
      justExpandedDisks.delete(diskIndex);
    } else {
      expandedPhysicalDisks.add(diskIndex);
      justExpandedDisks.add(diskIndex);
    }
    if (state.snapshot && state.activeView === 'hardware') renderVisibleDiskRows(state.snapshot);
    justExpandedDisks.delete(diskIndex);
  }

  function setDiskViewMode(mode, opts = {}) {
    const norm = mode === 'logical' ? 'logical' : 'physical';
    state.diskViewMode = norm;
    if (diskViewModeCtrl?.setValue) {
      diskViewModeCtrl.setValue(norm);
    }
    document.querySelectorAll('#hwDiskViewModeSeg [data-disk-mode]').forEach(btn => {
      btn.setAttribute('aria-pressed', String(btn.dataset.diskMode === norm));
    });
    if (!opts.skipSave) saveWorkspacePatch({ diskViewMode: norm });
    if (state.snapshot && state.activeView === 'hardware') renderVisibleDiskRows(state.snapshot);
  }

  function renderHardwareDiskQuickList(snap, allowDigitalText = true) {
    const tbody = document.getElementById('hwDiskOverviewBody');
    if (!tbody || !allowDigitalText) return;
    const model = buildDiskDisplayModel(snap);
    const items = [];
    if (model.mode === 'physical') {
      for (const p of model.physicalRows) {
        items.push(p);
        if (p.isMulti && expandedPhysicalDisks.has(p.diskIndex)) {
          for (const d of p.childDrives) {
            items.push({ ...d, kind: 'child', key: `child:${p.diskIndex}:${d.name}`, parentDiskIndex: p.diskIndex });
          }
        }
      }
    } else {
      for (const d of model.drives) {
        items.push({ ...d, kind: 'logical', key: `log:${d.name}`, sharedPhys: model.sharedPhysIndices.has(d.physicalDiskIndex) });
      }
    }
    if (!items.length) {
      if (!tbody.querySelector('.lx-table__empty')) {
        tbody.innerHTML = '<tr><td colspan="6" class="lx-table__empty">暂无活动盘符采样数据</td></tr>';
      }
      return;
    }
    if (tbody.querySelector('.lx-table__empty')) tbody.replaceChildren();
    while (tbody.rows.length > items.length) tbody.deleteRow(-1);
    items.forEach((d, i) => {
      const isChild = d.kind === 'child';
      const isMultiParent = d.kind === 'phys';
      const act = !isChild && Number.isFinite(d.activePct) ? clamp(d.activePct, 0, 100) : null;
      const tempTxt = isChild
        ? '同盘'
        : (d.tempC != null && Number.isFinite(d.tempC) ? `${Math.round(d.tempC)}°C` : (d.tempStatus === 'elevation_required' && canOfferDiskElevation(snap) ? '需提权' : '—'));
      const tempColor = isChild ? 'var(--text-muted)'
        : (d.tempC != null && d.tempC >= (d.tempCriticalC || 70) ? 'var(--danger)' : (d.tempC != null && d.tempC >= (d.tempWarningC || 55) ? 'var(--warning)' : ''));
      const rawIops = driveIops(d);
      const iops = Number.isFinite(rawIops) ? Math.round(rawIops) : '—';
      const resp = isChild
        ? '同盘'
        : (Number.isFinite(d.avgLatencyMs) ? d.avgLatencyMs.toFixed(1) + ' ms' : '—') + ' / ' + (Number.isFinite(d.queueDepth) ? d.queueDepth.toFixed(1) : '—');
      let row = tbody.rows[i];
      if (!row) {
        row = tbody.insertRow();
        for (const col of ['drive', 'read', 'write', 'temp', 'iops', 'resp']) {
          const td = row.insertCell();
          td.dataset.col = col;
          td.className = col === 'drive' ? 'mono' : 'lx-table__num mono';
        }
      }
      row.className = isChild ? 'hw-disk-child-row' : '';
      if (isChild && justExpandedDisks.has(d.diskIndex)) {
        triggerOneShotClass(row, 'disk-child-arrive', 200);
      }
      const cells = row.cells;
      const put = (node, text) => { if (node.textContent !== text) node.textContent = text; };

      const expanded = isMultiParent && expandedPhysicalDisks.has(d.diskIndex);
      const baseDriveSig = `${d.kind}|${d.name}|${d.label || ''}|${d.model || ''}|${d.sharedPhys ? d.physicalDiskIndex : ''}`;
      if (cells[0]._driveSig !== baseDriveSig) {
        cells[0]._driveSig = baseDriveSig;
        cells[0].replaceChildren();
        const main = document.createElement('div');
        main.className = isChild ? 'hw-disk-child-indent' : 'hw-disk-row-main';
        if (isMultiParent) {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'hw-disk-expand-btn';
          const chev = document.createElement('span');
          chev.className = 'hw-disk-chevron';
          chev.textContent = '▸';
          btn.append(chev);
          btn.setAttribute('aria-expanded', String(expanded));
          btn.setAttribute('aria-label', `${expanded ? '收起' : '展开'} ${d.name} 分区`);
          btn.addEventListener('click', () => togglePhysicalDiskExpand(d.diskIndex));
          main.append(btn, ' ');
        }
        const strong = document.createElement('strong');
        strong.textContent = d.name;
        main.append(strong);
        if (isMultiParent && d.model) {
          const sub = document.createElement('span');
          sub.className = 'hw-disk-model-sub';
          sub.textContent = d.model;
          sub.title = d.model;
          main.append(' ', sub);
        } else if (d.label) {
          const sub = document.createElement('span');
          sub.textContent = d.label;
          if (d.model) sub.title = d.model;
          main.append(' ', sub);
        }
        if (d.kind === 'logical' && d.sharedPhys && Number.isInteger(d.physicalDiskIndex)) {
          const pt = document.createElement('span');
          pt.className = 'hw-disk-phys-tag';
          pt.textContent = `盘${d.physicalDiskIndex}`;
          main.append(' ', pt);
        }
        if (!isChild) {
          const badge = document.createElement('span');
          badge.className = 'tag';
          main.append(' ', badge);
          cells[0]._badgeEl = badge;
        } else {
          cells[0]._badgeEl = null;
        }
        if (d.model) cells[0].title = d.model;
        else cells[0].removeAttribute('title');
        cells[0].append(main);
      }
      if (isMultiParent) {
        const expBtn = cells[0].querySelector('.hw-disk-expand-btn');
        if (expBtn && expBtn.getAttribute('aria-expanded') !== String(expanded)) {
          expBtn.setAttribute('aria-expanded', String(expanded));
          expBtn.setAttribute('aria-label', `${expanded ? '收起' : '展开'} ${d.name} 分区`);
        }
      }
      if (cells[0]._badgeEl) {
        setElClassName(cells[0]._badgeEl, 'tag ' + (act >= 85 ? 'danger' : act >= 60 ? 'warn' : ''));
        put(cells[0]._badgeEl, act === null ? '—' : act.toFixed(0) + '%');
      }
      put(cells[1], fmtDiskRate(d.readMbSec));
      put(cells[2], fmtDiskRate(d.writeMbSec));
      setStyleColor(cells[3], tempColor);
      put(cells[3], tempTxt);
      put(cells[4], String(iops));
      setStyleColor(cells[5], isChild ? 'var(--text-muted)' : '');
      put(cells[5], resp);
    });
  }

  function syncGpuHostVisibility() {
    const isDetail = state.hwSubTab === 'gpu';
    const ovEl = document.getElementById('hwGpuContainer');
    const dtEl = document.getElementById('hwGpuDetailHost');
    if (ovEl) { ovEl.hidden = isDetail; ovEl.style.display = isDetail ? 'none' : ''; }
    if (dtEl) { dtEl.hidden = !isDetail; dtEl.style.display = isDetail ? '' : 'none'; }
  }

  function setHardwareSubTab(tab, opts = {}) {
    const norm = ['all', 'cpu', 'memory', 'gpu', 'disk'].includes(tab) ? tab : 'all';
    const prevTab = state.hwSubTab;
    const sec = document.getElementById('view-hardware');
    const shouldReveal = prevTab !== norm && !opts.skipSave && state.activeView === 'hardware' && isMotionEnabled() && sec;

    state.hwSubTab = norm;
    if (sec) sec.setAttribute('data-hw-tab', norm);
    syncTab(tabCtrls.hw, 'hw-tab-' + norm);
    document.querySelectorAll('#hwSubTabSeg [data-hw-tab]').forEach(btn => {
      const active = btn.dataset.hwTab === norm;
      btn.setAttribute('aria-pressed', String(active));
      btn.setAttribute('aria-selected', String(active));
    });
    syncGpuHostVisibility();
    const hints = {
      all: '四大硬件同屏全景 · 点击右上「全核 / 详单 / 全表」查看详情',
      cpu: '处理器全核专注视图 · 单层自适应展全',
      memory: '内存分配比例与虚拟提交账本',
      gpu: '按物理显卡查看引擎负载、显存和活跃进程',
      disk: '磁盘吞吐、活动时间与延迟全盘符视图'
    };
    setText('hwSubnavHint', hints[norm] || hints.all);
    if (!opts.skipSave) {
      saveWorkspacePatch({ hardwareSubTab: norm });
    }
    if (state.snapshot && state.activeView === 'hardware') renderHardwareView(state.snapshot);
    if (shouldReveal) {
      // Zero-displacement pure-opacity reveal (no transform/translate/scale) so
      // TableEngine column widths, control hit-coordinates, and overflow:hidden bounds never shift.
      sec.querySelectorAll('.hw-panel[data-hw-panel]').forEach(panel => {
        const next = panel.getBoundingClientRect();
        if (next.width <= 0 || next.height <= 0) return;
        panel._flipAnim?.cancel();
        const anim = panel.animate(
          [{ opacity: 0.42 }, { opacity: 1 }],
          { duration: 140, easing: 'cubic-bezier(0.22, 1, 0.36, 1)' }
        );
        panel._flipAnim = anim;
        anim.onfinish = anim.oncancel = () => { if (panel._flipAnim === anim) panel._flipAnim = null; };
      });
    }
    requestAnimationFrame(() => {
      if (norm === 'cpu') tables.hwCores?.applyColWidths?.();
      if (norm === 'disk') tables.hwDisks?.applyColWidths?.();
    });
  }

  function ensureGpuController() {
    if (gpuCtrl || !window.CoreSpecGpu) return gpuCtrl;
    const overviewHost = document.getElementById('hwGpuContainer');
    const detailHost = document.getElementById('hwGpuDetailHost');
    if (!overviewHost && !detailHost) return null;
    gpuCtrl = window.CoreSpecGpu.createController({
      overviewHost,
      detailHost,
      sourceTag: document.getElementById('hwGpuSourceTag'),
      onSelectProcess: ({ pid, createTime, name, focusGpuPriority, readOnly }, trigger) => {
        openProcessByPid(pid, createTime, name, trigger, { tab:'overview', readOnly, focusGpuPriority });
      },
      onJumpDetail: (devId) => {
        if (devId) gpuCtrl?.setSelectedDevice(devId);
        setHardwareSubTab('gpu');
      },
      onTargetReplaced: (previous, next) => {
        if (state.drawerReturnFocusEl === previous) state.drawerReturnFocusEl = next;
      },
      getProtectionScope: p => {
        // GPU samples may predate changes to critical/ownership flags.
        const row = projectedProcess(p) || p;
        return gpuScope(row, sameProcess(p, state.selectedDetail) ? state.selectedDetail : null);
      }
    });
    return gpuCtrl;
  }

  function renderHardwareGpuSection(snap) {
    const ctrl = ensureGpuController();
    if (ctrl) {
      ctrl.update(snap?.gpu || null, {
        mode: state.hwSubTab === 'gpu' ? 'detail' : 'overview',
        active: state.activeView === 'hardware' && ['all', 'gpu'].includes(state.hwSubTab),
        replay: Boolean(snap?.isReplay)
      });
    }
  }

  function memoryTooltip() {
    const m = state.snapshot?.memory;
    if (!m) return '正在读取内存分配信息...';
    const gib = value => Number.isFinite(value) ? value.toFixed(1) + ' GiB' : '未采集';
    const physical = m.physicalTotalGb > 0
      ? `${gib(m.physicalUsedGb)} / ${gib(m.physicalTotalGb)}` : '未采集';
    const committed = m.commitLimitGb > 0
      ? `${gib(m.commitChargeGb)} / ${gib(m.commitLimitGb)}` : '未采集';
    const standby = !(m.physicalTotalGb > 0) ? '可用 未采集' : m.hasDetailedStandbySplit
      ? `备用 ${gib(m.standbyGb)} · 空闲 ${gib(m.freeGb)}` : `可用 ${gib(m.physicalAvailableGb)}`;
    const reference = m.physicalTotalGb > 0 && m.commitLimitGb >= m.physicalTotalGb
      ? '提交刻度上的三角标记表示物理容量，不是提交上限。<br>' : '';
    const top = m.topInversionRatio > 0 ? `（最高 ${fmtCommitRatio(m.topInversionRatio, 1)}）` : '';
    const inv = m.inversionCount == null ? '未采集高提交进程数' : m.inversionCount > 0
      ? `▲ ${m.inversionCount} 项高虚拟提交进程${top}` : '本次扫描未发现高提交进程';
    return {
      html: `<strong id="memoryTipTitle">物理内存</strong>　${physical}<br>` +
        `${memoryActiveLabel(m)} ${gib(m.physicalTotalGb > 0 ? m.workingActiveGb : null)} · 压缩 ${gib(m.compressedGb)} · 已修改 ${gib(m.modifiedGb)}<br>` +
        `${standby} · 内核池 ${gib(Viz.MemoryDualChamberViz.kernelPoolGb(m))}<br>` +
        `<strong>虚拟提交</strong>　${committed}<br>` +
        reference + inv + '<br>打开内存详情 →'
    };
  }

  function memoryActiveLabel(m) {
    if (m.compressedGb == null && m.modifiedGb == null) return '使用中（含压缩和已修改页）';
    if (m.compressedGb == null) return '使用中（含压缩）';
    return m.modifiedGb == null ? '使用中（含已修改页）' : '活跃工作集';
  }

  function renderHardwareMemorySection(m, allowDigitalText = true) {
    if (!m) return;
    const active = memoryActiveLabel(m);
    const measured = m.physicalTotalGb > 0;
    const standby = !measured ? null : m.hasDetailedStandbySplit ? m.standbyGb : m.physicalAvailableGb;
    if (allowDigitalText) {
      setText('hwMemSplitNote', !measured ? '物理内存分区未采集'
        : m.hasDetailedStandbySplit ? '备用与空闲分别展示' : '可用与备用缓存合并展示');
    }

    const barEl = document.getElementById('hwMemStackedBar');
    const legendEl = document.getElementById('hwMemLegend');
    if (barEl && legendEl) {
      const segs = !measured ? [] : [
        { label: active, gb: m.workingActiveGb, color: 'var(--accent)' },
        { label: '内存压缩', gb: m.compressedGb, color: 'var(--viz-cpu-kernel)' },
        { label: '已修改页', gb: m.modifiedGb, color: 'var(--warning)' },
        { label: m.hasDetailedStandbySplit ? '备用缓存' : '可用/缓存', gb: standby, color: 'var(--info)' },
        { label: '空闲零页', gb: m.hasDetailedStandbySplit ? m.freeGb : null, color: 'var(--success)' }
      ].filter(s => s.gb > 0.005);
      const total = Math.max(0.1, segs.reduce((acc, s) => acc + s.gb, 0));
      const layout = segs.map(s => s.label).join('|');
      if (barEl._layout !== layout) {
        barEl._layout = layout;
        barEl.innerHTML = segs.map(s => `<span class="hw-mem-seg" style="background:${s.color};"></span>`).join('');
        legendEl.innerHTML = segs.map(s => `<span class="hw-mem-legend-item"><span class="hw-mem-dot" style="background:${s.color};"></span><span></span></span>`).join('');
      }
      // Position from the original fractions so rounding errors cannot accumulate.
      let offset = 0;
      segs.forEach((s, i) => {
        const ratio = s.gb / total;
        const part = barEl.children[i];
        const transform = `translateX(${(offset * 100).toFixed(2)}%) scaleX(${ratio.toFixed(4)})`;
        if (part._transform !== transform) part.style.transform = part._transform = transform;
        offset += ratio;
        if (!allowDigitalText && part.title) return;
        const title = s.label + ' ' + s.gb.toFixed(2) + ' GiB';
        if (part.title !== title) part.title = title;
        const label = legendEl.children[i].lastElementChild;
        const value = s.label + ' ' + s.gb.toFixed(1) + ' GiB';
        if (label.textContent !== value) label.textContent = value;
      });
    }

    const memGrid = document.getElementById('hwMemLedgerGrid');
    if (!memGrid) return;

    const gib = n => Number.isFinite(n) ? n.toFixed(2) + ' GiB' : '未采集';
    const pair = (a, b) => Number.isFinite(a) && Number.isFinite(b)
      ? a.toFixed(2) + ' / ' + gib(b) : gib(a) + ' / ' + gib(b);
    const kvs = [
      ['active', active, gib(measured ? m.workingActiveGb : null)],
      ['compressed', '系统内存压缩', gib(m.compressedGb)],
      ['modified', '已修改页', gib(m.modifiedGb)],
      ['standby', m.hasDetailedStandbySplit ? '备用缓存' : '系统可用与缓存', gib(standby)],
      ['free', '空闲与零页', !measured ? '未采集' : m.hasDetailedStandbySplit ? gib(m.freeGb) : '已合并至可用'],
      ['kernelPool', '内核分页 / 非分页池', pair(m.kernelPagedGb, m.kernelNonPagedGb)],
      ['commit', '虚拟提交 / 上限', pair(m.commitChargeGb, m.commitLimitGb > 0 ? m.commitLimitGb : null)],
      ['peak', '提交峰值 / 上限超出物理容量', pair(m.commitPeakGb, m.pagefileLimitGb)]
    ];

    let prevNode = null;
    for (const [k, label, val] of kvs) {
      let entry = hwMemGridMap.get(k);
      if (!entry) {
        const box = document.createElement('div');
        box.className = 'kv-box';
        const labelEl = document.createElement('div');
        labelEl.className = 'kv-label';
        const valEl = document.createElement('div');
        valEl.className = 'kv-val mono';
        box.append(labelEl, valEl);
        entry = { box, labelEl, valEl, _hasText: false };
        hwMemGridMap.set(k, entry);
      }
      if (allowDigitalText || !entry._hasText) {
        entry._hasText = true;
        if (entry.labelEl.textContent !== label) entry.labelEl.textContent = label;
        if (entry.valEl.textContent !== val) entry.valEl.textContent = val;
      }
      const expectedNext = prevNode ? prevNode.nextSibling : memGrid.firstChild;
      if (entry.box !== expectedNext) memGrid.insertBefore(entry.box, expectedNext);
      prevNode = entry.box;
    }
  }

  function renderHardwareDisksSection(snap, allowDigitalText = true) {
    const model = buildDiskDisplayModel(snap);
    const drives = model.drives;
    if (allowDigitalText) {
      const disk = snap.disk;
      const rates = fmtDiskPair(disk?.totalReadMbSec, disk?.totalWriteMbSec);
      const iops = Number.isFinite(disk?.totalIops) ? Math.round(disk.totalIops) + ' IOPS' : 'IOPS —';
      setText('hwDiskCount', model.mode === 'physical'
        ? `${model.phys.length} 块物理盘 · ${drives.length} 个盘符 · ${rates} · ${iops}`
        : `${drives.length} 个活动盘符 · ${rates} · ${iops}`);
    }
    const nowMs = performance.now();
    const isReplay = Boolean(snap.isReplay);
    if (state.hwSubTab === 'all') return;
    const diskCtrl = tables.hwDisks;
    const sortAccessors = {
      drive: d => d.name,
      readMbSec: d => d.readMbSec,
      writeMbSec: d => d.writeMbSec,
      iops: driveIops,
      latencyMs: d => d.avgLatencyMs,
      queueDepth: d => d.queueDepth,
      activePct: d => d.activePct,
      tempC: d => (d.tempC != null ? d.tempC : -999),
      capacity: d => (d.totalGb > 0 ? clamp((1 - d.freeGb / d.totalGb) * 100, 0, 100) : -1)
    };
    let tableRows;
    if (model.mode === 'physical') {
      const sortedPhys = diskCtrl ? sortItems(model.physicalRows, diskCtrl.sortBy, diskCtrl.sortDesc, sortAccessors) : model.physicalRows;
      tableRows = [];
      for (const p of sortedPhys) {
        tableRows.push(p);
        if (p.isMulti && expandedPhysicalDisks.has(p.diskIndex)) {
          for (const d of p.childDrives) {
            tableRows.push({ ...d, kind: 'child', key: `child:${p.diskIndex}:${d.name}`, parentDiskIndex: p.diskIndex });
          }
        }
      }
    } else {
      const sortedDrives = diskCtrl ? sortItems(drives, diskCtrl.sortBy, diskCtrl.sortDesc, sortAccessors) : drives;
      tableRows = sortedDrives.map(d => ({
        ...d, kind: 'logical', key: `log:${d.name}`,
        sharedPhys: model.sharedPhysIndices.has(d.physicalDiskIndex)
      }));
    }

    patchKeyedTableBody('hwDiskTableBody', diskCtrl, tableRows, d => d.key, (col) => {
      const td = document.createElement('td');
      td.dataset.diskCol = col.id;
      if (col.id === 'drive') {
        td.className = 'mono';
      } else if (col.id === 'readMbSec' || col.id === 'writeMbSec') {
        const mtr = createMeterCellDom({ fillColor: col.id === 'writeMbSec' ? 'var(--viz-disk-write)' : 'var(--viz-disk-read)' });
        td.appendChild(mtr.cell);
        td._refs = mtr;
      } else if (col.id === 'latencyMs') {
        const mtr = createMeterCellDom({ fillColor: 'var(--warning)' });
        td.appendChild(mtr.cell);
        td._refs = mtr;
      } else if (col.id === 'activePct') {
        const mtr = createMeterCellDom({ fillColor: 'var(--accent)' });
        td.appendChild(mtr.cell);
        td._refs = mtr;
      } else if (col.id === 'tempC') {
        td.className = 'num-col mono';
      } else if (col.id === 'capacity') {
        const mtr = createMeterCellDom({ iconHtml: METER_SVG_VOL, fillColor: 'var(--accent)' });
        mtr.track.style.height = '4px';
        td.appendChild(mtr.cell);
        td._refs = mtr;
      }
      applyTruncatedTooltip(td._refs?.textEl || td);
      return td;
    }, (colId, td, d) => {
      const canSetText = allowDigitalText || !td._hasText;
      const isChild = d.kind === 'child';
      const isMultiParent = d.kind === 'phys';
      const heatKey = d.key;
      switch (colId) {
        case 'drive': {
          const expanded = isMultiParent && expandedPhysicalDisks.has(d.diskIndex);
          const sig = `${d.kind}|${d.name}|${d.label || ''}|${d.model || ''}|${d.sharedPhys ? d.physicalDiskIndex : ''}`;
          if (isChild && justExpandedDisks.has(d.diskIndex)) {
            triggerOneShotClass(td.parentElement, 'disk-child-arrive', 200);
          }
          if (td._cachedTxt !== sig) {
            td._cachedTxt = sig;
            td.replaceChildren();
            const main = document.createElement('div');
            main.className = isChild ? 'hw-disk-child-indent' : 'hw-disk-row-main';
            if (isMultiParent) {
              const btn = document.createElement('button');
              btn.type = 'button';
              btn.className = 'hw-disk-expand-btn';
              const chev = document.createElement('span');
              chev.className = 'hw-disk-chevron';
              chev.textContent = '▸';
              btn.append(chev);
              btn.setAttribute('aria-expanded', String(expanded));
              btn.setAttribute('aria-label', `${expanded ? '收起' : '展开'} ${d.name} 分区`);
              btn.addEventListener('click', () => togglePhysicalDiskExpand(d.diskIndex));
              main.append(btn, ' ');
            }
            const strong = document.createElement('strong');
            strong.textContent = d.name;
            main.append(strong);
            const subTxt = isMultiParent ? (d.model || '') : (d.label || '');
            if (subTxt) {
              const sub = document.createElement('span');
              if (isMultiParent) sub.className = 'hw-disk-model-sub';
              sub.textContent = subTxt;
              applyTruncatedTooltip(sub, () => subTxt);
              main.append(' ', sub);
            }
            if (d.kind === 'logical' && d.sharedPhys && Number.isInteger(d.physicalDiskIndex)) {
              const pt = document.createElement('span');
              pt.className = 'hw-disk-phys-tag';
              pt.textContent = `盘${d.physicalDiskIndex}`;
              main.append(' ', pt);
            }
            td.title = d.model || '';
            td.append(main);
          } else if (isMultiParent) {
            const expBtn = td.querySelector('.hw-disk-expand-btn');
            if (expBtn && expBtn.getAttribute('aria-expanded') !== String(expanded)) {
              expBtn.setAttribute('aria-expanded', String(expanded));
              expBtn.setAttribute('aria-label', `${expanded ? '收起' : '展开'} ${d.name} 分区`);
            }
          }
          break;
        }
        case 'readMbSec':
        case 'writeMbSec':
        case 'latencyMs':
        case 'queueDepth':
        case 'iops':
        case 'activePct': {
          const isSharedCol = isChild && (colId === 'latencyMs' || colId === 'queueDepth' || colId === 'activePct');
          const target = td._refs?.textEl || td;
          const fill = td._refs?.fill;
          if (isSharedCol) {
            heatStateMap.get('disk')?.get(heatKey)?.delete(colId);
            applyHeatAttrAndGlyph(td, td._refs?.glyphEl, 0);
            setElHidden(fill, true);
            quantizeMeter(fill, 0, '_qFill');
            td.style.color = 'var(--text-muted)';
            if (target.textContent !== '同盘') target.textContent = '同盘';
            td.title = '该指标由同块物理盘共享，见上方主行';
            td._hasText = true;
            break;
          }
          td.style.color = '';
          td.removeAttribute('title');
          const value = colId === 'latencyMs' ? d.avgLatencyMs : colId === 'iops' ? driveIops(d) : d[colId];
          if (!Number.isFinite(value)) {
            heatStateMap.get('disk')?.get(heatKey)?.delete(colId);
            applyHeatAttrAndGlyph(td, td._refs?.glyphEl, 0);
            setElHidden(fill, true);
            quantizeMeter(fill, 0, '_qFill');
            if (target.textContent !== '—') target.textContent = '—';
            td._hasText = false;
            break;
          }
          setElHidden(fill, false);
          let txt;
          if (colId === 'iops') {
            if (canSetText) txt = String(Math.round(value));
          } else if (colId === 'activePct') {
            const pct = clamp(value, 0, 100);
            const heat = pct >= 90 ? 2 : (pct >= 70 ? 1 : 0);
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
            quantizeMeter(fill, pct / 100, '_qFill');
            fill.style.setProperty('--lx-meter-fill-color', heat === 2 ? 'var(--danger)' : (heat === 1 ? 'var(--warning)' : 'var(--accent)'));
            if (canSetText) txt = pct.toFixed(0) + '%';
          } else {
            const latency = colId === 'latencyMs', queue = colId === 'queueDepth';
            const rule = latency ? 'diskLat' : queue ? 'diskQueue' : 'diskBw';
            const heat = evalCellHeat('disk', heatKey, colId, rule, value, isReplay, nowMs);
            applyHeatAttrAndGlyph(td, td._refs?.glyphEl, heat);
            if (fill) quantizeMeter(fill, latency ? value / 60 : logScaleDiskMb(value), '_qFill');
            if (canSetText) txt = latency || queue
              ? value.toFixed(2) + (latency ? ' ms' : '') : fmtDiskRate(value, 2);
          }
          if (canSetText) {
            td._hasText = true;
            if (target.textContent !== txt) target.textContent = txt;
          }
          break;
        }
        case 'tempC': {
          if (isChild) {
            applyHeatAttrAndGlyph(td, null, 0);
            td.style.color = 'var(--text-muted)';
            td.title = '温度由同块物理盘共享，见上方主行';
            if (td.textContent !== '同盘') td.textContent = '同盘';
            td._hasText = true;
          } else if (d.tempC != null && Number.isFinite(d.tempC)) {
            const crit = d.tempCriticalC || 70;
            const warn = d.tempWarningC || 55;
            const heat = d.tempC >= crit ? 2 : (d.tempC >= warn ? 1 : 0);
            applyHeatAttrAndGlyph(td, null, heat);
            td.style.color = heat === 2 ? 'var(--danger)' : (heat === 1 ? 'var(--warning)' : '');
            td.title = d.tempWarningC ? `告警阈值 ${warn}°C / 危险阈值 ${crit}°C` : '';
            if (canSetText) {
              td._hasText = true;
              const txt = `${Math.round(d.tempC)} °C`;
              if (td.textContent !== txt) td.textContent = txt;
            }
          } else if (diskNeedsElevation(d) && canOfferDiskElevation(snap)) {
            applyHeatAttrAndGlyph(td, null, 0);
            td.style.color = 'var(--warning)';
            td.title = '当前权限无法读取盘温，切换为管理员后重试';
            if (!td.firstElementChild) {
              const button = document.createElement('button');
              button.type = 'button';
              button.className = 'hw-temp-permission';
              button.textContent = '需提权';
              button.setAttribute('aria-label', `${d.name} 盘温，切换为管理员后重试`);
              button.addEventListener('click', () => {
                if (!button.isConnected || state.activeView !== 'hardware' || state.hwSubTab !== 'disk') return;
                const current = state.snapshot;
                if (!canOfferDiskElevation(current)) return;
                triggerElevatedRelaunch({ activeView: 'hardware' });
              });
              td.replaceChildren(button);
            }
            td._hasText = false;
          } else {
            applyHeatAttrAndGlyph(td, null, 0);
            td.style.color = 'var(--text-muted)';
            td.title = isReplay ? '该时刻没有盘温读数' : (d.tempStatus === 'elevation_required'
              ? '系统仍拒绝读取盘温' : '未获取到盘温，设备或控制器可能不提供读数');
            if (td.textContent !== '—') td.textContent = '—';
            td._hasText = true;
          }
          break;
        }
        case 'capacity': {
          if (d.totalGb > 0) {
            const usedPct = clamp((1 - d.freeGb / d.totalGb) * 100, 0, 100);
            const heat = evalCellHeat('disk', heatKey, 'cap', 'volUsedPct', usedPct, isReplay, nowMs);
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
            quantizeMeter(td._refs.fill, usedPct / 100, '_qFill');
            td.style.color = '';
            td.title = `已用 ${usedPct.toFixed(1)}% · 可用 ${d.freeGb.toFixed(1)} GiB / 总计 ${d.totalGb.toFixed(1)} GiB`;
            if (canSetText) {
              td._hasText = true;
              const txt = `${usedPct.toFixed(0)}% · ${d.freeGb.toFixed(0)}/${d.totalGb.toFixed(0)}G`;
              if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
            }
          } else {
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
            quantizeMeter(td._refs.fill, 0, '_qFill');
            td.style.color = 'var(--text-muted)';
            if (td._refs.textEl.textContent !== '—') td._refs.textEl.textContent = '—';
            td._hasText = false;
            td.title = isReplay ? '该时刻没有卷容量读数' : '未读取到卷容量信息';
          }
          break;
        }
      }
    }, {
      emptyText: '暂无磁盘数据',
      heatPrefix: 'disk',
      onRowBind: (tr, item) => {
        tr.classList.toggle('hw-disk-child-row', item.kind === 'child');
        tr.dataset.diskRowKind = item.kind;
        if (item.diskIndex != null) tr.dataset.diskIndex = String(item.diskIndex);
        else tr.removeAttribute('data-disk-index');
      }
    });
  }

  function patchHardwareFromFast(snap, allowDigitalText = false, memoryChanged = false) {
    if (!snap || state.activeView !== 'hardware') return;
    const tab = state.hwSubTab;
    if (allowDigitalText) updateHardwareThermalSummary(snap);
    if (tab === 'all') renderHardwareCpuMatrix(snap.cpu, allowDigitalText);
    if (tab === 'cpu' || (tab === 'all' && allowDigitalText)) renderHardwareCpuSection(snap, allowDigitalText);
    if ((allowDigitalText || memoryChanged) && (tab === 'all' || tab === 'memory')) renderHardwareMemorySection(snap.memory, true);
  }

  function renderHardwareView(snap) {
    if (!snap || state.activeView !== 'hardware') return;
    patchHardwareFromFast(snap, true);
    // Controller retains sampled trends without patching hidden device rows.
    renderHardwareGpuSection(snap);
    renderVisibleDiskRows(snap);
  }

  function renderVisibleDiskRows(snap) {
    if (state.hwSubTab === 'all') renderHardwareDiskQuickList(snap);
    if (state.hwSubTab === 'all' || state.hwSubTab === 'disk') renderHardwareDisksSection(snap);
  }

  function renderNetworkView(snap) {
    const net = snap.network;
    if (!net) return;
    const unit = state.settings.netRateUnit;
    const nowMs = performance.now();
    const isReplay = Boolean(snap.isReplay);
    const loop = Number.isFinite(net.loopbackDownMbps) !== Number.isFinite(net.loopbackUpMbps)
      ? `↓${fmtNetRateMbps(net.loopbackDownMbps, unit)} ↑${fmtNetRateMbps(net.loopbackUpMbps, unit)}`
      : fmtNetRateMbps(sumRates(net.loopbackDownMbps, net.loopbackUpMbps), unit);
    setText('netSummaryPhysical', `物理 ↓${fmtNetRateMbps(net.physicalDownMbps, unit)} ↑${fmtNetRateMbps(net.physicalUpMbps, unit)}`);
    setText('netSummaryLoop', `环回接口 ${loop}`);
    setText('netSummaryPeers', `TCP ${net.activeTcpCount} / UDP ${net.activeUdpCount}`);

    const elevBanner = document.getElementById('netElevationBanner');
    const netActive = net.perProcessNetStatus === 'active';
    if (elevBanner) setBannerHiddenAnimated(elevBanner, state.isElevated || netActive);
    const failure = document.getElementById('netTraceFailure');
    const reason = !isReplay && !netActive && state.isElevated && net.perProcessNetStatus === 'error'
      ? (net.perProcessNetError || '单进程网速采集失败，仍可查看网卡总速率。') : '';
    failure.hidden = !reason;
    setText('netTraceFailure', reason);

    const grid = document.getElementById('netAdaptersGrid');
    const toggleBtn = document.getElementById('btnToggleNetAdapters');
    if (grid) {
      const allAdapters = net.adapters || [];
      const primaryAdapters = allAdapters.filter(a => {
        const isLoop = Boolean(a.isLoopback);
        const isVirt = !isLoop && Boolean(a.isVirtual ?? a.isVirtualAdapter);
        const total = sumRates(a.downMbps, a.upMbps);
        const activeTraffic = total === null ? a.isUp || a.downMbps > 0 || a.upMbps > 0 : total >= 0.01;
        return (!isLoop && !isVirt) || activeTraffic;
      });
      if (primaryAdapters.length === 0) {
        const loop = allAdapters.find(a => a.isLoopback);
        if (loop) primaryAdapters.push(loop);
        else if (allAdapters.length > 0) primaryAdapters.push(allAdapters[0]);
      } else if (primaryAdapters.length < 3) {
        const loop = allAdapters.find(a => a.isLoopback && !primaryAdapters.includes(a));
        if (loop) primaryAdapters.push(loop);
      }
      const hiddenCount = Math.max(0, allAdapters.length - primaryAdapters.length);
      if (hiddenCount === 0) cancelNetAdapterScroll();
      if (toggleBtn) {
        toggleBtn.hidden = hiddenCount === 0;
        if (hiddenCount > 0) {
          const nextLbl = state.netShowAllAdapters
            ? `收起空闲虚拟 (${hiddenCount})`
            : `展开全部 (${allAdapters.length})`;
          const label = toggleBtn.firstElementChild;
          if (label.textContent !== nextLbl) label.textContent = nextLbl;
          toggleBtn.setAttribute('aria-expanded', String(state.netShowAllAdapters));
        }
      }
      const adapters = state.netShowAllAdapters ? allAdapters : primaryAdapters;
      const colBucket = String(Math.min(3, Math.max(1, adapters.length)));
      if (grid.dataset.adapterCols !== colBucket) grid.dataset.adapterCols = colBucket;
      const activeAdKeys = new Set();
      let prevCard = null;

      adapters.forEach((a, idx) => {
        const key = String(a.id || a.name || idx);
        activeAdKeys.add(key);
        let entry = netAdapterCardMap.get(key);
        if (!entry) {
          const box = document.createElement('div');
          box.className = 'kv-box net-adapter-card';

          const head = document.createElement('div');
          head.style.cssText = 'display:flex;justify-content:space-between;align-items:center;gap:6px;';
          const left = document.createElement('span');
          left.style.cssText = 'display:inline-flex;align-items:center;gap:6px;min-width:0;color:var(--accent);';
          const iconWrap = document.createElement('span');
          iconWrap.style.display = 'inline-flex';
          const nameEl = document.createElement('strong');
          nameEl.style.cssText = 'color:var(--text);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
          applyTruncatedTooltip(nameEl);
          left.append(iconWrap, nameEl);
          const tagEl = document.createElement('span');
          head.append(left, tagEl);

          const descEl = document.createElement('div');
          descEl.className = 'card-sub';
          descEl.style.cssText = 'margin:3px 0 6px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
          applyTruncatedTooltip(descEl);

          const meterRow = document.createElement('div');
          meterRow.className = 'net-adapter-meter-row';
          const makeLine = (lbl, colorVar) => {
            const line = document.createElement('div');
            line.className = 'net-adapter-meter-line';
            const l = document.createElement('span');
            l.className = 'net-adapter-meter-label mono';
            l.style.color = colorVar;
            l.textContent = lbl;
            const trk = document.createElement('span');
            trk.className = 'lx-meter-track';
            const fill = document.createElement('span');
            fill.className = 'lx-meter-fill';
            fill.style.setProperty('--lx-meter-fill-color', colorVar);
            trk.appendChild(fill);
            const valEl = document.createElement('span');
            valEl.className = 'mono';
            valEl.style.cssText = 'font-size:11.5px;white-space:nowrap;flex:none;';
            line.append(l, trk, valEl);
            meterRow.appendChild(line);
            return { fill, valEl };
          };
          const downLine = makeLine('↓下', 'var(--viz-net-down)');
          const upLine = makeLine('↑上', 'var(--viz-net-up)');

          const footEl = document.createElement('div');
          footEl.className = 'mono';
          footEl.style.cssText = 'font-size:11px;color:var(--text-muted);margin-top:4px;';

          box.append(head, descEl, meterRow, footEl);
          entry = {
            box, iconWrap, nameEl, tagEl, descEl,
            downFill: downLine.fill, downValEl: downLine.valEl,
            upFill: upLine.fill, upValEl: upLine.valEl,
            footEl
          };
          netAdapterCardMap.set(key, entry);
        }

        const isLoop = Boolean(a.isLoopback);
        const isVirt = !isLoop && Boolean(a.isVirtual ?? a.isVirtualAdapter);
        const isWifi = !isLoop && !isVirt && /wi-?fi|wlan|wireless|802\.11|无线/i.test(`${a.name || ''} ${a.description || ''}`);
        const typeKey = isLoop ? 'L' : (isVirt ? 'V' : (isWifi ? 'W' : 'P'));
        if (entry._typeKey !== typeKey) {
          entry._typeKey = typeKey;
          entry.iconWrap.innerHTML = isLoop ? ADAPTER_SVG_LOOP : (isVirt ? ADAPTER_SVG_VIRT : (isWifi ? ADAPTER_SVG_WIFI : ADAPTER_SVG_PHYS));
          entry.tagEl.className = `tag ${isLoop ? 'info' : (isVirt ? '' : 'ok')}`;
          entry.tagEl.textContent = isLoop ? '环回' : (isVirt ? '虚拟' : (isWifi ? '无线' : '物理'));
        }
        if (entry.nameEl.textContent !== (a.name || '')) entry.nameEl.textContent = a.name || '';
        if (entry.descEl.textContent !== (a.description || '')) entry.descEl.textContent = a.description || '';

        setRateMeter(entry.downFill, a.downMbps, netRateScale);
        setRateMeter(entry.upFill, a.upMbps, netRateScale);

        const downTxt = fmtNetRateMbps(a.downMbps, unit);
        if (entry.downValEl.textContent !== downTxt) entry.downValEl.textContent = downTxt;
        const upTxt = fmtNetRateMbps(a.upMbps, unit);
        if (entry.upValEl.textContent !== upTxt) entry.upValEl.textContent = upTxt;

        const fmtTotalMb = mb => {
          const v = Number(mb) || 0;
          if (v >= 1024) {
            const g = v / 1024;
            return `${g.toFixed(g >= 100 ? 1 : 2)} GiB`;
          }
          return `${v.toFixed(1)} MiB`;
        };
        const footTxt = `累计 ↓${fmtTotalMb(a.totalDownMb)} · ↑${fmtTotalMb(a.totalUpMb)}${a.linkSpeedMbps > 0 ? ` · ${a.linkSpeedMbps} Mbps 链路` : ''}`;
        if (entry.footEl.textContent !== footTxt) entry.footEl.textContent = footTxt;

        const expectedNext = prevCard ? prevCard.nextSibling : grid.firstChild;
        if (entry.box !== expectedNext) grid.insertBefore(entry.box, expectedNext);
        prevCard = entry.box;
      });

      for (const [k, entry] of netAdapterCardMap.entries()) {
        if (!activeAdKeys.has(k)) {
          if (entry.box.parentNode === grid) grid.removeChild(entry.box);
          netAdapterCardMap.delete(k);
        }
      }
    }

    const netCtrl = tables.networkConn;
    const rawConns = net.connections || [];
    let list;
    if (Bridge.hasHost()) {
      list = rawConns;
    } else {
      const q = (state.netSearch || '').trim().toLowerCase();
      const filtered = rawConns.filter(c => {
        if (state.netDomain !== 'ALL' && c.domain !== state.netDomain) return false;
        if (!q) return true;
        if (q.startsWith(':')) {
          const portQ = q.slice(1);
          if (!portQ) return true;
          return String(c.localPort) === portQ || String(c.remotePort) === portQ;
        }
        const localEp = `${c.localAddress || ''}:${c.localPort || ''}`.toLowerCase();
        const remoteEp = c.remotePort ? `${c.remoteAddress || ''}:${c.remotePort}`.toLowerCase() : (c.remoteAddress || '').toLowerCase();
        return (c.processName || '').toLowerCase().includes(q) ||
          String(c.pid) === q ||
          String(c.localPort) === q ||
          String(c.remotePort) === q ||
          localEp.includes(q) ||
          remoteEp.includes(q);
      });
      list = netCtrl ? sortItems(filtered, netCtrl.sortBy, netCtrl.sortDesc, {
        processName: c => c.processName,
        pid: c => c.pid,
        protocol: c => c.protocol,
        state: c => c.state,
        domain: c => NET_DOMAIN_LABELS[c.domain] || c.domain,
        downBytesSec: c => c.downBytesSec || 0,
        upBytesSec: c => c.upBytesSec || 0,
        localEndpoint: c => `${c.localAddress}:${c.localPort}`,
        remoteEndpoint: c => `${c.remoteAddress}:${c.remotePort}`
      }) : filtered;
    }

    const shownList = list.slice(0, 200);
    const totalCount = typeof net.totalConnectionCount === 'number' ? net.totalConnectionCount : rawConns.length;
    const filteredCount = typeof net.filteredConnectionCount === 'number' ? net.filteredConnectionCount : list.length;
    setText('netFooterSummary', `已显示 ${shownList.length} / 共 ${filteredCount} 条匹配（总计 ${totalCount} 条连接）`);

    fitLongId(netCtrl, 'pid', largestPid(shownList));
    const connOccMap = new Map();
    const keyedShownList = shownList.map(c => {
      const base = `${c.protocol}:${c.pid}:${c.createTime || '0'}:${c.localAddress}:${c.localPort}:${c.remoteAddress}:${c.remotePort}`;
      const occ = connOccMap.get(base) || 0;
      connOccMap.set(base, occ + 1);
      return { item: c, stableKey: `${base}#${occ}` };
    });

    const replayNoConns = state.streamState === 'REPLAY' && rawConns.length === 0;
    const emptyMsg = replayNoConns
      ? '历史回放帧未录制逐连接明细，请返回实时查看活跃网络连接'
      : (state.restoredFilters.net ? '当前显示的是上次保存的网络筛选条件，未匹配到连接' : '无匹配网络连接');

    const hadFocus = netTabStop && document.activeElement === netTabStop;
    let firstEligible = null;
    patchKeyedTableBody('netConnTableBody', netCtrl, keyedShownList,
      entry => entry.stableKey,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'pid') {
          td.className = 'instance-number';
          td.dataset.connTip = '';
        } else if (col.id === 'protocol' || col.id === 'state') {
          td.className = 'mono';
          td.dataset.connTip = '';
        } else if (col.id === 'domain') {
          td.className = 'conn-domain';
        } else if (col.id === 'localEndpoint' || col.id === 'remoteEndpoint') {
          td.className = 'mono';
          const span = document.createElement('span');
          span.style.cssText = 'display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
          span.dataset.connTip = '';
          td.appendChild(span);
          td._refs = { span };
        } else if (col.id === 'processName') {
          const wrap = document.createElement('span');
          wrap.className = 'name-with-icon';
          const iconSlot = Icons ? Icons.createAppIconSlot({ size: 16, category: 'app', riskLevel: 'L0' }) : null;
          const span = document.createElement('span');
          span.className = 'name-with-icon__text';
          span.style.fontWeight = '600';
          span.dataset.connTip = '';
          if (iconSlot) wrap.append(iconSlot, span);
          else wrap.append(span);
          td.appendChild(wrap);
          td._refs = { span, iconSlot };
        } else if (col.id === 'downBytesSec' || col.id === 'upBytesSec') {
          const mtr = createMeterCellDom({ fillColor: col.id === 'upBytesSec' ? 'var(--viz-net-up)' : 'var(--viz-net-down)' });
          td.className = 'conn-rate';
          mtr.textEl.dataset.connTip = '';
          td.appendChild(mtr.cell);
          td._refs = mtr;
        }
        return td;
      }, (colId, td, wrap) => {
        const c = wrap.item;
        switch (colId) {
          case 'processName':
            if (td._refs.iconSlot && Icons) {
              const connKey = c.pid && c.createTime ? `${c.pid}:${c.createTime}` : '';
              const ownerProc = connKey ? rowDomMap.get(connKey)?.tr?._lastProc : null;
              Icons.updateAppIconSlot(td._refs.iconSlot, {
                category: ownerProc?.category || '',
                name: c.processName || ownerProc?.name || '',
                riskLevel: ownerProc?.riskLevel || 'L0',
                iconKey: c.iconKey || ownerProc?.iconKey || null
              });
            }
            if (td._refs.span.textContent !== (c.processName || '')) {
              td._refs.span.textContent = c.processName || '';
            }
            break;
          case 'pid':
            if (td.textContent !== String(c.pid)) td.textContent = String(c.pid);
            break;
          case 'protocol':
            if (td.textContent !== c.protocol) td.textContent = c.protocol;
            break;
          case 'state':
            if (td.textContent !== c.state) td.textContent = c.state;
            break;
          case 'domain': {
            if (td._cachedDom !== c.domain) {
              td._cachedDom = c.domain;
              const domSvg = c.domain === 'WAN' ? DOMAIN_SVG_WAN : (c.domain === 'LAN' ? DOMAIN_SVG_LAN : (c.domain === 'LISTEN' ? DOMAIN_SVG_LISTEN : DOMAIN_SVG_LOOP));
              const cls = c.domain === 'WAN' ? 'warn' : (c.domain === 'LAN' ? 'ok' : 'info');
              td.innerHTML = `<span class="tag ${cls}">${domSvg}<span>${esc(NET_DOMAIN_LABELS[c.domain] || c.domain)}</span></span>`;
            }
            break;
          }
          case 'downBytesSec':
          case 'upBytesSec': {
            if (!netActive || !normalizeCreateTime(c.createTime)) {
              applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
              quantizeMeter(td._refs.fill, 0, '_qFill');
              td.style.color = 'var(--text-muted)';
              const missing = isReplay ? '未记录' : netActive || state.isElevated ? '—' : '需管理员';
              if (td._refs.textEl.textContent !== missing) td._refs.textEl.textContent = missing;
            } else {
              const val = colId === 'upBytesSec' ? (c.upBytesSec || 0) : (c.downBytesSec || 0);
              const heat = evalCellHeat('conn', wrap.stableKey, colId, 'connRate', val / 1_000_000, isReplay, nowMs);
              applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
              quantizeMeter(td._refs.fill, logScaleNetBytes(val), '_qFill');
              td.style.color = val < 1000 && heat === 0 ? 'var(--text-muted)' : '';
              const txt = fmtNetRateBytes(val, unit);
              if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
            }
            break;
          }
          case 'localEndpoint': {
            const txt = `${c.localAddress}:${c.localPort}`;
            if (td._refs.span.textContent !== txt) td._refs.span.textContent = txt;
            break;
          }
          case 'remoteEndpoint': {
            const txt = `${c.remoteAddress}${c.remotePort ? ':' + c.remotePort : ''}`;
            if (td._refs.span.textContent !== txt) td._refs.span.textContent = txt;
            break;
          }
        }
      }, {
        onRowBind(tr, wrap) {
          tr._item = wrap.item;
          tr.dataset.pid = String(wrap.item.pid || 0);
          const canInspect = !isReplay && wrap.item.pid > 0 && instanceTime(wrap.item.createTime);
          if (canInspect) {
            firstEligible ||= tr;
            if (!tr.hasAttribute('tabindex')) tr.tabIndex = -1;
          } else if (tr.hasAttribute('tabindex')) tr.removeAttribute('tabindex');
          tr.style.cursor = canInspect ? 'pointer' : '';
          tr.title = canInspect ? '查看所属进程' : '';
        },
        externalEmptyEl: document.getElementById('netEmptyState'),
        emptyMsgEl: document.getElementById('netEmptyMessage'),
        clearBtnEl: document.getElementById('btnClearNetFilters'),
        restored: state.restoredFilters.net,
        emptyText: emptyMsg,
        heatPrefix: 'conn'
      });
    if (!netTabStop?.isConnected || !netTabStop.hasAttribute('tabindex')) {
      setConnectionTabStop(firstEligible);
      // Never transfer keyboard activation to a different connection on removal.
      if (hadFocus) document.getElementById('netConnSearch')?.focus({ preventScroll: true });
    } else if (hadFocus && document.activeElement !== netTabStop) {
      netTabStop.focus({ preventScroll: true });
    }
  }

  function renderStartupElevationBar() {
    const bar = document.getElementById('startupElevationBar');
    if (!bar) return;
    if (state.startupRecovery) {
      populateRecoveryBar(bar, state.startupRecovery);
    } else {
      populateRecoveryBar(bar, null);
    }
  }

  function renderServiceElevationBar() {
    const bar = document.getElementById('serviceElevationBar');
    if (!bar) return;
    if (state.serviceRecovery) {
      populateRecoveryBar(bar, state.serviceRecovery);
      return;
    }
    if (!state.isElevated && !state.serviceGuidanceDismissed) {
      populateRecoveryBar(bar, {
        tone: 'info',
        message: '当前为标准权限，启停大部分系统服务需要管理员权限',
        ctaLabel: '切换为管理员运行',
        showElevate: true,
        dismissible: true,
        handoffOverrides: { activeView: 'startup' },
        onDismiss: () => {
          state.serviceGuidanceDismissed = true;
          populateRecoveryBar(bar, null);
        }
      });
      return;
    }
    populateRecoveryBar(bar, null);
  }

  function applyPendingHighlightIfReady() {
    const ht = state.pendingHighlightTarget;
    if (!ht) return;
    let targetEl = null;
    if (ht.kind === 'startup' && ht.id) {
      targetEl = Array.from(document.querySelectorAll('#startupTableBody tr[data-startup-id]'))
        .find(r => r.dataset.startupId === ht.id);
    } else if (ht.kind === 'service' && ht.id) {
      targetEl = Array.from(document.querySelectorAll('#serviceTableBody tr[data-service-name]'))
        .find(r => r.dataset.serviceName === ht.id);
    } else if (ht.kind === 'process' && ht.id) {
      targetEl = rowDomMap.get(ht.id)?.tr;
      if (!targetEl?.isConnected) return;
      if (targetEl && state.snapshot) {
        const entry = rowDomMap.get(targetEl.dataset.key);
        if (entry && entry._dirty && entry.tr._lastProc) {
          const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
          const { isReplay, netActive, replayNetRecorded } = getProcessReplayNetFlags(state.snapshot);
          updateProcessRowContent(entry, entry.tr._lastProc, visCols, isReplay, netActive, replayNetRecorded, performance.now(), true);
          entry._dirty = false;
        }
      }
    } else if (ht.kind === 'sort' && ht.id) {
      targetEl = document.querySelector(`#procHeadRow th[data-col-id="${ht.id}"]`);
    }
    if (!targetEl) return;

    state.pendingHighlightTarget = null;
    highlightLocatedElement(targetEl, { block: 'nearest', legacyClass: 'handoff-highlight' });
  }

  let startupRequest = 0;
  function setTableLoadingOverlay(overlayId, busy) {
    const el = document.getElementById(overlayId);
    if (!el) return;
    el.hidden = !busy;
    el.setAttribute('aria-busy', String(Boolean(busy)));
  }

  function loadStartupAndServices(opts = {}) {
    const request = ++startupRequest;
    const isCurrent = () => request === startupRequest && state.activeView === 'startup';
    renderStartupElevationBar();
    renderServiceElevationBar();
    const startupLoadingEmpty = !state.startupItems.length;
    const serviceLoadingEmpty = !state.services.length;
    if (startupLoadingEmpty) {
      setTableLoadingOverlay('startupLoadingOverlay', true);
      setText('startupFooterSummary', '正在读取开机启动项…');
    }
    if (serviceLoadingEmpty) {
      setTableLoadingOverlay('serviceLoadingOverlay', true);
      setText('serviceFooterSummary', '正在读取系统服务…');
    }
    let startupOk = false;
    let serviceOk = false;
    const pStartup = Bridge.invoke('startup.list').then(res => {
      if (!isCurrent()) return res;
      if (res.ok && Array.isArray(res.data)) {
        startupOk = true;
        state.startupItems = res.data;
        setText('badgeStartup', String(res.data.length));
        renderStartupTable();
        applyPendingHighlightIfReady();
      }
      return res;
    }).finally(() => {
      if (request === startupRequest) {
        setTableLoadingOverlay('startupLoadingOverlay', false);
        if (startupLoadingEmpty && !startupOk && !state.startupItems.length) {
          setText('startupFooterSummary', '0 项启动项');
        }
      }
    });
    const pService = Bridge.invoke('service.list').then(res => {
      if (!isCurrent()) return res;
      if (res.ok && Array.isArray(res.data)) {
        serviceOk = true;
        state.services = res.data;
        renderServiceTable();
        applyPendingHighlightIfReady();
      }
      return res;
    }).finally(() => {
      if (request === startupRequest) {
        setTableLoadingOverlay('serviceLoadingOverlay', false);
        if (serviceLoadingEmpty && !serviceOk && !state.services.length) {
          setText('serviceFooterSummary', '0 项服务');
        }
      }
    });
    if (opts && opts.notify) {
      Promise.all([pStartup, pService]).then(([rSt, rSv]) => {
        if (!isCurrent()) return;
        if (opts.source === 'startup') {
          showToast(
            rSt?.ok ? `已刷新开机启动项（共 ${(rSt.data || []).length} 项）` : (rSt?.message || '刷新开机启动项失败'),
            rSt?.ok ? 'ok' : 'err'
          );
        } else if (opts.source === 'services') {
          showToast(
            rSv?.ok ? `已刷新系统服务列表（共 ${(rSv.data || []).length} 项）` : (rSv?.message || '刷新系统服务失败'),
            rSv?.ok ? 'ok' : 'err'
          );
        } else {
          const ok = Boolean(rSt?.ok && rSv?.ok);
          showToast(ok ? '已刷新启动项与系统服务列表' : '部分列表刷新失败', ok ? 'ok' : 'warn');
        }
      }).catch(() => showToast('刷新列表失败', 'err'));
    }
  }

  const SIG_STATUS_META = {
    Valid: ['验证有效', 'ok'], '验证有效': ['验证有效', 'ok'],
    Unsigned: ['未检出嵌入签名', ''], '未检出嵌入签名': ['未检出嵌入签名', ''],
    Invalid: ['签名无效', 'danger'], '签名无效': ['签名无效', 'danger'],
    Unverifiable: ['无法验证', 'warn'], '无法验证': ['无法验证', 'warn']
  };

  function isMicrosoftSignedItem(x) {
    if (!x) return false;
    const valid = x.signatureStatus === 'Valid' || x.signatureStatus === '验证有效';
    return valid && (x.isMicrosoftSigned === true || /microsoft/i.test(x.publisher || ''));
  }

  function renderSigCellDom(td, item) {
    const [lbl, tone] = SIG_STATUS_META[item.signatureStatus] || [item.signatureStatus || '—', ''];
    const key = `${item.publisher || ''}|${lbl}|${item.signatureTarget || ''}`;
    if (td._cachedSig === key) return;
    td._cachedSig = key;
    const targetBadge = item.signatureTarget ? `<span class="sig-target-badge">${esc(item.signatureTarget)}</span>` : '';
    const pubHtml = item.publisher ? `<div class="startup-subline" title="${esc(item.publisher)}">${esc(item.publisher)}</div>` : '';
    td.innerHTML = `<div style="display:flex;align-items:center;gap:4px;flex-wrap:wrap;"><span class="tag ${tone}">${esc(lbl)}</span>${targetBadge}</div>${pubHtml}`;
  }

  function setStartupSubTab(tab, opts = {}) {
    const norm = tab === 'services' ? 'services' : 'startup';
    state.startupSubTab = norm;
    syncTab(tabCtrls.startup, 'startup-tab-' + norm);
    const pStart = document.getElementById('startupPanelStartup');
    const pSvc = document.getElementById('startupPanelServices');
    if (pStart) { pStart.hidden = norm !== 'startup'; pStart.style.display = norm === 'startup' ? 'flex' : 'none'; }
    if (pSvc) { pSvc.hidden = norm !== 'services'; pSvc.style.display = norm === 'services' ? 'flex' : 'none'; }
    const cStart = document.getElementById('btnStartupColConfig');
    const cSvc = document.getElementById('btnServicesColConfig');
    if (cStart) cStart.hidden = norm !== 'startup';
    if (cSvc) cSvc.hidden = norm !== 'services';
    if (norm === 'startup') tables.startup?.applyColWidths?.();
    else tables.services?.applyColWidths?.();
    if (!opts.skipRender) {
      if (norm === 'startup') renderStartupTable();
      else renderServiceTable();
    }
    requestAnimationFrame(() => {
      if (norm === 'startup') tables.startup?.applyColWidths?.();
      else tables.services?.applyColWidths?.();
    });
  }

  function openStartupDetailsPopover(anchorEl, cur) {
    if (!anchorEl || !cur) return;
    const [sigLbl] = SIG_STATUS_META[cur.signatureStatus] || [cur.signatureStatus || '未知'];
    const existTxt = cur.fileExists === true ? '文件存在' : (cur.fileExists === false ? '文件缺失（断链）' : '未核实');
    const wrap = document.createElement('div');
    wrap.style.cssText = 'width:360px;display:flex;flex-direction:column;gap:8px;font-size:12px;';
    wrap.innerHTML = `
      <div style="font-weight:600;color:var(--text);">开机启动项详情 · ${esc(cur.name)}</div>
      <div class="kv-grid">
        <div class="kv-box"><div class="kv-label">发布者</div><div class="kv-val">${esc(cur.publisher || '未知')}</div></div>
        <div class="kv-box"><div class="kv-label">数字签名</div><div class="kv-val">${esc(sigLbl)}${cur.signatureTarget ? ' · ' + esc(cur.signatureTarget) : ''}</div></div>
        <div class="kv-box"><div class="kv-label">文件状态</div><div class="kv-val">${esc(existTxt)}</div></div>
        <div class="kv-box"><div class="kv-label">禁用时间</div><div class="kv-val mono">${esc(cur.disabledAtUtc || (cur.enabled ? '未禁用' : '未知'))}</div></div>
      </div>
      ${cur.fileDescription ? `<div class="card-sub">说明：${esc(cur.fileDescription)}</div>` : ''}
      <div class="code-box">${esc(cur.executablePath || cur.command || '(空)')}</div>
      ${cur.command && cur.executablePath && cur.command !== cur.executablePath ? `<div class="code-box">${esc(cur.command)}</div>` : ''}
    `;
    Portal.openPopover({ anchorEl, triggerEl: anchorEl, toggle: false, draggable: true, preferY: 'bottom', preferX: 'right', offset: 6, pad: 12, ariaLabel: `启动项详情 ${cur.name}`, content: wrap });
  }

  function renderStartupTable() {
    renderStartupElevationBar();
    const q = (state.serviceSearch || '').trim().toLowerCase();
    const allItems = state.startupItems || [];
    const filtered = allItems.filter(x => (!state.hideMsSigned || !isMicrosoftSignedItem(x)) && (!q ||
      [x.name, x.fileDescription, x.publisher, x.executablePath, x.command].some(f => String(f || '').toLowerCase().includes(q))));
    const ctrl = tables.startup;
    const sorted = ctrl ? sortItems(filtered, ctrl.sortBy, ctrl.sortDesc, {
      name: x => x.name,
      publisher: x => x.publisher || x.signatureStatus || '',
      scope: x => STARTUP_SCOPE_LABELS[x.scope] || x.scopeLabel || x.scope,
      status: x => x.enabled ? 1 : 0,
      actions: x => x.enabled ? 1 : 0
    }) : filtered;
    setText('startupFooterSummary', `已显示 ${sorted.length} / 总计 ${allItems.length} 项启动项${state.hideMsSigned ? '（已隐藏 Microsoft 签名）' : ''}`);

    const getStartupKey = (item) => item.id || `${item.scope}:${item.name}`;

    const handleStartupOutcome = (res, cur, actionDesc = '修改启动项') => {
      showToast(res?.message || res?.errorCode || '操作完成', res?.ok ? 'ok' : 'err');
      if (res?.ok) {
        state.startupRecovery = null;
        loadStartupAndServices();
        return;
      }
      if (isElevatableError(res)) {
        state.startupRecovery = {
          tone: 'warning',
          message: res?.message || `${actionDesc}「${cur.name}」需要管理员权限。`,
          ctaLabel: '切换为管理员继续',
          showElevate: true,
          dismissible: true,
          handoffOverrides: {
            activeView: 'startup',
            highlightTarget: { kind: 'startup', id: cur.id, label: cur.name }
          },
          onDismiss: () => {
            state.startupRecovery = null;
            renderStartupElevationBar();
          }
        };
        renderStartupElevationBar();
      } else if (isElevatedKernelProtectedError(res)) {
        state.startupRecovery = {
          tone: 'info',
          message: '当前已为管理员权限，该对象受系统保护，无法修改',
          showElevate: false,
          dismissible: true,
          onDismiss: () => {
            state.startupRecovery = null;
            renderStartupElevationBar();
          }
        };
        renderStartupElevationBar();
      }
    };

    const runStartupToggle = (cur) => {
      if (!cur) return;
      const key = getStartupKey(cur);
      if (startupActionInFlight.has(key)) return;
      startupActionInFlight.add(key);
      renderStartupTable();
      Bridge.invoke('startup.toggle', { scope: cur.scope, name: cur.name, enable: !cur.enabled })
        .then(res => handleStartupOutcome(res, cur, '修改启动项'))
        .catch(() => showToast('修改启动项失败', 'err'))
        .finally(() => {
          startupActionInFlight.delete(key);
          renderStartupTable();
        });
    };

    patchKeyedTableBody('startupTableBody', ctrl, sorted,
      getStartupKey,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'name') {
          const rowWrap = document.createElement('div');
          rowWrap.className = 'dual-line-with-icon';
          const iconSlot = Icons ? Icons.createAppIconSlot({ size: 16, category: 'app' }) : null;
          const bodyCol = document.createElement('div');
          bodyCol.className = 'dual-line-with-icon__body';
          const mainEl = document.createElement('div');
          mainEl.className = 'proc-name-main name-with-icon';
          const titleSpan = document.createElement('span');
          titleSpan.className = 'name-with-icon__text';
          const missBadge = document.createElement('span');
          missBadge.className = 'tag danger';
          missBadge.textContent = '文件缺失';
          missBadge.style.marginLeft = '4px';
          missBadge.hidden = true;
          mainEl.append(titleSpan, missBadge);
          const subEl = document.createElement('div');
          subEl.className = 'startup-subline mono';
          applyTruncatedTooltip(mainEl, () => titleSpan.textContent || '');
          applyTruncatedTooltip(subEl);
          bodyCol.append(mainEl, subEl);
          if (iconSlot) rowWrap.append(iconSlot, bodyCol);
          else rowWrap.append(bodyCol);
          td.append(rowWrap);
          td._refs = { iconSlot, titleSpan, missBadge, subEl };
        } else if (col.id === 'actions') {
          const group = document.createElement('div');
          group.className = 'table-actions-group';

          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'tool-btn';
          btn.style.height = '26px';
          Portal.attachTooltip(btn, () => '修改此系统级启动项需要管理员权限', {
            shouldShow: () => Boolean(td._needShield),
            delayMs: 500,
            preferY: 'bottom'
          });
          btn.addEventListener('click', () => {
            const cur = td.closest('tr')?._item;
            if (cur) runStartupToggle(cur);
          });

          const moreBtn = document.createElement('button');
          moreBtn.type = 'button';
          moreBtn.className = 'tool-btn action-more-btn btn-action-more';
          moreBtn.setAttribute('aria-label', '启动项更多操作');
          moreBtn.title = '更多操作';
          moreBtn.textContent = '⋯';
          moreBtn.addEventListener('click', (e) => {
            e.stopPropagation();
            const cur = td.closest('tr')?._item;
            if (!cur) return;
            const key = getStartupKey(cur);
            const busy = startupActionInFlight.has(key);
            Portal.openMenu({
              anchorEl: moreBtn,
              triggerEl: moreBtn,
              toggle: true,
              preferY: 'bottom',
              preferX: 'right',
              offset: 6,
              items: [
                {
                  label: '打开文件位置',
                  disabled: !cur.command,
                  onClick: () => {
                    Bridge.invoke('startup.openLocation', {
                      name: cur.name,
                      scope: cur.scope,
                      location: cur.command,
                      command: cur.command
                    }).then(res => handleStartupOutcome(res, cur, '打开文件位置'));
                  }
                },
                {
                  label: '复制命令行 / 路径',
                  disabled: !cur.command,
                  onClick: () => copyTextWithToast(cur.command, '已复制启动路径')
                },
                {
                  label: '查看详情',
                  onClick: () => openStartupDetailsPopover(moreBtn, cur)
                },
                { separator: true },
                {
                  label: cur.enabled ? '禁用此启动项' : '启用此启动项',
                  disabled: busy,
                  onClick: () => runStartupToggle(cur)
                }
              ]
            });
          });

          group.append(btn, moreBtn);
          td.appendChild(group);
          td._refs = { btn, moreBtn };
        }
        return td;
      }, (colId, td, item, _idx, tr) => {
        tr.classList.add('startup-table-row');
        if (!tr.dataset.startupId) tr.dataset.startupId = getStartupKey(item);
        switch (colId) {
          case 'name': {
            if (td._refs.iconSlot && Icons) {
              Icons.updateAppIconSlot(td._refs.iconSlot, {
                kind: item.fileExists === false ? 'startup_missing' : '',
                category: 'app',
                name: item.executablePath || item.exePath || item.command || item.name || '',
                iconKey: item.fileExists === false ? null : (item.iconKey || null)
              });
            }
            if (td._refs.titleSpan.textContent !== (item.name || '')) {
              td._refs.titleSpan.textContent = item.name || '';
            }
            td._refs.missBadge.hidden = item.fileExists !== false;
            const subTxt = [item.fileDescription, item.executablePath || item.command].filter(Boolean).join(' · ');
            if (td._refs.subEl.textContent !== subTxt) {
              td._refs.subEl.textContent = subTxt;
            }
            break;
          }
          case 'publisher':
            renderSigCellDom(td, item);
            break;
          case 'scope': {
            const label = STARTUP_SCOPE_LABELS[item.scope] || item.scopeLabel || item.scope;
            if (td._cachedScope !== label) {
              td._cachedScope = label;
              // Allow a break only at the folder boundary, never at the last character.
              const content = esc(label).replace(/^(.+)(文件夹)$/, '<span>$1</span><span>$2</span>');
              td.innerHTML = `<span class="tag startup-scope">${content}</span>`;
            }
            break;
          }
          case 'status': {
            const stKey = `${item.enabled}|${item.disabledAtUtc || ''}`;
            if (td._cachedEnabled !== stKey) {
              td._cachedEnabled = stKey;
              td.title = item.disabledAtUtc ? `禁用时间：${item.disabledAtUtc}` : '';
              td.innerHTML = `<span class="tag ${item.enabled ? 'ok' : 'warn'}">${item.enabled ? '已启用' : '已禁用'}</span>`;
            }
            break;
          }
          case 'actions': {
            const btn = td._refs.btn;
            const busy = startupActionInFlight.has(getStartupKey(item));
            const needShield = !state.isElevated && item.requiresElevation === true;
            td._needShield = needShield;
            btn.disabled = busy;
            const key = `${item.enabled}|${needShield}|${busy}`;
            if (td._cachedAct !== key) {
              td._cachedAct = key;
              btn.replaceChildren();
              if (needShield) {
                const shield = document.createElement('span');
                shield.className = 'btn-shield-icon';
                shield.setAttribute('aria-hidden', 'true');
                shield.innerHTML = SHIELD_SMALL_SVG;
                btn.appendChild(shield);
              }
              const lblSpan = document.createElement('span');
              lblSpan.textContent = busy ? '处理中' : (item.enabled ? '禁用' : '启用');
              btn.appendChild(lblSpan);
            }
            break;
          }
        }
      }, { emptyText: '当前未发现注册表或启动文件夹项' });
  }

  function openServiceDetailsPopover(anchorEl, cur) {
    if (!anchorEl || !cur) return;
    const lbl = SERVICE_STATUS_LABELS[cur.status] || cur.status;
    const [sigLbl] = SIG_STATUS_META[cur.signatureStatus] || [cur.signatureStatus || '未核实'];
    const wrap = document.createElement('div');
    wrap.style.cssText = 'width:376px;display:flex;flex-direction:column;gap:8px;font-size:12px;';
    wrap.innerHTML = `
      <div style="font-weight:600;color:var(--text);">系统服务详情 · ${esc(cur.name)}</div>
      <div class="kv-grid">
        <div class="kv-box"><div class="kv-label">启动类型 / 账户</div><div class="kv-val">${esc(cur.startType || '未知')}${cur.account ? ' · ' + esc(cur.account) : ''}</div></div>
        <div class="kv-box"><div class="kv-label">当前状态</div><div class="kv-val">${esc(lbl)}</div></div>
        <div class="kv-box"><div class="kv-label">关联 PID</div><div class="kv-val mono">${cur.pid > 0 ? cur.pid : '未驻留进程'}</div></div>
        <div class="kv-box"><div class="kv-label">数字签名</div><div class="kv-val">${esc(sigLbl)}${cur.signatureTarget ? ' · ' + esc(cur.signatureTarget) : ''}</div></div>
      </div>
      <div class="card-sub">${esc(cur.description || cur.displayName || cur.name)}</div>
      ${cur.imagePath ? `<div class="code-box">宿主映像：${esc(cur.imagePath)}</div>` : ''}
      ${cur.serviceDll ? `<div class="code-box">ServiceDll：${esc(cur.serviceDll)}</div>` : ''}
      <div style="display:flex;gap:8px;justify-content:flex-end;">
        <button type="button" class="tool-btn" id="popCopySvcName">复制服务名</button>
        ${cur.pid > 0 && instanceTime(cur.createTime) && !govReplay()
          ? '<button type="button" class="tool-btn primary" id="popInspectSvcProc">查看所属进程详情</button>' : ''}
      </div>
    `;
    wrap.querySelector('#popCopySvcName')?.addEventListener('click', () => copyTextWithToast(cur.name, '已复制服务名'));
    wrap.querySelector('#popInspectSvcProc')?.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: false });
      inspectCapturedOwner(cur, anchorEl);
    });
    Portal.openPopover({
      anchorEl,
      triggerEl: anchorEl,
      toggle: false,
      draggable: true,
      preferY: 'bottom',
      preferX: 'right',
      offset: 6,
      pad: 12,
      ariaLabel: `系统服务详情 ${cur.name}`,
      content: wrap
    });
  }

  function updateServiceOwner(td, service) {
    const hasPid = Number.isInteger(service.pid) && service.pid > 0;
    const canInspect = hasPid && instanceTime(service.createTime) && !govReplay();
    const pid = hasPid ? String(service.pid) : '—';
    td.title = canInspect ? `查看 ${service.processName || '所属进程'} (PID ${pid})`
      : !hasPid ? '该服务当前未运行或无独立宿主进程'
      : 'PID ' + pid + ' · ' + (govReplay() ? '回放期间不读取实时进程' : '暂未取得进程的创建时间，请稍后刷新');
    // Rows are keyed by service name, NOT by the process hosting the service.
    // Preserve the actual button only while it still represents that instance.
    let button = td.firstElementChild;
    if (!canInspect || !sameProcess(button?._serviceOwner, service)) {
      if (button && button === document.activeElement) document.getElementById('serviceSearch')?.focus();
      if (!canInspect) {
        if (button || td.textContent !== pid) td.textContent = pid;
        return;
      }
      button = document.createElement('button');
      button.type = 'button';
      button.className = 'service-owner';
      button.textContent = pid;
      button._serviceOwner = { name: service.name, pid: service.pid, createTime: service.createTime };
      button.addEventListener('click', event => {
        event.stopPropagation();
        const live = td.closest('tr')?._item;
        if (button.isConnected && sameProcess(live, button._serviceOwner)) inspectCapturedOwner(live, button);
      });
      td.replaceChildren(button);
    }
    button.title = td.title;
    button.setAttribute('aria-label', td.title);
  }

  function renderServiceTable() {
    renderServiceElevationBar();
    const q = (state.serviceSearch || '').trim().toLowerCase();
    const allSvcs = state.services || [];
    const filtered = allSvcs.filter(s => (!state.hideMsSigned || !isMicrosoftSignedItem(s)) && (!q ||
      [s.name, s.displayName, s.description, s.serviceDll, s.publisher, String(s.pid || '')].some(f => String(f || '').toLowerCase().includes(q))));

    const ctrl = tables.services;
    const statusWeight = (st) => st === 'Running' ? 4 : (st === 'StartPending' || st === 'ContinuePending' ? 3 : (st === 'Stopped' ? 1 : 2));
    const sorted = ctrl ? sortItems(filtered, ctrl.sortBy, ctrl.sortDesc, {
      name: s => s.displayName || s.name,
      startType: s => s.startType || '',
      publisher: s => s.signatureStatus || s.publisher || '',
      pid: s => s.pid || 0,
      status: s => statusWeight(s.status),
      actions: s => s.status === 'Running' ? 1 : 0
    }) : filtered;

    const shownList = sorted.slice(0, 150);
    fitLongId(ctrl, 'pid', largestPid(shownList));
    setText('serviceFooterSummary', `已显示 ${shownList.length} / 共 ${filtered.length} 项匹配（总计 ${allSvcs.length} 项服务${state.hideMsSigned ? ' · 已隐藏 Microsoft 签名' : ''}）`);

    const handleSvcResult = (cur, res, actionLabel) => {
      showToast(res?.message || res?.errorCode || `${actionLabel}完成`, res?.ok ? 'ok' : 'err');
      if (res?.ok) {
        state.serviceRecovery = null;
        scheduleServiceRefreshBackoff();
        return;
      }
      if (isElevatableError(res)) {
        state.serviceRecovery = {
          serviceName: cur.name,
          tone: 'warning',
          message: res?.message || `${actionLabel}服务「${cur.displayName || cur.name}」需要管理员权限。`,
          ctaLabel: '切换为管理员继续',
          showElevate: true,
          dismissible: true,
          handoffOverrides: {
            activeView: 'startup',
            highlightTarget: { kind: 'service', id: cur.name, label: cur.displayName || cur.name }
          },
          onDismiss: () => {
            state.serviceRecovery = null;
            renderServiceTable();
          }
        };
        renderServiceTable();
      } else if (isElevatedKernelProtectedError(res)) {
        state.serviceRecovery = {
          serviceName: cur.name,
          tone: 'info',
          message: '当前已为管理员权限，该对象受系统内核级保护，无法修改或停止',
          showElevate: false,
          dismissible: true,
          onDismiss: () => {
            state.serviceRecovery = null;
            renderServiceTable();
          }
        };
        renderServiceTable();
      }
    };

    const runServiceCmd = (cur, cmd, actionLabel) => {
      if (!cur || serviceActionInFlight.has(cur.name)) return;
      serviceActionInFlight.add(cur.name);
      renderServiceTable();
      Bridge.invoke(cmd, { name: cur.name })
        .then(res => handleSvcResult(cur, res, actionLabel))
        .catch(() => showToast(`${actionLabel}服务失败`, 'err'))
        .finally(() => {
          serviceActionInFlight.delete(cur.name);
          renderServiceTable();
        });
    };

    patchKeyedTableBody('serviceTableBody', ctrl, shownList, s => s.name,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'name') {
          const rowWrap = document.createElement('div');
          rowWrap.className = 'dual-line-with-icon';
          const iconSlot = Icons ? Icons.createAppIconSlot({ size: 16, kind: 'service' }) : null;
          const bodyCol = document.createElement('div');
          bodyCol.className = 'dual-line-with-icon__body';
          const mainRow = document.createElement('div');
          mainRow.className = 'proc-name-main name-with-icon';
          const nameSpan = document.createElement('span');
          nameSpan.className = 'name-with-icon__text';
          const critBadge = document.createElement('span');
          critBadge.className = 'tag danger';
          critBadge.textContent = '核心锁';
          critBadge.style.marginLeft = '4px';
          critBadge.hidden = true;
          mainRow.append(nameSpan, critBadge);
          applyTruncatedTooltip(mainRow, () => nameSpan.textContent || '');

          const subEl = document.createElement('div');
          subEl.className = 'proc-meta-sub';
          applyTruncatedTooltip(subEl);

          bodyCol.append(mainRow, subEl);
          if (iconSlot) rowWrap.append(iconSlot, bodyCol);
          else rowWrap.append(bodyCol);
          td.append(rowWrap);
          td._refs = { iconSlot, nameSpan, critBadge, subEl };
        } else if (col.id === 'pid') {
          td.className = 'num-col mono service-pid instance-number';
        } else if (col.id === 'actions') {
          const group = document.createElement('div');
          group.className = 'table-actions-group';

          const btn = document.createElement('button');
          btn.type = 'button';
          btn.style.height = '26px';
          Portal.attachTooltip(btn, () => td._stopHint || '', {
            shouldShow: () => Boolean(td._stopHint),
            delayMs: 300,
            preferY: 'bottom'
          });
          btn.addEventListener('click', () => {
            const cur = td.closest('tr')?._item;
            if (!cur) return;
            if (cur.status === 'Running') {
              confirmGovAction(btn, `确定停止服务「${cur.displayName || cur.name}」？`, '确认停止', () => runServiceCmd(cur, 'service.stop', '停止'));
            } else {
              runServiceCmd(cur, 'service.start', '启动');
            }
          });

          const moreBtn = document.createElement('button');
          moreBtn.type = 'button';
          moreBtn.className = 'tool-btn action-more-btn btn-action-more';
          moreBtn.setAttribute('aria-label', '服务更多操作');
          moreBtn.title = '更多操作';
          moreBtn.textContent = '⋯';
          moreBtn.addEventListener('click', (e) => {
            e.stopPropagation();
            const cur = td.closest('tr')?._item;
            if (!cur) return;
            const running = cur.status === 'Running';
            const pending = cur.status === 'StartPending' || cur.status === 'StopPending'
              || cur.status === 'PausePending' || cur.status === 'ContinuePending'
              || serviceActionInFlight.has(cur.name);
            const cannotStop = running && (cur.canStop === false || Boolean(cur.isCritical));
            Portal.openMenu({
              anchorEl: moreBtn,
              triggerEl: moreBtn,
              toggle: true,
              preferY: 'bottom',
              preferX: 'right',
              offset: 6,
              items: [
                {
                  label: '重启服务',
                  disabled: pending || Boolean(cur.isCritical) || (running && cur.canStop === false),
                  onClick: () => confirmGovAction(moreBtn, `确定重启服务「${cur.displayName || cur.name}」？`, '确认重启', () => runServiceCmd(cur, 'service.restart', '重启'))
                },
                {
                  label: '复制服务名',
                  onClick: () => copyTextWithToast(cur.name, '已复制服务名')
                },
                {
                  label: '查看详情',
                  onClick: () => openServiceDetailsPopover(moreBtn, cur)
                },
                { separator: true },
                {
                  label: running ? '停止服务' : '启动服务',
                  disabled: pending || cannotStop,
                  onClick: () => {
                    if (running) confirmGovAction(moreBtn, `确定停止服务「${cur.displayName || cur.name}」？`, '确认停止', () => runServiceCmd(cur, 'service.stop', '停止'));
                    else runServiceCmd(cur, 'service.start', '启动');
                  }
                }
              ]
            });
          });

          group.append(btn, moreBtn);
          td.appendChild(group);
          td._refs = { btn, moreBtn };
        }
        return td;
      }, (colId, td, s, _idx, tr) => {
        tr.classList.add('startup-table-row');
        if (!tr.dataset.serviceName) tr.dataset.serviceName = s.name;
        tr.classList.toggle('handoff-highlight', state.serviceRecovery?.serviceName === s.name);
        switch (colId) {
          case 'name': {
            if (td._refs.iconSlot && Icons) {
              Icons.updateAppIconSlot(td._refs.iconSlot, {
                kind: 'service',
                riskLevel: s.isCritical ? 'L3' : 'L2',
                iconKey: s.iconKey || null
              });
            }
            const title = s.displayName ? `${s.displayName} (${s.name})` : (s.name || '');
            if (td._refs.nameSpan.textContent !== title) td._refs.nameSpan.textContent = title;
            td._refs.critBadge.hidden = !s.isCritical;
            const desc = s.description || s.serviceDll || s.imagePath || s.name || '';
            if (td._refs.subEl.textContent !== desc) td._refs.subEl.textContent = desc;
            break;
          }
          case 'startType': {
            const stKey = `${s.startType || ''}|${s.account || ''}`;
            if (td._cachedStart !== stKey) {
              td._cachedStart = stKey;
              td.innerHTML = `<div>${esc(s.startType || '—')}</div>${s.account ? `<div class="startup-subline mono">${esc(s.account)}</div>` : ''}`;
            }
            break;
          }
          case 'publisher':
            renderSigCellDom(td, s);
            break;
          case 'pid':
            updateServiceOwner(td, s);
            break;
          case 'status':
            if (td._cachedStatus !== s.status) {
              td._cachedStatus = s.status;
              const lbl = SERVICE_STATUS_LABELS[s.status] || s.status;
              const cls = s.status === 'Running' ? 'ok' : (s.status === 'Stopped' ? '' : 'info');
              td.innerHTML = `<span class="tag ${cls}">${esc(lbl)}</span>`;
            }
            break;
          case 'actions': {
            const btn = td._refs.btn;
            const running = s.status === 'Running';
            const inFlight = serviceActionInFlight.has(s.name);
            const isTransitional = s.status === 'StartPending' || s.status === 'StopPending'
              || s.status === 'PausePending' || s.status === 'ContinuePending';
            const cannotStop = running && (s.canStop === false || Boolean(s.isCritical));

            td._stopHint = s.isCritical ? '受系统核心锁保护，禁止停止'
              : (cannotStop ? '该系统服务声明不支持停止操作 (canStop=false)'
              : (isTransitional || inFlight ? '服务状态正在切换中，请稍候' : ''));

            btn.className = running ? 'tool-btn danger' : 'tool-btn';
            btn.disabled = inFlight || isTransitional || cannotStop;
            const nextTxt = inFlight ? '执行中'
              : (s.status === 'StopPending' ? '停止中'
              : (s.status === 'StartPending' ? '启动中'
              : (s.status === 'PausePending' || s.status === 'ContinuePending' ? '切换中'
              : (running ? '停止' : '启动'))));
            if (btn.textContent !== nextTxt) btn.textContent = nextTxt;
            break;
          }
        }
      }, {
        externalEmptyEl: document.getElementById('serviceEmptyState'),
        emptyMsgEl: document.getElementById('serviceEmptyMessage'),
        clearBtnEl: document.getElementById('btnClearServiceFilters'),
        restored: state.restoredFilters.service,
        emptyText: state.restoredFilters.service ? '当前显示的是上次保存的服务搜索条件，未匹配到服务' : '无匹配系统服务'
      });
  }

  function renderSpikesTable(spikes) {
    setText('spikeCountLabel', `${spikes.length} 条`);
    const ctrl = tables.spikes;
    const sorted = ctrl ? sortItems(spikes || [], ctrl.sortBy, ctrl.sortDesc, {
      time: s => s.timestampMs || 0,
      type: s => SPIKE_KIND_LABELS[s.kind] || s.kind,
      summary: s => s.summary,
      process: s => s.culpritName
    }) : (spikes || []);

    patchKeyedTableBody('spikeTableBody', ctrl, sorted,
      (s, i) => s.id || `${s.timestampMs}:${s.kind}:${i}`,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'time') {
          td.className = 'mono';
        } else if (col.id === 'summary') {
          const span = document.createElement('span');
          span.style.cssText = 'display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
          applyTruncatedTooltip(span);
          td.appendChild(span);
          td._refs = { span };
        } else if (col.id === 'process') {
          td.className = 'num-col mono';
          applyTruncatedTooltip(td);
        }
        return td;
      }, (colId, td, s) => {
        switch (colId) {
          case 'time':
            if (td.textContent !== s.timeLabel) td.textContent = s.timeLabel;
            break;
          case 'type': {
            const lbl = SPIKE_KIND_LABELS[s.kind] || s.kind;
            const cacheKey = `${s.kind || ''}|${lbl}`;
            if (td._cachedKind !== cacheKey) {
              td._cachedKind = cacheKey;
              const ico = Icons ? Icons.svgMarkup(Icons.spikeKindIcon(s.kind), { size: 12 }) : '';
              td.innerHTML = `<span class="tag danger inline-icon-badge">${ico}<span>${esc(lbl)}</span></span>`;
            }
            break;
          }
          case 'summary':
            if (td._refs.span.textContent !== (s.summary || '')) {
              td._refs.span.textContent = s.summary || '';
            }
            break;
          case 'process': {
            const txt = s.culpritPid > 0 ? `${s.culpritName} (${s.culpritPid})` : (s.culpritName || '系统聚合');
            if (td.textContent !== txt) td.textContent = txt;
            break;
          }
        }
      }, {
        onRowBind(tr, s) {
          tr._item = s;
          const tl = state.snapshot?.timeline || [];
          const inWindow = tl.length >= 2 && s.timestampMs > 0
            && s.timestampMs >= (tl[0]?.timestampMs || 0) - 1500
            && s.timestampMs <= (tl[tl.length - 1]?.timestampMs || 0) + 1500;
          const clickable = s.culpritPid > 0 || inWindow;
          tr.style.cursor = clickable ? 'var(--lx-cursor-pointer, pointer)' : '';
          tr.title = s.culpritPid > 0
            ? `点击回溯此刻波动并检查 ${s.culpritName} (PID ${s.culpritPid})`
            : (inWindow ? '点击回溯至 60 秒时间轴对应时刻' : '系统级记录（无对应单一用户进程）');
        },
        emptyText: '尚未记录尖峰。CPU ≥85%、提交 ≥85%（托盘 88%）、磁盘 ≥400 MiB/s 或网络骤增时记录。'
      });
  }

  // ---------- Governance: confirmed host state and draft-only editor controls ----------
  const govEl = id => document.getElementById(id);
  const GOV_TABS = ['overview', 'rules', 'automation', 'logs'];
  const GOV_GROUPS = { Rule: 'rules', Limiter: 'cpuLimiterRules', Watchdog: 'watchdogRules' };
  const GOV_NAMES = { Rule: '永久进程规则', Limiter: 'CPU 限流规则', Watchdog: 'Watchdog 规则' };
  const GOV_MATCH = { name: '进程名', wildcard: '通配符', path: '完整路径', dir: '目录', path_glob: '部分路径', regex: '路径正则' };
  const GOV_IO = ['极低', '低', '正常', '高'];
  const GOV_MEMORY = ['', '极低', '低', '中', '偏低', '正常'];
  const GOV_SETS = { none: '不指定', p_cores: '仅 P 核', e_cores: '仅 E 核', custom: '自定义' };
  const GOV_METRICS = { cpu_pct: 'CPU 占用 %', private_ws_mb: '私有工作集 MiB', commit_mb: '提交量 MiB', io_mb_sec: 'I/O MiB/s', instance_count: '实例数' };
  const GOV_ACTIONS = { log: '仅记录', trim_ws: '修剪工作集', lower_priority: '降低 CPU 优先级',
    lower_io: '降低 I/O 优先级', ecore_cpusets: '仅 E 核', suspend: '挂起', terminate: '结束', restart: '重启' };
  const GOV_LOG_CAT_LABELS = {
    Always: '永久规则', Rule: '永久规则', KeepRunning: '崩溃保活',
    ProBalance: '动态抑制', SmartTrim: '内存修剪', Watchdog: '看门狗',
    CpuLimiter: 'CPU 限流', Limiter: 'CPU 限流', PowerPlan: '性能模式',
    PerformanceMode: '性能模式', Manual: '手动操作', Conflict: '规则冲突', Config: '配置变更'
  };
  const GOV_LOG_ACTION_LABELS = {
    apply_rule: '应用规则', priority: '调整 CPU 优先级', io_priority: '调整 I/O 优先级',
    mem_priority: '调整内存优先级', memory_priority: '调整内存优先级', gpu_priority: '调整 GPU 优先级',
    affinity: '设置硬亲和', cpusets: '设置 CPU Sets', eco: '切换效率模式', eco_mode: '切换效率模式',
    restrain: '动态抑制', restore: '恢复状态', trim_ws: '修剪工作集', trim: '修剪工作集',
    io_low: '降低 I/O 优先级', lower_io: '降低 I/O 优先级', lower_priority: '降低 CPU 优先级',
    ecore_cpusets: '绑定能效核', set_plan: '切换电源方案', power_plan: '切换电源方案',
    suspend: '挂起进程', terminate: '结束进程', restart: '重启进程', disallow: '禁止运行',
    keep_running: '崩溃拉起', log: '记录告警', rollback: '回滚配置', reload: '重载配置',
    limit_cpu: '动态限核', recalibrate: '校准亲和性'
  };
  const GOV_LOG_OUTCOME_META = {
    APPLIED: ['已生效', 'ok'], OK: ['成功', 'ok'], SUCCESS: ['成功', 'ok'], RESTORED: ['已恢复', 'ok'],
    SKIPPED: ['已跳过', 'info'], COOLDOWN: ['冷却中', 'info'], NOOP: ['无变更', 'info'], IGNORED: ['已忽略', 'info'],
    PARTIAL: ['部分生效', 'warn'], DOWNGRADED: ['已降级', 'warn'],
    DENIED: ['已拒绝', 'danger'], FAILED: ['失败', 'danger'], ERROR: ['出错', 'danger'], BLOCKED: ['已拦截', 'warn']
  };
  const gov = {
    writing: false, revision: 0, master: null, recalibrate: null, engine: null, editor: null,
    logCategory: '', rulesIndex: [], matches: new WeakMap(), activeSummary: null, liveTargets: null,
    obsStore: window.CoreSpecGovObservation ? window.CoreSpecGovObservation.createStore() : null,
    expandedRuleIds: new Set(), showAllRuleIds: new Set(),
    closingInstCopies: new Map(), activeInstFolds: new Map(),
    ruleFilters: { hit: 'all', mode: '', state: '' },
    autoFilters: { query: '', state: 'all' },
    ruleFilterCtrls: {}, autoFilterCtrls: {},
    listContext: null, pendingHighlightRuleId: null, pendingHighlightKind: null,
    savedHiddenNotice: null,
    draftDialog: null, draftDialogCallback: null,
    backupsDialog: null, backupsLoading: false,
    logShowAll: false,
    lastLogSig: '',
    logCellSigs: new WeakMap(),
    presetsDialog: null,
    renameDialog: null
  };

  function govReplay() {
    return state.streamState === 'REPLAY' || Boolean(state.snapshot?.isReplay);
  }

  function governanceRules(kind) {
    return state.governance?.config?.[GOV_GROUPS[kind]] || [];
  }

  function describeAffinityMask(rawMask, group = 0) {
    const val = parseBigIntSafe(rawMask);
    if (val <= 0n) return '';
    const hex = '0x' + val.toString(16).toUpperCase();
    const g = group || 0;
    const gTag = g ? ` (G${g})` : '';
    const cores = getNormalizedTopology().filter(c => c.group === g && c.logicalProcessorIndex < 64);
    let bitCount = 0;
    for (let x = val; x > 0n; x >>= 1n) if (x & 1n) bitCount++;
    if (cores.length) {
      const maskOf = list => list.reduce((m, c) => m | (1n << BigInt(c.logicalProcessorIndex)), 0n);
      const pCores = cores.filter(c => c.cluster === 'P');
      const eCores = cores.filter(c => c.cluster === 'E');
      if (pCores.length && eCores.length) {
        if (val === maskOf(pCores)) return `硬亲和：仅 P 核 (${pCores.length} 核 · ${hex}${gTag})`;
        if (val === maskOf(eCores)) return `硬亲和：仅 E 核 (${eCores.length} 核 · ${hex}${gTag})`;
      }
      return `硬亲和：${bitCount} 核 (${hex}${gTag})`;
    }
    return `硬掩码 ${hex}${gTag}`;
  }

  function govRuleSummaryParts(kind, r) {
    if (kind === 'Limiter') return [
      `CPU ≥ ${r.cpuThresholdPct}% 持续 ${r.triggerSeconds}s → ${r.targetMode === 'ecore' ? '仅 E 核' : '减少 ' + r.reduceCoresBy + ' 核'}`,
      `限制 ${r.restrictSeconds}s`,
      `冷却 ${r.cooldownSeconds}s`
    ];
    if (kind === 'Watchdog') {
      const act = r.action === 'lower_io'
        ? `降低 I/O 优先级（${GOV_IO[r.targetIoPriority ?? 1] || '低'}，回落 5s 自动恢复）`
        : (GOV_ACTIONS[r.action] || r.action);
      const metricStr = r.metric === 'io_mb_sec'
        ? `I/O 速率 ≥ ${r.threshold} MiB/s`
        : `${GOV_METRICS[r.metric] || r.metric} ≥ ${r.threshold}`;
      return [
        `${metricStr} 持续 ${r.durationSeconds}s → ${act}`,
        `冷却 ${r.cooldownSeconds}s`,
        `上限 ${r.maxTriggersPerHour} 次/小时`
      ];
    }
    const parts = [
      r.cpuPriority && 'CPU ' + PRIORITY_LABELS[r.cpuPriority],
      r.ioPriority != null && 'I/O ' + GOV_IO[r.ioPriority],
      r.memoryPriority != null && '内存 ' + r.memoryPriority,
      r.gpuPriority != null && 'GPU ' + r.gpuPriority + ' ' + (GPU_PRIORITY_LABELS[r.gpuPriority] || ''),
      r.priorityBoostDisabled != null && (r.priorityBoostDisabled ? '禁止提升' : '动态提升'),
      r.ecoMode != null && (r.ecoMode ? '效率开启' : '效率关闭'),
      r.cpuSetMode === 'p_cores' ? 'CPU Sets 仅 P 核'
        : r.cpuSetMode === 'e_cores' ? 'CPU Sets 仅 E 核'
        : (r.cpuSetIds?.length ? ('CPU Sets (' + r.cpuSetIds.length + ' 线程)') : (r.cpuSetMode && r.cpuSetMode !== 'none' && 'CPU Sets ' + GOV_SETS[r.cpuSetMode])),
      r.affinityMask && describeAffinityMask(r.affinityMask, r.affinityGroup),
      r.recalibrateAffinity === true && '运行中校准：开',
      r.recalibrateAffinity === false && '运行中校准：关',
      r.excludeFromProBalance && 'ProBalance 豁免', r.performanceMode && '性能模式',
      r.disallowed && '禁止运行', r.keepRunning && '崩溃保活', r.maxInstances && '最多 ' + r.maxInstances + ' 个实例',
      r.instanceBalance && '多实例核均衡',
      r.forceScope && '强制启用'
    ].filter(Boolean);
    return parts.length ? parts : ['白名单（不调整）'];
  }

  function govRuleSummary(kind, r) {
    return govRuleSummaryParts(kind, r).join(' · ');
  }

  // Simple '*' / '?' matcher without user-controlled regular expressions.
  function govWildcard(pattern, value) {
    let i = 0, j = 0, star = -1, retry = 0;
    while (j < value.length) {
      if (pattern[i] === '*') { star = i++; retry = j; }
      else if (pattern[i] === '?' || pattern[i] === value[j]) { i++; j++; }
      else if (star >= 0) { i = star + 1; j = ++retry; }
      else return false;
    }
    while (pattern[i] === '*') i++;
    return i === pattern.length;
  }

  function govSingleConditionMatches(mode, pattern, keyLower, nameLower, exeLower, rawExePath = '') {
    if (mode === 'path') {
      const OBS = window.CoreSpecGovObservation;
      if (OBS) return Boolean(rawExePath || exeLower) && OBS.normalizePathForMatch(rawExePath || exeLower).toLowerCase() === OBS.normalizePathForMatch(pattern).toLowerCase();
      return Boolean(exeLower) && keyLower === exeLower;
    }
    if (mode === 'dir') return Boolean(exeLower) && window.CoreSpecRuleEditor.isPathUnderDir(rawExePath || exeLower, pattern);
    if (mode === 'path_glob') {
      const OBS = window.CoreSpecGovObservation;
      return Boolean(rawExePath || exeLower) && Boolean(OBS?.matchPathGlob(pattern, rawExePath || exeLower).matched);
    }
    if (mode === 'regex') return false;
    return mode === 'name' ? nameLower === keyLower : govWildcard(keyLower, nameLower);
  }

  function govRuleMatchesProc(r, nameLower, exeLower, rawExePath = '') {
    if (govSingleConditionMatches(r.mode, r.pattern, r.key, nameLower, exeLower, rawExePath)) return true;
    if (Array.isArray(r.extraMatches) && r.extraMatches.length) {
      for (const m of r.extraMatches) {
        if (!m?.pattern) continue;
        const pat = String(m.pattern).trim();
        if (pat && govSingleConditionMatches(m.matchMode || 'name', pat, pat.toLowerCase(), nameLower, exeLower, rawExePath)) return true;
      }
    }
    return false;
  }

  function fmtRuleTitle(ruleOrMeta, fallback = '') {
    const OBS = window.CoreSpecGovObservation;
    if (OBS?.formatRuleTitle) return OBS.formatRuleTitle(ruleOrMeta, fallback);
    if (ruleOrMeta && typeof ruleOrMeta === 'object') {
      const n = String(ruleOrMeta.note || ruleOrMeta.ruleNote || ruleOrMeta.winnerNote || '').trim();
      if (n) return n;
      const p = String(ruleOrMeta.pattern || fallback || '').trim();
      return p;
    }
    return String(ruleOrMeta || fallback || '').trim();
  }

  function lookupGovRuleById(ruleId, kindHint = null) {
    if (!ruleId) return null;
    const idLower = String(ruleId).toLowerCase();
    const kinds = kindHint ? [kindHint, ...['Rule', 'Limiter', 'Watchdog'].filter(k => k !== kindHint)] : ['Rule', 'Limiter', 'Watchdog'];
    for (const k of kinds) {
      const hit = governanceRules(k).find(r => String(r.id).toLowerCase() === idLower);
      if (hit) return { kind: k, rule: hit };
    }
    return null;
  }

  function indexGovernanceRules() {
    gov.matches = new WeakMap();
    gov.rulesIndex = Object.keys(GOV_GROUPS).flatMap(kind =>
      governanceRules(kind).map((r, rawIdx) => ({ r, rank: rawIdx + 1 }))
        .filter(({ r }) => r.enabled && !r.isQuarantined)
        .map(({ r, rank }) => ({
          kind, id: r.id, rank, mode: r.matchMode, key: r.pattern.toLowerCase(),
          extraMatches: Array.isArray(r.extraMatches) ? r.extraMatches : [],
          pattern: r.pattern,
          note: String(r.note || '').trim(),
          label: (kind === 'Rule' ? govRuleSummary(kind, r) : GOV_NAMES[kind]) + ' · ' + r.pattern
        })));
  }

  function matchingRuleEntries(p, path = p.exePath) {
    if (govReplay()) return [];
    const obs = gov.obsStore?.getSnapshot();
    if (obs && obs.live !== false && p?.pid != null && p?.createTime != null) {
      const pObs = gov.obsStore.getProcessObservation(p.pid, p.createTime);
      if (pObs && Array.isArray(pObs.entries)) {
        return pObs.entries.map(e => {
          const found = lookupGovRuleById(e.ruleId, e.kind || 'Rule');
          const note = String(e.note || found?.rule?.note || '').trim();
          return {
            kind: e.kind || 'Rule',
            id: e.ruleId,
            ruleId: e.ruleId,
            rank: e.rank,
            pattern: e.pattern,
            note,
            label: e.label || e.pattern,
            role: e.role,
            status: e.status,
            statusLabel: e.statusLabel,
            scopeCode: e.scopeCode || null,
            detail: e.detail,
            stateTag: e.role === 'shadowed' ? 'overridden'
              : e.role === 'overlay' ? 'overlay'
              : e.role === 'automation' ? 'automation'
              : 'active'
          };
        });
      }
      if (obs.byProcess && obs.byProcessComplete !== false) return [];
      // When byProcess was trimmed (e.g. governance tab), reverse-lookup obs.byRule instances first
      // so path/dir/path_glob/regex rules still resolve accurately even without p.exePath.
      if (obs.byRule && typeof obs.byRule === 'object') {
        const revHits = [];
        const targetPid = Number(p.pid);
        const targetCt = String(p.createTime);
        for (const rObs of Object.values(obs.byRule)) {
          if (!rObs || !Array.isArray(rObs.instances)) continue;
          const inst = rObs.instances.find(x => Number(x.pid) === targetPid && String(x.createTime) === targetCt);
          if (!inst) continue;
          const kind = rObs.kind || 'Rule';
          const list = governanceRules(kind);
          const ruleObj = list.find(x => String(x.id).toLowerCase() === String(rObs.ruleId).toLowerCase());
          const pat = ruleObj?.pattern || rObs.ruleId;
          const note = String(ruleObj?.note || '').trim();
          const lbl = ruleObj ? ((kind === 'Rule' ? govRuleSummary(kind, ruleObj) : GOV_NAMES[kind]) + ' · ' + pat) : pat;
          revHits.push({
            kind,
            id: rObs.ruleId,
            ruleId: rObs.ruleId,
            rank: Number(rObs.rank || 0),
            pattern: pat,
            note,
            label: lbl,
            role: inst.status === 'shadowed' ? 'shadowed' : (kind === 'Rule' ? 'primary' : 'automation'),
            status: inst.status,
            statusLabel: inst.statusLabel,
            scopeCode: inst.scopeCode || null,
            detail: inst.detail,
            stateTag: inst.status === 'shadowed' ? 'overridden' : (kind === 'Rule' ? 'active' : 'automation')
          });
        }
        if (revHits.length > 0) {
          revHits.sort((a, b) => a.rank - b.rank);
          return revHits;
        }
        const anyTruncated = Object.values(obs.byRule).some(r => r && Number(r.truncatedCount || 0) > 0);
        if (!anyTruncated && obs.byProcessComplete !== false) return [];
      }
    }
    if (!gov.rulesIndex.length) return [];
    const cached = gov.matches.get(p);
    if (cached && cached.path === path && cached.name === p.name) return cached.entries;
    const name = p.name.toLowerCase(), exe = (path || '').toLowerCase();
    const entries = [];
    let primaryRuleFound = false;
    let stoppedPermanent = false;
    for (const r of gov.rulesIndex) {
      if (r.kind === 'Rule' && stoppedPermanent) continue;
      if (!govRuleMatchesProc(r, name, exe, path || '')) continue;
      if (r.kind === 'Rule') {
        const stateTag = !primaryRuleFound ? 'active' : 'overridden';
        if (!primaryRuleFound) {
          primaryRuleFound = true;
          stoppedPermanent = true;
        }
        entries.push({ ...r, ruleId: r.id, stateTag });
      } else {
        entries.push({ ...r, ruleId: r.id, stateTag: 'automation' });
      }
    }
    gov.matches.set(p, { name: p.name, path, entries, labels: entries.filter(e => e.stateTag !== 'overridden').map(e => e.label) });
    return entries;
  }

  function matchingRules(p, path = p.exePath) {
    const entries = matchingRuleEntries(p, path);
    if (!entries.length) return [];
    return entries.filter(e => e.stateTag !== 'overridden').map(e => e.label);
  }

  function govLoadIssueMap() {
    const map = new Map();
    for (const issue of (state.governance?.loadIssues || [])) {
      if (issue?.ruleId) map.set(String(issue.ruleId).toLowerCase(), issue);
    }
    return map;
  }

  function govReadOnlyReason() {
    return state.governance?.readOnlyReason || null;
  }

  function renderGovLoadAndDraftAlerts() {
    const alertEl = govEl('govLoadAlert');
    const ro = govReadOnlyReason();
    const issues = state.governance?.loadIssues || [];
    if (alertEl) {
      if (ro) {
        alertEl.dataset.tone = 'danger';
        alertEl.replaceChildren();
        const span = document.createElement('span');
        span.textContent = `只读保护已启用（原配置文件已保留，禁止覆写）：${ro}`;
        const bkBtn = document.createElement('button');
        bkBtn.type = 'button';
        bkBtn.className = 'tool-btn';
        bkBtn.textContent = '历史快照';
        bkBtn.onclick = () => openGovBackupsDialog(bkBtn);
        alertEl.append(span, bkBtn);
        setBannerHiddenAnimated(alertEl, false);
      } else if (issues.length > 0) {
        alertEl.dataset.tone = 'warning';
        alertEl.replaceChildren();
        const ruleIssues = issues.filter(i => ['Rule', 'Limiter', 'Watchdog'].includes(i?.kind));
        const configIssues = issues.filter(i => !['Rule', 'Limiter', 'Watchdog'].includes(i?.kind));
        const span = document.createElement('span');
        if (ruleIssues.length && configIssues.length) {
          span.textContent = `检测到 ${ruleIssues.length} 条规则与 ${configIssues.length} 项配置存在异常，损坏规则已隔离停用、异常配置已安全回退默认。`;
        } else if (ruleIssues.length) {
          span.textContent = `检测到 ${ruleIssues.length} 条规则配置无效，已自动隔离停用（其余有效规则照常运行；修改并保存损坏规则可解除隔离）。`;
        } else {
          const detail = configIssues.map(i => i.reason || i.pattern || i.ruleId).filter(Boolean).slice(0, 2).join('；');
          span.textContent = `检测到 ${configIssues.length} 项引擎配置异常并已安全回退${detail ? '：' + detail : ''}。`;
        }
        const actions = document.createElement('div');
        actions.className = 'gov-buttons';
        if (ruleIssues.length) {
          const jumpBtn = document.createElement('button');
          jumpBtn.type = 'button';
          jumpBtn.className = 'tool-btn';
          jumpBtn.textContent = '查看隔离规则';
          jumpBtn.onclick = () => {
            const first = ruleIssues[0];
            if (first.kind === 'Rule') {
              setGovSubTab('rules');
              // R12-A: Reset conflicting search/hit/mode filters before filtering to quarantined rules
              resetGovRuleFilters({ keepSort: true });
              gov.ruleFilters.state = 'quarantined';
              gov.ruleFilterCtrls.state?.update?.(gov.ruleFilterCtrls.state.options, 'quarantined');
              renderGovRules();
            } else {
              jumpToGovRule(first.ruleId, first.kind);
            }
          };
          actions.append(jumpBtn);
        }
        if (configIssues.length) {
          const cfgBtn = document.createElement('button');
          cfgBtn.type = 'button';
          cfgBtn.className = 'tool-btn';
          cfgBtn.textContent = '前往引擎总控';
          cfgBtn.onclick = () => setGovSubTab('overview');
          actions.append(cfgBtn);
        }
        alertEl.append(span, actions);
        setBannerHiddenAnimated(alertEl, false);
      } else {
        setBannerHiddenAnimated(alertEl, true);
        alertEl.replaceChildren();
      }
    }

    const bannerEl = govEl('govDraftBanner');
    if (bannerEl) {
      const showDraft = Boolean(gov.editor && state.govSubTab !== gov.editor.tab && gov.editor.hasEdits?.());
      if (showDraft) {
        bannerEl.replaceChildren();
        const txt = document.createElement('span');
        txt.textContent = `有未保存的${gov.editor.label}草稿`;
        const backBtn = document.createElement('button');
        backBtn.type = 'button';
        backBtn.className = 'tool-btn primary';
        backBtn.textContent = '返回继续编辑';
        backBtn.onclick = () => setGovSubTab(gov.editor.tab);
        bannerEl.append(txt, backBtn);
        setBannerHiddenAnimated(bannerEl, false);
      } else {
        setBannerHiddenAnimated(bannerEl, true);
        bannerEl.replaceChildren();
      }
    }
  }

  function govSummary(summary = gov.activeSummary) {
    const g = state.governance, snap = state.snapshot;
    const live = !govReplay();
    const ro = Boolean(govReadOnlyReason());
    const pct = live ? snap?.responsivenessPct : null;
    const latency = live ? snap?.responsivenessP95Ms : null;
    const response = Number.isFinite(pct) ? Math.round(clamp(pct, 0, 100)) + '%' : live ? '预热中' : '回放';
    setText('railResponse', response);
    setText('govResponse', response);
    setText('govLatency', Number.isFinite(latency) ? 'P95 ' + latency.toFixed(1) + ' ms' : 'P95 —');
    const count = summary?.activeRestrainedCount ?? 0;
    const enabled = Boolean(summary?.masterEnabled ?? g?.config.masterEnabled);
    const proBalanceOn = Boolean(summary?.proBalanceEnabled ?? g?.config?.proBalance?.enabled);
    const active = enabled || count > 0;
    const balanceHealthyActive = enabled && (count > 0 || proBalanceOn);
    const status = count ? '抑制 ' + count : proBalanceOn ? '守护中' : '未启用';
    const compactStatus = count ? '抑制\n' + count : proBalanceOn ? '守护\n开启' : '抑制\n未开';
    const compact = isRailCollapsed();
    setText('railBalance', active ? (compact ? compactStatus : 'ProBalance · ' + status) : compact ? '治理\n待机' : '治理待机');
    govEl('railBalance').classList.toggle('is-active', balanceHealthyActive);
    setText('govActive', summary ? String(count) : '—');
    const obsSnap = gov.obsStore?.getSnapshot();
    const matchedCounts = obsSnap?.live ? obsSnap.summaryCounts : null;
    if (matchedCounts) {
      setText('govMatchedSummary', `已生效 ${matchedCounts.appliedInstances} · 跳过 ${matchedCounts.skippedInstances}`);
    } else if (summary && (summary.appliedInstanceCount != null || summary.skippedInstanceCount != null)) {
      setText('govMatchedSummary', `已生效 ${summary.appliedInstanceCount ?? 0} · 跳过 ${summary.skippedInstanceCount ?? 0}`);
    } else if (!live) {
      setText('govMatchedSummary', '回放只读');
    } else {
      setText('govMatchedSummary', g ? '—' : '—');
    }
    const plan = g?.powerPlans?.find(x => x.isActive)?.name || summary?.activePowerPlanName || '未获取';
    setText('govPlan', plan);
    setText('govPlanName', '当前方案：' + plan);
    setText('govPerformance', summary?.performanceModeActive ? '性能模式生效中' : '由标记为“性能模式”的进程触发，退出后按条件恢复。');
    const n = gov.rulesIndex.length;
    setText('badgeGovActive', g ? n + '/' + count : '—');
    govEl('badgeGovActive').title = g ? '启用规则 ' + n + ' · 活跃抑制 ' + count : '';
    setText('govEnabled', g ? String(n) : '—');
    gov.master?.setChecked(Boolean(g?.config.masterEnabled));
    govEl('govMaster').disabled = !g || gov.writing || !live || ro;
    gov.recalibrate?.setChecked(Boolean(g?.config.recalibrateAffinity));
    govEl('govRecalibrate').disabled = !g || gov.writing || !live || ro;
    const backupsBtn = govEl('govBackupsBtn');
    if (backupsBtn) {
      const bCount = g?.backupCount;
      backupsBtn.textContent = Number.isInteger(bCount) && bCount > 0 ? `历史快照 (${bCount})` : '历史快照';
      backupsBtn.disabled = !g;
    }
    document.querySelectorAll('[data-new-rule]').forEach(btn => {
      btn.disabled = !g || !live || ro;
    });
    govEl('govAdminSkip').hidden = Boolean(state.isElevated);
    setText('govMasterStateBadge', !g ? '未连接' : (ro ? '只读保护' : (g.config.masterEnabled ? '运行中' : '待机')));
    const notice = !g ? '治理引擎尚未连接。' : !live ? '回放期间仅可查看当前配置，不能操作实时进程。' :
      !g.config.masterEnabled ? '治理待机 · 配置可保存，开启总开关后才会自动执行。' : '';
    setText('govNotice', notice);
    govEl('govNotice').hidden = !notice;
    gov.engine?.syncDirtyBar?.();
    renderGovLoadAndDraftAlerts();
  }

  function requestGovObservation() {
    if (!state.governance) return;
    Bridge.invoke('governance.getObservation').then(res => {
      if (res?.ok && res.data) acceptGovObservation(res.data);
    }).catch(() => {});
  }

  function withPreservedGovFocusAndScroll(containerEl, fn) {
    if (!containerEl) { fn(); return; }
    window.LixingComponents?.NestedScroll?.flushFor(containerEl);
    const activeEl = document.activeElement;
    const focusKey = activeEl && containerEl.contains(activeEl) ? activeEl.getAttribute('data-gov-focus-key') : null;
    const panelScrolls = new Map();
    containerEl.querySelectorAll('.gov-inst-panel[data-gov-panel-key]').forEach(p => {
      if (p.scrollTop > 0) panelScrolls.set(p.dataset.govPanelKey, p.scrollTop);
    });
    const mainArea = govEl('mainArea');
    const preserveMain = Boolean(mainArea && mainArea !== containerEl && mainArea.contains(containerEl));
    const mainScrollTop = preserveMain ? mainArea.scrollTop : 0;
    const containerScrollTop = containerEl.scrollTop;
    const ownsPanelKey = pk => containerEl.id === 'govRulesScroll'
      ? pk.startsWith('Rule:')
      : containerEl.id === 'gov-automation'
        ? (pk.startsWith('Limiter:') || pk.startsWith('Watchdog:'))
        : true;
    const savedActiveOpens = [];
    if (gov.activeInstFolds.size > 0 && window.LixingComponents?.Disclosure) {
      for (const [pk, fold] of [...gov.activeInstFolds]) {
        if (!ownsPanelKey(pk)) continue;
        const panel = containerEl.querySelector(`.gov-inst-panel[data-gov-panel-key="${CSS.escape(pk)}"]`);
        const val = fold.fold?.value;
        if (panel && Number.isFinite(val) && val > 0 && val < 1) {
          savedActiveOpens.push({ pk, val, prevExtent: fold.fold.extent || 0 });
        }
        fold.destroy();
        gov.activeInstFolds.delete(pk);
      }
    }
    fn();
    if (preserveMain) mainArea.scrollTop = mainScrollTop;
    containerEl.scrollTop = containerScrollTop;
    for (const [k, top] of panelScrolls) {
      const p = containerEl.querySelector(`.gov-inst-panel[data-gov-panel-key="${CSS.escape(k)}"]`);
      if (p) p.scrollTop = top;
    }
    if (gov.closingInstCopies.size > 0) {
      for (const pk of [...gov.closingInstCopies.keys()]) {
        if (!ownsPanelKey(pk)) continue;
        const slot = containerEl.querySelector(`[data-gov-inst-slot="${CSS.escape(pk)}"]`);
        if (slot) reattachGovClosingCopy(pk, slot);
        else cleanupSettledGovInstCopy(pk);
      }
    }
    for (const { pk, val, prevExtent } of savedActiveOpens) {
      const newPanel = containerEl.querySelector(`.gov-inst-panel[data-gov-panel-key="${CSS.escape(pk)}"]`);
      if (!newPanel || newPanel.hidden) continue;
      const dummy = document.createElement('button');
      const fold = new window.LixingComponents.Disclosure(dummy, newPanel, { scroll: false });
      const fm = fold.fold;
      if (fm?.measure && fm.start) {
        fm.measure();
        const nextDenom = (fm.extent || 0) + (fm.gap || 0);
        const startP = nextDenom > 0 && prevExtent > 0
          ? Math.min(1, Math.max(0, ((prevExtent + (fm.gap || 0)) * val) / nextDenom))
          : val;
        if (startP < 0.999) {
          gov.activeInstFolds.set(pk, fold);
          fm.owner.stop(fm.animation);
          fm.value = startP;
          fm.target = 1;
          fm.animation = fm.start(startP);
          fm.paint(newPanel, startP, false);
          fm.animation.to(1);
          const watchOpen = () => {
            if (gov.activeInstFolds.get(pk) !== fold) return;
            if (!newPanel.isConnected || fm.value === 1) {
              fold.destroy();
              gov.activeInstFolds.delete(pk);
              return;
            }
            requestAnimationFrame(watchOpen);
          };
          requestAnimationFrame(watchOpen);
          continue;
        }
      }
      fold.destroy();
    }
    if (focusKey) {
      let target = containerEl.querySelector(`[data-gov-focus-key="${CSS.escape(focusKey)}"]`);
      if (!target) {
        // Fallback to the parent rule's expand capsule if the specific process exited
        const parts = focusKey.split(':');
        if (parts.length >= 3) {
          target = containerEl.querySelector(`[data-gov-focus-key="${CSS.escape(`hit-toggle:${parts[1]}:${parts[2]}`)}"]`);
        }
      }
      if (target && !target.disabled) target.focus({ preventScroll: true });
    }
  }

  function acceptGovObservation(snap) {
    if (!gov.obsStore || !snap) return;
    if (!gov.obsStore.accept(snap)) return;
    gov.matches = new WeakMap();
    govSummary();
    if (state.activeView === 'governance') {
      const tab = state.govSubTab;
      if (gov.editor && gov.editor.tab === tab) {
        gov.editor.onObservation?.(snap);
      } else if (tab === 'overview') {
        renderPerfModeTriggers();
      } else if (tab === 'rules' || tab === 'automation') {
        // R08-A: Do not tear down expanded-panel triggers while a governance popup menu is open.
        if (document.querySelector('.portal-menu.gov-menu')) {
          gov.deferredObsTab = tab;
        } else {
          gov.deferredObsTab = null;
          if (tab === 'rules') withPreservedGovFocusAndScroll(govEl('govRulesScroll'), renderGovRules);
          else withPreservedGovFocusAndScroll(govEl('gov-automation'), renderAutomation);
        }
      }
    }
    if (state.selectedKey) renderRuleBadges();
    if (tables.process?.isColumnVisible('ruleBadge')) {
      if (state.activeView === 'overview' && state.snapshot) patchProcessTable(state.snapshot);
      else markOffscreenProcRowsDirtyAndFlushVisible();
    }
  }

  function govLogFingerprint(g) {
    const logs = g?.actionLog || [];
    const rulesSig = ['Rule', 'Limiter', 'Watchdog']
      .map(k => (g?.config?.[GOV_GROUPS[k]] || []).map(r => `${r.id}:${r.pattern}`).join(','))
      .join('|');
    const head = logs[0]?.id || '';
    const tail = logs.length ? logs[logs.length - 1]?.id || '' : '';
    return `${logs.length}|${head}|${tail}|${rulesSig}`;
  }

  function acceptGovernance(g) {
    if (!g?.config) return;
    const old = state.governance;
    const changed = JSON.stringify(old?.config) !== JSON.stringify(g.config)
      || JSON.stringify(old?.loadIssues) !== JSON.stringify(g.loadIssues)
      || old?.readOnlyReason !== g.readOnlyReason
      || old?.backupCount !== g.backupCount;
    const nextLogSig = govLogFingerprint(g);
    const logsChanged = nextLogSig !== gov.lastLogSig;
    gov.lastLogSig = nextLogSig;
    state.governance = g;
    if (old?.config.masterEnabled !== g.config.masterEnabled)
      commandPanel?.refreshCommand(masterCommand());
    gov.revision++;
    gov.activeSummary = g.summary;
    if (changed) {
      indexGovernanceRules();
      if (tables.process?.isColumnVisible('ruleBadge')) {
        // Hidden views may receive a projection with no process list. Invalidate
        // the retained rows; never replace them with that partial projection.
        if (state.activeView === 'overview' && state.snapshot) patchProcessTable(state.snapshot);
        else markOffscreenProcRowsDirtyAndFlushVisible();
      }
      renderRuleBadges();
    }
    govSummary();
    if (state.activeView === 'governance') {
      if (state.govSubTab === 'logs') {
        if (logsChanged || changed) renderGovLogs();
      } else if (changed || !['rules', 'automation'].includes(state.govSubTab)) {
        renderGovernance();
      }
    }
  }

  async function govRead(cmd, payload = {}) {
    const rev = gov.revision;
    const res = await Bridge.invoke(cmd, payload);
    if (rev !== gov.revision) return;
    if (!res.ok) { showToast(res.message || res.errorCode, 'err'); return; }
    if (cmd === 'governance.getState') acceptGovernance(res.data);
    else if (state.governance && Array.isArray(res.data)) {
      if (cmd === 'governance.listPowerPlans') {
        state.governance.powerPlans = res.data;
        govSummary();
        updatePlanChoices();
      } else {
        state.governance.actionLog = res.data;
        renderGovLogs();
      }
    }
  }

  async function govWrite(cmd, payload, message) {
    if (govReadOnlyReason() && cmd !== 'governance.rollbackBackup') {
      showToast('当前配置处于只读保护状态，无法写入。请先修复文件或通过历史快照回滚。', 'err');
      govSummary();
      return false;
    }
    if (gov.writing || govReplay() || !state.governance) {
      showToast(gov.writing ? '正在提交上一项操作' : '请连接实时治理引擎后再操作', 'warn');
      govSummary();
      return false;
    }
    gov.writing = true;
    gov.engine?.syncDirtyBar();
    govSummary();
    try {
      const res = await Bridge.invoke(cmd, payload);
      if (res.data?.config) acceptGovernance(res.data);
      if (!res.ok) {
        showToast(res.message || res.errorCode, 'err');
        if (res.errorCode === 'TIMEOUT') govRead('governance.getState');
        return false;
      }
      if (cmd === 'governance.triggerSmartTrimNow') message = '本次已修剪 ' + res.data.count + ' 个进程';
      showToast(message || res.message, 'ok');
      return true;
    } finally {
      gov.writing = false;
      gov.engine?.syncDirtyBar();
      govSummary();
    }
  }

  function setGovMaster(checked) {
    if (!state.governance?.config) return showToast('治理引擎尚未连接', 'warn');
    return govWrite('governance.saveConfig', { masterEnabled: Boolean(checked) },
      checked ? '治理引擎已开启' : '治理引擎已关闭');
  }

  // Immediate like the master switch: a partial payload, host merges it
  // under its write lock; failure falls back to the confirmed config.
  function setGovRecalibrate(checked) {
    if (!state.governance?.config) {
      govSummary();
      return showToast('治理引擎尚未连接', 'warn');
    }
    return govWrite('governance.saveConfig', { recalibrateAffinity: Boolean(checked) },
      checked ? '已开启运行中校准亲和性' : '已关闭运行中校准，只在进程启动时设置');
  }

  function setGovSubTab(tab, opts = {}) {
    window.LixingComponents?.closePopups?.(document);
    state.govSubTab = GOV_TABS.includes(tab) ? tab : 'overview';
    if (!opts.skipSave) saveWorkspacePatch({ governanceSubTab: state.govSubTab });
    if (state.activeView === 'governance') {
      renderGovernance();
      if (!opts.skipSave) refreshGovTab();
    }
  }

  function refreshGovTab() {
    if (!state.governance || state.govSubTab === 'overview') govRead('governance.getState');
    else if (state.govSubTab === 'rules' || state.govSubTab === 'automation') {
      if (!govReplay() && gov.editor?.tab !== state.govSubTab) {
        Bridge.invoke('process.ruleTargets').then(reply => {
          gov.liveTargets = reply?.ok && Array.isArray(reply.data) ? reply.data : null;
          if (state.activeView === 'governance' && gov.editor?.tab !== state.govSubTab) {
            if (state.govSubTab === 'rules') renderGovRules();
            else if (state.govSubTab === 'automation') renderAutomation();
          }
        }).catch(() => {});
      }
    }
    else if (state.govSubTab === 'logs') govRead('governance.getActionLog', { limit: 500 });
    if (state.governance) requestGovObservation();
  }

  function renderGovernance() {
    const tab = state.govSubTab;
    const editing = gov.editor?.tab === tab;
    syncTab(tabCtrls.gov, 'gov-tab-' + tab);
    const draftActions = govEl('govDraftActions');
    if (draftActions) draftActions.hidden = tab !== 'overview' || editing;
    for (const btn of document.querySelectorAll('[data-gov-tab]')) {
      const selected = btn.dataset.govTab === tab;
      btn.setAttribute('aria-selected', String(selected));
      btn.setAttribute('aria-pressed', String(selected));
      govEl('gov-' + btn.dataset.govTab).hidden = !selected || editing;
    }
    const editorEl = govEl('govEditor');
    const wasEditorHidden = editorEl.hidden;
    editorEl.hidden = !editing;
    if (wasEditorHidden && editing) triggerOneShotClass(editorEl, 'gov-editor-arrive', 220);
    renderGovLoadAndDraftAlerts();
    if (!state.governance || editing) return;
    if (tab === 'overview') renderEngine();
    if (tab === 'rules') renderGovRules();
    if (tab === 'automation') renderAutomation();
    if (tab === 'logs') renderGovLogs();
  }

  // Use C12 / C19 controls, keeping uncommitted values separate from host pushes.
  // infoPrefix: CoreSpecInfoTips key group ('pb', 'rule', ...); fields with a
  // matching entry get a feature info badge beside their single-word name.
  function govFields(root, initial, change = () => {}, infoPrefix = '') {
    const controls = new Map();
    const values = { ...initial };
    const box = document.createElement('div');
    box.className = 'gov-fields';
    root.append(box);
    const infoTip = key => infoPrefix ? window.CoreSpecInfoTips?.create(infoPrefix + '.' + key) || null : null;
    function field(key, title, wide, target = box) {
      const row = document.createElement('div');
      row.className = 'gov-field' + (wide ? ' gov-wide' : '');
      row.innerHTML = '<span class="gov-field-label">' + esc(title) + '</span>';
      const tip = infoTip(key);
      if (tip) row.firstElementChild.append(tip);
      target.append(row);
      return row;
    }
    function update(key, value) { values[key] = value; change(key); }
    function input(key, title, min, max = 86400, step = 1, wide = false, target = box) {
      const row = field(key, title, wide, target);
      const el = document.createElement('input');
      el.className = 'lx-input';
      el.setAttribute('aria-label', title);
      el.name = key;
      if (min != null) Object.assign(el, { type: 'number', min, max, step, required: true });
      el.value = values[key] ?? '';
      el.oninput = () => update(key, min == null ? el.value.trim() : el.valueAsNumber);
      row.append(el);
      controls.set(key, { row, el });
      return el;
    }
    function select(key, title, options, wide = false, target = box) {
      const row = field(key, title, wide, target);
      const host = document.createElement('div');
      host.className = 'lx-select-host';
      row.append(host);
      const control = new window.LixingComponents.Select(host, {
        label: title, value: values[key] ?? null, options,
        onChange: value => update(key, value)
      });
      controls.set(key, { row, control });
      return control;
    }
    function toggle(key, title, pinned = false, target = box) {
      const btn = document.createElement('button');
      btn.textContent = title;
      // The badge sits beside the switch, never inside its hit area.
      const tip = infoTip(key);
      let row = btn;
      if (tip) {
        row = document.createElement('div');
        row.className = 'gov-toggle';
        row.append(btn, tip);
      }
      target.append(row);
      const control = new window.LixingComponents.Switch(btn, {
        checked: pinned || Boolean(values[key]), onChange: value => update(key, value)
      });
      btn.disabled = pinned;
      controls.set(key, { row, control });
      return btn;
    }
    return {
      box, values, input, select, toggle, controls,
      show(key, yes) {
        const { row, el } = controls.get(key);
        row.hidden = !yes;
        if (el) el.disabled = !yes;
      },
      valid: () => Array.from(root.querySelectorAll('input')).every(el => el.reportValidity()),
      destroy: () => controls.forEach(x => x.control?.destroy())
    };
  }

  function govOptions(map, nullable = false, numeric = false) {
    const rows = Object.entries(map).filter(([, label]) => label).map(([value, label]) =>
      ({ value: numeric ? Number(value) : value, label }));
    if (nullable) rows.unshift({ value: null, label: '不指定' });
    return rows;
  }

  const engineGroups = { proBalance:'pb', smartTrim:'trim', performanceMode:'power' };

  function savedEngineField(section, field) {
    // Earlier snapshots can omit the foreground exemption. Match the switch
    // and the native default instead of inventing two uncommitted changes.
    return section?.[field] ?? (field === 'excludeForeground' ? true : null);
  }

  // Diff only real controls. A tray toggle can arrive while the editor is
  // suspended, or while another setting on the very same card is being edited.
  function engineEdits(engine) {
    const patch = {};
    let count = 0;
    for (const [section, key] of Object.entries(engineGroups)) {
      const panel = engine[key];
      const pending = engine.saving?.[section];
      for (const field of panel.controls.keys()) {
        const value = panel.values[field] ?? null;
        // A → B → submit → A is a new edit until B succeeds or fails. Use
        // the same predicate for merging, closing, and the pending counter.
        const newer = pending && field in pending && !Object.is(pending[field], value);
        if (!newer && Object.is(savedEngineField(engine.base[section], field), value)) continue;
        (patch[section] ??= {})[field] = value;
        count++;
      }
    }
    return { patch, count };
  }

  function mergeEngineUpdate(engine, config) {
    const { patch } = engineEdits(engine);
    for (const [section, key] of Object.entries(engineGroups)) {
      const panel = engine[key];
      for (const [field, { el, control }] of panel.controls) {
        const value = savedEngineField(config[section], field);
        if ((patch[section] && field in patch[section]) || Object.is(panel.values[field] ?? null, value)) continue;
        panel.values[field] = value;
        if (el) el.value = value ?? '';
        else if (control.setChecked) control.setChecked(Boolean(value));
        else control.update(control.options, value);
        if (field === 'excludeForeground' && panel._fgWarn) panel._fgWarn.hidden = value !== false;
      }
    }
    engine.base = config;
  }

  function planChoices() {
    const choices = [{ value: null, label: '自动选择高性能方案' }];
    for (const plan of state.governance.powerPlans || []) {
      choices.push({ value: plan.guid, label: plan.name + (plan.isActive ? ' · 当前' : '') });
    }
    return choices;
  }

  function updatePlanChoices() {
    const engine = gov.engine;
    if (!engine || !state.governance) return;
    const choices = planChoices();
    const guid = engine.power.values.targetPlanGuid;
    const found = choices.find(x => x.value === guid);
    if (!found && guid) choices.push({ value: guid, label: '原方案不可用' });
    const signature = JSON.stringify(choices);
    if (signature !== engine.plans) {
      engine.selector.update(choices, guid);
      engine.plans = signature;
    }
    govEl('govApplyPlan').disabled = Boolean(govReadOnlyReason()) || !guid || !found || state.governance.powerPlans.some(x => x.guid === guid && x.isActive);
  }

  function renderEngine() {
    const { config, activeRestraints = [] } = state.governance;
    const syncDirtyBar = () => {
      const e = gov.engine;
      const diff = e ? engineEdits(e).count : 0;
      const st = govEl('govDirtyStatus');
      if (st) { st.dataset.dirty = String(diff > 0); st.textContent = diff > 0 ? `已修改 ${diff} 项` : '已保存'; }
      if (govEl('govSave')) govEl('govSave').disabled = diff === 0 || gov.writing || govReplay() || Boolean(govReadOnlyReason());
      if (govEl('govReset')) govEl('govReset').disabled = diff === 0 || gov.writing;
    };
    if (!gov.engine?.base) {
      gov.engine?.fields.forEach(x => x.destroy());
      const engine = gov.engine = { base: config, editRevision: 0, fields: [], syncDirtyBar };
      function panel(id, title, section, infoPrefix, gridClass = 'gov-fields--3col', iconName = '') {
        const root = govEl(id);
        root.classList.add('gov-engine-card');
        const ico = iconName && Icons ? Icons.svgMarkup(iconName, { size: 15, cls: 'cs-icon-muted' }) : '';
        root.innerHTML = '<div class="gov-card-head"><h3 class="card-title">' + ico + title + '</h3></div>';
        const head = root.firstElementChild;
        const fields = govFields(root, { excludeForeground: true, ...section }, key => {
          engine.editRevision++;
          if (key === 'targetPlanGuid') updatePlanChoices();
          if (key === 'excludeForeground' && fields._fgWarn) fields._fgWarn.hidden = fields.values.excludeForeground !== false;
          syncDirtyBar();
        }, infoPrefix);
        if (gridClass) fields.box.classList.add(gridClass);
        engine.fields.push(fields);
        fields.toggle('enabled', '启用', false, head);
        return fields;
      }
      function mountSwitchBar(rootId) {
        const bar = document.createElement('div');
        bar.className = 'gov-switch-bar';
        govEl(rootId).append(bar);
        return bar;
      }
      function mountExcludeFg(fields, rootId, bar) {
        if (typeof fields.values.excludeForeground !== 'boolean') fields.values.excludeForeground = true;
        fields.toggle('excludeForeground', '排除前台进程', false, bar);
        const warn = document.createElement('div');
        warn.className = 'gov-inline-warn';
        warn.textContent = '关闭前台排除可能影响正在交互的窗口或游戏帧率（系统核心保护不变）。';
        warn.hidden = fields.values.excludeForeground !== false;
        govEl(rootId).append(warn);
        fields._fgWarn = warn;
      }
      const pb = engine.pb = panel('govBalance', 'ProBalance · 动态响应保护', config.proBalance, 'pb', 'gov-fields--3col', 'shieldPulse');
      pb.input('cpuTotalThresholdPct', '整机 CPU 触发 %', 1, 100, 'any');
      pb.input('processCpuThresholdPct', '单进程 CPU %', 0.01, 100, 'any');
      pb.input('triggerHoldSec', '持续秒数', 1);
      pb.input('restoreTotalThresholdPct', '恢复阈值 %', 0, 100, 'any');
      pb.input('restoreHoldSec', '恢复持续秒数', 1);
      pb.input('cooldownSec', '冷却秒数', 0);
      pb.select('action', '抑制策略', govOptions({ below_normal: '低于标准优先级', idle: '空闲优先级',
        ecore: '仅 E-Core CPU Sets', both: '联合抑制' }), true);
      const pbBar = mountSwitchBar('govBalance');
      mountExcludeFg(pb, 'govBalance', pbBar);
      pb.toggle('excludeServices', '排除服务', false, pbBar);
      govEl('govBalance').insertAdjacentHTML('beforeend', `
        <div class="gov-card-foot">
          <div class="gov-foot-info"><b>正在抑制</b><div id="govRestraints" class="gov-note"></div></div>
          <button type="button" class="tool-btn" id="govRestore">立即恢复全部</button>
        </div>`);
      govEl('govRestore').onclick = event => confirmGovAction(event.currentTarget,
        '确定立即条件恢复所有 ProBalance / 临时抑制的进程状态？', '确认恢复全部',
        () => govWrite('governance.restoreProBalanceNow', {}, '已请求条件恢复，请核对剩余抑制及日志'));

      const trim = engine.trim = panel('govTrim', 'SmartTrim · 智能内存修剪', config.smartTrim, 'trim', 'gov-fields--3col', 'trim');
      trim.input('ramThresholdPct', '物理内存压力 %', 1, 100, 'any');
      trim.input('minWorkingSetMb', '最小工作集 MiB', 1, 16777216);
      trim.input('cooldownMin', '冷却分钟数', 1, 1440);
      const trimBar = mountSwitchBar('govTrim');
      mountExcludeFg(trim, 'govTrim', trimBar);
      govEl('govTrim').insertAdjacentHTML('beforeend', `
        <div class="gov-card-foot">
          <div class="gov-note gov-foot-info">立即执行仍受已保存的内存压力阈值、豁免与冷却限制。</div>
          <button type="button" class="tool-btn" id="govRunTrim">立即执行智能修剪</button>
        </div>`);
      govEl('govRunTrim').onclick = event => confirmGovAction(event.currentTarget,
        '确定立即执行 SmartTrim 智能内存修剪？将对满足已保存阈值与豁免条件的多个进程修剪工作集。', '确认修剪',
        () => govWrite('governance.triggerSmartTrimNow', {}));

      engine.power = panel('govPower', '性能模式 · 电源方案', config.performanceMode, 'power', 'gov-fields--1col', 'bolt');
      delete engine.power.values.excludeForeground;
      engine.selector = engine.power.select('targetPlanGuid', '本机目标方案', planChoices(), true);
      govEl('govPower').insertAdjacentHTML('beforeend', `
        <div class="gov-power-meta">
          <div class="gov-note" id="govPerformance"></div>
          <div class="gov-note" id="govTriggers"></div>
        </div>
        <div class="gov-card-foot">
          <strong id="govPlanName" class="gov-note gov-foot-info"></strong>
          <button type="button" class="tool-btn" id="govApplyPlan">立即切换到所选方案</button>
        </div>`);
      govEl('govApplyPlan').onclick = event => {
        const sel = planChoices().find(x => x.value === engine.power.values.targetPlanGuid);
        confirmGovAction(event.currentTarget, `确定立即将系统电源方案切换为「${sel?.label || '所选方案'}」？`, '确认切换',
          () => govWrite('governance.setPowerPlan', { guid: engine.power.values.targetPlanGuid }, '已切换电源方案'));
      };
      govEl('govReset').onclick = () => {
        engine.base = null;
        renderEngine();
      };
      govEl('govSave').onclick = async () => {
        if (gov.writing || engine.saving || !engine.fields.every(x => x.valid())) return;
        if (pb.values.restoreTotalThresholdPct > pb.values.cpuTotalThresholdPct)
          return showToast('恢复阈值不能高于整机触发阈值', 'warn');
        const revision = engine.editRevision;
        const { patch, count } = engineEdits(engine);
        if (!count) return;
        engine.saving = patch;
        let saved;
        try { saved = await govWrite('governance.saveConfig', patch, '已应用引擎配置更改'); }
        finally { engine.saving = null; }
        if (engine !== gov.engine) return;
        if (saved && engine.editRevision === revision) engine.base = null;
        renderEngine();
      };
    } else if (gov.engine.base !== config) mergeEngineUpdate(gov.engine, config);
    syncDirtyBar();
    govSummary();
    updatePlanChoices();
    const ro = Boolean(govReadOnlyReason());
    const restrained = activeRestraints.filter(r => r.owner === 'ProBalance');
    govEl('govRestore').disabled = ro || !restrained.length;
    govEl('govRunTrim').disabled = ro || !config.masterEnabled;
    setText('govRestraints', restrained.map(r => r.processName + ' (' + r.pid + ')').join('、') || '暂无 ProBalance 抑制');
    const triggers = config.rules.filter(r => r.enabled && !r.isQuarantined && r.performanceMode);
    renderPerfModeTriggers(triggers);
  }

  function renderPerfModeTriggers(triggers = null) {
    const host = govEl('govTriggers');
    if (!host) return;
    const rules = triggers || (state.governance?.config?.rules || []).filter(r => r.enabled && !r.isQuarantined && r.performanceMode);
    const obs = gov.obsStore?.getSnapshot();
    const activeInstances = obs?.live && Array.isArray(obs.performanceTriggers) ? obs.performanceTriggers : [];
    host.replaceChildren();
    if (!rules.length && !activeInstances.length) {
      host.textContent = '尚未指定触发进程';
      return;
    }
    const line = document.createElement('div');
    line.textContent = rules.length
      ? `已配置 ${rules.length} 条触发规则：${rules.map(r => fmtRuleTitle(r)).join('、')}`
      : '暂无启用触发规则';
    host.append(line);
    if (activeInstances.length) {
      const box = document.createElement('div');
      box.className = 'gov-perf-triggers';
      const label = document.createElement('span');
      label.className = 'gov-perf-triggers-label';
      label.textContent = `当前实时触发中 (${activeInstances.length})：`;
      box.append(label);
      for (const t of activeInstances.slice(0, 12)) {
        const chip = document.createElement('button');
        chip.type = 'button';
        chip.className = 'tag info gov-rule-link mono';
        chip.textContent = `${t.name || 'PID ' + t.pid} (${t.pid})`;
        const rTitle = fmtRuleTitle({ note: t.ruleNote || lookupGovRuleById(t.ruleId, 'Rule')?.rule?.note, pattern: t.rulePattern || lookupGovRuleById(t.ruleId, 'Rule')?.rule?.pattern });
        chip.title = `规则 #${t.ruleRank}${rTitle ? `「${rTitle}」` : ''} · 点击定位进程`;
        chip.onclick = () => locateGovInstance(t, chip);
        box.append(chip);
      }
      if (activeInstances.length > 12) {
        const more = document.createElement('span');
        more.className = 'gov-note';
        more.textContent = `等 ${activeInstances.length} 个实例`;
        box.append(more);
      }
      host.append(box);
    } else if (obs && obs.live === false) {
      const muted = document.createElement('div');
      muted.className = 'gov-note';
      muted.textContent = window.CoreSpecGovObservation?.UNAVAILABLE_LABELS?.[obs.reason] || '实时触发实例暂不可用';
      host.append(muted);
    }
  }

  function confirmGovAction(anchor, title, label, action) {
    const popup = Portal.openMenu({
      anchorEl: anchor, className: 'portal-menu gov-menu',
      items: [{ info: true, label: title }, { label: '取消' }, { label, onClick: action }]
    });
    popup?.querySelector('button')?.focus({ preventScroll: true });
  }

  function sameRule(kind, old) {
    if (!old) return true;
    const current = governanceRules(kind).filter(r => r.id === old.id);
    return current.length === 1 && JSON.stringify(current[0]) === JSON.stringify(old);
  }

  function newGovRuleId() {
    if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
      return crypto.randomUUID().replace(/-/g, '');
    }
    return Array.from({ length: 32 }, () => Math.floor(Math.random() * 16).toString(16)).join('');
  }

  function govRuleProtection(kind, rule) {
    return window.CoreSpecRuleEditor.ruleProtectionReason(rule, kind === 'Rule' && rule.gpuPriority != null);
  }

  async function saveGovRule(kind, rule, old, extraPayload = null) {
    const protection = govRuleProtection(kind, rule);
    if (protection) {
      showToast(protection, 'warn');
      return false;
    }
    if (!sameRule(kind, old)) {
      showToast('规则已变化，请重新打开编辑器', 'warn');
      return false;
    }
    const payload = { ...rule, id: (rule.id && String(rule.id).trim()) || newGovRuleId() };
    const command = { Rule: 'governance.upsertRule', Limiter: 'governance.upsertLimiter', Watchdog: 'governance.upsertWatchdog' };
    const key = { Rule: 'rule', Limiter: 'limiter', Watchdog: 'watchdog' }[kind];
    const reqPayload = { [key]: payload };
    if (kind === 'Rule' && extraPayload?.insertBeforeRuleId) {
      reqPayload.insertBeforeRuleId = extraPayload.insertBeforeRuleId;
    }
    const ok = await govWrite(command[kind], reqPayload, state.governance?.config.masterEnabled ?
      '已保存' + GOV_NAMES[kind] : '已保存，开启治理引擎后生效');
    if (ok) {
      gov.pendingHighlightRuleId = payload.id;
      gov.pendingHighlightKind = kind;
      const saved = governanceRules(kind).find(r => r.id === payload.id);
      if (!saved || saved.enabled !== payload.enabled || (kind === 'Watchdog' && payload.action !== saved.action)) {
        showToast('受保护目标或规则受限，请核对实际保存结果', 'warn');
      }
    }
    return ok;
  }

  function govRuleActions(parent, kind, rule) {
    const ro = Boolean(govReadOnlyReason());
    const issueMap = govLoadIssueMap();
    const quarantined = Boolean(rule.isQuarantined || issueMap.has(String(rule.id).toLowerCase()));
    const dragOk = kind === 'Rule' ? govRuleDragEnabled() : false;
    const ruleTitle = fmtRuleTitle(rule);
    parent.innerHTML = `<div class="gov-buttons">
      <button type="button" class="tool-btn" role="switch" aria-checked="${rule.enabled}" aria-label="${esc(ruleTitle)} 启用规则">${rule.enabled ? '已启用' : '已停用'}</button>
      <button type="button" class="tool-btn">编辑</button>${kind === 'Rule' ? `
      <button type="button" class="tool-btn gov-clone" aria-label="复制 ${esc(ruleTitle)} 的规则">复制</button>` : ''}
      <button type="button" class="tool-btn danger">删除</button>${kind === 'Rule' ? `
      <button type="button" class="tool-btn gov-move" data-move="-1" aria-label="${esc(ruleTitle)} 提高优先级（上移）" title="提高优先级">↑</button>
      <button type="button" class="tool-btn gov-move" data-move="1" aria-label="${esc(ruleTitle)} 降低优先级（下移）" title="降低优先级">↓</button>` : ''}
    </div>`;
    const toggle = parent.querySelector('[role="switch"]');
    const edit = parent.querySelector('button:nth-child(2)');
    const clone = parent.querySelector('.gov-clone');
    const del = parent.querySelector('.danger');
    if (kind === 'Rule') {
      const order = governanceRules('Rule').map(r => r.id);
      const at = order.indexOf(rule.id);
      parent.querySelectorAll('.gov-move').forEach(btn => {
        const to = at + Number(btn.dataset.move);
        const lockedByFilter = !ro && !dragOk;
        btn.disabled = ro || lockedByFilter || at < 0 || to < 0 || to >= order.length;
        if (ro) btn.title = '只读保护状态，暂不可调整顺序';
        else if (lockedByFilter) btn.title = '筛选或非默认排序时已锁定顺序调整，重置后可用';
        btn.onclick = () => reorderGovRules(moveInOrder(order, at, to));
      });
      if (clone) {
        clone.disabled = ro;
        clone.onclick = () => {
          const { id, pattern, isQuarantined, invalidReason, ...rest } = rule;
          openGovEditor('Rule', null, null, { ...rest, pattern: '', enabled: true });
        };
      }
    }
    const protection = govRuleProtection(kind, rule);
    if (protection) {
      toggle.disabled = true;
      toggle.title = protection;
      toggle.setAttribute('aria-description', protection);
    } else if (quarantined) {
      toggle.disabled = true;
      const qReason = rule.invalidReason || issueMap.get(String(rule.id).toLowerCase())?.reason || '配置无效已隔离，请点击编辑修正后保存';
      toggle.title = qReason;
      toggle.setAttribute('aria-description', qReason);
    } else if (ro) {
      toggle.disabled = true;
    }
    if (ro) {
      edit.disabled = true;
      del.disabled = true;
    }
    toggle.onclick = () => saveGovRule(kind, { ...rule, enabled: !rule.enabled }, rule);
    edit.onclick = () => openGovEditor(kind, rule);
    del.onclick = () => confirmGovAction(del, `删除「${ruleTitle}」的${GOV_NAMES[kind]}？`, '确认删除', () => {
      if (!sameRule(kind, rule)) return showToast('规则已变化，请重新选择', 'warn');
      const cmd = { Rule: 'governance.deleteRule', Limiter: 'governance.deleteLimiter', Watchdog: 'governance.deleteWatchdog' };
      govWrite(cmd[kind], { id: rule.id }, '规则已删除');
    });
  }

  function moveInOrder(order, from, to) {
    const next = order.slice();
    const [id] = next.splice(from, 1);
    next.splice(to, 0, id);
    return next;
  }

  // 规则列表顺序即优先级：靠前者优先生效。提交完整 id 序列，宿主校验与当前集合一致后整体替换顺序。
  function reorderGovRules(ids) {
    const current = governanceRules('Rule').map(r => r.id);
    if (ids.length !== current.length || ids.every((id, i) => id === current[i])) return Promise.resolve(false);
    return govWrite('governance.reorderRules', { ids },
      state.governance?.config.masterEnabled ? '已调整规则优先级' : '已调整优先级，开启治理引擎后生效');
  }

  function govRuleFiltersActive() {
    const q = govEl('govRuleSearch')?.value?.trim() || '';
    return Boolean(q)
      || gov.ruleFilters.hit !== 'all'
      || Boolean(gov.ruleFilters.mode)
      || Boolean(gov.ruleFilters.state);
  }

  function govRuleDragEnabled() {
    const ctrl = tables.govRules;
    // 渲染期只看视图条件；提交中（gov.writing）在 dragstart 时单独拦截，
    // 否则写入回执触发的重绘恰在 writing 期间发生，会让整张表丢失 draggable 且不再重绘。
    return !govRuleFiltersActive() && ctrl?.sortBy === 'rank' && !ctrl.sortDesc && !govReplay() && !govReadOnlyReason();
  }

  function initGovRuleDrag() {
    const body = govEl('govRulesBody');
    let pending = null;
    let dragId = null;
    let activePointerId = null;
    const clear = () => {
      body.querySelectorAll('.gov-drop-before,.gov-drop-after,.gov-dragging')
        .forEach(el => el.classList.remove('gov-drop-before', 'gov-drop-after', 'gov-dragging'));
      document.body.classList.remove('is-reordering-gov-rules');
    };
    const cancel = () => {
      pending = null;
      dragId = null;
      activePointerId = null;
      clear();
    };
    const targetAt = (clientX, clientY) => {
      const hit = document.elementFromPoint(clientX, clientY);
      const tr = hit?.closest?.('tr');
      if (!tr || !tr._item?.rule || tr.parentNode !== body) return null;
      const box = tr.getBoundingClientRect();
      return { tr, id: tr._item.rule.id, after: clientY > box.top + box.height / 2 };
    };
    // Pointer-based direct manipulation keeps our theme-aware SVG grabbing cursor active
    // (Chromium/WebView2 overrides CSS cursor with OS OLE drag icons during native HTML5 DnD).
    body.addEventListener('pointerdown', event => {
      if (event.button !== 0 || gov.writing || !govRuleDragEnabled()) return;
      if (event.target.closest?.('button, a, input, select, textarea, [role="button"], .gov-hit-toggle, .gov-inst-panel')) return;
      const tr = event.target.closest?.('tr');
      if (!tr || !tr._item?.rule || tr.parentNode !== body || tr.dataset.reorderable !== 'true') return;
      pending = { id: tr._item.rule.id, tr, startX: event.clientX, startY: event.clientY, pointerId: event.pointerId };
      activePointerId = event.pointerId;
    });
    window.addEventListener('pointermove', event => {
      if (activePointerId !== null && event.pointerId !== activePointerId) return;
      if (!dragId && pending) {
        if (Math.hypot(event.clientX - pending.startX, event.clientY - pending.startY) < 5) return;
        if (gov.writing || !govRuleDragEnabled()) { cancel(); return; }
        dragId = pending.id;
        pending.tr.classList.add('gov-dragging');
        document.body.classList.add('is-reordering-gov-rules');
        pending = null;
      }
      if (!dragId) return;
      event.preventDefault();
      body.querySelectorAll('.gov-drop-before,.gov-drop-after').forEach(el => el.classList.remove('gov-drop-before', 'gov-drop-after'));
      const t = targetAt(event.clientX, event.clientY);
      if (t && t.id !== dragId) {
        t.tr.classList.add(t.after ? 'gov-drop-after' : 'gov-drop-before');
      }
    }, { passive: false });
    window.addEventListener('pointerup', event => {
      if (activePointerId !== null && event.pointerId !== activePointerId) return;
      if (!dragId) { pending = null; activePointerId = null; return; }
      const moving = dragId;
      const t = targetAt(event.clientX, event.clientY);
      cancel();
      if (!t || t.id === moving) return;
      const order = governanceRules('Rule').map(r => r.id);
      const from = order.indexOf(moving);
      const rest = order.filter(id => id !== moving);
      const at = rest.indexOf(t.id);
      if (from < 0 || at < 0) return;
      rest.splice(at + (t.after ? 1 : 0), 0, moving);
      reorderGovRules(rest);
    });
    window.addEventListener('pointercancel', cancel);
    window.addEventListener('blur', cancel);
    window.addEventListener('keydown', event => {
      if (event.key === 'Escape' && dragId) {
        event.preventDefault();
        cancel();
      }
    });
  }

  function getNormalizedTopology() {
    const raw = state.topology?.cores ? state.topology : state.snapshot?.cpu?.cores || [];
    const norm = window.CoreSpecCorePicker?.normalizeCores || window.CoreSpecRuleEditor?.normalizeCores;
    return norm ? norm(raw) : [];
  }

  function buildFallbackInstancesForRule(rule, liveProcs, masterEnabled) {
    const RE = window.CoreSpecRuleEditor;
    const OBS = window.CoreSpecGovObservation;
    if (!Array.isArray(liveProcs) || !RE?.matchProcessWithSpan) return [];
    const out = [];
    for (const p of liveProcs) {
      const m = RE.matchProcessWithSpan(rule, p);
      if (!m.matched) continue;
      const isProt = RE.isProcessProtected(p);
      const status = !masterEnabled || !rule.enabled ? 'standby' : (isProt ? 'skipped_scope' : 'applied');
      out.push({
        pid: p.pid,
        createTime: p.createTime != null ? String(p.createTime) : '',
        name: p.name || `PID ${p.pid}`,
        exePath: p.exePath || p.path || '',
        normalizedPath: m.normalizedPath || OBS?.normalizePathForMatch?.(p.exePath || p.path || '') || '',
        matchSpan: m.matchSpan || null,
        status,
        statusLabel: status === 'standby' ? '待机未执行' : (status === 'skipped_scope' ? '范围跳过' : '已生效'),
        detail: isProt ? '受保护进程将跳过' : '',
        isProtected: isProt,
        scopeCode: isProt ? 'SCOPE_PROTECTED' : null,
        deniedActions: [],
        winnerRuleId: null,
        winnerRank: null,
        winnerPattern: null,
        passThroughCut: false,
        conflictRuleId: null,
        conflictRank: null,
        metricText: null,
        activeProgressBucket: null
      });
    }
    return out;
  }

  const locatedHighlightState = new WeakMap();

  function highlightLocatedElement(el, opts = {}) {
    if (!el) return;
    const prev = locatedHighlightState.get(el);
    if (prev) {
      if (prev.rafId) cancelAnimationFrame(prev.rafId);
      if (prev.timerId) clearTimeout(prev.timerId);
      el.classList.remove('lx-locate-flash');
      if (prev.legacyClass) el.classList.remove(prev.legacyClass);
      locatedHighlightState.delete(el);
    }
    const legacyClass = opts.legacyClass || '';
    const durationMs = Number.isFinite(opts.durationMs) ? opts.durationMs : 2100;
    if (opts.scroll !== false) {
      el.scrollIntoView({ block: opts.block || 'center', inline: 'nearest', behavior: 'instant' });
    }
    const record = { rafId: 0, timerId: 0, legacyClass };
    locatedHighlightState.set(el, record);
    record.rafId = requestAnimationFrame(() => {
      record.rafId = 0;
      if (!el.isConnected) {
        locatedHighlightState.delete(el);
        return;
      }
      el.classList.remove('lx-locate-flash');
      if (legacyClass) el.classList.remove(legacyClass);
      void el.offsetWidth;
      el.classList.add('lx-locate-flash');
      if (legacyClass) el.classList.add(legacyClass);
      record.timerId = setTimeout(() => {
        el.classList.remove('lx-locate-flash');
        if (legacyClass) el.classList.remove(legacyClass);
        if (locatedHighlightState.get(el) === record) locatedHighlightState.delete(el);
      }, durationMs);
    });
  }

  function flashGovElement(el, opts = {}) {
    highlightLocatedElement(el, { block: 'center', ...opts });
  }

  async function locateProcessInList(target, opts = {}) {
    const pid = Number(target?.pid || 0);
    const ct = instanceTime(target?.createTime);
    const name = String(target?.name || '').trim();
    const key = target?.key || (pid > 0 && ct ? makeProcessKey(pid, ct) : '');
    const isReplay = govReplay();

    if (!Number.isFinite(pid) || pid <= 0 || !ct || !key) {
      showToast('该进程实例身份未核实，无法在列表中定位', 'warn');
      return false;
    }
    if (!isReplay && (target?.rowState === 'grace_exited' || state.terminatedKeys.has(key))) {
      showToast('该进程实例已退出，无法在列表中定位', 'warn');
      return false;
    }

    if (state.selectedKey) {
      closeInspectorDrawer(false, true);
    }
    const switchedView = state.activeView !== 'overview';
    if (switchedView) {
      switchView('overview', { deferProjection: true });
    }

    let entry = rowDomMap.get(key);
    const clearedLabels = [];
    let needsSync = switchedView || !entry?.tr?.isConnected;

    if (!entry?.tr?.isConnected) {
      const wsPatch = {};
      const q = state.search.trim().toLowerCase();
      if (q) {
        const nameHit = name && name.toLowerCase().includes(q);
        const pidHit = String(pid).includes(q);
        if (!nameHit && !pidHit) {
          state.search = '';
          state.restoredFilters.proc = false;
          const searchEl = document.getElementById('procSearch');
          if (searchEl) searchEl.value = '';
          wsPatch.processSearch = '';
          clearedLabels.push('搜索词');
        }
      }
      if (state.category && state.category !== 'all') {
        const targetCat = String(target?.category || '').toLowerCase();
        if (!targetCat || targetCat !== state.category.toLowerCase()) {
          state.category = 'all';
          state.restoredFilters.proc = false;
          updateProcessCategoryButtons();
          layoutCategoryPills();
          wsPatch.processCategory = 'all';
          clearedLabels.push('分类筛选');
        }
      }
      if (state.clusterFilter || state.coreFilterIndex != null) {
        state.clusterFilter = null;
        state.coreFilterIndex = null;
        document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
          b.setAttribute('aria-pressed', String(b.dataset.cluster === 'all'));
        });
        if (core3D) {
          core3D.selectedCore = null;
          core3D.setFilterMode('all');
        }
        canvasDirty.core = true;
        wake3D();
        updateCoreFilterBadge();
        wsPatch.clusterFilter = 'all';
        wsPatch.coreFilterIndex = null;
        clearedLabels.push('核心筛选');
      }
      if (clearedLabels.length > 0) {
        updateSearchClearButtons();
        saveWorkspacePatch(wsPatch, { immediate: true });
      }
      needsSync = true;
    }

    if (needsSync) {
      await syncHostViewState({ resetStabilizer: true, locateKey: key });
      entry = rowDomMap.get(key);
    }

    const tr = entry?.tr;
    if (!tr || !tr.isConnected) {
      showToast(
        isReplay
          ? '当前历史快照未收录该进程实例（可能当时未处于活跃采样切片内）'
          : '最新采样中未找到该进程实例（可能已退出）',
        'warn'
      );
      return false;
    }

    if (!isReplay) {
      enterHoverLock();
    }
    tr.focus({ preventScroll: true });
    highlightLocatedElement(tr, { block: opts.block || 'center' });
    if (clearedLabels.length > 0) {
      showToast(`已清除${clearedLabels.join('、')}并定位到 ${name || 'PID ' + pid}`, 'info');
    }
    return true;
  }

  function locateGovInstance(inst, triggerEl = null) {
    if (!inst) return;
    // Support grouped picker (pids/createTimes arrays) as well as single instance
    if (Array.isArray(inst.pids) && inst.pids.length > 1 && Array.isArray(inst.createTimes)) {
      const items = [{ info: true, label: `选择要定位的 ${inst.name || '进程'} 实例` }];
      for (let i = 0; i < inst.pids.length; i++) {
        const pid = inst.pids[i];
        const ct = String(inst.createTimes[i] || '');
        items.push({
          label: `${inst.name || '进程'} · PID ${pid}`,
          onClick: () => locateGovInstance({ pid, createTime: ct, name: inst.name }, triggerEl)
        });
      }
      const popup = Portal.openMenu({ anchorEl: triggerEl || document.activeElement, className: 'portal-menu gov-menu', items });
      popup?.querySelector('button')?.focus({ preventScroll: true });
      return;
    }
    const pid = Number(Array.isArray(inst.pids) ? inst.pids[0] : inst.pid);
    const ct = instanceTime(Array.isArray(inst.createTimes) ? inst.createTimes[0] : inst.createTime);
    const name = inst.name || '';
    if (!Number.isFinite(pid) || pid <= 0 || !ct) {
      showToast('该实例缺少进程创建时间身份，无法精确定位', 'warn');
      return;
    }
    // Check live presence strictly by (pid, createTime) — never jump to a PID-reused process!
    // R10-C: Authoritative live observation (inObs) takes precedence over a stale overview snapshot.
    const snapProcs = state.snapshot?.processes || [];
    const exactInSnap = snapProcs.find(p => Number(p.pid) === pid && instanceTime(p.createTime) === ct);
    const samePidDiffCt = !exactInSnap && snapProcs.some(p => Number(p.pid) === pid && instanceTime(p.createTime) !== ct);
    const obs = gov.obsStore?.getSnapshot();
    let inObs = obs?.live && Boolean(gov.obsStore.getProcessObservation(pid, ct));
    if (!inObs && obs?.live && obs.byProcessComplete === false && obs.byRule && typeof obs.byRule === 'object') {
      inObs = Object.values(obs.byRule).some(r => Array.isArray(r?.instances) &&
        r.instances.some(x => Number(x.pid) === pid && instanceTime(x.createTime) === ct));
    }
    const inTargets = Array.isArray(gov.liveTargets) && gov.liveTargets.some(p => Number(p.pid) === pid && instanceTime(p.createTime) === ct);
    if (!inObs && (samePidDiffCt || (!exactInSnap && !inTargets && snapProcs.length > 0))) {
      showToast('该实例已退出', 'warn');
      return false;
    }
    if (state.activeView !== 'overview') switchView('overview');
    openProcessByPid(pid, ct, name, triggerEl);
    return true;
  }

  function locateGovInstanceFromEditor(inst, triggerEl = null) {
    const hasDraft = Boolean(gov.editor?.hasEdits?.());
    const navigated = locateGovInstance(inst, triggerEl);
    if (navigated && hasDraft) {
      showToast('已保留未保存的规则草稿，切回「智能治理」可继续编辑', 'info');
    }
  }

  function cleanupSettledGovInstCopy(panelKey) {
    const entry = gov.closingInstCopies.get(panelKey);
    if (!entry) return;
    gov.closingInstCopies.delete(panelKey);
    entry.fold?.destroy?.();
    entry.copy?.remove?.();
  }

  function reattachGovClosingCopy(panelKey, hostEl) {
    const entry = gov.closingInstCopies.get(panelKey);
    if (!entry?.copy) return;
    if (entry.copy.parentNode === hostEl) return;
    hostEl.append(entry.copy);
  }

  function toggleGovHitPanel(kind, ruleId, containerEl, renderFn) {
    const key = String(ruleId);
    const panelKey = `${kind}:${key}`;
    const Disclosure = window.LixingComponents?.Disclosure;
    const isExpanded = gov.expandedRuleIds.has(key);

    if (isExpanded) {
      const livePanel = containerEl?.querySelector(`.gov-inst-panel[data-gov-panel-key="${CSS.escape(panelKey)}"]`);
      let closingEntry = null;
      if (Disclosure && livePanel && !window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) {
        const oldActive = gov.activeInstFolds.get(panelKey);
        if (oldActive) gov.activeInstFolds.delete(panelKey);
        cleanupSettledGovInstCopy(panelKey);
        // Reuse the live Disclosure when reversing mid-expand so collapse continues from current progress.
        const fold = (oldActive && oldActive.content === livePanel)
          ? oldActive
          : new Disclosure(document.createElement('button'), livePanel, { scroll: false });
        fold.setExpanded(false, { animate: true, scroll: false });
        const copy = livePanel.nextElementSibling?.classList.contains('lx-exit-visual') ? livePanel.nextElementSibling : null;
        if (copy) {
          closingEntry = { copy, fold };
          gov.closingInstCopies.set(panelKey, closingEntry);
          const watchDone = () => {
            if (gov.closingInstCopies.get(panelKey) !== closingEntry) return;
            if (!copy.isConnected || fold.fold?.value === 0) {
              cleanupSettledGovInstCopy(panelKey);
              return;
            }
            requestAnimationFrame(watchDone);
          };
          requestAnimationFrame(watchDone);
        } else {
          fold.destroy();
        }
      }
      gov.expandedRuleIds.delete(key);
      withPreservedGovFocusAndScroll(containerEl, renderFn);
      if (closingEntry) {
        const slot = containerEl?.querySelector(`[data-gov-inst-slot="${CSS.escape(panelKey)}"]`);
        if (slot) reattachGovClosingCopy(panelKey, slot);
        else cleanupSettledGovInstCopy(panelKey);
      }
      return;
    }

    cleanupSettledGovInstCopy(panelKey);
    gov.expandedRuleIds.add(key);
    withPreservedGovFocusAndScroll(containerEl, renderFn);
    if (Disclosure && !window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) {
      const newPanel = containerEl?.querySelector(`.gov-inst-panel[data-gov-panel-key="${CSS.escape(panelKey)}"]`);
      if (newPanel) {
        const oldActive = gov.activeInstFolds.get(panelKey);
        if (oldActive) { oldActive.destroy(); gov.activeInstFolds.delete(panelKey); }
        newPanel.hidden = true;
        const dummy = document.createElement('button');
        const fold = new Disclosure(dummy, newPanel, { scroll: false });
        gov.activeInstFolds.set(panelKey, fold);
        fold.setExpanded(true, { animate: true, scroll: false });
        const watchOpen = () => {
          if (gov.activeInstFolds.get(panelKey) !== fold) return;
          if (!newPanel.isConnected || fold.fold?.value === 1) {
            fold.destroy();
            gov.activeInstFolds.delete(panelKey);
            return;
          }
          requestAnimationFrame(watchOpen);
        };
        requestAnimationFrame(watchOpen);
      }
    }
  }

  function deriveGovRuleFromInstance({ mode, pattern, note = '', insertBeforeRuleId }) {
    if (!insertBeforeRuleId) return;
    openGovEditor('Rule', null, null, {
      matchMode: mode,
      pattern,
      note: note || '',
      enabled: true,
      insertBeforeRuleId
    });
  }

  function buildForceDerivedRule(sourceRule, inst) {
    const exePath = String(inst?.exePath || '').trim();
    const copy = { ...sourceRule };
    delete copy.isQuarantined;
    delete copy.invalidReason;
    copy.id = newGovRuleId();
    copy.matchMode = 'path';
    copy.pattern = exePath;
    copy.extraMatches = [];
    copy.enabled = true;
    copy.forceScope = true;
    copy.note = ('强制：' + (inst?.name || '')).slice(0, 80);
    const normPath = s => window.CoreSpecGovObservation?.normalizePathForMatch?.(s || '').toLowerCase() || String(s || '').trim().replace(/\\/g, '/').toLowerCase();
    if (!copy.keepRunningPath || normPath(copy.keepRunningPath) !== normPath(exePath)) {
      copy.keepRunning = false;
      copy.keepRunningPath = '';
    }
    const gpuSkipped = copy.gpuPriority != null &&
      window.CoreSpecRuleEditor?.isProtectedName?.(exePath, true);
    if (gpuSkipped) copy.gpuPriority = null;
    return { rule: copy, gpuSkipped };
  }

  function promptForceEnableRuleInstance(rule, inst, anchorEl) {
    if (!rule || !inst || govReadOnlyReason() || govReplay()) return;
    const OBS = window.CoreSpecGovObservation;
    const RE = window.CoreSpecRuleEditor;
    const exePath = String(inst.exePath || '').trim();
    const isCatchAll = Boolean(OBS?.isCatchAllRule?.(rule));
    const isBroad = ['dir', 'path_glob', 'regex', 'wildcard', 'name'].includes(rule.matchMode || 'name')
      || (Array.isArray(rule.extraMatches) && rule.extraMatches.length > 0);
    const canPinPath = Boolean(OBS?.isLocalExePath?.(exePath));
    const willSkipGpu = rule.gpuPriority != null && Boolean(RE?.isProtectedName?.(exePath, true));

    const items = [
      { info: true, label: `强制启用：${inst.name || '进程'} · PID ${inst.pid}` },
      { info: true, label: '将允许匹配该规则的其他用户、SYSTEM 及其他会话进程执行全部永久规则动作（含终止/挂起/禁止运行）；关键进程、L3 与核鉴自身仍永久锁定。' }
    ];
    if (!state.isElevated) {
      items.push({ info: true, label: '提示：当前核鉴未以管理员身份运行，强制启用后系统仍会拒绝跨权写入；请先以管理员身份重启核鉴。' });
    }
    if (willSkipGpu && canPinPath) {
      items.push({ info: true, label: '提示：受保护音视频进程置顶派生时将自动清空 GPU 优先级设置。' });
    }
    items.push({ separator: true });
    items.push({ label: '取消' });

    if (isBroad && canPinPath) {
      items.push({
        label: '仅为此路径置顶强制规则（推荐）',
        onClick: async () => {
          const { rule: derived, gpuSkipped } = buildForceDerivedRule(rule, inst);
          const ok = await saveGovRule('Rule', derived, null, { insertBeforeRuleId: rule.id });
          if (ok) {
            if (gpuSkipped) showToast('已置顶强制规则（已跳过受保护目标 GPU 优先级）', 'info');
            requestGovObservation();
          }
        }
      });
    }
    if (!isCatchAll) {
      items.push({
        label: isBroad ? '对整条规则强制启用' : '确认对规则强制启用',
        onClick: async () => {
          const updated = { ...rule, forceScope: true };
          delete updated.isQuarantined;
          delete updated.invalidReason;
          const ok = await saveGovRule('Rule', updated, rule);
          if (ok) requestGovObservation();
        }
      });
    }

    const popup = Portal.openMenu({ anchorEl, className: 'portal-menu gov-menu', items });
    popup?.querySelector('button:not(:disabled)')?.focus({ preventScroll: true });
  }

  function jumpToGovRule(ruleId, kind = 'Rule') {
    if (!ruleId) return;
    // R10-A: Case-insensitive lookup to canonical rule.id (aligned with backend OrdinalIgnoreCase)
    const idLower = String(ruleId).toLowerCase();
    let resolvedKind = null;
    let matchedRule = null;
    for (const k of ['Rule', 'Limiter', 'Watchdog']) {
      const hit = governanceRules(k).find(r => String(r.id).toLowerCase() === idLower);
      if (hit) { resolvedKind = k; matchedRule = hit; break; }
    }
    if (!matchedRule) {
      showToast('目标规则已不存在或已被删除', 'warn');
      return;
    }
    const idStr = String(matchedRule.id);
    if (state.selectedKey) closeInspectorDrawer(false);
    const targetTab = resolvedKind === 'Rule' ? 'rules' : 'automation';
    gov.pendingHighlightRuleId = idStr;
    gov.pendingHighlightKind = resolvedKind;

    const proceed = () => {
      if (state.activeView !== 'governance') switchView('governance');
      setGovSubTab(targetTab);
      if (targetTab === 'rules') {
        // If hidden by active filters, clear filters with gentle toast
        const isVisible = () => Boolean(govEl('govRulesBody')?.querySelector(`tr[data-rule-id="${CSS.escape(idStr)}"]`));
        if (!isVisible() && govRuleFiltersActive()) {
          resetGovRuleFilters({ keepSort: true });
          showToast('已清除筛选以定位目标规则', 'info');
        }
        const row = govEl('govRulesBody')?.querySelector(`tr[data-rule-id="${CSS.escape(idStr)}"]`);
        if (row) {
          row.querySelector('button')?.focus?.({ preventScroll: true });
          highlightLocatedElement(row, { block: 'center' });
        }
      } else {
        const isVisible = () => Boolean(document.querySelector(`#gov-automation .gov-row[data-rule-id="${CSS.escape(idStr)}"]`));
        if (!isVisible() && (gov.autoFilters.query || gov.autoFilters.state !== 'all')) {
          gov.autoFilters.query = '';
          gov.autoFilters.state = 'all';
          if (govEl('govAutoSearch')) govEl('govAutoSearch').value = '';
          gov.autoFilterCtrls.state?.setValue?.('all');
          renderAutomation();
          showToast('已清除筛选以定位目标规则', 'info');
        }
        const card = document.querySelector(`#gov-automation .gov-row[data-rule-id="${CSS.escape(idStr)}"]`);
        if (card) {
          card.querySelector('button')?.focus?.({ preventScroll: true });
          highlightLocatedElement(card, { block: 'center' });
        }
      }
      gov.pendingHighlightRuleId = null;
      gov.pendingHighlightKind = null;
    };

    if (gov.editor) {
      if (gov.editor.hasEdits()) {
        confirmDiscardGovEditor(() => { closeGovEditor({ skipRender: true }); proceed(); });
      } else {
        closeGovEditor({ skipRender: true });
        proceed();
      }
    } else {
      proceed();
    }
  }

  function ensureGovDraftConfirmDialog() {
    if (gov.draftDialog) return gov.draftDialog;
    const panel = govEl('govDraftConfirmDialog');
    if (!panel || !window.LixingComponents?.Dialog) return null;
    const dlg = new window.LixingComponents.Dialog(panel, {
      initialFocus: govEl('govDraftKeepBtn'),
      onClose() { gov.draftDialogCallback = null; }
    });
    panel.addEventListener('keydown', event => {
      event.stopPropagation();
      if ((event.ctrlKey || event.metaKey) && ['k', 'f'].includes(event.key.toLowerCase())) event.preventDefault();
    });
    govEl('govDraftDiscardBtn')?.addEventListener('click', () => {
      const cb = gov.draftDialogCallback;
      gov.draftDialogCallback = null;
      dlg.close();
      cb?.();
    });
    gov.draftDialog = dlg;
    return dlg;
  }

  function confirmDiscardGovEditor(onDiscard, triggerEl = document.activeElement) {
    const dlg = ensureGovDraftConfirmDialog();
    if (!dlg) { onDiscard?.(); return; }
    gov.draftDialogCallback = onDiscard;
    dlg.open(dismissMenuForDialog(triggerEl));
  }

  function ensureGovBackupsDialog() {
    if (gov.backupsDialog) return gov.backupsDialog;
    const panel = govEl('govBackupsDialog');
    if (!panel || !window.LixingComponents?.Dialog) return null;
    const dlg = new window.LixingComponents.Dialog(panel, {
      initialFocus: govEl('govBackupsRefresh')
    });
    panel.addEventListener('keydown', event => {
      event.stopPropagation();
      if ((event.ctrlKey || event.metaKey) && ['k', 'f'].includes(event.key.toLowerCase())) event.preventDefault();
    });
    govEl('govBackupsRefresh')?.addEventListener('click', () => loadGovBackupsList());
    gov.backupsDialog = dlg;
    return dlg;
  }

  async function loadGovBackupsList() {
    const listEl = govEl('govBackupsList');
    if (!listEl) return;
    listEl.replaceChildren();
    const loadingEl = document.createElement('div');
    loadingEl.className = 'gov-note';
    loadingEl.textContent = '正在读取配置历史快照…';
    listEl.append(loadingEl);
    try {
      const res = await Bridge.invoke('governance.listBackups');
      listEl.replaceChildren();
      if (!res?.ok) {
        const err = document.createElement('div');
        err.className = 'gov-error';
        err.textContent = res?.message || '无法读取历史快照列表';
        listEl.append(err);
        return;
      }
      const items = Array.isArray(res.data) ? res.data : [];
      if (!items.length) {
        const empty = document.createElement('div');
        empty.className = 'gov-note';
        empty.textContent = '暂无历史快照。每次修改并保存配置时会自动生成最多 10 份滚动备份。';
        listEl.append(empty);
        return;
      }
      const reasonMap = { save: '保存前备份', 'pre-rollback': '回滚前备份', migrate: '迁移前备份' };
      for (const bk of items) {
        const row = document.createElement('div');
        row.className = 'gov-backup-row';
        const info = document.createElement('div');
        info.className = 'gov-backup-info';
        const title = document.createElement('div');
        title.className = 'gov-backup-title mono';
        title.textContent = bk.createdUtcIso ? new Date(bk.createdUtcIso).toLocaleString('zh-CN', { hour12: false }) : bk.id;
        const meta = document.createElement('div');
        meta.className = 'gov-note';
        const sizeKb = bk.sizeBytes != null ? `${(bk.sizeBytes / 1024).toFixed(1)} KiB` : '';
        meta.textContent = `${reasonMap[bk.reason] || bk.reason || '备份'} · 永久规则 ${bk.ruleCount ?? 0} · 限流 ${bk.limiterCount ?? 0} · 看门狗 ${bk.watchdogCount ?? 0}` + (sizeKb ? ` · ${sizeKb}` : '');
        info.append(title, meta);

        const actWrap = document.createElement('div');
        actWrap.className = 'gov-buttons';
        const renderDefaultBtn = () => {
          actWrap.replaceChildren();
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'tool-btn';
          btn.textContent = '回滚至此快照';
          btn.disabled = govReplay() || gov.writing;
          btn.onclick = () => {
            actWrap.replaceChildren();
            const cancelBtn = document.createElement('button');
            cancelBtn.type = 'button';
            cancelBtn.className = 'tool-btn';
            cancelBtn.textContent = '取消';
            cancelBtn.onclick = renderDefaultBtn;
            const confirmBtn = document.createElement('button');
            confirmBtn.type = 'button';
            confirmBtn.className = 'tool-btn danger';
            confirmBtn.textContent = '确认回滚';
            confirmBtn.onclick = async () => {
              confirmBtn.disabled = true;
              const ok = await govWrite('governance.rollbackBackup', { backupId: bk.id }, '已回滚配置并重新应用');
              if (ok) {
                gov.backupsDialog?.close();
                requestGovObservation();
              } else {
                renderDefaultBtn();
              }
            };
            actWrap.append(cancelBtn, confirmBtn);
            cancelBtn.focus({ preventScroll: true });
          };
          actWrap.append(btn);
        };
        renderDefaultBtn();
        row.append(info, actWrap);
        listEl.append(row);
      }
    } catch {
      listEl.replaceChildren();
      const err = document.createElement('div');
      err.className = 'gov-error';
      err.textContent = '读取历史快照失败';
      listEl.append(err);
    }
  }

  function openGovBackupsDialog(triggerEl = document.activeElement) {
    const dlg = ensureGovBackupsDialog();
    if (!dlg) return;
    dlg.open(dismissMenuForDialog(triggerEl));
    loadGovBackupsList();
  }

  function renderAutomation() {
    const OBS = window.CoreSpecGovObservation;
    const obsSnap = gov.obsStore?.getSnapshot();
    const issueMap = govLoadIssueMap();
    const masterEnabled = Boolean(state.governance?.config?.masterEnabled);
    const liveProcs = govReplay() ? null
      : (Array.isArray(gov.liveTargets) ? gov.liveTargets
        : (Array.isArray(state.snapshot?.processes) && state.snapshot.processes.length ? state.snapshot.processes : null));
    const query = (gov.autoFilters.query || '').trim().toLowerCase();
    const stateFilter = gov.autoFilters.state || 'all';
    const liveAvailable = obsSnap ? obsSnap.live !== false : Boolean(liveProcs && !govReplay());

    // R10-B: Dynamic counts & non-live indicator on automation state quick-filter segments
    const allAutoEntries = ['Limiter', 'Watchdog'].flatMap(kind =>
      governanceRules(kind).map(rule => {
        const ruleObs = gov.obsStore?.getRuleObservation(rule.id);
        const fallbackInsts = ruleObs ? [] : buildFallbackInstancesForRule(rule, liveProcs, masterEnabled);
        const totalHit = ruleObs
          ? (obsSnap?.live === false ? null : Number(ruleObs.totalMatchedCount || 0))
          : (liveProcs ? fallbackInsts.length : null);
        return { rule, totalHit };
      })
    );
    const autoSegHost = govEl('govAutoFilterSeg');
    if (autoSegHost) {
      const counts = {
        all: allAutoEntries.length,
        hit: allAutoEntries.filter(x => x.totalHit != null && x.totalHit > 0).length,
        disabled: allAutoEntries.filter(x => !x.rule.enabled).length
      };
      const labels = {
        all: `全部 (${counts.all})`,
        hit: liveAvailable ? `当前命中 (${counts.hit})` : '当前命中 (无实时采样)',
        disabled: `已停用 (${counts.disabled})`
      };
      autoSegHost.querySelectorAll('[data-segment]').forEach(btn => {
        const seg = btn.dataset.segment;
        if (labels[seg] && btn.textContent !== labels[seg]) btn.textContent = labels[seg];
      });
    }

    const wdActive = (state.governance?.activeRestraints || []).filter(r => r.owner === 'Watchdog');
    for (const [kind, id] of [['Limiter', 'govLimiters'], ['Watchdog', 'govWatchdogs']]) {
      const root = govEl(id);
      const rawList = governanceRules(kind);
      const filtered = rawList.filter(rule => {
        const ruleObs = gov.obsStore?.getRuleObservation(rule.id);
        const fallbackInsts = ruleObs ? [] : buildFallbackInstancesForRule(rule, liveProcs, masterEnabled);
        const totalHit = ruleObs
          ? (obsSnap?.live === false ? null : Number(ruleObs.totalMatchedCount || 0))
          : (liveProcs ? fallbackInsts.length : null);
        if (stateFilter === 'hit' && !(totalHit != null && totalHit > 0)) return false;
        if (stateFilter === 'disabled' && rule.enabled) return false;
        if (query) {
          const extraTexts = Array.isArray(rule.extraMatches) ? rule.extraMatches.map(m => m?.pattern || '') : [];
          const baseText = [rule.note || '', rule.pattern, ...extraTexts, GOV_MATCH[rule.matchMode] || rule.matchMode, govRuleSummary(kind, rule)].join(' ').toLowerCase();
          if (baseText.includes(query)) return true;
          const insts = ruleObs ? (ruleObs.instances || []) : fallbackInsts;
          return insts.some(x => `${x.name || ''} ${x.exePath || ''} ${x.normalizedPath || ''}`.toLowerCase().includes(query));
        }
        return true;
      });
      root.replaceChildren();
      if (!filtered.length && (kind !== 'Watchdog' || !wdActive.length)) {
        root.textContent = (!liveAvailable && stateFilter === 'hit')
          ? '当前无实时进程采样，暂无法按命中状态筛选'
          : (query || stateFilter !== 'all') ? '没有符合筛选条件的' + GOV_NAMES[kind] : '暂无' + GOV_NAMES[kind];
      }
      for (const rule of filtered) {
        const row = document.createElement('div');
        row.className = 'gov-row';
        row.dataset.ruleId = String(rule.id);
        const ruleObs = gov.obsStore?.getRuleObservation(rule.id);
        const quarantined = Boolean(rule.isQuarantined || ruleObs?.quarantined || issueMap.has(String(rule.id).toLowerCase()));
        const fallbackInsts = ruleObs ? [] : buildFallbackInstancesForRule(rule, liveProcs, masterEnabled);

        const head = document.createElement('div');
        head.className = 'gov-auto-head';
        const extras = Array.isArray(rule.extraMatches) ? rule.extraMatches.filter(m => m?.pattern) : [];
        const noteText = String(rule.note || '').trim();
        const identity = document.createElement('div');
        identity.className = 'gov-auto-identity';
        const titleEl = document.createElement('div');
        titleEl.className = 'gov-auto-title';
        titleEl.textContent = noteText || rule.pattern;
        titleEl.title = noteText ? `${noteText} · ${rule.pattern}` : rule.pattern;
        const subEl = document.createElement('div');
        subEl.className = 'gov-auto-sub';
        if (noteText) {
          const patSpan = document.createElement('span');
          patSpan.className = 'mono';
          patSpan.textContent = rule.pattern;
          subEl.append(patSpan);
        }
        if (extras.length > 0) {
          const badge = document.createElement('span');
          badge.className = 'gov-extra-count mono';
          badge.textContent = `+${extras.length}`;
          badge.title = extras.map(m => `[${GOV_MATCH[m.matchMode] || m.matchMode}] ${m.pattern}`).join('\n');
          subEl.append(badge);
        }
        const modeSpan = document.createElement('span');
        modeSpan.textContent = GOV_MATCH[rule.matchMode] || rule.matchMode;
        subEl.append(modeSpan);
        identity.append(titleEl, subEl);
        head.append(identity);

        if (OBS) {
          const cap = OBS.formatRuleCapsule({
            obs: ruleObs,
            fallbackCount: liveProcs ? fallbackInsts.length : null,
            masterEnabled,
            enabled: rule.enabled,
            live: obsSnap ? obsSnap.live : !govReplay(),
            reason: obsSnap ? obsSnap.reason : (govReplay() ? 'REPLAY' : '')
          });
          const expanded = gov.expandedRuleIds.has(String(rule.id));
          const toggleBtn = document.createElement('button');
          toggleBtn.type = 'button';
          toggleBtn.className = 'tool-btn gov-hit-toggle mono';
          toggleBtn.dataset.tone = cap.tone;
          toggleBtn.dataset.govFocusKey = `hit-toggle:${kind}:${rule.id}`;
          toggleBtn.setAttribute('aria-expanded', String(expanded));
          toggleBtn.textContent = cap.text + (expanded ? ' ▴' : ' ▾');
          toggleBtn.title = cap.title;
          toggleBtn.onclick = () => toggleGovHitPanel(kind, rule.id, govEl('gov-automation'), renderAutomation);
          head.append(toggleBtn);
        }

        const note = document.createElement('div');
        note.className = 'gov-note';
        renderMetricFlow(note, govRuleSummaryParts(kind, rule));

        row.append(head, note);

        if (quarantined) {
          const q = document.createElement('div');
          q.className = 'gov-inline-warn';
          q.textContent = '已隔离停用：' + (rule.invalidReason || ruleObs?.invalidReason || issueMap.get(String(rule.id).toLowerCase())?.reason || '配置无效');
          row.append(q);
        } else if (ruleObs?.regexTimeoutTripped) {
          const t = document.createElement('div');
          t.className = 'gov-inline-warn';
          t.textContent = '正则超时已熔断，修改保存后恢复';
          row.append(t);
        }

        const actions = document.createElement('div');
        row.append(actions);
        govRuleActions(actions, kind, rule);

        if (OBS && (gov.expandedRuleIds.has(String(rule.id)) || gov.closingInstCopies.has(`${kind}:${rule.id}`))) {
          const instHost = document.createElement('div');
          instHost.className = 'gov-rule-instances-host';
          instHost.dataset.govInstSlot = `${kind}:${rule.id}`;
          if (gov.expandedRuleIds.has(String(rule.id))) {
            OBS.renderExpandedInstances(instHost, {
              rule,
              kind,
              obs: ruleObs,
              fallbackInstances: fallbackInsts,
              live: obsSnap ? obsSnap.live : !govReplay(),
              reason: obsSnap ? obsSnap.reason : (govReplay() ? 'REPLAY' : ''),
              isReplay: govReplay(),
              showAll: gov.showAllRuleIds.has(String(rule.id)),
              onToggleShowAll: () => {
                const key = String(rule.id);
                if (gov.showAllRuleIds.has(key)) gov.showAllRuleIds.delete(key);
                else gov.showAllRuleIds.add(key);
                withPreservedGovFocusAndScroll(govEl('gov-automation'), renderAutomation);
              },
              onLocate: locateGovInstance,
              onLocateInList: inst => locateProcessInList({
                key: makeProcessKey(inst.pid, inst.createTime),
                pid: inst.pid,
                createTime: inst.createTime,
                name: inst.name
              }),
              onDerive: null, // Limiter/Watchdog never render permanent-rule derive actions!
              onViewWinner: jumpToGovRule,
              portal: Portal
            });
          } else {
            reattachGovClosingCopy(`${kind}:${rule.id}`, instHost);
          }
          row.append(instHost);
        }

        root.append(row);
      }
      if (kind === 'Watchdog' && wdActive.length) {
        const box = document.createElement('div');
        box.className = 'gov-row';
        box.innerHTML = '<b>当前活跃 Watchdog I/O 降档</b>';
        for (const r of wdActive) {
          const item = document.createElement('div');
          item.className = 'gov-inline-warn gov-tools';
          item.style.marginTop = '6px';
          const info = document.createElement('span');
          const orig = r.originalIoPriority != null ? (GOV_IO[r.originalIoPriority] ?? r.originalIoPriority) : '原档';
          const appl = r.appliedIoPriority != null ? (GOV_IO[r.appliedIoPriority] ?? r.appliedIoPriority) : '降档';
          info.textContent = `${r.processName || 'PID ' + r.pid} (${r.pid}) · ${orig} → ${appl} · 回落 5s 自动恢复`;
          const btn = document.createElement('button');
          btn.type = 'button'; btn.className = 'tool-btn'; btn.textContent = '立即恢复';
          btn.onclick = () => govWrite('governance.restoreProBalanceNow', {
            owner: 'Watchdog', pid: r.pid, createTime: normalizeCreateTime(r.createTime)
          }, '已请求恢复 Watchdog I/O 优先级');
          item.append(info, btn);
          box.append(item);
        }
        root.append(box);
      }
    }
  }

  function resetGovRuleFilters({ keepSort = false } = {}) {
    gov.savedHiddenNotice = null;
    gov.ruleFilters = { hit: 'all', mode: '', state: '' };
    if (govEl('govRuleSearch')) govEl('govRuleSearch').value = '';
    gov.ruleFilterCtrls.hit?.setValue?.('all');
    gov.ruleFilterCtrls.mode?.update?.(gov.ruleFilterCtrls.mode.options, '');
    gov.ruleFilterCtrls.state?.update?.(gov.ruleFilterCtrls.state.options, '');
    if (!keepSort && tables.govRules) {
      tables.govRules.sortBy = 'rank';
      tables.govRules.sortDesc = false;
      tables.govRules.syncSortHeaders?.();
    }
    renderGovRules();
  }

  function closeGovEditor(opts = {}) {
    const prevTab = gov.editor?.tab;
    const savedId = gov.pendingHighlightRuleId;
    const savedKind = gov.pendingHighlightKind;
    const ctx = gov.listContext;
    gov.editor?.cleanups?.forEach(fn => fn?.());
    gov.editor?.fields.destroy();
    gov.editor = null;
    gov.listContext = null;
    govEl('govEditor').replaceChildren();
    window.CoreSpecInfoTips?.sweep();
    if (opts.skipRender) {
      renderGovLoadAndDraftAlerts();
      return;
    }
    renderGovernance();
    if (ctx && ctx.tab === prevTab) {
      if (prevTab === 'rules' && govEl('govRulesScroll')) govEl('govRulesScroll').scrollTop = ctx.scrollTop || 0;
      else if (govEl('mainArea')) govEl('mainArea').scrollTop = ctx.scrollTop || 0;
    }
    if (savedId) {
      gov.pendingHighlightRuleId = null;
      gov.pendingHighlightKind = null;
      if (savedKind === 'Rule' && state.govSubTab === 'rules') {
        const row = govEl('govRulesBody')?.querySelector(`tr[data-rule-id="${CSS.escape(String(savedId))}"]`);
        if (row) {
          gov.savedHiddenNotice = null;
          highlightLocatedElement(row, { block: 'center' });
        } else if (govRuleFiltersActive()) {
          gov.savedHiddenNotice = { ruleId: String(savedId), kind: 'Rule' };
          renderGovRules();
        }
      } else if (savedKind !== 'Rule' && state.govSubTab === 'automation') {
        const card = document.querySelector(`#gov-automation .gov-row[data-rule-id="${CSS.escape(String(savedId))}"]`);
        if (card) {
          highlightLocatedElement(card, { block: 'center' });
        } else if (gov.autoFilters.query || gov.autoFilters.state !== 'all') {
          showToast('规则已保存（已被当前筛选隐藏）', 'info');
        }
      }
    }
  }

  function renderDryRunPanel(panel, res, errorMsg = '', opts = {}) {
    const { onRerun = null, stale = false } = opts;
    panel.replaceChildren();
    if (typeof onRerun === 'function') {
      const bar = document.createElement('div');
      bar.className = 'gov-dryrun-bar';
      const hint = document.createElement('span');
      hint.className = stale ? 'gov-dryrun-stale' : 'gov-note';
      hint.textContent = stale ? '配置已变更，点击重新演练刷新' : '零副作用内存演练（不写盘、不修改进程）';
      const rerunBtn = document.createElement('button');
      rerunBtn.type = 'button';
      rerunBtn.className = 'tool-btn gov-dryrun-rerun';
      rerunBtn.textContent = '重新演练';
      rerunBtn.onclick = () => onRerun();
      bar.append(hint, rerunBtn);
      panel.append(bar);
    }
    if (errorMsg) {
      const e = document.createElement('div');
      e.className = 'gov-error';
      e.textContent = errorMsg;
      panel.append(e);
      return;
    }
    if (!res) {
      const n = document.createElement('div');
      n.className = 'gov-note';
      n.textContent = '点击「演练影响」在不落盘、不修改进程的前提下预览命中与裁决变化。';
      panel.append(n);
      return;
    }
    if (!res.valid) {
      const e = document.createElement('div');
      e.className = 'gov-error';
      e.textContent = res.error || '规则配置无效，无法演练';
      panel.append(e);
      return;
    }
    if (!res.liveAvailable) {
      const u = document.createElement('div');
      u.className = 'gov-note';
      u.textContent = window.CoreSpecGovObservation?.UNAVAILABLE_LABELS?.[res.unavailableReason] || '当前无实时进程采样，暂无法演练差异。';
      panel.append(u);
      return;
    }
    const summary = document.createElement('div');
    summary.className = 'gov-dryrun-summary mono';
    summary.textContent = `新增命中 ${res.addedCount ?? 0} · 脱离命中 ${res.removedCount ?? 0} · 胜出切换 ${res.winnerChangeCount ?? 0}`;
    panel.append(summary);

    if (Array.isArray(res.riskWarnings) && res.riskWarnings.length) {
      for (const w of res.riskWarnings) {
        const wb = document.createElement('div');
        wb.className = 'gov-inline-warn';
        wb.textContent = w;
        panel.append(wb);
      }
    }

    const addSection = (title, items, format) => {
      if (!Array.isArray(items) || !items.length) return;
      const sec = document.createElement('div');
      sec.className = 'gov-dryrun-sec';
      const h = document.createElement('div');
      h.className = 're-matches-group-title';
      h.textContent = `${title}（${items.length}）`;
      sec.append(h);
      const ul = document.createElement('div');
      ul.className = 'gov-dryrun-list';
      for (const it of items.slice(0, 15)) {
        const li = document.createElement('div');
        li.className = 'gov-dryrun-item mono';
        li.textContent = format(it);
        ul.append(li);
      }
      if (items.length > 15) {
        const more = document.createElement('div');
        more.className = 'gov-note';
        more.textContent = `其余 ${items.length - 15} 项已省略`;
        ul.append(more);
      }
      sec.append(ul);
      panel.append(sec);
    };

    addSection('新增命中实例', res.addedInstances, it => `${it.name} (PID ${it.pid}) · ${it.exePath || '无路径'}`);
    addSection('脱离命中实例', res.removedInstances, it => `${it.name} (PID ${it.pid}) · ${it.exePath || '无路径'}`);
    addSection('胜出规则切换', res.winnerChanges, it => {
      const fromTitle = fmtRuleTitle({ note: it.fromNote, pattern: it.fromPattern });
      const toTitle = fmtRuleTitle({ note: it.toNote, pattern: it.toPattern });
      const fromPart = it.fromRank ? `#${it.fromRank}「${fromTitle}」` : '无';
      const toPart = it.toRank ? `#${it.toRank}「${toTitle}」` : '无';
      return `${it.name} (PID ${it.pid})：${fromPart} → ${toPart}`;
    });
    if (!res.addedCount && !res.removedCount && !res.winnerChangeCount) {
      const same = document.createElement('div');
      same.className = 'gov-note';
      same.textContent = '对当前运行中进程的命中与裁决归属无变化。';
      panel.append(same);
    }
  }

  function openGovEditor(kind, old = null, source = null, preset = null) {
    if (!state.governance) return showToast('治理引擎尚未连接', 'warn');
    if (govReadOnlyReason()) return showToast('当前配置处于只读保护状态，无法编辑', 'err');
    if (gov.editor) {
      if (gov.editor.hasEdits()) {
        confirmDiscardGovEditor(() => {
          closeGovEditor({ skipRender: true });
          openGovEditor(kind, old, source, preset);
        });
        return;
      }
      closeGovEditor({ skipRender: true });
    }
    const tab = kind === 'Rule' ? 'rules' : 'automation';
    gov.listContext = {
      tab,
      scrollTop: tab === 'rules' ? (govEl('govRulesScroll')?.scrollTop || 0) : (govEl('mainArea')?.scrollTop || 0)
    };
    const insertBeforeRuleId = kind === 'Rule' && !old && preset?.insertBeforeRuleId ? String(preset.insertBeforeRuleId) : null;
    const forceScopeReason = kind === 'Rule' && preset?.forceScopeReason ? String(preset.forceScopeReason) : '';
    const cleanPreset = preset ? { ...preset } : null;
    if (cleanPreset) {
      delete cleanPreset.insertBeforeRuleId;
      delete cleanPreset.forceScopeReason;
    }

    const form = govEl('govEditor');
    form.innerHTML = `<div class="gov-tools"><div class="gov-editor-title" id="govEditorTitle"><h3 class="card-title">${old ? '编辑' : '新建'}${GOV_NAMES[kind]}</h3></div>
      <div class="gov-buttons">
        <span class="gov-dryrun-wrap" id="govDryRunWrap"><button type="button" class="tool-btn" id="govDryRunBtn">演练影响</button></span>
        <button type="button" class="tool-btn" id="govCancel">取消</button>
        <button type="submit" class="tool-btn primary" id="govSubmit">保存规则</button>
      </div></div>
      <div class="gov-inline-info" id="govInsertBeforeNote" hidden></div>
      <div class="gov-dryrun-panel" id="govDryRunPanel" hidden></div>
      <div class="gov-note">同一目标命中禁止运行、实例上限或看门狗终止时，保活与重启动作会被抑制。禁止运行会在进程启动后结束它。</div>
      <div class="gov-error" id="govError" role="alert"></div>
      <div class="gov-target-head" id="govTargetHead"><span class="re-section-label">目标与匹配方式</span></div>
      <div id="govTargetSlot" style="margin-bottom:8px;"></div>
      <div class="gov-extra-matches" id="govExtraMatchesWrap">
        <div class="gov-extra-head">
          <span class="re-section-label">附加匹配条件 <span class="gov-note" id="govExtraCountNote">(0/31)</span></span>
          <button type="button" class="tool-btn" id="govAddExtraMatchBtn">+ 添加匹配</button>
        </div>
        <div class="gov-extra-list" id="govExtraMatchesList"></div>
      </div>
      <div class="gov-editor-name-slot" id="govNameSlot"></div>
      <div class="gov-shadow-warn" id="govShadowWarn" role="status" hidden></div>`;

    if (insertBeforeRuleId) {
      const existing = governanceRules('Rule');
      const idx = existing.findIndex(r => String(r.id) === insertBeforeRuleId);
      const noteEl = govEl('govInsertBeforeNote');
      if (noteEl && idx >= 0) {
        noteEl.textContent = `置顶派生：保存后将自动插入到第 ${idx + 1} 条规则「${fmtRuleTitle(existing[idx])}」之前（享有更高优先级）。`;
        noteEl.hidden = false;
      }
    }

    const defaults = {
      Rule: old ? { note: '', extraMatches: [] } : { cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [], affinityMask: null, affinityGroup: 0, gpuPriority: null, maxInstances: 0, recalibrateAffinity: null, forceScope: false, note: '', extraMatches: [] },
      Limiter: { cpuThresholdPct: 50, triggerSeconds: 5, restrictSeconds: 15, targetMode: 'ecore', reduceCoresBy: 1, cooldownSeconds: 30, note: '', extraMatches: [] },
      Watchdog: { metric: 'cpu_pct', threshold: 80, durationSeconds: 5, action: 'log', targetIoPriority: 1, cooldownSeconds: 60, maxTriggersPerHour: 10, note: '', extraMatches: [] }
    };
    const f = govFields(form, {
      pattern: source?.exePath || '', matchMode: source ? 'path' : 'name', enabled: true, ...defaults[kind], ...cleanPreset, ...old
    }, sync, { Rule: 'rule', Limiter: 'limiter', Watchdog: 'watchdog' }[kind]);
    const v = f.values;
    const cleanups = [];

    const noteEl = f.input('note', '规则名称（可选，最多 80 字）', null, null, null, true, govEl('govNameSlot'));
    noteEl.maxLength = 80;
    noteEl.placeholder = '如：降级 Win 游戏浮层、主力游戏、系统排除…';

    window.CoreSpecInfoTips?.attach(govEl('govTargetHead'), 'rule.matchMode');
    window.CoreSpecInfoTips?.attach(govEl('govDryRunWrap'), 'rule.dryRun');

    const dryRunBtn = govEl('govDryRunBtn');
    const dryRunPanel = govEl('govDryRunPanel');
    const releaseDryRunFoldHeight = (prevHeight = 0) => {
      if (!dryRunPanel || dryRunPanel.hidden) return;
      if (dryRunFold?.fold?.remeasure) {
        dryRunFold.fold.remeasure(prevHeight);
      } else {
        dryRunFold?.fold?.reset?.();
        dryRunFold?.fold?.show?.(true, null, false);
      }
    };
    const dryRunFold = window.LixingComponents?.Disclosure && dryRunBtn && dryRunPanel
      ? new window.LixingComponents.Disclosure(dryRunBtn, dryRunPanel, {
          beforeExpand() {
            if (!dryRunPanel.childElementCount) {
              const loading = document.createElement('div');
              loading.className = 'gov-note';
              loading.textContent = '正在执行零副作用演练…';
              dryRunPanel.append(loading);
            }
          }
        })
      : null;
    if (dryRunFold) {
      dryRunPanel.setAttribute('role', 'region');
      dryRunPanel.setAttribute('aria-label', '保存前演练影响结果');
      cleanups.push(() => dryRunFold.destroy());
    }

    const RE = window.CoreSpecRuleEditor;
    const OBS = window.CoreSpecGovObservation;
    const saveButton = govEl('govSubmit');
    let affCtrl = null, gpuCtrlEd = null, wdIoHost = null, wdIoCtrl = null;
    let protectionReason = '', patternError = '', extraError = '';
    const syncSaveGate = () => {
      const msg = protectionReason || patternError || extraError;
      saveButton.disabled = Boolean(msg);
      saveButton.title = msg;
    };
    const updateProtection = reason => {
      protectionReason = reason || '';
      syncSaveGate();
      gpuCtrlEd?.setProtection(protectionReason);
    };
    const updatePatternError = err => {
      patternError = err || '';
      syncSaveGate();
    };
    const MAX_EXTRA = OBS?.MAX_EXTRA_MATCHES || 31;
    const historyPatterns = ['Rule', 'Limiter', 'Watchdog'].flatMap(k => governanceRules(k).map(r => ({ pattern: r.pattern, matchMode: r.matchMode })));
    let currentProcesses = Array.isArray(gov.liveTargets) ? gov.liveTargets : [];
    const pickExecutableFn = () => Bridge.invoke('dialog.pickExecutable').then(r => r?.ok ? r.data : { canceled: true, path: null });
    const pickFolderFn = () => Bridge.invoke('dialog.pickFolder').then(r => r?.ok ? r.data : { canceled: true, path: null });

    const extraRowCtrls = [];
    const getExtraMatchesClean = () => extraRowCtrls
      .map(ctrl => ctrl.getValue())
      .map(m => ({ matchMode: m.matchMode || 'name', pattern: String(m.pattern || '').trim() }))
      .filter(m => Boolean(m.pattern));

    const updateExtraValidationGate = () => {
      let firstErr = '';
      for (let i = 0; i < extraRowCtrls.length; i++) {
        const res = extraRowCtrls[i].getValidation({ allowEmpty: true });
        if (!res.valid) {
          firstErr = `附加匹配 ${i + 1}：${res.error || res.protectionReason || '条件无效'}`;
          break;
        }
      }
      extraError = firstErr;
      syncSaveGate();
    };

    const syncExtraCountUi = () => {
      const countEl = govEl('govExtraCountNote');
      const addBtn = govEl('govAddExtraMatchBtn');
      if (countEl) countEl.textContent = `(${extraRowCtrls.length}/${MAX_EXTRA})`;
      if (addBtn) addBtn.disabled = extraRowCtrls.length >= MAX_EXTRA;
      extraRowCtrls.forEach((ctrl, idx) => ctrl.setIndex(idx));
    };

    const onExtraMatchesChanged = () => {
      const cleaned = getExtraMatchesClean();
      v.extraMatches = cleaned;
      targetPicker?.setExtraMatches?.(cleaned);
      setText('govError', '');
      updateExtraValidationGate();
      syncForceControls?.();
      updateShadowWarn();
      markDryRunStale();
    };

    const addExtraMatchRow = (initial = {}, { focus = false } = {}) => {
      if (extraRowCtrls.length >= MAX_EXTRA) return null;
      const listEl = govEl('govExtraMatchesList');
      if (!listEl || !RE?.mountConditionRow) return null;
      const ctrl = RE.mountConditionRow(listEl, {
        index: extraRowCtrls.length,
        matchMode: initial.matchMode || 'name',
        pattern: String(initial.pattern || '').trim(),
        processes: currentProcesses,
        history: historyPatterns,
        forGpu: kind === 'Rule' && v.gpuPriority != null,
        append: true,
        pickExecutable: pickExecutableFn,
        pickFolder: pickFolderFn,
        onChange: () => onExtraMatchesChanged(),
        onValidationChange: () => updateExtraValidationGate(),
        onRemove: () => {
          const idx = extraRowCtrls.indexOf(ctrl);
          if (idx >= 0) extraRowCtrls.splice(idx, 1);
          ctrl.destroy();
          syncExtraCountUi();
          onExtraMatchesChanged();
        }
      });
      extraRowCtrls.push(ctrl);
      syncExtraCountUi();
      updateExtraValidationGate();
      if (focus) ctrl.focus({ open: false });
      return ctrl;
    };

    cleanups.push(() => {
      while (extraRowCtrls.length) extraRowCtrls.pop().destroy();
    });

    govEl('govAddExtraMatchBtn')?.addEventListener('click', () => {
      if (extraRowCtrls.length >= MAX_EXTRA) return;
      addExtraMatchRow({ matchMode: 'name', pattern: '' }, { focus: true });
      onExtraMatchesChanged();
    });

    const initialExtras = Array.isArray(v.extraMatches)
      ? v.extraMatches.filter(m => m && String(m.pattern || '').trim()).slice(0, MAX_EXTRA)
      : [];
    for (const em of initialExtras) {
      addExtraMatchRow({ matchMode: em.matchMode || 'name', pattern: String(em.pattern || '').trim() });
    }
    syncExtraCountUi();

    const updateShadowWarn = () => {
      const box = govEl('govShadowWarn');
      if (!box) return;
      if (kind !== 'Rule' || !v.pattern || !v.enabled || !RE?.findShadowingRules) { box.hidden = true; box.textContent = ''; return; }
      const existing = governanceRules('Rule');
      const candRule = { id: old?.id || '', pattern: v.pattern, matchMode: v.matchMode, extraMatches: getExtraMatchesClean(), enabled: true };
      let idx = old ? existing.findIndex(r => r.id === old.id) : existing.length;
      if (insertBeforeRuleId) {
        const ins = existing.findIndex(r => String(r.id) === insertBeforeRuleId);
        if (ins >= 0) idx = ins;
      } else if (!old && !RE.isCatchAllRule?.(candRule)) {
        while (idx > 0 && RE.isCatchAllRule?.(existing[idx - 1])) idx--;
      }
      const blockers = RE.findShadowingRules(existing, candRule, idx);
      if (!blockers.length) { box.hidden = true; box.textContent = ''; return; }
      const first = blockers[0];
      box.textContent = `提示：会被上方第 ${first.rank} 条规则「${fmtRuleTitle(first.rule)}」遮蔽（命中即停），保存后可在列表上移调整优先级。`;
      box.hidden = false;
    };
    const targetPicker = RE?.mountTargetPicker(document.getElementById('govTargetSlot'), {
      pending: true,
      source,
      history: historyPatterns,
      value: v.pattern,
      matchMode: v.matchMode,
      extraMatches: getExtraMatchesClean(),
      forGpu: kind === 'Rule' && v.gpuPriority != null,
      onProtectionChange: updateProtection,
      onPatternError: updatePatternError,
      testPattern: req => Bridge.invoke('governance.testPattern', req),
      onLocateInstance: locateGovInstanceFromEditor,
      pickExecutable: pickExecutableFn,
      pickFolder: pickFolderFn,
      onChange: ({ pattern: pt, matchMode: mm }) => { v.pattern = pt; v.matchMode = mm; setText('govError', ''); syncForceControls?.(); updateShadowWarn(); markDryRunStale(); }
    });
    if (targetPicker) {
      cleanups.push(() => targetPicker.destroy());
      Bridge.invoke('process.ruleTargets').then(reply => {
        const list = reply?.ok && Array.isArray(reply.data) ? reply.data : null;
        if (list) {
          gov.liveTargets = list;
          currentProcesses = list;
        }
        if (gov.editor?.fields !== f) return;
        targetPicker.updateProcesses(list);
        if (list) extraRowCtrls.forEach(c => c.updateProcesses(list, historyPatterns));
      });
    }

    f.toggle('enabled', '启用规则', false, govEl('govEditorTitle'));
    if (kind === 'Rule') {
      f.box.classList.add('gov-fields--4col');
      f.select('cpuPriority', 'CPU 优先级', govOptions(PRIORITY_LABELS, true));
      f.select('ioPriority', 'I/O 优先级', govOptions(GOV_IO, true, true));
      f.select('memoryPriority', '内存优先级', govOptions(GOV_MEMORY, true, true));
      const tri = (on, off) => [{ value: null, label: '不指定' }, { value: on, label: '开启' }, { value: off, label: '关闭' }];
      f.select('priorityBoostDisabled', '动态优先级提升', tri(false, true));
      f.select('ecoMode', '效率模式', tri(true, false));
      f.select('recalibrateAffinity', '运行中校准', [{ value: null, label: '跟随全局' }, { value: true, label: '开启' }, { value: false, label: '关闭' }]);
      v.maxInstances ??= 0;
      f.input('maxInstances', '最大实例数（0 不限）', 0, 65535);

      const switchSection = document.createElement('div');
      switchSection.className = 'gov-editor-section';
      switchSection.innerHTML = '<div class="re-section-label">策略与守护</div><div class="gov-switch-bar"></div>';
      const switchBar = switchSection.lastElementChild;
      form.append(switchSection);
      f.toggle('instanceBalance', '多实例核均衡', false, switchBar);
      f.toggle('excludeFromProBalance', 'ProBalance 豁免', false, switchBar);
      f.toggle('performanceMode', '性能模式', false, switchBar);
      const forceToggleBtn = f.toggle('forceScope', '强制启用', false, switchBar);
      f.toggle('disallowed', '禁止运行', false, switchBar);
      f.toggle('keepRunning', '崩溃保活', false, switchBar);
      f.input('keepRunningPath', '保活程序的完整本地 .exe 路径（可能激活第三方窗口）', null, null, null, true, switchSection).required = true;
      const forceWarnEl = document.createElement('div');
      forceWarnEl.id = 'govForceWarn';
      forceWarnEl.className = 'gov-force-warn';
      forceWarnEl.setAttribute('role', 'status');
      forceWarnEl.hidden = true;
      switchSection.append(forceWarnEl);
      var syncForceControls = () => {
        const catchAll = Boolean(OBS?.isCatchAllRule?.({ matchMode: v.matchMode, pattern: v.pattern, extraMatches: getExtraMatchesClean() }));
        const blockReason = catchAll ? '全量兜底规则（如 *、*.*、**、.*）禁止开启强制启用' : '';
        const forceEntry = f.controls.get('forceScope');
        if (blockReason && v.forceScope) {
          v.forceScope = false;
          forceEntry?.control?.setChecked?.(false);
        }
        if (forceToggleBtn) {
          forceToggleBtn.disabled = Boolean(blockReason);
          forceToggleBtn.title = blockReason;
        }
        if (v.forceScope) {
          const baseWarn = state.isElevated
            ? '强制启用：将对匹配的其他用户、SYSTEM 及其他会话进程生效（含禁止运行、结束、挂起及调度动作）；关键进程、静态 L3 与核鉴自身仍永久锁定。'
            : '强制启用：将覆盖其他用户、SYSTEM 及其他会话进程（含终止/挂起）；当前核鉴未以管理员身份运行，此规则将在提权运行后自动生效。';
          forceWarnEl.textContent = forceScopeReason ? `${forceScopeReason} · ${baseWarn}` : baseWarn;
          forceWarnEl.hidden = false;
        } else if (blockReason) {
          forceWarnEl.textContent = blockReason;
          forceWarnEl.hidden = false;
        } else {
          forceWarnEl.textContent = '';
          forceWarnEl.hidden = true;
        }
      };

      const gpuSlot = document.createElement('div');
      gpuSlot.style.marginTop = '4px';
      form.append(gpuSlot);
      gpuCtrlEd = RE?.mountRulePriorityControls(gpuSlot, {
        kind: 'rule', gpuPriority: v.gpuPriority, onChange: val => {
          v.gpuPriority = val;
          targetPicker?.setForGpu(val != null);
          extraRowCtrls.forEach(c => c.setForGpu(val != null));
          updateExtraValidationGate();
          setText('govError', '');
          markDryRunStale();
        }
      });
      gpuCtrlEd?.setProtection(govRuleProtection(kind, v));
      if (gpuCtrlEd) cleanups.push(() => gpuCtrlEd.destroy());
      window.CoreSpecInfoTips?.attach(gpuSlot.querySelector('.re-section-label'), 'rule.gpuPriority');

      const affSlot = document.createElement('div');
      affSlot.style.marginTop = '4px';
      form.append(affSlot);
      affCtrl = RE?.mountAffinityMatrix(affSlot, {
        topology: state.topology, rule: v,
        onChange: () => { setText('govError', ''); markDryRunStale(); }
      });
      if (affCtrl) cleanups.push(() => affCtrl.destroy());
      window.CoreSpecInfoTips?.attach(affSlot.querySelector('.re-section-label'), 'rule.affinity');
    } else if (kind === 'Limiter') {
      f.box.classList.add('gov-fields--3col');
      f.input('cpuThresholdPct', 'CPU 阈值 %', 0.01, 100, 'any');
      f.input('triggerSeconds', '触发秒数', 1);
      f.input('restrictSeconds', '限制秒数', 1);
      f.select('targetMode', '限流方式', govOptions({ ecore: '仅 E-Core', reduce_cores: '缩减核心数' }));
      f.input('reduceCoresBy', '减少核心数', 1, 63);
      f.input('cooldownSeconds', '冷却秒数', 0);
    } else {
      f.box.classList.add('gov-fields--3col');
      f.select('metric', '监测指标', govOptions(GOV_METRICS));
      f.input('threshold', '触发阈值 ≥', 0.01, 100, 'any');
      f.input('durationSeconds', '持续秒数', 1);
      f.select('action', '触发动作', govOptions(GOV_ACTIONS));
      f.input('cooldownSeconds', '冷却秒数', 0);
      f.input('maxTriggersPerHour', '每小时熔断上限', 1, 3600);
      wdIoHost = document.createElement('div');
      wdIoHost.style.marginTop = '8px';
      form.append(wdIoHost);
      wdIoCtrl = RE?.mountRulePriorityControls(wdIoHost, {
        kind: 'watchdog_io', targetIoPriority: v.targetIoPriority ?? 1,
        onChange: val => { v.targetIoPriority = val; markDryRunStale(); }
      });
      if (wdIoCtrl) cleanups.push(() => wdIoCtrl.destroy());
    }
    function sync() {
      if (kind === 'Rule') {
        f.show('keepRunningPath', v.keepRunning);
        syncForceControls?.();
        updateShadowWarn();
      } else if (kind === 'Limiter') f.show('reduceCoresBy', v.targetMode === 'reduce_cores');
      else {
        const instances = v.metric === 'instance_count';
        Object.assign(f.controls.get('threshold').el, {
          min: instances ? 1 : 0.01, max: instances ? 65535 : v.metric === 'cpu_pct' ? 100 : 16777216,
          step: instances ? 1 : 'any'
        });
        if (wdIoHost) wdIoHost.hidden = v.action !== 'lower_io';
      }
      setText('govError', '');
      markDryRunStale();
    }
    let lastDryRunRes = null;
    let lastDryRunError = '';
    let dryRunHasRun = false;
    function markDryRunStale() {
      if (!dryRunHasRun || !dryRunPanel || dryRunPanel.hidden) return;
      renderDryRunPanel(dryRunPanel, lastDryRunRes, lastDryRunError, { onRerun: runGovDryRun, stale: true });
    }
    sync();

    function buildCandidateRule({ reportAffinity = false } = {}) {
      const picked = targetPicker?.getValue() || { pattern: v.pattern, matchMode: v.matchMode };
      const rule = { ...v, pattern: String(picked.pattern || '').trim(), matchMode: picked.matchMode || v.matchMode };
      delete rule.isQuarantined;
      delete rule.invalidReason;
      if (!rule.pattern) return { error: '请指定匹配目标' };
      if (rule.matchMode === 'path' && !RE.isLocalExePath(rule.pattern))
        return { error: '请指定完整的本地 .exe 路径，或切换到「同名程序」。' };
      if (rule.matchMode === 'dir' && !RE.isLocalDirPath?.(rule.pattern))
        return { error: '请指定完整的本地目录路径（如 D:\\Games），或浏览文件夹。' };
      if ((rule.matchMode === 'path_glob' || rule.matchMode === 'regex') && OBS?.staticValidatePattern) {
        const sv = OBS.staticValidatePattern(rule.matchMode, rule.pattern);
        if (!sv.valid) return { error: sv.error || '匹配模式无效' };
      }
      if (patternError) return { error: patternError };
      if (extraError) return { error: extraError };
      const rawExtras = extraRowCtrls.map(c => c.getValue()).map(m => ({ matchMode: m.matchMode || 'name', pattern: String(m.pattern || '').trim() })).filter(m => Boolean(m.pattern));
      if (rawExtras.length > MAX_EXTRA) return { error: `附加匹配条件最多 ${MAX_EXTRA} 条（总计 32 条）` };
      const seenKeys = new Set([`${rule.matchMode}\0${rule.pattern.toLowerCase()}`]);
      const deduped = [];
      for (let i = 0; i < rawExtras.length; i++) {
        const em = rawExtras[i];
        const vRes = RE?.validateSingleCondition
          ? RE.validateSingleCondition(em.matchMode, em.pattern, { forGpu: kind === 'Rule' && rule.gpuPriority != null, allowEmpty: false })
          : { valid: true };
        if (!vRes.valid) return { error: `附加匹配 ${i + 1}：${vRes.error || vRes.protectionReason || '匹配模式无效'}` };
        const dk = `${em.matchMode}\0${em.pattern.toLowerCase()}`;
        if (seenKeys.has(dk)) continue;
        seenKeys.add(dk);
        deduped.push(em);
      }
      rule.extraMatches = deduped;
      rule.note = String(rule.note || '').trim().slice(0, 80);
      if (gpuCtrlEd) rule.gpuPriority = gpuCtrlEd.getValue();
      const protection = govRuleProtection(kind, rule);
      if (protection) return { error: protection };
      if (kind === 'Rule') {
        if (rule.disallowed && rule.keepRunning) return { error: '禁止运行和保活不能同时启用' };
        if (rule.forceScope && OBS?.isCatchAllRule?.(rule))
          return { error: '全量兜底规则（如 *、*.*、**、.*）禁止开启强制启用' };
        if (rule.keepRunning && !/^[a-z]:[\\/].+\.exe$/i.test(rule.keepRunningPath)) return { error: '请填写保活程序的绝对路径' };
        if (affCtrl?.hasEdits()) {
          const aff = affCtrl.getValue({ report: reportAffinity });
          if (!aff.valid) return { error: aff.error || '请检查 CPU 亲和力配置' };
          if (aff.mode === 'cpusets') {
            const cMode = aff.cpuSetMode || 'custom';
            rule.cpuSetMode = cMode;
            rule.cpuSetIds = cMode === 'custom' ? aff.cpuSetIds : [];
            rule.cpuSetIndices = [];
            rule.affinityMask = null; rule.affinityGroup = 0;
          } else if (aff.mode === 'hard') {
            rule.cpuSetMode = 'none'; rule.cpuSetIds = []; rule.cpuSetIndices = [];
            rule.affinityMask = aff.affinityMask; rule.affinityGroup = aff.affinityGroup ?? 0;
          } else {
            rule.cpuSetMode = 'none'; rule.cpuSetIds = []; rule.cpuSetIndices = [];
            rule.affinityMask = null; rule.affinityGroup = 0;
          }
        }
        rule.maxInstances ||= null;
      } else if (kind === 'Watchdog' && wdIoCtrl) {
        rule.targetIoPriority = watchdogPriority();
      }
      return { rule };
    }

    async function runGovDryRun() {
      if (!dryRunPanel) return;
      const built = buildCandidateRule({ reportAffinity: false });
      if (built.error) {
        dryRunHasRun = true;
        lastDryRunRes = null;
        lastDryRunError = built.error;
        renderDryRunPanel(dryRunPanel, null, built.error, { onRerun: runGovDryRun, stale: false });
        return;
      }
      dryRunPanel.replaceChildren();
      const loading = document.createElement('div');
      loading.className = 'gov-note';
      loading.textContent = '正在执行零副作用演练…';
      dryRunPanel.append(loading);
      try {
        const req = { kind, rule: { ...built.rule, id: (built.rule.id && String(built.rule.id).trim()) || '__dryrun__' } };
        if (insertBeforeRuleId) req.insertBeforeRuleId = insertBeforeRuleId;
        const res = await Bridge.invoke('governance.dryRun', req);
        if (gov.editor?.fields !== f) return;
        dryRunHasRun = true;
        const measureDryRunH = () => dryRunPanel.hidden
          ? 0
          : dryRunPanel.getBoundingClientRect().height / (dryRunPanel.currentCSSZoom || 1);
        if (res?.ok && res.data) {
          lastDryRunRes = res.data;
          lastDryRunError = '';
          const prevH = measureDryRunH();
          renderDryRunPanel(dryRunPanel, res.data, '', { onRerun: runGovDryRun, stale: false });
          releaseDryRunFoldHeight(prevH);
        } else {
          lastDryRunRes = null;
          lastDryRunError = res?.message || '当前连接不支持演练影响';
          const prevH = measureDryRunH();
          renderDryRunPanel(dryRunPanel, null, lastDryRunError, { onRerun: runGovDryRun, stale: false });
          releaseDryRunFoldHeight(prevH);
        }
      } catch {
        if (gov.editor?.fields === f) {
          dryRunHasRun = true;
          lastDryRunRes = null;
          lastDryRunError = '演练影响请求失败';
          const prevH = dryRunPanel.hidden
            ? 0
            : dryRunPanel.getBoundingClientRect().height / (dryRunPanel.currentCSSZoom || 1);
          renderDryRunPanel(dryRunPanel, null, lastDryRunError, { onRerun: runGovDryRun, stale: false });
          releaseDryRunFoldHeight(prevH);
        }
      }
    }

    if (dryRunBtn && dryRunPanel) {
      dryRunBtn.addEventListener('click', () => {
        if (dryRunBtn.getAttribute('aria-expanded') === 'false') return;
        runGovDryRun();
      });
    }

    // Read the rendered defaults: omitted switches and nullable selects
    // need to compare equal after a round trip through their controls.
    const watchdogPriority = () => v.action === 'lower_io' ? wdIoCtrl.getValue() : 1;
    function draftValues() {
      const values = [];
      for (const { el, control } of f.controls.values()) {
        if (el) values.push(el.type === 'number' ? (el.value === '' ? null : el.valueAsNumber) : el.value.trim());
        else values.push(typeof control.checked === 'boolean' ? control.checked : control.value);
      }
      values.push(gpuCtrlEd?.getValue(), wdIoCtrl && watchdogPriority());
      values.push(JSON.stringify(getExtraMatchesClean()));
      return values;
    }
    const initialValues = draftValues();
    let lastObsSeq = Number(gov.obsStore?.getSnapshot()?.sampleSeq ?? 0);
    let liveTargetsTimer = null;
    let liveTargetsSeq = 0;
    cleanups.push(() => { if (liveTargetsTimer) clearTimeout(liveTargetsTimer); });

    gov.editor = {
      tab, fields: f, cleanups, label: GOV_NAMES[kind], targetPicker,
      hasEdits: () => targetPicker?.hasEdits() || affCtrl?.hasEdits()
        || draftValues().some((value, index) => value !== initialValues[index]),
      onObservation: snap => {
        // R07-B: Refresh editor live preview on fresh LIVE sampleSeq by throttled process.ruleTargets
        // (state.snapshot.processes is intentionally empty while on governance view).
        // Never alters input value, focus, selection, IME composition, or offline sandbox text.
        if (gov.editor?.fields !== f || !snap || snap.live === false) return;
        const nextSeq = Number(snap.sampleSeq ?? 0);
        if (nextSeq > 0 && nextSeq <= lastObsSeq) return;
        if (nextSeq > lastObsSeq) lastObsSeq = nextSeq;
        if (liveTargetsTimer) clearTimeout(liveTargetsTimer);
        liveTargetsTimer = setTimeout(() => {
          liveTargetsTimer = null;
          if (gov.editor?.fields !== f) return;
          const reqSeq = ++liveTargetsSeq;
          Bridge.invoke('process.ruleTargets').then(reply => {
            if (gov.editor?.fields !== f || reqSeq !== liveTargetsSeq) return;
            const list = reply?.ok && Array.isArray(reply.data) ? reply.data : null;
            if (list) {
              gov.liveTargets = list;
              targetPicker?.refreshLiveMatches?.(list);
            } else {
              targetPicker?.refreshLiveMatches?.(gov.liveTargets);
            }
          }).catch(() => {});
        }, 120);
      }
    };
    // Explicit "取消" keeps the immediate discard contract (100% compatible with existing draft tests).
    govEl('govCancel').onclick = () => closeGovEditor();
    form.onsubmit = event => {
      event.preventDefault();
      const built = buildCandidateRule({ reportAffinity: true });
      if (built.error) return setText('govError', built.error);
      const rule = built.rule;
      const submit = async () => {
        if (gov.editor?.fields !== f || gov.writing) return;
        form.inert = true;
        try {
          if (await saveGovRule(kind, rule, old, insertBeforeRuleId ? { insertBeforeRuleId } : null)) {
            closeGovEditor();
          }
        } finally { form.inert = false; }
      };
      if (rule.enabled && (rule.forceScope || rule.disallowed || rule.keepRunning || rule.maxInstances || ['terminate', 'restart', 'suspend'].includes(rule.action)))
        confirmGovAction(govEl('govSubmit'), `确认应用到「${fmtRuleTitle(rule)}」？${govRuleSummary(kind, rule)}`, '确认保存', submit);
      else submit();
    };
    setGovSubTab(tab);
    const targetInput = form.querySelector('.re-target-input');
    if (source) targetInput?.scrollIntoView({ block: 'center' });
    if (targetPicker?.focus) targetPicker.focus({ open: false });
    else targetInput?.focus();
  }

  function renderGovRules() {
    const ctrl = tables.govRules;
    const RE = window.CoreSpecRuleEditor;
    const OBS = window.CoreSpecGovObservation;
    const allRules = governanceRules('Rule');
    const obsSnap = gov.obsStore?.getSnapshot();
    const issueMap = govLoadIssueMap();
    const masterEnabled = Boolean(state.governance?.config?.masterEnabled);
    const query = govEl('govRuleSearch').value.trim().toLowerCase();
    const liveProcs = govReplay() ? null
      : (Array.isArray(gov.liveTargets) ? gov.liveTargets
        : (Array.isArray(state.snapshot?.processes) && state.snapshot.processes.length ? state.snapshot.processes : null));
    const liveAvailable = obsSnap ? obsSnap.live !== false : Boolean(liveProcs && !govReplay());

    const enriched = allRules.map((rule, i) => {
      const parts = govRuleSummaryParts('Rule', rule);
      const summary = parts.join(' · ');
      const ruleObs = gov.obsStore?.getRuleObservation(rule.id);
      const quarantined = Boolean(rule.isQuarantined || ruleObs?.quarantined || issueMap.has(String(rule.id).toLowerCase()));
      const invalidReason = rule.invalidReason || ruleObs?.invalidReason || issueMap.get(String(rule.id).toLowerCase())?.reason || null;
      const regexTimeoutTripped = Boolean(ruleObs?.regexTimeoutTripped);
      const staticBlockers = rule.enabled && !quarantined && RE?.findShadowingRules ? RE.findShadowingRules(allRules, rule, i) : [];
      const liveBlockers = Array.isArray(ruleObs?.liveShadowedBy) ? ruleObs.liveShadowedBy : [];
      const blockers = staticBlockers.length ? staticBlockers : liveBlockers.map(b => {
        const bRule = lookupGovRuleById(b.ruleId, 'Rule')?.rule;
        return {
          index: b.rank - 1,
          rank: b.rank,
          rule: { id: b.ruleId, pattern: b.pattern, note: b.note || bRule?.note || '' },
          hollow: b.hollow
        };
      });
      const fallbackInsts = ruleObs ? [] : buildFallbackInstancesForRule(rule, liveProcs, masterEnabled);
      const hitCount = ruleObs
        ? (obsSnap?.live === false ? null : Number(ruleObs.totalMatchedCount || 0))
        : (liveProcs ? fallbackInsts.length : null);
      const hasIssue = Boolean(quarantined || regexTimeoutTripped || blockers.length || ruleObs?.hollowShadowWarning || (ruleObs && ruleObs.skippedCount > 0));
      return {
        ...rule, rank: i + 1, mode: GOV_MATCH[rule.matchMode] || rule.matchMode,
        summary, parts, blockers, hitCount, ruleObs, fallbackInsts,
        quarantined, invalidReason, regexTimeoutTripped, hasIssue, rule,
        matchedViaInstance: false
      };
    });

    // Update dynamic counts on hit-state filter segments
    const hitCounts = {
      all: enriched.length,
      hit: enriched.filter(r => r.hitCount != null && r.hitCount > 0).length,
      miss: enriched.filter(r => r.hitCount != null && r.hitCount === 0).length,
      issue: enriched.filter(r => r.hasIssue).length
    };
    const hitHost = govEl('govRuleHitSeg');
    if (hitHost) {
      const labels = {
        all: `全部 (${hitCounts.all})`,
        hit: liveAvailable ? `当前命中 (${hitCounts.hit})` : '当前命中 (无实时采样)',
        miss: liveAvailable ? `未命中 (${hitCounts.miss})` : '未命中 (无实时采样)',
        issue: `遮蔽/异常 (${hitCounts.issue})`
      };
      hitHost.querySelectorAll('[data-segment]').forEach(btn => {
        const seg = btn.dataset.segment;
        if (labels[seg] && btn.textContent !== labels[seg]) btn.textContent = labels[seg];
      });
    }

    const list = enriched.filter(r => {
      if (gov.ruleFilters.mode && r.matchMode !== gov.ruleFilters.mode) return false;
      if (gov.ruleFilters.state === 'enabled' && (!r.enabled || r.quarantined)) return false;
      if (gov.ruleFilters.state === 'disabled' && (r.enabled || r.quarantined)) return false;
      if (gov.ruleFilters.state === 'quarantined' && !r.quarantined) return false;
      if (gov.ruleFilters.hit === 'hit' && !(r.hitCount != null && r.hitCount > 0)) return false;
      if (gov.ruleFilters.hit === 'miss' && !(r.hitCount != null && r.hitCount === 0)) return false;
      if (gov.ruleFilters.hit === 'issue' && !r.hasIssue) return false;
      if (!query) return true;
      const extraTexts = Array.isArray(r.extraMatches) ? r.extraMatches.map(m => m?.pattern || '') : [];
      const ruleText = [r.pattern, ...extraTexts, r.mode, r.summary, r.note || ''].join(' ').toLowerCase();
      if (ruleText.includes(query)) return true;
      const insts = r.ruleObs ? (r.ruleObs.instances || []) : r.fallbackInsts;
      const instHit = insts.some(x => `${x.name || ''} ${x.exePath || ''} ${x.normalizedPath || ''}`.toLowerCase().includes(query));
      if (instHit) { r.matchedViaInstance = true; return true; }
      return false;
    });

    const rows = sortItems(list, ctrl.sortBy, ctrl.sortDesc, { rank: r => r.rank, pattern: r => r.pattern, mode: r => r.mode, summary: r => r.summary });
    const drag = govRuleDragEnabled();
    const isFiltered = govRuleFiltersActive();
    const isCustomSort = ctrl?.sortBy !== 'rank' || Boolean(ctrl?.sortDesc);

    const statusBar = govEl('govRuleFilterStatus');
    if (statusBar) {
      if (isFiltered || isCustomSort || gov.savedHiddenNotice) {
        statusBar.replaceChildren();
        const msg = document.createElement('span');
        if (gov.savedHiddenNotice) {
          msg.textContent = '规则已保存（已被当前筛选隐藏）';
        } else {
          const reasons = [];
          if (isFiltered) reasons.push(`筛选结果 ${rows.length}/${allRules.length}`);
          if (isCustomSort) reasons.push('非默认优先级升序');
          msg.textContent = `${reasons.join(' · ')} · 已锁定行拖拽与 ↑↓ 排序（保留真实优先级序号）`;
        }
        const resetBtn = document.createElement('button');
        resetBtn.type = 'button';
        resetBtn.className = 'tool-btn';
        resetBtn.textContent = gov.savedHiddenNotice ? '清除筛选查看' : '重置筛选与排序';
        resetBtn.onclick = () => {
          const targetId = gov.savedHiddenNotice?.ruleId;
          resetGovRuleFilters({ keepSort: Boolean(targetId) });
          if (targetId) {
            const row = govEl('govRulesBody')?.querySelector(`tr[data-rule-id="${CSS.escape(targetId)}"]`);
            if (row) highlightLocatedElement(row, { block: 'center' });
          }
        };
        statusBar.append(msg, resetBtn);
        setBannerHiddenAnimated(statusBar, false);
      } else {
        setBannerHiddenAnimated(statusBar, true);
        statusBar.replaceChildren();
      }
    }

    govEl('govRulesTable').classList.toggle('gov-reorderable', drag);
    patchKeyedTableBody('govRulesBody', ctrl, rows, r => r.id, () => document.createElement('td'),
      (id, td, item) => {
        if (id === 'actions') govRuleActions(td, 'Rule', item.rule);
        else if (id === 'rank') {
          td.className = 'gov-text gov-rank';
          td.textContent = (drag ? '⠿ ' : '') + item.rank;
          td.title = drag ? '拖动此行调整优先级' : '清空筛选并按「优先级」升序排列后可拖动排序';
        } else if (id === 'summary') {
          td.className = 'gov-text';
          const wrap = document.createElement('div');
          wrap.className = 'gov-summary-cell';
          const flow = document.createElement('div');
          renderMetricFlow(flow, item.parts);
          wrap.append(flow);

          const meta = document.createElement('div');
          meta.className = 'gov-summary-meta';
          if (item.rule.forceScope) {
            const fb = document.createElement('span');
            fb.className = 'gov-force-badge';
            fb.textContent = '强制启用';
            fb.title = '已开启跨作用域强制治理（含其他用户、SYSTEM 及其他会话）';
            meta.append(fb);
          }
          if (OBS) {
            const cap = OBS.formatRuleCapsule({
              obs: item.ruleObs,
              fallbackCount: item.hitCount,
              masterEnabled,
              enabled: item.rule.enabled,
              live: obsSnap ? obsSnap.live : !govReplay(),
              reason: obsSnap ? obsSnap.reason : (govReplay() ? 'REPLAY' : '')
            });
            const expanded = gov.expandedRuleIds.has(String(item.rule.id));
            const hBtn = document.createElement('button');
            hBtn.type = 'button';
            hBtn.className = 'tool-btn gov-hit-toggle mono';
            hBtn.dataset.tone = cap.tone;
            hBtn.dataset.govFocusKey = `hit-toggle:Rule:${item.rule.id}`;
            hBtn.setAttribute('aria-expanded', String(expanded));
            hBtn.textContent = cap.text + (expanded ? ' ▴' : ' ▾');
            hBtn.title = cap.title;
            hBtn.onclick = () => toggleGovHitPanel('Rule', item.rule.id, govEl('govRulesScroll'), renderGovRules);
            meta.append(hBtn);
          } else if (item.hitCount != null && item.hitCount > 0) {
            const h = document.createElement('span');
            h.className = 'gov-hit-badge mono';
            h.textContent = `当前命中 ${item.hitCount} 实例`;
            meta.append(h);
          }
          if (item.matchedViaInstance) {
            const via = document.createElement('span');
            via.className = 'gov-via-inst-tag';
            via.textContent = '经命中实例匹配';
            meta.append(via);
          }
          if (meta.childElementCount > 0) wrap.append(meta);

          if (item.quarantined) {
            const q = document.createElement('div');
            q.className = 'gov-shadow-warn gov-quarantine-warn';
            q.textContent = `已隔离停用：${item.invalidReason || '配置无效，请点击编辑修正后保存'}`;
            wrap.append(q);
          } else if (item.regexTimeoutTripped) {
            const t = document.createElement('div');
            t.className = 'gov-shadow-warn gov-quarantine-warn';
            t.textContent = '正则超时已熔断，修改保存后恢复';
            wrap.append(t);
          }
          if (item.ruleObs?.hollowShadowWarning) {
            const hw = document.createElement('div');
            hw.className = 'gov-shadow-warn';
            hw.textContent = item.ruleObs.hollowShadowWarning;
            wrap.append(hw);
          }
          if (item.blockers.length) {
            const first = item.blockers[0];
            const firstTitle = fmtRuleTitle(first.rule);
            const selfTitle = fmtRuleTitle(item.rule);
            const warn = document.createElement('div');
            warn.className = 'gov-shadow-warn';
            const txt = document.createElement('span');
            txt.textContent = first.hollow
              ? `被第 ${first.rank} 条「${firstTitle}」空壳占位遮蔽（上方未设动作，建议调序）`
              : `被第 ${first.rank} 条「${firstTitle}」遮蔽（命中即停）`;
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'tool-btn gov-shadow-btn';
            btn.dataset.govFocusKey = `shadow-move:${item.rule.id}`;
            btn.textContent = '移至其上方';
            btn.disabled = Boolean(govReadOnlyReason());
            btn.onclick = () => confirmGovAction(
              btn,
              `将「${selfTitle}」移至第 #${first.rank} 条「${firstTitle}」上方？此操作会改变优先级并可能解除你有意设置的遮蔽。`,
              '确认移动',
              () => {
                const liveList = governanceRules('Rule');
                const order = liveList.map(r => r.id);
                const from = order.indexOf(item.rule.id);
                const targetIdx = order.indexOf(first.rule.id);
                if (from > targetIdx && targetIdx >= 0) reorderGovRules(moveInOrder(order, from, targetIdx));
                else showToast('规则顺序已变化，请重新查看遮蔽提示', 'warn');
              }
            );
            warn.append(txt, btn);
            wrap.append(warn);
          }

          if (OBS && (gov.expandedRuleIds.has(String(item.rule.id)) || gov.closingInstCopies.has(`Rule:${item.rule.id}`))) {
            const instHost = document.createElement('div');
            instHost.className = 'gov-rule-instances-host';
            instHost.dataset.govInstSlot = `Rule:${item.rule.id}`;
            if (gov.expandedRuleIds.has(String(item.rule.id))) {
              OBS.renderExpandedInstances(instHost, {
                rule: item.rule,
                kind: 'Rule',
                obs: item.ruleObs,
                fallbackInstances: item.fallbackInsts,
                live: obsSnap ? obsSnap.live : !govReplay(),
                reason: obsSnap ? obsSnap.reason : (govReplay() ? 'REPLAY' : ''),
                isReplay: govReplay(),
                showAll: gov.showAllRuleIds.has(String(item.rule.id)),
                onToggleShowAll: () => {
                  const key = String(item.rule.id);
                  if (gov.showAllRuleIds.has(key)) gov.showAllRuleIds.delete(key);
                  else gov.showAllRuleIds.add(key);
                  withPreservedGovFocusAndScroll(govEl('govRulesScroll'), renderGovRules);
                },
                onLocate: locateGovInstance,
                onLocateInList: inst => locateProcessInList({
                  key: makeProcessKey(inst.pid, inst.createTime),
                  pid: inst.pid,
                  createTime: inst.createTime,
                  name: inst.name
                }),
                onDerive: govReadOnlyReason() ? null : deriveGovRuleFromInstance,
                onForceEnable: govReadOnlyReason() ? null : promptForceEnableRuleInstance,
                onViewWinner: jumpToGovRule,
                portal: Portal
              });
            } else {
              reattachGovClosingCopy(`Rule:${item.rule.id}`, instHost);
            }
            wrap.append(instHost);
          }

          td.replaceChildren(wrap);
        } else if (id === 'pattern') {
          td.className = 'gov-text';
          const extras = Array.isArray(item.rule.extraMatches) ? item.rule.extraMatches.filter(m => m?.pattern) : [];
          const noteText = String(item.rule.note || '').trim();
          const identity = document.createElement('div');
          identity.className = 'gov-rule-identity';
          const makeExtraBadge = () => {
            const badge = document.createElement('span');
            badge.className = 'gov-extra-count mono';
            badge.textContent = `+${extras.length}`;
            badge.title = extras.map(m => `[${GOV_MATCH[m.matchMode] || m.matchMode}] ${m.pattern}`).join('\n');
            return badge;
          };
          const fullTooltip = [
            noteText ? `规则名称：${noteText}` : '',
            `匹配目标：${item.pattern}`,
            ...extras.map(m => `附加：[${GOV_MATCH[m.matchMode] || m.matchMode}] ${m.pattern}`)
          ].filter(Boolean).join('\n');

          if (noteText) {
            const titleEl = document.createElement('div');
            titleEl.className = 'gov-rule-title';
            titleEl.textContent = noteText;
            titleEl.title = fullTooltip;
            const subEl = document.createElement('div');
            subEl.className = 'gov-rule-sub mono';
            const subTxt = document.createElement('span');
            subTxt.className = 'gov-rule-sub-text';
            subTxt.textContent = item.pattern;
            subTxt.title = fullTooltip;
            subEl.append(subTxt);
            if (extras.length > 0) subEl.append(makeExtraBadge());
            identity.append(titleEl, subEl);
          } else {
            const titleEl = document.createElement('div');
            titleEl.className = 'gov-rule-title gov-rule-title--pattern';
            const patTxt = document.createElement('span');
            patTxt.className = 'gov-rule-sub-text';
            patTxt.textContent = item.pattern;
            patTxt.title = fullTooltip;
            titleEl.append(patTxt);
            if (extras.length > 0) titleEl.append(makeExtraBadge());
            identity.append(titleEl);
          }
          td.replaceChildren(identity);
        } else { td.className = 'gov-text'; td.textContent = item[id]; }
      }, { emptyText: isFiltered ? '没有符合筛选条件的规则' : '尚未添加永久规则，可从进程右键菜单快速创建。',
        onRowBind: (tr, item) => {
          tr.draggable = false;
          if (drag) tr.dataset.reorderable = 'true';
          else delete tr.dataset.reorderable;
          tr.dataset.ruleId = String(item.rule.id);
        } });
    ctrl.applyColWidths();
  }

  function renderGovLogs() {
    const ctrl = tables.govLogs;
    const query = govEl('govLogSearch').value.trim().toLowerCase();
    const category = { Always: 'Rule', KeepRunning: 'Rule', PerformanceMode: 'PowerPlan' };
    const ruleMetaById = new Map(
      ['Rule', 'Limiter', 'Watchdog'].flatMap(k => governanceRules(k).map(r => [
        String(r.id).toLowerCase(),
        { id: r.id, kind: k, pattern: r.pattern, note: String(r.note || '').trim(), title: fmtRuleTitle(r) }
      ]))
    );
    const formatDetail = row => {
      const detail = row.detail || '';
      const meta = row.ruleId ? ruleMetaById.get(String(row.ruleId).toLowerCase()) : null;
      const title = meta?.title || '';
      if (!title) return detail || '—';
      if (detail && detail.includes('→')) return detail;
      return detail ? `${title} · ${detail}` : title;
    };
    const fmtLogCat = raw => GOV_LOG_CAT_LABELS[raw] || raw || '—';
    const fmtLogAction = raw => GOV_LOG_ACTION_LABELS[raw] || GOV_ACTIONS[raw] || raw || '—';
    const fmtLogOutcome = raw => {
      const key = String(raw || '').toUpperCase();
      return GOV_LOG_OUTCOME_META[key] || [raw || '—', 'warn'];
    };
    const list = (state.governance?.actionLog || []).filter(row =>
      (!gov.logCategory || (category[row.category] || row.category) === gov.logCategory) &&
      (!query || [
        row.timeLabel, row.category, fmtLogCat(row.category), row.processName, row.pid,
        row.action, fmtLogAction(row.action), row.outcome, fmtLogOutcome(row.outcome)[0],
        formatDetail(row), row.ruleId
      ].join(' ').toLowerCase().includes(query)));
    const getters = Object.fromEntries(ctrl.getVisibleColumns().map(c => [c.id, r => r[c.id]]));
    getters.timeLabel = r => r.timestampMs;
    getters.detail = formatDetail;
    const sorted = sortItems(list, ctrl.sortBy, ctrl.sortDesc, getters);
    const LOG_INITIAL_LIMIT = 100;
    const rows = gov.logShowAll ? sorted : sorted.slice(0, LOG_INITIAL_LIMIT);
    const visColsKey = ctrl.getVisibleColumns().map(c => c.id).join(',');

    patchKeyedTableBody('govLogsBody', ctrl, rows, r => r.id, () => document.createElement('td'),
      (id, td, row, _idx, tr) => {
        if (tr._logSkippedSig) return;
        const value = id === 'processName' && row.pid ? row.processName + ' (' + row.pid + ')'
          : id === 'detail' ? formatDetail(row) : row[id];
        td.className = 'gov-text';
        if (id === 'category' || id === 'outcome') {
          const tag = document.createElement('span');
          if (id === 'category') {
            const label = fmtLogCat(value);
            tag.className = 'tag info inline-icon-badge';
            if (Icons) tag.append(Icons.createSvg(Icons.logCategoryIcon(value), { size: 12 }));
            tag.append(document.createTextNode(label));
            if (value && label !== value) tag.title = String(value);
          } else {
            const [label, tone] = fmtLogOutcome(value);
            tag.className = 'tag ' + tone;
            tag.textContent = label;
            if (value && label !== value) tag.title = String(value);
          }
          td.replaceChildren(tag);
        } else if (id === 'action') {
          const label = fmtLogAction(value);
          td.textContent = label;
          if (value && label !== value) td.title = String(value);
          else td.removeAttribute('title');
        } else if (id === 'detail' && row.ruleId) {
          const meta = ruleMetaById.get(String(row.ruleId).toLowerCase());
          const frag = document.createDocumentFragment();
          if (meta) {
            const link = document.createElement('button');
            link.type = 'button';
            link.className = 'gov-log-rule-link';
            link.textContent = meta.title;
            link.title = meta.note
              ? `定位到${GOV_NAMES[meta.kind]}「${meta.title}」（目标：${meta.pattern}）`
              : `定位到${GOV_NAMES[meta.kind]}「${meta.pattern}」`;
            link.onclick = () => jumpToGovRule(meta.id, meta.kind);
            frag.append(link);
            if (row.detail) {
              frag.append(document.createTextNode(' · ' + row.detail));
            }
          } else {
            if (row.detail) frag.append(document.createTextNode(row.detail + ' '));
            const delTag = document.createElement('span');
            delTag.className = 'gov-log-rule-deleted';
            delTag.textContent = '（规则已删除）';
            frag.append(delTag);
          }
          td.replaceChildren(frag);
        } else td.textContent = value || '—';
      }, {
        emptyText: '暂无符合条件的审计记录',
        onRowBind: (tr, row) => {
          tr.dataset.logId = String(row.id || '');
          const meta = row.ruleId ? ruleMetaById.get(String(row.ruleId).toLowerCase()) : null;
          const sig = `${visColsKey}|${row.id}|${row.timestampMs}|${row.category}|${row.processName}|${row.pid}|${row.action}|${row.outcome}|${row.detail || ''}|${row.ruleId || ''}|${meta?.title || ''}|${meta?.pattern || ''}`;
          if (gov.logCellSigs.get(tr) === sig) {
            tr._logSkippedSig = true;
          } else {
            tr._logSkippedSig = false;
            gov.logCellSigs.set(tr, sig);
          }
        }
      });

    const moreBtn = govEl('govLogMoreBtn');
    if (moreBtn) {
      if (sorted.length > LOG_INITIAL_LIMIT) {
        const rem = sorted.length - LOG_INITIAL_LIMIT;
        moreBtn.hidden = false;
        moreBtn.textContent = gov.logShowAll ? `收起至前 ${LOG_INITIAL_LIMIT} 条` : `显示其余 ${rem} 条（展开全部 ${sorted.length} 条）`;
      } else {
        moreBtn.hidden = true;
      }
    }
    const countSuffix = sorted.length > rows.length ? `（当前渲染前 ${rows.length} 条）` : '';
    setText('govLogCount', sorted.length + ' 条记录' + countSuffix + ' · 复制导出包含全部日志，不受筛选限制');
    ctrl.applyColWidths();
  }

  function openGovRuleRenameDialog(rule) {
    if (!rule || govReadOnlyReason()) return;
    if (rule.isQuarantined) {
      showToast('已隔离规则须先点击「编辑」修正后再修改名称', 'warn');
      return;
    }
    gov.renameDialog?.close();
    const dlg = document.createElement('dialog');
    dlg.className = 'lx-dialog';
    dlg.setAttribute('aria-label', '重命名规则');
    dlg.style.maxWidth = '420px';
    dlg.style.width = 'min(420px, calc(100vw - 32px))';
    dlg.innerHTML = `<form class="gov-rename-form" method="dialog">
      <div class="lx-dialog__head"><strong>重命名规则</strong></div>
      <div class="gov-note">匹配目标：<code>${esc(rule.pattern)}</code>（仅修改规则名称，不影响匹配逻辑；全站列表、遮蔽提示、检查器与日志均优先显示此名称）</div>
      <input type="text" class="lx-input" maxlength="80" placeholder="留空则显示匹配目标" aria-label="规则名称">
      <div class="gov-buttons" style="justify-content:flex-end;">
        <button type="button" class="tool-btn" data-rename-cancel>取消</button>
        <button type="submit" class="tool-btn primary" data-rename-save>保存名称</button>
      </div>
    </form>`;
    document.body.append(dlg);
    const input = dlg.querySelector('input');
    input.value = rule.note || '';
    const cleanup = () => { dlg.remove(); if (gov.renameDialog === dlg) gov.renameDialog = null; };
    dlg.addEventListener('close', cleanup);
    dlg.querySelector('[data-rename-cancel]').onclick = () => dlg.close();
    dlg.querySelector('form').onsubmit = async ev => {
      ev.preventDefault();
      const nextNote = input.value.trim().slice(0, 80);
      const updated = { ...rule, note: nextNote };
      delete updated.isQuarantined;
      delete updated.invalidReason;
      const saveBtn = dlg.querySelector('[data-rename-save]');
      saveBtn.disabled = true;
      const ok = await saveGovRule('Rule', updated, rule);
      saveBtn.disabled = false;
      if (ok) dlg.close();
    };
    gov.renameDialog = dlg;
    dlg.showModal();
    input.focus();
    input.select();
  }

  function initGovRuleContextMenu() {
    const body = govEl('govRulesBody');
    if (!body) return;
    body.addEventListener('contextmenu', event => {
      const tr = event.target.closest?.('tr[data-rule-id]');
      const rule = tr?._item?.rule;
      if (!rule) return;
      event.preventDefault();
      const ro = Boolean(govReadOnlyReason());
      const quarantined = Boolean(rule.isQuarantined || govLoadIssueMap().has(String(rule.id).toLowerCase()));
      const dragOk = govRuleDragEnabled();
      const order = governanceRules('Rule').map(r => r.id);
      const at = order.indexOf(rule.id);
      const OBS = window.CoreSpecGovObservation;
      const catchAll = Boolean(OBS?.isCatchAllRule?.(rule));
      const expanded = gov.expandedRuleIds.has(String(rule.id));

      const ruleTitle = fmtRuleTitle(rule);
      const items = [
        { info: true, label: (rule.note ? `${rule.note} · ` : '') + rule.pattern },
        {
          label: rule.enabled ? '停用规则' : '启用规则',
          disabled: ro || quarantined,
          onClick: () => saveGovRule('Rule', { ...rule, enabled: !rule.enabled }, rule)
        },
        { label: '编辑规则…', disabled: ro, onClick: () => openGovEditor('Rule', rule) },
        { label: '重命名规则…', disabled: ro || quarantined, onClick: () => openGovRuleRenameDialog(rule) },
        { separator: true },
        {
          label: '移至最顶部（最高优先级）',
          disabled: ro || !dragOk || at <= 0,
          onClick: () => confirmGovAction(tr, `将「${ruleTitle}」移至列表最顶部（优先级 #1）？`, '确认置顶', () => {
            const liveOrder = governanceRules('Rule').map(r => r.id);
            const cur = liveOrder.indexOf(rule.id);
            if (cur > 0) reorderGovRules(moveInOrder(liveOrder, cur, 0));
          })
        },
        {
          label: '移至最底部（最低优先级）',
          disabled: ro || !dragOk || at < 0 || at >= order.length - 1,
          onClick: () => confirmGovAction(tr, `将「${ruleTitle}」移至列表最底部？`, '确认置底', () => {
            const liveOrder = governanceRules('Rule').map(r => r.id);
            const cur = liveOrder.indexOf(rule.id);
            if (cur >= 0 && cur < liveOrder.length - 1) reorderGovRules(moveInOrder(liveOrder, cur, liveOrder.length - 1));
          })
        },
        {
          label: rule.forceScope ? '关闭强制启用' : '开启强制启用…',
          disabled: ro || quarantined || (!rule.forceScope && catchAll),
          onClick: () => {
            const apply = () => saveGovRule('Rule', { ...rule, forceScope: !rule.forceScope }, rule);
            if (rule.forceScope) apply();
            else confirmGovAction(tr, `对「${ruleTitle}」开启强制启用？将允许对匹配的其他用户/SYSTEM/其他会话进程执行全部永久规则动作（L3/关键进程/自身仍锁）。`, '确认强制启用', apply);
          }
        },
        { separator: true },
        {
          label: '复制为新规则…',
          disabled: ro,
          onClick: () => {
            const { id, pattern, isQuarantined, invalidReason, ...rest } = rule;
            openGovEditor('Rule', null, null, { ...rest, pattern: '', enabled: true });
          }
        },
        {
          label: expanded ? '收起命中实例' : '展开命中实例',
          onClick: () => toggleGovHitPanel('Rule', rule.id, govEl('govRulesScroll'), renderGovRules)
        },
        { label: '复制匹配表达式', onClick: () => copyTextWithToast(rule.pattern, '已复制匹配表达式') },
        { separator: true },
        {
          label: '删除规则…',
          disabled: ro,
          onClick: () => confirmGovAction(tr, `删除「${ruleTitle}」的永久规则？`, '确认删除', () => {
            if (!sameRule('Rule', rule)) return showToast('规则已变化，请重新选择', 'warn');
            govWrite('governance.deleteRule', { id: rule.id }, '规则已删除');
          })
        }
      ];
      Portal.openMenu({
        anchorRect: { left: event.clientX, top: event.clientY, right: event.clientX, bottom: event.clientY, width: 0, height: 0 },
        mode: 'cursor', offset: 4, triggerEl: tr, className: 'portal-menu gov-menu', items
      });
    });
  }

  function initGovLogContextMenu() {
    const body = govEl('govLogsBody');
    if (!body) return;
    body.addEventListener('contextmenu', async event => {
      const tr = event.target.closest?.('tr[data-log-id]');
      const row = tr?._item;
      if (!row) return;
      event.preventDefault();
      const x = event.clientX, y = event.clientY;
      const ro = Boolean(govReadOnlyReason());
      const procName = String(row.processName || '').trim();
      const pid = Number(row.pid || 0);
      const logTs = Number(row.timestampMs || 0);
      const RE = window.CoreSpecRuleEditor;

      let liveMatch = null;
      let reused = false;
      if (procName && pid > 0) {
        try {
          const reply = await Bridge.invoke('process.ruleTargets');
          const list = reply?.ok && Array.isArray(reply.data) ? reply.data : [];
          if (reply?.ok) gov.liveTargets = list;
          const candidate = list.find(p => Number(p.pid) === pid && String(p.name || '').toLowerCase() === procName.toLowerCase());
          if (candidate) {
            const ctMs = filetimeToUnixMs(candidate.createTime);
            // Mathematical PID-reuse guard: live instance must have existed at or before the log timestamp (+2s clock slack).
            if (ctMs != null && (!logTs || ctMs <= logTs + 2000)) {
              liveMatch = candidate;
            } else {
              reused = true;
            }
          }
        } catch { /* fall back to name-only options */ }
      }

      const items = [];
      if (procName) {
        items.push({ info: true, label: pid > 0 ? `${procName} · PID ${pid}` : procName });
        if (liveMatch) {
          items.push({
            label: '查看进程详情 / 调度',
            onClick: () => {
              if (state.activeView !== 'overview') switchView('overview');
              openProcessByPid(Number(liveMatch.pid), String(liveMatch.createTime), liveMatch.name, null, { tab: 'affinity' });
            }
          });
          items.push({
            label: '在总览中定位进程',
            onClick: () => {
              if (state.activeView !== 'overview') switchView('overview');
              openProcessByPid(Number(liveMatch.pid), String(liveMatch.createTime), liveMatch.name, null);
            }
          });
        } else {
          items.push({
            info: true,
            label: reused ? '原实例已退出（PID 已被同名新进程复用）' : '该实例已退出或当前未运行'
          });
        }

        const isProt = Boolean(RE?.isProtectedName?.(procName));
        const hasPath = Boolean(liveMatch?.exePath && window.CoreSpecGovObservation?.isLocalExePath?.(liveMatch.exePath));
        const rulePreset = hasPath
          ? { matchMode: 'path', pattern: liveMatch.exePath, enabled: true }
          : { matchMode: 'name', pattern: procName, enabled: true };
        items.push({ separator: true });
        items.push({
          label: hasPath ? '为此程序添加永久规则（按路径）…' : '为此程序添加永久规则（按名称）…',
          disabled: ro || isProt,
          onClick: () => openGovEditor('Rule', null, null, rulePreset)
        });
        items.push({
          label: '为此程序添加 CPU 限流…',
          disabled: ro || isProt,
          onClick: () => openGovEditor('Limiter', null, null, rulePreset)
        });
        items.push({
          label: '为此程序添加看门狗…',
          disabled: ro || isProt,
          onClick: () => openGovEditor('Watchdog', null, null, rulePreset)
        });
      }

      if (row.ruleId) {
        for (const k of ['Rule', 'Limiter', 'Watchdog']) {
          const hit = governanceRules(k).find(r => String(r.id).toLowerCase() === String(row.ruleId).toLowerCase());
          if (hit) {
            items.push({ separator: true });
            items.push({ label: `定位关联规则「${fmtRuleTitle(hit)}」`, onClick: () => jumpToGovRule(hit.id, k) });
            break;
          }
        }
      }

      items.push({ separator: true });
      if (procName) items.push({ label: '复制进程名', onClick: () => copyTextWithToast(procName, '已复制进程名') });
      items.push({ label: '复制详情', onClick: () => copyTextWithToast(`${row.timeLabel || ''} ${procName}${pid ? ` (${pid})` : ''} ${row.action || ''} ${row.outcome || ''} ${row.detail || ''}`.trim(), '已复制日志详情') });

      Portal.openMenu({
        anchorRect: { left: x, top: y, right: x, bottom: y, width: 0, height: 0 },
        mode: 'cursor', offset: 4, triggerEl: tr, className: 'portal-menu gov-menu', items
      });
    });
  }

  function normPresetKey(mode, pattern) {
    const m = String(mode || 'name').trim().toLowerCase();
    const p = String(pattern || '').trim();
    if (m === 'path_glob') return `${m}|${(window.CoreSpecGovObservation?.normalizePatternForPathGlob?.(p) || p.replace(/\\/g, '/').replace(/\/+/g, '/')).toLowerCase()}`;
    if (m === 'dir') return `${m}|${p.replace(/\//g, '\\').replace(/\\+$/, '').toLowerCase() || p.toLowerCase()}`;
    return `${m}|${p.toLowerCase()}`;
  }

  function computeRecommendedPresets() {
    const topo = getNormalizedTopology();
    const mapped = Boolean(window.CoreSpecCorePicker?.selectionSupport?.(state.topology, topo)?.mapped);
    const pCores = topo.filter(c => c.cluster === 'P');
    const eCores = topo.filter(c => c.cluster === 'E');
    const isHybrid = mapped && pCores.length > 0 && eCores.length > 0;

    function clusterAffinity(list, modeFallback) {
      if (!isHybrid || !list.length) return { empty: true };
      const groups = [...new Set(list.map(c => c.group))];
      if (groups.length === 1 && list.every(c => c.logicalProcessorIndex < 64)) {
        const mask = list.reduce((m, c) => m | (1n << BigInt(c.logicalProcessorIndex)), 0n);
        return { cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [], affinityMask: '0x' + mask.toString(16), affinityGroup: groups[0], label: `${modeFallback === 'p_cores' ? 'P 核' : 'E 核'}硬亲和 (0x${mask.toString(16).toUpperCase()})` };
      }
      return { cpuSetMode: modeFallback, cpuSetIds: [], cpuSetIndices: [], affinityMask: null, affinityGroup: null, label: `CPU Sets ${modeFallback === 'p_cores' ? '仅 P 核' : '仅 E 核'}（跨组自适应）` };
    }

    const singleECore = (() => {
      if (!isHybrid || !eCores.length) return null;
      const last = eCores[eCores.length - 1];
      if (last.logicalProcessorIndex >= 64) return null;
      const mask = 1n << BigInt(last.logicalProcessorIndex);
      return { cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [], affinityMask: '0x' + mask.toString(16), affinityGroup: last.group, label: `单 E 核 (L${last.logicalProcessorIndex}${last.group ? ' G' + last.group : ''} · 0x${mask.toString(16).toUpperCase()})` };
    })();

    const pAff = clusterAffinity(pCores, 'p_cores');
    const eAff = clusterAffinity(eCores, 'e_cores');

    const base = {
      cpuPriority: null, ioPriority: null, memoryPriority: null, gpuPriority: null,
      priorityBoostDisabled: null, ecoMode: null, affinityMask: null, affinityGroup: null,
      cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [], excludeFromProBalance: false,
      performanceMode: false, disallowed: false, keepRunning: false, keepRunningPath: '',
      maxInstances: null, instanceBalance: false, recalibrateAffinity: null,
      forceScope: false, enabled: true, note: ''
    };

    const existingKeys = new Set(governanceRules('Rule').map(r => normPresetKey(r.matchMode, r.pattern)));
    const defs = [
      {
        key: 'win-exclude', placement: 'top', title: 'Windows 系统目录排除',
        desc: '命中 C:\\Windows 时直接放行不调整（置顶白名单，避免被底部兜底规则影响）',
        rule: { ...base, matchMode: 'dir', pattern: 'C:\\Windows', recalibrateAffinity: false, note: '系统排除' },
        requiresHybrid: false
      },
      {
        key: 'gameinput', placement: 'normal', title: 'Microsoft GameInput 后台限效',
        desc: eAff.empty ? '效率模式开启（非大小核 CPU，不自动绑核）' : `效率模式开启 + ${eAff.label}`,
        rule: { ...base, matchMode: 'dir', pattern: 'C:\\Program Files\\Microsoft GameInput', ecoMode: true, ...(eAff.empty ? {} : { cpuSetMode: eAff.cpuSetMode, affinityMask: eAff.affinityMask, affinityGroup: eAff.affinityGroup }), note: 'GameInput 后台' },
        requiresHybrid: false
      },
      {
        key: 'wegame', placement: 'normal', title: 'WeGame 平台后台限效',
        desc: eAff.empty ? '优先级低于正常 + 效率模式开启（非大小核 CPU，不自动绑核）' : `优先级低于正常 + 效率模式开启 + ${eAff.label}`,
        rule: { ...base, matchMode: 'wildcard', pattern: 'wegame*', cpuPriority: 'below_normal', ecoMode: true, ...(eAff.empty ? {} : { cpuSetMode: eAff.cpuSetMode, affinityMask: eAff.affinityMask, affinityGroup: eAff.affinityGroup }), note: 'WeGame 后台' },
        requiresHybrid: false
      },
      {
        key: 'steam-games', placement: 'normal', title: 'Steam 通用游戏目录',
        desc: pAff.empty ? '仅适用于大小核异构 CPU（自动绑定 P 核）' : `参照 game* 规则，匹配 /steamapps/common/ → ${pAff.label}`,
        rule: { ...base, matchMode: 'path_glob', pattern: '/steamapps/common/', ...(pAff.empty ? {} : { cpuSetMode: pAff.cpuSetMode, affinityMask: pAff.affinityMask, affinityGroup: pAff.affinityGroup }), note: 'Steam 游戏' },
        requiresHybrid: true
      },
      {
        key: 'sguard', placement: 'normal', title: 'AntiCheatExpert SGuard 极低干扰',
        desc: `空闲优先级 + I/O 0 + 内存 1 + GPU 0 + 禁动态提升 + 效率模式${singleECore ? ' + ' + singleECore.label : ''}（若属系统账户，添加后可按需以管理员开启强制启用）`,
        rule: { ...base, matchMode: 'path_glob', pattern: '/AntiCheatExpert/SGuard/', cpuPriority: 'idle', ioPriority: 0, memoryPriority: 1, gpuPriority: 0, priorityBoostDisabled: true, ecoMode: true, recalibrateAffinity: false, ...(singleECore ? { affinityMask: singleECore.affinityMask, affinityGroup: singleECore.affinityGroup } : {}), note: 'sGuard禁用' },
        requiresHybrid: false
      },
      {
        key: 'catchall-e', placement: 'bottom', title: '其余后台程序默认兜底',
        desc: eAff.empty ? '仅适用于大小核异构 CPU（默认将未匹配进程放入 E 核）' : `置于规则列表最底部，将未匹配进程默认导向 ${eAff.label}`,
        rule: { ...base, matchMode: 'wildcard', pattern: '*', ...(eAff.empty ? {} : { cpuSetMode: eAff.cpuSetMode, affinityMask: eAff.affinityMask, affinityGroup: eAff.affinityGroup }), note: '后台兜底' },
        requiresHybrid: true
      }
    ];

    return defs.map(d => {
      const exists = existingKeys.has(normPresetKey(d.rule.matchMode, d.rule.pattern));
      const disabledReason = exists ? '已存在同目标规则' : (d.requiresHybrid && !isHybrid ? (mapped ? '仅适用于大小核异构 CPU' : 'CPU 拓扑未完整映射') : '');
      return { ...d, exists, disabledReason };
    });
  }

  function openGovPresetsDialog() {
    if (govReadOnlyReason()) return showToast('当前配置处于只读保护状态，无法添加规则', 'warn');
    gov.presetsDialog?.close();
    const presets = computeRecommendedPresets();
    const dlg = document.createElement('dialog');
    dlg.className = 'lx-dialog';
    dlg.setAttribute('aria-label', '推荐规则库');
    dlg.style.maxWidth = '680px';
    dlg.style.width = 'min(680px, calc(100vw - 32px))';

    const head = document.createElement('div');
    head.className = 'lx-dialog__head';
    head.innerHTML = '<strong>推荐规则库</strong><div class="gov-note">根据当前 CPU 拓扑动态生成，不硬编码核掩码；批量加入将单次原子保存（系统排除置顶、* 兜底置底）。</div>';

    const listEl = document.createElement('div');
    listEl.className = 'gov-preset-list';
    const checkboxes = new Map();
    for (const p of presets) {
      const item = document.createElement('div');
      item.className = 'gov-preset-item';
      item.dataset.disabled = String(Boolean(p.disabledReason));
      const cb = document.createElement('input');
      cb.type = 'checkbox';
      cb.disabled = Boolean(p.disabledReason);
      cb.checked = !p.disabledReason;
      cb.setAttribute('aria-label', `选择推荐规则 ${p.title}`);
      checkboxes.set(p.key, cb);

      const meta = document.createElement('div');
      meta.className = 'gov-preset-meta';
      const title = document.createElement('div');
      title.className = 'gov-preset-title';
      title.append(document.createTextNode(p.title));
      const code = document.createElement('code');
      code.textContent = p.rule.pattern;
      title.append(code);
      if (p.disabledReason) {
        const tag = document.createElement('span');
        tag.className = 'tag ' + (p.exists ? 'ok' : 'warn');
        tag.textContent = p.disabledReason;
        title.append(tag);
      }
      const desc = document.createElement('div');
      desc.className = 'gov-preset-desc';
      desc.textContent = p.desc;
      meta.append(title, desc);

      const acts = document.createElement('div');
      acts.className = 'gov-preset-actions';
      const editBtn = document.createElement('button');
      editBtn.type = 'button';
      editBtn.className = 'tool-btn';
      editBtn.textContent = '编辑后加入';
      editBtn.disabled = p.requiresHybrid && Boolean(p.disabledReason) && !p.exists;
      editBtn.onclick = () => {
        dlg.close();
        openGovEditor('Rule', null, null, { ...p.rule, id: newGovRuleId() });
      };
      acts.append(editBtn);

      item.append(cb, meta, acts);
      listEl.append(item);
    }

    const foot = document.createElement('div');
    foot.className = 'gov-buttons';
    foot.style.justifyContent = 'flex-end';
    foot.style.alignItems = 'center';
    foot.style.marginTop = '12px';
    const inlineStatus = document.createElement('span');
    inlineStatus.className = 'gov-note';
    inlineStatus.style.marginRight = 'auto';
    inlineStatus.setAttribute('role', 'status');
    const renderDefaultFoot = () => {
      inlineStatus.textContent = '';
      const cancelBtn = document.createElement('button');
      cancelBtn.type = 'button';
      cancelBtn.className = 'tool-btn';
      cancelBtn.textContent = '关闭';
      cancelBtn.onclick = () => dlg.close();
      const applyBtn = document.createElement('button');
      applyBtn.type = 'button';
      applyBtn.className = 'tool-btn primary';
      applyBtn.textContent = '加入所选规则';
      applyBtn.onclick = () => {
        const selected = presets.filter(p => checkboxes.get(p.key)?.checked && !p.disabledReason);
        if (!selected.length) {
          inlineStatus.textContent = '请至少勾选一条未添加的推荐规则';
          return;
        }
        // In-dialog two-step confirmation so controls stay inside showModal() Top Layer (never behind ::backdrop / inert).
        inlineStatus.textContent = `确认合并写入 ${selected.length} 条推荐规则？（仅产生 1 份快照）`;
        const backBtn = document.createElement('button');
        backBtn.type = 'button';
        backBtn.className = 'tool-btn';
        backBtn.textContent = '取消';
        backBtn.onclick = renderDefaultFoot;
        const confirmBtn = document.createElement('button');
        confirmBtn.type = 'button';
        confirmBtn.className = 'tool-btn primary';
        confirmBtn.textContent = '确认加入';
        confirmBtn.onclick = async () => {
          const OBS = window.CoreSpecGovObservation;
          const current = governanceRules('Rule').map(r => ({ ...r }));
          const topAdds = selected.filter(p => p.placement === 'top').map(p => ({ ...p.rule, id: newGovRuleId() }));
          const normalAdds = selected.filter(p => p.placement === 'normal').map(p => ({ ...p.rule, id: newGovRuleId() }));
          const bottomAdds = selected.filter(p => p.placement === 'bottom').map(p => ({ ...p.rule, id: newGovRuleId() }));
          let insertAt = current.length;
          while (insertAt > 0 && OBS?.isCatchAllRule?.(current[insertAt - 1])) insertAt--;
          const merged = [
            ...topAdds,
            ...current.slice(0, insertAt),
            ...normalAdds,
            ...current.slice(insertAt),
            ...bottomAdds
          ];
          confirmBtn.disabled = true;
          backBtn.disabled = true;
          const ok = await govWrite('governance.saveConfig', { rules: merged }, `已加入 ${selected.length} 条推荐规则`);
          if (ok) {
            dlg.close();
          } else {
            confirmBtn.disabled = false;
            backBtn.disabled = false;
            inlineStatus.textContent = '保存失败，请查看主界面提示或重试';
          }
        };
        foot.replaceChildren(inlineStatus, backBtn, confirmBtn);
        confirmBtn.focus();
      };
      foot.replaceChildren(inlineStatus, cancelBtn, applyBtn);
    };
    renderDefaultFoot();

    dlg.append(head, listEl, foot);
    dlg.addEventListener('close', () => { dlg.remove(); if (gov.presetsDialog === dlg) gov.presetsDialog = null; });
    document.body.append(dlg);
    gov.presetsDialog = dlg;
    dlg.showModal();
  }

  function initGovernance() {
    function table(id, columns, render) {
      tables[id] = new DataTableController({
        tableId: id, tableEl: govEl(id + 'Table'), scrollEl: govEl(id + 'Scroll'),
        columns: columns.map(([key, label, defaultWidth, minWidth, growTo]) => ({
          id: key, label, defaultWidth, minWidth, growTo, sortable: key !== 'actions', locked: key === 'actions',
          defaultSortDesc: key === 'timeLabel'
        })),
        defaultSortDesc: id === 'govLogs', onSortChange: render, onLayoutChange: render, onPersist: persistTablePref
      });
    }
    table('govRules', [['rank', '优先级', 92, 76], ['pattern', '规则名称 / 目标', 240, 140, [400, 610]], ['mode', '匹配方式', 106, 86],
      ['summary', '规则内容', 350, 166, [480, 620]], ['actions', '管理', 280, 256]], renderGovRules);
    table('govLogs', [['timeLabel', '时间', 116, 86], ['category', '类别', 142, 102],
      ['processName', '目标进程', 164, 98, [220, 328]], ['action', '动作', 158, 88],
      ['outcome', '结果', 132, 92], ['detail', '详情', 232, 120, [410, 552]]], renderGovLogs);
    gov.master = new window.LixingComponents.Switch(govEl('govMaster'), { onChange: setGovMaster });
    gov.recalibrate = new window.LixingComponents.Switch(govEl('govRecalibrate'), { onChange: setGovRecalibrate });
    const masterTip = window.CoreSpecInfoTips?.create('gov.master');
    if (masterTip) govEl('govMaster').after(masterTip);
    window.CoreSpecInfoTips?.attach(govEl('govRecalibrateRow'), 'gov.recalibrate');
    window.CoreSpecInfoTips?.attach(govEl('govRulePriorityTip'), 'gov.rulePriority');
    const adminNoteEl = govEl('govAdminNote');
    if (adminNoteEl) {
      const toggleAdminNote = () => animateHeightFold(adminNoteEl, () => adminNoteEl.classList.toggle('is-expanded'));
      adminNoteEl.addEventListener('click', toggleAdminNote);
      adminNoteEl.addEventListener('keydown', e => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          toggleAdminNote();
        }
      });
    }

    // Permanent rules multi-dimensional filters (C20 + C12)
    const hitSegEl = govEl('govRuleHitSeg');
    if (hitSegEl && window.LixingComponents?.Segments) {
      hitSegEl.replaceChildren(...[['all', '全部'], ['hit', '当前命中'], ['miss', '未命中'], ['issue', '遮蔽/异常']].map(([v, l]) => {
        const b = document.createElement('button');
        b.type = 'button'; b.dataset.segment = v; b.textContent = l;
        return b;
      }));
      gov.ruleFilterCtrls.hit = new window.LixingComponents.Segments(hitSegEl, {
        label: '命中态筛选', value: 'all', activation: 'manual',
        onChange: value => { gov.savedHiddenNotice = null; gov.ruleFilters.hit = value || 'all'; renderGovRules(); }
      });
    }
    if (govEl('govRuleModeFilter') && window.LixingComponents?.Select) {
      gov.ruleFilterCtrls.mode = new window.LixingComponents.Select(govEl('govRuleModeFilter'), {
        label: '匹配方式筛选', value: '',
        options: [
          { value: '', label: '全部匹配方式' },
          { value: 'path', label: '完整路径' },
          { value: 'dir', label: '目录' },
          { value: 'path_glob', label: '部分路径' },
          { value: 'regex', label: '路径正则' },
          { value: 'name', label: '进程名' },
          { value: 'wildcard', label: '通配符' }
        ],
        onChange: value => { gov.savedHiddenNotice = null; gov.ruleFilters.mode = value || ''; renderGovRules(); }
      });
    }
    if (govEl('govRuleStateFilter') && window.LixingComponents?.Select) {
      gov.ruleFilterCtrls.state = new window.LixingComponents.Select(govEl('govRuleStateFilter'), {
        label: '启用态筛选', value: '',
        options: [
          { value: '', label: '全部状态' },
          { value: 'enabled', label: '仅已启用' },
          { value: 'disabled', label: '仅已停用' },
          { value: 'quarantined', label: '仅已隔离' }
        ],
        onChange: value => { gov.savedHiddenNotice = null; gov.ruleFilters.state = value || ''; renderGovRules(); }
      });
    }

    // Automation page search + state quick filter
    const autoSegEl = govEl('govAutoFilterSeg');
    if (autoSegEl && window.LixingComponents?.Segments) {
      autoSegEl.replaceChildren(...[['all', '全部'], ['hit', '当前命中'], ['disabled', '已停用']].map(([v, l]) => {
        const b = document.createElement('button');
        b.type = 'button'; b.dataset.segment = v; b.textContent = l;
        return b;
      }));
      gov.autoFilterCtrls.state = new window.LixingComponents.Segments(autoSegEl, {
        label: '限流与看门狗筛选', value: 'all', activation: 'manual',
        onChange: value => { gov.autoFilters.state = value || 'all'; renderAutomation(); }
      });
    }
    if (govEl('govAutoSearch')) {
      govEl('govAutoSearch').oninput = () => {
        gov.autoFilters.query = govEl('govAutoSearch').value;
        renderAutomation();
      };
    }

    govEl('govBackupsBtn')?.addEventListener('click', event => openGovBackupsDialog(event.currentTarget));

    new window.LixingComponents.Select(govEl('govCategory'), {
      label: '日志类别', value: '',
      options: ['', 'ProBalance', 'Rule', 'CpuLimiter', 'Watchdog', 'SmartTrim', 'PowerPlan', 'Manual', 'Conflict', 'Config']
        .map(value => ({ value, label: value ? (GOV_LOG_CAT_LABELS[value] || value) : '全部' })),
      onChange: value => { gov.logCategory = value; renderGovLogs(); }
    });
    const govTabEl = govEl('govSubTabSeg');
    if (govTabEl && window.LixingComponents?.Tabs) {
      tabCtrls.gov = new window.LixingComponents.Tabs(govTabEl, {
        label: '智能治理子视图', value: 'gov-tab-' + state.govSubTab, activation: 'automatic',
        onChange: val => setGovSubTab(String(val || '').replace(/^gov-tab-/, ''))
      });
    } else {
      document.querySelectorAll('[data-gov-tab]').forEach(btn => {
        btn.onclick = () => setGovSubTab(btn.dataset.govTab);
      });
    }
    document.querySelectorAll('[data-new-rule]').forEach(btn => {
      btn.onclick = () => openGovEditor(btn.dataset.newRule);
    });
    govEl('govRuleSearch').oninput = () => { gov.savedHiddenNotice = null; renderGovRules(); };
    govEl('govPresetsBtn')?.addEventListener('click', openGovPresetsDialog);
    initGovRuleDrag();
    initGovRuleContextMenu();
    initGovLogContextMenu();
    govEl('govLogMoreBtn')?.addEventListener('click', () => {
      gov.logShowAll = !gov.logShowAll;
      renderGovLogs();
    });
    govEl('govLogSearch').oninput = () => { gov.logShowAll = false; renderGovLogs(); };
    govEl('govRefresh').onclick = () => govRead('governance.getActionLog', { limit: 500 });
    govEl('govCopy').onclick = async () => {
      const res = await Bridge.invoke('governance.exportActionLog');
      if (res.ok && res.data) copyTextWithToast(res.data, '已复制全部审计日志');
      else showToast(res.ok ? '没有可导出的记录' : res.message, 'warn');
    };
    govEl('govClear').onclick = event => confirmGovAction(event.currentTarget, '清空所有类别的动作审计日志？', '确认清空',
      () => govWrite('governance.clearActionLog', {}, '日志已清空'));
    Bridge.on('governance.changed', msg => acceptGovernance(msg.data));
    Bridge.on('governance.observationChanged', msg => acceptGovObservation(msg.data));
    const flushDeferredObs = () => {
      if (!gov.deferredObsTab || document.querySelector('.portal-menu.gov-menu')) return;
      const tab = gov.deferredObsTab;
      gov.deferredObsTab = null;
      if (state.activeView !== 'governance' || gov.editor?.tab === tab) return;
      if (tab === 'rules' && state.govSubTab === 'rules') withPreservedGovFocusAndScroll(govEl('govRulesScroll'), renderGovRules);
      else if (tab === 'automation' && state.govSubTab === 'automation') withPreservedGovFocusAndScroll(govEl('gov-automation'), renderAutomation);
    };
    document.addEventListener('click', () => setTimeout(flushDeferredObs, 0), true);
    document.addEventListener('keyup', e => { if (e.key === 'Escape') setTimeout(flushDeferredObs, 0); }, true);
  }

  function detailLock(d) {
    if (d?.readReason && d.readReason !== 'ok') return reasonText(d.readReason);
    if (d?.isSelfOrOwned) return '自身进程受保护';
    if (d?.isWindowsProtected) return 'Windows 保护的进程';
    if (d?.isCritical || d?.riskLevel === 'L3') return '系统关键进程受保护';
    if (d?.readReason === 'ok' && d.isCritical == null)
      return '无法确认关键进程状态 · ' + reasonText(d.readFailures?.isCritical);
    return '';
  }

  function procGuard(p, d) {
    if (govReplay()) return '回放只读';
    if (p.key === state.selectedKey && p.rowState === 'grace_exited' && state.terminatedKeys.has(p.key)) {
      return (inspectionIssue === 'pid_reused' ? '原进程已退出，PID 已复用' : '进程已退出') + ' · 仅保留最后读数';
    }
    if (p.rowState === 'grace_exited' || d?.readReason === 'exited' || d?.commandLineDenyReason === 'exited' || state.terminatedKeys.has(p.key)) return '进程已退出';
    const evidence = protectionDetail(p, d);
    const protection = window.CoreSpecRuleEditor.instanceProtection(p, evidence);
    if (protection === 'self') return '自身进程受保护';
    if (protection === 'windows') return 'Windows 保护的进程';
    if (protection) return 'L3 核心进程受保护';
    if (p.projectionPending) return '尚未核实进程实例';
    const name = inspectedName(p, d);
    if (name && p.name && name.toLowerCase() !== p.name.toLowerCase() &&
        [p.name, name].some(n => window.CoreSpecRuleEditor.isProtectedName(n, true)))
      return '采样与检查的进程名称不一致，请刷新核实';
    if (p.key === state.selectedKey && readOnlyOrigin &&
        !window.CoreSpecRuleEditor.verifiedInstance(p, evidence)) return '此实例仅供查看';
    if (p.key === state.selectedKey && inspectionLock) return inspectionLock;
    if (!instanceTime(p.createTime)) return '进程身份不可用';
    return detailLock(d);
  }

  function saveInstanceRule(p, patch) {
    const guard = procGuard(p, state.selectedKey === p.key ? state.selectedDetail : null);
    if (guard) return showToast(guard, 'warn');
    if (window.CoreSpecRuleEditor.isProtectedName(p.name)) return showToast('该名称受保护，不能保存永久规则。', 'warn');
    const matches = governanceRules('Rule').filter(r => r.matchMode === 'name' && r.pattern.toLowerCase() === p.name.toLowerCase());
    if (matches.length > 1 || matches.some(r => !r.enabled || r.disallowed || (r.keepRunning && patch.disallowed)))
      return showToast('存在重复、禁用或冲突规则，请前往规则管理编辑', 'warn');
    const [old] = matches;
    return saveGovRule('Rule', { enabled: true, ...old, ...patch, pattern: old?.pattern || p.name, matchMode: 'name' }, old);
  }

  function ruleCreationEligibility(p, d = null, procObs = null) {
    if (govReplay()) return { allowed: false, kind: 'replay', recommendForceScope: false, needsAdminHint: false, reason: '回放模式仅支持只读查看' };
    if (!p || !Number.isInteger(p.pid) || p.pid <= 0 || !instanceTime(p.createTime)) {
      return { allowed: false, kind: 'invalid', recommendForceScope: false, needsAdminHint: false, reason: '进程身份未核实，无法创建规则' };
    }
    if (p.rowState === 'grace_exited' || d?.readReason === 'exited' || d?.commandLineDenyReason === 'exited' || state.terminatedKeys.has(p.key)) {
      return { allowed: false, kind: 'exited', recommendForceScope: false, needsAdminHint: false, reason: '进程已退出，无法创建规则' };
    }
    const RE = window.CoreSpecRuleEditor;
    const OBS = window.CoreSpecGovObservation;
    const evidence = protectionDetail(p, d);
    const entries = Array.isArray(procObs?.entries) ? procObs.entries : [];
    const inspName = inspectedName(p, d);

    // Tier 0 & Tier 1: Hard locks & Windows kernel PPL (aligned with procGuard + RE.instanceProtection)
    if (p.pid <= 4) {
      return { allowed: false, kind: 'hard_lock', recommendForceScope: false, needsAdminHint: false, reason: '系统内核进程（PID ≤ 4）· 永久锁定，无法建规' };
    }
    const protection = RE?.instanceProtection?.(p, evidence);
    if (protection === 'self' || p.isSelfOrOwned || evidence?.isSelfOrOwned || entries.some(e => e.scopeCode === OBS?.SCOPE_CODES?.SELF)) {
      return { allowed: false, kind: 'hard_lock', recommendForceScope: false, needsAdminHint: false, reason: '核鉴自身及内嵌界面进程（防界面死锁 · 永久锁定）' };
    }
    if (protection === 'windows' || evidence?.isWindowsProtected === true) {
      return { allowed: false, kind: 'windows_ppl', recommendForceScope: false, needsAdminHint: false, reason: '受 Windows 内核保护 (PPL)，常规与强制规则均无法写入' };
    }
    if (p.isCritical || evidence?.isCritical || entries.some(e => e.scopeCode === OBS?.SCOPE_CODES?.CRITICAL)) {
      return { allowed: false, kind: 'hard_lock', recommendForceScope: false, needsAdminHint: false, reason: '系统关键进程 · 永久锁定，无法建规' };
    }
    if (protection || p.riskLevel === 'L3' || evidence?.riskLevel === 'L3') {
      return { allowed: false, kind: 'hard_lock', recommendForceScope: false, needsAdminHint: false, reason: 'L3 核心进程 · 永久锁定，无法建规' };
    }
    if (RE?.isProtectedName?.(p.name) || (inspName && RE?.isProtectedName?.(inspName)) || entries.some(e => e.scopeCode === OBS?.SCOPE_CODES?.PROTECTED)) {
      return { allowed: false, kind: 'hard_lock', recommendForceScope: false, needsAdminHint: false, reason: '系统核心保护进程 · 永久锁定，无法建规' };
    }

    // Identity & ownership verification guards (Fail-Closed: never offer rule creation on unverified/mismatched placeholders)
    if (p.projectionPending) {
      return { allowed: false, kind: 'unverified', recommendForceScope: false, needsAdminHint: false, reason: '尚未核实进程实例，无法创建规则' };
    }
    if (inspName && p.name && inspName.toLowerCase() !== p.name.toLowerCase() &&
        [p.name, inspName].some(n => RE?.isProtectedName?.(n, true))) {
      return { allowed: false, kind: 'unverified', recommendForceScope: false, needsAdminHint: false, reason: '采样与检查的进程名称不一致，请刷新核实' };
    }
    if (p.key === state.selectedKey && readOnlyOrigin && !RE?.verifiedInstance?.(p, evidence)) {
      return { allowed: false, kind: 'unverified', recommendForceScope: false, needsAdminHint: false, reason: '此实例仅供查看，无法创建规则' };
    }
    if (p.key === state.selectedKey && (inspectionIssue === 'pid_reused' || inspectionIssue === 'detail_mismatch')) {
      return { allowed: false, kind: 'unverified', recommendForceScope: false, needsAdminHint: false, reason: reasonText(inspectionIssue) };
    }
    if (d?.readReason === 'ok' && d.isCritical == null) {
      return { allowed: false, kind: 'unverified', recommendForceScope: false, needsAdminHint: false, reason: '无法确认关键进程状态 · ' + reasonText(d.readFailures?.isCritical) };
    }
    const effectiveName = String(inspName || p.name || '').trim();
    if (!effectiveName && !RE?.isLocalExePath?.(d?.exePath || p.exePath)) {
      return { allowed: false, kind: 'unverified', recommendForceScope: false, needsAdminHint: false, reason: '缺少可核实的进程名称或路径，无法创建规则' };
    }

    // Tier 2: Cross-scope / un-elevated access_denied (supports ForceScope pre-fill with honest elevation hint)
    const procSid = typeof d?.sessionId === 'number' ? d.sessionId : (typeof p.sessionId === 'number' ? p.sessionId : null);
    const crossSession = procSid != null && typeof state.selfSessionId === 'number' && procSid !== state.selfSessionId;
    const hasForceableScope = entries.some(e =>
      e.status === 'skipped_scope' && (
        OBS?.FORCEABLE_SCOPES?.has?.(e.scopeCode) ||
        e.scopeCode === OBS?.SCOPE_CODES?.NEEDS_ADMIN
      )
    );
    const unElevatedDenied = !state.isElevated && d?.readReason === 'access_denied';
    const crossCandidate = d?.isCrossScopeCandidate === true;

    if (crossSession || hasForceableScope || unElevatedDenied || crossCandidate) {
      const reasons = [];
      if (crossSession) reasons.push(`跨会话进程（Session ${procSid}）`);
      else if (crossCandidate) reasons.push('跨账户/系统边界进程');
      if (unElevatedDenied) reasons.push('当前未提权无法直接读取');
      else if (hasForceableScope) reasons.push('当前受作用域边界限制');
      return {
        allowed: true,
        kind: 'forceable',
        recommendForceScope: true,
        needsAdminHint: !state.isElevated,
        reason: reasons.join(' · ')
      };
    }

    // Tier 3: Ordinary manageable process
    return { allowed: true, kind: 'normal', recommendForceScope: false, needsAdminHint: false, reason: '' };
  }

  function ruleDestination(kind, p, extraPreset = null) {
    const detail = state.selectedDetail;
    const ct = typeof p?.createTime === 'string' && /^[1-9]\d*$/.test(p.createTime) ? p.createTime : '';
    const paths = [p?.exePath];
    if (ct && detail?.pid === p.pid && detail.createTime === ct) paths.push(detail.exePath);
    const resolvedPath = paths.find(window.CoreSpecRuleEditor.isLocalExePath) || '';
    const forceFallbackToName = Boolean(extraPreset?.forceScope && !resolvedPath && !state.isElevated && p?.name);
    const source = kind && p && !forceFallbackToName ? {
      pid: p.pid, createTime: ct, name: p.name,
      exePath: resolvedPath
    } : null;
    let preset = extraPreset ? { ...extraPreset } : null;
    if (forceFallbackToName) {
      preset = {
        matchMode: 'name',
        pattern: p.name,
        ...(preset || {})
      };
      const extraNote = '当前未提权无法读取路径，已按同名预填，保存后需以管理员身份运行核鉴生效';
      preset.forceScopeReason = preset.forceScopeReason ? `${preset.forceScopeReason}；${extraNote}` : extraNote;
    }
    if (state.selectedKey) closeInspectorDrawer(false);
    switchView('governance');
    if (kind) openGovEditor(kind, null, source, preset);
    else setGovSubTab('rules');
  }

  function clusterHardMask(cluster) {
    const cores = getNormalizedTopology().filter(c => c.cluster === cluster && c.logicalProcessorIndex < 64);
    const groups = [...new Set(cores.map(c => c.group))];
    if (!cores.length || groups.length !== 1) return null;
    const mask = cores.reduce((m, c) => m | (1n << BigInt(c.logicalProcessorIndex)), 0n);
    return mask > 0n ? { affinityMask: '0x' + mask.toString(16).toUpperCase(), affinityGroup: groups[0] } : null;
  }

  function clusterIndices(cluster) {
    return getNormalizedTopology().filter(c => c.cluster === cluster).map(c => c.logicalIndex);
  }

  function procMenu(e, tr, p) {
    const detail = sameProcess(p, state.selectedDetail) ? state.selectedDetail : null;
    const guard = procGuard(p, detail);
    const procObs = gov.obsStore?.getProcessObservation?.(p.pid, p.createTime) || null;
    const elig = ruleCreationEligibility(p, detail, procObs);
    const permanentBlocked = !elig.allowed;
    const blocked = Boolean(guard);
    const anchorRect = { left: e.clientX, top: e.clientY, right: e.clientX, bottom: e.clientY, width: 0, height: 0 };
    function open(items) {
      const menu = Portal.openMenu({ anchorRect, mode: 'cursor', offset: 4, triggerEl: tr, className: 'portal-menu gov-menu', items });
      if (menu) {
        menu._actionOwner = p;
        syncActionButtons();
      }
      // The generic portal skips off-screen or removed triggers. Only an
      // explicit Escape may bring this instance back or return to search.
      menu?.addEventListener('keydown', e => {
        if (e.key !== 'Escape' || !e.defaultPrevented || Portal.hasOpenPopup()) return;
        const focused = document.activeElement;
        if (focused === tr || focused === document.body || menu.contains(focused)) restoreProcessRow(tr);
      });
      menu?.querySelector('button:not(:disabled)')?.focus({ preventScroll: true });
    }
    const item = (label, onClick, disabled = blocked) => ({ label, onClick, disabled });
    const action = (label, command, onClick) => ({ label, command, disabled: blocked,
      onClick: onClick || (() => control(command)) });
    const choices = (label, rows, run, disabled = blocked) => item(label + '   ›', () => open([
      { info: true, label }, ...rows.map(([key, name]) => item(name, () => run(key))),
      item('‹ 返回', () => open(items), false)
    ]), disabled);
    const inspect = (tab, options) => openInspectorDrawer(p, tr, { ...options, tab });
    const base = { pid: p.pid, createTime: normalizeCreateTime(p.createTime), name: p.name };
    const control = async (cmd, extra = {}) => {
      const current = projectedProcess(p);
      const latest = sameProcess(current, state.selectedDetail) ? state.selectedDetail : null;
      if (!current || procGuard(current, latest) || (cmd === 'process.setGpuPriority' && gpuScope(current, latest) !== 'none'))
        return showToast('当前无法操作此实例，请重新选择', 'warn');
      const res = await processActions.run(cmd, [current], async () => {
        if (cmd === 'process.setPriorityBoost') {
          const request = inspectRequestSeq;
          const ir = await Bridge.invoke('process.inspect', base);
          const live = projectedProcess(current);
          if (!ir.ok || !live || !sameProcess(live, ir.data) || request !== inspectRequestSeq)
            return { ok: false, message: '无法读取动态提升状态' };
          // A late menu probe may discover, but never clear, a restriction.
          recordRestrictions(ir.data, false);
          const blocked = procGuard(live, ir.data);
          if (blocked || typeof ir.data.priorityBoostDisabled !== 'boolean')
            return { ok: false, message: blocked || '无法读取动态提升状态' };
          extra.disableBoost = !ir.data.priorityBoostDisabled;
        }
        return Bridge.invoke(cmd, { ...base, ...extra });
      });
      showToast(res.message || res.errorCode, res.ok ? 'ok' : res.errorCode === 'TIMEOUT' ? 'warn' : 'err');
      if (!res.ok) {
        acknowledgeExit(current, res.errorCode);
        return;
      }
      if (state.terminatedKeys.has(current.key)) return;
      if (cmd === 'process.suspend' || cmd === 'process.resume') syncLocalSuspendedLedger(current, cmd === 'process.suspend');
      if (processActions.terminating(cmd)) return applyTermination(current);
      if (state.selectedKey === p.key) refreshSelectedDrawerDetail();
      syncHostViewState({ resetStabilizer: true });
    };
    const cpu = Object.entries(PRIORITY_LABELS).reverse();
    const io = Object.entries(GOV_IO).reverse();
    const hybrid = Boolean(state.snapshot?.cpu?.isHeterogeneous);
    // A name rule has no instance check at the host. Resolve the target at
    // the final menu click, not when opening the submenu or confirmation.
    const withRuleTarget = (action, { allowForceable = false } = {}) => {
      const current = projectedProcess(p);
      if (!current || !current.name || current.name.toLowerCase() !== p.name.toLowerCase())
        return showToast('列表已变化，请重新选择原进程', 'warn');
      const curDetail = sameProcess(current, state.selectedDetail) ? state.selectedDetail : null;
      const curObs = gov.obsStore?.getProcessObservation?.(current.pid, current.createTime) || null;
      const curElig = ruleCreationEligibility(current, curDetail, curObs);
      if (!curElig.allowed) return showToast(curElig.reason || '该目标受保护，无法创建规则', 'warn');
      if (!allowForceable) {
        const reason = procGuard(current, curDetail);
        if (reason) return showToast(reason, 'warn');
      }
      action(current, curElig);
    };
    const permanent = patch => withRuleTarget(current => saveInstanceRule(current, patch));
    const newRule = (kind, preset = null) => withRuleTarget((current, curElig) => {
      const merged = preset ? { ...preset } : null;
      if (merged?.forceScope && !merged.forceScopeReason && curElig.reason) {
        merged.forceScopeReason = curElig.reason;
      }
      ruleDestination(kind, current, merged);
    }, { allowForceable: true });
    const sets = [['P', '仅 P 核'], ['E', '仅 E 核']];
    const matchedForMenu = !govReplay() && state.governance ? matchingRuleEntries(p, detail?.exePath || p.exePath) : [];
    const newRuleDisabled = !elig.allowed || !state.governance || govReplay() || Boolean(govReadOnlyReason());
    const hasLocalPath = Boolean(window.CoreSpecRuleEditor.isLocalExePath(detail?.exePath || p.exePath));
    const newRuleHeader = !state.governance
      ? '新建规则 · 引擎不可用'
      : !elig.allowed
        ? `新建规则 · ${elig.kind === 'windows_ppl' ? '内核 PPL 保护（无法建规）' : (elig.reason || '受保护目标')}`
        : elig.recommendForceScope
          ? '新建规则 · 跨边界目标（支持强制管理）'
          : '新建规则 · 默认仅此路径';
    const items = [
      { info: true, label: p.name + ' · ' + p.pid + (guard ? ' · ' + guard : '') },
      ...(matchedForMenu.length ? [
        matchedForMenu.length === 1
          ? { label: `查看已命中的 1 条规则：${fmtRuleTitle(matchedForMenu[0])}`, onClick: () => jumpToGovRule(matchedForMenu[0].ruleId || matchedForMenu[0].id, matchedForMenu[0].kind) }
          : {
              label: `查看已命中的 ${matchedForMenu.length} 条规则…   ›`,
              onClick: () => open([
                { info: true, label: `${p.name} 已命中的规则` },
                ...matchedForMenu.map(entry => ({
                  label: `#${entry.rank} ${fmtRuleTitle(entry)} (${entry.statusLabel || (entry.stateTag === 'overridden' ? '已覆盖' : '命中')})`,
                  onClick: () => jumpToGovRule(entry.ruleId || entry.id, entry.kind)
                })),
                { label: '‹ 返回', onClick: () => open(items) }
              ])
            },
        { separator: true }
      ] : []),
      { info: true, label: '仅本次生效（当前实例）' },
      choices('CPU 优先级', cpu, level => control('process.setPriority', { level })),
      choices('I/O 优先级', io, value => control('process.setIoPriority', { level: Number(value) })),
      choices('内存优先级', Object.entries(GOV_MEMORY).slice(1).reverse().map(([n,l]) => [n,n + ' ' + l]),
        value => control('process.setMemoryPriority', { level: Number(value) })),
      choices('GPU 优先级', GPU_PRIORITY_LABELS.map((l, i) => [String(i), `${i} ${l}`]).reverse(), value => {
        const pri = Number(value);
        if (pri === 5) return inspect('overview', { focusGpuPriority: true });
        control('process.setGpuPriority', { priority: pri });
      }, blocked || gpuScope(p, detail) !== 'none'),
      choices('CPU Sets 软亲和性', [...(hybrid ? sets : []), ['custom','自定义…'], ['clear','清除软亲和']], mode => {
        if (mode === 'custom') return inspect('affinity');
        const logicalIndices = clusterIndices(mode);
        if (mode !== 'clear' && !logicalIndices.length) return showToast('没有匹配的逻辑核', 'warn');
        control('process.setCpuSets', { logicalIndices });
      }),
      action(p.isEcoMode ? '关闭效率模式' : '开启效率模式', 'process.setEcoMode', () => control('process.setEcoMode', { enable: !p.isEcoMode })),
      action('切换动态提升', 'process.setPriorityBoost'),
      action('立即修剪工作集', 'process.trimWorkingSet'),
      action(p.isSuspended ? '恢复运行' : '挂起进程', p.isSuspended ? 'process.resume' : 'process.suspend'),
      action('结束进程', 'process.terminate', () => {
        if (p.riskLevel !== 'L0') {
          inspect('overview');
          const request = inspectRequestSeq;
          lastInspectPromise.then(() => {
            if (request !== inspectRequestSeq || state.drawerTab !== 'overview' ||
                !sameProcess(p, state.selectedProc) || procGuard(state.selectedProc, state.selectedDetail)) return;
            const target = govEl('actKill');
            if (target && !target.disabled) target.scrollIntoView({ block: 'center' });
          });
        } else open([{ info: true, label: '结束 ' + p.name + '？' }, item('取消'), action('确认结束', 'process.terminate')]);
      }),
      item('打开文件位置', () => Bridge.invoke('process.openLocation', base).then(r => showToast(r.message, r.ok ? 'ok' : 'err')),
        govReplay() || p.rowState === 'grace_exited' || p.pid <= 4),
      item('打开深度检查器', () => inspect('overview'), p.rowState === 'grace_exited' || !instanceTime(p.createTime)),
      item('复制进程名与 PID', () => copyTextWithToast(p.name + ' (PID ' + p.pid + ')'), false),
      { separator: true }, { info: true, label: '永久规则 · 所有同名程序' },
      choices('固定 CPU 优先级', cpu, cpuPriority => permanent({ cpuPriority })),
      choices('固定 I/O 优先级', io, n => permanent({ ioPriority: Number(n) })),
      hybrid ? choices('固定 CPU Sets', sets, c => permanent({ cpuSetMode: c === 'P' ? 'p_cores' : 'e_cores', cpuSetIds: [], cpuSetIndices: [], affinityMask: null, affinityGroup: 0 }))
        : item('自定义 CPU Sets…', () => inspect('affinity')),
      ...(hybrid ? [choices('固定硬亲和性', sets, c => {
        const hard = clusterHardMask(c);
        if (!hard) return showToast('当前处理器不支持单组硬亲和性快捷设置', 'warn');
        permanent({ ...hard, cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [] });
      })] : []),
      choices('固定效率模式', [[true,'开启'],[false,'关闭']], ecoMode => permanent({ ecoMode })),
      item('从 ProBalance 豁免', () => permanent({ excludeFromProBalance: true })),
      item('加入高性能模式', () => permanent({ performanceMode: true })),
      item('禁止运行', () => open([{ info: true, label: '将自动结束所有匹配 ' + p.name + ' 的进程' },
        item('取消'), item('确认禁止运行', () => permanent({ disallowed: true }))]), blocked || permanentBlocked),
      { separator: true }, { info: true, label: newRuleHeader },
      ...(elig.allowed && elig.recommendForceScope ? [
        item(
          hasLocalPath ? '新建强制管理规则（按路径）…' : '新建强制管理规则（按名称）…',
          () => newRule('Rule', { forceScope: true, forceScopeReason: elig.reason }),
          newRuleDisabled
        ),
        item('新建普通永久规则…', () => newRule('Rule'), newRuleDisabled)
      ] : [
        item('新建永久规则…', () => newRule('Rule'), newRuleDisabled)
      ]),
      item('新建 CPU 限流规则…', () => newRule('Limiter'), newRuleDisabled),
      item('新建 Watchdog 规则…', () => newRule('Watchdog'), newRuleDisabled)
    ];
    if (permanentBlocked || !state.governance) {
      const section = items.findIndex(x => x.info && x.label.startsWith('永久规则'));
      const newRuleSec = items.findIndex(x => x.info && x.label.startsWith('新建规则'));
      if (section >= 0) {
        items[section].label += !state.governance ? ' · 引擎不可用' : ' · 受保护目标';
        const end = newRuleSec > section ? newRuleSec - 1 : items.length;
        items.slice(section + 1, end).forEach(x => { x.disabled = true; });
      }
    }
    open(items);
  }

  function renderRuleBadges() {
    const host = govEl('drawerRules');
    const p = drawerPresentation(state.selectedProc);
    if (!host || !p) return;
    const OBS = window.CoreSpecGovObservation;
    const entries = matchingRuleEntries(p, state.selectedDetail?.exePath || p.exePath);
    const procObs = gov.obsStore?.getProcessObservation?.(p.pid, p.createTime);
    if (!entries.length) {
      host.textContent = govReplay() ? '回放不提供规则匹配' : '暂无命中规则';
      return;
    }
    host.replaceChildren();
    // R11-A: Render ProcessObservation.effectiveSummary on its own line when present
    if (procObs?.effectiveSummary) {
      const summaryRow = document.createElement('div');
      summaryRow.className = 'gov-drawer-summary';
      summaryRow.textContent = `当前生效摘要：${procObs.effectiveSummary}`;
      host.append(summaryRow);
    }
    const badgesRow = document.createElement('div');
    badgesRow.className = 'gov-drawer-badges';
    const ro = Boolean(govReadOnlyReason()) || govReplay();
    const isHardProtected = Boolean(
      p.pid <= 4 || p.isSelfOrOwned || p.isCritical || p.riskLevel === 'L3' ||
      state.selectedDetail?.isSelfOrOwned || state.selectedDetail?.isCritical || state.selectedDetail?.isWindowsProtected
    );
    for (const e of entries) {
      const found = lookupGovRuleById(e.ruleId || e.id, e.kind || 'Rule');
      const ruleObj = found?.rule || null;
      const titleText = fmtRuleTitle({ note: e.note || ruleObj?.note, pattern: e.pattern || ruleObj?.pattern });
      const group = document.createElement('span');
      group.className = 'gov-drawer-badge-group';

      const btn = document.createElement('button');
      btn.type = 'button';
      const isOverridden = e.stateTag === 'overridden';
      btn.className = 'tag gov-rule-link ' + (isOverridden ? 'gov-rule-overridden' : 'info');
      const prefix = e.statusLabel
        ? (e.statusLabel + ' · ')
        : (isOverridden ? '已遮蔽 · ' : e.stateTag === 'active' ? '生效 · ' : '');
      const displayLabel = e.note || ruleObj?.note ? titleText : (isOverridden ? e.pattern : (e.label || titleText));
      btn.textContent = prefix + displayLabel;
      const tipParts = [
        ruleObj?.note ? `规则名称：${ruleObj.note}（目标：${e.pattern}）` : '',
        e.detail || (isOverridden ? '被更高优先级规则遮蔽（命中即停）' : ''),
        '点击直达定位该规则'
      ].filter(Boolean);
      btn.title = tipParts.join(' · ');
      btn.onclick = () => jumpToGovRule(e.ruleId || e.id, e.kind || 'Rule');
      group.append(btn);

      // #6: Offer direct Force-Enable shortcut for forceable skipped_scope permanent rules
      const isForceableSkip = (e.kind || 'Rule') === 'Rule' &&
        e.status === 'skipped_scope' &&
        Boolean(e.scopeCode && OBS?.FORCEABLE_SCOPES?.has?.(e.scopeCode)) &&
        !OBS?.HARD_PROTECTED_SCOPES?.has?.(e.scopeCode) &&
        !isHardProtected && !ro && Boolean(ruleObj);
      if (isForceableSkip) {
        if (!ruleObj.forceScope) {
          const forceBtn = document.createElement('button');
          forceBtn.type = 'button';
          forceBtn.className = 'tool-btn gov-drawer-force-btn';
          forceBtn.textContent = '强制启用';
          forceBtn.title = `对「${titleText}」开启强制启用或为此路径置顶强制规则`;
          forceBtn.onclick = () => promptForceEnableRuleInstance(ruleObj, {
            pid: p.pid,
            createTime: p.createTime,
            name: p.name,
            exePath: state.selectedDetail?.exePath || p.exePath || ''
          }, forceBtn);
          group.append(forceBtn);
        } else {
          const noteSpan = document.createElement('span');
          noteSpan.className = 'gov-drawer-force-note';
          noteSpan.textContent = '已开启强制启用（仍被系统拒绝时请核实提权或内核保护）';
          group.append(noteSpan);
        }
      }

      badgesRow.append(group);
    }
    host.append(badgesRow);
    // R11-A: Dedicated admin-hint row with clickable elevation relaunch button
    if (procObs?.needsAdminHint && !state.isElevated) {
      const hintRow = document.createElement('div');
      hintRow.className = 'gov-drawer-admin-row';
      const hint = document.createElement('span');
      hint.className = 'gov-admin-hint-tag';
      hint.textContent = '部分规则因权限受限跳过，以管理员身份运行后可生效';
      const elevBtn = document.createElement('button');
      elevBtn.type = 'button';
      elevBtn.className = 'tool-btn gov-drawer-elevate-btn';
      elevBtn.textContent = '以管理员身份重启';
      elevBtn.disabled = Boolean(state.elevationInFlight);
      const targetKey = p.key;
      elevBtn.onclick = () => triggerElevatedRelaunch(
        { reason: 'governance_rules', selectedPid: p.pid, selectedCreateTime: p.createTime, drawerTab: state.drawerTab },
        () => state.selectedKey === targetKey
      );
      hintRow.append(hint, elevBtn);
      host.append(hintRow);
    }
  }

  function recordPriorityReadback(cmd, proc, res, restoringGpu) {
    const detail = state.selectedDetail;
    const group = priorityGroups[cmd];
    priorityRechecks.set(group, false);
    if (cmd === 'process.setGpuPriority') state.gpuPrevPriority = null;
    if (!res.ok || !res.data || !sameProcess(proc, detail)) return;
    const data = res.data;
    if ((data.pid != null && data.pid !== proc.pid) ||
        (data.createTime != null && !sameProcess(proc, data))) return;

    // Only actual values returned by the host count. In particular, a
    // successful but downgraded GPU write has a different, restorable value.
    const level = (n, min, max) => Number.isInteger(n) && n >= min && n <= max;
    if (cmd === 'process.setGpuPriority' && data.readbackVerified !== false && level(data.priority, 0, 5)) {
      const { previousPriority, priority } = data;
      Object.assign(detail, { gpuPriority: priority, gpuPrioritySupported: true, gpuPriorityReason: 'ok' });
      if (!restoringGpu && level(previousPriority, 0, 5) && previousPriority !== priority)
        state.gpuPrevPriority = { key: proc.key, prev: previousPriority, applied: priority };
    } else if (cmd === 'process.setPriority' &&
        Object.keys(PRIORITY_LABELS).some(l => priorityNameMatchesLevel(data.actualPriorityLabel, l))) {
      detail.priorityName = data.actualPriorityLabel;
    } else if (cmd === 'process.setIoPriority' && level(data.actualIoPriority, 0, 3)) {
      detail.ioPriority = data.actualIoPriority;
    } else if (cmd === 'process.setMemoryPriority' && level(data.actualMemoryPriority, 1, 5)) {
      detail.memoryPriority = data.actualMemoryPriority;
    } else return;
    priorityRechecks.set(group, true);
  }

  function beginPriorityWrite(id, level) {
    if (priorityWrites.has(id) || priorityRechecks.has(id)) return null;
    const write = { level: String(level) };
    priorityWrites.set(id, write);
    syncPriorityWrite(id);
    return write;
  }

  function finishPriorityWrite(id, write) {
    if (priorityWrites.get(id) !== write) return false;
    priorityWrites.delete(id);
    syncPriorityWrite(id);
    return true;
  }

  function waitForPriority(button, waiting) {
    if (waiting && !button.disabled) {
      button.dataset.awaitingPriority = '';
      button.disabled = true;
    } else if (!waiting && button.hasAttribute('data-awaiting-priority')) {
      delete button.dataset.awaitingPriority;
      button.disabled = false;
    }
  }

  function syncPriorityWrite(id) {
    const host = document.getElementById(id);
    if (!host) return; // The user might now be reading another tab.
    const write = priorityWrites.get(id);
    const recheck = priorityRechecks.has(id) && state.detailLoading;
    const busy = Boolean(write) || recheck;
    host.setAttribute('aria-busy', String(busy));
    const status = host.querySelector('.prio-status');
    if (status) status.textContent = write ? '应用中…' : recheck ? '复核中…' : '';
    for (const button of host.querySelectorAll('button[data-segment]')) {
      if (busy) button.setAttribute('aria-disabled', 'true');
      else button.removeAttribute('aria-disabled');
      button.toggleAttribute('data-pending', Boolean(write) && button.dataset.segment === write.level);
    }
    // Auxiliary restore buttons are native buttons, not C20 segments.
    for (const button of host.querySelectorAll('button:not([data-segment])')) {
      if (write && button === document.activeElement)
        host.querySelector('[data-pending]')?.focus({ preventScroll: true });
      waitForPriority(button, busy);
    }
    // A focus event during a pending re-render can remove every Tab stop.
    // Recompute it through the controller, without moving actual focus.
    if (!busy && host._segments) host._segments.setValue(host._segments.value);
    const save = document.getElementById('saveInstance');
    if (save) waitForPriority(save, priorityWrites.size > 0 || priorityRechecks.size > 0);
  }

  function mountPriorityGroup(host, { title, readback, items, value, locked, disabled, onSelect, extra }) {
    if (!host) return null;
    if (priorityRechecks.get(host.id) === false) {
      readback = value == null ? '待核实' : '待核实 · 上次 ' + readback;
      value = null;
    }
    host.replaceChildren();
    const head = document.createElement('div');
    head.className = 'prio-group-head';
    const lbl = document.createElement('strong');
    lbl.style.color = 'var(--text)';
    lbl.textContent = title;
    // Badge shares the title cell so copy-out keeps "title：readback".
    const titleCell = document.createElement('span');
    titleCell.className = 'prio-group-title';
    titleCell.append(lbl);
    const infoKey = { drawerCpuPrioGroup: 'drawer.cpu', drawerIoPrioGroup: 'drawer.io', drawerMemPrioGroup: 'drawer.memory', drawerGpuPrioGroup: 'drawer.gpu' }[host.id];
    if (infoKey) window.CoreSpecInfoTips?.attach(titleCell, infoKey);
    const rb = document.createElement('span');
    rb.className = 'mono';
    rb.textContent = readback;
    const status = document.createElement('span');
    status.className = 'prio-status';
    status.setAttribute('role', 'status');
    head.append(titleCell, status, rb);
    host.append(head);
    let inst = null;
    host.classList.toggle('inspect-readback', locked);
    if (!locked) {
      const segEl = document.createElement('div');
      segEl.className = 'lx-segments--compact';
      items.forEach(([v, text]) => {
        const b = document.createElement('button');
        b.type = 'button';
        b.dataset.segment = v;
        b.textContent = text;
        if (disabled) b.disabled = true;
        segEl.append(b);
      });
      host.append(segEl);
      if (window.LixingComponents?.Segments) {
        inst = new window.LixingComponents.Segments(segEl, {
          label: title, nullable: true, activation: 'manual', value: value ?? null,
          onChange: v => {
            // Checked means observed. Keep the requested target separate
            // even on a timeout, denial or a write the OS later downgrades.
            inst.setValue(value ?? null);
            if (!disabled && v != null && !priorityWrites.has(host.id) && !priorityRechecks.has(host.id)) onSelect(v);
          }
        });
        drawerSegs.push(inst);
        host._segments = inst;
      }
    }
    if (extra) host.append(extra);
    if (priorityWrites.has(host.id) || priorityRechecks.has(host.id)) syncPriorityWrite(host.id);
  }

  function bindAdvanced(body, p, d, disabled, runCtrl) {
    renderRuleBadges();
    govEl('manageRules').onclick = () => ruleDestination(null, p);
    govEl('newPathRule').onclick = () => {
      const target = inspectionIssue === 'detail_mismatch' ? { name: p.name } : p;
      const procObs = gov.obsStore?.getProcessObservation?.(p.pid, p.createTime) || null;
      const elig = ruleCreationEligibility(p, d, procObs);
      const preset = elig.allowed && elig.recommendForceScope
        ? { forceScope: true, forceScopeReason: elig.reason }
        : null;
      ruleDestination('Rule', target, preset);
    };
    const ct = normalizeCreateTime(p.createTime);
    const base = { pid: p.pid, name: p.name, createTime: ct };
    const isProtected = !govReplay() && Boolean(procGuard(p, d));
    const isGpuProtected = isProtected || !d || gpuScope(p, d) !== 'none';

    const cpuCur = Object.keys(PRIORITY_LABELS).find(lv => priorityNameMatchesLevel(d?.priorityName, lv)) || null;
    mountPriorityGroup(document.getElementById('drawerCpuPrioGroup'), {
      title: 'CPU 优先级', readback: d?.priorityName && d.priorityName !== '未知' ? d.priorityName : missingRead(d, 'priorityName'),
      items: Object.entries(PRIORITY_LABELS), value: cpuCur, locked: isProtected, disabled,
      onSelect: level => runCtrl('process.setPriority', { ...base, level })
    });

    let ioExtra = null;
    if (d?.activeWatchdogIo) {
      const w = d.activeWatchdogIo;
      ioExtra = document.createElement('div');
      ioExtra.className = 'gov-inline-warn gov-tools';
      const msg = document.createElement('span');
      msg.textContent = `Watchdog 已降档（${GOV_IO[w.originalIoPriority] ?? w.originalIoPriority} → ${GOV_IO[w.appliedIoPriority] ?? w.appliedIoPriority}）· 回落 5s 自动恢复`;
      const btn = document.createElement('button');
      btn.type = 'button'; btn.className = 'tool-btn'; btn.textContent = '立即恢复';
      btn.disabled = disabled;
      btn.onclick = async () => {
        if (btn.disabled || d !== state.selectedDetail || procGuard(p, d)) return;
        const write = beginPriorityWrite('drawerIoPrioGroup', w.originalIoPriority);
        if (!write) return;
        try {
          await govWrite('governance.restoreProBalanceNow',
            { owner: 'Watchdog', pid: p.pid, createTime: ct }, '已请求恢复 Watchdog I/O 优先级');
        } finally {
          // A missing lease may already have been restored by the host.
          // It doesn't imply an exited process or confirm an I/O level.
          if (finishPriorityWrite('drawerIoPrioGroup', write) && sameProcess(p, state.selectedProc)) {
            priorityRechecks.set('drawerIoPrioGroup', false);
            refreshSelectedDrawerDetail();
          }
        }
      };
      ioExtra.append(msg, btn);
    }
    mountPriorityGroup(document.getElementById('drawerIoPrioGroup'), {
      title: 'I/O 优先级', readback: d?.ioPriority != null ? `${d.ioPriority} ${GOV_IO[d.ioPriority] || ''}` : missingRead(d, 'ioPriority'),
      items: GOV_IO.map((l, i) => [String(i), `${i} ${l}`]), value: d?.ioPriority != null ? String(d.ioPriority) : null,
      locked: isProtected, disabled, extra: ioExtra,
      onSelect: v => runCtrl('process.setIoPriority', { ...base, level: Number(v) })
    });

    mountPriorityGroup(document.getElementById('drawerMemPrioGroup'), {
      title: '内存优先级', readback: d?.memoryPriority != null ? `${d.memoryPriority} ${GOV_MEMORY[d.memoryPriority] || ''}` : missingRead(d, 'memoryPriority'),
      items: GOV_MEMORY.map((l, i) => l ? [String(i), `${i} ${l}`] : null).filter(Boolean),
      value: d?.memoryPriority != null ? String(d.memoryPriority) : null, locked: isProtected, disabled,
      onSelect: v => runCtrl('process.setMemoryPriority', { ...base, level: Number(v) })
    });

    const gpuCur = typeof d?.gpuPriority === 'number' && (!d.readReason || d.gpuPrioritySupported) ? String(d.gpuPriority) : null;
    const gpuUnsupported = d?.gpuPriorityReason === 'unsupported' || (!d?.readReason && d?.gpuPrioritySupported === false);
    const gpuExtra = document.createElement('div');
    gpuExtra.style.cssText = 'display:flex;flex-direction:column;gap:6px;';
    const prevRec = state.gpuPrevPriority?.key === p.key ? state.gpuPrevPriority : null;
    if (prevRec && !isGpuProtected && !gpuUnsupported && gpuCur != null && !disabled) {
      const bar = document.createElement('div');
      bar.className = 'gov-tools';
      const restoreBtn = document.createElement('button');
      restoreBtn.type = 'button'; restoreBtn.className = 'tool-btn';
      restoreBtn.textContent = `恢复至原档位（${prevRec.prev} ${GPU_PRIORITY_LABELS[prevRec.prev] || ''}）`;
      restoreBtn.disabled = state.detailLoading;
      restoreBtn.onclick = () => {
        if (restoreBtn.disabled || state.detailLoading || d !== state.selectedDetail || priorityWrites.has('drawerGpuPrioGroup')) return;
        if (typeof state.selectedDetail?.gpuPriority === 'number' && state.selectedDetail.gpuPriority !== prevRec.applied) {
          state.gpuPrevPriority = null;
          showToast('该进程 GPU 优先级已被外部修改，已取消自动恢复', 'warn');
          renderDrawerTabContent();
          return;
        }
        chooseGpu(prevRec.prev, restoreBtn);
      };
      bar.append(restoreBtn);
      gpuExtra.append(bar);
    }
    const gpuConfirmSlot = document.createElement('div');
    gpuExtra.append(gpuConfirmSlot);
    function chooseGpu(pri, restore = null) {
      gpuConfirmSlot.replaceChildren();
      const commit = (confirmedRealtime = false) => runCtrl('process.setGpuPriority',
        { ...base, priority: pri, confirmedRealtime }, { restoringGpu: Boolean(restore) });
      if (pri === 4) showToast('GPU「4 高」档位需提权，权限不足时可能被系统拒绝或降级', 'info');
      if (pri !== 5) return commit();

      const box = document.createElement('div');
      box.className = 'gov-inline-warn';
      box.setAttribute('role', 'alertdialog');
      box.setAttribute('aria-label', '确认 GPU 实时优先级');
      box.setAttribute('aria-describedby', 'gpuPriorityWarning');
      const txt = document.createElement('div');
      txt.id = 'gpuPriorityWarning';
      txt.textContent = '确认将 GPU 调度设为「5 实时」？高危档位可能导致桌面无响应。';
      const btns = document.createElement('div');
      btns.className = 'gov-buttons'; btns.style.marginTop = '6px';
      const cancel = document.createElement('button');
      cancel.type = 'button'; cancel.className = 'tool-btn'; cancel.textContent = '取消';
      const ok = document.createElement('button');
      ok.type = 'button'; ok.className = 'tool-btn danger'; ok.textContent = '确认设为实时';
      const dismiss = () => {
        gpuConfirmSlot.replaceChildren();
        (restore || govEl('drawerGpuPrioGroup').querySelector('[data-segment="5"]'))?.focus({ preventScroll: true });
      };
      cancel.onclick = dismiss;
      ok.onclick = () => { dismiss(); commit(true); };
      box.onkeydown = event => {
        if (event.key !== 'Escape' || event.isComposing) return;
        event.preventDefault();
        event.stopPropagation();
        dismiss();
      };
      btns.append(cancel, ok);
      box.append(txt, btns);
      gpuConfirmSlot.append(box);
      cancel.focus();
    }
    mountPriorityGroup(document.getElementById('drawerGpuPrioGroup'), {
      title: 'GPU 调度优先级',
      readback: gpuCur != null ? `${gpuCur} ${GPU_PRIORITY_LABELS[Number(gpuCur)] || ''}` : (gpuUnsupported ? '— · 系统不支持' : missingRead(d, 'gpuPriority')),
      items: GPU_PRIORITY_LABELS.map((l, i) => [String(i), `${i} ${l}`]),
      value: gpuCur, locked: isGpuProtected, disabled: disabled || gpuUnsupported, extra: gpuExtra,
      onSelect: v => chooseGpu(Number(v))
    });
    if (isGpuProtected && !isProtected && d) {
      document.getElementById('drawerGpuPrioGroup').querySelector('strong').textContent += ' · 只读';
    }
    if (state.drawerFocusGpu && !state.detailLoading) {
      const current = document.activeElement === govEl('inspectorDrawer');
      state.drawerFocusGpu = false;
      const grp = document.getElementById('drawerGpuPrioGroup');
      if (current && grp) {
        grp.tabIndex = -1;
        grp.focus({ preventScroll: true });
        highlightLocatedElement(grp, { block: 'center' });
      }
    }

    if (disabled) return;
    govEl('actTrim').onclick = () => runCtrl('process.trimWorkingSet', base);
    if (typeof d?.priorityBoostDisabled === 'boolean') govEl('actBoost').onclick = () => runCtrl('process.setPriorityBoost', { ...base, disableBoost: !d.priorityBoostDisabled });
    govEl('saveInstance').onclick = () => {
      if (!d || d !== state.selectedDetail || d.pid !== p.pid || normalizeCreateTime(d.createTime) !== normalizeCreateTime(p.createTime))
        return showToast('无法确认当前实例，请刷新详情', 'warn');
      if (ownsAffinityDraft(affinityDraft) && (affinityDraft.saving || affinityDraft.setsUnverified || affinityDraft.maskUnverified))
        return showToast('选核尚未核验，请在提交完成后刷新详情再保存', 'warn');
      if (state.detailLoading || priorityWrites.size || priorityRechecks.size || procGuard(p, d)) return;
      const patch = {};
      if (typeof d.isEcoMode === 'boolean') patch.ecoMode = d.isEcoMode;
      const level = Object.keys(PRIORITY_LABELS).find(l => priorityNameMatchesLevel(d.priorityName, l));
      if (level) patch.cpuPriority = level;
      for (const key of ['ioPriority', 'memoryPriority', 'priorityBoostDisabled']) if (d[key] != null) patch[key] = d[key];
      if (!isGpuProtected && gpuCur != null && d.gpuPriority >= 0 && d.gpuPriority <= 3) patch.gpuPriority = d.gpuPriority;
      const topo = getNormalizedTopology();
      const mappedSetIds = readCpuSets(d);
      if ((!mappedSetIds && d.defaultCpuSetLogicalIndices?.length) ||
          (mappedSetIds?.length && !canMapCpuSets(topo, mappedSetIds)))
        return showToast('无法唯一确认 CPU Sets，请刷新详情或在核亲和性页单独选核', 'warn');
      if (mappedSetIds?.length) Object.assign(patch, { cpuSetMode: 'custom', cpuSetIds: mappedSetIds, cpuSetIndices: [] });
      const curMask = parseBigIntSafe(d.affinityMask);
      const sysMaskVal = parseBigIntSafe(d.systemAffinityMask);
      if (curMask > 0n && sysMaskVal > 0n && curMask !== sysMaskVal) {
        if (!singleMaskGroup(topo, curMask | sysMaskVal)) return showToast('无法确认硬掩码对应的处理器组和逻辑核，请核对选核设置', 'warn');
        Object.assign(patch, { affinityMask: '0x' + curMask.toString(16).toUpperCase(), affinityGroup: 0 });
      }
      if (d.readReason && !Object.keys(patch).length) return showToast('没有核实到可保存的设置。', 'info');
      saveInstanceRule(p, patch);
    };
  }

  function bindSoftSets(p, draft, topo, disabled, setIds, onOutcome) {
    const host = govEl('softSets');
    const mapped = canMapCpuSets(topo, setIds, draft?.ids, draft?.appliedIds);
    const showGrid = mapped || !disabled;
    disabled ||= !mapped;

    const title = document.createElement('div');
    title.className = 'card-title';
    title.textContent = 'CPU Sets 软亲和性 · 推荐';

    const note = document.createElement('div');
    note.className = 'gov-note';
    const labels = topo.filter(c => setIds?.includes(c.cpuSetId)).map(c =>
      c.group ? `G${c.group}:${c.logicalProcessorIndex}` : c.logicalProcessorIndex);
    note.textContent = !setIds ? '当前绑定 ' + missingRead(state.selectedDetail, 'defaultCpuSetIds')
      : !setIds.length ? '当前未绑定 CPU Sets' + (mapped ? '' : ' · 拓扑信息不足')
      : !mapped ? '当前 ID：' + setIds.join(', ') + ' · 无法唯一映射到逻辑核心'
      : `${draft?.setsUnverified ? '提交后未核验' : '已绑定逻辑核'}：${labels.join(', ')}`;

    const gridHost = document.createElement('div');
    gridHost.className = 'cp-host';

    const applyBtn = document.createElement('button');
    applyBtn.type = 'button';
    applyBtn.className = 'tool-btn primary';
    applyBtn.id = 'applySets';
    applyBtn.textContent = '应用 CPU Sets';

    const saveBtn = document.createElement('button');
    saveBtn.type = 'button';
    saveBtn.className = 'tool-btn';
    saveBtn.id = 'saveSets';
    saveBtn.textContent = '保存为同名永久规则';

    const actions = document.createElement('div');
    actions.className = 'gov-buttons';
    actions.append(applyBtn, saveBtn);
    host.replaceChildren(title, note, gridHost, actions);

    const syncButtons = st => {
      syncAffinityAction(applyBtn, draft, true, disabled || (!st.count && draft?.mode !== 'clear'));
      saveBtn.disabled = disabled || !st.count || window.CoreSpecRuleEditor.isProtectedName(p.name);
    };

    const softPicker = showGrid && setIds && window.CoreSpecCorePicker?.mountCoreGrid(gridHost, {
      topology: topo,
      selectedCpuSetIds: mapped ? (disabled ? setIds : draft?.ids) : [],
      readOnly: disabled,
      showSummary: mapped,
      disabled,
      minSelected: 0,
      showPresets: true,
      showClear: true,
      presetLabels: { clear: '清除软亲和' },
      showMaskInSummary: false,
      onChange: (st, meta) => {
        if (!ownsAffinityDraft(draft)) return;
        draft.ids = st.cpuSetIds;
        draft.mode = meta?.source === 'preset'
          ? ({ p:'P', e:'E', clear:'clear' }[meta.presetId] || 'custom') : 'custom';
        syncButtons(st);
      }
    });

    syncButtons(softPicker ? softPicker.getState() : { count: 0 });

    if (disabled) return;
    applyBtn.onclick = () => applyAffinitySelection(p, draft, true, onOutcome);

    saveBtn.onclick = () => {
      const mode = draft.mode;
      const st = softPicker ? softPicker.getState() : { cpuSetIds: [] };
      saveInstanceRule(p, {
        cpuSetMode: mode === 'P' ? 'p_cores' : mode === 'E' ? 'e_cores' : 'custom',
        cpuSetIds: mode === 'custom' ? st.cpuSetIds : [],
        cpuSetIndices: []
      });
    };
  }

  const themeChoices = [
    ['cyan', '冷青深色'], ['gold', '黑金深色'], ['light', '铂白浅色'], ['system', '跟随系统深浅色']
  ];
  function currentThemeChoice() {
    if (state.settings.themeFollowMode === 'system') return 'system';
    return state.settings.theme === 'light' ? 'light' : state.settings.palette === 'gold' ? 'gold' : 'cyan';
  }
  function chooseTheme(id) {
    return saveSettingsPatch(id === 'system' ? { themeFollowMode: 'system' } : {
      palette: id === 'gold' ? 'gold' : 'telemetry',
      theme: id === 'light' ? 'light' : 'dark',
      themeFollowMode: 'manual'
    });
  }

  // A menu item is removed before a modal opens. Capture its live trigger
  // instead, so closing the sheet does not strand focus on the document.
  function dismissMenuForDialog(trigger) {
    const fromMenu = Boolean(trigger?.closest('.portal-menu,.portal-popover'));
    Portal.closeAllPopups({ restoreFocus: fromMenu });
    return fromMenu ? document.activeElement : trigger;
  }

  // Query the editors at the point of departure, not on every input or
  // telemetry frame. Never send their contents across the native boundary.
  function pendingEditLabels() {
    const labels = [];
    if (gov.engine?.base && engineEdits(gov.engine).count) labels.push('治理参数');
    if (gov.editor?.hasEdits()) labels.push(gov.editor.label);
    if (state.selectedKey && hasAffinityDraftEdits()) labels.push('处理器选核');
    const current = state.settings.sampleIntervalMs;
    const typed = sampleTextDirty && document.getElementById('inputSampleIntervalSec').valueAsNumber;
    if ((sampleTextDirty && Number.isFinite(typed) && clamp(Math.round(typed * 1000), 100, 5000) !== current) ||
        (sampleSliderDraft !== null && sampleSliderDraft !== current)) labels.push('刷新间隔');
    return labels;
  }

  let draftGuard;
  function leaveGuard() {
    return draftGuard ??= window.CoreSpecDraftGuard.create({
      describe: pendingEditLabels,
      reply: (id, choice) => Bridge.invoke('ui.closeDecision', { id, choice }),
      prepare: () => {
        ++trayTargetSeq;
        return dismissMenuForDialog(document.activeElement);
      }
    });
  }

  let shortcutSheet, shortcutDrag;
  function openShortcuts(trigger = document.activeElement) {
    if (shortcutSheet?.opened) return;
    ++trayTargetSeq;
    trigger = dismissMenuForDialog(trigger);
    const panel = document.getElementById('shortcutDialog');
    if (!shortcutDrag && panel && Portal.makeDraggable) {
      const header = panel.querySelector('header');
      if (header) {
        shortcutDrag = Portal.makeDraggable(panel, header, { isDialog: true, pad: 8 });
        window.addEventListener('resize', () => { if (panel.open) shortcutDrag?.clamp(); });
      }
    }
    shortcutSheet ??= new window.LixingComponents.Dialog(panel, {
      initialFocus: panel.querySelector('[data-dialog-close]'),
      onClose() { shortcutDrag?.reset(); }
    });
    shortcutSheet.open(trigger === document.body ? document.getElementById('btnTopViewMenu') : trigger);
  }

  // ---------- Ctrl+K Command Palette ----------
  const paletteCommands = [
    { label: '暂停 / 恢复实时采样', icon: 'pause', key: 'Space', run: toggleFreeze },
    { label: '切换到：进程总览', icon: 'overview', key: '1', run: () => switchView('overview') },
    { label: '切换到：硬件性能', icon: 'cpu', key: '2', run: () => switchView('hardware') },
    { label: '切换到：网络活动', icon: 'domainWan', key: '3', run: () => switchView('network') },
    { label: '切换到：启动与服务', icon: 'startup', key: '4', run: () => switchView('startup') },
    { label: '切换到：智能治理', icon: 'shieldPulse', key: '5', run: () => switchView('governance') },
    { label: '智能治理：永久进程规则', icon: 'rules', key: '', run: () => ruleDestination(null) },
    { label: '切换到：设置与记录', icon: 'sliders', key: '6', run: () => switchView('settings') },
    { label: '切换到：关于与说明', icon: 'info', key: '7', run: () => switchView('about') },
    { label: '筛选：高虚拟提交进程', icon: 'filter', keywords: ['500 MiB', '3×', '倍率'], key: '', run: () => { switchView('overview'); setCategory('inversion'); } },
    ...themeChoices.map(([id, name]) => ({ label: '配色：' + name, icon: 'sliders', run: () => chooseTheme(id) })),
    { label: '键盘速查', icon: 'info', key: '?', keywords: ['?', '？', '按键', '快捷键', '帮助', 'keyboard', 'shortcuts'], run: () => openShortcuts() },
    { label: '复位 3D 光学晶格视角', icon: 'reset', key: '', run: () => core3D?.resetView() }
  ];

  let commandPanel;
  let trayTargetSeq = 0;
  function masterCommand() {
    const enabled = Boolean(state.governance.config.masterEnabled);
    return { id:'governanceMaster', icon: 'shieldPulse', label:(enabled ? '关闭' : '开启') + '智能治理总开关', run:() => setGovMaster(!enabled) };
  }

  function getAvailableCommands() {
    const items = [...paletteCommands];
    const target = (label, keywords, run, restoreFocus = false, icon = 'locate') => items.push({ kind: '直达', icon, label, keywords, run: () => {
      if (state.selectedKey) closeInspectorDrawer(restoreFocus);
      run();
    }});
    for (const [tab, label, aliases, icon] of [
      ['all', '全景概览', ['overview'], 'overview'], ['cpu', '处理器', ['cpu', '核心', '频率'], 'cpu'],
      ['gpu', '显卡', ['gpu', '显存', '3d'], 'gpu'], ['memory', '内存', ['memory', 'ram', '提交'], 'memory'],
      ['disk', '磁盘', ['disk', '硬盘', 'iops'], 'disk']
    ]) {
      target('硬件性能 · ' + label, aliases, () => {
        setHardwareSubTab(tab);
        if (state.activeView !== 'hardware') switchView('hardware');
      }, false, icon);
    }
    for (const [tab, label, icon] of [['startup', '开机启动项', 'startup'], ['services', '系统服务', 'service']]) {
      target(label, [tab], () => {
        setStartupSubTab(tab);
        if (state.activeView !== 'startup') switchView('startup');
      }, false, icon);
    }
    for (const [tab, label, icon] of [['overview', '引擎总控', 'shieldPulse'], ['automation', '限流与看门狗', 'gauge'], ['logs', '动作审计日志', 'log']]) {
      target('智能治理 · ' + label, [tab], () => {
        setGovSubTab(tab);
        if (state.activeView !== 'governance') switchView('governance');
      }, false, icon);
    }
    target('负载对照 · 近一分钟回顾', ['历史', '回放', '峰值', '60s'], () => document.getElementById('btnReview').click(), true, 'history');
    target('开机自动启动设置', ['自启', '登录'], () => { switchView('settings'); focusAutoStartSetting(); }, false, 'startup');
    if (state.governance?.config && !govReplay() && !gov.writing) items.push(masterCommand());
    if (!state.isElevated) items.push({ label: '切换为管理员权限运行', icon: 'shield', run: () => triggerElevatedRelaunch() });
    return items;
  }

  function syncQuickFindSessionUi() {
    const session = !govReplay() ? (commandPanel?.getSession?.() || null) : null;
    const active = Boolean(session && Array.isArray(session.items) && session.items.length >= 2);
    const idx1 = active ? (session.activeIndex + 1) : 0;
    const total = active ? session.total : 0;

    const drawerBar = document.getElementById('drawerQfBar');
    if (drawerBar) {
      const showDrawerBar = active && Boolean(state.selectedKey);
      drawerBar.hidden = !showDrawerBar;
      if (showDrawerBar) {
        const ctxEl = document.getElementById('drawerQfContext');
        const label = session.label || session.groupName || session.query || '多结果检索';
        if (ctxEl) {
          ctxEl.textContent = `检索「${label}」· ${idx1} / ${total}`;
          ctxEl.title = `检索「${label}」· 第 ${idx1} / ${total} 项（Alt+[ 上一个 · Alt+] 下一个）`;
        }
        const prevBtn = document.getElementById('btnQfPrev');
        const nextBtn = document.getElementById('btnQfNext');
        if (prevBtn) prevBtn.disabled = !session.canPrev;
        if (nextBtn) nextBtn.disabled = !session.canNext;
      }
    }

    const topPill = document.getElementById('topbarQfPill');
    if (topPill) {
      topPill.hidden = !active;
      if (active) {
        const resumeBtn = document.getElementById('btnTopbarQfResume');
        if (resumeBtn) {
          resumeBtn.textContent = `续查 ${idx1}/${total}`;
          const label = session.label || session.groupName || session.query || '上次检索';
          resumeBtn.title = `恢复「${label}」检索列表（第 ${idx1}/${total} 项 · Ctrl+K）`;
        }
      }
    }
  }

  function openCmdPalette(triggerEl = null, opts = {}) {
    if (commandPanel?.opened) return;
    ++trayTargetSeq;
    triggerEl = dismissMenuForDialog(triggerEl || document.activeElement);
    commandPanel ??= new window.CoreSpecQuickFind(document.getElementById('cmdModal'), {
      commands: getAvailableCommands,
      search: (query, exactName = false) => Bridge.invoke('process.search', { query, exactName }, 3000),
      formatMemory: fmtMb,
      inspect: row => openProcessByPid(row.pid, row.createTime, row.name),
      replay: () => state.streamState === 'REPLAY',
      onSessionChange: () => syncQuickFindSessionUi()
    });
    commandPanel.open(triggerEl || document.activeElement, opts);
  }

  function closeCmdPalette() {
    commandPanel?.close();
  }

  // ---------- Stream & Filter State Actions ----------
  function resetReadoutClocks(paused) {
    state.lastDigitalTextMs = state.lastFullTextMs = 0;
    const snap = state.snapshot;
    if (!snap || snap.isReplay || state.streamState === 'REPLAY') return;
    if (!paused) {
      // The next telemetry packet can be seconds away.
      if (state.drawerTab === 'net') patchDrawerNetLive(state.selectedProc, snap);
      return;
    }
    // Pausing stops delivery, so even a throttled reading may be the last.
    // Paint existing values only; never feed a second sample to the charts.
    if (document.hidden) {
      pendingHiddenFull = true;
      return;
    }
    if (snap.self) renderSelfReadings(snap.self);
    if (state.activeView === 'overview') {
      updateOverviewKpis(snap, { updateText: true });
      flushVisibleDirtyProcessRows(true, true);
    }
    if (state.selectedKey && state.selectedProc) patchOpenDrawerLiveNumbers(state.selectedProc, true, snap);
  }

  function toggleFreeze() {
    if (state.streamState === 'REPLAY') {
      return exitReplay({ resumeLive: true });
    }
    const nextPaused = state.streamState !== 'FROZEN';
    if (nextPaused) interruptLiveScopes();
    state.backendPaused = nextPaused;
    state.streamState = nextPaused ? 'FROZEN' : 'LIVE';
    resetReadoutClocks(nextPaused);
    updateStreamBadge();
    Bridge.invoke('telemetry.pause', { paused: nextPaused });
    if (state.selectedKey) renderDrawerTabContent();
    updateAboutDiagnostics();
  }

  function enterReplay(offsetSec, timestampMs = 0) {
    const off = clamp(Math.round(offsetSec), timestampMs ? 0 : 1, 59);
    state.replayOffsetSec = off;
    const ticks = state.snapshot?.timeline || [];
    state.replayTimestampMs = timestampMs || ticks[ticks.length - 1 - off]?.timestampMs || 0;
    state.streamState = 'REPLAY';
    commandPanel?.clearSession?.();
    syncQuickFindSessionUi();
    inspectRequestSeq++;
    priorityWrites.clear();
    priorityRechecks.clear();
    state.drawerFocusGpu = false;
    state.selectedDetail = null;
    state.detailLoading = false;
    clearOrderLock();
    updateStreamBadge();
    redrawEventDrivenCanvases();
    if (state.selectedKey) renderDrawerTabContent();
    return syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
  }

  function exitReplay(opts = {}) {
    const resumeLive = Boolean(opts && opts.resumeLive);
    if (state.streamState !== 'REPLAY' && state.replayOffsetSec === 0) {
      if (resumeLive && state.backendPaused) {
        state.backendPaused = false;
        state.streamState = 'LIVE';
        updateStreamBadge();
        Bridge.invoke('telemetry.pause', { paused: false });
        if (state.selectedKey) renderDrawerTabContent();
        updateAboutDiagnostics();
      }
      return Promise.resolve();
    }
    state.replayOffsetSec = 0;
    state.replayTimestampMs = 0;
    if (resumeLive) {
      state.streamState = 'LIVE';
      if (state.backendPaused) {
        state.backendPaused = false;
        Bridge.invoke('telemetry.pause', { paused: false });
      }
    } else {
      state.streamState = state.backendPaused ? 'FROZEN' : 'LIVE';
    }
    updateStreamBadge();
    redrawEventDrivenCanvases();
    if (state.selectedKey) renderDrawerTabContent();
    updateAboutDiagnostics();
    return syncHostViewState({ resetStabilizer: true });
  }

  const CATEGORY_LABELS = {
    all: '全部', app: '应用', browser: '浏览器', gpu: '图形/AI',
    dev: '开发', service: '服务', inversion: '高虚拟提交', suspended: '已挂起'
  };
  const extraCategories = [
    { id: 'browser', label: '浏览器', narrow: true }, { id: 'gpu', label: '图形/AI', narrow: true },
    { id: 'dev', label: '开发' }, { id: 'service', label: '服务' },
    { id: 'inversion', label: '高虚拟提交' }, { id: 'suspended', label: '已挂起' }
  ];
  const COLLAPSIBLE_CAT_ORDER = ['suspended', 'inversion', 'service', 'dev', 'gpu', 'browser'];
  let overflowCategories = [];
  const inCategoryMenu = c => overflowCategories.includes(c.id);

  let categoryPillWidthCache = null;
  function measureCategoryPillWidths(pillsEl, pillBtns, moreBtn) {
    const prevPillHidden = pillBtns.map(b => b.hidden);
    const prevMoreHidden = moreBtn.hidden;
    const prevMoreText = moreBtn.textContent;
    const prevOverflow = pillsEl.style.overflow;
    pillsEl.style.overflow = 'visible';
    pillBtns.forEach(b => { b.hidden = false; });
    moreBtn.hidden = false;
    moreBtn.textContent = '更多筛选 ▾';
    const pillWidths = new Map();
    for (const b of pillBtns) {
      pillWidths.set(b.dataset.cat, Math.ceil(b.getBoundingClientRect().width));
    }
    const baseMoreW = Math.ceil(moreBtn.getBoundingClientRect().width);
    const labelWidths = new Map();
    for (const c of extraCategories) {
      moreBtn.textContent = c.label + ' ▾';
      labelWidths.set(c.id, Math.max(baseMoreW, Math.ceil(moreBtn.getBoundingClientRect().width)));
    }
    moreBtn.textContent = prevMoreText;
    moreBtn.hidden = prevMoreHidden;
    pillBtns.forEach((b, i) => { b.hidden = prevPillHidden[i]; });
    pillsEl.style.overflow = prevOverflow;
    const cs = getComputedStyle(pillsEl);
    const gap = parseFloat(cs.columnGap || cs.gap) || 4;
    const padX = (parseFloat(cs.paddingLeft) || 0) + (parseFloat(cs.paddingRight) || 0);
    return { pillWidths, baseMoreW, labelWidths, gap, padX, widthKey: `${getComputedStyle(document.documentElement).fontSize}|${window.innerWidth <= 960 ? 'sm' : 'lg'}` };
  }

  function layoutCategoryPills(forceRemeasure = false) {
    const pillsEl = document.getElementById('categoryPills');
    const toolbar = pillsEl?.closest('.deck-toolbar');
    const moreBtn = document.getElementById('btnMoreFilters');
    if (!pillsEl || !toolbar || !moreBtn) return;
    const toolbarW = toolbar.clientWidth;
    if (toolbarW <= 0) return;

    const pillBtns = Array.from(pillsEl.querySelectorAll('.pill-chip[data-cat]'));
    const curKey = `${getComputedStyle(document.documentElement).fontSize}|${window.innerWidth <= 960 ? 'sm' : 'lg'}`;
    if (forceRemeasure || !categoryPillWidthCache || categoryPillWidthCache.widthKey !== curKey) {
      categoryPillWidthCache = measureCategoryPillWidths(pillsEl, pillBtns, moreBtn);
    }
    const cache = categoryPillWidthCache;
    const tcs = getComputedStyle(toolbar);
    const tGap = parseFloat(tcs.columnGap || tcs.gap) || 8;
    const tPadX = (parseFloat(tcs.paddingLeft) || 0) + (parseFloat(tcs.paddingRight) || 0);
    let siblingsW = 0;
    let visibleSiblings = 0;
    for (const child of toolbar.children) {
      if (child === pillsEl) continue;
      const cw = child.getBoundingClientRect().width;
      if (cw > 0) { siblingsW += cw; visibleSiblings++; }
    }
    const availW = Math.max(0, Math.floor(toolbarW - tPadX - siblingsW - tGap * visibleSiblings - 2));

    const totalAll = pillBtns.reduce((s, b, i) => s + (cache.pillWidths.get(b.dataset.cat) || 0) + (i > 0 ? cache.gap : 0), 0);
    const nextOverflow = [];
    if (totalAll + cache.padX > availW) {
      const hidden = new Set();
      for (const catId of COLLAPSIBLE_CAT_ORDER) {
        hidden.add(catId);
        nextOverflow.push(catId);
        const visPills = pillBtns.filter(b => !hidden.has(b.dataset.cat));
        const activeInHidden = hidden.has(state.category);
        const moreW = activeInHidden ? (cache.labelWidths.get(state.category) || cache.baseMoreW) : cache.baseMoreW;
        let used = cache.padX + moreW;
        for (const b of visPills) {
          used += (cache.pillWidths.get(b.dataset.cat) || 0) + cache.gap;
        }
        if (used <= availW) break;
      }
    }

    overflowCategories = nextOverflow;
    const hiddenSet = new Set(nextOverflow);
    for (const b of pillBtns) {
      b.hidden = hiddenSet.has(b.dataset.cat);
    }
    moreBtn.hidden = nextOverflow.length === 0;
    updateProcessCategoryButtons();
  }

  function updateProcessCategoryButtons() {
    document.querySelectorAll('#categoryPills [data-cat]').forEach(b => {
      b.setAttribute('aria-pressed', String(b.dataset.cat === state.category));
    });
    const invBtn = document.getElementById('btnFilterInversion');
    if (invBtn) {
      invBtn.setAttribute('aria-pressed', String(state.category === 'inversion'));
    }
    const moreBtn = document.getElementById('btnMoreFilters');
    if (moreBtn) {
      const hit = extraCategories.find(c => c.id === state.category && inCategoryMenu(c));
      moreBtn.setAttribute('aria-pressed', String(Boolean(hit)));
      moreBtn.textContent = hit ? hit.label + ' ▾' : '更多筛选 ▾';
    }
  }

  function selectSingleCoreFilter(coreIdx, opts = {}) {
    const nextIdx = (typeof coreIdx === 'number' && coreIdx >= 0) ? coreIdx : null;
    if (nextIdx !== null && !canSelectCore(nextIdx)) {
      if (core3D) core3D.selectedCore = null;
      if (!opts.skipSave) showToast(topologyOnly, 'info');
      return Promise.resolve();
    }
    state.coreFilterIndex = nextIdx;
    if (nextIdx !== null || opts.clearCluster) {
      state.clusterFilter = null;
      document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
        b.setAttribute('aria-pressed', String(b.dataset.cluster === 'all'));
      });
      if (core3D) core3D.setFilterMode('all');
    }
    if (core3D) core3D.selectedCore = nextIdx;
    canvasDirty.core = true;
    wake3D();
    updateCoreFilterBadge();
    if (!opts.skipSave) {
      saveWorkspacePatch({
        coreFilterIndex: nextIdx,
        clusterFilter: state.clusterFilter || 'all'
      });
    }
    return requestProcessFilter();
  }

  function setCategory(cat, opts = {}) {
    state.category = cat || 'all';
    if (!opts.preserveRestored) state.restoredFilters.proc = false;
    layoutCategoryPills();
    updateSearchClearButtons();
    if (!opts.skipSave) saveWorkspacePatch({ processCategory: state.category });
    return requestProcessFilter();
  }

  function clearAllProcessFilters() {
    state.search = '';
    state.category = 'all';
    state.clusterFilter = null;
    state.coreFilterIndex = null;
    state.restoredFilters.proc = false;
    const searchEl = document.getElementById('procSearch');
    if (searchEl) searchEl.value = '';
    updateProcessCategoryButtons();
    document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
      b.setAttribute('aria-pressed', String(b.dataset.cluster === 'all'));
    });
    if (core3D) {
      core3D.selectedCore = null;
      core3D.setFilterMode('all');
    }
    canvasDirty.core = true;
    wake3D();
    updateCoreFilterBadge();
    updateSearchClearButtons();
    saveWorkspacePatch({
      processSearch: '',
      processCategory: 'all',
      clusterFilter: 'all',
      coreFilterIndex: null
    }, { immediate: true });
    requestProcessFilter();
  }

  // ---------- Unified DataTable Initialization ----------
  function persistTablePref(tableId, pref) {
    state.settings.tablePrefs = state.settings.tablePrefs || {};
    state.settings.tablePrefs[tableId] = pref;
    return saveLayout('settings.save', {
      tablePrefsVersion: state.settings.tablePrefsVersion || 2,
      tablePrefs: { [tableId]: pref }
    });
  }

  function initTables() {
    const prefs = state.settings.tablePrefs || {};

    tables.process = new DataTableController({
      tableId: 'process',
      tableEl: document.getElementById('procTable'),
      scrollEl: document.getElementById('procTableScroll'),
      colGroupEl: document.getElementById('procColGroup'),
      headRowEl: document.getElementById('procHeadRow'),
      columns: PROCESS_COLUMNS,
      presets: PROCESS_PRESETS,
      defaultSortBy: 'cpu',
      defaultSortDesc: true,
      initialPref: prefs.process,
      onBeforeSort: (colId, thEl) => {
        if ((colId === 'netTotal' || colId === 'netDown' || colId === 'netUp' || colId === 'netLoopback') &&
            !state.isElevated &&
            state.perProcessNetStatus !== 'active') {
          showNetSortElevationPopover(thEl, colId, false);
          return false;
        }
        return true;
      },
      onSortChange: (sortBy, sortDesc) => {
        state.sortBy = sortBy;
        state.sortDesc = sortDesc;
        requestProcessFilter();
      },
      onHiddenSortedFallback: (sortBy, sortDesc, fbCol, prevSortBy) => {
        state.sortBy = sortBy;
        state.sortDesc = sortDesc;
        const prevCol = tables.process?.getColumn?.(prevSortBy);
        showToast(`当前排序列「${prevCol?.label || prevSortBy}」已隐藏，自动按「${fbCol?.label || sortBy}」排序`, 'info');
      },
      onBeforeAutoFit: () => flushTopDirtyProcessRows(60),
      onLayoutChange: () => {
        syncAllProcessRowColumns();
        const nextCols = new Set(getVisibleProcessColumnIds());
        let needHostSync = false;
        for (const colId of SLIMMED_PROCESS_COLS) {
          if (nextCols.has(colId) && !lastVisibleProcessCols.has(colId)) {
            needHostSync = true;
            break;
          }
        }
        if (nextCols.has('ruleBadge') && !lastVisibleProcessCols.has('ruleBadge')) {
          needHostSync = true;
        }
        const nextSpark = nextCols.has('spark');
        lastVisibleProcessCols = nextCols;
        if (needHostSync || nextSpark !== lastIncludeCpuHist) {
          syncHostViewState({ resetStabilizer: false });
        }
      },
      onPersist: persistTablePref
    });

    tables.networkConn = new DataTableController({
      tableId: 'networkConn',
      tableEl: document.getElementById('netConnTable'),
      scrollEl: document.getElementById('netConnTableScroll'),
      colGroupEl: document.getElementById('netConnColGroup'),
      headRowEl: document.getElementById('netConnHeadRow'),
      columns: NET_CONN_COLUMNS,
      defaultSortBy: 'downBytesSec',
      defaultSortDesc: true,
      initialPref: prefs.networkConn,
      onBeforeSort: (colId, thEl) => {
        if ((colId === 'downBytesSec' || colId === 'upBytesSec') &&
            !state.isElevated &&
            state.perProcessNetStatus !== 'active') {
          showNetSortElevationPopover(thEl, colId, true);
          return false;
        }
        return true;
      },
      onSortChange: () => {
        if (Bridge.hasHost()) syncHostViewState({ resetStabilizer: false });
        else if (state.snapshot) renderNetworkView(state.snapshot);
      },
      onHiddenSortedFallback: () => {
        if (Bridge.hasHost()) syncHostViewState({ resetStabilizer: false });
        else if (state.snapshot) renderNetworkView(state.snapshot);
      },
      onLayoutChange: () => state.snapshot && renderNetworkView(state.snapshot),
      onPersist: persistTablePref
    });

    tables.hwCores = new DataTableController({
      tableId: 'hwCores',
      tableEl: document.getElementById('hwCoreTable'),
      scrollEl: document.getElementById('hwCoreTableScroll'),
      colGroupEl: document.getElementById('hwCoreColGroup'),
      headRowEl: document.getElementById('hwCoreHeadRow'),
      columns: HW_CORE_COLUMNS,
      defaultSortBy: 'label',
      defaultSortDesc: false,
      initialPref: prefs.hwCores,
      onSortChange: () => state.snapshot && renderHardwareView(state.snapshot),
      onHiddenSortedFallback: () => state.snapshot && renderHardwareView(state.snapshot),
      onLayoutChange: () => {
        if (!syncingHwCoreTempCol && tables.hwCores) {
          const vis = tables.hwCores.isColumnVisible('tempC');
          if (vis !== lastHwCoreTempColVisible) {
            lastHwCoreTempColVisible = vis;
            state.userForcedHwCoreTempCol = vis;
            state.userHidHwCoreTempCol = !vis;
            state.hwCoreTempAutoHidden = false;
          }
        }
        if (state.snapshot) renderHardwareView(state.snapshot);
      },
      onPersist: persistTablePref
    });
    if (tables.hwCores) {
      lastHwCoreTempColVisible = tables.hwCores.isColumnVisible('tempC');
      if (!lastHwCoreTempColVisible) {
        state.userHidHwCoreTempCol = true;
      }
    }

    tables.hwDisks = new DataTableController({
      tableId: 'hwDisks',
      tableEl: document.getElementById('hwDiskTable'),
      scrollEl: document.getElementById('hwDiskTableScroll'),
      colGroupEl: document.getElementById('hwDiskColGroup'),
      headRowEl: document.getElementById('hwDiskHeadRow'),
      columns: HW_DISK_COLUMNS,
      defaultSortBy: 'drive',
      defaultSortDesc: false,
      initialPref: prefs.hwDisks,
      onSortChange: () => state.snapshot && renderHardwareView(state.snapshot),
      onHiddenSortedFallback: () => state.snapshot && renderHardwareView(state.snapshot),
      onLayoutChange: () => state.snapshot && renderHardwareView(state.snapshot),
      onPersist: persistTablePref
    });

    tables.startup = new DataTableController({
      tableId: 'startup',
      tableEl: document.getElementById('startupTable'),
      scrollEl: document.getElementById('startupTableScroll'),
      colGroupEl: document.getElementById('startupColGroup'),
      headRowEl: document.getElementById('startupHeadRow'),
      columns: STARTUP_COLUMNS,
      defaultSortBy: 'name',
      defaultSortDesc: false,
      initialPref: prefs.startup,
      onSortChange: () => renderStartupTable(),
      onHiddenSortedFallback: () => renderStartupTable(),
      onLayoutChange: () => renderStartupTable(),
      onPersist: persistTablePref
    });

    tables.services = new DataTableController({
      tableId: 'services',
      tableEl: document.getElementById('serviceTable'),
      scrollEl: document.getElementById('serviceTableScroll'),
      colGroupEl: document.getElementById('serviceColGroup'),
      headRowEl: document.getElementById('serviceHeadRow'),
      columns: SERVICE_COLUMNS,
      defaultSortBy: 'status',
      defaultSortDesc: true,
      initialPref: prefs.services,
      onSortChange: () => renderServiceTable(),
      onHiddenSortedFallback: () => renderServiceTable(),
      onLayoutChange: () => renderServiceTable(),
      onPersist: persistTablePref
    });

    tables.spikes = new DataTableController({
      tableId: 'spikes',
      tableEl: document.getElementById('spikeTable'),
      scrollEl: document.getElementById('spikeTableScroll'),
      colGroupEl: document.getElementById('spikeColGroup'),
      headRowEl: document.getElementById('spikeHeadRow'),
      columns: SPIKE_COLUMNS,
      defaultSortBy: 'time',
      defaultSortDesc: true,
      initialPref: prefs.spikes,
      onSortChange: () => state.snapshot && renderSpikesTable(state.snapshot.spikes || []),
      onHiddenSortedFallback: () => state.snapshot && renderSpikesTable(state.snapshot.spikes || []),
      onLayoutChange: () => state.snapshot && renderSpikesTable(state.snapshot.spikes || []),
      onPersist: persistTablePref
    });
  }

  // ---------- Portal Tooltips & Menus Binding ----------
  function getCollapsedNavTooltipText(btn) {
    const label = btn.dataset.navLabel || '';
    const view = btn.dataset.view;
    let badgeText = '';
    if (view === 'overview') badgeText = document.getElementById('badgeProcCount')?.textContent;
    else if (view === 'hardware') badgeText = document.getElementById('badgeCoreCount')?.textContent;
    else if (view === 'network') {
      const c = document.getElementById('badgeNetConn')?.textContent;
      if (c && c !== '—') badgeText = `${c} 连接`;
    } else if (view === 'startup') badgeText = document.getElementById('badgeStartup')?.textContent;
    else if (view === 'governance') badgeText = govEl('badgeGovActive').title;
    else if (view === 'settings') {
      const sp = document.getElementById('badgeSpikes')?.textContent;
      if (sp && sp !== '0') badgeText = `${sp} 波动`;
    }
    return badgeText && badgeText !== '—' ? `${label}（${badgeText}）` : label;
  }

  function bindPortalTooltips() {
    for (const el of [uiRefs.netAdapterSummary, uiRefs.kpiNetMini]) {
      Portal.attachTooltip(el, () => el.textContent + '\n环回只统计系统接口报告的字节，部分本机通信不计入。');
    }
    // 500ms delayed Tooltip for collapsed nav items, health footer, privilege pill and icon-only toggle
    document.querySelectorAll('.nav-item[data-nav-label]').forEach(btn => {
      // The visual label is display:none in the icon rail.
      btn.setAttribute('aria-label', btn.dataset.navLabel);
      const badge = btn.querySelector('.nav-badge');
      if (badge?.id) btn.setAttribute('aria-describedby', badge.id);
      Portal.attachTooltip(btn, () => getCollapsedNavTooltipText(btn), {
        delayMs: 500,
        preferX: 'left',
        preferY: 'bottom',
        shouldShow: () => isRailCollapsed()
      });
    });

    const govBadgeEl = govEl('badgeGovActive');
    if (govBadgeEl) {
      Portal.attachTooltip(govBadgeEl, () => govBadgeEl.title || '智能治理状态', {
        delayMs: 400,
        preferX: 'left',
        preferY: 'bottom',
        shouldShow: () => !isRailCollapsed() && Boolean(govBadgeEl.title)
      });
    }

    const railFooter = document.getElementById('railFooter');
    if (railFooter) {
      Portal.attachTooltip(railFooter, () => {
        const title = document.getElementById('railHealthTitle')?.textContent?.trim() || '系统状态';
        const desc = document.getElementById('railHealthDesc')?.textContent?.trim() || '';
        return [title, desc, '响应度 ' + govEl('railResponse').textContent, govEl('railBalance').textContent,
          '点击回顾压力与尖峰'].filter(Boolean).join(' · ');
      }, {
        delayMs: 500,
        preferX: 'left',
        preferY: 'top',
        shouldShow: () => isRailCollapsed()
      });
    }

    const privPill = document.getElementById('btnPrivilegePill');
    if (privPill) {
      Portal.attachTooltip(privPill, () => {
        if (state.isElevated) {
          return '已开启管理员权限：可执行单进程网速追踪、系统服务启停、所有用户启动项控制及受限进程操作（点击查看详情）';
        }
        if (state.elevationCapability === 'standard_user_no_auto_elevate') {
          return '当前为标准系统账户。点击查看如何以管理员身份重新打开';
        }
        return '当前为标准权限。点击切换为管理员权限运行，解锁单进程实时网速、服务控制与全范围启动项管理';
      }, { delayMs: 500, preferY: 'bottom' });
    }

    const toggleRailBtn = document.getElementById('btnToggleRail');
    if (toggleRailBtn) {
      Portal.attachTooltip(toggleRailBtn, () => isRailCollapsed() ? '展开导航栏' : '收起导航栏', {
        delayMs: 500,
        preferY: 'bottom'
      });
    }

    const selfPill = document.getElementById('selfGuardPill');
    if (selfPill) {
      Portal.attachTooltip(selfPill, () => {
        const s = state.snapshot?.self;
        if (!s) return '正在读取核心程序自身资源占用...';
        return {
          html: '<strong>核心自身资源占用</strong>' + selfTooltipFields(s).map(([id, label, value]) =>
            `<br>${label}：<span id="${id}">${esc(value)}</span>`).join('')
        };
      }, { delayMs: 500, preferY: 'bottom' });
    }

    const memory = document.getElementById('memChamberWrap');
    if (memory) {
      memory.addEventListener('click', () => {
        setHardwareSubTab('memory');
        switchView('hardware');
        document.querySelector('[data-tab="hw-tab-memory"]')?.focus({ preventScroll: true });
      });
      Portal.attachTooltip(memory, memoryTooltip, { delayMs: 500, preferY: 'bottom' });
    }

    const cpuSub = document.getElementById('kpiCpuSub');
    if (cpuSub) {
      Portal.attachTooltip(cpuSub, () => {
        return {
          html: `<strong>CPU 核心指标说明</strong><br>` +
            `· 效用：相对标称基频的实际算力吞吐（可超 100%）<br>` +
            `· 用户：应用程序自身代码消耗的时间片<br>` +
            `· 内核：系统内核服务、内存调度消耗的时间片<br>` +
            `· DPC：驱动延迟过程调用占比（过高常引发音视频卡顿）`
        };
      }, { delayMs: 500, preferY: 'bottom' });
    }
  }

  function openTopViewMenu(anchorEl) {
    const items = [];
    if (window.innerWidth <= 1120) {
      items.push({ info: true, label: selfSummary(state.snapshot?.self, false) });
    }
    const systemMotion = Boolean(rmMediaQuery?.matches);
    items.push(
      ...themeChoices.map(([id, name]) => ({
        label: name, role: 'menuitemradio', checked: currentThemeChoice() === id, onClick: () => chooseTheme(id)
      })),
      { separator: true },
      {
        label: '色觉友好模式',
        checked: state.settings.a11y === 'color-vision',
        onClick: () => saveSettingsPatch({ a11y: state.settings.a11y === 'color-vision' ? 'standard' : 'color-vision' })
      },
      {
        label: systemMotion ? '减弱动效（随系统）' : '减弱动效',
        checked: isReducedMotionEffective(),
        disabled: systemMotion,
        onClick: () => saveSettingsPatch({ reducedMotion: !state.settings.reducedMotion })
      },
      { separator: true },
      { label: '键盘速查', rightText: '?', onClick: () => openShortcuts(anchorEl) }
    );

    const menu = Portal.openMenu({
      anchorEl,
      triggerEl: anchorEl,
      toggle: true,
      focusChecked: true,
      preferY: 'bottom',
      preferX: 'right',
      items
    });
    const note = menu?.querySelector('.portal-menu-info');
    if (note) note.id = 'selfMenuNote';
  }

  function openMoreFiltersMenu(anchorEl) {
    Portal.openMenu({
      anchorEl,
      triggerEl: anchorEl,
      toggle: true,
      preferY: 'bottom',
      preferX: 'left',
      items: extraCategories.filter(inCategoryMenu).map(c => ({
        label: c.label,
        checked: state.category === c.id,
        onClick: () => setCategory(state.category === c.id ? 'all' : c.id)
      }))
    });
  }

  // ---------- Overview Resizer Drag (Bidirectional compact <-> standard with hysteresis) ----------
  function initOverviewResizer() {
    const resizer = document.getElementById('overviewResizer');
    const view = document.getElementById('view-overview');
    if (!resizer || !view) return;

    resizer.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || isOverviewCollapsed()) return;
      e.preventDefault();
      cancelOverviewHeaderMotion(false);
      const startY = e.clientY;
      let lastY = startY;
      const wrap = document.getElementById('overviewTopWrap');
      const startH = wrap ? Math.round(wrap.getBoundingClientRect().height) : (state.settings.overviewHeaderHeightPx || 248);
      const initialMode = getEffectiveHeaderMode();
      const compactH = getCompactOverviewHeightPx();
      const compactEnterH = compactH + 18;
      const standardEnterH = compactH + 30;
      const lastStandardH = (initialMode === 'standard' && startH >= compactEnterH)
        ? clamp(startH, 180, 360)
        : clamp(Number(state.settings.overviewHeaderHeightPx) || 248, 180, 360);
      let currentDragMode = initialMode === 'compact' ? 'compact' : 'standard';
      let dragStandardH = lastStandardH;
      let moved = false;
      let finished = false;
      const pointerId = e.pointerId;

      resizer.classList.add('dragging');
      view.classList.add('is-resizing-header');
      try { resizer.setPointerCapture(pointerId); } catch (_) {}

      const onMove = (me) => {
        if (finished || me.pointerId !== pointerId) return;
        if (!moved && Math.abs(me.clientY - startY) < 4) return;
        moved = true;
        const rawH = Math.round(startH + (me.clientY - startY));
        const stepY = me.clientY - lastY;
        lastY = me.clientY;

        if (currentDragMode === 'standard') {
          if (rawH <= compactEnterH && (stepY < 0 || startH > compactEnterH)) {
            currentDragMode = 'compact';
          } else {
            dragStandardH = clamp(rawH, compactEnterH + 1, 360);
          }
        } else {
          if (rawH >= standardEnterH && stepY >= 0) {
            currentDragMode = 'standard';
            dragStandardH = clamp(rawH, standardEnterH, 360);
          }
        }

        state.settings.overviewHeaderMode = currentDragMode;
        if (currentDragMode === 'standard') {
          state.settings.overviewHeaderHeightPx = dragStandardH;
        }
        applyOverviewHeaderMode({ forceMeasure: true });
      };

      const finish = (fe) => {
        if (finished) return;
        if (fe?.pointerId != null && fe.pointerId !== pointerId) return;
        finished = true;
        resizer.classList.remove('dragging');
        view.classList.remove('is-resizing-header');
        resizer.removeEventListener('pointermove', onMove);
        resizer.removeEventListener('pointerup', finish);
        resizer.removeEventListener('pointercancel', finish);
        resizer.removeEventListener('lostpointercapture', finish);
        try {
          if (resizer.hasPointerCapture?.(pointerId)) resizer.releasePointerCapture(pointerId);
        } catch (_) {}
        if (!moved) return;

        if (currentDragMode === 'compact') {
          state.settings.overviewHeaderHeightPx = lastStandardH;
          applyOverviewHeaderMode({ sync: true, forceMeasure: true });
          saveSettingsPatch({
            overviewHeaderMode: 'compact',
            overviewHeaderHeightPx: lastStandardH
          }, { silent: true });
        } else {
          applyOverviewHeaderMode({ sync: true, forceMeasure: true });
          saveSettingsPatch({
            overviewHeaderMode: 'standard',
            overviewHeaderHeightPx: dragStandardH
          }, { silent: true });
        }
      };

      resizer.addEventListener('pointermove', onMove);
      resizer.addEventListener('pointerup', finish);
      resizer.addEventListener('pointercancel', finish);
      resizer.addEventListener('lostpointercapture', finish);
    });
  }

  // ---------- Main Event Wiring ----------
  function initUI() {
    initUiRefs();
    initLayoutObserver();
    initTables();
    initGovernance();
    bindProcessTableDelegation();
    bindProcScrollLazyPatch();
    window.LixingComponents?.NestedScroll?.mount({
      isReducedMotion: isReducedMotionEffective,
      boundarySelector: '.portal-popover, .portal-menu, .portal-layer, .inspector-drawer'
    });
    bindPortalTooltips();
    initOverviewResizer();

    // Initialize C12 LixingSelect & C19 LixingSwitch
    const selNative = document.getElementById('selIdleDispose');
    const selHost = document.getElementById('selIdleDisposeHost');
    if (selHost && selNative && window.LixingComponents?.Select) {
      const options = Array.from(selNative.options).map(o => ({ value: Number(o.value), label: o.textContent || '' }));
      idleDisposeSelect = new window.LixingComponents.Select(selHost, {
        label: '空闲界面自动释放',
        options,
        value: Number(state.settings.l2IdleDisposeSec),
        onChange: (val) => saveSettingsPatch({ l2IdleDisposeSec: Number(val) })
      });
      selHost.querySelector('[role="combobox"]')?.setAttribute('aria-describedby', 'idleSummary');
    } else if (selNative) {
      selNative.addEventListener('change', (e) => saveSettingsPatch({ l2IdleDisposeSec: Number(e.target.value) }));
    }

    const SwitchCtor = window.LixingComponents?.Switch;
    const elAutoElev = document.getElementById('btnToggleAutoElevate');
    if (elAutoElev && SwitchCtor) {
      switchInstances.autoElevate = new SwitchCtor(elAutoElev, {
        checked: Boolean(state.settings.autoElevateOnManualLaunch),
        onChange: (checked) => {
          if (state.elevationCapability === 'standard_user_no_auto_elevate') return;
          saveSettingsPatch({ autoElevateOnManualLaunch: checked }, {
            success: checked ? '下次手动启动核鉴时将请求管理员权限。' : '手动启动时不再自动请求管理员权限。'
          });
        }
      });
    }
    const elGpu = document.getElementById('btnToggleGpuAccel');
    if (elGpu && SwitchCtor) {
      switchInstances.gpuAccel = new SwitchCtor(elGpu, {
        checked: Boolean(state.settings.hardwareGpuAccel),
        onChange: (checked) => {
          saveSettingsPatch({ hardwareGpuAccel: checked }, {
            success: checked === state.browserHardwareAccel ? '已恢复当前绘制设置。' : '关闭再打开主窗口后生效。'
          });
        }
      });
    }
    const elEffCores = document.getElementById('btnTogglePreferEfficiencyCores');
    if (elEffCores && SwitchCtor) {
      switchInstances.preferEfficiencyCores = new SwitchCtor(elEffCores, {
        checked: state.settings.preferEfficiencyCores !== false,
        onChange: (checked) => {
          if (!hasEfficiencyCores()) return;
          saveSettingsPatch({ preferEfficiencyCores: checked }, {
            success: checked ? '已通过硬亲和将核鉴及子进程锁定在 E 核。' : '已解除 E 核硬亲和限制，恢复全部可用核心调度。'
          });
        }
      });
    }
    const followUp = document.getElementById('btnTrayFollowUp');
    const setFollowUp = checked => saveSettingsPatch({ trayFollowUp: checked }, {
      success: checked ? '托盘出现异常后将短暂观察进程占用。' : '已停止后续观测，已有记录会随时间轴移出。'
    });
    if (SwitchCtor) {
      switchInstances.trayFollowUp = new SwitchCtor(followUp, {
        checked: state.settings.trayFollowUp !== false, onChange: setFollowUp
      });
    } else {
      followUp.addEventListener('click', () => setFollowUp(state.settings.trayFollowUp === false));
    }
    const elNetTrace = document.getElementById('btnToggleNetTraceMode');
    if (elNetTrace && SwitchCtor) {
      switchInstances.netTrace = new SwitchCtor(elNetTrace, {
        checked: state.settings.netTraceMode === 'always_on',
        onChange: (checked) => {
          const nextMode = checked ? 'always_on' : 'tier1_only';
          saveSettingsPatch({ netTraceMode: nextMode }, {
            success: checked ? '已允许在托盘记录进程网速，实际读数取决于采集状态。' : '窗口收起 20 秒后停止记录进程网速。'
          });
        }
      });
    }
    const elMinToTray = document.getElementById('btnToggleMinToTray');
    if (elMinToTray && SwitchCtor) {
      switchInstances.minToTray = new SwitchCtor(elMinToTray, {
        checked: state.settings.minimizeToTrayOnClose !== false,
        onChange: (checked) => {
          saveSettingsPatch({ minimizeToTrayOnClose: Boolean(checked) }, {
            success: checked ? '关闭主窗口后，核鉴将留在系统托盘。' : '关闭主窗口时将退出核鉴。'
          });
        }
      });
    } else if (elMinToTray) {
      elMinToTray.addEventListener('click', () => {
        const next = state.settings.minimizeToTrayOnClose === false;
        saveSettingsPatch({ minimizeToTrayOnClose: next });
        setText('minToTrayStateLabel', next ? '已开启' : '已关闭');
      });
    }

    // Visualizers
    core3D = new Viz.CoreMatrix3D(document.getElementById('canvasCore3D'), {
      onWake: () => { canvasDirty.core = true; wake3D(); },
      onCameraChange: ({ yaw, pitch, zoom, immediate }) => {
        saveWorkspacePatch({ cameraYaw: yaw, cameraPitch: pitch, cameraZoom: zoom }, { immediate: Boolean(immediate) });
      },
      onHover: (coreIdx, mx, my) => {
        refreshCoreTooltip(coreIdx);
        if (tooltipCore === null) return;
        const tip = document.getElementById('core3dTooltip');
        const cvsRect = core3D.canvas.getBoundingClientRect();
        Portal.placeFloatingRect(tip, {
          left: cvsRect.left + mx,
          top: cvsRect.top + my,
          right: cvsRect.left + mx,
          bottom: cvsRect.top + my,
          width: 0,
          height: 0
        }, { mode: 'cursor', offset: 10, pad: 10 });
      },
      onModeChange: () => syncReset3DButton(),
      onSelect: (coreIdx) => selectSingleCoreFilter(coreIdx)
    });
    refreshCoreCursor = window.CoreSpecCorePicker.bindCoreCursor(core3D.canvas, () => state.snapshot?.cpu?.cores,
      index => { refreshCoreTooltip(null); core3D.hoverCore = index; canvasDirty.core = true; wake3D(); },
      index => selectSingleCoreFilter(state.coreFilterIndex === index ? null : index));

    memViz = new Viz.MemoryDualChamberViz(document.getElementById('canvasMemChamber'), {
      onResize: () => { canvasDirty.mem = true; wake3D(); }
    });
    diskViz = new Viz.DiskOscilloscopeViz(document.getElementById('canvasDiskScope'), {
      onResize: () => { canvasDirty.disk = true; wake3D(); }
    });
    netViz = new Viz.NetworkSpectrumViz(document.getElementById('canvasNetSpec'), {
      onResize: () => { canvasDirty.net = true; wake3D(); }
    });

    const timelineCanvas = document.getElementById('timelineCanvas');
    const seek = (offset, timestampMs = 0) => {
      if (offset === state.replayOffsetSec && !timestampMs && (offset || state.streamState !== 'REPLAY')) return;
      if (offset > 0 || timestampMs) enterReplay(offset, timestampMs);
      else exitReplay();
    };
    updateHistoryTools = window.CoreSpecHistory.bind(state, seek, fmtNetRateMbps, showToast, follow => {
      if (state.selectedKey) closeInspectorDrawer(false, !follow || state.streamState === 'REPLAY');
      if (state.activeView !== 'overview') switchView('overview');
      timelineCanvas.focus({ preventScroll: true });
    }, metric => (metric === 'disk' ? diskViz : netViz)?.scopeBounds, async ({ timestampMs, offset, leader }) => {
      if (state.selectedKey) closeInspectorDrawer(false, true);
      if (state.activeView !== 'overview') switchView('overview', { deferProjection: true });
      await enterReplay(Math.max(1, offset || 1), timestampMs || 0);
      if (leader && leader.pid > 0 && instanceTime(leader.createTime)) {
        await locateProcessInList({
          key: leader.key || makeProcessKey(leader.pid, leader.createTime),
          pid: leader.pid,
          createTime: leader.createTime,
          name: leader.name
        });
      }
    });
    document.getElementById('reviewDialog').addEventListener('close', ({ currentTarget }) => {
      // A process row can disappear while the captured comparison is open.
      if (!currentTarget.open && (document.activeElement === document.body || currentTarget.contains(document.activeElement)))
        document.getElementById('btnCmdPalette').focus({ preventScroll: true });
    });
    timelineViz = new Viz.TimelineScrubberViz(timelineCanvas, seek, {
      onResize: () => { canvasDirty.timeline = true; wake3D(); }
    });

    // Hover summary + spike culprit tooltip + T-01 spike marker jump on 60s timeline
    if (timelineCanvas) {
      let pointer = null;
      let lastList;
      const tip = document.getElementById('portalTooltip');
      function showTimelineTooltip(e) {
        const tl = lastList = state.snapshot?.timeline;
        if (!tl || tl.length < 2) { Portal.hideTooltip(); return; }

        const idx = timelineViz.indexAt(e.clientX, tl.length);
        const item = tl[idx];
        if (!item) return;

        const elapsed = (tl[tl.length - 1].timestampMs - item.timestampMs) / 1000;
        const relative = idx === tl.length - 1 ? '最新' : (elapsed > 0 ? '-' + Number(elapsed.toFixed(1)) + 's' : '历史');
        const unit = state.settings.netRateUnit;
        const netTxt = `↓${fmtNetRateMbps(item.netDownMbps, unit)} ↑${fmtNetRateMbps(item.netUpMbps, unit)}`;
        const diskTxt = fmtDiskPair(item.diskReadMbSec, item.diskWriteMbSec);
        const spikeHtml = item.hasSpike && item.spikeLabel
          ? `<br><span style="color:var(--warning);font-weight:700;">▲ 尖峰：${esc(item.spikeLabel)}（点击顶部三角查看记录）</span>`
          : '';

        tip.innerHTML = `<strong>${esc(item.timeLabel)}</strong> (${relative})<br>` +
          `CPU ${cpuPercent(item.cpuTimePct)} · 内存 ${cpuPercent(item.physicalUsedPct)} · 提交 ${cpuPercent(item.commitPct)}<br>` +
          `磁盘 ${diskTxt}<br>网络 ${netTxt}${spikeHtml}`;
        tip.style.display = 'block';
        Portal.placeFloatingRect(tip, {
          left: e.clientX,
          top: e.clientY,
          right: e.clientX,
          bottom: e.clientY,
          width: 0,
          height: 0
        }, { mode: 'cursor', preferY: 'top', offset: 12, pad: 10 });
      }
      refreshTimelineTooltip = () => {
        if (pointer && tip.style.display === 'block' && lastList !== state.snapshot?.timeline) {
          showTimelineTooltip(pointer);
        }
      };
      timelineCanvas.addEventListener('pointermove', e => {
        pointer = { clientX: e.clientX, clientY: e.clientY };
        showTimelineTooltip(pointer);
      });
      timelineCanvas.addEventListener('pointerleave', () => {
        pointer = lastList = null;
        Portal.hideTooltip();
      });

      timelineCanvas.addEventListener('click', (e) => {
        const tl = state.snapshot?.timeline;
        if (!tl || tl.length < 2) return;
        const idx = timelineViz.indexAt(e.clientX, tl.length);
        const hitTick = tl[idx];
        if (!hitTick?.hasSpike || !timelineViz.hitMarker(e, idx, tl.length)) return;
        const spikeTime = hitTick.spikeTimestampMs || hitTick.timestampMs;
        const bestSpike = state.snapshot?.spikes?.find(sp => sp.timestampMs === spikeTime);
        if (bestSpike) {
          if (bestSpike.culpritPid > 0) {
            inspectSpike(bestSpike, timelineCanvas);
          } else {
            showToast('系统级尖峰，未留存同期进程。', 'info');
          }
        } else {
          showToast((hitTick.spikeLabel || '系统级尖峰') + ' · 仅保留摘要', 'info');
        }
      });
    }

    // Timeline metric switcher
    document.querySelectorAll('#timelineMetricSeg [data-metric]').forEach(btn => {
      btn.addEventListener('click', () => {
        const m = btn.dataset.metric;
        state.timelineMetric = m;
        document.querySelectorAll('#timelineMetricSeg [data-metric]').forEach(b => {
          b.setAttribute('aria-pressed', String(b === btn));
        });
        timelineViz?.setMetric(m);
        canvasDirty.timeline = true;
        redrawEventDrivenCanvases();
        saveWorkspacePatch({ timelineMetric: m });
      });
    });

    document.getElementById('btnExitReplay')?.addEventListener('click', () => exitReplay({ resumeLive: true }));
    document.getElementById('streamStatusPill')?.addEventListener('click', (e) => openStreamStatusPopover(e.currentTarget));

    // Topbar controls
    document.getElementById('btnPrivilegePill')?.addEventListener('click', (e) => {
      if (state.isElevated || state.elevationCapability === 'standard_user_no_auto_elevate') {
        openPrivilegePopover(e.currentTarget);
      } else {
        triggerElevatedRelaunch();
      }
    });
    document.getElementById('btnFreeze')?.addEventListener('click', toggleFreeze);
    document.getElementById('btnReset3D')?.addEventListener('click', () => core3D.resetView());
    document.getElementById('btnCmdPalette')?.addEventListener('click', (e) => openCmdPalette(e.currentTarget));
    document.getElementById('btnTopbarQfResume')?.addEventListener('click', (e) => openCmdPalette(e.currentTarget));
    document.getElementById('btnTopbarQfClear')?.addEventListener('click', () => commandPanel?.clearSession?.());
    document.getElementById('btnLocateInList')?.addEventListener('click', () => {
      const p = drawerPresentation(state.selectedProc);
      if (p) locateProcessInList(p);
    });
    document.getElementById('btnQfPrev')?.addEventListener('click', () => commandPanel?.stepSession?.(-1));
    document.getElementById('btnQfNext')?.addEventListener('click', () => commandPanel?.stepSession?.(1));
    document.getElementById('btnQfReopen')?.addEventListener('click', () => {
      if (state.selectedKey) closeInspectorDrawer(false);
      openCmdPalette(document.getElementById('btnCmdPalette'));
    });
    document.getElementById('btnQfClose')?.addEventListener('click', () => commandPanel?.clearSession?.());
    document.getElementById('btnTopViewMenu')?.addEventListener('click', (e) => openTopViewMenu(e.currentTarget));
    document.getElementById('btnSuspendedPill')?.addEventListener('click', (e) => openSuspendedPopover(e.currentTarget));
    document.getElementById('btnFilterInversion')?.addEventListener('click', () => {
      setCategory(state.category === 'inversion' ? 'all' : 'inversion');
    });

    document.getElementById('aboutKeys').onclick = e => openShortcuts(e.currentTarget);
    document.getElementById('aboutReview').onclick = e => {
      e.currentTarget.focus({ preventScroll: true });
      document.getElementById('btnReview').click();
    };
    document.getElementById('aboutFind').onclick = e => openCmdPalette(e.currentTarget);
    document.getElementById('aboutTray').onclick = () => {
      switchView('settings');
      const target = document.querySelector('#trayStyleSeg input:checked');
      target?.closest('.setting-row')?.scrollIntoView({ block: 'center' });
      target?.focus({ preventScroll: true });
    };

    // Overview Header Mode controls & Collapsed strip jumps
    // The view itself mirrors the effective density for layout. It is not a
    // control: a bubbling click there must never persist "auto" as a fixed mode.
    document.querySelectorAll('button[data-header-mode]').forEach(btn => {
      btn.addEventListener('click', () => {
        const mode = btn.dataset.headerMode;
        if (mode !== state.settings.overviewHeaderMode) saveSettingsPatch({ overviewHeaderMode: mode }, { animate: true });
      });
    });

    document.querySelectorAll('.collapsed-metric-btn[data-sort-jump]').forEach(btn => {
      btn.addEventListener('click', () => {
        const colId = btn.dataset.sortJump;
        const procCtrl = tables.process;
        if (!procCtrl) return;
        if (!procCtrl.isColumnVisible(colId)) {
          if (procCtrl.onBeforeSort) {
            const anchorEl = procCtrl.headRowEl?.querySelector(`th[data-col-id="${colId}"]`) || btn;
            if (procCtrl.onBeforeSort(colId, anchorEl, procCtrl) === false) return;
          }
          procCtrl.setColumnVisible(colId, true);
          syncAllProcessRowColumns();
        }
        procCtrl.sortByColumn(colId, btn, true);
      });
      btn.addEventListener('dblclick', () => {
        saveSettingsPatch({ overviewHeaderMode: 'standard' }, { animate: true });
      });
    });

    // Core cluster filter buttons (O-03 mutual exclusion with single-core filter)
    document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(btn => {
      btn.addEventListener('click', () => {
        const cl = btn.dataset.cluster;
        document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => b.setAttribute('aria-pressed', String(b === btn)));
        state.coreFilterIndex = null;
        if (core3D) {
          core3D.selectedCore = null;
          core3D.setFilterMode(cl);
        }
        canvasDirty.core = true;
        wake3D();
        state.clusterFilter = cl === 'all' ? null : cl;
        updateCoreFilterBadge();
        saveWorkspacePatch({ clusterFilter: cl, coreFilterIndex: null });
        if (!state.topology?.clusterFilterSupported && cl !== 'all') showToast(topologyOnly, 'info');
        requestProcessFilter();
      });
    });

    document.getElementById('btnCoreFilterBadge')?.addEventListener('click', () => {
      selectSingleCoreFilter(null, { clearCluster: true });
    });

    // Nav rail & collapse toggle
    const railToggle = document.getElementById('btnToggleRail');
    const dismissOutsideRail = event => {
      if (compactRailOpen && !event.target.closest?.('#navRail')) dismissCompactRail();
    };
    document.addEventListener('pointerdown', dismissOutsideRail, true);
    document.addEventListener('focusin', dismissOutsideRail);
    document.addEventListener('keydown', event => {
      if (compactRailOpen && event.key === 'Escape' && !Portal.hasOpenPopup()) {
        event.preventDefault();
        event.stopPropagation();
        dismissCompactRail();
        railToggle?.focus({ preventScroll: true });
      }
    });
    railToggle?.addEventListener('click', () => {
      if (window.innerWidth < 960) {
        compactRailOpen = !compactRailOpen;
        updateRailLayout(true);
        return;
      }
      state.railCollapsedOverride = !isRailCollapsed();
      updateRailLayout(true);
      saveWorkspacePatch({ railCollapsed: state.railCollapsedOverride });
    });

    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      btn.addEventListener('click', () => switchView(btn.dataset.view));
    });

    // Process search, category pills, more filters, order lock & column config
    document.getElementById('procSearch')?.addEventListener('input', (e) => {
      state.search = e.target.value || '';
      state.restoredFilters.proc = false;
      updateSearchClearButtons();
      saveWorkspacePatch({ processSearch: state.search });
      requestProcessFilter(true);
    });
    document.getElementById('btnClearProcSearch')?.addEventListener('click', () => {
      state.search = '';
      state.restoredFilters.proc = false;
      const el = document.getElementById('procSearch');
      if (el) { el.value = ''; el.focus({ preventScroll: true }); }
      updateSearchClearButtons();
      saveWorkspacePatch({ processSearch: '' }, { immediate: true });
      requestProcessFilter();
    });

    document.querySelectorAll('#categoryPills [data-cat]').forEach(btn => {
      btn.addEventListener('click', () => setCategory(btn.dataset.cat));
    });

    document.getElementById('btnMoreFilters')?.addEventListener('click', (e) => openMoreFiltersMenu(e.currentTarget));
    document.getElementById('btnKeepCoreOnly')?.addEventListener('click', () => {
      state.search = '';
      state.category = 'all';
      state.restoredFilters.proc = false;
      const searchEl = document.getElementById('procSearch');
      if (searchEl) searchEl.value = '';
      layoutCategoryPills();
      updateSearchClearButtons();
      saveWorkspacePatch({ processSearch: '', processCategory: 'all' }, { immediate: true });
      requestProcessFilter();
    });
    document.getElementById('btnClearProcFilters')?.addEventListener('click', clearAllProcessFilters);
    const deckToolbarEl = document.querySelector('.deck-toolbar');
    if (deckToolbarEl && typeof ResizeObserver === 'function') {
      new ResizeObserver(() => layoutCategoryPills()).observe(deckToolbarEl);
    }
    layoutCategoryPills(true);
    document.fonts?.ready?.then(() => layoutCategoryPills(true));
    document.getElementById('btnOrderLockChip')?.addEventListener('click', () => unlockOrderLock(true));
    document.getElementById('btnUnlockNetSpeed')?.addEventListener('click', () => triggerElevatedRelaunch({
      desiredSortBy: 'netTotal',
      desiredSortDesc: true,
      highlightTarget: { kind: 'sort', id: 'netTotal', label: '单进程网速排序' }
    }));

    document.getElementById('btnHwThermalHelp')?.addEventListener('click', (e) => openHwThermalHelpPopover(e.currentTarget));
    const diskModeSegEl = document.getElementById('hwDiskViewModeSeg');
    if (diskModeSegEl && window.LixingComponents?.Segments) {
      diskViewModeCtrl = new window.LixingComponents.Segments(diskModeSegEl, {
        label: '磁盘显示模式', value: state.diskViewMode, activation: 'manual',
        onChange: value => setDiskViewMode(value || 'physical')
      });
    } else if (diskModeSegEl) {
      diskModeSegEl.querySelectorAll('[data-disk-mode]').forEach(btn => {
        btn.addEventListener('click', () => setDiskViewMode(btn.dataset.diskMode));
      });
    }
    const hwTabEl = document.getElementById('hwSubTabSeg');
    if (hwTabEl && window.LixingComponents?.Tabs) {
      tabCtrls.hw = new window.LixingComponents.Tabs(hwTabEl, {
        label: '硬件性能子视图', value: 'hw-tab-' + state.hwSubTab, activation: 'automatic',
        onChange: val => setHardwareSubTab(String(val || '').replace(/^hw-tab-/, ''))
      });
    } else {
      document.querySelectorAll('#hwSubTabSeg [data-hw-tab]').forEach(btn => {
        btn.addEventListener('click', () => setHardwareSubTab(btn.dataset.hwTab));
      });
    }
    document.querySelectorAll('#view-hardware [data-hw-jump]').forEach(btn => {
      btn.addEventListener('click', () => setHardwareSubTab(btn.dataset.hwJump));
    });
    const toggleNetAdaptersBtn = document.getElementById('btnToggleNetAdapters');
    toggleNetAdaptersBtn?.addEventListener('click', () => {
      const grid = document.getElementById('netAdaptersGrid');
      if (!grid) return;
      cancelNetAdapterScroll();
      const previousHeight = grid.getBoundingClientRect().height;
      adapterFold?.cancel();
      grid.querySelectorAll('.adapter-arrival').forEach(el => el.classList.remove('adapter-arrival'));
      const visible = new Set(grid.children);
      state.netShowAllAdapters = !state.netShowAllAdapters;
      if (state.snapshot) renderNetworkView(state.snapshot);
      // Scroll only the card list; let the table follow the same height curve.
      const card = state.netShowAllAdapters
        ? [...grid.children].find(element => !visible.has(element))
        : grid.firstElementChild;
      if (!state.netShowAllAdapters) grid.scrollTop = 0;
      if (!card) return;
      if (state.netShowAllAdapters) revealAdapter(grid,card);
      animateAdapterFold(grid, previousHeight);
      card.classList.add('adapter-arrival');
      const arrival = card.getAnimations().find(a => a.animationName === 'adapter-arrive');
      const clear = () => card.classList.remove('adapter-arrival');
      if (arrival) arrival.finished.then(clear, clear);
      else clear();
    });

    // Column Config Popover triggers for all 6+1 tables
    document.getElementById('btnColumnConfig')?.addEventListener('click', (e) => tables.process?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnHwCoresColConfig')?.addEventListener('click', (e) => tables.hwCores?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnHwDisksColConfig')?.addEventListener('click', (e) => tables.hwDisks?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnNetColumnConfig')?.addEventListener('click', (e) => tables.networkConn?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnStartupColConfig')?.addEventListener('click', (e) => tables.startup?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnServicesColConfig')?.addEventListener('click', (e) => tables.services?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnSpikesColConfig')?.addEventListener('click', (e) => tables.spikes?.openColumnConfigPopover(e.currentTarget));

    // HOVER_LOCKED spanning entire #procTableScroll with 100ms debounce (excludes thead; scrollbar stays locked)
    const procScroll = document.getElementById('procTableScroll');
    if (procScroll) {
      procScroll.addEventListener('pointerenter', (e) => {
        if (e.target && e.target.closest && e.target.closest('thead')) return;
        scheduleHoverLock();
      });
      procScroll.addEventListener('pointermove', (e) => {
        if (e.target && e.target.closest && e.target.closest('thead')) {
          cancelPendingHoverLock();
          scheduleHoverUnlock();
        } else if (state.orderState !== 'HOVER_LOCKED') {
          scheduleHoverLock();
        } else {
          enterHoverLock();
        }
      });
      procScroll.addEventListener('pointerleave', () => {
        cancelPendingHoverLock();
        scheduleHoverUnlock();
      });
    }

    // Delegated row clicks for Network Connections (N-01) and Spikes (T-01)
    const connBody = document.getElementById('netConnTableBody');
    // One pair of listeners for up to 200 rows, not per-cell hover handlers.
    const connTip = { ...PROC_TIP_CELL, preferY: 'top', delayMs: 360 };
    connBody?.addEventListener('pointerover', e => {
      const cell = e.target.closest('[data-conn-tip]');
      if (cell) Portal.triggerTooltip(cell, connTip, e.clientX, e.clientY);
    });
    connBody?.addEventListener('pointerout', e => {
      const cell = e.target.closest('[data-conn-tip]');
      if (cell) Portal.cancelTooltip(cell);
    });
    connBody?.addEventListener('focusin', e => {
      if (e.target.matches('tr[tabindex]')) setConnectionTabStop(e.target);
    });
    connBody?.addEventListener('keydown', e => {
      if (e.target !== netTabStop || govReplay() || e.altKey || e.ctrlKey || e.metaKey || e.isComposing) return;
      const activate = e.key === 'Enter' || e.key === ' ';
      if (!activate && !['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(e.key)) return;
      e.preventDefault();
      e.stopPropagation();
      if (activate) {
        if (!e.repeat) inspectCapturedOwner(e.target._item, e.target);
        return;
      }
      const forward = e.key === 'ArrowDown' || e.key === 'Home';
      const step = forward ? 'nextElementSibling' : 'previousElementSibling';
      let row = e.key === 'Home' ? connBody.firstElementChild : e.key === 'End' ? connBody.lastElementChild : e.target[step];
      while (row && !row.hasAttribute('tabindex')) row = row[step];
      row?.focus({ preventScroll: true });
      row?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    });
    document.getElementById('netConnTableBody')?.addEventListener('click', (e) => {
      if (e.target && e.target.closest && e.target.closest('button, a, input')) return;
      const tr = e.target?.closest?.('tr');
      const item = tr?._item;
      if (!item || !item.pid || item.pid <= 0) return;
      if (tr.hasAttribute('tabindex')) setConnectionTabStop(tr);
      inspectCapturedOwner(item, tr);
    });

    document.getElementById('spikeTableBody')?.addEventListener('click', (e) => {
      if (e.target && e.target.closest && e.target.closest('button, a, input')) return;
      const tr = e.target?.closest?.('tr');
      const item = tr?._item;
      if (!item) return;

      const tl = state.snapshot?.timeline || [];
      const tickIndex = tl.findIndex(t => t.hasSpike && (t.spikeTimestampMs || t.timestampMs) === item.timestampMs);
      const replayOffsetSec = tickIndex >= 0 ? tl.length - 1 - tickIndex : -1;
      const hasReplayTarget = replayOffsetSec >= 0 && replayOffsetSec <= 59;
      const hasCulprit = Boolean(item.culpritPid && item.culpritPid > 0);
      if (!hasReplayTarget && !hasCulprit) {
        showToast('该系统级尖峰不在当前采样窗口内。', 'info');
        return;
      }

      switchView('overview');
      if (hasReplayTarget) {
        const kindMetricMap = { CPU: 'cpu', NET: 'net', MEMORY: 'mem', MEM: 'mem', COMMIT: 'mem', DISK: 'disk' };
        const targetMetric = kindMetricMap[item.kind];
        if (targetMetric && state.timelineMetric !== targetMetric) {
          state.timelineMetric = targetMetric;
          document.querySelectorAll('#timelineMetricSeg [data-metric]').forEach(b => {
            b.setAttribute('aria-pressed', String(b.dataset.metric === targetMetric));
          });
          timelineViz?.setMetric(targetMetric);
          canvasDirty.timeline = true;
          saveWorkspacePatch({ timelineMetric: targetMetric });
        }
        enterReplay(replayOffsetSec, tl[tickIndex].timestampMs);
      }
      if (hasCulprit) {
        inspectSpike(item, tr);
      } else {
        showToast(`已回溯至 ${item.timeLabel || ''} 系统级波动快照`, 'info');
      }
    });

    // Drawer wiring (C25 Tabs)
    document.getElementById('btnCloseDrawer')?.addEventListener('click', () => closeInspectorDrawer(true));
    document.getElementById('drawerBackdrop')?.addEventListener('click', () => closeInspectorDrawer(true));
    document.getElementById('btnRefreshDrawer')?.addEventListener('click', () => refreshSelectedDrawerDetail());
    const drawerTabsEl = document.getElementById('drawerTabs');
    if (drawerTabsEl && window.LixingComponents?.Tabs) {
      tabCtrls.drawer = new window.LixingComponents.Tabs(drawerTabsEl, {
        label: '进程详情页签', value: 'dtab-' + state.drawerTab, activation: 'automatic',
        onChange: val => switchDrawerTab(String(val || '').replace(/^dtab-/, ''))
      });
    } else {
      document.querySelectorAll('.drawer-tab[data-dtab]').forEach(tab => {
        tab.addEventListener('click', () => switchDrawerTab(tab.dataset.dtab));
      });
    }

    // Network view controls
    let netSearchTimer = 0;
    document.getElementById('btnNetElevate')?.addEventListener('click', () => triggerElevatedRelaunch({ activeView: 'network' }));
    document.getElementById('netConnSearch')?.addEventListener('input', (e) => {
      state.netSearch = e.target.value || '';
      state.restoredFilters.net = false;
      updateSearchClearButtons();
      saveWorkspacePatch({ netSearch: state.netSearch });
      clearTimeout(netSearchTimer);
      netSearchTimer = setTimeout(() => {
        if (Bridge.hasHost()) syncHostViewState({ resetStabilizer: false });
        else if (state.snapshot) renderNetworkView(state.snapshot);
      }, 140);
    });
    const clearNetFilters = (keepDomain = false) => {
      state.netSearch = '';
      if (!keepDomain) state.netDomain = 'ALL';
      state.restoredFilters.net = false;
      const el = document.getElementById('netConnSearch');
      if (el) el.value = '';
      document.querySelectorAll('#netDomainPills [data-domain]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.domain === state.netDomain)));
      updateSearchClearButtons();
      saveWorkspacePatch({ netSearch: '', netDomain: state.netDomain }, { immediate: true });
      if (Bridge.hasHost()) syncHostViewState({ resetStabilizer: false });
      else if (state.snapshot) renderNetworkView(state.snapshot);
    };
    document.getElementById('btnClearNetSearch')?.addEventListener('click', () => {
      clearNetFilters(true);
      document.getElementById('netConnSearch')?.focus({ preventScroll: true });
    });
    document.getElementById('btnClearNetFilters')?.addEventListener('click', () => clearNetFilters(false));

    document.querySelectorAll('#netDomainPills [data-domain]').forEach(btn => {
      btn.addEventListener('click', () => {
        state.netDomain = btn.dataset.domain;
        state.restoredFilters.net = false;
        document.querySelectorAll('#netDomainPills [data-domain]').forEach(b => b.setAttribute('aria-pressed', String(b === btn)));
        updateSearchClearButtons();
        saveWorkspacePatch({ netDomain: state.netDomain });
        if (Bridge.hasHost()) syncHostViewState({ resetStabilizer: false });
        else if (state.snapshot) renderNetworkView(state.snapshot);
      });
    });

    // Startup & Services view controls (full-width C25 Tabs)
    const startupTabEl = document.getElementById('startupSubTabs');
    if (startupTabEl && window.LixingComponents?.Tabs) {
      tabCtrls.startup = new window.LixingComponents.Tabs(startupTabEl, {
        label: '启动与服务页签', value: 'startup-tab-' + state.startupSubTab, activation: 'automatic',
        onChange: val => setStartupSubTab(String(val || '').replace(/^startup-tab-/, ''))
      });
    }
    document.getElementById('btnRefreshStartup')?.addEventListener('click', () => loadStartupAndServices({ notify: true, source: state.startupSubTab }));
    document.getElementById('btnHideMsSigned')?.addEventListener('click', (e) => {
      state.hideMsSigned = !state.hideMsSigned;
      e.currentTarget.setAttribute('aria-pressed', String(state.hideMsSigned));
      renderStartupTable();
      renderServiceTable();
    });
    document.getElementById('serviceSearch')?.addEventListener('input', (e) => {
      state.serviceSearch = e.target.value || '';
      state.restoredFilters.service = false;
      updateSearchClearButtons();
      saveWorkspacePatch({ serviceSearch: state.serviceSearch });
      renderStartupTable();
      renderServiceTable();
    });
    const clearServiceFilter = () => {
      state.serviceSearch = '';
      state.restoredFilters.service = false;
      const el = document.getElementById('serviceSearch');
      if (el) el.value = '';
      updateSearchClearButtons();
      saveWorkspacePatch({ serviceSearch: '' }, { immediate: true });
      renderStartupTable();
      renderServiceTable();
    };
    document.getElementById('btnClearServiceSearch')?.addEventListener('click', () => {
      clearServiceFilter();
      document.getElementById('serviceSearch')?.focus({ preventScroll: true });
    });
    document.getElementById('btnClearServiceFilters')?.addEventListener('click', clearServiceFilter);

    for (const button of document.querySelectorAll('#view-about .lx-disclosure')) {
      const panel = document.getElementById(button.getAttribute('aria-controls'));
      const fold = new window.LixingComponents.Disclosure(button, panel, {
        beforeExpand() {
          for (const other of aboutFolds.values()) {
            if (other === fold || !other.expanded) continue;
            // Closing a long, scrolled-past pane with a full-height spring
            // clamps scrollTop on every frame, even after focus leaves the page.
            const area = document.getElementById('mainArea');
            const anchor = button.getBoundingClientRect().top;
            const above = other.button.getBoundingClientRect().bottom <= area.getBoundingClientRect().top;
            other.setExpanded(false, { scroll: false, animate: !above });
            if (above) {
              const dy = button.getBoundingClientRect().top - anchor;
              area.scrollBy({top: dy / (area.currentCSSZoom || 1), behavior:'instant'});
            }
          }
        }
      });
      aboutFolds.set(button.id, fold);
      // Run after the component's click, including when a sibling closed diagnostics.
      button.addEventListener('click', () => {
        const expanded = aboutFolds.get('aboutTechToggle').expanded;
        if (state.aboutTechExpanded === expanded) return;
        state.aboutTechExpanded = expanded;
        saveWorkspacePatch({ aboutTechExpanded: expanded });
      });
    }

    document.getElementById('aboutCopyStats').addEventListener('click', () => {
      const rows = document.querySelectorAll('#aboutTechDisclosureBody .kv-box');
      const lines = Array.from(rows, row =>
        row.querySelector('.kv-label').textContent + '：' + row.querySelector('.kv-val').textContent);
      copyTextWithToast(['核鉴 ' + document.getElementById('aboutVersionTag').textContent, ...lines].join('\n'), '已复制诊断读数');
    });

    // About: Voluntary Support standard QR toggle (dark theme only)
    const supportCardEl = document.getElementById('aboutSupportCard');
    const btnSupportStd = document.getElementById('btnSupportStandard');
    btnSupportStd?.addEventListener('click', () => {
      if (!supportCardEl) return;
      const enabled = supportCardEl.classList.toggle('support-standard');
      btnSupportStd.setAttribute('aria-pressed', String(enabled));
    });

    window.CoreSpecUpdateSession.bind({
      bridge: Bridge, guard: leaveGuard, toast: showToast,
      onLayoutChange: revealAboutFold
    });

    // Settings C07 / C19 / C20 controls (Switch clicks handled directly by LixingComponents.Switch)
    document.querySelectorAll('input[type="radio"][name="autoStartMode"]').forEach(r => {
      r.addEventListener('change', () => {
        if (r.checked) setAutoStartMode(r.value, false);
      });
    });

    document.querySelectorAll('#sampleIntervalPills .lx-range-preset__pill').forEach(btn => {
      btn.addEventListener('click', () => {
        const ms = clamp(Number(btn.dataset.intervalMs) || 1000, 100, 5000);
        saveSettingsPatch({ sampleIntervalMs: ms });
      });
    });

    let intervalSaveTimer = 0;
    const rangeSample = document.getElementById('rangeSampleInterval');
    if (rangeSample) {
      const commitSlider = () => {
        clearTimeout(intervalSaveTimer);
        const ms = sampleSliderDraft;
        sampleSliderDraft = null;
        if (ms === null) return;
        if (ms !== state.settings.sampleIntervalMs) saveSettingsPatch({ sampleIntervalMs: ms });
        else syncSettingsControls();
      };
      rangeSample.addEventListener('input', () => {
        // Older settings replies can settle during this debounce. Never derive
        // the user's pending position from a normalized or rolled-back value.
        sampleSliderDraft = sliderPosToIntervalMs(rangeSample.value);
        syncSettingsControls();
        clearTimeout(intervalSaveTimer);
        intervalSaveTimer = setTimeout(commitSlider, 120);
      });
      rangeSample.addEventListener('change', commitSlider);
      rangeSample.addEventListener('keydown', e => {
        if (e.altKey || e.ctrlKey || e.metaKey) return;
        const step = { ArrowLeft:-50, ArrowDown:-50, ArrowRight:50, ArrowUp:50 }[e.key];
        if (!step) return;
        e.preventDefault();
        sampleSliderDraft = clamp((sampleSliderDraft ?? state.settings.sampleIntervalMs) + step, 100, 5000);
        commitSlider();
      });
    }

    const inputSampleSec = document.getElementById('inputSampleIntervalSec');
    if (inputSampleSec) {
      inputSampleSec.addEventListener('input', () => { sampleTextDirty = true; });
      const commitExact = () => {
        // A native close request can move focus into the confirmation
        // dialog. "Continue editing" must not silently save this field.
        if (document.getElementById('draftDialog').open) return;
        sampleTextDirty = false;
        const ms = clamp(Math.round(inputSampleSec.valueAsNumber * 1000), 100, 5000);
        if (Number.isFinite(ms) && ms !== state.settings.sampleIntervalMs) {
          saveSettingsPatch({ sampleIntervalMs: ms });
        } else inputSampleSec.value = formatSampleSec(state.settings.sampleIntervalMs);
      };
      inputSampleSec.addEventListener('change', () => { if (sampleTextDirty) commitExact(); });
      inputSampleSec.addEventListener('blur', () => {
        if (sampleTextDirty) commitExact();
        else inputSampleSec.value = formatSampleSec(state.settings.sampleIntervalMs);
      });
      inputSampleSec.addEventListener('keydown', (e) => {
        if (e.key === 'Enter' && !e.isComposing && e.keyCode !== 229) {
          e.preventDefault();
          commitExact();
        }
      });
    }

    document.querySelectorAll('input[type="radio"][name="netRateUnit"]').forEach(r => {
      r.addEventListener('change', () => {
        if (r.checked) {
          saveSettingsPatch({ netRateUnit: r.value });
        }
      });
    });

    document.querySelectorAll('input[type="radio"][name="themePreset"]').forEach(r => {
      r.addEventListener('change', () => {
        if (!r.checked) return;
        chooseTheme(r.value);
      });
    });

    document.querySelectorAll('input[type="radio"][name="trayStyle"]').forEach(r => {
      r.addEventListener('change', () => {
        if (r.checked) saveSettingsPatch({ trayStyle: r.value });
      });
    });

    document.getElementById('btnClearCache')?.addEventListener('click', (e) => {
      const clearCache = () => Bridge.invoke('cache.clear')
        .then(res => showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err'));
      if (pendingEditLabels().length) {
        leaveGuard().confirm('cache', clearCache);
        return;
      }
      const anchorEl = e.currentTarget;
      const wrap = document.createElement('div');
      wrap.style.cssText = 'width:280px;display:flex;flex-direction:column;gap:10px;';

      const title = document.createElement('div');
      title.style.cssText = 'font-weight:700;font-size:13px;';
      title.textContent = '确认清理界面缓存？';

      const desc = document.createElement('div');
      desc.style.cssText = 'font-size:12px;color:var(--text-muted);line-height:1.5;';
      desc.textContent = '清理 WebView2 缓存会暂时关闭主窗口。已保存的设置和列配置不变。';

      const actions = document.createElement('div');
      actions.style.cssText = 'display:flex;justify-content:flex-end;gap:6px;';

      const btnCancel = document.createElement('button');
      btnCancel.type = 'button';
      btnCancel.className = 'tool-btn';
      btnCancel.textContent = '取消';
      btnCancel.addEventListener('click', () => {
        Portal.closeAllPopups({ restoreFocus: true });
      });

      const btnConfirm = document.createElement('button');
      btnConfirm.type = 'button';
      btnConfirm.className = 'tool-btn danger';
      btnConfirm.textContent = '确认清理';
      btnConfirm.addEventListener('click', () => {
        Portal.closeAllPopups({ restoreFocus: true });
        leaveGuard().confirm('cache', clearCache);
      });

      actions.append(btnCancel, btnConfirm);
      wrap.append(title, desc, actions);

      Portal.openPopover({
        anchorEl,
        triggerEl: anchorEl,
        toggle: true,
        preferY: 'top',
        preferX: 'right',
        offset: 8,
        pad: 10,
        ariaLabel: '确认清理界面缓存',
        content: wrap
      });
    });

    document.getElementById('btnOpenLogDir')?.addEventListener('click', () => {
      Bridge.invoke('app.openLogDir', {}).then(res => {
        if (res && res.ok) {
          showToast(res.message || '已在资源管理器中打开日志目录', 'ok');
        } else {
          showToast(res?.message || '打开日志目录失败', 'warn');
        }
      }).catch(() => showToast('打开日志目录失败', 'warn'));
    });

    // A native button clicks on *each* repeated Enter keydown, including
    // the next button that acquired focus after a dialog closed. Consume
    // repeats before control-specific key handlers; leave editing, arrows
    // and the first press / keyup (including hold confirmations) intact.
    window.addEventListener('keydown', e => {
      if (!e.repeat || e.key !== 'Enter' || e.isComposing || e.keyCode === 229 ||
          !e.target?.closest?.('button')) return;
      e.preventDefault();
      e.stopPropagation();
    }, true);

    // Global keyboard shortcuts & Strict Esc Consumption Stack
    const focusCurrentViewSearch = () => {
      if (state.selectedKey) closeInspectorDrawer(false);
      if (state.activeView === 'network') {
        const el = document.getElementById('netConnSearch');
        if (el) { el.focus(); el.select?.(); return; }
      } else if (state.activeView === 'governance') {
        const editor = govEl('govEditor');
        if (!editor.hidden) {
          editor.querySelector('.re-target-input')?.focus();
          return;
        }
        if (state.govSubTab === 'logs') {
          const el = govEl('govLogSearch');
          if (el) { el.focus(); el.select?.(); }
          return;
        }
        if (state.govSubTab === 'automation') {
          const el = govEl('govAutoSearch');
          if (el) { el.focus(); el.select?.(); }
          return;
        }
        if (state.govSubTab !== 'rules') setGovSubTab('rules');
        // Switching to rules can restore an existing Rule draft in place of the list.
        const target = editor.hidden ? govEl('govRuleSearch') : editor.querySelector('.re-target-input');
        target?.focus();
        return;
      } else if (state.activeView === 'hardware' && state.hwSubTab === 'gpu') {
        const el = document.querySelector('#hwGpuDetailHost .gpu-proc-search:not(:disabled)');
        if (el && el.getClientRects().length) { el.focus(); el.select(); }
        else openCmdPalette();
        return;
      } else if (state.activeView === 'startup') {
        const el = document.getElementById('serviceSearch');
        if (el) { el.focus(); el.select?.(); return; }
      } else if (state.activeView !== 'overview') {
        switchView('overview');
      }
      const procEl = document.getElementById('procSearch');
      if (procEl) { procEl.focus(); procEl.select?.(); }
    };

    window.addEventListener('keydown', (e) => {
      const activeEl = document.activeElement;
      const inInput = Boolean(
        activeEl && (['INPUT', 'TEXTAREA', 'SELECT'].includes(activeEl.tagName) || activeEl.isContentEditable)
      );
      const isInteractiveFocus = Boolean(
        activeEl && activeEl.closest('input, textarea, select, button, a, summary, [role="button"], [role="switch"], [role="tab"], [role="menuitem"], [role="menuitemcheckbox"], [role="checkbox"], [role="radio"], [role="option"], [role="combobox"], [role="slider"], [role="spinbutton"], [tabindex]:not([tabindex="-1"]), [contenteditable="true"], [contenteditable=""]')
      );
      const isCmdModalOpen = Boolean(document.getElementById('cmdModal')?.open);

      if (e.isComposing || e.keyCode === 229 || e.defaultPrevented) return;
      if (draftGuard?.opened || gov.draftDialog?.opened || gov.backupsDialog?.opened || gov.presetsDialog?.open || gov.renameDialog?.open || document.getElementById('reviewDialog').open || shortcutSheet?.opened) {
        if ((e.ctrlKey || e.metaKey) && ['k', 'f'].includes(e.key.toLowerCase())) e.preventDefault();
        return;
      }
      if (isCmdModalOpen && e.key !== 'Escape') {
        if ((e.ctrlKey || e.metaKey) && ['k', 'f'].includes(e.key.toLowerCase())) {
          e.preventDefault();
          commandPanel.input.focus();
        }
        return;
      }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        openCmdPalette(activeEl);
        return;
      }
      if (e.altKey && !e.ctrlKey && !e.metaKey && (e.key === '[' || e.key === ']')) {
        if (commandPanel?.hasActiveSession?.() && !govReplay()) {
          e.preventDefault();
          commandPanel.stepSession(e.key === ']' ? 1 : -1);
          return;
        }
      }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
        e.preventDefault();
        focusCurrentViewSearch();
        return;
      }

      if (e.key === 'Escape') {
        // 1. Portal Menu / Popover / LixingSelect listbox (ignore exiting visual ghosts)
        const hasRealPopup = Boolean(document.querySelector(
          '.portal-popover, .portal-menu, .lx-popover:not([hidden]):not(.lx-exit-visual), .lx-listbox:not([hidden]):not(.lx-exit-visual)'
        ));
        if (hasRealPopup && Portal.hasOpenPopup()) {
          e.preventDefault();
          Portal.closeAllPopups({ restoreFocus: true });
          return;
        }
        // 2. Ctrl+K Command Palette
        if (isCmdModalOpen) {
          e.preventDefault();
          closeCmdPalette(true);
          return;
        }
        // 3. Process Inspector Drawer
        if (state.selectedKey) {
          e.preventDefault();
          closeInspectorDrawer(true);
          return;
        }
        // 3.5. Governance rule editor (C29 discard guard when dirty)
        if (state.activeView === 'governance' && gov.editor && gov.editor.tab === state.govSubTab) {
          // Inside the target combobox input, first Esc exits combobox focus rather than discarding the form.
          if (activeEl?.matches?.('.re-target-input')) {
            e.preventDefault();
            activeEl.blur();
            return;
          }
          e.preventDefault();
          if (gov.editor.hasEdits()) {
            confirmDiscardGovEditor(() => closeGovEditor());
          } else {
            closeGovEditor();
          }
          return;
        }
        // 4. Exit REPLAY mode (G-02: preserve FROZEN if entered while paused)
        if (state.streamState === 'REPLAY') {
          e.preventDefault();
          exitReplay();
          return;
        }
      }

      if (inInput || e.ctrlKey || e.altKey || e.metaKey) return;

      if (e.key === '?' || e.key === '？') {
        e.preventDefault();
        if (!e.repeat) openShortcuts(activeEl);
      } else if (e.code === 'Space') {
        if (isCmdModalOpen || isInteractiveFocus || Portal.hasOpenPopup()) return;
        e.preventDefault();
        if (!e.repeat) toggleFreeze();
      } else if (e.key === '/') {
        e.preventDefault();
        focusCurrentViewSearch();
      } else if (e.key >= '1' && e.key <= '7') {
        const views = ['overview', 'hardware', 'network', 'startup', 'governance', 'settings', 'about'];
        switchView(views[Number(e.key) - 1]);
      } else if (e.key === '[') {
        const maxOff = (state.snapshot?.timeline?.length || 0) - 1;
        if (state.replayOffsetSec < maxOff) enterReplay(state.replayOffsetSec + 1);
      } else if (e.key === ']') {
        if (state.streamState === 'REPLAY') {
          if (state.replayOffsetSec <= 1) exitReplay();
          else enterReplay(state.replayOffsetSec - 1);
        }
      }
    });

    // System theme & reduced-motion live media listeners
    if (window.matchMedia) {
      const mql = window.matchMedia('(prefers-color-scheme: light)');
      const refreshContrast = () => applyTheme(state.settings.palette, state.settings.theme,
        state.settings.a11y, state.settings.reducedMotion, { sync: true, force: true });
      const onMediaTheme = () => {
        if (state.settings.themeFollowMode === 'system') {
          state.effectiveTheme = mql.matches ? 'light' : 'dark';
          applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
        } else if (contrast.matches) refreshContrast();
      };
      contrast.addEventListener('change', refreshContrast);
      if (typeof mql.addEventListener === 'function') mql.addEventListener('change', onMediaTheme);
      else if (typeof mql.addListener === 'function') mql.addListener(onMediaTheme);

      if (rmMediaQuery) {
        const onMediaRm = () => {
          applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true, force: true });
          updateMeterTransitionMs();
        };
        if (typeof rmMediaQuery.addEventListener === 'function') rmMediaQuery.addEventListener('change', onMediaRm);
        else if (typeof rmMediaQuery.addListener === 'function') rmMediaQuery.addListener(onMediaRm);
      }
    }

    // Resize listener (layout + canvas + rail + overview header mode)
    let resizeTimer = 0;
    window.addEventListener('resize', () => {
      // A resize already reflected in this tick's measurements can dispatch
      // just before the first animation frame. Only stop a fold in flight.
      if (adapterFold?.currentTime > 0) adapterFold.cancel();
      cancelOverviewHeaderMotion(false);
      updateRailLayout();
      applyOverviewHeaderMode({ forceMeasure: true });
      layoutCategoryPills();
      clearTimeout(resizeTimer);
      resizeTimer = setTimeout(() => {
        markAllCanvasesDirty();
        layoutCategoryPills();
        wake3D({ forceMeasure: true, forceText: true });
        Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
      }, 80);
    });

    // Visibility and host activation can arrive in either order.
    let pendingHideReport;
    function reportSuspension(ticket) {
      const hidden = document.hidden;
      pendingHideReport = hidden ? null : ticket;
      Bridge.invoke('ui.suspending', { ...ticket, hidden });
    }

    let resumePopupFocus;
    function restorePopupFocus() {
      if (!resumePopupFocus || document.hidden || state.lifecyclePaused) return;
      const restore = resumePopupFocus;
      resumePopupFocus = null;
      if (document.hasFocus() && document.activeElement === document.body) restore();
    }

    document.addEventListener('visibilitychange', () => {
      if (document.hidden) {
        cancelAboutScroll();
        stopOverviewAnimRaf();
        if (pendingHideReport) reportSuspension(pendingHideReport);
      } else {
        const hadFull = pendingHiddenFull;
        const hadFast = pendingHiddenFast;
        pendingHiddenFull = pendingHiddenFast = false;
        markAllCanvasesDirty();
        if (hadFull && state.snapshot) {
          if (hadFast) liveSamples.projectRates(state.snapshot);
          onTelemetrySnapshot(state.snapshot, false, { forceTextUpdate: true });
        } else if (hadFast && state.snapshot) {
          const activeSnap = state.snapshot;
          renderRailHealth(activeSnap);
          if (state.activeView === 'overview') {
            updateOverviewKpis(activeSnap, { updateText: true });
            flushVisibleDirtyProcessRows(true);
          } else if (state.activeView === 'hardware') {
            patchHardwareFromFast(activeSnap, true);
            renderVisibleDiskRows(activeSnap);
          } else if (state.activeView === 'network') {
            renderNetworkView(activeSnap);
          }
          if (state.selectedKey && state.selectedProc) {
            patchOpenDrawerLiveNumbers(state.selectedProc, true);
          }
        } else {
          flushVisibleDirtyProcessRows(true);
        }
        wake3D({ sync: true, forceText: true });
        restorePopupFocus();
      }
    });

    window.addEventListener('pagehide', () => {
      flushPendingWorkspacePatch();
      Object.values(tables).forEach(t => t?.flushPersist?.());
      stopOverviewAnimRaf();
      clearServiceRefreshTimers();
    });

    // The verifier supplies counters only for its live sampling test.
    const liveStats = window.__installCoreSpecChecks?.counters;

    Bridge.on('telemetry', (msg) => {
      if (msg?.data?.isReplay && state.streamState !== 'REPLAY') return;
      if (msg?.activeView && msg.activeView !== state.activeView) return;
      if (msg?.data) {
        liveStats?.full(msg.data);
        const isForce = msg.forceRefresh === true;
        if (state.streamState === 'LIVE' || (isForce && state.streamState !== 'REPLAY')) {
          try {
            onTelemetrySnapshot(msg.data, !isForce && state.streamState === 'LIVE', {
              incomingFrame: true,
              forceTextUpdate: isForce,
              timelineUnchanged: msg.timelineUnchanged === true
            });
          } catch (err) {
            liveStats?.error(err);
            throw err;
          }
        }
      }
    });

    Bridge.on('telemetry.fast', (msg) => {
      if (msg?.activeView && msg.activeView !== state.activeView) return;
      if (msg?.data) {
        liveStats?.fast(msg.data);
        try {
          onFastTelemetry(msg.data);
        } catch (err) {
          liveStats?.error(err);
          throw err;
        }
      }
    });

    function acceptHostPause(paused) {
      if (typeof paused !== 'boolean') return;
      const changed = paused !== state.backendPaused;
      if (paused && !state.backendPaused) interruptLiveScopes();
      state.backendPaused = paused;
      if (state.streamState !== 'REPLAY') state.streamState = paused ? 'FROZEN' : 'LIVE';
      if (changed) resetReadoutClocks(paused);
      // In replay, Esc returns to the current host state, not the state at entry.
      updateStreamBadge();
      updateAboutDiagnostics();
    }
    Bridge.on('icons.ready', (msg) => {
      if (Icons && Array.isArray(msg?.keys)) Icons.markReadyKeys(msg.keys);
    });
    Bridge.on('telemetry.paused', msg => acceptHostPause(msg?.isPaused));

    Bridge.on('settings.externalChanged', (msg) => {
      if (typeof msg?.settingsSessionOnly === 'boolean') settingsSessionNotice(msg.settingsSessionOnly);
      const rawSettings = msg?.settings || msg?.data || (msg && !('isPaused' in msg || 'paused' in msg) ? msg : null);
      if (rawSettings && typeof rawSettings === 'object') {
        const prevInterval = state.settings.sampleIntervalMs;
        const prevUnit = state.settings.netRateUnit;
        const prevPalette = state.settings.palette;
        const prevTheme = state.settings.theme;
        const prevA11y = state.settings.a11y;
        const prevRm = state.settings.reducedMotion;
        const prevFollow = state.settings.themeFollowMode;

        const changedFields = Array.isArray(msg?.changedFields) ? new Set(msg.changedFields) : null;
        const L2_LAYOUT_PROTECTED_KEYS = new Set([
          'tablePrefs', 'tablePrefsVersion', 'overviewHeaderMode', 'overviewHeaderHeightPx', 'workspace'
        ]);
        const patch = {};
        for (const [k, v] of Object.entries(rawSettings)) {
          if (v === undefined) continue;
          if (changedFields) {
            if (changedFields.has(k)) patch[k] = v;
          } else if (!L2_LAYOUT_PROTECTED_KEYS.has(k)) {
            patch[k] = v;
          }
        }

        if (Object.keys(patch).length > 0) {
          settingWrites.accept(patch);
          Object.assign(state.settings, patch);
          const visualChanged = prevPalette !== state.settings.palette
            || prevTheme !== state.settings.theme
            || prevA11y !== state.settings.a11y
            || prevRm !== state.settings.reducedMotion
            || prevFollow !== state.settings.themeFollowMode;
          if (visualChanged) {
            applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true, force: true });
          }
          if (Object.prototype.hasOwnProperty.call(patch, 'overviewHeaderMode') || Object.prototype.hasOwnProperty.call(patch, 'overviewHeaderHeightPx')) {
            applyOverviewHeaderMode({ sync: true });
          }
          syncSettingsControls();
          updateMeterTransitionMs();
          updateStreamBadge();
          if (state.snapshot && (prevInterval !== state.settings.sampleIntervalMs || prevUnit !== state.settings.netRateUnit)) {
            onTelemetrySnapshot(state.snapshot, false, { forceTextUpdate: true });
          }
        }
      }
      const extPaused = typeof msg?.isPaused === 'boolean' ? msg.isPaused
        : (typeof msg?.paused === 'boolean' ? msg.paused : null);
      acceptHostPause(extPaused);
    });

    Bridge.on('autostart.changed', (msg) => {
      autoStartRevision++;
      const nextObj = msg?.autoStartStatus || msg?.autoStart || msg?.data;
      if (nextObj && typeof nextObj === 'object') {
        state.autoStart = nextObj;
        syncSettingsControls();
      } else if (msg && (typeof msg.enabled === 'boolean' || typeof msg.mode === 'string')) {
        state.autoStart = {
          ...(state.autoStart || {}),
          ...(typeof msg.enabled === 'boolean' ? { enabled: msg.enabled } : {}),
          ...(typeof msg.mode === 'string' ? { mode: msg.mode } : {})
        };
        syncSettingsControls();
      }
    });

    Bridge.on('window.closeCheck', msg => {
      if (!state.lifecyclePaused) leaveGuard().request(msg);
    });
    Bridge.on('window.closeCancel', msg => draftGuard?.cancel(msg.id));

    function retireNetworkView(msg) {
      if (!drawerNetwork.retire(msg.focusEpoch) || govReplay()) return;
      // Clear the dormant DOM before WebView can present it on restore.
      patchDrawerNetLive(state.selectedProc, state.snapshot);
    }
    Bridge.on('network.retired', retireNetworkView);
    const onLifecycle = (msg) => {
      pendingHideReport = null;
      state.lifecyclePaused = msg.state === 'paused';
      if (state.lifecyclePaused) {
        retireNetworkView(msg);
        cancelNetAdapterScroll();
        adapterFold?.cancel();
        cancelAboutScroll();
        draftGuard?.cancel();
        resumePopupFocus = Portal.closeAllPopups({ deferFocus: true });
        flushPendingWorkspacePatch();
        Object.values(tables).forEach(t => t?.flushPersist?.());
        stopOverviewAnimRaf();
        clearServiceRefreshTimers();
        // Report the draft bit even if the host message beat visibilitychange.
        // A later visibility update must refer to the same edit snapshot.
        if (msg.suspensionId) {
          const hasEdits = pendingEditLabels().length !== 0;
          reportSuspension({ id: msg.suspensionId, hasEdits });
        }
      } else {
        acceptHostPause(msg.isPaused);
        redrawEventDrivenCanvases();
        wake3D({ sync: true, forceText: true });
        restorePopupFocus();
      }
    };
    Bridge.on('lifecycle', onLifecycle);
    Bridge.on('host.lifecycle', onLifecycle);

    const onSystemThemeChanged = (msg) => {
      if (msg.effectiveTheme) state.effectiveTheme = msg.effectiveTheme;
      if (state.settings.themeFollowMode === 'system') {
        applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
      }
    };
    Bridge.on('systemThemeChanged', onSystemThemeChanged);
    Bridge.on('host.themeChanged', onSystemThemeChanged);

    Bridge.on('focusLoad', async msg => {
      const timestamp = Number(msg?.timestampMs);
      if (!Number.isSafeInteger(timestamp) || timestamp <= 0) return;
      const seq = ++trayTargetSeq;
      closeCmdPalette();
      shortcutSheet?.close();
      // A reused browser may have been hidden throughout the incident.
      // Refresh the ring, preserving its view, pause state and filters.
      const reply = await syncHostViewState();
      // Closing C29 leaves an inert visual clone while its exit motion plays.
      if (seq !== trayTargetSeq || document.querySelector('dialog[open]:not(#reviewDialog):not(.lx-exit-visual)')) return;
      if (!reply?.ok) return showToast('未能取得最新采样，请稍后再试。', 'warn');
      updateHistoryTools.openFromStatus(document.activeElement, timestamp);
    });
    Bridge.on('focusProcess', async msg => {
      const seq = ++trayTargetSeq;
      // When reusing a suspended browser, the requested live instance wins
      // over a previous search or review. Ordinary reopens keep that context.
      await Promise.resolve();
      if (seq !== trayTargetSeq) return;
      if (msg?.pid === 0) return openProcessByPid(0);
      const ct = instanceTime(msg?.createTime);
      if (!Number.isSafeInteger(msg?.pid) || msg.pid < 1 || !ct)
        return showToast('未能确认快览中该进程的创建时间，请重新选择。', 'info');
      closeCmdPalette();
      shortcutSheet?.close();
      updateHistoryTools?.closeReview();
      if (govReplay()) {
        if (state.selectedKey) closeInspectorDrawer(false, true);
        if (state.streamState === 'REPLAY') await exitReplay();
        else await syncHostViewState();
        if (seq !== trayTargetSeq || govReplay()) return;
      }
      const switched = state.activeView !== 'overview';
      if (switched) switchView('overview', { deferProjection: true });
      // The drawer sends the complete view and selection together. If the
      // target has already exited, still tell the host about the new view.
      const opened = openProcessByPid(msg.pid, ct, msg.name || '', null, { tab:'overview' });
      if (switched && !opened) syncHostViewState();
    });

    // Only the isolated verification host provides this one-shot installer.
    window.__installCoreSpecChecks?.({
      Bridge, GOV_TABS, Portal, SHIELD_HOLLOW_SVG, Viz,
      applyFastNetRate, applyTheme, canSelectCore, closeCmdPalette, closeInspectorDrawer,
      enterReplay, exitReplay, fmtSampleIntervalLabel, highlightLocatedElement, locateProcessInList,
      normalizeCreateTime, onFastTelemetry, onTelemetrySnapshot, openCmdPalette, openInspectorDrawer,
      openProcessByPid, parseBigIntSafe, patchProcessTable, persistTablePref, renderDrawerTabContent,
      renderHardwareDisksSection, renderHardwareGpuSection, rmMediaQuery, ruleCreationEligibility,
      saveSettingsPatch, saveWorkspacePatch, selectSingleCoreFilter, setGovSubTab, setHardwareSubTab,
      setStartupSubTab, setText, state, switchDrawerTab, switchView, syncHostViewState,
      syncLocalSuspendedLedger, syncQuickFindSessionUi, syncSettingsControls, tables, toggleFreeze,
      updateCoreFilterBadge, updateMeterTransitionMs, updateProcessCategoryButtons, updateSearchClearButtons,
      updateStreamBadge, updateSuspendedPill,
      get core3D() { return core3D; },
      get commandPanel() { return commandPanel; },
      get gpuCtrl() { return gpuCtrl; },
      get lastDrawerControlPromise() { return lastDrawerControlPromise; },
      get lastInspectPromise() { return lastInspectPromise; },
      get hasInitialTelemetryPainted() { return hasInitialTelemetryPainted; },
      set hasInitialTelemetryPainted(value) { hasInitialTelemetryPainted = value; }
    });

    // Bootstrap handshake with native host
    updateRailLayout();
    applyOverviewHeaderMode();
    updateStreamBadge();
    updatePrivilegePill();

    let bootFinished = false;
    function finishBootLoading() {
      if (bootFinished) return;
      bootFinished = true;
      const shell = document.getElementById('appShell');
      if (shell) shell.setAttribute('data-boot-state', 'ready');
      const procOverlay = document.getElementById('procLoadingOverlay');
      if (procOverlay) procOverlay.hidden = true;
      requestAnimationFrame(() => {
        requestAnimationFrame(() => {
          Bridge.invoke('ui.firstPaint');
        });
      });
    }

    Bridge.invoke('ui.ready').then(res => {
      if (!res.ok || !res.data) {
        finishBootLoading();
        return;
      }
      const data = res.data;

      if (Icons && Array.isArray(data.readyIconKeys)) {
        Icons.markReadyKeys(data.readyIconKeys);
      }
      if (data.settings) {
        Object.assign(state.settings, data.settings);
        settingWrites.accept(data.settings);
      }
      state.browserHardwareAccel = typeof data.browserHardwareAccel === 'boolean' ? data.browserHardwareAccel : null;
      settingsSessionNotice(data.settingsSessionOnly);
      if (data.autoStartStatus || data.autoStart) {
        state.autoStart = data.autoStartStatus || data.autoStart;
      }
      if (data.elevationCapability) {
        state.elevationCapability = data.elevationCapability;
      }
      if (typeof data.isElevated === 'boolean') state.isElevated = data.isElevated;
      if (typeof data.selfSessionId === 'number' && Number.isFinite(data.selfSessionId)) state.selfSessionId = data.selfSessionId;
      if (data.perProcessNetStatus) state.perProcessNetStatus = data.perProcessNetStatus;
      if (data.perProcessNetError) state.perProcessNetError = data.perProcessNetError;
      if (data.effectiveTheme) state.effectiveTheme = data.effectiveTheme;
      state.topology = data.topology || null;
      acceptGovernance(data.governance);

      if (data.appVersion) {
        const verLabel = 'v' + String(data.appVersion).replace(/^v/i, '');
        setText('aboutVersionTag', verLabel);
        setText('aboutUpdateVersionTag', verLabel);
      }
      if (data.updateCertificateFingerprint) {
        const fp = String(data.updateCertificateFingerprint);
        const fpEl = document.getElementById('aboutCertFingerprintTag');
        if (fpEl) {
          fpEl.textContent = `证书指纹 ${fp.slice(0, 8)}…${fp.slice(-6)}`;
          fpEl.title = `内置发布证书 SHA-256 指纹：${fp}`;
        }
      }
      const hc = data.handoffContext && data.handoffContext.fromHandoff ? data.handoffContext : null;
      const ws = data.workspace && typeof data.workspace === 'object' ? data.workspace : null;
      const initPaused = typeof data.isPaused === 'boolean' ? data.isPaused : Boolean(hc?.wasPaused);
      state.backendPaused = initPaused;
      state.streamState = initPaused ? 'FROZEN' : 'LIVE';

      updatePrivilegePill();
      updateSuspendedPill(
        typeof data.suspendedLedgerCount === 'number' ? data.suspendedLedgerCount : (data.suspendedLedger?.length || 0),
        data.suspendedLedger || []
      );

      // Apply persisted table preferences for all 6+1 tables
      const tablePrefs = state.settings.tablePrefs || {};
      let sortFellBackOnLoad = false;
      Object.entries(tables).forEach(([id, ctrl]) => {
        if (tablePrefs[id]) {
          const prevSort = tablePrefs[id].sortBy;
          ctrl.applyPref(tablePrefs[id], { silent: true });
          if ((id === 'process' || id === 'networkConn') && prevSort && ctrl.sortBy !== prevSort) {
            sortFellBackOnLoad = true;
          }
        }
      });
      if (tables.hwCores) {
        lastHwCoreTempColVisible = tables.hwCores.isColumnVisible('tempC');
        state.userHidHwCoreTempCol = !lastHwCoreTempColVisible;
      }
      if (rowDomMap.size > 0) {
        syncAllProcessRowColumns();
      }
      lastIncludeCpuHist = isSparkColumnVisible();
      lastVisibleProcessCols = new Set(getVisibleProcessColumnIds());

      // Strict 3-tier merge: ElevatedHandoffSnapshot (hc) > WorkspaceState (ws) > defaults
      // Note: When hc != null, hc-owned fields NEVER fall back to ws even if empty string or null.
      state.search = hc ? (hc.search ?? '') : (ws?.processSearch ?? '');
      const searchEl = document.getElementById('procSearch');
      if (searchEl) searchEl.value = state.search;

      state.category = hc ? (hc.category || 'all') : (ws?.processCategory || 'all');
      updateProcessCategoryButtons();

      const rawCluster = hc ? hc.clusterFilter : ws?.clusterFilter;
      state.clusterFilter = (rawCluster && rawCluster !== 'all') ? rawCluster : null;
      document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
        b.setAttribute('aria-pressed', String(b.dataset.cluster === (state.clusterFilter || 'all')));
      });
      if (core3D) core3D.setFilterMode(state.clusterFilter || 'all');

      const rawCoreIdx = hc ? hc.coreFilterIndex : ws?.coreFilterIndex;
      state.coreFilterIndex = !state.clusterFilter && canSelectCore(rawCoreIdx) ? rawCoreIdx : null;
      if (core3D) core3D.selectedCore = state.coreFilterIndex;

      state.netDomain = ((hc ? hc.netDomain : ws?.netDomain) || 'ALL').toUpperCase();
      document.querySelectorAll('#netDomainPills [data-domain]').forEach(b => {
        b.setAttribute('aria-pressed', String(b.dataset.domain === state.netDomain));
      });

      state.netSearch = hc ? (hc.netSearch ?? '') : (ws?.netSearch ?? '');
      const netSearchEl = document.getElementById('netConnSearch');
      if (netSearchEl) netSearchEl.value = state.netSearch;

      state.serviceSearch = hc ? (hc.serviceSearch ?? '') : (ws?.serviceSearch ?? '');
      const svcSearchEl = document.getElementById('serviceSearch');
      if (svcSearchEl) svcSearchEl.value = state.serviceSearch;

      const rawTab = ((hc ? hc.drawerTab : (data.sessionRestore?.drawerTab || ws?.drawerTab)) || 'overview').toLowerCase();
      const tabMap = { actions: 'overview', details: 'diag' };
      const normTab = tabMap[rawTab] || rawTab;
      if (['overview', 'affinity', 'net', 'svc', 'files', 'diag'].includes(normTab)) {
        state.drawerTab = normTab;
      }
      state.pendingHighlightTarget = hc ? (hc.highlightTarget || null) : null;
      if (state.pendingHighlightTarget?.kind === 'process') {
        const stamp = instanceTime(hc.selectedCreateTime);
        const key = makeProcessKey(hc.selectedPid, stamp);
        const id = hc.highlightTarget.id;
        state.pendingHighlightTarget = stamp && (id === String(hc.selectedPid) || id === key)
          ? {...hc.highlightTarget, id:key} : null;
      }

      // Cold-start restored filter indicators (only on non-handoff cold restore when filters are non-default)
      if (!hc) {
        state.restoredFilters.proc = Boolean(state.search || state.category !== 'all');
        state.restoredFilters.net = Boolean(state.netSearch || state.netDomain !== 'ALL');
        state.restoredFilters.service = Boolean(state.serviceSearch);
      } else {
        state.restoredFilters.proc = false;
        state.restoredFilters.net = false;
        state.restoredFilters.service = false;
      }
      updateSearchClearButtons();

      // Workspace-only UI state restoration
      if (ws) {
        if (typeof ws.railCollapsed === 'boolean') {
          state.railCollapsedOverride = ws.railCollapsed;
          updateRailLayout();
        }
        if (['cpu', 'net', 'mem', 'disk'].includes(ws.timelineMetric)) {
          state.timelineMetric = ws.timelineMetric;
          document.querySelectorAll('#timelineMetricSeg [data-metric]').forEach(b => {
            b.setAttribute('aria-pressed', String(b.dataset.metric === state.timelineMetric));
          });
          timelineViz?.setMetric(state.timelineMetric);
        }
        if (core3D && (Number.isFinite(ws.cameraYaw) || Number.isFinite(ws.cameraPitch) || Number.isFinite(ws.cameraZoom))) {
          core3D.setCamera(ws.cameraYaw, ws.cameraPitch, ws.cameraZoom, true);
        }
        if (typeof ws.aboutTechExpanded === 'boolean') {
          state.aboutTechExpanded = ws.aboutTechExpanded;
          aboutFolds.get('aboutTechToggle').setExpanded(ws.aboutTechExpanded, { animate: false, scroll: false });
        }
      }
      const rawHwSubTab = (hc ? hc.hardwareSubTab : ws?.hardwareSubTab) || 'all';
      setHardwareSubTab(rawHwSubTab, { skipSave: true });
      if (ws?.diskViewMode === 'logical' || ws?.diskViewMode === 'physical') {
        setDiskViewMode(ws.diskViewMode, { skipSave: true });
      }
      setGovSubTab(hc?.governanceSubTab ?? ws?.governanceSubTab, { skipSave: true });

      // Handle initial view & sort restoration
      const targetView = hc ? (hc.activeView || data.initialView || 'overview') : (data.initialView || ws?.activeView || 'overview');
      const hasNonDefaultView = targetView && targetView !== 'overview';
      const targetSortBy = hc ? (hc.sortBy || data.initialSortBy) : data.initialSortBy;
      const targetSortDesc = typeof hc?.sortDesc === 'boolean' ? hc.sortDesc : data.initialSortDesc;
      const hasHandoffSort = (targetSortBy && targetSortBy !== 'cpu') || targetSortDesc === false;

      if (tables.process) {
        if (hc?.highlightTarget?.kind === 'sort' && hc.highlightTarget.id) {
          if (tables.process.setColumnVisible?.(hc.highlightTarget.id, true)) {
            syncAllProcessRowColumns();
            lastVisibleProcessCols = new Set(getVisibleProcessColumnIds());
          }
        }
        const canUseTargetSort = Boolean(targetSortBy && (hc || tables.process.isColumnVisible(targetSortBy)));
        if ((hc || hasNonDefaultView || hasHandoffSort) && canUseTargetSort) {
          state.sortBy = targetSortBy || tables.process.sortBy || 'cpu';
          state.sortDesc = typeof targetSortDesc === 'boolean' ? targetSortDesc : tables.process.sortDesc;
          tables.process.setSortState(state.sortBy, state.sortDesc, { persist: true });
        } else {
          state.sortBy = tables.process.sortBy;
          state.sortDesc = tables.process.sortDesc;
          if (hasHandoffSort && targetSortBy && !canUseTargetSort) {
            sortFellBackOnLoad = true;
            tables.process.schedulePersist();
          }
        }
      }

      applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true, force: true });
      applyOverviewHeaderMode({ sync: true });
      syncSettingsControls();
      updateStreamBadge();
      updateCoreFilterBadge();
      updateMeterTransitionMs();

      const hasSlimmedVisible = SLIMMED_PROCESS_COLS.some(id => lastVisibleProcessCols.has(id));
      const hasActiveFilters = Boolean(state.search || state.category !== 'all' || state.clusterFilter || state.coreFilterIndex !== null || state.netSearch || state.netDomain !== 'ALL');
      if (hasNonDefaultView) {
        switchView(targetView, { skipSave: true });
      } else if (hc || hasActiveFilters || sortFellBackOnLoad || state.sortBy !== 'cpu' || state.sortDesc !== true || hasSlimmedVisible) {
        syncHostViewState({ resetStabilizer: true });
      }

      markAllCanvasesDirty();
      if (data.snapshot) {
        onTelemetrySnapshot(data.snapshot, true, { forceTextUpdate: true });
      }
      wake3D({ sync: true, forceText: true });
      finishBootLoading();

      if (data.autoElevateDeclined === true) {
        showToast('已取消系统权限确认，本次以标准权限打开', 'warn');
      }

      // Restore through the same projection/inspection path as explicit
      // selections. A late inspection must never open a second drawer.
      const restoreProcess = (pid, rawCt) => {
        const ct = normalizeCreateTime(rawCt);
        if (ct) openProcessByPid(pid, ct);
        else showToast('缺少创建时间，无法核实原来的进程实例。', 'info');
      };

      if (hc) {
        if (hc.wasReplayReset) {
          showToast('已切换为管理员权限，60 秒历史记录已重新开始采集', 'info');
        }
        if (hc.highlightTarget?.kind === 'process') {
          showToast('已切换为管理员权限，正在核对原来的进程实例。', 'info');
        } else if (hc.highlightTarget?.label) {
          showToast(`已切换为管理员权限，已为您定位「${hc.highlightTarget.label}」，请继续操作`, 'info');
        }
        if (hc.selectedPid > 0) {
          restoreProcess(hc.selectedPid, hc.selectedCreateTime);
        }
        requestAnimationFrame(() => applyPendingHighlightIfReady());
      } else if (data.sessionRestore && data.sessionRestore.selectedPid > 0) {
        restoreProcess(data.sessionRestore.selectedPid, data.sessionRestore.selectedCreateTime);
      }
    }).catch(() => {
      finishBootLoading();
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initUI);
  } else {
    initUI();
  }
})();
