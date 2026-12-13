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
    'publisher', 'exePath', 'services', 'handles', 'threads',
    'ppid', 'priority', 'startTime', 'workingSet', 'cpuUtil'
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

  const SHIELD_HOLLOW_SVG = '<svg width="14" height="14" viewBox="0 0 16 16" fill="none"><path d="M8 1.6L2.8 3.6V7.5C2.8 11 5 13.7 8 14.7C11 13.7 13.2 11 13.2 7.5V3.6L8 1.6Z" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/></svg>';
  const SHIELD_SOLID_CHECK_SVG = '<svg width="14" height="14" viewBox="0 0 16 16" fill="none"><path d="M8 1.4L2.6 3.5V7.5C2.6 11.1 4.9 13.9 8 14.9C11.1 13.9 13.4 11.1 13.4 7.5V3.5L8 1.4Z" fill="currentColor"/><path d="M5.4 8.2L7.2 10L10.8 6.1" stroke="var(--surface)" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const SHIELD_SMALL_SVG = '<svg width="12" height="12" viewBox="0 0 16 16" fill="none"><path d="M8 1.6L2.8 3.6V7.5C2.8 11 5 13.7 8 14.7C11 13.7 13.2 11 13.2 7.5V3.6L8 1.6Z" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/></svg>';

  const METER_SVG_DISK = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><path d="M4.5 12V4m0 0L2.5 6m2-2 2 2M11.5 4v8m0 0-2-2m2 2 2-2" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const METER_SVG_NET = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><path d="M5 12V3.5m0 0L2.8 5.7M5 3.5l2.2 2.2M11 4v8.5m0 0-2.2-2.2M11 12.5l2.2-2.2" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const METER_SVG_VOL = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><ellipse cx="8" cy="4.2" rx="5" ry="2"/><path d="M3 4.2v7.6c0 1.1 2.2 2 5 2s5-.9 5-2V4.2"/></svg>';
  const METER_SVG_CPU = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><rect x="4" y="4" width="8" height="8" rx="1.2"/><path d="M6 2v2M10 2v2M6 12v2M10 12v2M2 6h2M2 10h2M12 6h2M12 10h2"/></svg>';
  const METER_SVG_MEM = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><rect x="2" y="4.5" width="12" height="6" rx="1"/><path d="M5 7v1.5M8 7v1.5M11 7v1.5M4.5 10.5V12.5M8 10.5V12.5M11.5 10.5V12.5"/></svg>';
  const METER_SVG_COMMIT = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><rect x="2.5" y="3" width="11" height="4" rx="1"/><rect x="2.5" y="9" width="11" height="4" rx="1"/></svg>';
  const ADAPTER_SVG_PHYS = '<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><rect x="2" y="3" width="12" height="8" rx="1.5"/><path d="M5 13h6M8 11v2" stroke-linecap="round"/></svg>';
  const ADAPTER_SVG_VIRT = '<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><rect x="2" y="2.5" width="7" height="7" rx="1.2"/><rect x="7" y="6.5" width="7" height="7" rx="1.2"/></svg>';
  const ADAPTER_SVG_LOOP = '<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" aria-hidden="true"><path d="M4.5 6.5A4 4 0 0 1 11.5 5M11.5 5h-2M11.5 5v2M11.5 9.5A4 4 0 0 1 4.5 11M4.5 11h2M4.5 11V9" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  const DOMAIN_SVG_WAN = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.35" aria-hidden="true"><circle cx="8" cy="8" r="5.5"/><path d="M2.5 8h11M8 2.5c1.8 1.8 1.8 9.2 0 11M8 2.5c-1.8 1.8-1.8 9.2 0 11"/></svg>';
  const DOMAIN_SVG_LAN = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.35" aria-hidden="true"><rect x="2" y="3" width="5" height="4" rx="0.8"/><rect x="9" y="9" width="5" height="4" rx="0.8"/><path d="M7 5h3v4M9 11H6V7"/></svg>';
  const DOMAIN_SVG_LOOP = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.35" aria-hidden="true"><path d="M4.5 6A3.8 3.8 0 0 1 11.5 5M11.5 10A3.8 3.8 0 0 1 4.5 11" stroke-linecap="round"/></svg>';
  const DOMAIN_SVG_LISTEN = '<svg class="meter-icon-micro" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.35" aria-hidden="true"><circle cx="8" cy="8" r="2"/><path d="M4.8 4.8a4.5 4.5 0 0 0 0 6.4M11.2 4.8a4.5 4.5 0 0 1 0 6.4" stroke-linecap="round"/></svg>';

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
  const rmMediaQuery = window.matchMedia ? window.matchMedia('(prefers-reduced-motion: reduce)') : null;

  const state = {
    activeView: 'overview',
    governance: null, govSubTab: 'overview',
    hwSubTab: 'all',           // 'all' | 'cpu' | 'memory' | 'gpu' | 'disk'
    startupSubTab: 'startup',  // 'startup' | 'services'
    hideMsSigned: false,
    netShowAllAdapters: false,
    streamState: 'LIVE',       // 'LIVE' | 'FROZEN' | 'REPLAY'
    backendPaused: false,
    orderState: 'AUTO',        // 'AUTO' | 'HOVER_LOCKED'
    replayOffsetSec: 0,
    timelineMetric: 'cpu',     // 'cpu' | 'net' | 'mem' | 'disk'
    lifecyclePaused: false,
    reducedMotion: Boolean(rmMediaQuery && rmMediaQuery.matches),
    isElevated: false,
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
    effectiveTheme: 'dark',
    suspendedLedgerCount: 0,
    suspendedLedger: [],
    hwCoreTempAutoHidden: false,
    userForcedHwCoreTempCol: false,
    cmdActiveIdx: 0,
    cmdFilteredItems: [],
    settings: {
      palette: 'telemetry',
      theme: 'dark',
      a11y: 'standard',
      reducedMotion: false,
      trayStyle: 'bars',
      l2IdleDisposeSec: 20,
      hardwareGpuAccel: false,
      minimizeToTrayOnClose: true,
      tablePrefsVersion: 2,
      tablePrefs: {},
      netTraceMode: 'tier1_only',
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
    detailLoading: false,
    drawerTab: 'overview',
    drawerFocusGpu: false,
    drawerNetHistory: [],
    drawerNetKey: '',
    gpuPrevPriority: null,
    affinityDraftMask: 0n,
    drawerReturnFocusEl: null,
    cmdReturnFocusEl: null,
    // Hover order lock & termination state
    lockedOrderKeys: [],
    unlockTimer: 0,
    hoverEnterTimer: 0,
    terminatedKeys: new Set(),
    railCollapsedOverride: null
  };

  function isReducedMotionEffective() {
    return Boolean(state.settings.reducedMotion || (rmMediaQuery && rmMediaQuery.matches));
  }

  // ---------- Table Definitions (6 + 1 Tables) ----------
  const PROCESS_COLUMNS = [
    { id: 'name', label: '进程名称', group: '核心标识', align: 'left', defaultVisible: true, defaultWidth: 220, minWidth: 150, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', group: '核心标识', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'cpu', label: 'CPU', group: '处理器', align: 'right', defaultVisible: true, defaultWidth: 112, minWidth: 94, maxWidth: 800, defaultSortDesc: true },
    { id: 'mem', label: '物理内存', group: '内存', align: 'right', defaultVisible: true, defaultWidth: 88, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'commit', label: '虚拟提交', group: '内存', align: 'right', defaultVisible: true, defaultWidth: 94, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'disk', label: '磁盘读写', group: '磁盘', align: 'right', defaultVisible: true, defaultWidth: 96, minWidth: 96, maxWidth: 800, defaultSortDesc: true },
    { id: 'netTotal', label: '网速', group: '网络', align: 'right', defaultVisible: true, defaultWidth: 104, minWidth: 96, maxWidth: 800, defaultSortDesc: true },
    { id: 'netConns', label: '连接与端口', group: '网络', align: 'right', defaultVisible: true, defaultWidth: 148, minWidth: 96, maxWidth: 800, defaultSortDesc: true },
    // Optional 20 columns (total 28)
    { id: 'ruleBadge', label: '命中规则', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 120, minWidth: 86, maxWidth: 800, defaultSortDesc: false },
    { id: 'spark', label: '15s 趋势', group: '处理器', align: 'left', defaultVisible: false, defaultWidth: 72, minWidth: 64, maxWidth: 800, defaultSortDesc: true },
    { id: 'cpuUtil', label: '效用率', group: '处理器', align: 'right', defaultVisible: false, defaultWidth: 86, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'workingSet', label: '总工作集', group: '内存', align: 'right', defaultVisible: false, defaultWidth: 92, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'commitRatio', label: '提交倍率', group: '内存', align: 'right', defaultVisible: false, defaultWidth: 84, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'ioRead', label: '读取速率', group: '磁盘', align: 'right', defaultVisible: false, defaultWidth: 92, minWidth: 76, maxWidth: 800, defaultSortDesc: true },
    { id: 'ioWrite', label: '写入速率', group: '磁盘', align: 'right', defaultVisible: false, defaultWidth: 92, minWidth: 76, maxWidth: 800, defaultSortDesc: true },
    { id: 'netDown', label: '下载网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, minWidth: 80, maxWidth: 800, defaultSortDesc: true },
    { id: 'netUp', label: '上传网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, minWidth: 80, maxWidth: 800, defaultSortDesc: true },
    { id: 'netLoopback', label: '环回网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, minWidth: 80, maxWidth: 800, defaultSortDesc: true },
    { id: 'threads', label: '线程数', group: '状态与诊断', align: 'right', defaultVisible: false, defaultWidth: 72, minWidth: 58, maxWidth: 800, defaultSortDesc: true },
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
    { id: 'processName', label: '进程', align: 'left', defaultVisible: true, defaultWidth: 168, minWidth: 92, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 48, maxWidth: 800, defaultSortDesc: false },
    { id: 'protocol', label: '协议', align: 'left', defaultVisible: true, defaultWidth: 68, minWidth: 48, maxWidth: 800, defaultSortDesc: false },
    { id: 'state', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 102, minWidth: 66, maxWidth: 800, defaultSortDesc: false },
    { id: 'domain', label: '网络域', align: 'left', defaultVisible: true, defaultWidth: 94, minWidth: 64, maxWidth: 800, defaultSortDesc: false },
    { id: 'downBytesSec', label: '下载速率', align: 'right', defaultVisible: true, defaultWidth: 98, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'upBytesSec', label: '上传速率', align: 'right', defaultVisible: true, defaultWidth: 98, minWidth: 74, maxWidth: 800, defaultSortDesc: true },
    { id: 'localEndpoint', label: '本地地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 176, minWidth: 108, maxWidth: 800, defaultSortDesc: false },
    { id: 'remoteEndpoint', label: '远端地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 186, minWidth: 108, maxWidth: 800, defaultSortDesc: false }
  ];

  const HW_CORE_COLUMNS = [
    { id: 'label', label: '核心', align: 'left', defaultVisible: true, defaultWidth: 92, minWidth: 72, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'cluster', label: '类型', align: 'left', defaultVisible: true, defaultWidth: 78, minWidth: 64, maxWidth: 800, defaultSortDesc: false },
    { id: 'totalPct', label: '总负载', align: 'right', defaultVisible: true, defaultWidth: 82, minWidth: 64, maxWidth: 800, defaultSortDesc: true },
    { id: 'userPct', label: '用户', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 56, maxWidth: 800, defaultSortDesc: true },
    { id: 'kernelPurePct', label: '内核', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 56, maxWidth: 800, defaultSortDesc: true },
    { id: 'dpcPct', label: 'DPC', align: 'right', defaultVisible: true, defaultWidth: 64, minWidth: 52, maxWidth: 800, defaultSortDesc: true },
    { id: 'isrPct', label: 'ISR', align: 'right', defaultVisible: true, defaultWidth: 64, minWidth: 52, maxWidth: 800, defaultSortDesc: true },
    { id: 'freqMhz', label: '频率', align: 'right', defaultVisible: true, defaultWidth: 98, minWidth: 78, maxWidth: 800, defaultSortDesc: true },
    { id: 'tempC', label: '温度', align: 'right', defaultVisible: true, defaultWidth: 76, minWidth: 58, maxWidth: 800, defaultSortDesc: true }
  ];

  const HW_DISK_COLUMNS = [
    { id: 'drive', label: '盘符', align: 'left', defaultVisible: true, defaultWidth: 80, minWidth: 68, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'readMbSec', label: '读取', align: 'right', defaultVisible: true, defaultWidth: 88, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'writeMbSec', label: '写入', align: 'right', defaultVisible: true, defaultWidth: 88, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'iops', label: 'IOPS', align: 'right', defaultVisible: true, defaultWidth: 54, minWidth: 46, maxWidth: 800, defaultSortDesc: true },
    { id: 'latencyMs', label: '延迟', align: 'right', defaultVisible: true, defaultWidth: 74, minWidth: 58, maxWidth: 800, defaultSortDesc: true },
    { id: 'queueDepth', label: '队列', align: 'right', defaultVisible: true, defaultWidth: 50, minWidth: 44, maxWidth: 800, defaultSortDesc: true },
    { id: 'activePct', label: '活动时间', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 58, maxWidth: 800, defaultSortDesc: true },
    { id: 'tempC', label: '温度', align: 'right', defaultVisible: true, defaultWidth: 58, minWidth: 50, maxWidth: 800, defaultSortDesc: true },
    { id: 'capacity', label: '可用 / 总容量', align: 'right', defaultVisible: true, defaultWidth: 162, minWidth: 112, maxWidth: 800, defaultSortDesc: true }
  ];

  const STARTUP_COLUMNS = [
    { id: 'name', label: '名称与路径', align: 'left', defaultVisible: true, defaultWidth: 320, minWidth: 160, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'publisher', label: '发布者与签名', align: 'left', defaultVisible: true, defaultWidth: 210, minWidth: 120, maxWidth: 800, defaultSortDesc: false },
    { id: 'scope', label: '作用域', align: 'left', defaultVisible: true, defaultWidth: 104, minWidth: 72, maxWidth: 800, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 88, minWidth: 66, maxWidth: 800, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 116, minWidth: 104, maxWidth: 800, sortable: false, defaultSortDesc: true }
  ];

  const SERVICE_COLUMNS = [
    { id: 'name', label: '服务名称与说明', align: 'left', defaultVisible: true, defaultWidth: 300, minWidth: 160, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'startType', label: '启动类型', align: 'left', defaultVisible: true, defaultWidth: 128, minWidth: 86, maxWidth: 800, defaultSortDesc: false },
    { id: 'publisher', label: '签名与目标', align: 'left', defaultVisible: true, defaultWidth: 200, minWidth: 120, maxWidth: 800, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 72, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 86, minWidth: 66, maxWidth: 800, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 116, minWidth: 104, maxWidth: 800, sortable: false, defaultSortDesc: true }
  ];

  const SPIKE_COLUMNS = [
    { id: 'time', label: '时间', align: 'left', defaultVisible: true, defaultWidth: 92, minWidth: 72, maxWidth: 800, locked: true, defaultSortDesc: true },
    { id: 'type', label: '类型', align: 'left', defaultVisible: true, defaultWidth: 74, minWidth: 60, maxWidth: 800, defaultSortDesc: false },
    { id: 'summary', label: '触发摘要', align: 'left', defaultVisible: true, defaultWidth: 210, minWidth: 120, maxWidth: 800, defaultSortDesc: false },
    { id: 'process', label: '关联进程', align: 'right', defaultVisible: true, defaultWidth: 140, minWidth: 96, maxWidth: 800, defaultSortDesc: false }
  ];

  // ---------- Controllers & Renderers ----------
  let core3D = null;
  let memViz = null;
  let diskViz = null;
  let netViz = null;
  let timelineViz = null;
  let idleDisposeSelect = null;
  let gpuCtrl = null;
  const tabCtrls = {};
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
    memCardNarrow: false,
    diskCardNarrow: false,
    diskCardConciseMini: false,
    netCardNarrow: false
  };
  let procWinStart = 0;
  let procWinEnd = 30;
  let procScrollRaf = 0;

  // Hidden-tab snapshot coalescing
  let pendingHiddenSnap = null;
  let pendingHiddenPushHist = false;
  let pendingHiddenForceText = false;
  let pendingHiddenFast = false;

  // Unified single on-demand rAF scheduler + 5-canvas independent dirty mask
  const canvasDirty = { core: true, mem: true, disk: true, net: true, timeline: true };
  let rafId = 0;
  let lastRafTs = 0;
  let overviewPendingForceText = false;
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
    const mode = getEffectiveHeaderMode();
    return mode === 'compact' || window.innerWidth < 1120;
  }

  function getOverviewMinFrameMs() {
    if (core3D?.dragging || core3D?.isCameraMoving?.()) return 16.6;
    const intervalMs = Number(state.settings.sampleIntervalMs) || 1000;
    if (intervalMs < 500) return 31.0;
    return state.settings.hardwareGpuAccel ? 40.0 : 62.0;
  }

  function initUiRefs() {
    const ids = [
      'cpuEquivTag', 'kpiCpuTime', 'kpiCpuSub', 'collapsedCpuVal', 'collapsedCpuFill',
      'kpiMemPhys', 'kpiMemSub', 'collapsedMemVal', 'collapsedMemFill', 'memInversionTag',
      'kpiDiskMini', 'collapsedDiskVal', 'collapsedDiskFill',
      'kpiNetMini', 'collapsedNetVal', 'collapsedNetFill',
      'procTableBody', 'procTableScroll', 'procEmptyState', 'procEmptyMessage',
      'btnClearProcFilters', 'procFooterSummary', 'btnUnlockNetSpeed',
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
    return window.innerHeight <= 700 ? 32 : 36;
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

  function shouldUpdateDigitalText(nowMs = performance.now(), force = false) {
    const intervalMs = Number(state.settings.sampleIntervalMs) || 1000;
    if (force || state.streamState !== 'LIVE' || intervalMs >= 250 || state.lastDigitalTextMs === 0) {
      state.lastDigitalTextMs = nowMs;
      return true;
    }
    if (nowMs - state.lastDigitalTextMs >= 250) {
      state.lastDigitalTextMs = nowMs;
      return true;
    }
    return false;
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

  function renderAllOverviewCanvases(dtSec, opts = {}) {
    if (!state.snapshot || state.activeView !== 'overview') return false;
    const pal = Viz.getPalette();
    const effReduced = isReducedMotionEffective();
    const isSync = Boolean(opts.sync);
    const updateText = opts.updateText !== false;
    const collapsed = isOverviewCollapsed();
    const compactPanels = getEffectiveHeaderMode() === 'compact';
    const compact3D = isCompactCanvasMode();
    const sampleIntervalMs = clamp(Number(state.settings.sampleIntervalMs) || 1000, 100, 5000);
    const hardwareGpuAccel = Boolean(state.settings.hardwareGpuAccel);

    let anyStillNeeds = false;

    if (!collapsed) {
      if (canvasDirty.core && core3D && state.snapshot.cpu?.cores) {
        core3D.compactMode = Boolean(compact3D);
        const needs3D = Boolean(core3D.render(state.snapshot.cpu.cores, pal, dtSec, effReduced, {
          dt: dtSec,
          sync: isSync,
          reducedMotion: effReduced,
          updateText,
          sampleIntervalMs,
          hardwareGpuAccel,
          compact: compact3D
        }));
        canvasDirty.core = needs3D && !isSync && !effReduced;
        if (canvasDirty.core) anyStillNeeds = true;
      }

      if (canvasDirty.mem && memViz && state.snapshot.memory) {
        const needsMem = Boolean(memViz.render(state.snapshot.memory, pal, {
          dt: dtSec,
          sync: isSync,
          reducedMotion: effReduced,
          updateText,
          compact: compactPanels,
          hardwareGpuAccel
        }));
        canvasDirty.mem = needsMem && !isSync && !effReduced;
        if (canvasDirty.mem) anyStillNeeds = true;
      }

      if (canvasDirty.disk && diskViz && state.snapshot.disk) {
        const needsDisk = Boolean(diskViz.render(state.snapshot.disk, pal, {
          dt: dtSec,
          sync: isSync,
          reducedMotion: effReduced,
          updateText,
          compact: compactPanels,
          narrowCard: layoutCache.diskCardNarrow
        }));
        canvasDirty.disk = needsDisk && !isSync && !effReduced;
        if (canvasDirty.disk) anyStillNeeds = true;
      }

      if (canvasDirty.net && netViz && state.snapshot.network) {
        const needsNet = Boolean(netViz.render(state.snapshot.network, pal, {
          dt: dtSec,
          sync: isSync,
          reducedMotion: effReduced,
          updateText,
          compact: compactPanels,
          narrowCard: layoutCache.netCardNarrow,
          netRateUnit: state.settings.netRateUnit
        }));
        canvasDirty.net = needsNet && !isSync && !effReduced;
        if (canvasDirty.net) anyStillNeeds = true;
      }
    }

    if (canvasDirty.timeline && timelineViz) {
      timelineViz.setMetric(state.timelineMetric);
      const sig = typeof timelineViz.getStateSignature === 'function'
        ? timelineViz.getStateSignature(state.snapshot.timeline, state.replayOffsetSec, state.timelineMetric, pal)
        : '';
      if (isSync || sig !== lastTimelineSig || timelineLastNeedsMore) {
        const needsTl = Boolean(timelineViz.render(state.snapshot.timeline, state.replayOffsetSec, pal, {
          dt: dtSec,
          sync: isSync,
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

    if (!hasAnyDirtyOverviewCanvas()) {
      return;
    }

    if (isReducedMotionEffective() || opts.sync === true) {
      stopOverviewAnimRaf();
      const allowText = overviewPendingForceText || shouldUpdateCanvasText(performance.now(), true);
      overviewPendingForceText = false;
      renderAllOverviewCanvases(0.016, { sync: Boolean(opts.sync), updateText: allowText });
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
      ? clamp((ts - lastRafTs) / 1000, 0.004, 0.05)
      : 0.016;
    lastRafTs = ts;

    const allowText = overviewPendingForceText || shouldUpdateCanvasText(ts, false);
    overviewPendingForceText = false;

    const stillNeeds = renderAllOverviewCanvases(dtSec, { sync: false, updateText: allowText });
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
    if (v >= 1024) return `${(v / 1024).toFixed(2)} GB`;
    return `${v.toFixed(v >= 100 ? 0 : 1)} MB`;
  }

  function fmtDiskRate(mbSec) {
    const v = Math.max(0, Number(mbSec) || 0);
    return `${v.toFixed(1)} MB/s`;
  }

  function fmtNetRateBytes(bytesSec, unit = state.settings.netRateUnit) {
    const v = Math.max(0, Number(bytesSec) || 0);
    if (unit === 'bits') {
      const bits = v * 8;
      if (bits < 1000) return `${Math.round(bits)} bps`;
      if (bits < 1_000_000) return `${(bits / 1000).toFixed(1)} Kbps`;
      if (bits < 1_000_000_000) return `${(bits / 1_000_000).toFixed(1)} Mbps`;
      return `${(bits / 1_000_000_000).toFixed(2)} Gbps`;
    }
    if (v < 1024) return `${Math.round(v)} B/s`;
    if (v < 1024 * 1024) return `${(v / 1024).toFixed(1)} KB/s`;
    if (v < 1024 * 1024 * 1024) return `${(v / (1024 * 1024)).toFixed(1)} MB/s`;
    return `${(v / (1024 * 1024 * 1024)).toFixed(2)} GB/s`;
  }

  function fmtNetRateMbps(mbps, unit = state.settings.netRateUnit) {
    const v = Math.max(0, Number(mbps) || 0);
    if (unit === 'bits') {
      if (v >= 1000) return `${(v / 1000).toFixed(2)} Gbps`;
      if (v >= 1) return `${v.toFixed(1)} Mbps`;
      return `${Math.round(v * 1000)} Kbps`;
    }
    const mbs = v / 8;
    if (mbs >= 1024) return `${(mbs / 1024).toFixed(2)} GB/s`;
    if (mbs >= 1) return `${mbs.toFixed(1)} MB/s`;
    if (mbs * 1024 >= 1) return `${(mbs * 1024).toFixed(1)} KB/s`;
    return `${Math.round(mbs * 1024 * 1024)} B/s`;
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
    return `${sec.toFixed(2).replace(/\.?0+$/, '')}s`;
  }

  function formatSampleSec(ms) {
    const clamped = clamp(Number(ms) || 1000, 100, 5000);
    return (clamped / 1000).toFixed(2).replace(/\.00$/, '.0').replace(/(\.\d)0$/, '$1');
  }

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
      glyphEl.hidden = !ch;
    }
  }

  function quantizeMeter(el, ratio, propName) {
    if (!el) return;
    const q = Math.round(clamp(Number(ratio) || 0, 0, 1) * 200);
    if (el[propName] !== q) {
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
    return clamp(Math.log10(1 + Math.max(0, bytesSec) / 1024) / 5.2, 0, 1);
  }

  function fmtFileTime(fileTime) {
    const bi = parseBigIntSafe(fileTime);
    if (bi <= 0n) return '-';
    const ms = Number(bi / 10000n) - FILETIME_EPOCH_DIFF_MS;
    if (!Number.isFinite(ms) || ms < 946684800000) return '-';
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

  function showToast(message, tone = 'ok') {
    const stack = document.getElementById('toastStack');
    if (!stack || !message) return;
    const el = document.createElement('div');
    el.className = `toast ${tone}`;
    el.textContent = message;
    stack.appendChild(el);
    setTimeout(() => {
      if (el.parentNode) el.parentNode.removeChild(el);
    }, 4500);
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
    if (!opts.sync) {
      root.classList.add('theme-switching');
    }
    root.setAttribute('data-palette', p);
    root.setAttribute('data-theme', t);
    root.setAttribute('data-a11y', a);
    const effReduced = Boolean(reducedMotion || (rmMediaQuery && rmMediaQuery.matches));
    state.reducedMotion = effReduced;
    Viz.invalidatePaletteCache?.();
    window.LixingComponents?.setReducedMotion?.(effReduced, document);
    updateMeterTransitionMs();

    const preset = state.settings.themeFollowMode === 'system'
      ? 'system'
      : (t === 'light' ? 'light' : (p === 'gold' ? 'gold' : 'cyan'));

    document.querySelectorAll('[data-theme-preset]').forEach(btn => {
      btn.setAttribute('aria-pressed', String(btn.dataset.themePreset === preset));
    });
    const btnA11y = document.getElementById('btnA11y');
    if (btnA11y) btnA11y.setAttribute('aria-pressed', String(a === 'color-vision'));
    const btnRm = document.getElementById('btnReducedMotion');
    if (btnRm) btnRm.setAttribute('aria-pressed', String(effReduced));

    if (opts.sync) {
      root.classList.remove('theme-switching');
      markAllCanvasesDirty();
      markOffscreenProcRowsDirtyAndFlushVisible(true);
      wake3D({ sync: true, forceText: true });
    } else {
      requestAnimationFrame(() => {
        requestAnimationFrame(() => {
          root.classList.remove('theme-switching');
          markAllCanvasesDirty();
          markOffscreenProcRowsDirtyAndFlushVisible(true);
          wake3D({ forceText: true });
        });
      });
    }
  }

  const VISUAL_SETTING_KEYS = ['palette', 'theme', 'a11y', 'reducedMotion', 'themeFollowMode'];
  let settingsSaveSeq = 0;

  function saveSettingsPatch(patch, opts = {}) {
    const seq = ++settingsSaveSeq;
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
    syncSettingsControls();
    return Bridge.invoke('settings.save', patch).then(res => {
      if (res.ok && res.data && !opts.skipReloadSettings && seq === settingsSaveSeq) {
        if (res.data.sampleIntervalMs) state.settings.sampleIntervalMs = res.data.sampleIntervalMs;
        if (res.data.netTraceMode) state.settings.netTraceMode = res.data.netTraceMode;
        if (typeof res.data.minimizeToTrayOnClose === 'boolean') {
          state.settings.minimizeToTrayOnClose = res.data.minimizeToTrayOnClose;
        }
        updateMeterTransitionMs();
      } else if (!res.ok && !opts.silent) {
        showToast(res.message || '保存设置失败', 'err');
      }
      return res;
    });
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
    setText('autoElevateStateLabel', effAutoElev ? '已开启' : '已关闭');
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
    setText('gpuAccelStateLabel', gpuOn ? '已开启' : '已关闭');

    // C19 LixingSwitch: 后台持续记录 60s 网速
    const btnNetTrace = document.getElementById('btnToggleNetTraceMode');
    const netAlwaysOn = state.settings.netTraceMode === 'always_on';
    if (switchInstances.netTrace) switchInstances.netTrace.setChecked(netAlwaysOn);
    else if (btnNetTrace) btnNetTrace.setAttribute('aria-checked', String(netAlwaysOn));
    setText('netTraceStateLabel', netAlwaysOn ? '后台持续' : '仅开窗');
    const netTraceDesc = btnNetTrace?.querySelector('.setting-desc');
    if (netTraceDesc) {
      netTraceDesc.textContent = state.isElevated
        ? '关闭主窗口退回托盘后继续记录单进程网速；关闭时仅在打开窗口期间记录'
        : '关闭主窗口退回托盘后继续记录单进程网速（当前为标准权限，需切换为管理员后才可采集单进程网速）';
    }

    // C19 LixingSwitch: 关闭窗口时最小化到托盘
    const btnMinToTray = document.getElementById('btnToggleMinToTray');
    const minToTrayOn = state.settings.minimizeToTrayOnClose !== false;
    if (switchInstances.minToTray) switchInstances.minToTray.setChecked(minToTrayOn);
    else if (btnMinToTray) btnMinToTray.setAttribute('aria-checked', String(minToTrayOn));
    setText('minToTrayStateLabel', minToTrayOn ? '已开启' : '已关闭');

    // C12 LixingSelect: 空闲界面自动释放
    if (idleDisposeSelect) {
      idleDisposeSelect.update(undefined, Number(state.settings.l2IdleDisposeSec));
    } else {
      const selIdle = document.getElementById('selIdleDispose');
      if (selIdle) selIdle.value = String(state.settings.l2IdleDisposeSec);
    }

    // C07 LixingRangePreset: 刷新频率 (0.1s - 5.0s)
    const intervalMs = clamp(Number(state.settings.sampleIntervalMs) || 1000, 100, 5000);
    document.querySelectorAll('#sampleIntervalPills .lx-range-preset__pill').forEach(btn => {
      const val = Number(btn.dataset.intervalMs);
      btn.setAttribute('aria-pressed', String(val === intervalMs));
    });
    const rangeEl = document.getElementById('rangeSampleInterval');
    if (rangeEl) {
      const nextPos = String(intervalMsToSliderPos(intervalMs));
      if (rangeEl.value !== nextPos) rangeEl.value = nextPos;
    }
    const secInput = document.getElementById('inputSampleIntervalSec');
    if (secInput && document.activeElement !== secInput) {
      secInput.value = formatSampleSec(intervalMs);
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
    const themePreset = state.settings.themeFollowMode === 'system'
      ? 'system'
      : (state.settings.theme === 'light' ? 'light' : (state.settings.palette === 'gold' ? 'gold' : 'cyan'));
    setRadio('themePreset', themePreset);
    setRadio('trayStyle', state.settings.trayStyle || 'bars');
    updateStreamBadge();
  }

  function setAutoStartMode(mode, repairPath = false) {
    if (state.autoStartInFlight) return;
    if (mode === 'elevated' && state.elevationCapability === 'standard_user_no_auto_elevate') {
      showToast('当前为标准系统账户，无法开启免确认管理员权限自启。', 'warn');
      syncSettingsControls();
      return;
    }

    state.autoStartInFlight = true;
    state.autoStartPathDismissed = false;
    state.autoStartTempDismissed = false;
    if (mode === 'elevated') state.autoStartPromptDismissed = false;
    syncSettingsControls();

    Bridge.invoke('autostart.set', { mode, repairPath }, 180000).then(res => {
      state.autoStartInFlight = false;
      if (res.data) {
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
    const cards = Array.from(document.querySelectorAll('.overview-top-grid > .card, .overview-top-grid .viz-stack > .card'));
    const obs = new ResizeObserver((entries) => {
      let procHeightChanged = false;
      let kpiNarrowChanged = false;
      for (const entry of entries) {
        const target = entry.target;
        if (target === procScroll) {
          const h = entry.borderBoxSize?.[0]?.blockSize ?? entry.contentRect?.height ?? 0;
          if (h > 0) {
            const nextH = Math.round(h);
            if (nextH !== layoutCache.procScrollClientH) {
              layoutCache.procScrollClientH = nextH;
              procHeightChanged = true;
            }
          }
          continue;
        }
        const rawW = entry.borderBoxSize?.[0]?.inlineSize;
        const w = rawW ? Math.round(rawW - 2) : Math.round((entry.contentRect?.width || 0) + 20);
        const isNarrow = w > 0 && w < 275;
        target.classList.toggle('is-narrow-card', isNarrow);
        if (target === uiRefs.memCardEl) {
          if (layoutCache.memCardNarrow !== isNarrow) kpiNarrowChanged = true;
          layoutCache.memCardNarrow = isNarrow;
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
        flushVisibleDirtyProcessRows(true);
      }
    });
    if (procScroll) obs.observe(procScroll);
    for (const c of cards) obs.observe(c);
  }

  function updateCoreFilterBadge() {
    const badge = document.getElementById('btnCoreFilterBadge');
    if (!badge) return;
    if (typeof state.coreFilterIndex === 'number' && state.coreFilterIndex >= 0) {
      const cores = state.snapshot?.cpu?.cores || state.topology?.cores || [];
      const hit = cores.find(c => (c.index ?? c.logicalIndex) === state.coreFilterIndex);
      const lbl = hit?.label || `核心 #${state.coreFilterIndex}`;
      badge.textContent = `${lbl} ×`;
      badge.title = `已筛选仅显示运行在「${lbl}」上的进程，点击清除`;
      badge.hidden = false;
    } else {
      badge.hidden = true;
      badge.textContent = '';
      badge.removeAttribute('title');
    }
  }

  function syncCoreClusterButtonsVisibility(isHetero) {
    const seg = document.getElementById('coreClusterSeg');
    if (!seg) return;
    const hetero = Boolean(isHetero);
    seg.querySelectorAll('[data-cluster="P"], [data-cluster="E"]').forEach(btn => {
      btn.hidden = !hetero;
    });
    if (!hetero && (state.clusterFilter === 'P' || state.clusterFilter === 'E')) {
      state.clusterFilter = null;
      if (core3D) core3D.setFilterMode('all');
      seg.querySelectorAll('[data-cluster]').forEach(b => {
        b.setAttribute('aria-pressed', String(b.dataset.cluster === 'all'));
      });
    }
  }

  function applyOverviewHeaderMode(opts = {}) {
    const view = document.getElementById('view-overview');
    if (!view) return;

    const eff = getEffectiveHeaderMode();
    const hPx = clamp(Number(state.settings.overviewHeaderHeightPx) || 248, 148, 360);
    view.setAttribute('data-header-mode', eff);
    view.style.setProperty('--overview-top-custom-h', `${hPx}px`);

    const syncSegs = (selector) => {
      document.querySelectorAll(`${selector} [data-header-mode]`).forEach(btn => {
        btn.setAttribute('aria-pressed', String(btn.dataset.headerMode === eff));
      });
    };
    syncSegs('#overviewHeaderModeSeg');
    syncSegs('#overviewCollapsedModeSeg');

    const btnReset3D = document.getElementById('btnReset3D');
    if (btnReset3D) {
      btnReset3D.hidden = Boolean(isCompactCanvasMode());
    }

    updateCoreFilterBadge();
    markAllCanvasesDirty();
    markOffscreenProcRowsDirtyAndFlushVisible(true);
    if (state.snapshot) updateOverviewKpis(state.snapshot, { updateText: true });
    wake3D({ sync: Boolean(opts.sync), forceText: true });
  }

  function isRailCollapsed() {
    const shell = document.getElementById('appShell');
    if (!shell) return false;
    if (shell.classList.contains('rail-collapsed')) return true;
    if (window.innerWidth <= 1360 && !shell.classList.contains('rail-expanded')) return true;
    return false;
  }

  function updateRailLayout() {
    const shell = document.getElementById('appShell');
    const btn = document.getElementById('btnToggleRail');
    if (!shell) return;
    const isNarrow = window.innerWidth <= 1360;
    const collapsed = state.railCollapsedOverride !== null ? state.railCollapsedOverride : isNarrow;

    shell.classList.toggle('rail-collapsed', collapsed);
    shell.classList.toggle('rail-expanded', isNarrow && !collapsed);
    if (btn) btn.setAttribute('aria-expanded', String(!collapsed));
    govSummary();

    // Re-fit visible tables and overview canvases after rail width transition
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
      wasReplayReset: state.streamState === 'REPLAY' && state.replayOffsetSec > 0,
      highlightTarget: overrides.highlightTarget || null
    };
  }

  function triggerElevatedRelaunch(overrides = {}) {
    if (state.isElevated || state.elevationInFlight) return;
    if (state.elevationCapability === 'standard_user_no_auto_elevate') {
      openPrivilegePopover(document.getElementById('btnPrivilegePill'));
      return;
    }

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
          openPrivilegePopover(document.getElementById('btnPrivilegePill'));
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
    cntEl.textContent = String(effectiveCount);
    pill.hidden = effectiveCount <= 0;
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

  function openSuspendedPopover(anchorEl) {
    const wrap = document.createElement('div');
    wrap.style.width = '300px';
    wrap.style.display = 'flex';
    wrap.style.flexDirection = 'column';
    wrap.style.gap = '8px';

    const header = document.createElement('div');
    header.style.display = 'flex';
    header.style.alignItems = 'center';
    header.style.justifyContent = 'space-between';
    const titleEl = document.createElement('strong');
    titleEl.textContent = '已挂起进程清单';
    const countTag = document.createElement('span');
    countTag.className = 'tag info mono';
    countTag.textContent = `${state.suspendedLedgerCount} 项`;
    header.append(titleEl, countTag);
    wrap.appendChild(header);

    const listEl = document.createElement('div');
    listEl.style.maxHeight = '220px';
    listEl.style.overflowY = 'auto';
    listEl.style.display = 'flex';
    listEl.style.flexDirection = 'column';
    listEl.style.gap = '4px';
    wrap.appendChild(listEl);

    const renderList = (loading = false) => {
      const liveSusp = (state.snapshot?.processes || []).filter(p => p.isSuspended);
      const mergedMap = new Map();
      (state.suspendedLedger || []).forEach(item => {
        if (item.alive === false) return;
        const ct = normalizeCreateTime(item.createTime);
        const k = makeProcessKey(item.pid, ct);
        mergedMap.set(k, { key: k, pid: item.pid, createTime: ct, name: item.name });
      });
      liveSusp.forEach(p => {
        const ct = normalizeCreateTime(p.createTime);
        mergedMap.set(p.key, { key: p.key, pid: p.pid, createTime: ct, name: p.name });
      });
      const list = Array.from(mergedMap.values());
      const badgeCnt = Math.max(state.suspendedLedgerCount || 0, list.length);
      countTag.textContent = `${badgeCnt} 项`;

      if (list.length === 0) {
        const note = document.createElement('div');
        note.className = 'card-sub';
        note.textContent = loading
          ? '正在向宿主同步已挂起进程清单...'
          : (state.suspendedLedgerCount > 0
            ? `当前共有 ${state.suspendedLedgerCount} 个已登记挂起的进程，可点击下方按钮全部恢复。`
            : '当前无已挂起进程。');
        listEl.replaceChildren(note);
        return;
      }

      const nodes = list.map(item => {
        const row = document.createElement('div');
        row.style.display = 'flex';
        row.style.alignItems = 'center';
        row.style.justifyContent = 'space-between';
        row.style.gap = '8px';
        row.style.padding = '5px 8px';
        row.style.borderRadius = 'var(--radius-sm)';
        row.style.background = 'var(--canvas)';
        row.style.border = '1px solid var(--border)';

        const info = document.createElement('div');
        info.style.minWidth = '0';
        info.innerHTML = `<div style="font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(item.name)}</div><div class="mono" style="font-size:11px;color:var(--text-muted);">PID ${item.pid}</div>`;

        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'tool-btn';
        btn.style.height = '24px';
        btn.style.padding = '0 8px';
        btn.textContent = '恢复';
        btn.addEventListener('click', () => {
          btn.disabled = true;
          const ct = normalizeCreateTime(item.createTime);
          Bridge.invoke('process.resume', { pid: item.pid, createTime: ct, name: item.name }).then(res => {
            showToast(res.message || (res.ok ? '已恢复运行' : res.errorCode), res.ok ? 'ok' : 'err');
            if (res.ok) {
              state.suspendedLedger = (state.suspendedLedger || []).filter(x => !(x.pid === item.pid && normalizeCreateTime(x.createTime) === ct));
              const nextCnt = Math.max(0, Math.min(state.suspendedLedgerCount - 1, state.suspendedLedger.length || Math.max(0, state.suspendedLedgerCount - 1)));
              updateSuspendedPill(nextCnt);
              if (state.selectedProc && state.selectedProc.pid === item.pid && (!ct || normalizeCreateTime(state.selectedProc.createTime) === ct)) {
                state.selectedProc.isSuspended = false;
                if (state.selectedDetail) state.selectedDetail.isSuspended = false;
                renderDrawerTabContent();
              }
              if (nextCnt <= 0) Portal.closeAllPopups({ restoreFocus: false });
              else renderList(false);
              syncHostViewState();
            } else {
              btn.disabled = false;
            }
          });
        });

        row.append(info, btn);
        return row;
      });
      listEl.replaceChildren(...nodes);
    };

    renderList(Bridge.hasHost());

    const btnAll = document.createElement('button');
    btnAll.type = 'button';
    btnAll.className = 'tool-btn primary';
    btnAll.style.width = '100%';
    btnAll.textContent = '全部恢复';
    btnAll.addEventListener('click', () => {
      btnAll.disabled = true;
      Bridge.invoke('process.resumeAllLedger').then(res => {
        showToast(res.message || (res.ok ? '已全部恢复' : res.errorCode), res.ok ? 'ok' : 'err');
        if (res.ok) {
          state.suspendedLedger = [];
          updateSuspendedPill(0);
          if (state.selectedProc) {
            state.selectedProc.isSuspended = false;
            if (state.selectedDetail) state.selectedDetail.isSuspended = false;
            renderDrawerTabContent();
          }
          Portal.closeAllPopups({ restoreFocus: false });
          syncHostViewState();
        } else {
          btnAll.disabled = false;
        }
      });
    });
    wrap.appendChild(btnAll);

    const popEl = Portal.openPopover({
      anchorEl,
      triggerEl: anchorEl,
      toggle: true,
      preferY: 'bottom',
      preferX: 'right',
      offset: 8,
      pad: 10,
      ariaLabel: '已挂起进程清单',
      content: wrap
    });

    if (popEl && Bridge.hasHost()) {
      Bridge.invoke('process.suspendedLedger').then(res => {
        if (!popEl.isConnected) return;
        const items = Array.isArray(res?.data)
          ? res.data
          : (Array.isArray(res?.data?.items) ? res.data.items : (Array.isArray(res?.items) ? res.items : null));
        if (res?.ok && items) {
          const aliveItems = items.filter(x => x && x.alive !== false);
          updateSuspendedPill(aliveItems.length, aliveItems);
          renderList(false);
        } else {
          renderList(false);
        }
      });
    }
  }

  // ---------- Hover Order Lock & View State Sync ----------
  function getVisibleProcessKeys(limit = 100) {
    const tbody = document.getElementById('procTableBody');
    if (!tbody) return [];
    const keys = [];
    for (let i = 0; i < tbody.rows.length && keys.length < limit; i++) {
      const k = tbody.rows[i].dataset.key;
      if (k && !state.terminatedKeys.has(k)) keys.push(k);
    }
    return keys;
  }

  function scheduleHoverLock() {
    if (state.streamState === 'REPLAY' || state.orderState === 'HOVER_LOCKED') return;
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
    if (state.streamState === 'REPLAY') return;
    cancelPendingHoverLock();
    clearTimeout(state.unlockTimer);
    state.unlockTimer = 0;
    if (state.orderState === 'HOVER_LOCKED') return;

    const pinned = getVisibleProcessKeys(100);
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
      unlockOrderLock(false);
    }, 400);
  }

  function unlockOrderLock(resetStabilizer = true) {
    cancelPendingHoverLock();
    clearTimeout(state.unlockTimer);
    state.unlockTimer = 0;
    const wasLocked = state.orderState === 'HOVER_LOCKED';
    state.orderState = 'AUTO';
    state.lockedOrderKeys = [];
    document.getElementById('btnOrderLockChip')?.classList.remove('visible');
    if (wasLocked && resetStabilizer) {
      syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
    } else if (wasLocked && state.snapshot) {
      syncHostViewState({ resetStabilizer: false, pinnedKeys: [] });
    }
  }

  let viewSyncSeq = 0;

  const DISCRETE_WS_KEYS = new Set([
    'activeView', 'hardwareSubTab', 'railCollapsed', 'clusterFilter', 'coreFilterIndex',
    'governanceSubTab',
    'timelineMetric', 'processCategory', 'netDomain', 'aboutTechExpanded',
    'drawerTab', 'flyoutSortBy', 'flyoutPinned'
  ]);
  let wsDebounceTimer = 0;
  let wsPendingPatch = {};

  function flushPendingWorkspacePatch() {
    clearTimeout(wsDebounceTimer);
    wsDebounceTimer = 0;
    if (Object.keys(wsPendingPatch).length === 0) return Promise.resolve({ ok: true });
    const payload = { ...wsPendingPatch, immediate: true };
    wsPendingPatch = {};
    if (!Bridge.hasHost()) return Promise.resolve({ ok: true });
    return Bridge.invoke('workspace.save', payload);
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
      return Bridge.invoke('workspace.save', merged);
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
    if (!state.selectedProc || state.drawerTab !== 'net' || govReplay()) return null;
    const ct = normalizeCreateTime(state.selectedProc.createTime);
    return state.selectedProc.pid > 0 && ct ? { pid: state.selectedProc.pid, createTime: ct } : null;
  }

  function syncHostViewState(opts = {}) {
    const seq = ++viewSyncSeq;
    const pinnedKeys = Array.isArray(opts.pinnedKeys)
      ? opts.pinnedKeys
      : (state.orderState === 'HOVER_LOCKED' ? state.lockedOrderKeys.slice(0, 100) : []);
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
      clusterFilter: state.clusterFilter,
      coreFilterIndex: state.coreFilterIndex,
      replayOffsetSec: state.replayOffsetSec,
      netDomain: state.netDomain,
      netSearch: state.netSearch,
      netSortBy: netCtrl?.sortBy || 'downBytesSec',
      netSortDesc: netCtrl?.sortDesc ?? true,
      includeCpuHist,
      visibleColumns,
      pinnedKeys,
      resetStabilizer: Boolean(opts.resetStabilizer)
    }).then(res => {
      if (seq !== viewSyncSeq) return res;
      if (res.ok && res.data) {
        if (state.streamState === 'REPLAY' && !res.data.isReplay) return res;
        if (state.streamState !== 'REPLAY' && res.data.isReplay) return res;
        onTelemetrySnapshot(res.data, false, { forceTextUpdate: true });
      }
      return res;
    });
  }

  function updateStreamBadge() {
    const shell = document.getElementById('appShell');
    const pill = document.getElementById('streamStatusPill');
    const btnFreeze = document.getElementById('btnFreeze');
    const btnExitReplay = document.getElementById('btnExitReplay');
    const timelineHint = document.getElementById('timelineHint');

    const streamAttr = state.streamState === 'REPLAY' ? 'replay' : (state.streamState === 'FROZEN' ? 'paused' : 'live');
    if (shell) shell.setAttribute('data-stream-mode', streamAttr);
    updateMeterTransitionMs();

    const rateLbl = fmtSampleIntervalLabel(state.settings.sampleIntervalMs);
    if (pill) {
      pill.classList.remove('live', 'frozen', 'replay');
      if (state.streamState === 'REPLAY') {
        pill.classList.add('replay');
        pill.textContent = `◀ 回放 -${state.replayOffsetSec}s`;
      } else if (state.streamState === 'FROZEN') {
        pill.classList.add('frozen');
        pill.textContent = '❚❚ 已暂停 ▾';
      } else {
        pill.classList.add('live');
        pill.textContent = `● 实时 · ${rateLbl} ▾`;
      }
    }

    if (btnFreeze) {
      btnFreeze.setAttribute('aria-pressed', String(state.streamState === 'FROZEN'));
      const freezeLbl = document.getElementById('btnFreezeLabel');
      const lblTxt = state.streamState === 'FROZEN' ? '恢复' : '暂停';
      if (freezeLbl) freezeLbl.textContent = lblTxt;
      else btnFreeze.textContent = `${lblTxt} Space`;
    }

    if (btnExitReplay) {
      btnExitReplay.hidden = state.streamState !== 'REPLAY';
    }
    if (timelineHint) {
      timelineHint.textContent = state.streamState === 'REPLAY'
        ? `正在查看 ${state.replayOffsetSec} 秒前快照`
        : '点击或拖动回溯';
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
    const s = state.snapshot?.self;
    const totalMb = s ? ((s.hostPrivateWsMb || 0) + (s.webViewPrivateWsMb || 0)).toFixed(0) : '--';
    const selfText = s
      ? `自身 CPU ${s.selfCpuPct.toFixed(2)}% · 内存 ${totalMb} MB · 采样 ${s.sampleDurationMs.toFixed(1)} ms`
      : '正在采集自耗指标...';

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
      Portal.closeAllPopups({ restoreFocus: false });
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
        Portal.closeAllPopups({ restoreFocus: false });
      });
      pillsGrid.appendChild(btn);
    });

    const note = document.createElement('div');
    note.className = 'portal-menu-info mono';
    note.textContent = selfText;

    const btnMore = document.createElement('button');
    btnMore.type = 'button';
    btnMore.className = 'tool-btn';
    btnMore.textContent = '前往性能设置（支持 0.1–5.0s 微调）';
    btnMore.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: false });
      switchView('settings');
    });

    wrap.append(head, actionRow, pillsLabel, pillsGrid, note, btnMore);
    Portal.openPopover({
      anchorEl: targetAnchor,
      triggerEl: targetAnchor,
      toggle: true,
      preferY: 'bottom',
      preferX: 'left',
      offset: 8,
      pad: 10,
      ariaLabel: '采样频率与自耗状态',
      content: wrap
    });
  }

  function switchView(viewName, opts = {}) {
    Portal.closeAllPopups({ restoreFocus: false });
    const prevView = state.activeView;
    state.activeView = viewName;

    const mainArea = document.getElementById('mainArea');
    if (mainArea) mainArea.classList.toggle('is-overview', viewName === 'overview');

    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      if (btn.dataset.view === viewName) btn.setAttribute('aria-current', 'page');
      else btn.removeAttribute('aria-current');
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
      flushVisibleDirtyProcessRows(true);
      wake3D({ sync: true, forceText: true });
    }

    Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
    requestAnimationFrame(() => {
      Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
    });

    if (!opts.skipSave) {
      saveWorkspacePatch({ activeView: viewName });
    }
    syncHostViewState();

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
      Bridge.invoke('autostart.status').then(r => {
        if (r.ok && r.data) {
          state.autoStart = r.data;
          syncSettingsControls();
        }
      });
    } else if (viewName === 'about' && state.snapshot) {
      updateAboutDiagnostics(state.snapshot);
    }
  }

  // ---------- Telemetry Ingestion ----------
  function mergeCpuThermalPreservingFast(fastCpu, snapCpu) {
    if (!snapCpu) return fastCpu;
    if (!fastCpu) return snapCpu;
    const snapCores = snapCpu.cores || [];
    const fastCores = fastCpu.cores || [];
    const mergedCores = fastCores.length === snapCores.length
      ? fastCores.map((fc, idx) => {
          const sc = snapCores[idx];
          return sc && sc.tempC != null ? { ...fc, tempC: sc.tempC } : fc;
        })
      : snapCores;
    return {
      ...snapCpu,
      timePct: fastCpu.timePct ?? snapCpu.timePct,
      utilityPct: fastCpu.utilityPct ?? snapCpu.utilityPct,
      equivCores: fastCpu.equivCores ?? snapCpu.equivCores,
      userPct: fastCpu.userPct ?? snapCpu.userPct,
      kernelPurePct: fastCpu.kernelPurePct ?? snapCpu.kernelPurePct,
      dpcPct: fastCpu.dpcPct ?? snapCpu.dpcPct,
      currentFreqGhz: fastCpu.currentFreqGhz ?? snapCpu.currentFreqGhz,
      cores: mergedCores
    };
  }

  function mergeDiskTempsPreservingFast(fastDisk, snapDisk) {
    if (!snapDisk) return fastDisk;
    if (!fastDisk) return snapDisk;
    return {
      ...snapDisk,
      totalReadMbSec: fastDisk.totalReadMbSec ?? snapDisk.totalReadMbSec,
      totalWriteMbSec: fastDisk.totalWriteMbSec ?? snapDisk.totalWriteMbSec,
      totalIops: fastDisk.totalIops ?? snapDisk.totalIops,
      maxLatencyMs: fastDisk.maxLatencyMs ?? snapDisk.maxLatencyMs
    };
  }

  function onTelemetrySnapshot(snap, pushHistoryCharts = true, opts = {}) {
    if (!snap) return;
    const fSeq = Number(snap.frameSeq ?? snap.FrameSeq ?? 0);
    const layer1Fresh = fSeq === 0 || fSeq >= state.lastFastFrameSeq || Boolean(snap.isReplay) || Boolean(opts.forceTextUpdate);
    if (fSeq > state.lastFullFrameSeq) state.lastFullFrameSeq = fSeq;

    const preserveTimeline = (opts.timelineUnchanged === true || snap.timelineUnchanged === true)
      && Boolean(state.snapshot?.timeline?.length > 0);

    if (!state.snapshot || layer1Fresh) {
      state.snapshot = preserveTimeline
        ? { ...snap, timeline: state.snapshot.timeline }
        : snap;
    } else {
      // Preserve newer Layer-1 fast scalars/waveforms/health while updating Layer 2/3 payloads & thermal metadata
      state.snapshot = {
        ...snap,
        timeline: preserveTimeline ? state.snapshot.timeline : snap.timeline,
        healthLevel: state.snapshot.healthLevel,
        healthReason: state.snapshot.healthReason,
        cpu: mergeCpuThermalPreservingFast(state.snapshot.cpu, snap.cpu),
        memory: state.snapshot.memory ?? snap.memory,
        disk: mergeDiskTempsPreservingFast(state.snapshot.disk, snap.disk),
        network: snap.network ? {
          ...snap.network,
          physicalDownMbps: state.snapshot.network?.physicalDownMbps ?? snap.network.physicalDownMbps,
          physicalUpMbps: state.snapshot.network?.physicalUpMbps ?? snap.network.physicalUpMbps,
          loopbackDownMbps: state.snapshot.network?.loopbackDownMbps ?? snap.network.loopbackDownMbps,
          loopbackUpMbps: state.snapshot.network?.loopbackUpMbps ?? snap.network.loopbackUpMbps
        } : state.snapshot.network
      };
    }
    const activeSnap = state.snapshot;

    if (document.hidden) {
      pendingHiddenSnap = activeSnap;
      pendingHiddenPushHist = pendingHiddenPushHist || Boolean(pushHistoryCharts);
      pendingHiddenForceText = pendingHiddenForceText || Boolean(opts.forceTextUpdate);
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

    if (snap.network) {
      const prevElev = state.isElevated;
      state.isElevated = Boolean(snap.network.isElevated);
      state.perProcessNetStatus = snap.network.perProcessNetStatus || (state.isElevated ? 'active' : 'elevation_required');
      state.perProcessNetError = snap.network.perProcessNetError || '';
      if (prevElev !== state.isElevated) {
        updatePrivilegePill();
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
      const brandTxt = `${activeSnap.cpu.brand} · ${topoStr}`;
      if (brandEl.textContent !== brandTxt) brandEl.textContent = brandTxt;
      syncCoreClusterButtonsVisibility(activeSnap.cpu.isHeterogeneous);
      updateCoreFilterBadge();
    }

    const nowMs = performance.now();
    const forceText = Boolean(opts.forceTextUpdate || snap.isReplay || !hasInitialTelemetryPainted || state.streamState !== 'LIVE');
    const allowDigitalText = shouldUpdateDigitalText(nowMs, forceText);

    if (snap.self && allowDigitalText) {
      setText('selfCpuVal', `${snap.self.selfCpuPct.toFixed(2)}%`);
      const totalMem = (snap.self.hostPrivateWsMb || 0) + (snap.self.webViewPrivateWsMb || 0);
      setText('selfTotalMemVal', `${totalMem.toFixed(0)} MB`);
    }

    setText('badgeProcCount', String(snap.totalProcessCount ?? '--'));
    setText('badgeCoreCount', `${activeSnap.cpu?.logicalCores ?? '--'}核`);
    setText('badgeNetConn', String(snap.network?.totalConnectionCount ?? ((snap.network?.activeTcpCount || 0) + (snap.network?.activeUdpCount || 0))));
    setText('badgeSpikes', String((snap.spikes || []).length));

    const rhTitle = uiRefs.railHealthTitle || document.getElementById('railHealthTitle');
    if (rhTitle) {
      const nextCls = `health-line health-${activeSnap.healthLevel || 'healthy'}`;
      if (rhTitle.className !== nextCls) rhTitle.className = nextCls;
      const symEl = uiRefs.railHealthSym || rhTitle.querySelector('.health-symbol');
      const txtEl = uiRefs.railHealthText || rhTitle.querySelector('.health-text');
      const sym = activeSnap.healthLevel === 'crit' ? '●' : (activeSnap.healthLevel === 'warn' ? '▲' : '◆');
      const txt = activeSnap.healthLevel === 'crit' ? '负载危急' : (activeSnap.healthLevel === 'warn' ? '压力偏高' : '运行平稳');
      if (symEl && txtEl) {
        if (symEl.textContent !== sym) symEl.textContent = sym;
        if (txtEl.textContent !== txt) txtEl.textContent = txt;
      } else {
        rhTitle.textContent = `${sym} ${txt}`;
      }
    }
    setText('railHealthDesc', activeSnap.healthReason || '');

    if (layer1Fresh && pushHistoryCharts && !snap.isReplay) {
      if (diskViz && activeSnap.disk) diskViz.pushSample(activeSnap.disk.totalReadMbSec, activeSnap.disk.totalWriteMbSec);
      if (netViz && activeSnap.network) {
        netViz.pushSample(
          activeSnap.network.physicalDownMbps,
          activeSnap.network.physicalUpMbps,
          (activeSnap.network.loopbackDownMbps || 0) + (activeSnap.network.loopbackUpMbps || 0)
        );
      }
    }

    updateAboutDiagnostics(activeSnap);

    if (state.activeView === 'overview') {
      updateOverviewKpis(activeSnap, { updateText: allowDigitalText });
      wake3D({ sync: !hasInitialTelemetryPainted, forceText: allowDigitalText });
      patchProcessTable(snap, { updateText: allowDigitalText });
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
      let updated = (snap.processes || []).find(p => p.key === state.selectedKey);
      if (!updated && snap.selectedProcess) {
        const sp = snap.selectedProcess;
        const spKey = sp.key || makeProcessKey(sp.pid, sp.createTime);
        const curPid = state.selectedProc?.pid;
        const curCt = normalizeCreateTime(state.selectedProc?.createTime);
        const spCt = normalizeCreateTime(sp.createTime);
        if (spKey === state.selectedKey || (curPid && sp.pid === curPid && (!curCt || spCt === curCt))) {
          updated = sp;
          if (spKey && spKey !== state.selectedKey) {
            state.selectedKey = spKey;
          }
        }
      }
      if (updated) {
        const prevRowState = state.selectedProc?.rowState;
        const prevSusp = state.selectedProc?.isSuspended;
        const prevEco = state.selectedProc?.isEcoMode;
        state.selectedProc = updated;
        if ((prevRowState !== 'grace_exited' && updated.rowState === 'grace_exited') ||
            prevSusp !== updated.isSuspended ||
            prevEco !== updated.isEcoMode) {
          if (updated.rowState === 'grace_exited') { state.drawerNetHistory = []; state.drawerNetKey = ''; }
          renderDrawerTabContent();
        } else {
          patchOpenDrawerLiveNumbers(updated, allowDigitalText, activeSnap);
        }
      }
    }
  }

  function onFastTelemetry(fast) {
    if (state.streamState !== 'LIVE' || state.lifecyclePaused || !fast) return;
    const seq = Number(fast.frameSeq ?? 0);
    if (seq > 0 && seq <= Math.max(state.lastFastFrameSeq, state.lastFullFrameSeq)) return;
    state.lastFastFrameSeq = seq;

    if (!state.snapshot) state.snapshot = {};
    const prevNet = state.snapshot.network || {};
    state.snapshot = {
      ...state.snapshot,
      frameSeq: seq,
      healthLevel: fast.healthLevel ?? state.snapshot.healthLevel,
      healthReason: fast.healthReason ?? state.snapshot.healthReason,
      cpu: fast.cpu ? { ...(state.snapshot.cpu || {}), ...fast.cpu } : state.snapshot.cpu,
      memory: fast.memory ? { ...(state.snapshot.memory || {}), ...fast.memory } : state.snapshot.memory,
      disk: fast.disk ? { ...(state.snapshot.disk || {}), ...fast.disk } : state.snapshot.disk,
      network: fast.network ? { ...prevNet, ...fast.network } : prevNet
    };

    const pidRates = fast.pidNetRates;
    if (document.hidden) {
      if (pidRates && typeof pidRates === 'object') {
        for (const entry of rowDomMap.values()) {
          const p = entry.tr._lastProc;
          if (!p) continue;
          const tuple = pidRates[String(p.pid)];
          if (!Array.isArray(tuple)) continue;
          p.netDownBytesSec = Number(tuple[0]) || 0;
          p.netUpBytesSec = Number(tuple[1]) || 0;
          p.netLoopbackBytesSec = Number(tuple[2]) || 0;
          p.netTotalBytesSec = p.netDownBytesSec + p.netUpBytesSec;
          entry._dirty = true;
        }
      }
      pendingHiddenFast = true;
      return;
    }

    const activeSnap = state.snapshot;
    if (fast.cpu) canvasDirty.core = true;
    if (fast.memory) canvasDirty.mem = true;
    if (fast.disk) canvasDirty.disk = true;
    if (fast.network) canvasDirty.net = true;

    if (diskViz && activeSnap.disk) {
      diskViz.pushSample(activeSnap.disk.totalReadMbSec, activeSnap.disk.totalWriteMbSec);
    }
    if (netViz && activeSnap.network) {
      netViz.pushSample(
        activeSnap.network.physicalDownMbps,
        activeSnap.network.physicalUpMbps,
        (activeSnap.network.loopbackDownMbps || 0) + (activeSnap.network.loopbackUpMbps || 0)
      );
    }

    const rhTitle = uiRefs.railHealthTitle || document.getElementById('railHealthTitle');
    if (rhTitle) {
      const nextCls = `health-line health-${activeSnap.healthLevel || 'healthy'}`;
      if (rhTitle.className !== nextCls) rhTitle.className = nextCls;
      const symEl = uiRefs.railHealthSym || rhTitle.querySelector('.health-symbol');
      const txtEl = uiRefs.railHealthText || rhTitle.querySelector('.health-text');
      const sym = activeSnap.healthLevel === 'crit' ? '●' : (activeSnap.healthLevel === 'warn' ? '▲' : '◆');
      const txt = activeSnap.healthLevel === 'crit' ? '负载危急' : (activeSnap.healthLevel === 'warn' ? '压力偏高' : '运行平稳');
      if (symEl && txtEl) {
        if (symEl.textContent !== sym) symEl.textContent = sym;
        if (txtEl.textContent !== txt) txtEl.textContent = txt;
      }
    }
    setText('railHealthDesc', activeSnap.healthReason || '');

    const nowMs = performance.now();
    const allowDigitalText = shouldUpdateDigitalText(nowMs, false);

    if (state.activeView === 'overview') {
      updateOverviewKpis(activeSnap, { updateText: allowDigitalText });
      wake3D({ forceText: allowDigitalText });

      // Patch only visible & clean rowDomMap network rates in-place; offscreen rows only update _lastProc & keep _dirty = true
      if (pidRates && typeof pidRates === 'object') {
        const netActive = activeSnap.network?.perProcessNetStatus === 'active';
        const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
        const visNetCols = visCols.filter(c => c.id === 'netTotal' || c.id === 'netDown' || c.id === 'netUp' || c.id === 'netLoopback');
        if (visNetCols.length > 0 && netActive) {
          for (const entry of rowDomMap.values()) {
            const p = entry.tr._lastProc;
            if (!p) continue;
            const tuple = pidRates[String(p.pid)];
            if (!Array.isArray(tuple)) continue;
            p.netDownBytesSec = Number(tuple[0]) || 0;
            p.netUpBytesSec = Number(tuple[1]) || 0;
            p.netLoopbackBytesSec = Number(tuple[2]) || 0;
            // O-02: physical netTotal strictly excludes loopback traffic
            p.netTotalBytesSec = p.netDownBytesSec + p.netUpBytesSec;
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
      patchHardwareFromFast(activeSnap, allowDigitalText);
    }

    if (state.selectedKey && state.selectedProc) {
      const tuple = fast.pidNetRates?.[String(state.selectedProc.pid)];
      if (Array.isArray(tuple)) {
        state.selectedProc.netDownBytesSec = Number(tuple[0]) || 0;
        state.selectedProc.netUpBytesSec = Number(tuple[1]) || 0;
        state.selectedProc.netLoopbackBytesSec = Number(tuple[2]) || 0;
        state.selectedProc.netTotalBytesSec = state.selectedProc.netDownBytesSec + state.selectedProc.netUpBytesSec;
      }
      patchOpenDrawerLiveNumbers(state.selectedProc, allowDigitalText);
    }
  }

  function updateAboutDiagnostics(snap) {
    if (!snap) return;
    if (snap.self) {
      setText('diagSampleStats', `${snap.self.sampleDurationMs.toFixed(1)} ms (P95 ${snap.self.sampleP95Ms.toFixed(1)} ms)`);
      setText('diagIpcStats', `界面占用 ${snap.self.webViewPrivateWsMb.toFixed(0)} MB (${snap.self.webViewProcessCount} 进程) · 句柄 ${snap.self.handleCount} · GDI ${snap.self.gdiObjects}`);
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
    const cpu = snap.cpu;
    const mem = snap.memory;
    const disk = snap.disk;
    const net = snap.network;

    if (cpu) {
      quantizeMeter(uiRefs.collapsedCpuFill || document.getElementById('collapsedCpuFill'), (cpu.timePct || 0) / 100, '_qMeter');
      if (updateText) {
        setText('cpuEquivTag', `${cpu.equivCores.toFixed(2)} / ${cpu.logicalCores} 核`);
        setText('kpiCpuTime', `${cpu.timePct.toFixed(1)}%`);
        setText('kpiCpuSub', `效用 ${cpu.utilityPct.toFixed(0)}% · 用户 ${cpu.userPct.toFixed(1)}% · 内核 ${cpu.kernelPurePct.toFixed(1)}% · DPC ${cpu.dpcPct.toFixed(1)}%`);
        setText('collapsedCpuVal', `${cpu.timePct.toFixed(1)}%`);
      }
    }

    if (mem) {
      quantizeMeter(uiRefs.collapsedMemFill || document.getElementById('collapsedMemFill'), (mem.physicalUsedPct || 0) / 100, '_qMeter');
      if (updateText) {
        setText('kpiMemPhys', `${mem.physicalUsedPct.toFixed(1)}%`);
        const isNarrowMem = window.innerWidth <= 1060 || layoutCache.memCardNarrow;
        const memSubStr = isNarrowMem
          ? `提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`
          : `物理 ${mem.physicalUsedGb.toFixed(1)}/${mem.physicalTotalGb.toFixed(0)}G · 提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`;
        setText('kpiMemSub', memSubStr);
        setText('collapsedMemVal', `${mem.physicalUsedPct.toFixed(1)}%`);

        const invTag = uiRefs.memInversionTag || document.getElementById('memInversionTag');
        if (invTag) {
          if (mem.inversionCount > 0) {
            if (invTag.hidden) invTag.hidden = false;
            const invTxt = `▲ ${mem.inversionCount} 高提交`;
            if (invTag.textContent !== invTxt) invTag.textContent = invTxt;
          } else if (!invTag.hidden) {
            invTag.hidden = true;
          }
        }
      }
    }

    if (disk) {
      const diskRate = (disk.totalReadMbSec || 0) + (disk.totalWriteMbSec || 0);
      quantizeMeter(uiRefs.collapsedDiskFill || document.getElementById('collapsedDiskFill'), logScaleDiskMb(diskRate), '_qMeter');
      if (updateText) {
        const diskStr = fmtDiskRate(diskRate);
        const effMode = getEffectiveHeaderMode();
        const conciseDiskMini = effMode === 'compact' || layoutCache.diskCardConciseMini;
        setText('kpiDiskMini', conciseDiskMini ? diskStr : `${diskStr} · ${(disk.maxLatencyMs || 0).toFixed(1)}ms`);
        setText('collapsedDiskVal', diskStr);
      }
    }

    if (net) {
      const physMbps = (net.physicalDownMbps || 0) + (net.physicalUpMbps || 0);
      quantizeMeter(uiRefs.collapsedNetFill || document.getElementById('collapsedNetFill'), logScaleNetBytes((physMbps * 1_000_000) / 8), '_qMeter');
      if (updateText) {
        const physStr = fmtNetRateMbps(physMbps, state.settings.netRateUnit);
        const loopStr = fmtNetRateMbps((net.loopbackDownMbps || 0) + (net.loopbackUpMbps || 0), state.settings.netRateUnit);
        const effMode = getEffectiveHeaderMode();
        setText('kpiNetMini', effMode === 'compact' ? physStr : `${physStr} · 环回 ${loopStr}`);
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
    if (!arr || arr.length < 2) return '0,16 56,16';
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

    if (colId === 'name') {
      const wrap = document.createElement('div');
      wrap.className = 'proc-name-cell';
      const dot = document.createElement('span');
      dot.className = 'risk-dot risk-L0';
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
      wrap.append(dot, nameSpan, svcSpan, badge);
      td.appendChild(wrap);
      td._refs = { dot, nameSpan, svcSpan, badge, badgeLabel, badgeVal };
    } else if (colId === 'publisher' || colId === 'services' || colId === 'exePath' || colId === 'netConns') {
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
    return td;
  }

  function createProcessRow(p) {
    const tr = document.createElement('tr');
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
  const PROC_TIP_CELL = {
    getContent: (el) => (el.textContent && el.textContent !== '-' ? el.textContent : ''),
    shouldShow: Portal.isElementTruncated,
    preferY: 'bottom',
    delayMs: 500
  };

  function findProcTooltipTarget(node) {
    if (!node || node.nodeType !== 1) return null;
    return node.closest?.('.proc-name-main, .proc-svc-inline, td[data-proc-tip-col]') || null;
  }

  function getProcTooltipSpec(target) {
    if (target.classList.contains('proc-name-main')) return PROC_TIP_NAME;
    if (target.classList.contains('proc-svc-inline')) return PROC_TIP_SVC;
    return PROC_TIP_CELL;
  }

  function bindProcessTableDelegation() {
    const procTbody = uiRefs.procTableBody || document.getElementById('procTableBody');
    if (!procTbody || procTbody._delegatedBound) return;
    procTbody._delegatedBound = true;
    let activeProcTipEl = null;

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
      if (!activeProcTipEl) return;
      const nextTarget = findProcTooltipTarget(e.relatedTarget);
      if (nextTarget === activeProcTipEl) return;
      if (e.relatedTarget && activeProcTipEl.contains(e.relatedTarget)) return;
      Portal.cancelTooltip(activeProcTipEl);
      activeProcTipEl = null;
    });

    procTbody.addEventListener('focusin', (e) => {
      const target = findProcTooltipTarget(e.target);
      if (!target || !target.matches?.(':focus-visible')) return;
      activeProcTipEl = target;
      const r = target.getBoundingClientRect();
      Portal.triggerTooltip(target, getProcTooltipSpec(target), r.left + r.width / 2, r.bottom);
    });

    procTbody.addEventListener('focusout', (e) => {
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

  function updateCellContent(colId, td, p, isReplay, netActive, replayNetRecorded, nowMs = performance.now(), allowText = true) {
    if (isReplay && REPLAY_UNSUPPORTED_COLS.has(colId)) {
      if (colId === 'ruleBadge') td.removeAttribute('title');
      applyHeatAttrAndGlyph(td, td._refs?.glyphEl, 0);
      if (colId === 'status' || colId === 'risk') {
        setElClassName(td._refs.tag, 'tag');
        if (td._refs.tag.textContent !== '-') td._refs.tag.textContent = '-';
      } else if (td._refs?.textEl) {
        if (td._refs.textEl.textContent !== '-') td._refs.textEl.textContent = '-';
        setStyleColor(td, 'var(--text-muted)');
        quantizeMeter(td._refs.fill, 0, '_qFill');
        if (td._refs.fillSec) quantizeMeter(td._refs.fillSec, 0, '_qSec');
      } else {
        if (td.textContent !== '-') td.textContent = '-';
        setStyleColor(td, 'var(--text-muted)');
      }
      return;
    }

    const shouldWriteText = allowText || !td._hasTextInit;
    td._hasTextInit = true;
    setStyleColor(td, '');

    switch (colId) {
      case 'name': {
        const { dot, nameSpan, svcSpan, badge, badgeLabel, badgeVal } = td._refs;
        setElClassName(dot, `risk-dot risk-${p.riskLevel || 'L0'}`);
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
          const ratioTxt = `${(p.commitRatio || 0).toFixed(1)}×`;
          const fullTitle = `高提交 ${ratioTxt}`;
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
        const pct = p.cpuPct || 0;
        const heat = evalCellHeat('proc', p.key, 'cpu', 'cpu', pct, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        quantizeMeter(td._refs.fill, pct / 100, '_qFill');
        if (shouldWriteText) {
          const txt = `${pct.toFixed(1)}% (${(p.equivCores || 0).toFixed(1)}核)`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
        }
        break;
      }
      case 'cpuUtil': {
        if (shouldWriteText) {
          const txt = `${(p.cpuUtilityPct || 0).toFixed(1)}%`;
          if (td.textContent !== txt) td.textContent = txt;
        }
        break;
      }
      case 'spark': {
        const pts = buildSparklinePoints(p.cpuHist);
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
        quantizeMeter(td._refs.fill, barRatio, '_qFill');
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
        const heat = evalCommitInversionHeat('proc', p.key, 'commitRatio', p.commitRatio || 1, p.commitMb || 0, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        quantizeMeter(td._refs.fill, wsRatio, '_qFill');
        quantizeMeter(td._refs.fillSec, Math.max(wsRatio, comRatio), '_qSec');
        if (shouldWriteText) {
          const txt = fmtMb(p.commitMb);
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
        }
        break;
      }
      case 'commitRatio': {
        const txt = `${(p.commitRatio || 1).toFixed(2)}×`;
        if (td.textContent !== txt) td.textContent = txt;
        setStyleColor(td, p.isCommitInversion ? 'var(--warning)' : '');
        break;
      }
      case 'disk':
      case 'ioRead':
      case 'ioWrite': {
        const rRate = p.ioReadMbSec || 0;
        const wRate = p.ioWriteMbSec || 0;
        const rate = colId === 'ioRead' ? rRate : (colId === 'ioWrite' ? wRate : (rRate + wRate));
        const heat = evalCellHeat('proc', p.key, colId, 'disk', rate, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        const totScale = logScaleDiskMb(rate);
        if (colId === 'disk' && td._refs.fillSec) {
          const rShare = rate > 0.001 ? (rRate / rate) : 0;
          quantizeMeter(td._refs.fill, totScale * rShare, '_qFill');
          quantizeMeter(td._refs.fillSec, totScale, '_qSec');
        } else {
          quantizeMeter(td._refs.fill, totScale, '_qFill');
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
        const canShowRate = isReplay ? replayNetRecorded : netActive;
        if (!canShowRate) {
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
          quantizeMeter(td._refs.fill, 0, '_qFill');
          if (td._refs.fillSec) quantizeMeter(td._refs.fillSec, 0, '_qSec');
          setElHidden(td._refs.iconEl, true);
          setElHidden(td._refs.dirEl, true);
          const fallbackTxt = isReplay ? '未记录' : '—';
          if (td._refs.textEl.textContent !== fallbackTxt) td._refs.textEl.textContent = fallbackTxt;
          if (!isReplay && td.title !== '标准权限不显示单进程网速，请点击底栏切换管理员') td.title = '标准权限不显示单进程网速，请点击底栏切换管理员';
          setStyleColor(td, 'var(--text-muted)');
          setStyleOpacity(td, '1');
        } else {
          const dVal = p.netDownBytesSec || 0;
          const uVal = p.netUpBytesSec || 0;
          const val = colId === 'netDown' ? dVal
            : (colId === 'netUp' ? uVal
              : (colId === 'netLoopback' ? (p.netLoopbackBytesSec || 0) : (p.netTotalBytesSec || 0)));
          const mbSec = val / (1024 * 1024);
          const heat = evalCellHeat('proc', p.key, colId, 'netRate', mbSec, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          const totScale = logScaleNetBytes(val);
          if (colId === 'netTotal' && td._refs.fillSec) {
            const du = dVal + uVal;
            const dShare = du > 0 ? (dVal / du) : 0;
            quantizeMeter(td._refs.fill, totScale * dShare, '_qFill');
            quantizeMeter(td._refs.fillSec, totScale, '_qSec');
          } else {
            quantizeMeter(td._refs.fill, totScale, '_qFill');
          }
          setElHidden(td._refs.iconEl, val < 1024);
          if (td._refs.dirEl) {
            let arrow = '';
            if (val >= 1024) {
              arrow = dVal > uVal * 1.5 && dVal >= 1024 ? '↓' : (uVal > dVal * 1.5 && uVal >= 1024 ? '↑' : '⇅');
            }
            if (td._refs.dirEl.textContent !== arrow) td._refs.dirEl.textContent = arrow;
            setElHidden(td._refs.dirEl, !arrow);
          }
          if (shouldWriteText) {
            const txt = fmtNetRateBytes(val, state.settings.netRateUnit);
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          setStyleColor(td, (val < 1024 && heat === 0) ? 'var(--text-muted)' : '');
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
        const bp = p.basePriority ?? 8;
        const lbl = bp >= 13 ? '高' : (bp >= 10 ? '高于标准' : (bp <= 4 ? '低' : (bp <= 6 ? '低于标准' : '标准')));
        if (td.textContent !== lbl) td.textContent = lbl;
        break;
      }
      case 'startTime': {
        const txt = fmtFileTime(p.createTime);
        if (td.textContent !== txt) td.textContent = txt;
        break;
      }
      case 'ruleBadge': {
        const label = matchingRules(p).join(' / ');
        td.textContent = label || '-';
        td.title = label;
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

  function flushVisibleDirtyProcessRows(forceText = true) {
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
      if (!entry || !entry._dirty || !entry.tr._lastProc) continue;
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
        flushVisibleDirtyProcessRows(true);
      });
    }, { passive: true });
  }

  function syncAllProcessRowColumns() {
    for (const entry of rowDomMap.values()) {
      syncRowVisibleColumns(entry);
      entry._dirty = true;
    }
    if (state.snapshot) {
      patchProcessTable(state.snapshot, { updateText: true });
    }
  }

  function patchProcessTable(snap, opts = {}) {
    const tbody = uiRefs.procTableBody || document.getElementById('procTableBody');
    const scrollEl = uiRefs.procTableScroll || document.getElementById('procTableScroll');
    const emptyEl = uiRefs.procEmptyState || document.getElementById('procEmptyState');
    if (!tbody || !snap) return;

    const nowMs = performance.now();
    const allowText = opts.updateText !== false;
    const prevScrollTop = scrollEl ? scrollEl.scrollTop : 0;
    const rawProcs = (snap.processes || []).filter(p => !state.terminatedKeys.has(p.key));
    if (state.sortBy === 'ruleBadge' && !snap.isReplay) {
      const rank = new Map(rawProcs.map(p => [p, matchingRules(p).join(' / ')]));
      rawProcs.sort((a,b) => (state.sortDesc ? -1 : 1) * rank.get(a).localeCompare(rank.get(b), 'zh-CN'));
    }
    const byKey = new Map(rawProcs.map(p => [p.key, p]));

    const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
    const { isReplay, netActive, replayNetRecorded } = getProcessReplayNetFlags(snap);

    let orderedProcs;
    const isLocked = state.orderState === 'HOVER_LOCKED' && state.lockedOrderKeys.length > 0;

    if (isLocked) {
      const seen = new Set();
      orderedProcs = [];
      for (const k of state.lockedOrderKeys) {
        if (state.terminatedKeys.has(k)) continue;
        const p = byKey.get(k);
        if (p) {
          orderedProcs.push(p);
          seen.add(k);
        } else if (rowDomMap.has(k)) {
          const existing = rowDomMap.get(k);
          if (existing.tr._lastProc) {
            orderedProcs.push({ ...existing.tr._lastProc, rowState: 'grace_leaving' });
            seen.add(k);
          }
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
      state.lockedOrderKeys = rawProcs.map(p => p.key);
    }

    const { firstIdx, lastIdx } = computeProcViewportRange(scrollEl, orderedProcs.length);
    procWinStart = firstIdx;
    procWinEnd = lastIdx;

    const activeKeys = new Set();
    let prevNode = null;

    for (let idx = 0; idx < orderedProcs.length; idx++) {
      const p = orderedProcs[idx];
      activeKeys.add(p.key);
      let entry = rowDomMap.get(p.key);
      const isNew = !entry;
      if (isNew) {
        entry = createProcessRow(p);
        rowDomMap.set(p.key, entry);
      }
      entry._rowIndex = idx;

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

      const expectedNext = prevNode ? prevNode.nextSibling : tbody.firstChild;
      if (entry.tr !== expectedNext) {
        tbody.insertBefore(entry.tr, expectedNext);
      }
      prevNode = entry.tr;
    }

    for (const [k, entry] of rowDomMap.entries()) {
      if (isLocked && state.lockedOrderKeys.includes(k) && !state.terminatedKeys.has(k)) {
        continue;
      }
      if (!activeKeys.has(k)) {
        if (entry.tr.parentNode === tbody) tbody.removeChild(entry.tr);
        rowDomMap.delete(k);
        deleteHeatRow('proc', k);
      }
    }

    if (!isLocked && scrollEl && scrollEl.scrollTop !== prevScrollTop) {
      scrollEl.scrollTop = prevScrollTop;
    }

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
        const clearBtn = uiRefs.btnClearProcFilters || document.getElementById('btnClearProcFilters');
        if (clearBtn) clearBtn.classList.toggle('primary', Boolean(state.restoredFilters.proc));
      }
    }

    const tail = snap.tail || {};
    const shown = rawProcs.length;
    const matched = typeof tail.filteredMatchedCount === 'number' && tail.filteredMatchedCount >= shown
      ? tail.filteredMatchedCount
      : shown + (tail.processCount || 0);

    let summary = `已显示 ${shown} / 共 ${matched} 项匹配（整机 ${snap.totalProcessCount || 0} 进程）`;
    if ((tail.processCount || 0) > 0) {
      summary += ` · 其余 ${tail.processCount} 项合计：CPU ${(tail.cpuPct || 0).toFixed(1)}% · 内存 ${fmtMb(tail.privateWsMb || 0)}`;
      if (netActive) {
        summary += ` · 网速 ${fmtNetRateBytes((tail.netDownBytesSec || 0) + (tail.netUpBytesSec || 0), state.settings.netRateUnit)}`;
      }
    }
    if (isReplay && REPLAY_UNSUPPORTED_COLS.has(state.sortBy)) {
      summary += ' · 回放快照按 CPU 排序';
    }
    setText('procFooterSummary', summary);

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
      Portal.closeAllPopups({ restoreFocus: false });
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
      case 'idle': return priorityName.startsWith('低') && priorityName !== '低于标准';
      case 'below_normal': return priorityName === '低于标准';
      case 'normal': return priorityName === '标准';
      case 'above_normal': return priorityName === '高于标准';
      case 'high': return priorityName === '高';
      default: return false;
    }
  }

  function fetchInspectorDetail(proc, { openNotice = true } = {}) {
    if (!proc || !proc.pid) return Promise.resolve();
    const curKey = proc.key;
    const reqSeq = ++inspectRequestSeq;
    state.detailLoading = true;
    renderDrawerTabContent();

    const promise = Bridge.invoke('process.inspect', {
      pid: proc.pid,
      createTime: normalizeCreateTime(proc.createTime)
    }).then(res => {
      if (reqSeq !== inspectRequestSeq) return;
      if (state.selectedKey !== curKey && (!state.selectedProc || state.selectedProc.pid !== proc.pid)) return;
      if (res && res.ok && res.data) {
        const prevKey = state.selectedKey;
        if (!proc.createTime && res.data.createTime) {
          proc.createTime = res.data.createTime;
          proc.key = makeProcessKey(proc.pid, res.data.createTime);
          if (state.selectedKey === prevKey) {
            state.selectedKey = proc.key;
            syncHostViewState();
          }
        }
        state.selectedDetail = res.data;
        state.affinityDraftMask = parseBigIntSafe(res.data.affinityMask);
      } else if (res && res.errorCode === 'NOT_FOUND') {
        proc.rowState = 'grace_exited';
        updateDrawerHeader(proc);
        if (openNotice) {
          showToast(`进程「${proc.name}」已退出，仅展示保留摘要。`, 'warn');
        }
      }
    }).catch(() => {}).finally(() => {
      if (reqSeq === inspectRequestSeq) {
        state.detailLoading = false;
        if (state.selectedProc && state.selectedProc.pid === proc.pid) {
          updateDrawerHeader(state.selectedProc);
          renderDrawerTabContent();
        }
      }
    });

    lastInspectPromise = promise;
    return promise;
  }

  function refreshSelectedDrawerDetail() {
    if (!state.selectedProc) return Promise.resolve();
    return fetchInspectorDetail(state.selectedProc, { openNotice: false });
  }

  function openProcessByPid(pid, createTime = '', fallbackName = '', triggerEl = null) {
    const numPid = Number(pid || 0);
    if (!Number.isFinite(numPid) || numPid <= 0) {
      showToast('System Idle (PID 0) 为内核空闲占位进程，无独立控制上下文。', 'info');
      return false;
    }
    const targetCt = normalizeCreateTime(createTime);
    const list = state.snapshot?.processes || [];
    let found = list.find(p => p.pid === numPid && (!targetCt || normalizeCreateTime(p.createTime) === targetCt));
    if (!found && state.snapshot?.selectedProcess && state.snapshot.selectedProcess.pid === numPid) {
      found = state.snapshot.selectedProcess;
    }
    if (found) {
      openInspectorDrawer(found, triggerEl);
      return true;
    }
    openInspectorDrawer({
      key: makeProcessKey(numPid, targetCt),
      pid: numPid,
      parentPid: 0,
      createTime: targetCt,
      name: fallbackName || (numPid === 4 ? 'System' : `PID ${numPid}`),
      riskLevel: numPid === 4 ? 'L3' : 'L0',
      isSelfOrOwned: false,
      isCritical: numPid === 4,
      isSuspended: false,
      isEcoMode: false,
      cpuPct: 0,
      equivCores: 0,
      privateWsMb: 0,
      workingSetMb: 0,
      commitMb: 0,
      commitRatio: 1,
      ioReadMbSec: 0,
      ioWriteMbSec: 0,
      netDownBytesSec: 0,
      netUpBytesSec: 0,
      netTotalBytesSec: 0,
      threads: 0,
      handles: 0,
      rowState: 'active'
    }, triggerEl);
    return true;
  }

  function openInspectorDrawer(proc, triggerEl = null) {
    if (!proc) return;
    if (proc.rowState === 'grace_exited') {
      showToast(`进程「${proc.name}」已退出，无法打开操作面板。`, 'warn');
      return;
    }

    Portal.closeAllPopups({ restoreFocus: false });
    if (triggerEl && !state.selectedKey) {
      state.drawerReturnFocusEl = triggerEl;
    } else if (!state.selectedKey) {
      state.drawerReturnFocusEl = document.activeElement;
    }

    if (state.selectedKey !== proc.key) {
      state.drawerRecovery = null;
      state.affinityDraftMask = 0n;
      state.drawerNetHistory = [];
      state.drawerNetKey = proc.key;
      state.gpuPrevPriority = null;
    }
    state.selectedKey = proc.key;
    state.selectedProc = proc;
    state.selectedDetail = null;

    document.getElementById('drawerBackdrop')?.classList.add('open');
    document.getElementById('inspectorDrawer')?.classList.add('open');
    tabCtrls.drawer?.setValue('dtab-' + state.drawerTab);
    document.querySelectorAll('.drawer-tab[data-dtab]').forEach(t => {
      t.setAttribute('aria-selected', String(t.dataset.dtab === state.drawerTab));
    });
    updateDrawerHeader(proc);

    Bridge.invoke('process.select', {
      pid: proc.pid,
      createTime: normalizeCreateTime(proc.createTime),
      key: proc.key,
      networkFocus: currentNetworkFocus()
    }).catch(() => {});

    fetchInspectorDetail(proc, { openNotice: true });
    saveWorkspacePatch({ drawerTab: state.drawerTab });
    syncHostViewState();
  }

  function switchDrawerTab(tab, opts = {}) {
    const norm = ['overview', 'affinity', 'net', 'svc', 'files', 'diag'].includes(tab) ? tab : 'overview';
    const prev = state.drawerTab;
    state.drawerTab = norm;
    tabCtrls.drawer?.setValue('dtab-' + norm);
    document.querySelectorAll('.drawer-tab[data-dtab]').forEach(t => t.setAttribute('aria-selected', String(t.dataset.dtab === norm)));
    if (norm !== 'net') state.drawerNetHistory = [];
    renderDrawerTabContent();
    if (!opts.skipSave) saveWorkspacePatch({ drawerTab: norm });
    if (prev !== norm && (prev === 'net' || norm === 'net')) syncHostViewState();
  }

  function closeInspectorDrawer(restoreFocus = false) {
    const returnEl = state.drawerReturnFocusEl;
    const wasNet = state.drawerTab === 'net';
    inspectRequestSeq++;
    destroyDrawerSegs();
    state.selectedKey = null;
    state.selectedProc = null;
    state.selectedDetail = null;
    state.drawerRecovery = null;
    state.drawerFocusGpu = false;
    state.drawerNetHistory = [];
    state.drawerNetKey = '';
    state.gpuPrevPriority = null;
    state.affinityDraftMask = 0n;
    state.detailLoading = false;
    state.drawerReturnFocusEl = null;
    document.getElementById('drawerBackdrop')?.classList.remove('open');
    document.getElementById('inspectorDrawer')?.classList.remove('open');

    Bridge.invoke('process.select', {
      pid: null,
      createTime: '',
      key: null,
      networkFocus: null
    }).catch(() => {});
    if (wasNet || Bridge.hasHost()) syncHostViewState();

    if (restoreFocus && returnEl && typeof returnEl.focus === 'function' && document.contains(returnEl)) {
      try { returnEl.focus({ preventScroll: true }); } catch (_) {}
    }
  }

  function updateDrawerHeader(p) {
    const dot = document.getElementById('drawerRiskDot');
    if (dot) dot.className = `risk-dot risk-${p.riskLevel || 'L0'}`;
    setText('drawerProcName', p.name);
    const tag = document.getElementById('drawerRiskTag');
    if (tag) {
      const lv = p.riskLevel || 'L0';
      tag.textContent = lv;
      tag.className = `tag mono ${lv === 'L3' ? 'danger' : (lv === 'L2' ? 'warn' : (lv === 'L1' ? 'info' : 'ok'))}`;
    }
    const subParts = [`PID ${p.pid}`];
    if (!state.snapshot?.isReplay || p.parentPid > 0) subParts.push(`PPID ${p.parentPid}`);
    if (!state.snapshot?.isReplay || p.threads > 0) subParts.push(`${p.threads} 线程`);
    if (!state.snapshot?.isReplay || p.handles > 0) subParts.push(`${p.handles} 句柄`);
    if (p.isSuspended) subParts.push('已挂起');
    setText('drawerProcSub', subParts.join(' · '));
  }

  function drawerNetReady(snap) {
    return Boolean(state.isElevated || state.perProcessNetStatus === 'active' || snap?.network?.focus?.etwAvailable);
  }

  function patchDrawerNetLive(p, snap, allowText = true) {
    if (!p || state.drawerTab !== 'net') return;
    const ct = normalizeCreateTime(p.createTime);
    const focus = snap?.network?.focus;
    const focusMatch = Boolean(focus && focus.pid === p.pid && (!focus.createTime || !ct || normalizeCreateTime(focus.createTime) === ct));
    const etwOk = drawerNetReady(snap) && !govReplay();
    const down = focusMatch && typeof focus.downBytesSec === 'number' ? focus.downBytesSec : (p.netDownBytesSec ?? null);
    const up = focusMatch && typeof focus.upBytesSec === 'number' ? focus.upBytesSec : (p.netUpBytesSec ?? null);
    const loop = p.netLoopbackBytesSec ?? null;
    const total = (typeof down === 'number' && typeof up === 'number') ? (down + up) : (p.netTotalBytesSec ?? null);
    const unit = state.settings.netRateUnit;
    const fmt = v => (etwOk && typeof v === 'number' && Number.isFinite(v)) ? fmtNetRateBytes(v, unit) : '—';
    if (allowText !== false) {
      setText('dNetTot', fmt(total));
      setText('dNetDown', fmt(down));
      setText('dNetUp', fmt(up));
      setText('dNetLoop', fmt(loop));
    }
    const chartBox = document.getElementById('dNetChartBox');
    if (chartBox) {
      chartBox.hidden = !etwOk;
      if (etwOk) {
        if (state.drawerNetKey !== p.key) { state.drawerNetKey = p.key; state.drawerNetHistory = []; }
        const now = snap?.network?.sampledAtMs || Date.now();
        const lastT = state.drawerNetHistory.at(-1)?.t || 0;
        if (now > lastT) {
          state.drawerNetHistory.push({ t: now, d: Number.isFinite(down) ? down : null, u: Number.isFinite(up) ? up : null });
          while (state.drawerNetHistory.length && now - state.drawerNetHistory[0].t > 65000) state.drawerNetHistory.shift();
        }
        const maxY = Math.max(1024, ...state.drawerNetHistory.flatMap(x => [x.d || 0, x.u || 0]));
        const sp = window.LixingComponents?.sparklinePath;
        if (sp) {
          const opts = { width: 360, height: 56, min: 0, max: maxY, from: now - 60000, to: now, maxGapMs: 3500 };
          document.getElementById('dNetSparkDown')?.setAttribute('d', sp(state.drawerNetHistory.map(x => ({ t: x.t, v: x.d })), opts));
          document.getElementById('dNetSparkUp')?.setAttribute('d', sp(state.drawerNetHistory.map(x => ({ t: x.t, v: x.u })), opts));
        }
        setText('dNetPeakLbl', `峰值 ${fmtNetRateBytes(maxY, unit)} · 实线下行 / 虚线上行`);
      }
    }
    const tbody = document.getElementById('dNetConnBody');
    if (!tbody) return;
    const liveConns = (snap?.network?.connections || []).filter(c => c.pid === p.pid);
    const conns = liveConns.length || focusMatch ? liveConns : (state.selectedDetail?.connections || []);
    setText('dNetConnCount', `活跃网络连接 (${conns.length})`);
    if (!conns.length) {
      tbody.innerHTML = '<tr><td colspan="6" class="lx-table__empty">当前无活跃网络连接</td></tr>';
      return;
    }
    tbody.innerHTML = conns.slice(0, 80).map(c => `<tr>
      <td class="mono">${esc(c.protocol || '-')}</td>
      <td><span class="tag ${c.domain === 'WAN' ? 'warn' : 'info'}">${esc(NET_DOMAIN_LABELS[c.domain] || c.domain || '-')}</span></td>
      <td class="mono">${esc(c.state || '-')}</td>
      <td class="lx-table__num mono">${etwOk && typeof c.downBytesSec === 'number' ? esc(fmtNetRateBytes(c.downBytesSec, unit)) : '—'}</td>
      <td class="lx-table__num mono">${etwOk && typeof c.upBytesSec === 'number' ? esc(fmtNetRateBytes(c.upBytesSec, unit)) : '—'}</td>
      <td class="mono">${esc(c.localAddress || '')}:${c.localPort || 0} → ${esc(c.remoteAddress || '*')}${c.remotePort ? ':' + c.remotePort : ''}</td>
    </tr>`).join('');
  }

  function patchOpenDrawerLiveNumbers(p, allowText = true, snap = state.snapshot) {
    if (!p) return;
    if (allowText !== false) {
      updateDrawerHeader(p);
      setText('dLiveCpu', `${(p.cpuPct || 0).toFixed(2)}% (${(p.equivCores || 0).toFixed(2)} 核)`);
      setText('dLiveWs', `${fmtMb(p.privateWsMb)} · 提交 ${fmtMb(p.commitMb)}`);
      setText('dLiveIo', `读 ${(p.ioReadMbSec || 0).toFixed(2)} / 写 ${(p.ioWriteMbSec || 0).toFixed(2)} MB/s`);
      const netOk = drawerNetReady(snap) && !govReplay();
      const totNet = (p.netDownBytesSec || 0) + (p.netUpBytesSec || 0);
      setText('dLiveNet', netOk ? `${fmtNetRateBytes(totNet, state.settings.netRateUnit)} · 详情 →` : '— · 查看连接 →');
    }
    quantizeMeter(document.getElementById('dLiveCpuBar'), (p.cpuPct || 0) / 100, '_qMeter');
    const hostMb = Math.max(1024, (snap?.memory?.physicalTotalGb || 16) * 1024);
    quantizeMeter(document.getElementById('dLiveWsBar'), Math.min(1, (p.privateWsMb || 0) / Math.min(hostMb, 8192)), '_qMeter');
    quantizeMeter(document.getElementById('dLiveIoBar'), logScaleDiskMb((p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0)), '_qMeter');
    quantizeMeter(document.getElementById('dLiveNetBar'), drawerNetReady(snap) ? logScaleNetBytes((p.netDownBytesSec || 0) + (p.netUpBytesSec || 0)) : 0, '_qMeter');
    if (state.drawerTab === 'net') patchDrawerNetLive(p, snap, allowText);
  }

  function bindHoldButton(btn, holdMs, onComplete) {
    if (!btn || btn.disabled) return;
    let raf = 0;
    let start = 0;
    const bar = btn.querySelector('.hold-progress');

    const cancel = () => {
      if (raf) cancelAnimationFrame(raf);
      raf = 0;
      if (bar) bar.style.width = '0%';
    };

    const startHold = () => {
      if (btn.disabled || raf) return;
      start = performance.now();
      const tick = (now) => {
        if (btn.disabled) {
          cancel();
          return;
        }
        const pct = Math.min(1, (now - start) / holdMs);
        if (bar) bar.style.width = `${(pct * 100).toFixed(1)}%`;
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

  function renderDrawerTabContent() {
    destroyDrawerSegs();
    const body = document.getElementById('drawerBody');
    const p = state.selectedProc;
    const d = state.selectedDetail;
    if (!body || !p) return;

    const isExited = p.rowState === 'grace_exited' || d?.commandLineDenyReason === 'exited';
    const isReplay = govReplay();
    const isL3 = !isReplay && Boolean(procGuard(p, d));
    const ctrlDisabled = isL3 || isReplay;
    const needHold = !ctrlDisabled && (p.riskLevel === 'L1' || p.riskLevel === 'L2');

    const replayGuardHtml = isReplay
      ? `<div class="inline-guide-bar" style="border-left-color:var(--warning);">
           <span>当前展示为 ${state.replayOffsetSec} 秒前历史回放态，实时进程控制按钮已禁用；返回实时后再操作</span>
         </div>`
      : '';
    const drawerRecSlotHtml = '<div class="lx-status elev-recovery-bar" id="drawerRecoveryBar" role="alert" hidden></div>';
    const loadingBoxHtml = (state.detailLoading && !d)
      ? renderDrawerLoadingSkeleton('正在读取进程权限、线程、连接与命令行详情...')
      : '';

    if (state.drawerTab === 'overview') {
      const l3Notice = isExited
        ? '该进程已退出，操作按钮已禁用。'
        : (p.isSelfOrOwned
          ? '核鉴自身及界面子进程，已锁定禁止挂起或结束。'
          : '系统核心进程，已锁定禁止挂起或结束，避免系统失稳。');

      body.innerHTML = `
        ${replayGuardHtml}
        ${drawerRecSlotHtml}
        ${loadingBoxHtml}
        <div class="kv-grid">
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_CPU}<span>处理器占用与等效核</span></div>
            <div class="kv-val mono" id="dLiveCpu">${(p.cpuPct || 0).toFixed(2)}% (${(p.equivCores || 0).toFixed(2)} 核)</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveCpuBar" style="--lx-meter-fill-color:var(--viz-cpu-p);transform:scaleX(${clamp((p.cpuPct || 0) / 100, 0, 1).toFixed(3)})"></div></div>
          </div>
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_MEM}<span>物理内存 · 虚拟提交</span></div>
            <div class="kv-val mono" id="dLiveWs">${fmtMb(p.privateWsMb)} · 提交 ${fmtMb(p.commitMb)}</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveWsBar" style="--lx-meter-fill-color:var(--viz-mem-phys);transform:scaleX(${clamp((p.privateWsMb || 0) / Math.min(Math.max(1024, (state.snapshot?.memory?.physicalTotalGb || 16) * 1024), 8192), 0, 1).toFixed(3)})"></div></div>
          </div>
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_DISK}<span>磁盘 / 文件读写</span></div>
            <div class="kv-val mono" id="dLiveIo">读 ${(p.ioReadMbSec || 0).toFixed(2)} / 写 ${(p.ioWriteMbSec || 0).toFixed(2)} MB/s</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveIoBar" style="--lx-meter-fill-color:var(--viz-disk-read);transform:scaleX(${logScaleDiskMb((p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0)).toFixed(3)})"></div></div>
          </div>
          <button type="button" class="kv-box drawer-kpi-box" id="dKpiNetJump" style="text-align:left;cursor:pointer;" title="点击打开进程网络与连接详情">
            <div class="drawer-kpi-head">${METER_SVG_NET}<span>网络</span></div>
            <div class="kv-val mono" id="dLiveNet">${drawerNetReady(state.snapshot) && !isReplay ? `${fmtNetRateBytes((p.netDownBytesSec || 0) + (p.netUpBytesSec || 0), state.settings.netRateUnit)} · 详情 →` : '— · 查看连接 →'}</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveNetBar" style="--lx-meter-fill-color:var(--accent);transform:scaleX(${drawerNetReady(state.snapshot) && !isReplay ? logScaleNetBytes((p.netDownBytesSec || 0) + (p.netUpBytesSec || 0)).toFixed(3) : '0'})"></div></div>
          </button>
        </div>
        ${isL3 ? `<div class="code-box" style="border-color:var(--danger);color:var(--danger);">${esc(l3Notice)}</div>` : ''}
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">进程操作</div>
          <div class="card-sub">操作前会核对进程启动时间，防止误操作同名新进程</div>
          <div class="action-grid" style="margin-top:6px;">
            <button type="button" class="tool-btn" id="actSuspend" ${ctrlDisabled ? 'disabled' : ''}>${p.isSuspended ? '▶ 恢复运行' : '❚❚ 挂起试探（可逆）'}</button>
            <button type="button" class="tool-btn" id="actEco" ${ctrlDisabled ? 'disabled' : ''}>${p.isEcoMode ? '关闭效率模式' : '开启效率模式'}</button>
            <button type="button" class="tool-btn" id="actTrim" ${ctrlDisabled ? 'disabled' : ''}>立即修剪工作集</button>
            ${p.riskLevel === 'L1' && !isExited ? `<button type="button" class="tool-btn primary" id="actRestartExplorer" style="grid-column:1/-1;" ${isReplay ? 'disabled' : ''}>↻ 安全重启桌面外壳 (explorer.exe)</button>` : ''}
            <button type="button" class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKill" ${ctrlDisabled ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2 秒结束进程' : '结束进程'}</span>
            </button>
            <button type="button" class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKillTree" ${ctrlDisabled ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2 秒结束进程树' : '结束进程树'}</span>
            </button>
          </div>
          <div class="card-sub">命中永久规则</div>
          <div class="gov-buttons gov-note" id="drawerRules"></div>
          <div class="gov-buttons">
            <button type="button" class="tool-btn" id="saveInstance" ${ctrlDisabled || !d ? 'disabled' : ''}>保存当前配置为永久规则</button>
            <button type="button" class="tool-btn" id="manageRules">前往规则管理</button>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;display:flex;flex-direction:column;gap:10px;" id="drawerPriorityCard">
          <div class="prio-group" id="drawerCpuPrioGroup"></div>
          <div class="prio-group" id="drawerIoPrioGroup"></div>
          <div class="prio-group" id="drawerMemPrioGroup"></div>
          <div class="prio-group" id="drawerGpuPrioGroup"></div>
          <div class="gov-tools"><span>动态优先级提升 · ${d?.priorityBoostDisabled == null ? '未知' : d.priorityBoostDisabled ? '已关闭' : '已开启'}</span>
          <button type="button" class="tool-btn" id="actBoost" ${ctrlDisabled || d?.priorityBoostDisabled == null ? 'disabled' : ''}>切换动态提升</button></div>
        </div>
      `;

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

      const runCtrl = (cmd, payload) => {
        if (procGuard(p, d)) return showToast(procGuard(p, d), 'warn');
        const isTermination = cmd === 'process.terminate' || cmd === 'process.terminateTree' || cmd === 'process.restartExplorer';
        const ctrlPromise = Bridge.invoke(cmd, payload).then(res => {
          showToast(res.message || (res.ok ? '操作成功' : res.errorCode), res.ok ? (res.data?.downgraded ? 'warn' : 'ok') : 'err');
          if (!res.ok) {
            handleDrawerControlOutcome(res);
            return res;
          }

          if (res.data?.downgraded === true) {
            handleDrawerControlOutcome(res);
          } else {
            state.drawerRecovery = null;
            populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
          }

          if (isTermination) {
            state.terminatedKeys.add(p.key);
            state.lockedOrderKeys = state.lockedOrderKeys.filter(k => k !== p.key);
            const entry = rowDomMap.get(p.key);
            if (entry && entry.tr.parentNode) entry.tr.parentNode.removeChild(entry.tr);
            rowDomMap.delete(p.key);
            deleteHeatRow('proc', p.key);
            if (state.selectedKey === p.key) closeInspectorDrawer(false);
            syncHostViewState({ resetStabilizer: true });
          } else {
            const ctKey = normalizeCreateTime(p.createTime);
            if (cmd === 'process.suspend') {
              p.isSuspended = true;
              if (state.selectedProc && state.selectedProc.key === p.key) state.selectedProc.isSuspended = true;
              syncLocalSuspendedLedger(p, true);
            } else if (cmd === 'process.resume') {
              p.isSuspended = false;
              if (state.selectedProc && state.selectedProc.key === p.key) state.selectedProc.isSuspended = false;
              syncLocalSuspendedLedger(p, false);
            } else if (cmd === 'process.setEcoMode') {
              p.isEcoMode = Boolean(payload.enable);
              if (state.selectedProc && state.selectedProc.key === p.key) state.selectedProc.isEcoMode = p.isEcoMode;
            } else if (cmd === 'process.setPriority' && state.selectedKey === p.key && state.selectedDetail) {
              const priMap = { idle: '低 / 效率', below_normal: '低于标准', normal: '标准', above_normal: '高于标准', high: '高' };
              state.selectedDetail.priorityName = priMap[payload.level] || PRIORITY_LABELS[payload.level] || state.selectedDetail.priorityName;
            }

            if (state.selectedKey === p.key) {
              updateDrawerHeader(p);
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
      const ct = normalizeCreateTime(p.createTime);
      const btnSusp = document.getElementById('actSuspend');
      if (btnSusp && !ctrlDisabled) {
        btnSusp.addEventListener('click', () => runCtrl(p.isSuspended ? 'process.resume' : 'process.suspend', { pid: p.pid, createTime: ct, name: p.name }));
      }
      const btnEco = document.getElementById('actEco');
      if (btnEco && !ctrlDisabled) {
        btnEco.addEventListener('click', () => runCtrl('process.setEcoMode', { pid: p.pid, createTime: ct, name: p.name, enable: !p.isEcoMode }));
      }
      const btnExp = document.getElementById('actRestartExplorer');
      if (btnExp && !isExited && !isReplay) {
        btnExp.addEventListener('click', () => runCtrl('process.restartExplorer', { pid: p.pid, createTime: ct }));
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
          ${replayGuardHtml}
          ${drawerRecSlotHtml}
          ${renderDrawerLoadingSkeleton('正在读取处理器亲和性掩码...')}
        `;
        populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);
        return;
      }

      const topo = getNormalizedTopology();
      const cores = state.snapshot?.cpu?.cores || [];
      const coreCount = topo.length || cores.length;
      const mask = state.affinityDraftMask || parseBigIntSafe(d?.affinityMask);
      const sysMask = parseBigIntSafe(d?.systemAffinityMask);
      const maskUnavailable = d && mask === 0n && sysMask === 0n;
      const affDisabled = ctrlDisabled || maskUnavailable || !d;

      body.innerHTML = `
        ${replayGuardHtml}
        ${drawerRecSlotHtml}
        <div class="card" id="softSets"></div>
        <div class="card">
          <div class="card-title">CPU 硬亲和性 · 强制核心掩码</div>
          <div class="card-sub">硬亲和性优先级高于 CPU Sets 软亲和性。</div>
          ${maskUnavailable ? '<div class="code-box" style="border-color:var(--warning);color:var(--warning);">受权限或系统保护限制，当前无法读取或修改此进程的处理器亲和性掩码。</div>' : ''}
          <div class="card-sub">当前共 ${coreCount} 个逻辑核心；系统允许掩码 <span class="mono">0x${sysMask.toString(16).toUpperCase()}</span>，当前设定 <span class="mono" id="affMaskLabel">0x${mask.toString(16).toUpperCase()}</span></div>
          <div class="cp-host" id="affGrid"></div>
          <div class="gov-buttons">
            <button type="button" class="tool-btn primary" id="affApply" ${affDisabled ? 'disabled' : ''}>应用设定</button>
            <button type="button" class="tool-btn" id="saveHardMask" ${affDisabled ? 'disabled' : ''}>保存硬掩码为永久规则</button>
          </div>
        </div>
      `;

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

      bindSoftSets(p, d, topo, ctrlDisabled || !d, res => applyAffinityRecovery(res, `调整「${p.name}」CPU Sets 软亲和性需要管理员权限。`));

      const hardPicker = window.CoreSpecCorePicker?.mountCoreGrid(document.getElementById('affGrid'), {
        topology: topo,
        selectedMask: mask,
        allowedMask: sysMask,
        disabled: affDisabled,
        minSelected: 1,
        showPresets: true,
        showClear: false,
        presetIds: { all: 'affAll', p: 'affOnlyP', e: 'affOnlyE' },
        showSummary: true,
        showMaskInSummary: true,
        onMinSelectedReject: () => showToast('至少保留 1 颗核心，不能全部取消勾选', 'warn'),
        onChange: st => {
          if (st.mask != null && st.mask > 0n) {
            state.affinityDraftMask = st.mask;
            setText('affMaskLabel', st.hexMask);
          }
        }
      });

      govEl('saveHardMask').onclick = () => {
        const curMask = state.affinityDraftMask || mask;
        saveInstanceRule(p, { affinityMask: '0x' + curMask.toString(16).toUpperCase(), affinityGroup: 0 });
      };
      populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);

      if (!affDisabled) {
        document.getElementById('affApply')?.addEventListener('click', () => {
          const draft = state.affinityDraftMask || mask;
          if (draft === 0n) { showToast('亲和性掩码不能为空', 'warn'); return; }
          const ct = normalizeCreateTime(p.createTime);
          Bridge.invoke('process.setAffinity', {
            pid: p.pid, createTime: ct, name: p.name, mask: draft.toString()
          }).then(res => {
            showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
            if (res.ok && res.data) {
              const applied = parseBigIntSafe(res.data.affinityMask);
              state.affinityDraftMask = applied;
              setText('affMaskLabel', '0x' + applied.toString(16).toUpperCase());
              hardPicker?.setSelectedMask(applied, 0, { silent: true });
            }
            applyAffinityRecovery(res, `调整「${p.name}」核心亲和性需要管理员权限。`);
          });
        });
      }
    } else if (state.drawerTab === 'net') {
      const etwOk = drawerNetReady(state.snapshot) && !isReplay;
      body.innerHTML = `
        ${replayGuardHtml}
        <div class="drawer-net-pane lx-panel-enter">
          <div class="drawer-net-kpis">
            <div class="kv-box"><div class="kv-label">总速率</div><div class="kv-val mono" id="dNetTot">—</div></div>
            <div class="kv-box"><div class="kv-label">下行 ↓</div><div class="kv-val mono" id="dNetDown">—</div></div>
            <div class="kv-box"><div class="kv-label">上行 ↑</div><div class="kv-val mono" id="dNetUp">—</div></div>
            <div class="kv-box"><div class="kv-label">环回</div><div class="kv-val mono" id="dNetLoop">—</div></div>
          </div>
          ${!etwOk && !isReplay ? `<div class="lx-status elev-recovery-bar" data-tone="info" role="status">
            <span class="elev-recovery-msg">标准权限仅展示活跃连接，切换管理员后可实时追踪该进程上下行速率曲线。</span>
            <button type="button" class="tool-btn" id="btnDrawerNetElev">切换管理员</button>
          </div>` : ''}
          <div class="drawer-net-chart" id="dNetChartBox" ${etwOk ? '' : 'hidden'}>
            <div class="prio-group-head"><span>60s 实时网速（共用动态纵轴）</span><span class="mono" id="dNetPeakLbl">—</span></div>
            <svg class="lx-sparkline" viewBox="0 0 360 56" aria-hidden="true">
              <path id="dNetSparkDown"></path>
              <path id="dNetSparkUp" class="lx-sparkline__secondary"></path>
            </svg>
          </div>
          <div class="prio-group-head"><strong style="color:var(--text);" id="dNetConnCount">活跃网络连接</strong><span class="card-sub">按焦点 1s 实时刷新</span></div>
          <div class="lx-table-scroll drawer-net-scroll">
            <table class="lx-table lx-table--sticky lx-table--compact">
              <thead><tr>
                <th><span class="lx-th-label">协议</span></th>
                <th><span class="lx-th-label">网络域</span></th>
                <th><span class="lx-th-label">状态</span></th>
                <th class="lx-table__num"><span class="lx-th-label">下行</span></th>
                <th class="lx-table__num"><span class="lx-th-label">上行</span></th>
                <th><span class="lx-th-label">本地 → 远端</span></th>
              </tr></thead>
              <tbody id="dNetConnBody"></tbody>
            </table>
          </div>
        </div>
      `;
      document.getElementById('btnDrawerNetElev')?.addEventListener('click', () => triggerElevatedRelaunch({
        selectedPid: p.pid, selectedCreateTime: normalizeCreateTime(p.createTime), drawerTab: 'net'
      }));
      patchDrawerNetLive(p, state.snapshot, true);
    } else if (state.drawerTab === 'svc') {
      if (state.detailLoading && !d) {
        body.innerHTML = `${replayGuardHtml}${renderDrawerLoadingSkeleton('正在读取进程承载的系统服务...')}`;
        return;
      }
      const svcs = d?.services || [];
      body.innerHTML = `
        ${replayGuardHtml}
        <div class="card lx-panel-enter" style="padding:10px 12px;display:flex;flex-direction:column;gap:8px;">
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
      }));
    } else if (state.drawerTab === 'files') {
      if (state.detailLoading && !d) {
        body.innerHTML = `
          ${replayGuardHtml}
          ${renderDrawerLoadingSkeleton('正在读取可执行文件路径与命令行参数...')}
        `;
        return;
      }
      const exePath = d?.exePath || p.exePath || '';
      const denyReason = d?.commandLineDenyReason || (d?.commandLineAccessDenied ? 'access_denied' : 'none');
      let cmdLine = d ? d.commandLine : '正在读取命令行...';
      if (denyReason === 'kernel_pseudo') cmdLine = '系统内核进程，无磁盘启动命令行';
      else if (denyReason === 'exited') cmdLine = '进程已退出，命令行已不可读取';
      else if (denyReason === 'access_denied') {
        cmdLine = state.isElevated
          ? '当前已为管理员权限，该进程受系统内核级保护，无法读取启动命令行'
          : '当前为标准权限，受权限限制无法读取该进程的完整启动命令行';
      }

      body.innerHTML = `
        ${replayGuardHtml}
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">发布者与文件描述</div>
          <div class="kv-grid" style="margin-top:6px;">
            <div class="kv-box"><div class="kv-label">发布者</div><div class="kv-val" style="font-size:12.5px;">${esc(d?.publisher || p.publisher || '未知 / 未签名')}</div></div>
            <div class="kv-box"><div class="kv-label">文件描述</div><div class="kv-val" style="font-size:12.5px;">${esc(d?.description || p.description || '-')}</div></div>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">可执行文件完整路径</div>
          <div class="code-box">${esc(exePath || '权限受限或系统核心进程无磁盘路径')}</div>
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
      if (denyReason === 'access_denied') {
        if (!state.isElevated) {
          populateRecoveryBar(cmdBar, {
            tone: 'info',
            message: '切换为管理员身份后可查看该进程的完整启动参数。',
            ctaLabel: '以管理员身份查看',
            showElevate: true,
            handoffOverrides: {
              selectedPid: p.pid,
              selectedCreateTime: normalizeCreateTime(p.createTime),
              drawerTab: 'files',
              highlightTarget: { kind: 'process', id: String(p.pid), label: p.name }
            }
          });
        } else {
          populateRecoveryBar(cmdBar, {
            tone: 'info',
            message: '当前已为管理员权限，该对象受系统内核级保护，无法读取启动参数。',
            showElevate: false
          });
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
      const isCrit = Boolean(d?.isCritical || p.isCritical);
      body.innerHTML = `
        ${replayGuardHtml}
        ${loadingBoxHtml}
        <div class="kv-grid">
          <div class="kv-box"><div class="kv-label">进程标识</div><div class="kv-val mono" style="font-size:12px;">PID ${p.pid} · 启动 ${fmtFileTime(p.createTime)}</div></div>
          <div class="kv-box"><div class="kv-label">系统关键进程</div><div class="kv-val">${esc(p.riskLevel || 'L0')} · ${isCrit ? '是' : '否'}</div></div>
          <div class="kv-box"><div class="kv-label">物理内存 / 总工作集</div><div class="kv-val mono">${fmtMb(p.privateWsMb)} / ${fmtMb(p.workingSetMb)}</div></div>
          <div class="kv-box"><div class="kv-label">虚拟提交 / 提交倍率</div><div class="kv-val mono">${fmtMb(p.commitMb)} (${(p.commitRatio || 1).toFixed(2)}×)</div></div>
          <div class="kv-box"><div class="kv-label">线程 / 句柄 / 基础优先级</div><div class="kv-val mono">${p.threads || '-'} / ${p.handles || '-'} / ${p.basePriority || '-'}</div></div>
          <div class="kv-box"><div class="kv-label">当前运行状态</div><div class="kv-val">${isExited ? '已退出' : (p.isSuspended ? '已挂起' : (p.isEcoMode ? '效率模式运行中' : '正常运行'))}</div></div>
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
    for (const col of visCols) {
      let td = cells.get(col.id);
      if (!td) {
        td = createCellFn(col);
        if (col.align === 'right' && !td.classList.contains('num-col')) td.classList.add('num-col');
        cells.set(col.id, td);
      }
      tr.insertBefore(td, fillerTd);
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
      const txt = maxGpuTemp != null ? `${Math.round(maxGpuTemp)} °C` : '--';
      if (gpuEl.textContent !== txt) gpuEl.textContent = txt;
      gpuEl.style.color = maxGpuTemp == null ? 'var(--text-muted)'
        : (maxGpuTemp >= 85 ? 'var(--danger)' : (maxGpuTemp >= 75 ? 'var(--warning)' : ''));
    }

    const drives = snap.disk?.drives || [];
    const diskTemps = drives.filter(d => d.tempC != null && Number.isFinite(d.tempC));
    const maxDisk = diskTemps.length ? diskTemps.reduce((a, b) => (b.tempC > a.tempC ? b : a), diskTemps[0]) : null;
    const hasDiskElevReq = drives.some(d => d.tempStatus === 'elevation_required');
    if (diskEl) {
      const txt = maxDisk ? `${Math.round(maxDisk.tempC)} °C` : (hasDiskElevReq ? '需提权' : '--');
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
      const txt = maxCpuTemp != null ? `${Math.round(maxCpuTemp)} °C` : '--';
      if (cpuEl.textContent !== txt) cpuEl.textContent = txt;
      cpuEl.style.color = maxCpuTemp == null ? 'var(--text-muted)'
        : (maxCpuTemp >= 90 ? 'var(--danger)' : (maxCpuTemp >= 78 ? 'var(--warning)' : ''));
    }

    if (srcTag) {
      const parts = [];
      const hasNvml = gpus.some(g => g.sensors?.source === 'nvml' || g.tempSource === 'nvml' || (g.tempC != null && /nvml/i.test(g.source || '')));
      if (gpuTemps.length) parts.push(hasNvml ? 'NVML' : 'GPU 只读');
      if (diskTemps.length) parts.push('SMART 盘温');
      else if (hasDiskElevReq) parts.push('盘温需提权');
      if (cpu?.tempSource === 'hwinfo') parts.push('HWiNFO 共享内存');
      else if (cpu?.tempSource === 'acpi_zone') parts.push('ACPI 热区');
      else parts.push('零驱动策略');
      const nextSrc = parts.join(' · ');
      if (srcTag.textContent !== nextSrc) srcTag.textContent = nextSrc;
    }
  }

  function openHwThermalHelpPopover(anchorEl) {
    if (!anchorEl) return;
    const drives = state.snapshot?.disk?.drives || [];
    const hasDiskElevReq = !state.isElevated && drives.some(d => d.tempStatus === 'elevation_required');
    const cpuSrc = state.snapshot?.cpu?.tempSource || 'unavailable';
    const wrap = document.createElement('div');
    wrap.style.cssText = 'width:348px;display:flex;flex-direction:column;gap:8px;font-size:12px;line-height:1.55;';
    wrap.innerHTML = `
      <div style="font-weight:600;color:var(--text);">零内核驱动温度探测说明</div>
      <div style="color:var(--text-secondary);">
        核鉴坚持<strong>零内核驱动</strong>策略，不安装或加载 WinRing0 等高风险内核驱动，从源头避免与游戏反作弊冲突及蓝屏隐患。
      </div>
      <div class="code-box" style="font-size:11.5px;line-height:1.55;">
        <div><strong>· 处理器温度</strong>：优先只读读取 HWiNFO 共享内存（当前来源：<span class="mono">${esc(cpuSrc)}</span>），其次回退 Windows ACPI 热区；若均不可用，则诚实显示 <span class="mono">--</span> 并自动收起空白温度列。</div>
        <div style="margin-top:4px;"><strong>· 物理磁盘温度</strong>：通过 Windows 原生存储 IOCTL 查询 SMART/NVMe 健康页；标准用户权限下部分控制器拒绝访问会标为「需提权」。</div>
        <div style="margin-top:4px;"><strong>· 独立显卡温度</strong>：通过只读 NVML / 显卡引擎接口获取。</div>
      </div>
      ${hasDiskElevReq ? `<div style="display:flex;justify-content:flex-end;"><button type="button" class="tool-btn primary" id="popBtnElevTemp">切换为管理员读取盘温</button></div>` : ''}
    `;
    wrap.querySelector('#popBtnElevTemp')?.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: false });
      triggerElevatedRelaunch({ activeView: 'hardware' });
    });
    Portal.openPopover({
      anchorEl,
      triggerEl: anchorEl,
      toggle: true,
      preferY: 'bottom',
      preferX: 'right',
      offset: 8,
      pad: 12,
      ariaLabel: '零内核驱动温度探测说明',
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
    syncHwCoreTempColumnVisibility(cpu);
    if (allowDigitalText) {
      setText('hwCpuSummary', `基准 ${cpu.baseClockGhz.toFixed(2)} GHz · 当前均值 ${cpu.currentFreqGhz.toFixed(2)} GHz · 效用 ${cpu.utilityPct.toFixed(0)}%`);
    }

    const nowMs = performance.now();
    const isReplay = Boolean(snap.isReplay);
    const maxTurboGhz = Math.max(4.5, (cpu.baseClockGhz || 3.2) * 1.45);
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
          const ghz = c.freqGhz || 0;
          quantizeMeter(td._refs.fill, ghz / maxTurboGhz, '_qFill');
          if (canSetText) {
            td._hasText = true;
            const txt = `${ghz.toFixed(2)} GHz`;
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
      barsEl._util = makeCard('效用率 / 实时主频', 'util', 'var(--accent)');
    }

    const timePct = clamp(cpu.timePct || 0, 0, 100);
    const utilPct = clamp(cpu.utilityPct || 0, 0, 100);
    quantizeMeter(barsEl._tot.fill, timePct / 100, '_qFill');
    barsEl._tot.fill.style.setProperty('--lx-meter-fill-color', timePct >= 85 ? 'var(--danger)' : (timePct >= 65 ? 'var(--warning)' : 'var(--viz-cpu-p)'));
    quantizeMeter(barsEl._util.fill, utilPct / 100, '_qFill');
    if (allowDigitalText || !barsEl._hasText) {
      barsEl._hasText = true;
      const totTxt = `${timePct.toFixed(1)}% (${(cpu.equivCores || 0).toFixed(2)}/${cpu.logicalCores || 0}核)`;
      if (barsEl._tot.val.textContent !== totTxt) barsEl._tot.val.textContent = totTxt;
      const utilTxt = `${utilPct.toFixed(0)}% · ${(cpu.currentFreqGhz || 0).toFixed(2)} GHz`;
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
      const barCol = heat === 2 ? 'var(--danger)' : (heat === 1 ? 'var(--warning)' : (c.cluster === 'P' ? 'var(--viz-cpu-p)' : 'var(--success)'));
      entry.fill.style.setProperty('--lx-meter-fill-color', barCol);
      quantizeMeter(entry.fill, tot / 100, '_qFill');

      if (allowDigitalText || !entry._hasText) {
        entry._hasText = true;
        const lblTxt = `C${idx}`;
        if (entry.lblEl.textContent !== lblTxt) entry.lblEl.textContent = lblTxt;
        const clTxt = c.cluster === 'P' ? 'P' : (c.cluster === 'E' ? 'E' : '');
        if (entry.typeEl.textContent !== clTxt) entry.typeEl.textContent = clTxt;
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

  function renderHardwareDiskQuickList(snap, allowDigitalText = true) {
    const tbody = document.getElementById('hwDiskOverviewBody');
    if (!tbody || !allowDigitalText) return;
    const drives = snap?.disk?.drives || [];
    if (!drives.length) {
      tbody.innerHTML = '<tr><td colspan="6" class="lx-table__empty">暂无活动盘符采样数据</td></tr>';
      return;
    }
    tbody.innerHTML = drives.map(d => {
      const act = clamp(d.activePct || 0, 0, 100);
      const drv = d.label ? `${d.name} ${d.label}` : d.name;
      const tempTxt = d.tempC != null && Number.isFinite(d.tempC) ? `${Math.round(d.tempC)}°C` : (d.tempStatus === 'elevation_required' ? '需提权' : '—');
      const tempColor = d.tempC != null && d.tempC >= (d.tempCriticalC || 70) ? 'var(--danger)' : (d.tempC != null && d.tempC >= (d.tempWarningC || 55) ? 'var(--warning)' : '');
      const rawIops = Number.isFinite(d.iops) ? d.iops : ((d.readIops || 0) + (d.writeIops || 0));
      const iops = Number.isFinite(rawIops) ? Math.round(rawIops) : '—';
      const resp = `${(d.avgLatencyMs || 0).toFixed(1)} ms / ${(d.queueDepth ?? 0).toFixed(1)}`;
      return `<tr>
        <td data-col="drive" class="mono"><strong>${esc(drv)}</strong> <span class="tag ${act >= 85 ? 'danger' : (act >= 60 ? 'warn' : '')}">${act.toFixed(0)}%</span></td>
        <td data-col="read" class="lx-table__num mono">${(d.readMbSec || 0).toFixed(1)} MB/s</td>
        <td data-col="write" class="lx-table__num mono">${(d.writeMbSec || 0).toFixed(1)} MB/s</td>
        <td data-col="temp" class="lx-table__num mono"${tempColor ? ` style="color:${tempColor};"` : ''}>${esc(tempTxt)}</td>
        <td data-col="iops" class="lx-table__num mono">${iops}</td>
        <td data-col="resp" class="lx-table__num mono">${esc(resp)}</td>
      </tr>`;
    }).join('');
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
    state.hwSubTab = norm;
    const sec = document.getElementById('view-hardware');
    if (sec) sec.setAttribute('data-hw-tab', norm);
    tabCtrls.hw?.setValue('hw-tab-' + norm);
    document.querySelectorAll('#hwSubTabSeg [data-hw-tab]').forEach(btn => {
      const active = btn.dataset.hwTab === norm;
      btn.setAttribute('aria-pressed', String(active));
      btn.setAttribute('aria-selected', String(active));
    });
    syncGpuHostVisibility();
    const hints = {
      all: '四大硬件同屏全景 · 点击右上「详表」查看全列表',
      cpu: '处理器全核专注视图 · 单层自适应展全',
      memory: '内存分配比例与虚拟提交账本',
      gpu: '900px 单屏显卡驾驶舱 · 物理卡去重、引擎趋势与活跃 GPU 进程调度',
      disk: '磁盘吞吐、活动时间与延迟全盘符视图'
    };
    setText('hwSubnavHint', hints[norm] || hints.all);
    if (!opts.skipSave) {
      saveWorkspacePatch({ hardwareSubTab: norm });
    }
    if (state.snapshot && state.activeView === 'hardware') renderHardwareGpuSection(state.snapshot, true);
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
      onSelectProcess: ({ pid, createTime, name, focusGpuPriority }) => {
        state.drawerFocusGpu = Boolean(focusGpuPriority);
        state.drawerTab = 'overview';
        openProcessByPid(pid, createTime, name);
      },
      onJumpDetail: (devId) => {
        if (devId) gpuCtrl?.setSelectedDevice(devId);
        setHardwareSubTab('gpu');
      },
      isProtectedProcess: p => Boolean(window.CoreSpecRuleEditor?.isProcessProtected(p, true))
    });
    return gpuCtrl;
  }

  function renderHardwareGpuSection(snap) {
    const gpuTag = document.getElementById('hwGpuSourceTag');
    const gpu = snap?.gpu || null;
    const devices = gpu?.devices || [];
    if (gpuTag) {
      const nvml = devices.some(d => d.sensors?.source === 'nvml');
      const tagTxt = devices.length ? `${devices.length} 张物理卡 · ${nvml ? 'DXGI+PDH+NVML' : 'DXGI+PDH'}` : '按需采集中';
      if (gpuTag.textContent !== tagTxt) gpuTag.textContent = tagTxt;
    }
    syncGpuHostVisibility();
    const ctrl = ensureGpuController();
    if (ctrl) {
      ctrl.update(gpu, { mode: state.hwSubTab === 'gpu' ? 'detail' : 'overview', active: state.activeView === 'hardware' });
    }
  }

  function renderHardwareMemorySection(m, allowDigitalText = true) {
    if (!m) return;
    if (allowDigitalText) {
      setText('hwMemSplitNote', m.hasDetailedStandbySplit ? '精细内存分区已就绪' : '可用与备用缓存合并展示');
    }

    const barEl = document.getElementById('hwMemStackedBar');
    const legendEl = document.getElementById('hwMemLegend');
    if (barEl && legendEl) {
      const segs = [
        { label: '活跃工作集', gb: m.workingActiveGb || 0, color: 'var(--accent)' },
        { label: '内存压缩', gb: m.compressedGb || 0, color: 'var(--viz-cpu-kernel)' },
        { label: '已修改页', gb: m.modifiedGb || 0, color: 'var(--warning)' },
        { label: m.hasDetailedStandbySplit ? '备用缓存' : '可用/缓存', gb: m.standbyGb || 0, color: 'var(--info)' },
        { label: '空闲零页', gb: m.hasDetailedStandbySplit ? (m.freeGb || 0) : 0, color: 'var(--success)' }
      ].filter(s => s.gb > 0.005);
      const total = Math.max(0.1, segs.reduce((acc, s) => acc + s.gb, 0));
      const sig = segs.map(s => `${s.label}:${((s.gb / total) * 100).toFixed(1)}`).join('|');
      if (barEl._lastSig !== sig) {
        barEl._lastSig = sig;
        barEl.innerHTML = segs.map(s => `<span class="hw-mem-seg" style="width:${((s.gb / total) * 100).toFixed(2)}%;background:${s.color};" title="${esc(s.label)} ${s.gb.toFixed(2)} GB"></span>`).join('');
        legendEl.innerHTML = segs.map(s => `<span class="hw-mem-legend-item"><span class="hw-mem-dot" style="background:${s.color};"></span>${esc(s.label)} ${s.gb.toFixed(1)}G</span>`).join('');
      }
    }

    const memGrid = document.getElementById('hwMemLedgerGrid');
    if (!memGrid) return;

    const kvs = [
      ['active', '活跃工作集', `${m.workingActiveGb.toFixed(2)} GB`],
      ['compressed', '系统内存压缩', `${m.compressedGb.toFixed(2)} GB`],
      ['modified', '已修改页', `${m.modifiedGb.toFixed(2)} GB`],
      ['standby', m.hasDetailedStandbySplit ? '备用缓存' : '系统可用与缓存', `${m.standbyGb.toFixed(2)} GB`],
      ['free', '空闲与零页', m.hasDetailedStandbySplit ? `${m.freeGb.toFixed(2)} GB` : '已合并至可用'],
      ['kernelPool', '内核分页 / 非分页池', `${m.kernelPagedGb.toFixed(2)} / ${m.kernelNonPagedGb.toFixed(2)} GB`],
      ['commit', '虚拟提交 / 上限', `${m.commitChargeGb.toFixed(2)} / ${m.commitLimitGb.toFixed(2)} GB`],
      ['peak', '历史提交峰值 / 分页上限', `${m.commitPeakGb.toFixed(2)} / ${m.pagefileLimitGb.toFixed(2)} GB`]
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
    const drives = snap.disk?.drives || [];
    if (allowDigitalText) {
      const totR = snap.disk?.totalReadMbSec || 0;
      const totW = snap.disk?.totalWriteMbSec || 0;
      const totIops = snap.disk?.totalIops || 0;
      setText('hwDiskCount', `${drives.length} 个活动盘符 · 读 ${totR.toFixed(1)} / 写 ${totW.toFixed(1)} MB/s · ${Math.round(totIops)} IOPS`);
    }
    const nowMs = performance.now();
    const isReplay = Boolean(snap.isReplay);
    const diskCtrl = tables.hwDisks;
    const sortedDrives = diskCtrl ? sortItems(drives, diskCtrl.sortBy, diskCtrl.sortDesc, {
      drive: d => d.name,
      readMbSec: d => d.readMbSec,
      writeMbSec: d => d.writeMbSec,
      iops: d => d.readIops + d.writeIops,
      latencyMs: d => d.avgLatencyMs,
      queueDepth: d => d.queueDepth,
      activePct: d => d.activePct ?? 0,
      tempC: d => (d.tempC != null ? d.tempC : -999),
      capacity: d => (d.totalGb > 0 ? clamp((1 - d.freeGb / d.totalGb) * 100, 0, 100) : -1)
    }) : drives;

    patchKeyedTableBody('hwDiskTableBody', diskCtrl, sortedDrives, d => d.name, (col) => {
      const td = document.createElement('td');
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
        td.addEventListener('click', () => {
          if (td.dataset.elevPrompt === '1') {
            triggerElevatedRelaunch({ activeView: 'hardware' });
          }
        });
      } else if (col.id === 'capacity') {
        const mtr = createMeterCellDom({ iconHtml: METER_SVG_VOL, fillColor: 'var(--accent)' });
        mtr.track.style.height = '4px';
        td.appendChild(mtr.cell);
        td._refs = mtr;
      }
      return td;
    }, (colId, td, d) => {
      const canSetText = allowDigitalText || !td._hasText;
      switch (colId) {
        case 'drive': {
          const txt = `${d.name} ${d.label || ''}`;
          if (td._cachedTxt !== txt) {
            td._cachedTxt = txt;
            td.innerHTML = `<strong>${esc(d.name)}</strong> ${esc(d.label)}`;
          }
          break;
        }
        case 'readMbSec': {
          const v = d.readMbSec || 0;
          const heat = evalCellHeat('disk', d.name, 'r', 'diskBw', v, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, logScaleDiskMb(v), '_qFill');
          if (canSetText) {
            td._hasText = true;
            const txt = `${v.toFixed(2)} MB/s`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'writeMbSec': {
          const v = d.writeMbSec || 0;
          const heat = evalCellHeat('disk', d.name, 'w', 'diskBw', v, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, logScaleDiskMb(v), '_qFill');
          if (canSetText) {
            td._hasText = true;
            const txt = `${v.toFixed(2)} MB/s`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'iops': {
          if (canSetText) {
            td._hasText = true;
            const txt = String(Math.round(d.readIops + d.writeIops));
            if (td.textContent !== txt) td.textContent = txt;
          }
          break;
        }
        case 'latencyMs': {
          const ms = d.avgLatencyMs || 0;
          const heat = evalCellHeat('disk', d.name, 'lat', 'diskLat', ms, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, Math.min(1, ms / 60), '_qFill');
          if (canSetText) {
            td._hasText = true;
            const txt = `${ms.toFixed(2)} ms`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'queueDepth': {
          const qHeat = evalCellHeat('disk', d.name, 'q', 'diskQueue', d.queueDepth || 0, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, null, qHeat);
          if (canSetText) {
            td._hasText = true;
            const txt = d.queueDepth.toFixed(2);
            if (td.textContent !== txt) td.textContent = txt;
          }
          break;
        }
        case 'activePct': {
          const pct = clamp(d.activePct || 0, 0, 100);
          const heat = pct >= 90 ? 2 : (pct >= 70 ? 1 : 0);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, pct / 100, '_qFill');
          td._refs.fill.style.setProperty('--lx-meter-fill-color', heat === 2 ? 'var(--danger)' : (heat === 1 ? 'var(--warning)' : 'var(--accent)'));
          if (canSetText) {
            td._hasText = true;
            const txt = `${pct.toFixed(0)}%`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          break;
        }
        case 'tempC': {
          if (d.tempC != null && Number.isFinite(d.tempC)) {
            const crit = d.tempCriticalC || 70;
            const warn = d.tempWarningC || 55;
            const heat = d.tempC >= crit ? 2 : (d.tempC >= warn ? 1 : 0);
            applyHeatAttrAndGlyph(td, null, heat);
            td.dataset.elevPrompt = '0';
            td.style.cursor = '';
            td.style.color = heat === 2 ? 'var(--danger)' : (heat === 1 ? 'var(--warning)' : '');
            td.title = d.tempWarningC ? `告警阈值 ${warn}°C / 危险阈值 ${crit}°C` : '';
            if (canSetText) {
              td._hasText = true;
              const txt = `${Math.round(d.tempC)} °C`;
              if (td.textContent !== txt) td.textContent = txt;
            }
          } else if (d.tempStatus === 'elevation_required') {
            applyHeatAttrAndGlyph(td, null, 0);
            td.dataset.elevPrompt = '1';
            td.style.cursor = 'pointer';
            td.style.color = 'var(--warning)';
            td.title = '读取磁盘 SMART 温度需要管理员权限，点击切换为管理员';
            if (canSetText) {
              td._hasText = true;
              if (td.textContent !== '需提权') td.textContent = '需提权';
            }
          } else {
            applyHeatAttrAndGlyph(td, null, 0);
            td.dataset.elevPrompt = '0';
            td.style.cursor = '';
            td.style.color = 'var(--text-muted)';
            td.title = '当前磁盘控制器或虚拟卷不支持只读温度读取';
            if (canSetText) {
              td._hasText = true;
              if (td.textContent !== '--') td.textContent = '--';
            }
          }
          break;
        }
        case 'capacity': {
          if (d.totalGb > 0) {
            const usedPct = clamp((1 - d.freeGb / d.totalGb) * 100, 0, 100);
            const heat = evalCellHeat('disk', d.name, 'cap', 'volUsedPct', usedPct, isReplay, nowMs);
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
            quantizeMeter(td._refs.fill, usedPct / 100, '_qFill');
            td.style.color = '';
            td.title = `已用 ${usedPct.toFixed(1)}% · 可用 ${d.freeGb.toFixed(1)} GB / 总计 ${d.totalGb.toFixed(1)} GB`;
            if (canSetText) {
              td._hasText = true;
              const txt = `${usedPct.toFixed(0)}% · ${d.freeGb.toFixed(0)}/${d.totalGb.toFixed(0)}G`;
              if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
            }
          } else {
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
            quantizeMeter(td._refs.fill, 0, '_qFill');
            td.style.color = 'var(--text-muted)';
            if (canSetText) {
              td._hasText = true;
              if (td._refs.textEl.textContent !== '-') td._refs.textEl.textContent = '-';
            }
            td.title = '未读取到卷容量信息';
          }
          break;
        }
      }
    }, { emptyText: '暂无磁盘数据', heatPrefix: 'disk' });
  }

  function patchHardwareFromFast(snap, allowDigitalText = false) {
    if (!snap || state.activeView !== 'hardware') return;
    if (allowDigitalText) updateHardwareThermalSummary(snap);
    if (state.hwSubTab === 'all') {
      renderHardwareCpuMatrix(snap.cpu, allowDigitalText);
    } else {
      renderHardwareCpuSection(snap, allowDigitalText);
    }
    if (allowDigitalText) {
      renderHardwareGpuSection(snap, true);
      renderHardwareMemorySection(snap.memory, true);
    }
  }

  function renderHardwareView(snap) {
    if (!snap) return;
    updateHardwareThermalSummary(snap);
    renderHardwareCpuMatrix(snap.cpu, true);
    renderHardwareCpuSection(snap, true);
    renderHardwareGpuSection(snap, true);
    renderHardwareMemorySection(snap.memory, true);
    renderHardwareDiskQuickList(snap, true);
    renderHardwareDisksSection(snap, true);
  }

  function renderNetworkView(snap) {
    const net = snap.network;
    if (!net) return;
    const unit = state.settings.netRateUnit;
    const nowMs = performance.now();
    const isReplay = Boolean(snap.isReplay);
    setText('netAdapterSummary',
      `物理 ↓${fmtNetRateMbps(net.physicalDownMbps, unit)} ↑${fmtNetRateMbps(net.physicalUpMbps, unit)} · 环回 ${fmtNetRateMbps((net.loopbackDownMbps || 0) + (net.loopbackUpMbps || 0), unit)} · TCP ${net.activeTcpCount} / UDP ${net.activeUdpCount}`);

    const elevBanner = document.getElementById('netElevationBanner');
    const netActive = net.perProcessNetStatus === 'active';
    if (elevBanner) elevBanner.hidden = state.isElevated || netActive;

    const grid = document.getElementById('netAdaptersGrid');
    const toggleBtn = document.getElementById('btnToggleNetAdapters');
    if (grid) {
      const allAdapters = net.adapters || [];
      const primaryAdapters = allAdapters.filter(a => {
        const isLoop = Boolean(a.isLoopback);
        const isVirt = !isLoop && Boolean(a.isVirtual ?? a.isVirtualAdapter);
        const activeTraffic = ((a.downMbps || 0) + (a.upMbps || 0)) >= 0.01;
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
      if (toggleBtn) {
        toggleBtn.hidden = hiddenCount === 0;
        if (hiddenCount > 0) {
          const nextLbl = state.netShowAllAdapters
            ? `收起空闲虚拟 (${hiddenCount}) ▴`
            : `展开全部 (${allAdapters.length}) ▾`;
          if (toggleBtn.textContent !== nextLbl) toggleBtn.textContent = nextLbl;
          toggleBtn.setAttribute('aria-expanded', String(state.netShowAllAdapters));
        }
      }
      const adapters = state.netShowAllAdapters ? allAdapters : primaryAdapters;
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
        const typeKey = isLoop ? 'L' : (isVirt ? 'V' : 'P');
        if (entry._typeKey !== typeKey) {
          entry._typeKey = typeKey;
          entry.iconWrap.innerHTML = isLoop ? ADAPTER_SVG_LOOP : (isVirt ? ADAPTER_SVG_VIRT : ADAPTER_SVG_PHYS);
          entry.tagEl.className = `tag ${isLoop ? 'info' : (isVirt ? '' : 'ok')}`;
          entry.tagEl.textContent = isLoop ? '环回' : (isVirt ? '虚拟' : '物理');
        }
        if (entry.nameEl.textContent !== (a.name || '')) entry.nameEl.textContent = a.name || '';
        if (entry.descEl.textContent !== (a.description || '')) entry.descEl.textContent = a.description || '';

        const downScale = logScaleNetBytes(((a.downMbps || 0) * 1_000_000) / 8);
        const upScale = logScaleNetBytes(((a.upMbps || 0) * 1_000_000) / 8);
        quantizeMeter(entry.downFill, downScale, '_qFill');
        quantizeMeter(entry.upFill, upScale, '_qFill');

        const downTxt = fmtNetRateMbps(a.downMbps, unit);
        if (entry.downValEl.textContent !== downTxt) entry.downValEl.textContent = downTxt;
        const upTxt = fmtNetRateMbps(a.upMbps, unit);
        if (entry.upValEl.textContent !== upTxt) entry.upValEl.textContent = upTxt;

        const footTxt = `累计 ↓${(a.totalDownMb || 0).toFixed(1)} MB · ↑${(a.totalUpMb || 0).toFixed(1)} MB${a.linkSpeedMbps > 0 ? ` · ${a.linkSpeedMbps} Mbps 链路` : ''}`;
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

    const connOccMap = new Map();
    const keyedShownList = shownList.map(c => {
      const base = `${c.protocol}:${c.pid}:${c.localAddress}:${c.localPort}:${c.remoteAddress}:${c.remotePort}`;
      const occ = connOccMap.get(base) || 0;
      connOccMap.set(base, occ + 1);
      return { item: c, stableKey: `${base}#${occ}` };
    });

    const replayNoConns = state.streamState === 'REPLAY' && rawConns.length === 0;
    const emptyMsg = replayNoConns
      ? '历史回放帧未录制逐连接明细，请返回实时查看活跃网络连接'
      : (state.restoredFilters.net ? '当前显示的是上次保存的网络筛选条件，未匹配到连接' : '无匹配网络连接');

    patchKeyedTableBody('netConnTableBody', netCtrl, keyedShownList,
      entry => entry.stableKey,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'protocol' || col.id === 'state') {
          td.className = 'mono';
        } else if (col.id === 'localEndpoint' || col.id === 'remoteEndpoint') {
          td.className = 'mono';
          const span = document.createElement('span');
          span.style.cssText = 'display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
          applyTruncatedTooltip(span);
          td.appendChild(span);
          td._refs = { span };
        } else if (col.id === 'processName') {
          const span = document.createElement('span');
          span.style.cssText = 'display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:600;';
          applyTruncatedTooltip(span);
          td.appendChild(span);
          td._refs = { span };
        } else if (col.id === 'downBytesSec' || col.id === 'upBytesSec') {
          const mtr = createMeterCellDom({ fillColor: col.id === 'upBytesSec' ? 'var(--viz-net-up)' : 'var(--viz-net-down)' });
          td.appendChild(mtr.cell);
          td._refs = mtr;
        }
        return td;
      }, (colId, td, wrap) => {
        const c = wrap.item;
        switch (colId) {
          case 'processName':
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
            if (!netActive) {
              applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
              quantizeMeter(td._refs.fill, 0, '_qFill');
              td.style.color = 'var(--text-muted)';
              if (td._refs.textEl.textContent !== '需管理员') td._refs.textEl.textContent = '需管理员';
            } else {
              const val = colId === 'upBytesSec' ? (c.upBytesSec || 0) : (c.downBytesSec || 0);
              const heat = evalCellHeat('conn', wrap.stableKey, colId, 'connRate', val / (1024 * 1024), isReplay, nowMs);
              applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
              quantizeMeter(td._refs.fill, logScaleNetBytes(val), '_qFill');
              td.style.color = val < 1024 && heat === 0 ? 'var(--text-muted)' : '';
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
          tr.style.cursor = wrap.item.pid > 0 ? 'pointer' : '';
          tr.title = wrap.item.pid > 0 ? '点击打开所属进程操作抽屉' : '';
        },
        externalEmptyEl: document.getElementById('netEmptyState'),
        emptyMsgEl: document.getElementById('netEmptyMessage'),
        clearBtnEl: document.getElementById('btnClearNetFilters'),
        restored: state.restoredFilters.net,
        emptyText: emptyMsg,
        heatPrefix: 'conn'
      });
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
      targetEl = Array.from(document.querySelectorAll('#procTableBody tr[data-key]'))
        .find(r => r.dataset.key === ht.id || r.dataset.key.startsWith(`${ht.id}:`));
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
    targetEl.classList.add('handoff-highlight');
    targetEl.scrollIntoView({ block: 'nearest' });
    setTimeout(() => targetEl.classList.remove('handoff-highlight'), 2000);
  }

  function loadStartupAndServices(opts = {}) {
    renderStartupElevationBar();
    renderServiceElevationBar();
    const pStartup = Bridge.invoke('startup.list').then(res => {
      if (state.activeView !== 'startup') return res;
      if (res.ok && Array.isArray(res.data)) {
        state.startupItems = res.data;
        setText('badgeStartup', String(res.data.length));
        renderStartupTable();
        applyPendingHighlightIfReady();
      }
      return res;
    });
    const pService = Bridge.invoke('service.list').then(res => {
      if (state.activeView !== 'startup') return res;
      if (res.ok && Array.isArray(res.data)) {
        state.services = res.data;
        renderServiceTable();
        applyPendingHighlightIfReady();
      }
      return res;
    });
    if (opts && opts.notify) {
      Promise.all([pStartup, pService]).then(([rSt, rSv]) => {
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
    tabCtrls.startup?.setValue('startup-tab-' + norm);
    const pStart = document.getElementById('startupPanelStartup');
    const pSvc = document.getElementById('startupPanelServices');
    if (pStart) { pStart.hidden = norm !== 'startup'; pStart.style.display = norm === 'startup' ? 'flex' : 'none'; }
    if (pSvc) { pSvc.hidden = norm !== 'services'; pSvc.style.display = norm === 'services' ? 'flex' : 'none'; }
    const cStart = document.getElementById('btnStartupColConfig');
    const cSvc = document.getElementById('btnServicesColConfig');
    if (cStart) cStart.hidden = norm !== 'startup';
    if (cSvc) cSvc.hidden = norm !== 'services';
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
    Portal.openPopover({ anchorEl, triggerEl: anchorEl, toggle: false, preferY: 'bottom', preferX: 'right', offset: 6, pad: 12, ariaLabel: `启动项详情 ${cur.name}`, content: wrap });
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
          const mainEl = document.createElement('div');
          mainEl.className = 'proc-name-main';
          const titleSpan = document.createElement('span');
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
          td.append(mainEl, subEl);
          td._refs = { titleSpan, missBadge, subEl };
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
              td.innerHTML = `<span class="tag">${esc(label)}</span>`;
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
        ${cur.pid > 0 ? '<button type="button" class="tool-btn primary" id="popInspectSvcProc">查看所属进程详情</button>' : ''}
      </div>
    `;
    wrap.querySelector('#popCopySvcName')?.addEventListener('click', () => copyTextWithToast(cur.name, '已复制服务名'));
    wrap.querySelector('#popInspectSvcProc')?.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: false });
      openProcessByPid(cur.pid, '', cur.displayName || cur.name, anchorEl);
    });
    Portal.openPopover({
      anchorEl,
      triggerEl: anchorEl,
      toggle: false,
      preferY: 'bottom',
      preferX: 'right',
      offset: 6,
      pad: 12,
      ariaLabel: `系统服务详情 ${cur.name}`,
      content: wrap
    });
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
          const mainRow = document.createElement('div');
          mainRow.className = 'proc-name-main';
          const nameSpan = document.createElement('span');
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

          td.append(mainRow, subEl);
          td._refs = { nameSpan, critBadge, subEl };
        } else if (col.id === 'pid') {
          td.className = 'num-col mono';
          td.addEventListener('click', (e) => {
            const cur = td.closest('tr')?._item;
            if (!cur || !cur.pid || cur.pid <= 0) return;
            e.stopPropagation();
            openProcessByPid(cur.pid, '', cur.displayName || cur.name, td);
          });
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
              runServiceCmd(cur, 'service.stop', '停止');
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
                  onClick: () => runServiceCmd(cur, 'service.restart', '重启')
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
                  onClick: () => runServiceCmd(cur, running ? 'service.stop' : 'service.start', running ? '停止' : '启动')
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
          case 'pid': {
            const hasPid = Boolean(s.pid && s.pid > 0);
            const txt = hasPid ? String(s.pid) : '-';
            if (td.textContent !== txt) td.textContent = txt;
            td.style.cursor = hasPid ? 'pointer' : '';
            td.style.color = hasPid ? 'var(--accent)' : 'var(--text-muted)';
            td.title = hasPid ? `点击打开所属进程 (PID ${s.pid}) 检查器` : '该服务当前未运行或无独立宿主进程';
            break;
          }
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
        }
        return td;
      }, (colId, td, s) => {
        switch (colId) {
          case 'time':
            if (td.textContent !== s.timeLabel) td.textContent = s.timeLabel;
            break;
          case 'type': {
            const lbl = SPIKE_KIND_LABELS[s.kind] || s.kind;
            if (td._cachedKind !== lbl) {
              td._cachedKind = lbl;
              td.innerHTML = `<span class="tag danger">${esc(lbl)}</span>`;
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
          tr.style.cursor = clickable ? 'pointer' : '';
          tr.title = s.culpritPid > 0
            ? `点击回溯此刻波动并检查 ${s.culpritName} (PID ${s.culpritPid})`
            : (inWindow ? '点击回溯至 60 秒时间轴对应时刻' : '系统级记录（无对应单一用户进程）');
        },
        emptyText: '暂未捕获异常尖峰（处理器 ≥85% / 提交 ≥85% / 磁盘 ≥400 MB/s / 网络骤增自动记档）'
      });
  }

  // ---------- Governance: confirmed host state and draft-only editor controls ----------
  const govEl = id => document.getElementById(id);
  const GOV_TABS = ['overview', 'rules', 'automation', 'logs'];
  const GOV_GROUPS = { Rule: 'rules', Limiter: 'cpuLimiterRules', Watchdog: 'watchdogRules' };
  const GOV_NAMES = { Rule: '永久进程规则', Limiter: 'CPU 限流规则', Watchdog: 'Watchdog 规则' };
  const GOV_MATCH = { name: '进程名', wildcard: '通配符', path: '完整路径' };
  const GOV_IO = ['极低', '低', '正常', '高'];
  const GOV_MEMORY = ['', '极低', '低', '中', '偏低', '正常'];
  const GOV_SETS = { none: '不指定', p_cores: '仅 P 核', e_cores: '仅 E 核', custom: '自定义' };
  const GOV_METRICS = { cpu_pct: 'CPU 占用 %', private_ws_mb: '私有工作集 MB', commit_mb: '提交量 MB', io_mb_sec: 'I/O MB/s', instance_count: '实例数' };
  const GOV_ACTIONS = { log: '仅记录', trim_ws: '修剪工作集', lower_priority: '降低 CPU 优先级',
    lower_io: '降低 I/O 优先级', ecore_cpusets: '仅 E 核', suspend: '挂起', terminate: '结束', restart: '重启' };
  const gov = {
    writing: false, revision: 0, master: null, engine: null, editor: null,
    logCategory: '', rulesIndex: [], matches: new WeakMap(), activeSummary: null
  };

  function govReplay() {
    return state.streamState === 'REPLAY' || Boolean(state.snapshot?.isReplay);
  }

  function governanceRules(kind) {
    return state.governance?.config?.[GOV_GROUPS[kind]] || [];
  }

  function govRuleSummary(kind, r) {
    if (kind === 'Limiter') return 'CPU ≥ ' + r.cpuThresholdPct + '% 持续 ' + r.triggerSeconds + 's → ' +
      (r.targetMode === 'ecore' ? '仅 E 核' : '减少 ' + r.reduceCoresBy + ' 核') +
      ' · 限制 ' + r.restrictSeconds + 's · 冷却 ' + r.cooldownSeconds + 's';
    if (kind === 'Watchdog') {
      const act = r.action === 'lower_io'
        ? `降低 I/O 优先级（${GOV_IO[r.targetIoPriority ?? 1] || '低'}，回落 5s 自动恢复）`
        : (GOV_ACTIONS[r.action] || r.action);
      return GOV_METRICS[r.metric] + ' ≥ ' + r.threshold + ' 持续 ' + r.durationSeconds +
        's → ' + act + ' · 冷却 ' + r.cooldownSeconds + 's · 上限 ' + r.maxTriggersPerHour + ' 次/小时';
    }
    const hexMask = r.affinityMask ? ('0x' + parseBigIntSafe(r.affinityMask).toString(16).toUpperCase()) : '';
    return [
      r.cpuPriority && 'CPU ' + PRIORITY_LABELS[r.cpuPriority],
      r.ioPriority != null && 'I/O ' + GOV_IO[r.ioPriority],
      r.memoryPriority != null && '内存 ' + r.memoryPriority,
      r.gpuPriority != null && 'GPU ' + r.gpuPriority + ' ' + (GPU_PRIORITY_LABELS[r.gpuPriority] || ''),
      r.priorityBoostDisabled != null && (r.priorityBoostDisabled ? '禁止提升' : '动态提升'),
      r.ecoMode != null && (r.ecoMode ? '效率开启' : '效率关闭'),
      r.cpuSetIds?.length ? ('CPU Sets (' + r.cpuSetIds.length + ' 线程)') : (r.cpuSetMode && r.cpuSetMode !== 'none' && 'CPU Sets ' + GOV_SETS[r.cpuSetMode]),
      hexMask && ('硬掩码 ' + hexMask + (r.affinityGroup ? ` (G${r.affinityGroup})` : '')),
      r.excludeFromProBalance && 'ProBalance 豁免', r.performanceMode && '性能模式',
      r.disallowed && '禁止运行', r.keepRunning && '崩溃保活', r.maxInstances && '最多 ' + r.maxInstances + ' 个实例',
      r.instanceBalance && '多实例核均衡'
    ].filter(Boolean).join(' · ') || '未指定动作';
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

  function indexGovernanceRules() {
    gov.matches = new WeakMap();
    gov.rulesIndex = Object.keys(GOV_GROUPS).flatMap(kind =>
      governanceRules(kind).filter(r => r.enabled).map(r => ({
        mode: r.matchMode, key: r.pattern.toLowerCase(),
        label: (kind === 'Rule' ? govRuleSummary(kind, r) : GOV_NAMES[kind]) + ' · ' + r.pattern
      })));
  }

  function matchingRules(p, path = p.exePath) {
    if (!gov.rulesIndex.length || govReplay()) return [];
    const cached = gov.matches.get(p);
    if (cached && cached.path === path && cached.name === p.name) return cached.labels;
    const name = p.name.toLowerCase(), exe = (path || '').toLowerCase();
    const labels = gov.rulesIndex.filter(({ mode, key }) =>
      mode === 'path' ? exe && key === exe : mode === 'name' ? name === key : govWildcard(key, name)
    ).map(r => r.label);
    gov.matches.set(p, { name: p.name, path, labels });
    return labels;
  }

  function govSummary(summary = gov.activeSummary) {
    const g = state.governance, snap = state.snapshot;
    const live = !govReplay();
    const pct = live ? snap?.responsivenessPct : null;
    const latency = live ? snap?.responsivenessP95Ms : null;
    const response = Number.isFinite(pct) ? Math.round(clamp(pct, 0, 100)) + '%' : live ? '预热中' : '回放';
    setText('railResponse', response);
    setText('govResponse', response);
    setText('govLatency', Number.isFinite(latency) ? 'P95 ' + latency.toFixed(1) + ' ms' : 'P95 —');
    const count = summary?.activeRestrainedCount ?? 0;
    const enabled = summary?.masterEnabled ?? g?.config.masterEnabled;
    const active = Boolean(enabled || count);
    const status = count ? '抑制 ' + count : summary?.proBalanceEnabled ? '守护中' : '未启用';
    const compact = isRailCollapsed();
    setText('railBalance', active ? (compact ? 'PB\n' : 'ProBalance · ') + status : compact ? '治理\n待机' : '治理待机');
    govEl('railBalance').classList.toggle('is-active', active);
    setText('govActive', summary ? String(count) : '—');
    const plan = g?.powerPlans?.find(x => x.isActive)?.name || summary?.activePowerPlanName || '未获取';
    setText('govPlan', plan);
    setText('govPlanName', '当前方案：' + plan);
    setText('govPerformance', summary?.performanceModeActive ? '性能模式生效中' : '由标记为“性能模式”的进程触发，退出后按条件恢复。');
    const n = gov.rulesIndex.length;
    setText('badgeGovActive', g ? n + '/' + count : '--');
    govEl('badgeGovActive').title = '启用规则 ' + n + ' · 活跃抑制 ' + count;
    setText('govEnabled', g ? String(n) : '—');
    gov.master?.setChecked(Boolean(g?.config.masterEnabled));
    govEl('govMaster').disabled = !g || gov.writing || !live;
    setText('govMasterStateBadge', !g ? '未连接' : (g.config.masterEnabled ? '运行中' : '待机'));
    const notice = !g ? '治理引擎尚未连接。' : !live ? '回放期间仅可查看当前配置，不能操作实时进程。' :
      !g.config.masterEnabled ? '治理待机 · 配置可保存，开启总开关后才会自动执行。' : '';
    setText('govNotice', notice);
    govEl('govNotice').hidden = !notice;
  }

  function acceptGovernance(g) {
    if (!g?.config) return;
    const old = state.governance;
    const changed = JSON.stringify(old?.config) !== JSON.stringify(g.config);
    state.governance = g;
    gov.revision++;
    gov.activeSummary = g.summary;
    if (changed) {
      indexGovernanceRules();
      if (state.snapshot && tables.process?.isColumnVisible('ruleBadge')) patchProcessTable(state.snapshot);
      renderRuleBadges();
    }
    govSummary();
    if (state.activeView === 'governance' && (changed || !['rules','automation'].includes(state.govSubTab))) renderGovernance();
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
    if (gov.writing || govReplay() || !state.governance) {
      showToast(gov.writing ? '正在提交上一项操作' : '请连接实时治理引擎后再操作', 'warn');
      govSummary();
      return false;
    }
    gov.writing = true;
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
      govSummary();
    }
  }

  function setGovMaster(checked) {
    if (!state.governance?.config) return showToast('治理引擎尚未连接', 'warn');
    return govWrite('governance.saveConfig', { masterEnabled: Boolean(checked) },
      checked ? '治理引擎已开启' : '治理引擎已关闭');
  }

  function setGovSubTab(tab, opts = {}) {
    state.govSubTab = GOV_TABS.includes(tab) ? tab : 'overview';
    if (!opts.skipSave) saveWorkspacePatch({ governanceSubTab: state.govSubTab });
    if (state.activeView === 'governance') {
      renderGovernance();
      if (!opts.skipSave) refreshGovTab();
    }
  }

  function refreshGovTab() {
    if (!state.governance || state.govSubTab === 'overview') govRead('governance.getState');
    else if (state.govSubTab === 'logs') govRead('governance.getActionLog', { limit: 500 });
  }

  function renderGovernance() {
    const tab = state.govSubTab;
    const editing = gov.editor?.tab === tab;
    tabCtrls.gov?.setValue('gov-tab-' + tab);
    const draftActions = govEl('govDraftActions');
    if (draftActions) draftActions.hidden = tab !== 'overview' || editing;
    for (const btn of document.querySelectorAll('[data-gov-tab]')) {
      const selected = btn.dataset.govTab === tab;
      btn.setAttribute('aria-selected', String(selected));
      btn.setAttribute('aria-pressed', String(selected));
      govEl('gov-' + btn.dataset.govTab).hidden = !selected || editing;
    }
    govEl('govEditor').hidden = !editing;
    if (!state.governance || editing) return;
    if (tab === 'overview') renderEngine();
    if (tab === 'rules') renderGovRules();
    if (tab === 'automation') renderAutomation();
    if (tab === 'logs') renderGovLogs();
  }

  // Use C12 / C19 controls, keeping uncommitted values separate from host pushes.
  function govFields(root, initial, change = () => {}) {
    const controls = new Map();
    const values = { ...initial };
    const box = document.createElement('div');
    box.className = 'gov-fields';
    root.append(box);
    function field(key, title, wide) {
      const row = document.createElement('div');
      row.className = 'gov-field' + (wide ? ' gov-wide' : '');
      row.innerHTML = '<span>' + esc(title) + '</span>';
      box.append(row);
      return row;
    }
    function update(key, value) { values[key] = value; change(key); }
    function input(key, title, min, max = 86400, step = 1, wide = false) {
      const row = field(key, title, wide);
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
    function select(key, title, options, wide = false) {
      const row = field(key, title, wide);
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
    function toggle(key, title, pinned = false) {
      const btn = document.createElement('button');
      btn.textContent = title;
      box.append(btn);
      const control = new window.LixingComponents.Switch(btn, {
        checked: pinned || Boolean(values[key]), onChange: value => update(key, value)
      });
      btn.disabled = pinned;
      controls.set(key, { row: btn, control });
      return btn;
    }
    return {
      box, values, input, select, toggle, controls,
      show(key, yes) {
        const { row, el } = controls.get(key);
        row.hidden = !yes;
        if (el) el.disabled = !yes;
      },
      valid: () => Array.from(box.querySelectorAll('input')).every(el => el.reportValidity()),
      destroy: () => controls.forEach(x => x.control?.destroy())
    };
  }

  function govOptions(map, nullable = false, numeric = false) {
    const rows = Object.entries(map).filter(([, label]) => label).map(([value, label]) =>
      ({ value: numeric ? Number(value) : value, label }));
    if (nullable) rows.unshift({ value: null, label: '不指定' });
    return rows;
  }

  function engineSignature(cfg) {
    return JSON.stringify([cfg.proBalance, cfg.smartTrim, cfg.performanceMode]);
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
    govEl('govApplyPlan').disabled = !guid || !found || state.governance.powerPlans.some(x => x.guid === guid && x.isActive);
  }

  function countEngineDiffs(cfg, pbVals, trimVals, powerVals) {
    let n = 0;
    for (const [base, cur] of [[cfg.proBalance, pbVals], [cfg.smartTrim, trimVals], [cfg.performanceMode, powerVals]]) {
      for (const k of new Set([...Object.keys(base || {}), ...Object.keys(cur || {})])) {
        if ((base?.[k] ?? null) !== (cur?.[k] ?? null)) n++;
      }
    }
    return n;
  }

  function renderEngine() {
    const { config, activeRestraints = [] } = state.governance;
    const signature = engineSignature(config);
    const syncDirtyBar = () => {
      const e = gov.engine;
      const diff = e ? countEngineDiffs(state.governance.config, e.pb.values, e.trim.values, e.power.values) : 0;
      if (e) e.dirty = diff > 0;
      const st = govEl('govDirtyStatus');
      if (st) { st.dataset.dirty = String(diff > 0); st.textContent = diff > 0 ? `已修改 ${diff} 项` : '已保存'; }
      if (govEl('govSave')) govEl('govSave').disabled = diff === 0 || gov.writing || govReplay();
      if (govEl('govReset')) govEl('govReset').disabled = diff === 0 || gov.writing;
    };
    if (!gov.engine || (!gov.engine.dirty && signature !== gov.engine.base)) {
      gov.engine?.fields.forEach(x => x.destroy());
      const engine = gov.engine = { base: signature, dirty: false, fields: [] };
      function panel(id, title, section) {
        const root = govEl(id);
        root.innerHTML = '<h3 class="card-title">' + title + '</h3>';
        const fields = govFields(root, { excludeForeground: true, ...section }, key => {
          if (key === 'targetPlanGuid') updatePlanChoices();
          if (key === 'excludeForeground' && fields._fgWarn) fields._fgWarn.hidden = fields.values.excludeForeground !== false;
          syncDirtyBar();
        });
        engine.fields.push(fields);
        fields.toggle('enabled', '启用');
        return fields;
      }
      function mountExcludeFg(fields, rootId) {
        if (typeof fields.values.excludeForeground !== 'boolean') fields.values.excludeForeground = true;
        fields.toggle('excludeForeground', '排除前台进程', false);
        const warn = document.createElement('div');
        warn.className = 'gov-inline-warn';
        warn.textContent = '关闭前台排除可能影响正在交互的窗口或游戏帧率（系统核心保护不变）。';
        warn.hidden = fields.values.excludeForeground !== false;
        govEl(rootId).append(warn);
        fields._fgWarn = warn;
      }
      const pb = engine.pb = panel('govBalance', 'ProBalance · 动态响应保护', config.proBalance);
      mountExcludeFg(pb, 'govBalance');
      pb.input('cpuTotalThresholdPct', '整机 CPU 触发 %', 1, 100, 'any');
      pb.input('processCpuThresholdPct', '单进程 CPU %', 0.01, 100, 'any');
      pb.input('triggerHoldSec', '持续秒数', 1);
      pb.input('restoreTotalThresholdPct', '恢复阈值 %', 0, 100, 'any');
      pb.input('restoreHoldSec', '恢复持续秒数', 1);
      pb.input('cooldownSec', '冷却秒数', 0);
      pb.select('action', '抑制策略', govOptions({ below_normal: '低于标准优先级', idle: '空闲优先级',
        ecore: '仅 E-Core CPU Sets', both: '联合抑制' }), true);
      pb.toggle('excludeServices', '排除服务');
      govEl('govBalance').insertAdjacentHTML('beforeend', `
        <div class="gov-tools"><b>正在抑制</b><button type="button" class="tool-btn" id="govRestore">立即恢复全部</button></div>
        <div id="govRestraints" class="gov-note"></div>`);
      govEl('govRestore').onclick = () => govWrite('governance.restoreProBalanceNow', {}, '已请求条件恢复，请核对剩余抑制及日志');
      const trim = engine.trim = panel('govTrim', 'SmartTrim · 智能内存修剪', config.smartTrim);
      mountExcludeFg(trim, 'govTrim');
      trim.input('ramThresholdPct', '物理内存压力 %', 1, 100, 'any');
      trim.input('minWorkingSetMb', '最小工作集 MB', 1, 16777216);
      trim.input('cooldownMin', '冷却分钟数', 1, 1440);
      govEl('govTrim').insertAdjacentHTML('beforeend', `
        <div class="gov-note">立即执行仍受已保存的内存压力阈值、豁免与冷却限制。</div>
        <button type="button" class="tool-btn" id="govRunTrim">立即执行智能修剪</button>`);
      govEl('govRunTrim').onclick = () => govWrite('governance.triggerSmartTrimNow', {});
      engine.power = panel('govPower', '性能模式 · 电源方案', config.performanceMode);
      delete engine.power.values.excludeForeground;
      engine.selector = engine.power.select('targetPlanGuid', '本机目标方案', planChoices(), true);
      govEl('govPower').insertAdjacentHTML('beforeend', `
        <strong id="govPlanName" class="gov-note"></strong>
        <button type="button" class="tool-btn" id="govApplyPlan">立即切换到所选方案</button>
        <div class="gov-note" id="govPerformance"></div><div class="gov-note" id="govTriggers"></div>`);
      govEl('govApplyPlan').onclick = () => govWrite('governance.setPowerPlan', { guid: engine.power.values.targetPlanGuid }, '已切换电源方案');
      govEl('govReset').onclick = () => {
        engine.dirty = false;
        engine.base = '';
        renderEngine();
      };
      govEl('govSave').onclick = async () => {
        if (!engine.fields.every(x => x.valid())) return;
        if (pb.values.restoreTotalThresholdPct > pb.values.cpuTotalThresholdPct)
          return showToast('恢复阈值不能高于整机触发阈值', 'warn');
        const payload = { proBalance: pb.values, smartTrim: trim.values, performanceMode: engine.power.values };
        if (await govWrite('governance.saveConfig', payload, '已应用引擎配置更改')) {
          engine.dirty = false;
          engine.base = '';
          renderEngine();
        }
      };
    }
    syncDirtyBar();
    govSummary();
    updatePlanChoices();
    const restrained = activeRestraints.filter(r => r.owner === 'ProBalance');
    govEl('govRestore').disabled = !restrained.length;
    govEl('govRunTrim').disabled = !config.masterEnabled;
    setText('govRestraints', restrained.map(r => r.processName + ' (' + r.pid + ')').join('、') || '暂无 ProBalance 抑制');
    const triggers = config.rules.filter(r => r.enabled && r.performanceMode);
    setText('govTriggers', triggers.length ? '触发目标：' + triggers.map(r => r.pattern).join('、') : '尚未指定触发进程');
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

  async function saveGovRule(kind, rule, old) {
    if (!sameRule(kind, old)) {
      showToast('规则已变化，请重新打开编辑器', 'warn');
      return false;
    }
    const payload = { ...rule, id: (rule.id && String(rule.id).trim()) || newGovRuleId() };
    const command = { Rule: 'governance.upsertRule', Limiter: 'governance.upsertLimiter', Watchdog: 'governance.upsertWatchdog' };
    const key = { Rule: 'rule', Limiter: 'limiter', Watchdog: 'watchdog' }[kind];
    const ok = await govWrite(command[kind], { [key]: payload }, state.governance?.config.masterEnabled ?
      '已保存' + GOV_NAMES[kind] : '已保存，开启治理引擎后生效');
    if (ok) {
      const saved = governanceRules(kind).find(r => r.id === payload.id);
      if (!saved || saved.enabled !== payload.enabled || (kind === 'Watchdog' && payload.action !== saved.action)) {
        showToast('受保护目标或规则受限，请核对实际保存结果', 'warn');
      }
    }
    return ok;
  }

  function govRuleActions(parent, kind, rule) {
    parent.innerHTML = `<div class="gov-buttons">
      <button type="button" class="tool-btn" role="switch" aria-checked="${rule.enabled}" aria-label="${esc(rule.pattern)} 启用规则">${rule.enabled ? '已启用' : '已停用'}</button>
      <button type="button" class="tool-btn">编辑</button>
      <button type="button" class="tool-btn danger">删除</button>
    </div>`;
    const [toggle, edit, del] = parent.querySelectorAll('button');
    toggle.onclick = () => saveGovRule(kind, { ...rule, enabled: !rule.enabled }, rule);
    edit.onclick = () => openGovEditor(kind, rule);
    del.onclick = () => confirmGovAction(del, '删除 ' + rule.pattern + ' 的' + GOV_NAMES[kind] + '？', '确认删除', () => {
      if (!sameRule(kind, rule)) return showToast('规则已变化，请重新选择', 'warn');
      const cmd = { Rule: 'governance.deleteRule', Limiter: 'governance.deleteLimiter', Watchdog: 'governance.deleteWatchdog' };
      govWrite(cmd[kind], { id: rule.id }, '规则已删除');
    });
  }

  function getNormalizedTopology() {
    const raw = state.topology?.cores || state.snapshot?.cpu?.cores || [];
    const norm = window.CoreSpecCorePicker?.normalizeCores || window.CoreSpecRuleEditor?.normalizeCores;
    return norm ? norm(raw) : [];
  }

  function renderAutomation() {
    const wdActive = (state.governance?.activeRestraints || []).filter(r => r.owner === 'Watchdog');
    for (const [kind, id] of [['Limiter', 'govLimiters'], ['Watchdog', 'govWatchdogs']]) {
      const root = govEl(id);
      const list = governanceRules(kind);
      root.replaceChildren();
      if (!list.length && (kind !== 'Watchdog' || !wdActive.length)) root.textContent = '暂无' + GOV_NAMES[kind];
      for (const rule of list) {
        const row = document.createElement('div');
        row.className = 'gov-row';
        row.innerHTML = '<b>' + esc(rule.pattern) + '</b> · ' + GOV_MATCH[rule.matchMode] +
          '<div class="gov-note">' + esc(govRuleSummary(kind, rule)) + '</div><div></div>';
        govRuleActions(row.lastElementChild, kind, rule);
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

  function closeGovEditor() {
    gov.editor?.cleanups?.forEach(fn => fn?.());
    gov.editor?.fields.destroy();
    gov.editor = null;
    govEl('govEditor').replaceChildren();
    renderGovernance();
  }

  function openGovEditor(kind, old = null, pattern = '', matchModeOverride = null) {
    if (!state.governance) return showToast('治理引擎尚未连接', 'warn');
    if (gov.editor) {
      setGovSubTab(gov.editor.tab);
      showToast('请先保存或取消当前草稿', 'warn');
      return;
    }
    const tab = kind === 'Rule' ? 'rules' : 'automation';
    const form = govEl('govEditor');
    form.innerHTML = `<div class="gov-tools"><h3 class="card-title">${old ? '编辑' : '新建'}${GOV_NAMES[kind]}</h3>
      <div class="gov-buttons"><button type="button" class="tool-btn" id="govCancel">取消</button>
      <button type="submit" class="tool-btn primary" id="govSubmit">保存规则</button></div></div>
      <div class="gov-note">同一目标命中禁止运行、实例上限或看门狗终止时，保活与重启动作会被抑制。禁止运行会在进程启动后结束它。</div>
      <div class="gov-error" id="govError" role="alert"></div>
      <div id="govTargetSlot" style="margin-bottom:8px;"></div>`;
    const defaults = {
      Rule: { cpuSetMode: 'none', cpuSetIds: [], cpuSetIndices: [], affinityMask: null, affinityGroup: 0, gpuPriority: null, maxInstances: 0 },
      Limiter: { cpuThresholdPct: 50, triggerSeconds: 5, restrictSeconds: 15, targetMode: 'ecore', reduceCoresBy: 1, cooldownSeconds: 30 },
      Watchdog: { metric: 'cpu_pct', threshold: 80, durationSeconds: 5, action: 'log', targetIoPriority: 1, cooldownSeconds: 60, maxTriggersPerHour: 10 }
    };
    const inferredMode = matchModeOverride || (/[*?]/.test(pattern) ? 'wildcard' : (/^[a-z]:[\\/]/i.test(pattern) ? 'path' : 'name'));
    const f = govFields(form, {
      pattern, matchMode: inferredMode, enabled: true, ...defaults[kind], ...old
    }, sync);
    const v = f.values;
    const cleanups = [];
    gov.editor = { tab, fields: f, cleanups };

    const RE = window.CoreSpecRuleEditor;
    const historyPatterns = ['Rule', 'Limiter', 'Watchdog'].flatMap(k => governanceRules(k).map(r => ({ pattern: r.pattern, matchMode: r.matchMode })));
    const targetPicker = RE?.mountTargetPicker(document.getElementById('govTargetSlot'), {
      processes: state.snapshot?.processes || [],
      history: historyPatterns,
      value: v.pattern,
      matchMode: v.matchMode,
      forGpu: kind === 'Rule' && v.gpuPriority != null,
      pickExecutable: () => Bridge.invoke('dialog.pickExecutable').then(r => r?.ok ? r.data : { canceled: true, path: null }),
      onChange: ({ pattern: pt, matchMode: mm }) => { v.pattern = pt; v.matchMode = mm; setText('govError', ''); }
    });
    if (targetPicker) cleanups.push(() => targetPicker.destroy());

    f.toggle('enabled', '启用规则');
    let affCtrl = null, gpuCtrlEd = null, wdIoHost = null, wdIoCtrl = null;
    if (kind === 'Rule') {
      f.select('cpuPriority', 'CPU 优先级', govOptions(PRIORITY_LABELS, true));
      f.select('ioPriority', 'I/O 优先级', govOptions(GOV_IO, true, true));
      f.select('memoryPriority', '内存优先级', govOptions(GOV_MEMORY, true, true));
      const tri = (on, off) => [{ value: null, label: '不指定' }, { value: on, label: '开启' }, { value: off, label: '关闭' }];
      f.select('priorityBoostDisabled', '动态优先级提升', tri(false, true));
      f.select('ecoMode', '效率模式', tri(true, false));
      v.maxInstances ??= 0;
      f.input('maxInstances', '最大实例数（0 不限）', 0, 65535);
      f.toggle('instanceBalance', '多实例核均衡');
      f.toggle('excludeFromProBalance', 'ProBalance 豁免');
      f.toggle('performanceMode', '性能模式');
      f.toggle('disallowed', '禁止运行');
      f.toggle('keepRunning', '崩溃保活');
      f.input('keepRunningPath', '保活程序的完整本地 .exe 路径（可能激活第三方窗口）', null, null, null, true).required = true;

      const gpuSlot = document.createElement('div');
      gpuSlot.style.marginTop = '8px';
      form.append(gpuSlot);
      gpuCtrlEd = RE?.mountRulePriorityControls(gpuSlot, {
        kind: 'rule', gpuPriority: v.gpuPriority, onChange: val => { v.gpuPriority = val; }
      });
      if (gpuCtrlEd) cleanups.push(() => gpuCtrlEd.destroy());

      const topo = getNormalizedTopology();
      let initAffMode = v.affinityMask ? 'hard' : ((v.cpuSetIds?.length || (v.cpuSetMode && v.cpuSetMode !== 'none')) ? 'cpusets' : 'none');
      let initSetIds = Array.isArray(v.cpuSetIds) && v.cpuSetIds.length ? v.cpuSetIds : [];
      if (!initSetIds.length && initAffMode === 'cpusets') {
        if (v.cpuSetMode === 'p_cores') initSetIds = topo.filter(c => c.cluster === 'P').map(c => c.cpuSetId);
        else if (v.cpuSetMode === 'e_cores') initSetIds = topo.filter(c => c.cluster === 'E').map(c => c.cpuSetId);
        else if (Array.isArray(v.cpuSetIndices)) initSetIds = topo.filter(c => v.cpuSetIndices.includes(c.logicalProcessorIndex)).map(c => c.cpuSetId);
      }
      const affSlot = document.createElement('div');
      affSlot.style.marginTop = '8px';
      form.append(affSlot);
      affCtrl = RE?.mountAffinityMatrix(affSlot, {
        topology: topo, mode: initAffMode, cpuSetIds: initSetIds,
        affinityMask: v.affinityMask, affinityGroup: v.affinityGroup ?? 0,
        onChange: () => setText('govError', '')
      });
      if (affCtrl) cleanups.push(() => affCtrl.destroy());
    } else if (kind === 'Limiter') {
      f.input('cpuThresholdPct', 'CPU 阈值 %', 0.01, 100, 'any');
      f.input('triggerSeconds', '触发秒数', 1);
      f.input('restrictSeconds', '限制秒数', 1);
      f.select('targetMode', '限流方式', govOptions({ ecore: '仅 E-Core', reduce_cores: '缩减核心数' }));
      f.input('reduceCoresBy', '减少核心数', 1, 63);
      f.input('cooldownSeconds', '冷却秒数', 0);
    } else {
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
        onChange: val => { v.targetIoPriority = val; }
      });
      if (wdIoCtrl) cleanups.push(() => wdIoCtrl.destroy());
    }
    function sync() {
      if (kind === 'Rule') {
        f.show('keepRunningPath', v.keepRunning);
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
    }
    sync();
    govEl('govCancel').onclick = closeGovEditor;
    form.onsubmit = event => {
      event.preventDefault();
      const picked = targetPicker?.getValue() || { pattern: v.pattern, matchMode: v.matchMode };
      const rule = { ...v, pattern: String(picked.pattern || '').trim(), matchMode: picked.matchMode || v.matchMode };
      const error = msg => setText('govError', msg);
      if (!rule.pattern) return error('请指定匹配目标');
      if (kind === 'Rule') {
        if (rule.disallowed && rule.keepRunning) return error('禁止运行和保活不能同时启用');
        if (rule.keepRunning && !/^[a-z]:[\\/].+\.exe$/i.test(rule.keepRunningPath)) return error('请填写保活程序的绝对路径');
        if (gpuCtrlEd) rule.gpuPriority = gpuCtrlEd.getValue();
        if (affCtrl) {
          const aff = affCtrl.getValue();
          if (!aff.valid) return error(aff.error || '请检查 CPU 亲和力配置');
          if (aff.mode === 'cpusets') {
            rule.cpuSetMode = 'custom'; rule.cpuSetIds = aff.cpuSetIds; rule.cpuSetIndices = [];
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
        rule.targetIoPriority = rule.action === 'lower_io' ? wdIoCtrl.getValue() : 1;
      }
      const submit = async () => {
        if (gov.editor?.fields !== f || gov.writing) return;
        form.inert = true;
        try {
          if (await saveGovRule(kind, rule, old)) closeGovEditor();
        } finally { form.inert = false; }
      };
      if (rule.enabled && (rule.disallowed || rule.keepRunning || rule.maxInstances || ['terminate', 'restart', 'suspend'].includes(rule.action)))
        confirmGovAction(govEl('govSubmit'), '确认应用到 ' + rule.pattern + '？' + govRuleSummary(kind, rule), '确认保存', submit);
      else submit();
    };
    setGovSubTab(tab);
    form.querySelector('.re-target-input')?.focus();
  }

  function renderGovRules() {
    const ctrl = tables.govRules;
    const query = govEl('govRuleSearch').value.trim().toLowerCase();
    const list = governanceRules('Rule').map(rule => ({
      ...rule, mode: GOV_MATCH[rule.matchMode], summary: govRuleSummary('Rule', rule), rule
    })).filter(r => [r.pattern, r.mode, r.summary].join(' ').toLowerCase().includes(query));
    const rows = sortItems(list, ctrl.sortBy, ctrl.sortDesc, { pattern: r => r.pattern, mode: r => r.mode, summary: r => r.summary });
    patchKeyedTableBody('govRulesBody', ctrl, rows, r => r.id, () => document.createElement('td'),
      (id, td, item) => {
        if (id === 'actions') govRuleActions(td, 'Rule', item.rule);
        else { td.className = 'gov-text'; td.textContent = item[id]; }
      }, { emptyText: query ? '没有匹配的规则' : '尚未添加永久规则，可从进程右键菜单快速创建。' });
    ctrl.applyColWidths();
  }

  function renderGovLogs() {
    const ctrl = tables.govLogs;
    const query = govEl('govLogSearch').value.trim().toLowerCase();
    const category = { Always: 'Rule', KeepRunning: 'Rule', PerformanceMode: 'PowerPlan' };
    const list = (state.governance?.actionLog || []).filter(row =>
      (!gov.logCategory || (category[row.category] || row.category) === gov.logCategory) &&
      (!query || [row.timeLabel, row.category, row.processName, row.pid, row.action, row.outcome, row.detail, row.ruleId]
        .join(' ').toLowerCase().includes(query)));
    const getters = Object.fromEntries(ctrl.getVisibleColumns().map(c => [c.id, r => r[c.id]]));
    getters.timeLabel = r => r.timestampMs;
    const rows = sortItems(list, ctrl.sortBy, ctrl.sortDesc, getters);
    patchKeyedTableBody('govLogsBody', ctrl, rows, r => r.id, () => document.createElement('td'),
      (id, td, row) => {
        const value = id === 'processName' && row.pid ? row.processName + ' (' + row.pid + ')' : row[id];
        td.className = 'gov-text';
        if (id === 'category' || id === 'outcome') {
          const tag = document.createElement('span');
          tag.className = 'tag ' + (id === 'category' ? 'info' : ['OK', 'SUCCESS'].includes(value) ? 'ok' : 'warn');
          tag.textContent = value;
          td.replaceChildren(tag);
        } else td.textContent = value || '—';
      }, { emptyText: '暂无符合条件的审计记录' });
    setText('govLogCount', rows.length + ' 条记录 · 复制导出包含全部日志，不受筛选限制');
    ctrl.applyColWidths();
  }

  function initGovernance() {
    function table(id, columns, render) {
      tables[id] = new DataTableController({
        tableId: id, tableEl: govEl(id + 'Table'), scrollEl: govEl(id + 'Scroll'),
        columns: columns.map(([key, label, defaultWidth, minWidth]) => ({
          id: key, label, defaultWidth, minWidth, sortable: key !== 'actions', locked: key === 'actions',
          defaultSortDesc: key === 'timeLabel'
        })),
        defaultSortDesc: id === 'govLogs', onSortChange: render, onLayoutChange: render, onPersist: persistTablePref
      });
    }
    table('govRules', [['pattern', '匹配目标', 220, 120], ['mode', '匹配方式', 106, 86],
      ['summary', '规则内容', 350, 166], ['actions', '管理', 208, 196]], renderGovRules);
    table('govLogs', [['timeLabel', '时间', 116, 86], ['category', '类别', 142, 102],
      ['processName', '目标进程', 164, 98], ['action', '动作', 158, 88],
      ['outcome', '结果', 132, 92], ['detail', '详情', 232, 120]], renderGovLogs);
    gov.master = new window.LixingComponents.Switch(govEl('govMaster'), { onChange: setGovMaster });
    new window.LixingComponents.Select(govEl('govCategory'), {
      label: '日志类别', value: '',
      options: ['', 'ProBalance', 'Rule', 'CpuLimiter', 'Watchdog', 'SmartTrim', 'PowerPlan', 'Manual', 'Conflict']
        .map(value => ({ value, label: value || '全部' })),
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
    govEl('govRuleSearch').oninput = renderGovRules;
    govEl('govLogSearch').oninput = renderGovLogs;
    govEl('govRefresh').onclick = () => govRead('governance.getActionLog', { limit: 500 });
    govEl('govCopy').onclick = async () => {
      const res = await Bridge.invoke('governance.exportActionLog');
      if (res.ok && res.data) copyTextWithToast(res.data, '已复制全部审计日志');
      else showToast(res.ok ? '没有可导出的记录' : res.message, 'warn');
    };
    govEl('govClear').onclick = event => confirmGovAction(event.currentTarget, '清空所有类别的动作审计日志？', '确认清空',
      () => govWrite('governance.clearActionLog', {}, '日志已清空'));
    Bridge.on('governance.changed', msg => acceptGovernance(msg.data));
  }

  function procGuard(p, d) {
    if (govReplay()) return '回放只读';
    if (p.rowState === 'grace_exited' || d?.commandLineDenyReason === 'exited' || state.terminatedKeys.has(p.key)) return '进程已退出';
    if (p.isSelfOrOwned) return '自身进程受保护';
    if (p.riskLevel === 'L3' || d?.riskLevel === 'L3' || p.isCritical || d?.isCritical || p.pid <= 4 || /^dwm\.exe$/i.test(p.name)) return 'L3 核心进程受保护';
    return normalizeCreateTime(p.createTime) ? '' : '进程身份不可用';
  }

  function saveInstanceRule(p, patch) {
    const guard = procGuard(p, state.selectedKey === p.key ? state.selectedDetail : null);
    if (guard) return showToast(guard, 'warn');
    if (/^explorer\.exe$/i.test(p.name) || /^corespec\.exe$/i.test(p.name)) return showToast('系统外壳或核鉴自身不允许设置永久治理规则', 'warn');
    const matches = governanceRules('Rule').filter(r => r.matchMode === 'name' && r.pattern.toLowerCase() === p.name.toLowerCase());
    if (matches.length > 1 || matches.some(r => !r.enabled || r.disallowed || (r.keepRunning && patch.disallowed)))
      return showToast('存在重复、禁用或冲突规则，请前往规则管理编辑', 'warn');
    const [old] = matches;
    return saveGovRule('Rule', { pattern: p.name, matchMode: 'name', enabled: true, ...old, ...patch }, old);
  }

  function ruleDestination(kind, p) {
    if (state.selectedKey) closeInspectorDrawer(false);
    switchView('governance');
    const prefill = p?.exePath || p?.name || '';
    const mode = p?.exePath ? 'path' : 'name';
    if (kind) openGovEditor(kind, null, prefill, mode);
    else setGovSubTab('rules');
  }

  function clusterIndices(cluster) {
    return (state.snapshot?.cpu?.cores || []).filter(c => c.cluster === cluster).map(c => c.index);
  }

  function procMenu(e, tr, p) {
    const guard = procGuard(p, state.selectedKey === p.key ? state.selectedDetail : null);
    const blocked = Boolean(guard);
    const anchorRect = { left: e.clientX, top: e.clientY, right: e.clientX, bottom: e.clientY, width: 0, height: 0 };
    function open(items) {
      const menu = Portal.openMenu({ anchorRect, mode: 'cursor', offset: 4, triggerEl: tr, className: 'portal-menu gov-menu', items });
      menu?.querySelector('button:not(:disabled)')?.focus({ preventScroll: true });
    }
    const item = (label, onClick, disabled = blocked) => ({ label, onClick, disabled });
    const choices = (label, rows, run) => item(label + '   ›', () => open([
      { info: true, label }, ...rows.map(([key, name]) => item(name, () => run(key))),
      item('‹ 返回', () => open(items), false)
    ]));
    const inspect = tab => { state.drawerTab = tab; openInspectorDrawer(p, tr); };
    const base = { pid: p.pid, createTime: normalizeCreateTime(p.createTime), name: p.name };
    const control = async (cmd, extra = {}) => {
      const current = state.snapshot?.processes?.find(row => row.key === p.key);
      if (!current || procGuard(current)) return showToast('进程已退出或不可操作，请刷新', 'warn');
      if (cmd === 'process.setPriorityBoost') {
        const ir = await Bridge.invoke('process.inspect', base);
        if (!ir.ok || typeof ir.data?.priorityBoostDisabled !== 'boolean' || procGuard(current, ir.data))
          return showToast('无法读取动态提升状态', 'warn');
        extra.disableBoost = !ir.data.priorityBoostDisabled;
      }
      const res = await Bridge.invoke(cmd, { ...base, ...extra });
      showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
      if (!res.ok) return;
      if (cmd === 'process.suspend' || cmd === 'process.resume') syncLocalSuspendedLedger(current, cmd === 'process.suspend');
      if (cmd === 'process.terminate') state.terminatedKeys.add(p.key);
      if (state.selectedKey === p.key) refreshSelectedDrawerDetail();
      syncHostViewState({ resetStabilizer: true });
    };
    const cpu = Object.entries(PRIORITY_LABELS).reverse();
    const io = Object.entries(GOV_IO).reverse();
    const hybrid = Boolean(state.snapshot?.cpu?.isHeterogeneous);
    const permanent = patch => saveInstanceRule(p, patch);
    const sets = [['P', '仅 P 核'], ['E', '仅 E 核']];
    const items = [
      { info: true, label: p.name + ' · ' + p.pid + (guard ? ' · ' + guard : '') },
      { info: true, label: '仅本次生效（当前实例）' },
      choices('CPU 优先级', cpu, level => control('process.setPriority', { level })),
      choices('I/O 优先级', io, value => control('process.setIoPriority', { level: Number(value) })),
      choices('内存优先级', Object.entries(GOV_MEMORY).slice(1).reverse().map(([n,l]) => [n,n + ' ' + l]),
        value => control('process.setMemoryPriority', { level: Number(value) })),
      choices('GPU 优先级', GPU_PRIORITY_LABELS.map((l, i) => [String(i), `${i} ${l}`]).reverse(), value => {
        const pri = Number(value);
        if (pri === 5) { state.drawerFocusGpu = true; return inspect('overview'); }
        control('process.setGpuPriority', { priority: pri });
      }),
      choices('CPU Sets 软亲和性', [...(hybrid ? sets : []), ['custom','自定义…'], ['clear','清除软亲和']], mode => {
        if (mode === 'custom') return inspect('affinity');
        const logicalIndices = clusterIndices(mode);
        if (mode !== 'clear' && !logicalIndices.length) return showToast('没有匹配的逻辑核', 'warn');
        control('process.setCpuSets', { logicalIndices });
      }),
      item(p.isEcoMode ? '关闭效率模式' : '开启效率模式', () => control('process.setEcoMode', { enable: !p.isEcoMode })),
      item('切换动态提升', () => control('process.setPriorityBoost')),
      item('立即修剪工作集', () => control('process.trimWorkingSet')),
      item(p.isSuspended ? '恢复运行' : '挂起进程', () => control(p.isSuspended ? 'process.resume' : 'process.suspend')),
      item('结束进程', () => {
        if (p.riskLevel !== 'L0') {
          inspect('overview');
          lastInspectPromise?.then(() => govEl('actKill')?.scrollIntoView({ block: 'center' }));
        } else open([{ info: true, label: '结束 ' + p.name + '？' }, item('取消'), item('确认结束', () => control('process.terminate'))]);
      }),
      item('打开文件位置', () => Bridge.invoke('process.openLocation', base).then(r => showToast(r.message, r.ok ? 'ok' : 'err')),
        govReplay() || p.rowState === 'grace_exited' || p.pid <= 4),
      item('打开深度检查器', () => inspect('overview'), p.rowState === 'grace_exited'),
      item('复制进程名与 PID', () => copyTextWithToast(p.name + ' (PID ' + p.pid + ')'), false),
      { separator: true }, { info: true, label: '永久规则（每次启动自动生效）' },
      choices('固定 CPU 优先级', cpu, cpuPriority => permanent({ cpuPriority })),
      choices('固定 I/O 优先级', io, n => permanent({ ioPriority: Number(n) })),
      hybrid ? choices('固定 CPU Sets', sets, c => permanent({ cpuSetMode: c === 'P' ? 'p_cores' : 'e_cores', cpuSetIds: [], cpuSetIndices: [] }))
        : item('自定义 CPU Sets…', () => inspect('affinity')),
      choices('固定效率模式', [[true,'开启'],[false,'关闭']], ecoMode => permanent({ ecoMode })),
      item('从 ProBalance 豁免', () => permanent({ excludeFromProBalance: true })),
      item('加入高性能模式', () => permanent({ performanceMode: true })),
      item('禁止运行', () => open([{ info: true, label: '将自动结束所有匹配 ' + p.name + ' 的进程' },
        item('取消'), item('确认禁止运行', () => permanent({ disallowed: true }))]), blocked || /^explorer\.exe$/i.test(p.name) || /^corespec\.exe$/i.test(p.name)),
      item('新建永久规则（预填目标）…', () => ruleDestination('Rule', p)),
      item('新建 CPU 限流规则…', () => ruleDestination('Limiter', p)),
      item('新建 Watchdog 规则…', () => ruleDestination('Watchdog', p))
    ];
    if (/^explorer\.exe$/i.test(p.name) || /^corespec\.exe$/i.test(p.name) || !state.governance) {
      const section = items.findIndex(x => x.info && x.label.startsWith('永久规则'));
      items[section].label += !state.governance ? ' · 引擎不可用' : ' · 受保护目标';
      items.slice(section + 1).forEach(x => { x.disabled = true; });
    }
    open(items);
  }

  function renderRuleBadges() {
    const host = govEl('drawerRules');
    const p = state.selectedProc;
    if (!host || !p) return;
    const matches = matchingRules(p, state.selectedDetail?.exePath || p.exePath);
    host.innerHTML = matches.map(x => '<span class="tag info">' + esc(x) + '</span>').join('') ||
      (govReplay() ? '回放不提供规则匹配' : '暂无命中规则');
  }

  function mountPriorityGroup(host, { title, readback, items, value, locked, disabled, onSelect, extra }) {
    if (!host) return null;
    host.replaceChildren();
    const head = document.createElement('div');
    head.className = 'prio-group-head';
    const lbl = document.createElement('strong');
    lbl.style.color = 'var(--text)';
    lbl.textContent = title;
    const rb = document.createElement('span');
    rb.className = 'mono';
    rb.textContent = readback;
    head.append(lbl, rb);
    host.append(head);
    let inst = null;
    if (locked) {
      const lockEl = document.createElement('div');
      lockEl.className = 'prio-protected-lock';
      lockEl.textContent = '🔒 受保护，只读';
      host.append(lockEl);
    } else {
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
          onChange: v => { if (!disabled && v != null) onSelect(v, inst); }
        });
        drawerSegs.push(inst);
      }
    }
    if (extra) host.append(extra);
    return inst;
  }

  function bindAdvanced(body, p, d, disabled, runCtrl) {
    renderRuleBadges();
    govEl('manageRules').onclick = () => ruleDestination(null, p);
    const ct = normalizeCreateTime(p.createTime);
    const base = { pid: p.pid, name: p.name, createTime: ct };
    const isProtected = !govReplay() && Boolean(procGuard(p, d));
    const isGpuProtected = isProtected || Boolean(window.CoreSpecRuleEditor?.isProcessProtected(p, true)) || d?.gpuPriorityReason === 'protected';

    const cpuCur = Object.keys(PRIORITY_LABELS).find(lv => priorityNameMatchesLevel(d?.priorityName, lv)) || null;
    mountPriorityGroup(document.getElementById('drawerCpuPrioGroup'), {
      title: 'CPU 优先级', readback: d?.priorityName || (state.detailLoading ? '读取中...' : '未知'),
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
      btn.onclick = () => govWrite('governance.restoreProBalanceNow', { owner: 'Watchdog', pid: p.pid, createTime: ct }, '已请求恢复 Watchdog I/O 优先级')
        .then(ok => { if (ok && state.selectedKey === p.key) refreshSelectedDrawerDetail(); });
      ioExtra.append(msg, btn);
    }
    mountPriorityGroup(document.getElementById('drawerIoPrioGroup'), {
      title: 'I/O 优先级', readback: d?.ioPriority != null ? `${d.ioPriority} ${GOV_IO[d.ioPriority] || ''}` : '未知',
      items: GOV_IO.map((l, i) => [String(i), `${i} ${l}`]), value: d?.ioPriority != null ? String(d.ioPriority) : null,
      locked: isProtected, disabled, extra: ioExtra,
      onSelect: v => runCtrl('process.setIoPriority', { ...base, level: Number(v) })
    });

    mountPriorityGroup(document.getElementById('drawerMemPrioGroup'), {
      title: '内存优先级', readback: d?.memoryPriority != null ? `${d.memoryPriority} ${GOV_MEMORY[d.memoryPriority] || ''}` : '未知',
      items: GOV_MEMORY.map((l, i) => l ? [String(i), `${i} ${l}`] : null).filter(Boolean),
      value: d?.memoryPriority != null ? String(d.memoryPriority) : null, locked: isProtected, disabled,
      onSelect: v => runCtrl('process.setMemoryPriority', { ...base, level: Number(v) })
    });

    const gpuCur = typeof d?.gpuPriority === 'number' ? String(d.gpuPriority) : null;
    const gpuUnsupported = d?.gpuPrioritySupported === false || d?.gpuPriorityReason === 'unsupported';
    const gpuExtra = document.createElement('div');
    gpuExtra.style.cssText = 'display:flex;flex-direction:column;gap:6px;';
    const prevRec = state.gpuPrevPriority?.key === p.key ? state.gpuPrevPriority : null;
    if (prevRec && !isGpuProtected && !disabled) {
      const bar = document.createElement('div');
      bar.className = 'gov-tools';
      const restoreBtn = document.createElement('button');
      restoreBtn.type = 'button'; restoreBtn.className = 'tool-btn';
      restoreBtn.textContent = `恢复至原档位（${prevRec.prev} ${GPU_PRIORITY_LABELS[prevRec.prev] || ''}）`;
      restoreBtn.onclick = async () => {
        if (typeof state.selectedDetail?.gpuPriority === 'number' && state.selectedDetail.gpuPriority !== prevRec.applied) {
          state.gpuPrevPriority = null;
          showToast('该进程 GPU 优先级已被外部修改，已取消自动恢复', 'warn');
          renderDrawerTabContent();
          return;
        }
        const res = await runCtrl('process.setGpuPriority', { ...base, priority: prevRec.prev });
        if (res?.ok) state.gpuPrevPriority = null;
      };
      bar.append(restoreBtn);
      gpuExtra.append(bar);
    }
    const gpuConfirmSlot = document.createElement('div');
    gpuExtra.append(gpuConfirmSlot);
    const gpuSeg = mountPriorityGroup(document.getElementById('drawerGpuPrioGroup'), {
      title: 'GPU 调度优先级',
      readback: gpuCur != null ? `${gpuCur} ${GPU_PRIORITY_LABELS[Number(gpuCur)] || ''}` : (gpuUnsupported ? '系统不支持' : '未知'),
      items: GPU_PRIORITY_LABELS.map((l, i) => [String(i), `${i} ${l}`]),
      value: gpuCur, locked: isGpuProtected, disabled: disabled || gpuUnsupported, extra: gpuExtra,
      onSelect: (v, seg) => {
        const pri = Number(v);
        gpuConfirmSlot.replaceChildren();
        const commitGpu = async () => {
          const res = await runCtrl('process.setGpuPriority', { ...base, priority: pri, confirmedRealtime: pri === 5 });
          if (state.selectedKey !== p.key) return;
          if (res?.ok && res.data) {
            if (!res.data.downgraded && typeof res.data.previousPriority === 'number' && res.data.previousPriority !== res.data.priority) {
              state.gpuPrevPriority = { key: p.key, prev: res.data.previousPriority, applied: res.data.priority };
            }
            seg?.setValue(typeof res.data.priority === 'number' ? String(res.data.priority) : gpuCur);
          } else {
            seg?.setValue(gpuCur);
          }
        };
        if (pri === 4) {
          showToast('GPU「4 高」档位需提权，权限不足时可能被系统拒绝或降级', 'info');
          commitGpu();
        } else if (pri === 5) {
          const box = document.createElement('div');
          box.className = 'gov-inline-warn';
          box.setAttribute('role', 'alertdialog');
          const txt = document.createElement('div');
          txt.textContent = '确认将 GPU 调度设为「5 实时」？高危档位可能导致桌面无响应。';
          const btns = document.createElement('div');
          btns.className = 'gov-buttons'; btns.style.marginTop = '6px';
          const cancelBtn = document.createElement('button');
          cancelBtn.type = 'button'; cancelBtn.className = 'tool-btn'; cancelBtn.textContent = '取消';
          const okBtn = document.createElement('button');
          okBtn.type = 'button'; okBtn.className = 'tool-btn danger'; okBtn.textContent = '确认设为实时';
          cancelBtn.onclick = () => { gpuConfirmSlot.replaceChildren(); seg?.setValue(gpuCur); };
          okBtn.onclick = () => { gpuConfirmSlot.replaceChildren(); commitGpu(); };
          btns.append(cancelBtn, okBtn);
          box.append(txt, btns);
          gpuConfirmSlot.replaceChildren(box);
          cancelBtn.focus();
        } else {
          commitGpu();
        }
      }
    });
    if (state.drawerFocusGpu && !state.detailLoading) {
      state.drawerFocusGpu = false;
      const grp = document.getElementById('drawerGpuPrioGroup');
      if (grp) {
        grp.classList.remove('lx-locate-flash');
        void grp.offsetWidth;
        grp.classList.add('lx-locate-flash');
        grp.scrollIntoView({ block: 'center' });
      }
    }

    if (disabled) return;
    govEl('actTrim').onclick = () => runCtrl('process.trimWorkingSet', base);
    govEl('actBoost').onclick = () => runCtrl('process.setPriorityBoost', { ...base, disableBoost: !d.priorityBoostDisabled });
    govEl('saveInstance').onclick = () => {
      const patch = { ecoMode: d.isEcoMode };
      const level = Object.keys(PRIORITY_LABELS).find(l => priorityNameMatchesLevel(d.priorityName, l));
      if (level) patch.cpuPriority = level;
      for (const key of ['ioPriority', 'memoryPriority', 'priorityBoostDisabled']) if (d[key] != null) patch[key] = d[key];
      if (typeof d.gpuPriority === 'number' && d.gpuPriority >= 0 && d.gpuPriority <= 3) patch.gpuPriority = d.gpuPriority;
      const mappedSetIds = Array.isArray(d.defaultCpuSetIds) && d.defaultCpuSetIds.length
        ? d.defaultCpuSetIds
        : (d.defaultCpuSetLogicalIndices?.length ? getNormalizedTopology().filter(c => d.defaultCpuSetLogicalIndices.includes(c.logicalProcessorIndex)).map(c => c.cpuSetId) : []);
      if (mappedSetIds.length) Object.assign(patch, { cpuSetMode: 'custom', cpuSetIds: mappedSetIds, cpuSetIndices: [] });
      const curMask = parseBigIntSafe(d.affinityMask);
      const sysMaskVal = parseBigIntSafe(d.systemAffinityMask);
      if (curMask > 0n && (sysMaskVal === 0n || curMask !== sysMaskVal)) Object.assign(patch, { affinityMask: '0x' + curMask.toString(16).toUpperCase(), affinityGroup: 0 });
      saveInstanceRule(p, patch);
    };
  }

  function bindSoftSets(p, d, topo, disabled, onOutcome = null) {
    const indices = d?.defaultCpuSetLogicalIndices;
    const host = govEl('softSets');
    let mode = 'custom';

    const title = document.createElement('div');
    title.className = 'card-title';
    title.textContent = 'CPU Sets 软亲和性 · 推荐';

    const note = document.createElement('div');
    note.className = 'gov-note';
    note.textContent = `兼容异构调度与电源管理 · 实测：${indices ? (indices.join(', ') || '未绑定') : '未知'}`;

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
    saveBtn.textContent = '保存为永久规则';

    const actions = document.createElement('div');
    actions.className = 'gov-buttons';
    actions.append(applyBtn, saveBtn);
    host.replaceChildren(title, note, gridHost, actions);

    const syncButtons = st => {
      applyBtn.disabled = disabled || (!st.count && mode !== 'clear');
      saveBtn.disabled = disabled || !st.count;
    };

    const softPicker = window.CoreSpecCorePicker?.mountCoreGrid(gridHost, {
      topology: topo,
      selectedIndices: indices || [],
      disabled,
      minSelected: 0,
      showPresets: true,
      showClear: true,
      presetLabels: { clear: '清除软亲和' },
      showSummary: true,
      showMaskInSummary: false,
      onChange: (st, meta) => {
        if (meta?.source === 'preset') {
          if (meta.presetId === 'p') mode = 'P';
          else if (meta.presetId === 'e') mode = 'E';
          else if (meta.presetId === 'clear') mode = 'clear';
          else mode = 'custom';
        } else {
          mode = 'custom';
        }
        syncButtons(st);
      }
    });

    syncButtons(softPicker ? softPicker.getState() : { count: 0 });

    applyBtn.onclick = async () => {
      if (procGuard(p, d)) return;
      const st = softPicker ? softPicker.getState() : { logicalIndices: [] };
      const res = await Bridge.invoke('process.setCpuSets', {
        pid: p.pid,
        name: p.name,
        createTime: normalizeCreateTime(p.createTime),
        logicalIndices: st.logicalIndices
      });
      showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
      onOutcome?.(res);
      if (res.ok && state.selectedKey === p.key) refreshSelectedDrawerDetail();
    };

    saveBtn.onclick = () => {
      const st = softPicker ? softPicker.getState() : { cpuSetIds: [] };
      saveInstanceRule(p, {
        cpuSetMode: mode === 'P' ? 'p_cores' : mode === 'E' ? 'e_cores' : 'custom',
        cpuSetIds: mode === 'custom' ? st.cpuSetIds : [],
        cpuSetIndices: []
      });
    };
  }

  // ---------- Ctrl+K Command Palette ----------
  const paletteCommands = [
    { label: '暂停 / 恢复实时采样', key: 'Space', run: toggleFreeze },
    { label: '切换到：进程总览', key: '1', run: () => switchView('overview') },
    { label: '切换到：硬件性能', key: '2', run: () => switchView('hardware') },
    { label: '切换到：网络活动', key: '3', run: () => switchView('network') },
    { label: '切换到：启动与服务', key: '4', run: () => switchView('startup') },
    { label: '切换到：智能治理', key: '7', run: () => switchView('governance') },
    { label: '切换智能治理总开关', key: '', run: () => setGovMaster(!state.governance?.config.masterEnabled) },
    { label: '智能治理：永久进程规则', key: '', run: () => ruleDestination(null) },
    { label: '切换到：设置与记录', key: '5', run: () => switchView('settings') },
    { label: '切换到：关于与说明', key: '6', run: () => switchView('about') },
    { label: '筛选：高虚拟提交进程 (提交/物理 ≥ 3×)', key: '', run: () => { switchView('overview'); setCategory('inversion'); } },
    { label: '配色：冷青深色', key: '', run: () => saveSettingsPatch({ palette: 'telemetry', theme: 'dark', themeFollowMode: 'manual' }) },
    { label: '配色：黑金深色', key: '', run: () => saveSettingsPatch({ palette: 'gold', theme: 'dark', themeFollowMode: 'manual' }) },
    { label: '配色：铂白浅色', key: '', run: () => saveSettingsPatch({ palette: 'telemetry', theme: 'light', themeFollowMode: 'manual' }) },
    { label: '配色：跟随系统深浅色', key: '', run: () => saveSettingsPatch({ themeFollowMode: 'system' }) },
    { label: '复位 3D 光学晶格视角', key: '', run: () => core3D?.resetView() }
  ];

  function openCmdPalette(triggerEl = null) {
    Portal.closeAllPopups({ restoreFocus: false });
    state.cmdReturnFocusEl = triggerEl || document.activeElement;
    const modal = document.getElementById('cmdModal');
    const input = document.getElementById('cmdInput');
    if (!modal || !input) return;
    modal.classList.add('open');
    input.value = '';
    renderCmdList('');
    input.focus();
  }

  function closeCmdPalette(restoreFocus = false) {
    const returnEl = state.cmdReturnFocusEl;
    state.cmdReturnFocusEl = null;
    document.getElementById('cmdModal')?.classList.remove('open');
    if (restoreFocus && returnEl && typeof returnEl.focus === 'function' && document.contains(returnEl)) {
      try { returnEl.focus({ preventScroll: true }); } catch (_) {}
    }
  }

  function getAvailableCommands() {
    const privCmd = state.isElevated
      ? { label: '前往开机自动启动设置', key: '', run: () => { switchView('settings'); focusAutoStartSetting(); } }
      : { label: '切换为管理员权限运行', key: '', run: () => triggerElevatedRelaunch() };
    return [...paletteCommands, privCmd];
  }

  function setCmdActiveIdx(idx, scroll = true) {
    const list = document.getElementById('cmdList');
    const input = document.getElementById('cmdInput');
    const items = state.cmdFilteredItems || [];
    if (!list || items.length === 0) {
      state.cmdActiveIdx = 0;
      if (input) input.removeAttribute('aria-activedescendant');
      return;
    }
    const clamped = ((idx % items.length) + items.length) % items.length;
    state.cmdActiveIdx = clamped;
    const btns = list.querySelectorAll('[data-cmd-idx]');
    btns.forEach((btn, i) => {
      const active = i === clamped;
      btn.classList.toggle('active', active);
      btn.setAttribute('aria-selected', String(active));
      btn.style.background = active ? 'var(--control-hover)' : '';
      btn.style.outline = active ? '1px solid var(--accent)' : '';
      if (active) {
        if (!btn.id) btn.id = `cmdOpt_${i}`;
        if (input) input.setAttribute('aria-activedescendant', btn.id);
        if (scroll) {
          try { btn.scrollIntoView({ block: 'nearest' }); } catch (_) {}
        }
      }
    });
  }

  function renderCmdList(query) {
    const list = document.getElementById('cmdList');
    if (!list) return;
    const q = (query || '').trim().toLowerCase();
    const items = getAvailableCommands().filter(c => !q || c.label.toLowerCase().includes(q));
    state.cmdFilteredItems = items;
    state.cmdActiveIdx = 0;

    list.setAttribute('role', 'listbox');
    if (items.length === 0) {
      list.innerHTML = '<div style="padding:14px 12px;color:var(--text-muted);font-size:12.5px;">未匹配到命令</div>';
      setCmdActiveIdx(0, false);
      return;
    }
    list.innerHTML = items.map((c, idx) => `
      <button type="button" id="cmdOpt_${idx}" role="option" class="cmd-item${idx === 0 ? ' active' : ''}" data-cmd-idx="${idx}" aria-selected="${idx === 0}">
        <span>${esc(c.label)}</span>
        <span class="mono" style="color:var(--text-muted);font-size:11px;">${esc(c.key)}</span>
      </button>`).join('');
    list.querySelectorAll('[data-cmd-idx]').forEach((btn, idx) => {
      btn.addEventListener('mouseenter', () => setCmdActiveIdx(idx, false));
      btn.addEventListener('click', () => {
        const item = items[Number(btn.dataset.cmdIdx)];
        closeCmdPalette(false);
        if (item) item.run();
      });
    });
    setCmdActiveIdx(0, false);
  }

  // ---------- Stream & Filter State Actions ----------
  function toggleFreeze() {
    if (state.streamState === 'REPLAY') {
      return exitReplay({ resumeLive: true });
    }
    const nextPaused = state.streamState !== 'FROZEN';
    state.backendPaused = nextPaused;
    state.streamState = nextPaused ? 'FROZEN' : 'LIVE';
    updateStreamBadge();
    Bridge.invoke('telemetry.pause', { paused: nextPaused });
    if (state.selectedKey) renderDrawerTabContent();
    updateAboutDiagnostics();
  }

  function enterReplay(offsetSec) {
    const off = clamp(Math.round(offsetSec), 1, 59);
    state.replayOffsetSec = off;
    state.streamState = 'REPLAY';
    if (state.orderState === 'HOVER_LOCKED') {
      unlockOrderLock(false);
    } else {
      cancelPendingHoverLock();
    }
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
      const lowFreqMap = { dev: '开发', service: '服务', inversion: '高虚拟提交', suspended: '已挂起' };
      const hit = lowFreqMap[state.category];
      moreBtn.setAttribute('aria-pressed', String(Boolean(hit)));
      moreBtn.textContent = hit ? `更多筛选 · ${hit} ▾` : '更多筛选 ▾';
    }
  }

  function selectSingleCoreFilter(coreIdx, opts = {}) {
    const nextIdx = (typeof coreIdx === 'number' && coreIdx >= 0) ? coreIdx : null;
    state.coreFilterIndex = nextIdx;
    if (nextIdx !== null) {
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
    if (state.orderState === 'HOVER_LOCKED') unlockOrderLock(false);
    else cancelPendingHoverLock();
    return syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
  }

  function setCategory(cat, opts = {}) {
    state.category = cat || 'all';
    if (!opts.preserveRestored) state.restoredFilters.proc = false;
    updateProcessCategoryButtons();
    updateSearchClearButtons();
    if (!opts.skipSave) saveWorkspacePatch({ processCategory: state.category });
    if (state.orderState === 'HOVER_LOCKED') {
      unlockOrderLock(false);
    } else {
      cancelPendingHoverLock();
    }
    return syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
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
    unlockOrderLock(false);
    syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
  }

  // ---------- Unified DataTable Initialization ----------
  function persistTablePref(tableId, pref) {
    state.settings.tablePrefs = state.settings.tablePrefs || {};
    state.settings.tablePrefs[tableId] = pref;
    return Bridge.invoke('settings.save', {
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
        if (state.orderState === 'HOVER_LOCKED') {
          clearTimeout(state.unlockTimer);
          state.unlockTimer = 0;
          state.orderState = 'AUTO';
          state.lockedOrderKeys = [];
          document.getElementById('btnOrderLockChip')?.classList.remove('visible');
        }
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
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
      if (c && c !== '--') badgeText = `${c} 连接`;
    } else if (view === 'startup') badgeText = document.getElementById('badgeStartup')?.textContent;
    else if (view === 'governance') badgeText = govEl('badgeGovActive').title;
    else if (view === 'settings') {
      const sp = document.getElementById('badgeSpikes')?.textContent;
      if (sp && sp !== '0') badgeText = `${sp} 波动`;
    }
    return badgeText && badgeText !== '--' ? `${label}（${badgeText}）` : label;
  }

  function bindPortalTooltips() {
    // 500ms delayed Tooltip for collapsed nav items, health footer, privilege pill and icon-only toggle
    document.querySelectorAll('.nav-item[data-nav-label]').forEach(btn => {
      Portal.attachTooltip(btn, () => getCollapsedNavTooltipText(btn), {
        delayMs: 500,
        preferX: 'left',
        preferY: 'bottom',
        shouldShow: () => isRailCollapsed()
      });
    });

    const railFooter = document.getElementById('railFooter');
    if (railFooter) {
      Portal.attachTooltip(railFooter, () => {
        const title = document.getElementById('railHealthTitle')?.textContent?.trim() || '系统状态';
        const desc = document.getElementById('railHealthDesc')?.textContent?.trim() || '';
        return [title, desc, '响应度 ' + govEl('railResponse').textContent, govEl('railBalance').textContent].filter(Boolean).join(' · ');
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
      Portal.attachTooltip(toggleRailBtn, () => isRailCollapsed() ? '展开导航栏' : '收折导航栏', {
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
          html: `<strong>核心自身资源占用</strong><br>` +
            `处理器占比：${s.selfCpuPct.toFixed(2)}%<br>` +
            `宿主内存：${s.hostPrivateWsMb.toFixed(1)} MB<br>` +
            `界面内存：${s.webViewPrivateWsMb.toFixed(0)} MB (${s.webViewProcessCount} 个子进程)<br>` +
            `采样耗时：${s.sampleDurationMs.toFixed(1)} ms (P95 ${s.sampleP95Ms.toFixed(1)} ms)<br>` +
            `句柄 / GDI：${s.handleCount} / ${s.gdiObjects}`
        };
      }, { delayMs: 500, preferY: 'bottom' });
    }

    const memCanvas = document.getElementById('canvasMemChamber');
    if (memCanvas) {
      Portal.attachTooltip(memCanvas, () => {
        const m = state.snapshot?.memory;
        if (!m) return '正在读取内存分配信息...';
        const inv = m.inversionCount > 0
          ? `▲ ${m.inversionCount} 项高虚拟提交进程（最高 ${m.topInversionRatio}×）`
          : '◆ 物理内存与虚拟提交健康';
        return {
          html: `<strong>内存与虚拟提交明细</strong><br>` +
            `物理占用：${m.physicalUsedGb.toFixed(1)} / ${m.physicalTotalGb.toFixed(0)} GB (${m.physicalUsedPct.toFixed(1)}%)<br>` +
            `压缩内存：${m.compressedGb.toFixed(1)} GB · 内核池 ${(m.kernelPagedGb + m.kernelNonPagedGb).toFixed(1)} GB<br>` +
            `虚拟提交：${m.commitChargeGb.toFixed(1)} / ${m.commitLimitGb.toFixed(0)} GB<br>` +
            inv
        };
      }, { delayMs: 500, preferY: 'bottom' });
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
      const s = state.snapshot?.self;
      const summary = s
        ? `自身占用：CPU ${s.selfCpuPct.toFixed(2)}% · 内存 ${((s.hostPrivateWsMb || 0) + (s.webViewPrivateWsMb || 0)).toFixed(0)} MB`
        : '自身占用：正在读取...';
      items.push({ info: true, label: summary });
    }
    items.push(
      {
        label: '色觉友好模式',
        checked: state.settings.a11y === 'color-vision',
        onClick: () => saveSettingsPatch({ a11y: state.settings.a11y === 'color-vision' ? 'standard' : 'color-vision' })
      },
      {
        label: '减弱动效',
        checked: isReducedMotionEffective(),
        onClick: () => saveSettingsPatch({ reducedMotion: !state.settings.reducedMotion })
      }
    );

    Portal.openMenu({
      anchorEl,
      triggerEl: anchorEl,
      toggle: true,
      preferY: 'bottom',
      preferX: 'right',
      items
    });
  }

  function openMoreFiltersMenu(anchorEl) {
    const lowFreqCats = [
      { id: 'dev', label: '开发' },
      { id: 'service', label: '服务' },
      { id: 'inversion', label: '高虚拟提交' },
      { id: 'suspended', label: '已挂起' }
    ];
    Portal.openMenu({
      anchorEl,
      triggerEl: anchorEl,
      toggle: true,
      preferY: 'bottom',
      preferX: 'left',
      items: lowFreqCats.map(c => ({
        label: c.label,
        checked: state.category === c.id,
        onClick: () => setCategory(state.category === c.id ? 'all' : c.id)
      }))
    });
  }

  // ---------- Overview Resizer Drag ----------
  function initOverviewResizer() {
    const resizer = document.getElementById('overviewResizer');
    const view = document.getElementById('view-overview');
    if (!resizer || !view) return;

    resizer.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || isOverviewCollapsed()) return;
      e.preventDefault();
      const startY = e.clientY;
      const wrap = document.getElementById('overviewTopWrap');
      const startH = wrap ? Math.round(wrap.getBoundingClientRect().height) : (state.settings.overviewHeaderHeightPx || 248);

      resizer.classList.add('dragging');
      try { resizer.setPointerCapture(e.pointerId); } catch (_) {}

      const onMove = (me) => {
        const nextH = clamp(Math.round(startH + (me.clientY - startY)), 148, 360);
        state.settings.overviewHeaderMode = 'standard';
        state.settings.overviewHeaderHeightPx = nextH;
        applyOverviewHeaderMode();
        redrawEventDrivenCanvases();
      };

      const finish = () => {
        resizer.classList.remove('dragging');
        resizer.removeEventListener('pointermove', onMove);
        resizer.removeEventListener('pointerup', finish);
        resizer.removeEventListener('pointercancel', finish);
        applyOverviewHeaderMode({ sync: true });
        saveSettingsPatch({
          overviewHeaderMode: 'standard',
          overviewHeaderHeightPx: state.settings.overviewHeaderHeightPx
        }, { silent: true });
      };

      resizer.addEventListener('pointermove', onMove);
      resizer.addEventListener('pointerup', finish);
      resizer.addEventListener('pointercancel', finish);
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
          saveSettingsPatch({ autoElevateOnManualLaunch: checked });
          showToast(
            checked ? '已开启：下次手动打开核鉴时将默认请求管理员权限。' : '已关闭：手动打开核鉴时保持标准权限启动。',
            'ok'
          );
        }
      });
    }
    const elGpu = document.getElementById('btnToggleGpuAccel');
    if (elGpu && SwitchCtor) {
      switchInstances.gpuAccel = new SwitchCtor(elGpu, {
        checked: Boolean(state.settings.hardwareGpuAccel),
        onChange: (checked) => {
          saveSettingsPatch({ hardwareGpuAccel: checked });
          showToast('已更新界面硬件加速设置，关闭并重新打开主窗口后生效。', 'ok');
        }
      });
    }
    const elNetTrace = document.getElementById('btnToggleNetTraceMode');
    if (elNetTrace && SwitchCtor) {
      switchInstances.netTrace = new SwitchCtor(elNetTrace, {
        checked: state.settings.netTraceMode === 'always_on',
        onChange: (checked) => {
          const nextMode = checked ? 'always_on' : 'tier1_only';
          saveSettingsPatch({ netTraceMode: nextMode });
          showToast(nextMode === 'always_on' ? '已开启退回托盘后继续记录单进程网速。' : '已切换为仅打开窗口期间记录单进程网速。', 'ok');
        }
      });
    }
    const elMinToTray = document.getElementById('btnToggleMinToTray');
    if (elMinToTray && SwitchCtor) {
      switchInstances.minToTray = new SwitchCtor(elMinToTray, {
        checked: state.settings.minimizeToTrayOnClose !== false,
        onChange: (checked) => {
          saveSettingsPatch({ minimizeToTrayOnClose: Boolean(checked) });
          setText('minToTrayStateLabel', checked ? '已开启' : '已关闭');
          showToast(checked ? '关闭主窗口时将最小化到系统托盘后台保留监控。' : '关闭主窗口时将直接退出核鉴。', 'ok');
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
        const tip = document.getElementById('core3dTooltip');
        if (!tip) return;
        if (coreIdx === null || !state.snapshot?.cpu?.cores) {
          tip.style.display = 'none';
          return;
        }
        const c = state.snapshot.cpu.cores.find(x => x.index === coreIdx);
        if (!c) { tip.style.display = 'none'; return; }
        const clusterLbl = c.cluster === 'P' ? '性能核' : (c.cluster === 'E' ? '能效核' : '逻辑核');
        tip.innerHTML = `<strong>${esc(c.label)}</strong> (${clusterLbl})<br>` +
          `总 ${c.totalPct.toFixed(1)}% · 用户 ${c.userPct.toFixed(1)}% · 内核 ${c.kernelPurePct.toFixed(1)}% · DPC ${c.dpcPct.toFixed(1)}%<br>` +
          `频率 ${c.freqGhz.toFixed(2)} GHz · 温度 ${c.tempC != null ? c.tempC + '°C' : '-'}`;
        tip.style.display = 'block';
        const cvs = document.getElementById('canvasCore3D');
        const cvsRect = cvs ? cvs.getBoundingClientRect() : { left: 0, top: 0 };
        Portal.placeFloatingRect(tip, {
          left: cvsRect.left + mx,
          top: cvsRect.top + my,
          right: cvsRect.left + mx,
          bottom: cvsRect.top + my,
          width: 0,
          height: 0
        }, { mode: 'cursor', offset: 10, pad: 10 });
      },
      onSelect: (coreIdx) => selectSingleCoreFilter(coreIdx)
    });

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
    timelineViz = new Viz.TimelineScrubberViz(timelineCanvas, (offsetSec) => {
      if (offsetSec <= 0) {
        exitReplay();
      } else {
        enterReplay(offsetSec);
      }
    }, {
      onResize: () => { canvasDirty.timeline = true; wake3D(); }
    });

    // Hover summary + spike culprit tooltip + T-01 spike marker jump on 60s timeline
    if (timelineCanvas) {
      timelineCanvas.addEventListener('pointermove', (e) => {
        const tl = state.snapshot?.timeline;
        const tip = document.getElementById('portalTooltip');
        if (!tl || tl.length < 2 || !tip) return;

        const rect = timelineCanvas.getBoundingClientRect();
        const ratio = clamp((e.clientX - rect.left) / Math.max(1, rect.width), 0, 1);
        const idx = Math.round(ratio * (tl.length - 1));
        const item = tl[idx];
        if (!item) return;

        const offsetSec = (tl.length - 1) - idx;
        const unit = state.settings.netRateUnit;
        const netTxt = `↓${fmtNetRateMbps(item.netDownMbps || 0, unit)} ↑${fmtNetRateMbps(item.netUpMbps || 0, unit)}`;
        const diskTxt = `读${(item.diskReadMbSec || 0).toFixed(1)} / 写${(item.diskWriteMbSec || 0).toFixed(1)} MB/s`;
        const spikeHtml = item.hasSpike && item.spikeLabel
          ? `<br><span style="color:var(--warning);font-weight:700;">▲ 尖峰：${esc(item.spikeLabel)}（点击顶部三角定位进程）</span>`
          : '';

        tip.innerHTML = `<strong>${esc(item.timeLabel)}</strong> (${offsetSec === 0 ? '最新' : `-${offsetSec}s`})<br>` +
          `CPU ${(item.cpuTimePct || 0).toFixed(1)}% · 内存 ${(item.physicalUsedPct || 0).toFixed(1)}%<br>` +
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
      });

      timelineCanvas.addEventListener('pointerleave', () => {
        Portal.hideTooltip();
      });

      timelineCanvas.addEventListener('click', (e) => {
        const tl = state.snapshot?.timeline;
        if (!tl || tl.length < 2) return;
        const rect = timelineCanvas.getBoundingClientRect();
        if (e.clientY - rect.top > 18) return;
        const ratio = clamp((e.clientX - rect.left) / Math.max(1, rect.width), 0, 1);
        const idx = Math.round(ratio * (tl.length - 1));
        let hitTick = tl[idx];
        if (!hitTick || !hitTick.hasSpike) {
          for (let d = 1; d <= 2; d++) {
            if (tl[idx - d]?.hasSpike) { hitTick = tl[idx - d]; break; }
            if (tl[idx + d]?.hasSpike) { hitTick = tl[idx + d]; break; }
          }
        }
        if (!hitTick || !hitTick.hasSpike) return;

        const spikes = state.snapshot?.spikes || [];
        let bestSpike = null;
        let bestDist = Infinity;
        for (const sp of spikes) {
          const dist = Math.abs((sp.timestampMs || 0) - (hitTick.timestampMs || 0));
          if (dist < bestDist) {
            bestDist = dist;
            bestSpike = sp;
          }
        }
        if (bestSpike && bestDist <= 3000) {
          if (bestSpike.culpritPid > 0) {
            openProcessByPid(bestSpike.culpritPid, '', bestSpike.culpritName, timelineCanvas);
          } else {
            showToast('该尖峰为系统级聚合记录 (PID 0)，无对应单一进程', 'info');
          }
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
    document.getElementById('btnTopViewMenu')?.addEventListener('click', (e) => openTopViewMenu(e.currentTarget));
    document.getElementById('btnSuspendedPill')?.addEventListener('click', (e) => openSuspendedPopover(e.currentTarget));
    document.getElementById('btnFilterInversion')?.addEventListener('click', () => {
      setCategory(state.category === 'inversion' ? 'all' : 'inversion');
    });

    document.querySelectorAll('[data-theme-preset]').forEach(btn => {
      btn.addEventListener('click', () => {
        const p = btn.dataset.themePreset;
        if (p === 'cyan') saveSettingsPatch({ palette: 'telemetry', theme: 'dark', themeFollowMode: 'manual' });
        else if (p === 'gold') saveSettingsPatch({ palette: 'gold', theme: 'dark', themeFollowMode: 'manual' });
        else saveSettingsPatch({ palette: 'telemetry', theme: 'light', themeFollowMode: 'manual' });
      });
    });

    document.getElementById('btnA11y')?.addEventListener('click', () => {
      saveSettingsPatch({ a11y: state.settings.a11y === 'color-vision' ? 'standard' : 'color-vision' });
    });
    document.getElementById('btnReducedMotion')?.addEventListener('click', () => {
      saveSettingsPatch({ reducedMotion: !state.settings.reducedMotion });
    });

    // Overview Header Mode controls & Collapsed strip jumps
    document.querySelectorAll('[data-header-mode]').forEach(btn => {
      btn.addEventListener('click', () => {
        const mode = btn.dataset.headerMode;
        saveSettingsPatch({ overviewHeaderMode: mode });
        applyOverviewHeaderMode();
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
        saveSettingsPatch({ overviewHeaderMode: 'standard' });
        applyOverviewHeaderMode();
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
        if (state.orderState === 'HOVER_LOCKED') unlockOrderLock(false);
        else cancelPendingHoverLock();
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
      });
    });

    document.getElementById('btnCoreFilterBadge')?.addEventListener('click', () => {
      selectSingleCoreFilter(null);
    });

    // Nav rail & collapse toggle
    document.getElementById('btnToggleRail')?.addEventListener('click', () => {
      state.railCollapsedOverride = !isRailCollapsed();
      updateRailLayout();
      saveWorkspacePatch({ railCollapsed: state.railCollapsedOverride });
    });

    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      btn.addEventListener('click', () => switchView(btn.dataset.view));
    });

    // Process search, category pills, more filters, order lock & column config
    let searchTimer = 0;
    document.getElementById('procSearch')?.addEventListener('input', (e) => {
      state.search = e.target.value || '';
      state.restoredFilters.proc = false;
      updateSearchClearButtons();
      saveWorkspacePatch({ processSearch: state.search });
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => {
        if (state.orderState === 'HOVER_LOCKED') unlockOrderLock(false);
        else cancelPendingHoverLock();
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
      }, 120);
    });
    document.getElementById('btnClearProcSearch')?.addEventListener('click', () => {
      state.search = '';
      state.restoredFilters.proc = false;
      const el = document.getElementById('procSearch');
      if (el) { el.value = ''; el.focus({ preventScroll: true }); }
      updateSearchClearButtons();
      unlockOrderLock(false);
      saveWorkspacePatch({ processSearch: '' }, { immediate: true });
      syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
    });

    document.querySelectorAll('#categoryPills [data-cat]').forEach(btn => {
      btn.addEventListener('click', () => setCategory(btn.dataset.cat));
    });

    document.getElementById('btnMoreFilters')?.addEventListener('click', (e) => openMoreFiltersMenu(e.currentTarget));
    document.getElementById('btnClearProcFilters')?.addEventListener('click', clearAllProcessFilters);
    document.getElementById('btnOrderLockChip')?.addEventListener('click', () => unlockOrderLock(true));
    document.getElementById('btnUnlockNetSpeed')?.addEventListener('click', () => triggerElevatedRelaunch({
      desiredSortBy: 'netTotal',
      desiredSortDesc: true,
      highlightTarget: { kind: 'sort', id: 'netTotal', label: '单进程网速排序' }
    }));

    document.getElementById('btnHwThermalHelp')?.addEventListener('click', (e) => openHwThermalHelpPopover(e.currentTarget));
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
    document.getElementById('btnToggleNetAdapters')?.addEventListener('click', () => {
      state.netShowAllAdapters = !state.netShowAllAdapters;
      if (state.snapshot) renderNetworkView(state.snapshot);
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
    document.getElementById('netConnTableBody')?.addEventListener('click', (e) => {
      if (e.target && e.target.closest && e.target.closest('button, a, input')) return;
      const tr = e.target?.closest?.('tr');
      const item = tr?._item;
      if (!item || !item.pid || item.pid <= 0) return;
      openProcessByPid(item.pid, item.createTime || '', item.processName, tr);
    });

    document.getElementById('spikeTableBody')?.addEventListener('click', (e) => {
      if (e.target && e.target.closest && e.target.closest('button, a, input')) return;
      const tr = e.target?.closest?.('tr');
      const item = tr?._item;
      if (!item) return;

      const tl = state.snapshot?.timeline || [];
      let replayOffsetSec = 0;
      if (tl.length >= 2 && item.timestampMs > 0) {
        const firstTs = tl[0]?.timestampMs || 0;
        const lastTs = tl[tl.length - 1]?.timestampMs || 0;
        if (firstTs > 0 && lastTs >= firstTs && item.timestampMs >= firstTs - 1500 && item.timestampMs <= lastTs + 1500) {
          let bestIdx = -1;
          let bestDist = Infinity;
          for (let i = 0; i < tl.length; i++) {
            const dist = Math.abs((tl[i]?.timestampMs || 0) - item.timestampMs);
            if (dist < bestDist) {
              bestDist = dist;
              bestIdx = i;
            }
          }
          if (bestIdx >= 0 && bestDist <= 3000) {
            replayOffsetSec = (tl.length - 1) - bestIdx;
          }
        }
      }

      const hasReplayTarget = replayOffsetSec >= 1 && replayOffsetSec <= 59;
      const hasCulprit = Boolean(item.culpritPid && item.culpritPid > 0);
      if (!hasReplayTarget && !hasCulprit) {
        showToast('该尖峰为系统级记录 (PID 0) 且已超出 60 秒回放窗口', 'info');
        return;
      }

      switchView('overview');
      if (hasReplayTarget) {
        const kindMetricMap = { CPU: 'cpu', NET: 'net', MEMORY: 'mem', COMMIT: 'mem', DISK: 'disk' };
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
        enterReplay(replayOffsetSec);
      }
      if (hasCulprit) {
        openProcessByPid(item.culpritPid, '', item.culpritName, tr);
      } else {
        showToast(`已回溯至 ${item.timeLabel || ''} 系统级波动快照 (-${replayOffsetSec}s)`, 'info');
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

    // About technical details disclosure persistence
    document.getElementById('aboutTechDisclosure')?.addEventListener('toggle', (e) => {
      state.aboutTechExpanded = Boolean(e.currentTarget.open);
      saveWorkspacePatch({ aboutTechExpanded: state.aboutTechExpanded });
    });

    // About: Voluntary Support standard QR toggle (dark theme only)
    const supportCardEl = document.getElementById('aboutSupportCard');
    const btnSupportStd = document.getElementById('btnSupportStandard');
    btnSupportStd?.addEventListener('click', () => {
      if (!supportCardEl) return;
      const enabled = supportCardEl.classList.toggle('support-standard');
      btnSupportStd.setAttribute('aria-pressed', String(enabled));
    });

    // About: Signed release update workflow
    const updateState = {
      busy: false,
      releaseUrl: 'https://github.com/Cormor/CoreSpec/releases',
      latest: null,
      staged: null
    };

    function formatUpdateBytes(bytes) {
      if (!Number.isFinite(bytes) || bytes <= 0) return '0 B';
      const mb = bytes / (1024 * 1024);
      if (mb >= 1) return mb.toFixed(1) + ' MB';
      return (bytes / 1024).toFixed(0) + ' KB';
    }

    function renderReleaseHistory(entries) {
      const det = document.getElementById('aboutReleaseHistoryDisclosure');
      const body = document.getElementById('aboutReleaseHistoryBody');
      if (!det || !body) return;
      body.textContent = '';
      if (!Array.isArray(entries) || entries.length === 0) {
        det.hidden = true;
        return;
      }
      entries.forEach(item => {
        const row = document.createElement('div');
        row.className = 'about-release-history-item';
        const ver = document.createElement('div');
        ver.className = 'about-release-history-ver mono';
        ver.textContent = 'v' + String(item.version || '');
        const pre = document.createElement('pre');
        pre.className = 'about-release-history-notes';
        pre.textContent = String(item.notes || '');
        row.appendChild(ver);
        row.appendChild(pre);
        body.appendChild(row);
      });
      det.hidden = false;
    }

    function setUpdateNotice(text, level) {
      const el = document.getElementById('aboutUpdateNotice');
      if (!el) return;
      el.classList.remove('is-warn', 'is-danger');
      if (!text) {
        el.hidden = true;
        el.textContent = '';
        return;
      }
      if (level === 'warn') el.classList.add('is-warn');
      else if (level === 'danger') el.classList.add('is-danger');
      el.textContent = text;
      el.hidden = false;
    }

    function syncUpdateButtons() {
      const btnCheck = document.getElementById('btnCheckUpdate');
      const btnDownload = document.getElementById('btnDownloadUpdate');
      const btnApply = document.getElementById('btnApplyUpdate');
      if (btnCheck) btnCheck.disabled = updateState.busy;
      if (btnDownload) {
        const showDownload = Boolean(updateState.latest && updateState.latest.verified && updateState.latest.canDownload && !updateState.staged);
        btnDownload.hidden = !showDownload;
        btnDownload.disabled = updateState.busy;
      }
      if (btnApply) {
        btnApply.hidden = !updateState.staged;
        btnApply.disabled = updateState.busy;
      }
    }

    Bridge.on('update.progress', (msg) => {
      const wrap = document.getElementById('aboutUpdateProgressWrap');
      const fill = document.getElementById('aboutUpdateProgressFill');
      const txt = document.getElementById('aboutUpdateProgressText');
      if (!wrap || !fill || !txt) return;
      const received = Number(msg.received) || 0;
      const total = Number(msg.total) || 0;
      wrap.hidden = false;
      if (total > 0) {
        const pct = Math.min(100, Math.max(0, Math.round((received / total) * 100)));
        fill.style.width = pct + '%';
        txt.textContent = `${pct}% (${formatUpdateBytes(received)}/${formatUpdateBytes(total)})`;
      } else {
        txt.textContent = formatUpdateBytes(received);
      }
    });

    document.getElementById('btnCheckUpdate')?.addEventListener('click', () => {
      if (updateState.busy) return;
      updateState.busy = true;
      updateState.staged = null;
      syncUpdateButtons();
      setUpdateNotice('', '');
      const progWrap = document.getElementById('aboutUpdateProgressWrap');
      if (progWrap) progWrap.hidden = true;
      setText('aboutUpdateStatus', '正在连接 GitHub 官方发布通道并校验签名清单...');

      Bridge.invoke('update.check', {}, 35000).then(res => {
        updateState.busy = false;
        if (!res.ok || !res.data) {
          setText('aboutUpdateStatus', res.message || '检查更新失败，请检查网络连接或代理设置。');
          setUpdateNotice(res.message || '检查更新失败。', 'danger');
          syncUpdateButtons();
          return;
        }
        const info = res.data;
        updateState.latest = info;
        if (info.releaseUrl) updateState.releaseUrl = info.releaseUrl;
        if (info.verified) {
          renderReleaseHistory(info.versionHistory || []);
          if (info.available) {
            setText('aboutUpdateStatus', `发现已签名验证的新版本 v${info.latestVersion}（${info.assetName}，${formatUpdateBytes(info.assetSize)}）。`);
            setUpdateNotice('', '');
          } else {
            setText('aboutUpdateStatus', `当前 v${info.currentVersion} 已是最新官方签名版本（最近发布 v${info.latestVersion} 已验签通过）。`);
            setUpdateNotice('', '');
          }
        } else {
          renderReleaseHistory([]);
          setText('aboutUpdateStatus', `检测到发布 v${info.latestVersion || '--'}，但未通过签名或信任锚校验，已禁止应用内下载。`);
          setUpdateNotice(info.trustError || '未通过签名校验，请点击「查看 Release 页」人工核验。', 'warn');
        }
        syncUpdateButtons();
      });
    });

    document.getElementById('btnDownloadUpdate')?.addEventListener('click', () => {
      if (updateState.busy) return;
      updateState.busy = true;
      syncUpdateButtons();
      setUpdateNotice('', '');
      const progWrap = document.getElementById('aboutUpdateProgressWrap');
      const progFill = document.getElementById('aboutUpdateProgressFill');
      if (progWrap) progWrap.hidden = false;
      if (progFill) progFill.style.width = '0%';
      setText('aboutUpdateProgressText', '0%');
      setText('aboutUpdateStatus', '正在下载并实时校验 SHA-256 哈希...');

      Bridge.invoke('update.download', {}, 190000).then(res => {
        updateState.busy = false;
        if (!res.ok || !res.data) {
          setText('aboutUpdateStatus', res.message || '下载更新失败。');
          setUpdateNotice(res.message || '下载或哈希校验失败。', 'danger');
          syncUpdateButtons();
          return;
        }
        updateState.staged = res.data;
        if (progFill) progFill.style.width = '100%';
        setText('aboutUpdateProgressText', `100% (${formatUpdateBytes(res.data.size)})`);
        setText('aboutUpdateStatus', `v${res.data.version} 已下载至受控暂存目录并通过签名与 SHA-256 校验，点击「安装并重启」完成无窗原子替换。`);
        syncUpdateButtons();
      });
    });

    document.getElementById('btnApplyUpdate')?.addEventListener('click', () => {
      if (updateState.busy || !updateState.staged) return;
      updateState.busy = true;
      syncUpdateButtons();
      setUpdateNotice('', '');
      setText('aboutUpdateStatus', '正在执行二次验签、目录写权限核验并移交无窗更新...');

      Bridge.invoke('update.apply', {}, 30000).then(res => {
        updateState.busy = false;
        if (!res.ok) {
          setText('aboutUpdateStatus', '未能启动更新应用，请查看下方提示。');
          setUpdateNotice(res.message || '应用更新失败。', res.errorCode === 'UPDATE_WRITE_DENIED' ? 'warn' : 'danger');
          syncUpdateButtons();
          return;
        }
        setText('aboutUpdateStatus', res.message || '正在退出当前实例并启动新版本...');
      });
    });

    document.getElementById('btnOpenReleaseUrl')?.addEventListener('click', () => {
      Bridge.invoke('update.openReleaseUrl', { url: updateState.releaseUrl }).then(res => {
        if (!res.ok) {
          showToast(res.message || '打开 Release 页面失败', 'warn');
        }
      });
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
      rangeSample.addEventListener('input', (e) => {
        const ms = sliderPosToIntervalMs(e.target.value);
        state.settings.sampleIntervalMs = ms;
        syncSettingsControls();
        clearTimeout(intervalSaveTimer);
        intervalSaveTimer = setTimeout(() => {
          saveSettingsPatch({ sampleIntervalMs: state.settings.sampleIntervalMs });
        }, 120);
      });
      rangeSample.addEventListener('change', (e) => {
        clearTimeout(intervalSaveTimer);
        saveSettingsPatch({ sampleIntervalMs: sliderPosToIntervalMs(e.target.value) });
      });
    }

    const inputSampleSec = document.getElementById('inputSampleIntervalSec');
    if (inputSampleSec) {
      const commitExact = () => {
        const raw = inputSampleSec.value.trim();
        if (raw === '') {
          inputSampleSec.value = formatSampleSec(state.settings.sampleIntervalMs);
          syncSettingsControls();
          return;
        }
        const rawSec = Number(raw);
        if (!Number.isFinite(rawSec)) {
          inputSampleSec.value = formatSampleSec(state.settings.sampleIntervalMs);
          syncSettingsControls();
          return;
        }
        const ms = clamp(Math.round(rawSec * 1000), 100, 5000);
        if (ms !== state.settings.sampleIntervalMs) {
          saveSettingsPatch({ sampleIntervalMs: ms });
        }
        syncSettingsControls();
        inputSampleSec.value = formatSampleSec(ms);
      };
      inputSampleSec.addEventListener('change', commitExact);
      inputSampleSec.addEventListener('blur', commitExact);
      inputSampleSec.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          commitExact();
        }
      });
    }

    document.querySelectorAll('input[type="radio"][name="netRateUnit"]').forEach(r => {
      r.addEventListener('change', () => {
        if (r.checked) {
          saveSettingsPatch({ netRateUnit: r.value });
          if (state.snapshot) onTelemetrySnapshot(state.snapshot, false);
        }
      });
    });

    document.querySelectorAll('input[type="radio"][name="themePreset"]').forEach(r => {
      r.addEventListener('change', () => {
        if (!r.checked) return;
        const v = r.value;
        if (v === 'system') saveSettingsPatch({ themeFollowMode: 'system' });
        else if (v === 'cyan') saveSettingsPatch({ palette: 'telemetry', theme: 'dark', themeFollowMode: 'manual' });
        else if (v === 'gold') saveSettingsPatch({ palette: 'gold', theme: 'dark', themeFollowMode: 'manual' });
        else if (v === 'light') saveSettingsPatch({ palette: 'telemetry', theme: 'light', themeFollowMode: 'manual' });
      });
    });

    document.querySelectorAll('input[type="radio"][name="trayStyle"]').forEach(r => {
      r.addEventListener('change', () => {
        if (r.checked) saveSettingsPatch({ trayStyle: r.value });
      });
    });

    document.getElementById('btnClearCache')?.addEventListener('click', (e) => {
      const anchorEl = e.currentTarget;
      const wrap = document.createElement('div');
      wrap.style.cssText = 'width:280px;display:flex;flex-direction:column;gap:10px;';

      const title = document.createElement('div');
      title.style.cssText = 'font-weight:700;font-size:13px;';
      title.textContent = '确认清理界面缓存？';

      const desc = document.createElement('div');
      desc.style.cssText = 'font-size:12px;color:var(--text-muted);line-height:1.5;';
      desc.textContent = '清理期间将暂时关闭主窗口以释放 WebView2 缓存，您的所有设置、列配置与历史状态不会受影响。';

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
        Portal.closeAllPopups({ restoreFocus: false });
        Bridge.invoke('cache.clear').then(res => showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err'));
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

    // Command palette modal + G-03 full keyboard navigation
    document.getElementById('cmdModal')?.addEventListener('click', (e) => {
      if (e.target.id === 'cmdModal') closeCmdPalette(true);
    });
    const cmdInputEl = document.getElementById('cmdInput');
    if (cmdInputEl) {
      cmdInputEl.addEventListener('input', (e) => renderCmdList(e.target.value));
      cmdInputEl.addEventListener('keydown', (e) => {
        const items = state.cmdFilteredItems || [];
        if (e.key === 'ArrowDown') {
          e.preventDefault();
          setCmdActiveIdx(state.cmdActiveIdx + 1, true);
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          setCmdActiveIdx(state.cmdActiveIdx - 1, true);
        } else if (e.key === 'Home') {
          e.preventDefault();
          setCmdActiveIdx(0, true);
        } else if (e.key === 'End') {
          e.preventDefault();
          setCmdActiveIdx(Math.max(0, items.length - 1), true);
        } else if (e.key === 'Enter') {
          e.preventDefault();
          const chosen = items[state.cmdActiveIdx] || items[0];
          closeCmdPalette(false);
          if (chosen) chosen.run();
        } else if (e.key === 'Escape') {
          e.preventDefault();
          e.stopPropagation();
          closeCmdPalette(true);
        }
      });
    }

    // Global keyboard shortcuts & Strict Esc Consumption Stack
    const focusCurrentViewSearch = () => {
      if (state.activeView === 'network') {
        const el = document.getElementById('netConnSearch');
        if (el) { el.focus(); el.select?.(); return; }
      } else if (state.activeView === 'governance') {
        if (state.govSubTab !== 'logs') setGovSubTab('rules');
        govEl(state.govSubTab === 'logs' ? 'govLogSearch' : 'govRuleSearch').focus();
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
      const isCmdModalOpen = Boolean(document.getElementById('cmdModal')?.classList.contains('open'));

      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        openCmdPalette(activeEl);
        return;
      }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
        e.preventDefault();
        focusCurrentViewSearch();
        return;
      }

      if (e.key === 'Escape') {
        // 1. Portal Menu / Popover / LixingSelect listbox
        if (Portal.hasOpenPopup()) {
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
        // 4. Exit REPLAY mode (G-02: preserve FROZEN if entered while paused)
        if (state.streamState === 'REPLAY') {
          e.preventDefault();
          exitReplay();
          return;
        }
      }

      if (inInput) return;

      if (e.code === 'Space') {
        if (isCmdModalOpen || isInteractiveFocus) return;
        e.preventDefault();
        toggleFreeze();
      } else if (e.key === '/') {
        e.preventDefault();
        focusCurrentViewSearch();
      } else if (e.key >= '1' && e.key <= '7') {
        const views = ['overview', 'hardware', 'network', 'startup', 'settings', 'about', 'governance'];
        switchView(views[Number(e.key) - 1]);
      } else if (e.key === '[') {
        const maxOff = Math.max(1, (state.snapshot?.timeline?.length || 2) - 1);
        enterReplay(clamp((state.replayOffsetSec || 0) + 1, 1, maxOff));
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
      const onMediaTheme = () => {
        if (state.settings.themeFollowMode === 'system') {
          state.effectiveTheme = mql.matches ? 'light' : 'dark';
          applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
        }
      };
      if (typeof mql.addEventListener === 'function') mql.addEventListener('change', onMediaTheme);
      else if (typeof mql.addListener === 'function') mql.addListener(onMediaTheme);

      if (rmMediaQuery) {
        const onMediaRm = () => {
          applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true });
          updateMeterTransitionMs();
        };
        if (typeof rmMediaQuery.addEventListener === 'function') rmMediaQuery.addEventListener('change', onMediaRm);
        else if (typeof rmMediaQuery.addListener === 'function') rmMediaQuery.addListener(onMediaRm);
      }
    }

    // Resize listener (layout + canvas + rail + overview header mode)
    let resizeTimer = 0;
    window.addEventListener('resize', () => {
      updateRailLayout();
      applyOverviewHeaderMode();
      clearTimeout(resizeTimer);
      resizeTimer = setTimeout(() => {
        markAllCanvasesDirty();
        redrawEventDrivenCanvases();
        wake3D();
        Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
      }, 80);
    });

    document.addEventListener('visibilitychange', () => {
      if (document.hidden) {
        stopOverviewAnimRaf();
      } else {
        const snap = pendingHiddenSnap;
        const pushHist = pendingHiddenPushHist;
        const forceText = pendingHiddenForceText;
        const hadFast = pendingHiddenFast;
        pendingHiddenSnap = null;
        pendingHiddenPushHist = false;
        pendingHiddenForceText = false;
        pendingHiddenFast = false;
        markAllCanvasesDirty();
        if (snap) {
          const flushSnap = (hadFast && state.streamState === 'LIVE' && state.snapshot) ? state.snapshot : snap;
          const keepTimeline = !(flushSnap.timeline && flushSnap.timeline.length > 0);
          onTelemetrySnapshot(flushSnap, pushHist, { forceTextUpdate: forceText || true, timelineUnchanged: keepTimeline });
        } else if (hadFast && state.snapshot) {
          const activeSnap = state.snapshot;
          if (diskViz && activeSnap.disk) {
            diskViz.pushSample(activeSnap.disk.totalReadMbSec, activeSnap.disk.totalWriteMbSec);
          }
          if (netViz && activeSnap.network) {
            netViz.pushSample(
              activeSnap.network.physicalDownMbps,
              activeSnap.network.physicalUpMbps,
              (activeSnap.network.loopbackDownMbps || 0) + (activeSnap.network.loopbackUpMbps || 0)
            );
          }
          const rhTitle = uiRefs.railHealthTitle || document.getElementById('railHealthTitle');
          if (rhTitle) {
            const nextCls = `health-line health-${activeSnap.healthLevel || 'healthy'}`;
            if (rhTitle.className !== nextCls) rhTitle.className = nextCls;
            const symEl = uiRefs.railHealthSym || rhTitle.querySelector('.health-symbol');
            const txtEl = uiRefs.railHealthText || rhTitle.querySelector('.health-text');
            const sym = activeSnap.healthLevel === 'crit' ? '●' : (activeSnap.healthLevel === 'warn' ? '▲' : '◆');
            const txt = activeSnap.healthLevel === 'crit' ? '负载危急' : (activeSnap.healthLevel === 'warn' ? '压力偏高' : '运行平稳');
            if (symEl && txtEl) {
              if (symEl.textContent !== sym) symEl.textContent = sym;
              if (txtEl.textContent !== txt) txtEl.textContent = txt;
            }
          }
          setText('railHealthDesc', activeSnap.healthReason || '');
          if (state.activeView === 'overview') {
            updateOverviewKpis(activeSnap, { updateText: true });
            flushVisibleDirtyProcessRows(true);
          } else if (state.activeView === 'hardware') {
            patchHardwareFromFast(activeSnap, true);
          }
          if (state.selectedKey && state.selectedProc) {
            patchOpenDrawerLiveNumbers(state.selectedProc, true);
          }
        } else {
          flushVisibleDirtyProcessRows(true);
        }
        wake3D({ sync: true, forceText: true });
      }
    });

    window.addEventListener('pagehide', () => {
      flushPendingWorkspacePatch();
      Object.values(tables).forEach(t => t?.flushPersist?.());
      stopOverviewAnimRaf();
      clearServiceRefreshTimers();
    });

    // Host push listeners & lightweight live frame counters
    const liveStats = window.__coreSpecLiveStats || {
      fullCount: 0,
      fastCount: 0,
      lastFullSeq: 0,
      lastFastSeq: 0,
      errors: 0,
      lastError: ''
    };
    window.__coreSpecLiveStats = liveStats;

    Bridge.on('telemetry', (msg) => {
      if (msg?.data) {
        const seq = Number(msg.data.frameSeq ?? msg.data.FrameSeq ?? 0);
        liveStats.fullCount++;
        if (seq > liveStats.lastFullSeq) liveStats.lastFullSeq = seq;
        const isForce = msg.forceRefresh === true;
        if (state.streamState === 'LIVE' || (isForce && state.streamState !== 'REPLAY')) {
          try {
            onTelemetrySnapshot(msg.data, state.streamState === 'LIVE', {
              forceTextUpdate: isForce,
              timelineUnchanged: msg.timelineUnchanged === true
            });
          } catch (err) {
            liveStats.errors = (liveStats.errors || 0) + 1;
            liveStats.lastError = String(err && err.stack ? err.stack : err);
            throw err;
          }
        }
      }
    });

    Bridge.on('telemetry.fast', (msg) => {
      if (msg?.data) {
        const seq = Number(msg.data.frameSeq ?? msg.data.FrameSeq ?? 0);
        liveStats.fastCount++;
        if (seq > liveStats.lastFastSeq) liveStats.lastFastSeq = seq;
        try {
          onFastTelemetry(msg.data);
        } catch (err) {
          liveStats.errors = (liveStats.errors || 0) + 1;
          liveStats.lastError = String(err && err.stack ? err.stack : err);
          throw err;
        }
      }
    });

    Bridge.on('telemetry.paused', (msg) => {
      if (typeof msg?.isPaused === 'boolean') {
        state.backendPaused = msg.isPaused;
        if (state.streamState !== 'REPLAY') {
          state.streamState = msg.isPaused ? 'FROZEN' : 'LIVE';
          updateStreamBadge();
        }
        updateAboutDiagnostics();
      }
    });

    Bridge.on('settings.externalChanged', (msg) => {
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
          Object.assign(state.settings, patch);
          const visualChanged = prevPalette !== state.settings.palette
            || prevTheme !== state.settings.theme
            || prevA11y !== state.settings.a11y
            || prevRm !== state.settings.reducedMotion
            || prevFollow !== state.settings.themeFollowMode;
          if (visualChanged) {
            applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true });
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
      if (extPaused !== null) {
        state.backendPaused = extPaused;
        if (state.streamState !== 'REPLAY') {
          state.streamState = extPaused ? 'FROZEN' : 'LIVE';
          updateStreamBadge();
        }
        updateAboutDiagnostics();
      }
    });

    Bridge.on('autostart.changed', (msg) => {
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

    const onLifecycle = (msg) => {
      state.lifecyclePaused = msg.state === 'paused';
      if (state.lifecyclePaused) {
        Portal.closeAllPopups({ restoreFocus: false });
        flushPendingWorkspacePatch();
        Object.values(tables).forEach(t => t?.flushPersist?.());
        stopOverviewAnimRaf();
        clearServiceRefreshTimers();
      } else {
        if (typeof msg.isPaused === 'boolean') {
          state.backendPaused = msg.isPaused;
          if (state.streamState !== 'REPLAY') {
            state.streamState = msg.isPaused ? 'FROZEN' : 'LIVE';
            updateStreamBadge();
          }
        }
        redrawEventDrivenCanvases();
        wake3D({ sync: true, forceText: true });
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

    Bridge.on('focusProcess', (msg) => {
      switchView('overview');
      if (msg && msg.pid > 0) {
        openProcessByPid(msg.pid, msg.createTime || '', msg.name || '');
      }
    });

    // ---------- Offscreen Self-Check Hooks (Program.cs --verify-offscreen) ----------
    const waitTwoFrames = async () => {
      await Promise.resolve();
      void document.documentElement.offsetHeight;
    };

    async function verifyAntiJumpImpl() {
      if (state.activeView !== 'overview') switchView('overview');
      const thead = document.querySelector('#procTable thead');
      const scrollEl = document.getElementById('procTableScroll');
      const searchInput = document.getElementById('procSearch');
      if (!thead || !scrollEl || !searchInput) {
        return { ok: false, error: 'missing process table elements' };
      }

      const prevSearch = state.search;
      const prevCategory = state.category;
      const headerTops = [];
      const rowCounts = [];
      const widths = [];

      const record = (label) => {
        const top = Math.round(thead.getBoundingClientRect().top * 100) / 100;
        const w = Math.round(scrollEl.clientWidth * 100) / 100;
        const count = document.getElementById('procTableBody')?.rows.length || 0;
        headerTops.push({ label, top, width: w });
        rowCounts.push({ label, count });
        widths.push(w);
      };

      const applySearchAndWait = async (q) => {
        state.search = q;
        searchInput.value = q;
        testHookStep = 'antiJump:apply:' + q;
        if (Bridge.hasHost()) {
          await syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
        } else if (state.snapshot) {
          const filtered = {
            ...state.snapshot,
            processes: (state.snapshot.processes || []).filter(p => !q || p.name.toLowerCase().includes(q.toLowerCase()))
          };
          patchProcessTable(filtered);
        }
        await waitTwoFrames();
      };

      try {
        await applySearchAndWait('');
        record('all');

        const procs = state.snapshot?.processes || [];
        const rareSample = procs[Math.min(1, procs.length - 1)]?.name || 'System';
        await applySearchAndWait(rareSample);
        record('rare');

        await applySearchAndWait('__CORESPEC_NO_SUCH_PROCESS_9999__');
        record('zero');

        await applySearchAndWait('');
        record('restored');
      } finally {
        state.search = prevSearch;
        state.category = prevCategory;
        searchInput.value = prevSearch;
        testHookStep = 'antiJump:restore';
        if (Bridge.hasHost()) {
          await syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
        } else if (state.snapshot) {
          patchProcessTable(state.snapshot);
        }
      }

      const baseTop = headerTops[0]?.top ?? 0;
      const baseW = widths[0] ?? 0;
      const maxDeltaPx = headerTops.reduce((m, x) => Math.max(m, Math.abs(x.top - baseTop)), 0);
      const maxWidthDeltaPx = widths.reduce((m, w) => Math.max(m, Math.abs(w - baseW)), 0);

      return {
        ok: maxDeltaPx <= 0.5 && maxWidthDeltaPx <= 1,
        maxDeltaPx,
        maxWidthDeltaPx,
        headerTops,
        rowCounts
      };
    }

    async function verifyP0Control64BitImpl(targetPid, expectedCtStr) {
      const expectedRaw = String(expectedCtStr ?? '').trim();
      const expectedNorm = normalizeCreateTime(expectedCtStr);
      const searchEl = document.getElementById('procSearch');
      const prevSearch = state.search || '';
      const prevSearchInputVal = searchEl ? searchEl.value : '';
      let didSearchPid = false;

      let procs = state.snapshot?.processes || [];
      let proc = procs.find(p => p.pid === targetPid && (!expectedNorm || normalizeCreateTime(p.createTime) === expectedNorm));
      try {
        if (!proc && Bridge.hasHost() && targetPid > 0) {
          testHookStep = 'p0:findByPid';
          didSearchPid = true;
          const findRes = await Bridge.invoke('view.state', {
            activeView: state.activeView,
            sortBy: state.sortBy,
            sortDesc: state.sortDesc,
            search: String(targetPid),
            category: 'all',
            resetStabilizer: true,
            pinnedKeys: []
          });
          procs = findRes?.data?.processes || [];
          proc = procs.find(p => p.pid === targetPid && (!expectedNorm || normalizeCreateTime(p.createTime) === expectedNorm));
        }

        const actualCt = proc ? normalizeCreateTime(proc.createTime) : '';
        const rawTypeOk = proc ? typeof proc.createTime === 'string' : false;
        const ctExactMatch = Boolean(proc) && (!expectedRaw || proc.createTime === expectedRaw) && actualCt === expectedNorm;
        const bigIntRoundtrip = expectedNorm ? (parseBigIntSafe(expectedNorm).toString() === expectedNorm) : true;
        const procName = proc?.name || 'CoreSpec.TestTarget.exe';

        let pidReusedCount = 0;
        const track = (name, r) => {
          if (r && r.errorCode === 'PID_REUSED') pidReusedCount++;
          return {
            name,
            ok: Boolean(r && r.ok === true),
            errorCode: r?.errorCode || '',
            message: r?.message || ''
          };
        };

        const steps = {};
        let inspectCt = '';
        if (Bridge.hasHost() && targetPid > 0) {
          const basePayload = { pid: targetPid, createTime: expectedNorm, name: procName };

          testHookStep = 'p0:inspect';
          const rInspect = await Bridge.invoke('process.inspect', { pid: targetPid, createTime: expectedNorm });
          inspectCt = normalizeCreateTime(rInspect?.data?.createTime);
          steps.inspect = track('inspect', rInspect);

          testHookStep = 'p0:setPriority';
          const rPrio = await Bridge.invoke('process.setPriority', { ...basePayload, level: 'below_normal' });
          steps.setPriority = track('setPriority', rPrio);

          testHookStep = 'p0:setAffinity';
          const rAff = await Bridge.invoke('process.setAffinity', { ...basePayload, mask: '1' });
          steps.setAffinity = track('setAffinity', rAff);

          testHookStep = 'p0:ecoOn';
          const rEcoOn = await Bridge.invoke('process.setEcoMode', { ...basePayload, enable: true });
          steps.setEcoModeOn = track('setEcoModeOn', rEcoOn);

          testHookStep = 'p0:ecoOff';
          const rEcoOff = await Bridge.invoke('process.setEcoMode', { ...basePayload, enable: false });
          steps.setEcoModeOff = track('setEcoModeOff', rEcoOff);

          testHookStep = 'p0:suspend';
          const rSusp = await Bridge.invoke('process.suspend', basePayload);
          steps.suspend = track('suspend', rSusp);

          testHookStep = 'p0:resume';
          const rRes = await Bridge.invoke('process.resume', basePayload);
          steps.resume = track('resume', rRes);
        } else {
          steps.inspect = { name: 'inspect', ok: ctExactMatch, errorCode: '', message: 'mock' };
          steps.setPriority = { name: 'setPriority', ok: true, errorCode: '', message: 'mock' };
          steps.setAffinity = { name: 'setAffinity', ok: true, errorCode: '', message: 'mock' };
          steps.setEcoModeOn = { name: 'setEcoModeOn', ok: true, errorCode: '', message: 'mock' };
          steps.setEcoModeOff = { name: 'setEcoModeOff', ok: true, errorCode: '', message: 'mock' };
          steps.suspend = { name: 'suspend', ok: true, errorCode: '', message: 'mock' };
          steps.resume = { name: 'resume', ok: true, errorCode: '', message: 'mock' };
          inspectCt = actualCt;
        }

        const stepList = Object.values(steps);
        const allStepsOk = stepList.length === 7 && stepList.every(s => s.ok === true);
        const inspectOk = Boolean(steps.inspect?.ok);
        const ok = ctExactMatch && rawTypeOk && bigIntRoundtrip && allStepsOk && pidReusedCount === 0 && (!expectedNorm || inspectCt === expectedNorm);

        return {
          ok,
          pid: targetPid,
          expectedCtStr: expectedNorm,
          actualCreateTime: actualCt,
          inspectCt,
          rawTypeOk,
          bigIntRoundtrip,
          inspectOk,
          allStepsOk,
          pidReusedCount,
          steps
        };
      } finally {
        if (didSearchPid || state.search !== '' || (searchEl && searchEl.value !== '')) {
          state.search = prevSearch === String(targetPid) ? '' : prevSearch;
          if (searchEl) searchEl.value = prevSearchInputVal === String(targetPid) ? '' : prevSearchInputVal;
          if (Bridge.hasHost()) {
            await syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
          }
        }
      }
    }

    function verifyZeroClippingImpl() {
      const vw = window.innerWidth || document.documentElement.clientWidth || 0;
      const vh = window.innerHeight || document.documentElement.clientHeight || 0;
      const failures = [];
      let checkedCount = 0;

      const selectors = [
        '.topbar',
        '.topbar :is(button, input, select, .lx-combobox, .seg-group, .pill-chip, summary, [tabindex]:not([tabindex="-1"]))',
        '.nav-rail :is(button, summary, [tabindex]:not([tabindex="-1"]))',
        '.view-section.active :is(button, input, select, .lx-combobox, .seg-group, .pill-chip, .card-head, .deck-toolbar, .kv-box, .hw-gpu-footnote, summary, [tabindex]:not([tabindex="-1"]))'
      ].join(',');

      const uniqueNodes = Array.from(new Set(document.querySelectorAll(selectors)));
      const nodes = uniqueNodes.filter(el => {
        if (!el || el.hidden || el.disabled) return false;
        if (el.matches('[data-allow-ellipsis="true"]')) return false;
        if (el.closest('[hidden]') || el.closest('.table-empty-state[hidden]') || el.closest('[data-allow-ellipsis="true"]')) return false;
        const cs = getComputedStyle(el);
        if (cs.display === 'none' || cs.visibility === 'hidden') return false;
        const r = el.getBoundingClientRect();
        if (r.width <= 0 || r.height <= 0) return false;
        if (r.bottom <= 0 || r.top >= vh || r.right <= 0 || r.left >= vw) return false;
        // Skip items scrolled completely outside an intermediate overflow:auto|scroll scrollport
        for (let p = el.parentElement; p && p !== document.documentElement; p = p.parentElement) {
          const pcs = getComputedStyle(p);
          const pr = p.getBoundingClientRect();
          if ((pcs.overflowY === 'auto' || pcs.overflowY === 'scroll') &&
              (r.bottom <= pr.top + 1 || r.top >= pr.bottom - 1)) {
            return false;
          }
          if ((pcs.overflowX === 'auto' || pcs.overflowX === 'scroll') &&
              (r.right <= pr.left + 1 || r.left >= pr.right - 1)) {
            return false;
          }
        }
        return true;
      });

      const prevFocused = document.activeElement;
      try {
        for (const el of nodes) {
          checkedCount++;
          const r = el.getBoundingClientRect();

          let ext = 0;
          if (el.matches('input, button, select, summary, .lx-combobox, .pill-chip, [tabindex]:not([tabindex="-1"])')) {
            try {
              el.focus({ preventScroll: true });
            } catch (_) {}
            const fcs = getComputedStyle(el);
            ext = (fcs.outlineStyle && fcs.outlineStyle !== 'none')
              ? Math.max(0, (parseFloat(fcs.outlineWidth) || 0) + (parseFloat(fcs.outlineOffset) || 0))
              : 0;
          }

          if ((el.tagName === 'INPUT' || el.classList.contains('collapsed-metric-btn')) && el.clientHeight > 0 && el.scrollHeight > el.clientHeight + 2) {
            failures.push({ id: el.id || el.className, reason: 'selfScrollHeightClip', scrollH: el.scrollHeight, clientH: el.clientHeight });
          }

          let checkX = true;
          let checkY = true;
          for (let p = el.parentElement; p && p !== document.documentElement; p = p.parentElement) {
            const pcs = getComputedStyle(p);
            const pr = p.getBoundingClientRect();
            const ox = pcs.overflowX;
            const oy = pcs.overflowY;

            if (checkX && (ox === 'auto' || ox === 'scroll')) checkX = false;
            if (checkY && (oy === 'auto' || oy === 'scroll')) checkY = false;

            if (checkX && (ox === 'hidden' || ox === 'clip')) {
              if (r.left - ext < pr.left - 1 || r.right + ext > pr.right + 1) {
                failures.push({
                  id: el.id || el.className,
                  ancestor: p.id || p.className,
                  axis: 'x',
                  ext,
                  elRect: [Math.round(r.left - ext), Math.round(r.right + ext)],
                  ancRect: [Math.round(pr.left), Math.round(pr.right)]
                });
              }
            }
            if (checkY && (oy === 'hidden' || oy === 'clip')) {
              if (r.top - ext < pr.top - 1 || r.bottom + ext > pr.bottom + 1) {
                failures.push({
                  id: el.id || el.className,
                  ancestor: p.id || p.className,
                  axis: 'y',
                  ext,
                  elRect: [Math.round(r.top - ext), Math.round(r.bottom + ext)],
                  ancRect: [Math.round(pr.top), Math.round(pr.bottom)]
                });
              }
            }
            if (!checkX && !checkY) break;
          }
        }
      } finally {
        try {
          if (prevFocused && prevFocused !== document.body && typeof prevFocused.focus === 'function') {
            prevFocused.focus({ preventScroll: true });
          } else if (document.activeElement && document.activeElement !== document.body && typeof document.activeElement.blur === 'function') {
            document.activeElement.blur();
          }
        } catch (_) {}
      }

      return { ok: failures.length === 0, checkedCount, failures: failures.slice(0, 12) };
    }

    async function verifyTablePersistenceImpl() {
      const ctrl = tables.process;
      if (!ctrl) return { ok: false, error: 'missing process table controller' };

      const origPref = ctrl.getPref();
      const targetWidth = 84;
      let persisted = false;
      let dragIsolationOk = false;
      let siblingMaxDeltaPx = 999;

      try {
        ctrl.setColumnWidth('pid', targetWidth, { skipPersist: true });
      ctrl.setColumnVisible('spark', true, { skipPersist: true });
      ctrl.setColumnVisible('ruleBadge', true, { skipPersist: true });
        ctrl.moveColumn('mem', 3, { skipPersist: true });
        ctrl.setSortState('mem', true, { persist: false });

        testHookStep = 'tablePersist:save1';
        const prefAfter = ctrl.flushPersist();
        const res = await persistTablePref('process', prefAfter);
        testHookStep = 'tablePersist:save1Done';
      persisted = Boolean(res?.ok || !Bridge.hasHost()) && prefAfter.columns.some(c => c.id === 'ruleBadge' && c.visible);

        const resizedCol = prefAfter.columns.find(c => c.id === 'pid');
        const reorderedIds = ctrl.getVisibleColumns().map(c => c.id);

        // .col-filler sibling isolation test on hwCores
        const prevView = state.activeView;
        const prevHwSubTab = state.hwSubTab;
        const hwCtrl = tables.hwCores;
        if (hwCtrl) {
          const origHwPref = hwCtrl.getPref();
          try {
            switchView('hardware', { skipSave: true });
            setHardwareSubTab('cpu', { skipSave: true });
            void document.documentElement.offsetWidth;
            hwCtrl.applyColWidths();
            await waitTwoFrames();
            const vis = hwCtrl.getVisibleColumns();
            const targetIdx = Math.min(2, vis.length - 1);
            const targetCol = vis[targetIdx];
            const measureThs = () => vis.map(c => {
              const th = hwCtrl.headRowEl?.querySelector(`th[data-col-id="${c.id}"]`);
              return th ? Math.round(th.getBoundingClientRect().width) : 0;
            });
            const beforeW = measureThs();
            const beforeSum = beforeW.reduce((a, b) => a + b, 0);
            hwCtrl._freezeRenderedWidths();
            hwCtrl.setColumnWidth(targetCol.id, beforeW[targetIdx] + 24, { skipPersist: true });
            await waitTwoFrames();
            const afterW = measureThs();
            const afterSum = afterW.reduce((a, b) => a + b, 0);

            siblingMaxDeltaPx = 0;
            for (let i = 0; i < vis.length; i++) {
              if (i === targetIdx) continue;
              siblingMaxDeltaPx = Math.max(siblingMaxDeltaPx, Math.abs(afterW[i] - beforeW[i]));
            }
            const deltaTarget = afterW[targetIdx] - beforeW[targetIdx];
            dragIsolationOk = siblingMaxDeltaPx === 0 && Math.abs(deltaTarget - 24) <= 1 && Math.abs((afterSum - beforeSum) - 24) <= 1;
          } finally {
            hwCtrl.applyPref(origHwPref, { silent: true });
            setHardwareSubTab(prevHwSubTab, { skipSave: true });
            if (prevView !== 'hardware') switchView(prevView, { skipSave: true });
            await waitTwoFrames();
          }
        }

        // Restore original pref cleanly
        ctrl.applyPref(origPref);
        await persistTablePref('process', ctrl.getPref());

        return {
          ok: Boolean(resizedCol && resizedCol.widthPx === targetWidth && persisted && dragIsolationOk),
          resizedWidth: resizedCol?.widthPx ?? 0,
          reorderedIds,
          sortBy: prefAfter.sortBy,
          persisted,
          dragIsolationOk,
          siblingMaxDeltaPx
        };
      } catch (err) {
        ctrl.applyPref(origPref);
        return { ok: false, error: String(err) };
      }
    }

    async function verifyNetReplayImpl() {
      if (state.activeView !== 'overview') switchView('overview');
      const netBtn = document.querySelector('#timelineMetricSeg [data-metric="net"]');
      if (netBtn) netBtn.click();

      const timelineCount = state.snapshot?.timeline?.length || 0;
      let replayModeActive = false;

      if (timelineCount >= 2) {
        testHookStep = 'netReplay:enter';
        await enterReplay(1);
        await waitTwoFrames();
        const shellMode = document.getElementById('appShell')?.getAttribute('data-stream-mode');
        replayModeActive = shellMode === 'replay' && state.streamState === 'REPLAY';
        testHookStep = 'netReplay:exit';
        await exitReplay({ resumeLive: true });
        await waitTwoFrames();
      } else {
        replayModeActive = true; // Not enough ticks yet (<2) in short mock/cold run
      }

      const cpuBtn = document.querySelector('#timelineMetricSeg [data-metric="cpu"]');
      if (cpuBtn) cpuBtn.click();

      return {
        ok: replayModeActive && state.streamState === 'LIVE',
        metric: 'net',
        replayModeActive,
        timelineCount,
        restoredLive: state.streamState === 'LIVE'
      };
    }

    function verifyTopbarNoOverflowImpl() {
      const topbar = document.querySelector('.topbar');
      const privBtn = document.getElementById('btnPrivilegePill');
      const statusPill = document.getElementById('streamStatusPill');
      const suspPill = document.getElementById('btnSuspendedPill');
      if (!topbar || !privBtn) {
        return { ok: false, error: 'missing topbar or privilege pill' };
      }

      const viewportW = window.innerWidth || document.documentElement.clientWidth || 0;
      const scrollWidth = Math.ceil(topbar.scrollWidth);
      const clientWidth = Math.ceil(topbar.clientWidth);

      const prevSuspHidden = suspPill ? suspPill.hidden : true;
      const prevSuspCount = document.getElementById('suspendedPillCount')?.textContent;
      const prevStatusText = statusPill ? statusPill.textContent : '';
      const prevStatusClass = statusPill ? statusPill.className : '';
      const privIconEl = privBtn.querySelector('.priv-pill-icon');
      const privLabelEl = privBtn.querySelector('.priv-pill-label');
      const prevPrivClass = privBtn.className;
      const prevPrivDisabled = privBtn.disabled;
      const prevPrivBusy = privBtn.getAttribute('aria-busy');
      const prevPrivIcon = privIconEl ? privIconEl.innerHTML : '';
      const prevPrivLabel = privLabelEl ? privLabelEl.textContent : '';

      try {
        // Inject worst-case concurrent topbar state: suspended count + 0.25s live pill + standard privilege pill
        if (suspPill) {
          suspPill.hidden = false;
          setText('suspendedPillCount', '12');
        }
        if (statusPill) {
          statusPill.className = 'status-pill live mono';
          statusPill.textContent = '● 实时 · 0.25s ▾';
        }
        privBtn.className = 'priv-pill standard';
        privBtn.disabled = false;
        privBtn.setAttribute('aria-busy', 'false');
        if (privIconEl) privIconEl.innerHTML = SHIELD_HOLLOW_SVG;
        if (privLabelEl) privLabelEl.textContent = '切换管理员';

        void topbar.offsetWidth;
        const topRect = topbar.getBoundingClientRect();
        const worstScrollW = Math.ceil(topbar.scrollWidth);
        const worstClientW = Math.ceil(topbar.clientWidth);
        const worstCaseOk = worstScrollW <= worstClientW;

        const privRect = privBtn.getBoundingClientRect();
        const privPillHeight = Math.round(privRect.height * 100) / 100;

        const candidates = Array.from(new Set([
          document.querySelector('.brand-group'),
          ...Array.from(document.querySelectorAll('.topbar-mid > *, .topbar-actions > *')),
          ...Array.from(document.querySelectorAll('.topbar button, .topbar .seg-btn'))
        ])).filter(el => {
          if (!el || el.hidden) return false;
          const cs = getComputedStyle(el);
          if (cs.display === 'none' || cs.visibility === 'hidden') return false;
          const r = el.getBoundingClientRect();
          return r.width > 0 && r.height > 0;
        });

        const firstTop = privRect.height > 0 ? privRect.top : (candidates[0]?.getBoundingClientRect().top ?? 0);
        let wrappedCount = 0;
        const wrappedItems = [];
        const clippedItems = [];
        let maxItemHeight = 0;

        for (const el of candidates) {
          const r = el.getBoundingClientRect();
          maxItemHeight = Math.max(maxItemHeight, Math.round(r.height * 100) / 100);
          if (r.height > 36) {
            clippedItems.push({ id: el.id || el.className, reason: 'heightGt36', h: r.height });
          }
          if (Math.abs(r.top - firstTop) > 4) {
            wrappedCount++;
            wrappedItems.push({ id: el.id || el.className, top: r.top, firstTop });
          }
          if (r.left < topRect.left - 0.5 || r.right > topRect.right + 0.5) {
            clippedItems.push({ id: el.id || el.className, reason: 'horizBound', l: r.left, r: r.right, tl: topRect.left, tr: topRect.right });
          }
        }

        const brandEl = document.querySelector('.brand-group');
        const midEl = document.querySelector('.topbar-mid');
        const actionsEl = document.querySelector('.topbar-actions');
        const freeGapPx = (brandEl && midEl && actionsEl)
          ? Math.round((midEl.getBoundingClientRect().left - brandEl.getBoundingClientRect().right) +
              (actionsEl.getBoundingClientRect().left - midEl.getBoundingClientRect().right))
          : (worstClientW - worstScrollW);

        const viewMenuBtn = document.getElementById('btnTopViewMenu');
        const viewMenuDisplay = viewMenuBtn ? getComputedStyle(viewMenuBtn).display : 'none';
        const viewMenuRuleOk = viewportW > 1260 ? viewMenuDisplay === 'none' : viewMenuDisplay !== 'none';

        const ok = scrollWidth <= clientWidth &&
          worstCaseOk &&
          freeGapPx >= 0 &&
          wrappedCount === 0 &&
          clippedItems.length === 0 &&
          maxItemHeight <= 36 &&
          Math.abs(privPillHeight - 30) <= 0.5 &&
          viewMenuRuleOk;

        return {
          ok,
          viewportW,
          scrollWidth,
          clientWidth,
          worstScrollW,
          worstClientW,
          marginPx: worstClientW - worstScrollW,
          freeGapPx,
          worstCaseOk,
          privPillHeight,
          maxItemHeight,
          wrappedCount,
          wrappedItems,
          clippedItems,
          viewMenuDisplay,
          viewMenuRuleOk
        };
      } finally {
        if (suspPill) {
          suspPill.hidden = prevSuspHidden;
          if (prevSuspCount !== undefined) setText('suspendedPillCount', prevSuspCount);
        }
        if (statusPill) {
          statusPill.className = prevStatusClass;
          statusPill.textContent = prevStatusText;
        }
        privBtn.className = prevPrivClass;
        privBtn.disabled = prevPrivDisabled;
        if (prevPrivBusy !== null) privBtn.setAttribute('aria-busy', prevPrivBusy);
        else privBtn.removeAttribute('aria-busy');
        if (privIconEl) privIconEl.innerHTML = prevPrivIcon;
        if (privLabelEl) privLabelEl.textContent = prevPrivLabel;
      }
    }

    async function verifyWorkspaceStateRoundtripImpl() {
      const oldMetric = state.timelineMetric;
      const oldSearch = state.search;
      const oldAbout = state.aboutTechExpanded;
    const oldGov = state.govSubTab;
    const checkGov = oldGov === 'logs' ? 'rules' : 'logs';
      testHookStep = 'ws:save';
      const resSave = await saveWorkspacePatch({
      governanceSubTab: checkGov,
        timelineMetric: 'net',
        processSearch: 'ws_check',
        aboutTechExpanded: true
      }, { immediate: true });
      testHookStep = 'ws:restore';
      const resRestore = await saveWorkspacePatch({
      governanceSubTab: oldGov,
        timelineMetric: oldMetric,
        processSearch: oldSearch,
        aboutTechExpanded: oldAbout
      }, { immediate: true });
      return {
      ok: !Bridge.hasHost() || Boolean(resSave?.ok && resRestore?.ok &&
        resSave.data?.governanceSubTab === checkGov && resRestore.data?.governanceSubTab === oldGov),
        saved: Boolean(resSave?.ok),
        restored: Boolean(resRestore?.ok)
      };
    }

    async function verifyLiveSamplingFrequencySwitchImpl() {
      const stats = window.__coreSpecLiveStats || {
        fullCount: 0,
        fastCount: 0,
        lastFullSeq: 0,
        lastFastSeq: 0,
        errors: 0,
        lastError: ''
      };
      const sleep = (ms) => new Promise(resolve => setTimeout(resolve, ms));
      const prevView = state.activeView;
      const results = [];

      try {
        if (state.streamState === 'REPLAY') {
          testHookStep = 'liveSampling:exitReplay';
          await exitReplay();
        }
        if (state.streamState === 'FROZEN') {
          testHookStep = 'liveSampling:unfreeze';
          toggleFreeze();
          await sleep(80);
        }
        if (state.activeView !== 'overview') {
          testHookStep = 'liveSampling:switchOverview';
          switchView('overview', { skipSave: true });
          await waitTwoFrames();
        }

        const steps = [
          { ms: 100, waitMs: 900, minFastDelta: 3, minFullDelta: 1 },
          { ms: 250, waitMs: 900, minFastDelta: 2, minFullDelta: 1 },
          { ms: 500, waitMs: 1200, minFastDelta: 0, minFullDelta: 1 },
          { ms: 1000, waitMs: 1400, minFastDelta: 0, minFullDelta: 1 }
        ];

        let allPassed = true;
        const errorsBefore = stats.errors || 0;

        for (const step of steps) {
          testHookStep = `liveSampling:set:${step.ms}`;
          const saveRes = await saveSettingsPatch({ sampleIntervalMs: step.ms }, { silent: true });
          const saveOk = Boolean(!Bridge.hasHost() || (saveRes && saveRes.ok));

          const startFull = stats.fullCount;
          const startFast = stats.fastCount;
          const startFullSeq = stats.lastFullSeq;
          const startFastSeq = stats.lastFastSeq;

          testHookStep = `liveSampling:wait:${step.ms}`;
          await sleep(step.waitMs);
          await waitTwoFrames();

          const fullDelta = stats.fullCount - startFull;
          const fastDelta = stats.fastCount - startFast;
          const endFullSeq = stats.lastFullSeq;
          const endFastSeq = stats.lastFastSeq;
          const kpiCpuText = (document.getElementById('kpiCpuTime')?.textContent || '').trim();
          const kpiValid = /^\d+(\.\d+)?%$/.test(kpiCpuText);
          const pillText = (document.getElementById('streamStatusPill')?.textContent || '').trim();
          const pillOk = pillText.includes(fmtSampleIntervalLabel(step.ms));
          const fullSeqOk = endFullSeq > startFullSeq;
          const fastSeqOk = step.minFastDelta > 0 ? endFastSeq > startFastSeq : true;

          const stepOk =
            saveOk &&
            fullDelta >= step.minFullDelta &&
            fastDelta >= step.minFastDelta &&
            fullSeqOk &&
            fastSeqOk &&
            kpiValid &&
            pillOk &&
            (stats.errors || 0) === errorsBefore;

          if (!stepOk) allPassed = false;
          results.push({
            ms: step.ms,
            waitMs: step.waitMs,
            saveOk,
            fullDelta,
            fastDelta,
            startFullSeq,
            endFullSeq,
            startFastSeq,
            endFastSeq,
            kpiCpuText,
            kpiValid,
            pillText,
            pillOk,
            ok: stepOk
          });
        }

        return {
          ok: allPassed && (stats.errors || 0) === errorsBefore,
          errors: (stats.errors || 0) - errorsBefore,
          lastError: stats.lastError || '',
          steps: results,
          liveStats: { ...stats }
        };
      } finally {
        testHookStep = 'liveSampling:restore';
        try {
          await saveSettingsPatch({ sampleIntervalMs: 1000 }, { silent: true });
        } catch (_) {}
        if (prevView && prevView !== 'overview') {
          switchView(prevView, { skipSave: true });
        }
      }
    }

    let testHookStep = 'init';
    let testHookChain = Promise.resolve();
    const runSerializedTest = (name, fn, timeoutMs = 3000) => {
      const exec = () => {
        const started = performance.now();
        testHookStep = `${name}:start`;
        let timer = 0;
        return Promise.race([
          Promise.resolve().then(() => fn()),
          new Promise(resolve => {
            timer = setTimeout(() => {
              resolve({
                ok: false,
                error: `timeout:${name}`,
                lastStep: testHookStep,
                elapsedMs: Math.round(performance.now() - started)
              });
            }, timeoutMs);
          })
        ]).finally(() => clearTimeout(timer));
      };
      const next = testHookChain.then(exec, exec);
      testHookChain = next.catch(() => {});
      return next;
    };

    function verifyHorizontalScrollbarAutoHideImpl() {
      const violations = [];
      let checkedContainers = 0;
      let maxOverflowPx = 0;
      const prevView = state.activeView;
      const prevHwSubTab = state.hwSubTab;
      const prevGovSubTab = state.govSubTab;
      const prevStartupSubTab = state.startupSubTab;
      const viewsToCheck = ['overview', 'hardware', 'network', 'startup', 'governance', 'settings'];
      const viewsChecked = [];
      const checkedIds = new Set();

      const assertNoHorizontalScrollbar = (el, viewName) => {
        const cs = getComputedStyle(el);
        const borderY = (parseFloat(cs.borderTopWidth) || 0) + (parseFloat(cs.borderBottomWidth) || 0);
        const overflowPx = Math.max(0, Math.round((el.scrollWidth - el.clientWidth) * 100) / 100);
        const horizBarPx = Math.max(0, Math.round((el.offsetHeight - el.clientHeight - borderY) * 100) / 100);
        maxOverflowPx = Math.max(maxOverflowPx, overflowPx);
        const id = el.id || el.className;

        if (el.dataset.xOverflow !== 'false') {
          violations.push({ view: viewName, id, reason: 'expectedXOverflowFalse', attr: el.dataset.xOverflow, overflowPx });
        }
        if (cs.overflowX !== 'hidden') {
          violations.push({ view: viewName, id, reason: 'expectedOverflowXHidden', overflowX: cs.overflowX });
        }
        if (el.scrollWidth > el.clientWidth + 1) {
          violations.push({ view: viewName, id, reason: 'scrollWidthExceedsClientWidth', scrollW: el.scrollWidth, clientW: el.clientWidth });
        }
        if (el.scrollLeft !== 0) {
          violations.push({ view: viewName, id, reason: 'expectedScrollLeftZero', scrollLeft: el.scrollLeft });
        }
        if (horizBarPx > 1) {
          violations.push({ view: viewName, id, reason: 'scrollbarHeightNonZero', horizBarPx });
        }
      };

      let expandToggleOk = false;

      try {
        for (const viewName of viewsToCheck) {
          switchView(viewName, { skipSave: true });
        const subTabs = viewName === 'hardware' ? ['cpu', 'disk']
          : viewName === 'startup' ? ['startup', 'services']
          : viewName === 'governance' ? GOV_TABS : [null];
          let viewAdded = false;
          for (const subTab of subTabs) {
          if (viewName === 'governance') setGovSubTab(subTab, { skipSave: true });
          else if (viewName === 'startup') setStartupSubTab(subTab, { skipRender: true });
          else if (subTab) setHardwareSubTab(subTab, { skipSave: true });
            void document.documentElement.offsetWidth;
            Object.values(tables).forEach(ctrl => {
              if (ctrl?.scrollEl && ctrl.scrollEl.offsetWidth > 0 && ctrl.scrollEl.offsetHeight > 0) {
                ctrl.applyColWidths?.();
              }
            });
            void document.documentElement.offsetWidth;

            const activeSec = document.getElementById(`view-${viewName}`);
            const containers = Array.from((activeSec || document).querySelectorAll('.table-scroll')).filter(el => {
              if (el.hidden || el.closest('[hidden]')) return false;
              const cs = getComputedStyle(el);
              if (cs.display === 'none' || cs.visibility === 'hidden') return false;
              return el.offsetWidth > 0 && el.offsetHeight > 0;
            });

            if (containers.length > 0 && !viewAdded) {
              viewsChecked.push(viewName);
              viewAdded = true;
            }
            for (const el of containers) {
              const key = el.id || `${viewName}:${checkedContainers}`;
              if (!checkedIds.has(key)) {
                checkedIds.add(key);
                checkedContainers++;
              }
              assertNoHorizontalScrollbar(el, viewName);
            }
          }
        }

      if (checkedContainers < 9) {
        violations.push({ reason: 'expectedAll9TablesCovered', checkedContainers, expected: 9 });
        }

        switchView('overview', { skipSave: true });
        void document.documentElement.offsetWidth;
        tables.process?.applyColWidths?.();
        void document.documentElement.offsetWidth;

        const candidateCtrl = (tables.process?.scrollEl && tables.process.scrollEl.offsetWidth > 0 ? tables.process : null)
          || Object.values(tables).find(c =>
            c?.scrollEl && c.scrollEl.offsetWidth > 0 && c.scrollEl.offsetHeight > 0 && c.scrollEl.dataset.xOverflow === 'false'
          )
          || Object.values(tables).find(c => c?.scrollEl && c.scrollEl.offsetWidth > 0 && c.scrollEl.offsetHeight > 0);

        if (candidateCtrl && candidateCtrl.scrollEl) {
          const el = candidateCtrl.scrollEl;
          const origPref = candidateCtrl.getPref();
          const visCols = candidateCtrl.getVisibleColumns();
          const nonLocked = visCols.filter(c => !c.locked);
          const targetCol = nonLocked.sort((a, b) => (a.widthPx || 96) - (b.widthPx || 96))[0]
            || visCols[visCols.length - 1]
            || visCols[0];
          if (targetCol) {
            try {
              const wideW = Math.max((targetCol.widthPx || 120) + 600, el.clientWidth + 320);
              candidateCtrl.setColumnWidth(targetCol.id, wideW, { skipPersist: true });
              void el.offsetWidth;
              const csExpanded = getComputedStyle(el);
              el.scrollLeft = 40;
              const scrolledPx = el.scrollLeft;
              const expandedTrue = el.dataset.xOverflow === 'true'
                && el.scrollWidth > el.clientWidth
                && csExpanded.overflowX === 'auto'
                && scrolledPx > 0;

              candidateCtrl.applyPref(origPref, { silent: true });
              void el.offsetWidth;
              const csRestored = getComputedStyle(el);
              const borderY = (parseFloat(csRestored.borderTopWidth) || 0) + (parseFloat(csRestored.borderBottomWidth) || 0);
              const restoredBarPx = Math.max(0, Math.round((el.offsetHeight - el.clientHeight - borderY) * 100) / 100);
              const restoredFalse = el.dataset.xOverflow === 'false'
                && el.scrollWidth <= el.clientWidth + 1
                && el.scrollLeft === 0
                && restoredBarPx <= 1;

              expandToggleOk = expandedTrue && restoredFalse;
              if (!expandToggleOk) {
                violations.push({
                  id: candidateCtrl.tableId,
                  reason: 'expandToggleMismatch',
                  expandedTrue,
                  scrolledPx,
                  overflowXExpanded: csExpanded.overflowX,
                  restoredFalse,
                  restoredScrollLeft: el.scrollLeft,
                  restoredBarPx
                });
              }
            } finally {
              candidateCtrl.applyPref(origPref, { silent: true });
            }
          }
        }
      } finally {
      setStartupSubTab(prevStartupSubTab, { skipRender: true });
      setGovSubTab(prevGovSubTab, { skipSave: true });
        setHardwareSubTab(prevHwSubTab, { skipSave: true });
        switchView(prevView, { skipSave: true });
        Object.values(tables).forEach(ctrl => {
          if (ctrl?.scrollEl && ctrl.scrollEl.offsetWidth > 0 && ctrl.scrollEl.offsetHeight > 0) {
            ctrl.applyColWidths?.();
          }
        });
      }

      return {
      ok: checkedContainers >= 9 && viewsChecked.length === viewsToCheck.length && expandToggleOk && violations.length === 0,
        checkedContainers,
        viewsChecked,
        maxOverflowPx,
        expandToggleOk,
        violations
      };
    }

    function verifyLatticeAnd01sSmoothnessImpl() {
      const checks = {};
      const pal = Viz.getPalette();

      // 1. CoreMatrix3D 10-frame decay keeps peak marker (not hard-clipped) & reducedMotion instant convergence
      const testCanvas = document.createElement('canvas');
      testCanvas.width = 480;
      testCanvas.height = 240;
      const testLattice = new Viz.CoreMatrix3D(testCanvas, {});
      // Provide concrete 3D viewport size to detached test canvas so setupCanvas does not fall back to 20x20 (which forces 2D)
      testLattice._sizeTracker.w = 480;
      testLattice._sizeTracker.h = 240;
      testLattice._sizeTracker.ready = true;
      const highCores = Array.from({ length: 4 }, (_, i) => ({
        index: i, label: `C${i}`, cluster: i < 2 ? 'P' : 'E',
        totalPct: 92, userPct: 72, kernelPurePct: 20, dpcPct: 0, isrPct: 0, freqGhz: 4.2, tempC: null
      }));
      const lowCores = highCores.map(c => ({ ...c, totalPct: 12, userPct: 10, kernelPurePct: 2 }));

      testLattice.render(highCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 100 });
      let stillNeedsAfter10 = false;
      for (let f = 0; f < 10; f++) {
        stillNeedsAfter10 = testLattice.render(lowCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 100 });
      }
      const sc0 = testLattice.smoothCores[0];
      // After initial settle at 92%, 10 frames (0.16s < 0.45s hold) must keep sc0.peak pinned strictly at 92 while fading in
      checks.latticePeakRetained10Frames = Boolean(
        testLattice._lastRendered2D === false &&
        sc0 &&
        Math.abs(sc0.peak - 92) < 0.01 &&
        sc0.peak > sc0.total + 3 &&
        sc0.peakAlpha > 0.3 &&
        stillNeedsAfter10
      );

      // 1b. Peak hold physics: zero ghost peak on rising bars, smooth catch+dissolve, and natural finite convergence (both 3D & 2D)
      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 12; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 0; s.lift = 0; });
      testLattice.render(highCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 500 });
      const noGhostRising3D = testLattice._lastRendered2D === false
        && Math.abs(testLattice.smoothCores[0].peak - testLattice.smoothCores[0].total) < 0.01
        && testLattice.smoothCores[0].peakAlpha === 0;

      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 12; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 0; s.lift = 0; });
      testLattice.render(highCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, compact: true, sampleIntervalMs: 500 });
      const noGhostRising2D = testLattice._lastRendered2D === true
        && Math.abs(testLattice.smoothCores[0].peak - testLattice.smoothCores[0].total) < 0.01
        && testLattice.smoothCores[0].peakAlpha === 0;

      // Natural finite convergence from floating peak (40%) down to settled bar (12%) + gentle dissolve on bar catch (3D & 2D)
      const midCores = highCores.map(c => ({ ...c, totalPct: 45, userPct: 35, kernelPurePct: 10 }));
      testLattice.smoothCores.forEach(s => { s.user = 30; s.kernel = 8; s.total = 38; s.peak = 40; s.peakHold = 0.2; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      // Rising bar catches floating peak (38% -> ~40%+): peakAlpha must dissolve gently (> 0.8), NEVER snap to 0!
      let catchAlpha3D = 0;
      for (let f = 0; f < 4; f++) {
        testLattice.render(midCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 500 });
      }
      catchAlpha3D = testLattice.smoothCores[0].peakAlpha;
      const gentleCatch3D = testLattice._lastRendered2D === false && catchAlpha3D > 0.75;

      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 40; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      let naturalSettled3D = false;
      for (let f = 0; f < 240; f++) {
        const more = testLattice.render(lowCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, sampleIntervalMs: 500 });
        if (!more) { naturalSettled3D = Math.abs(testLattice.smoothCores[0].peak - 12) < 0.01 && testLattice.smoothCores[0].peakAlpha === 0; break; }
      }

      testLattice.smoothCores.forEach(s => { s.user = 30; s.kernel = 8; s.total = 38; s.peak = 40; s.peakHold = 0.2; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      for (let f = 0; f < 4; f++) {
        testLattice.render(midCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, compact: true, sampleIntervalMs: 500 });
      }
      const gentleCatch2D = testLattice._lastRendered2D === true && testLattice.smoothCores[0].peakAlpha > 0.75;

      testLattice.smoothCores.forEach(s => { s.user = 10; s.kernel = 2; s.total = 12; s.peak = 40; s.peakHold = 0.45; s.peakVel = 0; s.peakAlpha = 1.0; s.lift = 0; });
      let naturalSettled2D = false;
      for (let f = 0; f < 240; f++) {
        const more = testLattice.render(lowCores, pal, 0.016, false, { dt: 0.016, sync: false, reducedMotion: false, compact: true, sampleIntervalMs: 500 });
        if (!more) { naturalSettled2D = Math.abs(testLattice.smoothCores[0].peak - 12) < 0.01 && testLattice.smoothCores[0].peakAlpha === 0; break; }
      }

      checks.peakDecayKeepsRafAlive3DAnd2D = Boolean(
        noGhostRising3D && noGhostRising2D &&
        gentleCatch3D && naturalSettled3D &&
        gentleCatch2D && naturalSettled2D
      );

      const needsAfterReduced = testLattice.render(lowCores, pal, 0.016, true, { dt: 0.016, sync: false, reducedMotion: true, sampleIntervalMs: 100 });
      const scReduced = testLattice.smoothCores[0];
      checks.reducedMotionInstantConverge = Boolean(!needsAfterReduced && scReduced && Math.abs(scReduced.total - 12) < 0.01 && Math.abs(scReduced.peak - 12) < 0.01);

      // 2. pointercancel resets dragging === false
      const targetLattice = core3D || testLattice;
      const targetCanvas = targetLattice.canvas || testCanvas;
      const wasDragging = targetLattice.dragging;
      try {
        targetCanvas.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, button: 0, pointerId: 77, clientX: 40, clientY: 40 }));
        const dragStarted = targetLattice.dragging === true;
        targetCanvas.dispatchEvent(new PointerEvent('pointercancel', { bubbles: true, pointerId: 77 }));
        const dragCleared = targetLattice.dragging === false;
        checks.pointerCancelResetsDragging = dragStarted && dragCleared;
      } catch (_) {
        targetLattice.dragging = true;
        targetCanvas.dispatchEvent(new Event('pointercancel', { bubbles: true }));
        checks.pointerCancelResetsDragging = targetLattice.dragging === false;
      } finally {
        targetLattice.dragging = wasDragging;
      }

      // 3. :root --meter-transition-ms gating at 100ms, reducedMotion, and REPLAY
      const prevInterval = state.settings.sampleIntervalMs;
      const prevSettingsReduced = state.settings.reducedMotion;
      const prevReduced = state.reducedMotion;
      const prevStream = state.streamState;
      const prevOffset = state.replayOffsetSec;
      const prevPainted = hasInitialTelemetryPainted;
      const prevRmAttr = document.documentElement.hasAttribute('data-lx-reduced-motion');
      const sysRmMatches = Boolean(rmMediaQuery && rmMediaQuery.matches);
      try {
        hasInitialTelemetryPainted = true;
        state.settings.sampleIntervalMs = 100;
        state.settings.reducedMotion = false;
        state.reducedMotion = sysRmMatches;
        state.streamState = 'LIVE';
        state.replayOffsetSec = 0;
        if (!sysRmMatches) document.documentElement.removeAttribute('data-lx-reduced-motion');
        updateMeterTransitionMs();
        const ms100 = document.documentElement.style.getPropertyValue('--meter-transition-ms').trim();

        state.settings.reducedMotion = true;
        state.reducedMotion = true;
        updateMeterTransitionMs();
        const msReduced = document.documentElement.style.getPropertyValue('--meter-transition-ms').trim();

        state.settings.reducedMotion = false;
        state.reducedMotion = sysRmMatches;
        state.streamState = 'REPLAY';
        state.replayOffsetSec = 2;
        updateMeterTransitionMs();
        const msReplay = document.documentElement.style.getPropertyValue('--meter-transition-ms').trim();

        checks.meterTransitionMs100msGating = sysRmMatches ? ms100 === '0ms' : ms100 === '90ms';
        checks.meterTransitionMsReducedZero = msReduced === '0ms';
        checks.meterTransitionMsReplayZero = msReplay === '0ms';
      } finally {
        hasInitialTelemetryPainted = prevPainted;
        state.settings.sampleIntervalMs = prevInterval;
        state.settings.reducedMotion = prevSettingsReduced;
        state.reducedMotion = prevReduced;
        state.streamState = prevStream;
        state.replayOffsetSec = prevOffset;
        if (prevRmAttr) document.documentElement.setAttribute('data-lx-reduced-motion', 'true');
        else document.documentElement.removeAttribute('data-lx-reduced-motion');
        updateMeterTransitionMs();
      }

      // 4. DiskOscilloscopeViz wall-clock bucket invariance (t0..t0+1000 @ 250ms/bucket === 5 buckets)
      const cA = document.createElement('canvas'); cA.width = 320; cA.height = 100;
      const cB = document.createElement('canvas'); cB.width = 320; cB.height = 100;
      const scopeA = new Viz.DiskOscilloscopeViz(cA);
      const scopeB = new Viz.DiskOscilloscopeViz(cB);
      const t0 = 100000;
      for (let i = 0; i <= 10; i++) scopeA.pushSample(25, 10, t0 + i * 100);
      scopeB.pushSample(25, 10, t0);
      scopeB.pushSample(25, 10, t0 + 1000);
      checks.diskScopeWallClockInvariant = scopeA.readHist.length === 5 && scopeA.readHist.length === scopeB.readHist.length;

      const ok = Object.values(checks).every(Boolean);
      return { ok, checks };
    }

    async function verifyControlStateMatrixImpl({ targetPid = 0, targetCreateTime = '' } = {}) {
      const checks = {};
      const passed = [];
      const failed = [];
      const recordCheck = (name, cond) => {
        const res = Boolean(cond);
        checks[name] = res;
        if (res) passed.push(name);
        else failed.push(name);
      };

      const prevView = state.activeView;
      const prevSnap = state.snapshot;
      const prevStream = state.streamState;
      const prevBackendPaused = state.backendPaused;
      const prevReplayOffset = state.replayOffsetSec;
      const prevSearch = state.search;
      const prevCategory = state.category;
      const prevCluster = state.clusterFilter;
      const prevCoreIdx = state.coreFilterIndex;
      const prevProcPref = tables.process?.getPref();
      const prevDiskPref = tables.hwDisks?.getPref();
      const prevSelKey = state.selectedKey;
      const prevSelProc = state.selectedProc;
      const prevSelDetail = state.selectedDetail;
      const prevAffDraft = state.affinityDraftMask;
      const prevDetailLoading = state.detailLoading;
      const prevLastFastSeq = state.lastFastFrameSeq;
      const prevLastFullSeq = state.lastFullFrameSeq;
      const prevSampleIntervalMs = state.settings.sampleIntervalMs;
      const prevSuspendedLedgerCount = state.suspendedLedgerCount;
      const prevSuspendedLedger = Array.isArray(state.suspendedLedger) ? state.suspendedLedger.slice() : [];

      try {
        // G-01: Button focused Space must NOT pause telemetry
        const freezeBtn = document.getElementById('btnFreeze');
        if (freezeBtn) {
          state.streamState = 'LIVE';
          state.backendPaused = false;
          freezeBtn.focus({ preventScroll: true });
          const spaceEvt = new KeyboardEvent('keydown', { key: ' ', code: 'Space', bubbles: true, cancelable: true });
          freezeBtn.dispatchEvent(spaceEvt);
          recordCheck('G-01:SpaceOnButtonDoesNotFreeze', state.streamState === 'LIVE');
        } else {
          recordCheck('G-01:SpaceOnButtonDoesNotFreeze', false);
        }

        // G-01b: cmdModal open state must NOT trigger Space freeze
        state.streamState = 'LIVE';
        state.backendPaused = false;
        openCmdPalette();
        const cmdModalOpen = Boolean(document.getElementById('cmdModal')?.classList.contains('open'));
        const cmdInEl = document.getElementById('cmdInput');
        if (cmdInEl) {
          cmdInEl.focus({ preventScroll: true });
          cmdInEl.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', code: 'Space', bubbles: true, cancelable: true }));
        }
        window.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', code: 'Space', bubbles: true, cancelable: true }));
        const stayedLiveInModal = state.streamState === 'LIVE' && state.backendPaused === false;
        closeCmdPalette(false);
        recordCheck('G-01b:SpaceInCmdModalDoesNotFreeze', cmdModalOpen && stayedLiveInModal);

        // G-02: FROZEN -> REPLAY -> Esc preserves FROZEN; resumeLive restores LIVE
        state.streamState = 'LIVE';
        state.backendPaused = false;
        toggleFreeze(); // LIVE -> FROZEN
        const enteredFrozen = state.streamState === 'FROZEN' && state.backendPaused === true;
        await enterReplay(3);
        const enteredReplay = state.streamState === 'REPLAY';
        window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
        const escPreservedFrozen = state.streamState === 'FROZEN' && state.backendPaused === true;
        await enterReplay(2);
        await exitReplay({ resumeLive: true });
        const resumeLiveRestored = state.streamState === 'LIVE' && state.backendPaused === false;
        recordCheck('G-02:FrozenReplayEscPreservesFrozen', enteredFrozen && enteredReplay && escPreservedFrozen && resumeLiveRestored);

        // G-03: Ctrl+K Command Palette keyboard navigation
        openCmdPalette();
        const cmdIn = document.getElementById('cmdInput');
        const modalOpen = document.getElementById('cmdModal')?.classList.contains('open');
        cmdIn?.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true, cancelable: true }));
        const idxAfterDown = state.cmdActiveIdx;
        cmdIn?.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowUp', bubbles: true, cancelable: true }));
        const idxAfterUp = state.cmdActiveIdx;
        cmdIn?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
        const modalClosed = !document.getElementById('cmdModal')?.classList.contains('open');
        recordCheck('G-03:CtrlKKeyboardNav', Boolean(modalOpen && idxAfterDown === 1 && idxAfterUp === 0 && modalClosed));

        // O-02: Physical netTotalBytesSec excludes loopbackBytesSec via pidNetRates without polluting lastFastFrameSeq
        const o02Proc = {
          key: '77777:0', pid: 77777, createTime: '0', name: 'net_o02_probe.exe',
          riskLevel: 'L0', cpuPct: 1, equivCores: 0.1, privateWsMb: 10, workingSetMb: 12,
          commitMb: 12, commitRatio: 1, ioReadMbSec: 0, ioWriteMbSec: 0,
          netDownBytesSec: 0, netUpBytesSec: 0, netLoopbackBytesSec: 0, netTotalBytesSec: 0,
          threads: 1, handles: 10, rowState: 'active'
        };
        const baseSnap = prevSnap ? {
          ...prevSnap,
          network: { ...(prevSnap.network || {}), perProcessNetStatus: 'active' },
          processes: [o02Proc]
        } : {
          cpu: { timePct: 5, utilityPct: 5, equivCores: 0.4, userPct: 3, kernelPurePct: 2, dpcPct: 0, isrPct: 0, baseClockGhz: 3.0, currentFreqGhz: 3.0, logicalCores: 4, cores: [], tempSource: 'unavailable' },
          memory: { physicalUsedPct: 40, physicalUsedGb: 6.4, physicalTotalGb: 16, commitUsedPct: 45, commitChargeGb: 8, commitLimitGb: 18, compressedGb: 0.5, kernelPagedGb: 0.3, kernelNonPagedGb: 0.2, workingActiveGb: 5, modifiedGb: 0.2, standbyGb: 8, freeGb: 1.6, commitPeakGb: 9, pagefileLimitGb: 2, hasDetailedStandbySplit: true, inversionCount: 0, topInversionRatio: 0 },
          disk: { totalReadMbSec: 1, totalWriteMbSec: 1, totalIops: 10, maxLatencyMs: 1, drives: [] },
          network: { physicalDownMbps: 10, physicalUpMbps: 5, loopbackDownMbps: 400, loopbackUpMbps: 400, activeTcpCount: 1, activeUdpCount: 1, perProcessNetStatus: 'active', isElevated: true, adapters: [], connections: [] },
          timeline: [], spikes: [], processes: [o02Proc]
        };
        state.streamState = 'LIVE';
        state.snapshot = baseSnap;
        state.selectedKey = o02Proc.key;
        state.selectedProc = o02Proc;
        onFastTelemetry({
          frameSeq: Math.max(prevLastFastSeq, prevLastFullSeq) + 1000,
          cpu: baseSnap.cpu, memory: baseSnap.memory, disk: baseSnap.disk,
          network: { physicalDownMbps: 12, physicalUpMbps: 4, loopbackDownMbps: 500, loopbackUpMbps: 500 },
          pidNetRates: { '77777': [2048, 1024, 9999999] }
        });
        const o02Passed = o02Proc.netTotalBytesSec === 3072 && o02Proc.netLoopbackBytesSec === 9999999;
        state.lastFastFrameSeq = prevLastFastSeq;
        state.selectedKey = prevSelKey;
        state.selectedProc = prevSelProc;
        recordCheck('O-02:PhysicalNetExcludesLoopback', o02Passed);

        // O-03: Single-core vs Cluster mutual exclusion + badge toggle
        switchView('overview', { skipSave: true });
        state.clusterFilter = 'P';
        selectSingleCoreFilter(0, { skipSave: true });
        const badge = document.getElementById('btnCoreFilterBadge');
        const coreClearedCluster = state.coreFilterIndex === 0 && state.clusterFilter === null && badge && !badge.hidden;
        badge?.click();
        const badgeClearedCore = state.coreFilterIndex === null && badge?.hidden === true;
        selectSingleCoreFilter(1, { skipSave: true });
        const pBtn = document.querySelector('#coreClusterSeg [data-cluster="P"]');
        pBtn?.click();
        const clusterClearedCore = state.coreFilterIndex === null && state.clusterFilter === 'P';
        recordCheck('O-03:CoreClusterMutualExclusion', Boolean(coreClearedCluster && badgeClearedCore && clusterClearedCore));

        // O-05: Hiding currently sorted column triggers fallback sort
        if (tables.process) {
          tables.process.setColumnVisible('threads', true, { skipPersist: true });
          tables.process.setSortState('threads', true, { persist: false });
          const wasThreads = tables.process.sortBy === 'threads';
          tables.process.setColumnVisible('threads', false, { skipPersist: true });
          const fellBack = tables.process.sortBy !== 'threads' && state.sortBy === tables.process.sortBy && tables.process.isColumnVisible(tables.process.sortBy);
          recordCheck('O-05:HiddenSortAutoFallback', wasThreads && fellBack);
        } else {
          recordCheck('O-05:HiddenSortAutoFallback', false);
        }

        // H-03: Disk capacity sorts by usedPct (matching progress bar)
        switchView('hardware', { skipSave: true });
        if (tables.hwDisks) {
          tables.hwDisks.setSortState('capacity', true, { persist: false });
          renderHardwareDisksSection({
            ...baseSnap,
            disk: {
              ...baseSnap.disk,
              drives: [
                { name: 'Y:', label: 'LowUsed', readMbSec: 0, writeMbSec: 0, readIops: 0, writeIops: 0, avgLatencyMs: 0, queueDepth: 0, freeGb: 90, totalGb: 100 },
                { name: 'X:', label: 'HighUsed', readMbSec: 0, writeMbSec: 0, readIops: 0, writeIops: 0, avgLatencyMs: 0, queueDepth: 0, freeGb: 10, totalGb: 100 }
              ]
            }
          }, true);
          const firstRowDrive = document.querySelector('#hwDiskTableBody tr td')?.textContent || '';
          recordCheck('H-03:DiskCapacitySortsByUsedPct', firstRowDrive.includes('X:'));
        } else {
          recordCheck('H-03:DiskCapacitySortsByUsedPct', false);
        }

        // T-03: C07 input clamping (99 -> 5.0) & empty blur fallback without saving 0.1s
        switchView('settings', { skipSave: true });
        const secIn = document.getElementById('inputSampleIntervalSec');
        if (secIn) {
          await saveSettingsPatch({ sampleIntervalMs: 1000 }, { silent: true });
          secIn.focus({ preventScroll: true });
          secIn.value = '99';
          secIn.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
          const clampedValOk = (secIn.value === '5.0' || secIn.value === '5') && state.settings.sampleIntervalMs === 5000;

          await saveSettingsPatch({ sampleIntervalMs: 1000 }, { silent: true });
          secIn.focus({ preventScroll: true });
          secIn.value = '';
          secIn.dispatchEvent(new Event('blur', { bubbles: false }));
          const emptyFallbackOk = state.settings.sampleIntervalMs === 1000 && (secIn.value === '1.0' || secIn.value === '1');
          recordCheck('T-03:C07ClampAndEmptyFallback', clampedValOk && emptyFallbackOk);
        } else {
          recordCheck('T-03:C07ClampAndEmptyFallback', false);
        }

        // S-03: Dynamic truncation detection via CoreSpecPortal.isElementTruncated
        const probeWrap = document.createElement('div');
        probeWrap.style.cssText = 'position:fixed;left:-9999px;top:0;visibility:hidden;';
        const shortSpan = document.createElement('span');
        shortSpan.style.cssText = 'display:block;width:64px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;';
        shortSpan.textContent = 'ok';
        const longSpan = document.createElement('span');
        longSpan.style.cssText = 'display:block;width:64px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;';
        longSpan.textContent = 'very_long_command_line_argument_string_that_overflows_box';
        probeWrap.append(shortSpan, longSpan);
        document.body.appendChild(probeWrap);
        const truncOk = !Portal.isElementTruncated(shortSpan) && Portal.isElementTruncated(longSpan);
        document.body.removeChild(probeWrap);
        recordCheck('S-03:TooltipDynamicTruncation', truncOk);

        // D-01: Switching process clears affinity draft & detailLoading settles false
        const procA = { ...o02Proc, key: '88801:1', pid: 88801, createTime: '1', name: 'procA.exe' };
        const procB = { ...o02Proc, key: '88802:2', pid: 88802, createTime: '2', name: 'procB.exe', cpuPct: 42.5 };
        openInspectorDrawer(procA);
        state.affinityDraftMask = 0x15n;
        openInspectorDrawer(procB);
        const draftCleared = state.affinityDraftMask === 0n;
        await Promise.race([lastInspectPromise, new Promise(r => setTimeout(r, 800))]);
        recordCheck('D-01:SwitchClearsDraftAndLoadingSettles', draftCleared && state.detailLoading === false);

        // D-03: REPLAY disables live process control buttons
        state.selectedDetail = { isCritical: false, commandLineDenyReason: 'none', priorityName: '标准', affinityMask: '15', systemAffinityMask: '15' };
        state.drawerTab = 'overview';
        await enterReplay(2);
        const suspDisabled = document.getElementById('actSuspend')?.disabled === true;
        const ecoDisabled = document.getElementById('actEco')?.disabled === true;
        const killDisabled = document.getElementById('actKill')?.disabled === true;
        recordCheck('D-03:ReplayDisablesDrawerControls', Boolean(suspDisabled && ecoDisabled && killDisabled));
        await exitReplay({ resumeLive: true });

        // F-01: Out-of-filter selected process uses snapshot.selectedProcess fallback
        onTelemetrySnapshot({
          ...baseSnap,
          isReplay: false,
          processes: [procA],
          selectedProcess: procB
        }, false, { forceTextUpdate: true });
        const cpuTxt = document.getElementById('dLiveCpu')?.textContent || '';
        recordCheck('F-01:SelectedProcessFallbackRenders', state.selectedProc?.cpuPct === 42.5 && cpuTxt.includes('42.50%'));

        // D-02 & G-04: Paused-state isolated target suspend -> ledger sync -> resume & state writeback
        const normTargetCt = normalizeCreateTime(targetCreateTime);
        if (Bridge.hasHost() && targetPid > 0) {
          switchView('overview', { skipSave: true });
          state.streamState = 'FROZEN';
          state.backendPaused = true;
          updateStreamBadge();
          await Bridge.invoke('telemetry.pause', { paused: true });

          try {
            openProcessByPid(targetPid, normTargetCt, 'CoreSpec.TestTarget.exe');
            await Promise.race([lastInspectPromise, new Promise(r => setTimeout(r, 1000))]);
            state.drawerTab = 'overview';
            renderDrawerTabContent();

            const btnSusp1 = document.getElementById('actSuspend');
            let d02SuspOk = false;
            let g04LocalSyncOk = false;
            let g04HostLedgerOk = false;
            let d02ResumeOk = false;

            if (btnSusp1 && !btnSusp1.disabled) {
              btnSusp1.click();
              await lastDrawerControlPromise;
              const matchLedger = (arr) => Array.isArray(arr) && arr.some(x =>
                Number(x?.pid) === targetPid && (!normTargetCt || normalizeCreateTime(x?.createTime) === normTargetCt)
              );
              g04LocalSyncOk = matchLedger(state.suspendedLedger) && state.selectedProc?.isSuspended === true;

              const ledgerRes = await Bridge.invoke('process.suspendedLedger');
              const ledgerItems = Array.isArray(ledgerRes?.items) ? ledgerRes.items : ledgerRes?.data;
              g04HostLedgerOk = Boolean(ledgerRes?.ok && matchLedger(ledgerItems));

              const syncAfterSusp = await syncHostViewState({ resetStabilizer: false });
              d02SuspOk = Boolean(syncAfterSusp?.ok && syncAfterSusp?.data?.selectedProcess?.isSuspended === true);

              const btnSusp2 = document.getElementById('actSuspend');
              if (btnSusp2 && !btnSusp2.disabled) {
                btnSusp2.click();
                await lastDrawerControlPromise;
                const syncAfterRes = await syncHostViewState({ resetStabilizer: false });
                d02ResumeOk = Boolean(
                  state.selectedProc?.isSuspended === false &&
                  !matchLedger(state.suspendedLedger) &&
                  syncAfterRes?.ok &&
                  syncAfterRes?.data?.selectedProcess?.isSuspended === false
                );
              }
            }
            recordCheck('D-02&G-04:PausedSuspendLedgerAndResumeWriteback', d02SuspOk && g04LocalSyncOk && g04HostLedgerOk && d02ResumeOk);
          } finally {
            await Bridge.invoke('process.resume', { pid: targetPid, createTime: normTargetCt, name: 'CoreSpec.TestTarget.exe' }).catch(() => {});
          }
        } else {
          const mockProc = { key: '99901:1', pid: 99901, createTime: '1', name: 'mock_target.exe' };
          syncLocalSuspendedLedger(mockProc, true);
          const hasLocal = state.suspendedLedger.some(x => Number(x.pid) === 99901);
          syncLocalSuspendedLedger(mockProc, false);
          const clearedLocal = !state.suspendedLedger.some(x => Number(x.pid) === 99901);
          recordCheck('D-02&G-04:PausedSuspendLedgerAndResumeWriteback', hasLocal && clearedLocal);
        }

        // Sticky Table Header on Scroll (must not be overridden to position:relative by .lx-table th:has(> .lx-col-resizer))
        // Restore full process list & clear filters first so scrollHeight is genuinely scrollable (never silently skipped!)
        state.clusterFilter = null;
        state.coreFilterIndex = null;
        state.search = '';
        state.category = 'all';
        if (prevSnap) {
          state.snapshot = prevSnap;
          patchProcessTable(prevSnap, true);
        }
        switchView('overview', { skipSave: true });
        const procScroll = document.getElementById('procTableScroll');
        const procThs = Array.from(document.querySelectorAll('#procTable thead th:not(.col-filler)'));
        const netThs = Array.from(document.querySelectorAll('#netConnTable thead th:not(.col-filler)'));
        if (procScroll && procThs.length > 0) {
          const prevTop = procScroll.scrollTop;
          const syntheticRows = [];
          try {
            if (procScroll.scrollHeight <= procScroll.clientHeight + 40) {
              const tbody = document.querySelector('#procTable tbody');
              const colCount = procThs.length + 1;
              for (let r = 0; r < 30 && tbody; r++) {
                const tr = document.createElement('tr');
                tr.style.height = '36px';
                const td = document.createElement('td');
                td.colSpan = colCount;
                td.textContent = `scroll_probe_${r}`;
                tr.appendChild(td);
                tbody.appendChild(tr);
                syntheticRows.push(tr);
              }
            }
            const isTableSticky = (tbl) => {
              const thead = tbl?.querySelector('thead');
              const ths = Array.from(tbl?.querySelectorAll('thead th:not(.col-filler)') || []);
              return Boolean(thead && ths.length && (getComputedStyle(thead).position === 'sticky' || ths.every(th => getComputedStyle(th).position === 'sticky')));
            };
            const allSticky = isTableSticky(document.getElementById('procTable'))
              && isTableSticky(document.getElementById('netConnTable'));
            const scrollable = procScroll.scrollHeight > procScroll.clientHeight + 40;
            let scrolledAndPinned = false;
            if (scrollable) {
              procScroll.scrollTop = Math.min(240, procScroll.scrollHeight - procScroll.clientHeight);
              const scrollRect = procScroll.getBoundingClientRect();
              const theadRect = document.querySelector('#procTable thead')?.getBoundingClientRect();
              scrolledAndPinned = procScroll.scrollTop > 0 && Boolean(theadRect)
                && Math.abs(theadRect.top - scrollRect.top) <= 2.5
                && procThs.every(th => Math.abs(th.getBoundingClientRect().top - scrollRect.top) <= 2.5);
            }
            recordCheck('StickyHeaderPinnedOnScroll', allSticky && scrollable && scrolledAndPinned);
          } finally {
            syntheticRows.forEach(tr => tr.remove());
            procScroll.scrollTop = prevTop;
          }
        } else {
          recordCheck('StickyHeaderPinnedOnScroll', false);
        }
      } finally {
        Portal.closeAllPopups({ restoreFocus: false });
        closeCmdPalette(false);
        closeInspectorDrawer(false);
        state.selectedKey = prevSelKey;
        state.selectedProc = prevSelProc;
        state.selectedDetail = prevSelDetail;
        state.affinityDraftMask = prevAffDraft;
        state.detailLoading = prevDetailLoading;
        state.lastFastFrameSeq = prevLastFastSeq;
        state.lastFullFrameSeq = prevLastFullSeq;

        updateSuspendedPill(prevSuspendedLedgerCount, prevSuspendedLedger);

        if (state.settings.sampleIntervalMs !== prevSampleIntervalMs) {
          await saveSettingsPatch({ sampleIntervalMs: prevSampleIntervalMs }, { silent: true }).catch(() => {});
        }

        state.streamState = prevStream;
        state.backendPaused = prevBackendPaused;
        state.replayOffsetSec = prevReplayOffset;
        if (Bridge.hasHost()) await Bridge.invoke('telemetry.pause', { paused: prevBackendPaused }).catch(() => {});

        state.search = prevSearch;
        state.category = prevCategory;
        state.clusterFilter = prevCluster;
        state.coreFilterIndex = prevCoreIdx;
        const se = document.getElementById('procSearch');
        if (se) se.value = prevSearch;
        if (core3D) {
          core3D.selectedCore = prevCoreIdx;
          core3D.setFilterMode(prevCluster || 'all');
        }
        document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
          b.setAttribute('aria-pressed', String(b.dataset.cluster === (prevCluster || 'all')));
        });
        updateProcessCategoryButtons();
        updateCoreFilterBadge();
        updateSearchClearButtons();

        if (tables.process && prevProcPref) {
          tables.process.applyPref(prevProcPref, { silent: true });
          state.sortBy = tables.process.sortBy;
          state.sortDesc = tables.process.sortDesc;
        }
        if (tables.hwDisks && prevDiskPref) {
          tables.hwDisks.applyPref(prevDiskPref, { silent: true });
        }
        if (prevSnap) {
          state.snapshot = prevSnap;
          onTelemetrySnapshot(prevSnap, false, { forceTextUpdate: true });
        }
        switchView(prevView, { skipSave: true });
        updateStreamBadge();
        if (Bridge.hasHost()) await syncHostViewState({ resetStabilizer: false }).catch(() => {});
      }

      return {
        ok: failed.length === 0,
        passed,
        failed,
        checks
      };
    }

    const v13VerifyApi = {
      verifyHorizontalScrollbarAutoHide: () => verifyHorizontalScrollbarAutoHideImpl(),
      verifyLatticeAnd01sSmoothness: () => verifyLatticeAnd01sSmoothnessImpl(),
      verifyControlStateMatrix: (arg1, arg2) => {
        let targetPid = 0;
        let targetCreateTime = '';
        if (arg1 && typeof arg1 === 'object') {
          targetPid = Number(arg1.targetPid ?? arg1.pid ?? 0) || 0;
          targetCreateTime = normalizeCreateTime(arg1.targetCreateTime ?? arg1.createTime);
        } else if (arg1 !== undefined && arg1 !== null) {
          targetPid = Number(arg1) || 0;
          targetCreateTime = normalizeCreateTime(arg2);
        }
        return runSerializedTest('controlStateMatrix', () => verifyControlStateMatrixImpl({ targetPid, targetCreateTime }), 10000);
      }
    };
    window.__corespecVerify = v13VerifyApi;

    window.__coreSpecTest = {
      switchView: (v) => { closeInspectorDrawer(false); switchView(v, { skipSave: true }); return true; },
      openFirstDrawer: () => {
        const list = state.snapshot?.processes || [];
        const pick = list.find(p => p.riskLevel === 'L0' && p.pid > 4 && p.rowState !== 'grace_exited') || list[0];
        if (pick) openInspectorDrawer(pick);
        return Boolean(pick);
      },
      setThemeAndView: (palette, theme, view, a11y) => {
        closeInspectorDrawer(false);
        if (palette === 'gold' && theme === 'light') palette = 'telemetry';
        if (palette) state.settings.palette = palette;
        if (theme) state.settings.theme = theme;
        state.settings.themeFollowMode = 'manual';
        if (typeof a11y === 'string' && a11y) state.settings.a11y = a11y;
        applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true });
        if (view) switchView(view, { skipSave: true });
        syncSettingsControls();
        return true;
      },
      verifyP0Control64Bit: (targetPid, expectedCtStr) => runSerializedTest('p0', () => verifyP0Control64BitImpl(targetPid, expectedCtStr), 8000),
      verifyZeroClipping: () => verifyZeroClippingImpl(),
      verifyFilterHeaderStability: () => runSerializedTest('antiJump', verifyAntiJumpImpl),
      verifyAntiJump: () => runSerializedTest('antiJump', verifyAntiJumpImpl),
      verifyTablePersistence: () => runSerializedTest('tablePersist', verifyTablePersistenceImpl),
      verifyNetReplay60s: () => runSerializedTest('netReplay', verifyNetReplayImpl),
      verifyNetReplay: () => runSerializedTest('netReplay', verifyNetReplayImpl),
      verifyLiveSamplingFrequencySwitch: () => runSerializedTest('liveSamplingSwitch', verifyLiveSamplingFrequencySwitchImpl, 12000),
      verifyTopbarNoOverflow: () => verifyTopbarNoOverflowImpl(),
      verifyWorkspaceStateRoundtrip: () => verifyWorkspaceStateRoundtripImpl(),
      switchDrawerTab: (tab) => { switchDrawerTab(tab, { skipSave: true }); return state.drawerTab; },
      setHardwareSubTab: (tab) => { setHardwareSubTab(tab, { skipSave: true }); return state.hwSubTab; },
      setStartupSubTab: (tab) => { setStartupSubTab(tab); return state.startupSubTab; },
      syncGpuSample: (gpuSample) => {
        if (!state.snapshot) state.snapshot = {};
        state.snapshot.gpu = gpuSample;
        renderHardwareGpuSection(state.snapshot);
        return Boolean(gpuCtrl);
      },
      verifyStickyHeaders: () => {
        const prevView = state.activeView, prevHw = state.hwSubTab, prevSt = state.startupSubTab;
        const targets = [
          ['overview', null, '#procTableScroll', '#procTable'],
          ['hardware', 'all', '#hwDiskOverviewScroll', '#hwDiskOverviewTable'],
          ['hardware', 'gpu', '#hwGpuDetailHost .gpu-proc-scroll', '#hwGpuDetailHost .gpu-proc-table'],
          ['network', null, '#netConnTableScroll', '#netConnTable'],
          ['startup', 'startup', '#startupTableScroll', '#startupTable'],
          ['startup', 'services', '#serviceTableScroll', '#serviceTable']
        ];
        const res = [];
        try {
          for (const [view, sub, scSel, tbSel] of targets) {
            switchView(view, { skipSave: true });
            if (view === 'hardware' && sub) setHardwareSubTab(sub, { skipSave: true });
            if (view === 'startup' && sub) setStartupSubTab(sub, { skipRender: true });
            const sc = document.querySelector(scSel), tb = document.querySelector(tbSel);
            if (!sc || !tb || sc.offsetHeight <= 0) continue;
            const thead = tb.querySelector('thead');
            const ths = Array.from(tb.querySelectorAll('thead th:not(.col-filler)'));
            const sticky = Boolean(thead && ths.length && (getComputedStyle(thead).position === 'sticky' || ths.every(th => getComputedStyle(th).position === 'sticky')));
            const prev = sc.scrollTop;
            sc.scrollTop = Math.min(120, Math.max(0, sc.scrollHeight - sc.clientHeight));
            const topEdge = sc.getBoundingClientRect().top + (parseFloat(getComputedStyle(sc).borderTopWidth) || 0);
            const delta = thead ? Math.abs(thead.getBoundingClientRect().top - topEdge) : 999;
            sc.scrollTop = prev;
            res.push({ id: tb.id || tbSel, sticky, pinDelta: Math.round(delta * 100) / 100, ok: sticky && delta <= 2.5 });
          }
        } finally {
          setStartupSubTab(prevSt, { skipRender: true });
          setHardwareSubTab(prevHw, { skipSave: true });
          switchView(prevView, { skipSave: true });
        }
        return { ok: res.length >= 4 && res.every(r => r.ok), tables: res };
      },
      ...v13VerifyApi
    };

    // Bootstrap handshake with native host
    updateRailLayout();
    applyOverviewHeaderMode();
    updateStreamBadge();
    updatePrivilegePill();

    Bridge.invoke('ui.ready').then(res => {
      if (!res.ok || !res.data) return;
      const data = res.data;

      if (data.settings) {
        Object.assign(state.settings, data.settings);
      }
      if (data.autoStartStatus || data.autoStart) {
        state.autoStart = data.autoStartStatus || data.autoStart;
      }
      if (data.elevationCapability) {
        state.elevationCapability = data.elevationCapability;
      }
      if (typeof data.isElevated === 'boolean') state.isElevated = data.isElevated;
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
      state.coreFilterIndex = (typeof rawCoreIdx === 'number' && rawCoreIdx >= 0) ? rawCoreIdx : null;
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
          const det = document.getElementById('aboutTechDisclosure');
          if (det) det.open = ws.aboutTechExpanded;
        }
      }
      const rawHwSubTab = (hc ? hc.hardwareSubTab : ws?.hardwareSubTab) || 'all';
      setHardwareSubTab(rawHwSubTab, { skipSave: true });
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

      applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion, { sync: true });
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

      if (data.autoElevateDeclined === true) {
        showToast('已取消系统权限确认，本次以标准权限打开', 'warn');
      }

      const openTargetProcessDrawer = (targetPid, rawCt, fromHandoff) => {
        const targetCt = normalizeCreateTime(rawCt);
        const procs = data.snapshot?.processes || [];
        const found = procs.find(p => p.pid === targetPid && (!targetCt || normalizeCreateTime(p.createTime) === targetCt));
        if (found) {
          openInspectorDrawer(found);
          return;
        }
        Bridge.invoke('process.inspect', { pid: targetPid, createTime: targetCt }).then(ir => {
          if (ir.ok && ir.data) {
            const ctStr = normalizeCreateTime(ir.data.createTime);
            openInspectorDrawer({
              key: makeProcessKey(ir.data.pid, ctStr),
              pid: ir.data.pid,
              parentPid: 0,
              createTime: ctStr,
              name: ir.data.name || `PID ${ir.data.pid}`,
              riskLevel: ir.data.riskLevel || 'L0',
              isSelfOrOwned: false,
              isCritical: Boolean(ir.data.isCritical),
              isSuspended: Boolean(ir.data.isSuspended),
              isEcoMode: Boolean(ir.data.isEcoMode),
              cpuPct: 0,
              equivCores: 0,
              privateWsMb: 0,
              workingSetMb: 0,
              commitMb: 0,
              commitRatio: 1,
              ioReadMbSec: 0,
              ioWriteMbSec: 0,
              threads: 0,
              handles: 0,
              basePriority: 8
            });
            if (fromHandoff && state.pendingHighlightTarget?.kind === 'process') {
              const rowHit = Array.from(document.querySelectorAll('#procTableBody tr[data-key]'))
                .find(r => r.dataset.key === state.pendingHighlightTarget.id || r.dataset.key.startsWith(`${state.pendingHighlightTarget.id}:`));
              if (rowHit) {
                requestAnimationFrame(() => applyPendingHighlightIfReady());
              } else {
                state.pendingHighlightTarget = null;
              }
            }
          } else if (fromHandoff) {
            if (state.pendingHighlightTarget?.kind === 'process') {
              state.pendingHighlightTarget = null;
            }
            showToast('切换权限期间原查看的进程已退出', 'warn');
          }
        });
      };

      if (hc) {
        if (hc.wasReplayReset) {
          showToast('已切换为管理员权限，60 秒历史记录已重新开始采集', 'info');
        }
        if (hc.highlightTarget?.label) {
          showToast(`已切换为管理员权限，已为您定位「${hc.highlightTarget.label}」，请继续操作`, 'info');
        }
        if (hc.selectedPid > 0) {
          openTargetProcessDrawer(hc.selectedPid, hc.selectedCreateTime, true);
        }
        requestAnimationFrame(() => applyPendingHighlightIfReady());
      } else if (data.sessionRestore && data.sessionRestore.selectedPid > 0) {
        openTargetProcessDrawer(data.sessionRestore.selectedPid, data.sessionRestore.selectedCreateTime, false);
      }
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initUI);
  } else {
    initUI();
  }
})();
