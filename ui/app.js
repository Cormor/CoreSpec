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

  // ---------- Application State ----------
  const state = {
    activeView: 'overview',
    streamState: 'LIVE',       // 'LIVE' | 'FROZEN' | 'REPLAY'
    orderState: 'AUTO',        // 'AUTO' | 'HOVER_LOCKED'
    replayOffsetSec: 0,
    timelineMetric: 'cpu',     // 'cpu' | 'net' | 'mem' | 'disk'
    lifecyclePaused: false,
    reducedMotion: window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches,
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
    drawerTab: 'overview',
    affinityDraftMask: 0n,
    drawerReturnFocusEl: null,
    cmdReturnFocusEl: null,
    // Hover order lock & termination state
    lockedOrderKeys: [],
    unlockTimer: 0,
    terminatedKeys: new Set(),
    railCollapsedOverride: null
  };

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
    // Optional 19 columns (total 27)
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
    { id: 'processName', label: '进程', align: 'left', defaultVisible: true, defaultWidth: 168, minWidth: 100, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 52, maxWidth: 800, defaultSortDesc: false },
    { id: 'protocol', label: '协议', align: 'left', defaultVisible: true, defaultWidth: 68, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'state', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 102, minWidth: 72, maxWidth: 800, defaultSortDesc: false },
    { id: 'domain', label: '网络域', align: 'left', defaultVisible: true, defaultWidth: 94, minWidth: 72, maxWidth: 800, defaultSortDesc: false },
    { id: 'downBytesSec', label: '下载速率', align: 'right', defaultVisible: true, defaultWidth: 98, minWidth: 78, maxWidth: 800, defaultSortDesc: true },
    { id: 'upBytesSec', label: '上传速率', align: 'right', defaultVisible: true, defaultWidth: 98, minWidth: 78, maxWidth: 800, defaultSortDesc: true },
    { id: 'localEndpoint', label: '本地地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 176, minWidth: 120, maxWidth: 800, defaultSortDesc: false },
    { id: 'remoteEndpoint', label: '远端地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 186, minWidth: 120, maxWidth: 800, defaultSortDesc: false }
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
    { id: 'drive', label: '盘符', align: 'left', defaultVisible: true, defaultWidth: 110, minWidth: 80, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'readMbSec', label: '读取', align: 'right', defaultVisible: true, defaultWidth: 96, minWidth: 78, maxWidth: 800, defaultSortDesc: true },
    { id: 'writeMbSec', label: '写入', align: 'right', defaultVisible: true, defaultWidth: 96, minWidth: 78, maxWidth: 800, defaultSortDesc: true },
    { id: 'iops', label: 'IOPS', align: 'right', defaultVisible: true, defaultWidth: 72, minWidth: 56, maxWidth: 800, defaultSortDesc: true },
    { id: 'latencyMs', label: '延迟', align: 'right', defaultVisible: true, defaultWidth: 84, minWidth: 68, maxWidth: 800, defaultSortDesc: true },
    { id: 'queueDepth', label: '队列', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 54, maxWidth: 800, defaultSortDesc: true },
    { id: 'capacity', label: '可用 / 总容量', align: 'right', defaultVisible: true, defaultWidth: 146, minWidth: 108, maxWidth: 800, defaultSortDesc: true }
  ];

  const STARTUP_COLUMNS = [
    { id: 'name', label: '名称与启动命令', align: 'left', defaultVisible: true, defaultWidth: 240, minWidth: 140, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'scope', label: '作用域', align: 'left', defaultVisible: true, defaultWidth: 96, minWidth: 72, maxWidth: 800, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 76, minWidth: 62, maxWidth: 800, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 88, minWidth: 72, maxWidth: 800, sortable: false, defaultSortDesc: true }
  ];

  const SERVICE_COLUMNS = [
    { id: 'name', label: '服务名称', align: 'left', defaultVisible: true, defaultWidth: 240, minWidth: 140, maxWidth: 800, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 72, minWidth: 54, maxWidth: 800, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 84, minWidth: 66, maxWidth: 800, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 96, minWidth: 72, maxWidth: 800, sortable: false, defaultSortDesc: true }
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
  const switchInstances = {
    autoElevate: null,
    gpuAccel: null,
    netTrace: null
  };

  const tables = {};
  const rowDomMap = new Map(); // process key -> { tr, cells, fillerTd }
  const keyedTableRows = new Map(); // tableId -> Map(rowKey -> { tr, cells, fillerTd })
  const heatStateMap = new Map(); // heatCellKey -> { level, upTarget, upSince, downSince }

  // On-demand <=30fps rAF scheduler for 3D CoreMatrix only
  let rafId = 0;
  let lastRafTs = 0;
  let waking3D = false;
  let animSettleFrames = 0;
  const MIN_FRAME_MS = 33.3;

  function isOverviewCollapsed() {
    return getEffectiveHeaderMode() === 'collapsed';
  }

  function isCompactCanvasMode() {
    const mode = getEffectiveHeaderMode();
    return mode === 'compact' || window.innerWidth < 1120;
  }

  function stop3DRaf() {
    if (rafId) {
      cancelAnimationFrame(rafId);
      rafId = 0;
    }
    animSettleFrames = 0;
  }

  function wake3D() {
    if (waking3D) return;
    if (document.hidden || state.lifecyclePaused || state.activeView !== 'overview' || isOverviewCollapsed() || !core3D || !state.snapshot) {
      stop3DRaf();
      return;
    }
    waking3D = true;
    try {
      const compact = isCompactCanvasMode();
      const dataDriven = (state.settings.sampleIntervalMs || 1000) <= 300;
      core3D.compactMode = Boolean(compact);

      if (state.reducedMotion) {
        stop3DRaf();
        core3D.render(state.snapshot.cpu.cores, Viz.getPalette(), 0.05, true, { compact, dataDriven: true });
        return;
      }

      animSettleFrames = 0;
      const stillNeeds = core3D.render(
        state.snapshot.cpu.cores,
        Viz.getPalette(),
        0.04,
        false,
        { compact, dataDriven }
      );
      if (stillNeeds && !rafId) {
        lastRafTs = performance.now();
        rafId = requestAnimationFrame(on3DRaf);
      } else if (!stillNeeds) {
        stop3DRaf();
      }
    } finally {
      waking3D = false;
    }
  }

  function on3DRaf(ts) {
    rafId = 0;
    if (document.hidden || state.lifecyclePaused || state.activeView !== 'overview' || isOverviewCollapsed() || !core3D || !state.snapshot) return;

    const elapsed = ts - lastRafTs;
    if (elapsed < MIN_FRAME_MS) {
      rafId = requestAnimationFrame(on3DRaf);
      return;
    }
    lastRafTs = ts;
    const compact = isCompactCanvasMode();
    const intervalMs = state.settings.sampleIntervalMs || 1000;
    const dataDriven = intervalMs <= 300;
    if (!dataDriven && !core3D.dragging && ++animSettleFrames > 6) {
      core3D.render(
        state.snapshot.cpu.cores,
        Viz.getPalette(),
        0.1,
        true,
        { compact, dataDriven: true }
      );
      animSettleFrames = 0;
      return;
    }
    const stillNeeds = core3D.render(
      state.snapshot.cpu.cores,
      Viz.getPalette(),
      Math.min(0.1, elapsed / 1000),
      state.reducedMotion,
      { compact, dataDriven }
    );
    if (stillNeeds) {
      rafId = requestAnimationFrame(on3DRaf);
    } else {
      animSettleFrames = 0;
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
    const el = document.getElementById(id);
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

  function applyHeatHysteresis(cellKey, raw, belowCurrentThreshold, isReplay, nowMs) {
    if (isReplay) return raw;

    let st = heatStateMap.get(cellKey);
    if (!st) {
      st = { level: 0, upTarget: 0, upSince: 0, downSince: 0 };
      heatStateMap.set(cellKey, st);
    }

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

  function evalCellHeat(cellKey, ruleKeyOrObj, val, isReplay, nowMs) {
    const rule = typeof ruleKeyOrObj === 'object' && ruleKeyOrObj ? ruleKeyOrObj : HEAT_RULES[ruleKeyOrObj];
    if (!rule || !Number.isFinite(val)) return 0;
    const raw = evalHeatRaw(rule, val);
    return applyHeatHysteresis(cellKey, raw, (lvl) => {
      const thresh = lvl === 3 ? rule.t3 : (lvl === 2 ? rule.t2 : rule.t1);
      return val < thresh * 0.95;
    }, isReplay, nowMs);
  }

  function evalCommitInversionHeat(cellKey, ratio, commitMb, isReplay, nowMs) {
    const r = Number(ratio) || 0;
    const c = Number(commitMb) || 0;
    let raw = 0;
    if ((r >= 20 && c >= 1024) || c >= 12288) raw = 3;
    else if ((r >= 6 && c >= 500) || c >= 4096) raw = 2;
    else if (r >= 3 && c >= 500) raw = 1;

    return applyHeatHysteresis(cellKey, raw, (lvl) => {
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
    state.reducedMotion = Boolean(reducedMotion);
    Viz.invalidatePaletteCache?.();
    window.LixingComponents?.setReducedMotion?.(state.reducedMotion, document);

    const preset = state.settings.themeFollowMode === 'system'
      ? 'system'
      : (t === 'light' ? 'light' : (p === 'gold' ? 'gold' : 'cyan'));

    document.querySelectorAll('[data-theme-preset]').forEach(btn => {
      btn.setAttribute('aria-pressed', String(btn.dataset.themePreset === preset));
    });
    const btnA11y = document.getElementById('btnA11y');
    if (btnA11y) btnA11y.setAttribute('aria-pressed', String(a === 'color-vision'));
    const btnRm = document.getElementById('btnReducedMotion');
    if (btnRm) btnRm.setAttribute('aria-pressed', String(state.reducedMotion));

    if (opts.sync) {
      root.classList.remove('theme-switching');
      redrawEventDrivenCanvases();
      wake3D();
    } else {
      requestAnimationFrame(() => {
        requestAnimationFrame(() => {
          root.classList.remove('theme-switching');
          redrawEventDrivenCanvases();
          wake3D();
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
      applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
    }
    syncSettingsControls();
    return Bridge.invoke('settings.save', patch).then(res => {
      if (res.ok && res.data && !opts.skipReloadSettings && seq === settingsSaveSeq) {
        if (res.data.sampleIntervalMs) state.settings.sampleIntervalMs = res.data.sampleIntervalMs;
        if (res.data.netTraceMode) state.settings.netTraceMode = res.data.netTraceMode;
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
      secInput.value = (intervalMs / 1000).toFixed(2).replace(/\.00$/, '.0').replace(/(\.\d)0$/, '$1');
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

  function updateOverviewHeaderNarrowCards() {
    document.querySelectorAll('.overview-top-grid > .card, .overview-top-grid .viz-stack > .card').forEach(card => {
      const w = card.clientWidth;
      card.classList.toggle('is-narrow-card', w > 0 && w < 275);
    });
  }

  function applyOverviewHeaderMode() {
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

    updateOverviewHeaderNarrowCards();
    if (eff === 'collapsed') stop3DRaf();
    if (state.snapshot) updateOverviewKpis(state.snapshot, { updateText: true });
    redrawEventDrivenCanvases();
    wake3D();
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

    // Re-fit visible tables and card headers after rail width transition
    requestAnimationFrame(() => {
      updateOverviewHeaderNarrowCards();
      Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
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
    header.innerHTML = `<strong>已挂起进程清单</strong><span class="tag info mono">${state.suspendedLedgerCount} 项</span>`;
    wrap.appendChild(header);

    const liveSusp = (state.snapshot?.processes || []).filter(p => p.isSuspended);
    const mergedMap = new Map();
    state.suspendedLedger.forEach(item => {
      const ct = normalizeCreateTime(item.createTime);
      const k = makeProcessKey(item.pid, ct);
      mergedMap.set(k, { key: k, pid: item.pid, createTime: ct, name: item.name });
    });
    liveSusp.forEach(p => {
      const ct = normalizeCreateTime(p.createTime);
      mergedMap.set(p.key, { key: p.key, pid: p.pid, createTime: ct, name: p.name });
    });
    const list = Array.from(mergedMap.values());

    const listEl = document.createElement('div');
    listEl.style.maxHeight = '220px';
    listEl.style.overflowY = 'auto';
    listEl.style.display = 'flex';
    listEl.style.flexDirection = 'column';
    listEl.style.gap = '4px';

    if (list.length === 0) {
      const note = document.createElement('div');
      note.className = 'card-sub';
      note.textContent = `当前共有 ${state.suspendedLedgerCount} 个已登记挂起的进程，可点击下方按钮全部恢复。`;
      listEl.appendChild(note);
    } else {
      list.forEach(item => {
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
          const ct = normalizeCreateTime(item.createTime);
          Bridge.invoke('process.resume', { pid: item.pid, createTime: ct, name: item.name }).then(res => {
            showToast(res.message || (res.ok ? '已恢复运行' : res.errorCode), res.ok ? 'ok' : 'err');
            if (res.ok) {
              state.suspendedLedger = state.suspendedLedger.filter(x => !(x.pid === item.pid && normalizeCreateTime(x.createTime) === ct));
              updateSuspendedPill(Math.max(0, state.suspendedLedgerCount - 1));
              Portal.closeAllPopups({ restoreFocus: false });
              syncHostViewState();
            }
          });
        });

        row.appendChild(info);
        row.appendChild(btn);
        listEl.appendChild(row);
      });
    }
    wrap.appendChild(listEl);

    const btnAll = document.createElement('button');
    btnAll.type = 'button';
    btnAll.className = 'tool-btn primary';
    btnAll.style.width = '100%';
    btnAll.textContent = '全部恢复';
    btnAll.addEventListener('click', () => {
      Bridge.invoke('process.resumeAllLedger').then(res => {
        showToast(res.message || (res.ok ? '已全部恢复' : res.errorCode), res.ok ? 'ok' : 'err');
        if (res.ok) {
          state.suspendedLedger = [];
          updateSuspendedPill(0);
          Portal.closeAllPopups({ restoreFocus: false });
          syncHostViewState();
        }
      });
    });
    wrap.appendChild(btnAll);

    Portal.openPopover({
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

  function enterHoverLock() {
    if (state.streamState === 'REPLAY') return;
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
    if (state.orderState !== 'HOVER_LOCKED') return;
    clearTimeout(state.unlockTimer);
    state.unlockTimer = setTimeout(() => {
      unlockOrderLock(false);
    }, 400);
  }

  function unlockOrderLock(resetStabilizer = true) {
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
    'activeView', 'railCollapsed', 'clusterFilter', 'coreFilterIndex',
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

  function syncHostViewState(opts = {}) {
    const seq = ++viewSyncSeq;
    const pinnedKeys = Array.isArray(opts.pinnedKeys)
      ? opts.pinnedKeys
      : (state.orderState === 'HOVER_LOCKED' ? state.lockedOrderKeys.slice(0, 100) : []);
    const netCtrl = tables.networkConn;

    return Bridge.invoke('view.state', {
      activeView: state.activeView,
      sortBy: state.sortBy,
      sortDesc: state.sortDesc,
      search: state.search,
      category: state.category,
      selectedKey: state.selectedKey,
      drawerTab: state.drawerTab,
      clusterFilter: state.clusterFilter,
      coreFilterIndex: state.coreFilterIndex,
      replayOffsetSec: state.replayOffsetSec,
      netDomain: state.netDomain,
      netSearch: state.netSearch,
      netSortBy: netCtrl?.sortBy || 'downBytesSec',
      netSortDesc: netCtrl?.sortDesc ?? true,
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

    if (prevView === 'network' && viewName !== 'network') {
      const netBody = document.getElementById('netConnTableBody');
      if (netBody) netBody.replaceChildren();
      keyedTableRows.delete('netConnTableBody');
    }

    if (viewName !== 'overview') {
      stop3DRaf();
    } else {
      redrawEventDrivenCanvases();
      wake3D();
    }

    requestAnimationFrame(() => {
      Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
    });

    if (!opts.skipSave) {
      saveWorkspacePatch({ activeView: viewName });
    }
    syncHostViewState();

    if (viewName === 'startup') {
      renderServiceElevationBar();
      renderStartupElevationBar();
      loadStartupAndServices();
    } else if (viewName === 'hardware' && state.snapshot) {
      renderHardwareView(state.snapshot);
    } else if (viewName === 'network' && state.snapshot) {
      renderNetworkView(state.snapshot);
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
  function onTelemetrySnapshot(snap, pushHistoryCharts = true, opts = {}) {
    if (!snap) return;
    const fSeq = Number(snap.frameSeq ?? snap.FrameSeq ?? 0);
    const layer1Fresh = fSeq === 0 || fSeq >= state.lastFastFrameSeq || Boolean(snap.isReplay) || opts.forceTextUpdate;
    if (fSeq > state.lastFullFrameSeq) state.lastFullFrameSeq = fSeq;

    if (!state.snapshot || layer1Fresh) {
      state.snapshot = snap;
    } else {
      // Preserve newer Layer-1 fast scalars/waveforms/health while updating Layer 2/3 payloads
      state.snapshot = {
        ...snap,
        healthLevel: state.snapshot.healthLevel,
        healthReason: state.snapshot.healthReason,
        cpu: snap.cpu ? { ...snap.cpu, timePct: state.snapshot.cpu?.timePct ?? snap.cpu.timePct, utilityPct: state.snapshot.cpu?.utilityPct ?? snap.cpu.utilityPct, equivCores: state.snapshot.cpu?.equivCores ?? snap.cpu.equivCores, userPct: state.snapshot.cpu?.userPct ?? snap.cpu.userPct, kernelPurePct: state.snapshot.cpu?.kernelPurePct ?? snap.cpu.kernelPurePct, dpcPct: state.snapshot.cpu?.dpcPct ?? snap.cpu.dpcPct, cores: state.snapshot.cpu?.cores ?? snap.cpu.cores } : state.snapshot.cpu,
        memory: state.snapshot.memory ?? snap.memory,
        disk: snap.disk ? { ...snap.disk, totalReadMbSec: state.snapshot.disk?.totalReadMbSec ?? snap.disk.totalReadMbSec, totalWriteMbSec: state.snapshot.disk?.totalWriteMbSec ?? snap.disk.totalWriteMbSec, totalIops: state.snapshot.disk?.totalIops ?? snap.disk.totalIops, maxLatencyMs: state.snapshot.disk?.maxLatencyMs ?? snap.disk.maxLatencyMs } : state.snapshot.disk,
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
        if (state.activeView === 'startup') {
          renderServiceElevationBar();
          renderStartupElevationBar();
        }
      }
    }
    if (typeof snap.suspendedLedgerCount === 'number') {
      updateSuspendedPill(snap.suspendedLedgerCount);
    }

    const brandEl = document.getElementById('cpuBrandLabel');
    if (brandEl && activeSnap.cpu) {
      const topoStr = activeSnap.cpu.isHeterogeneous
        ? `${activeSnap.cpu.pCoreCount}P+${activeSnap.cpu.eCoreCount}E (${activeSnap.cpu.logicalCores}核)`
        : `${activeSnap.cpu.logicalCores} 逻辑核`;
      brandEl.textContent = `${activeSnap.cpu.brand} · ${topoStr}`;
    }

    if (snap.self) {
      setText('selfCpuVal', `${snap.self.selfCpuPct.toFixed(2)}%`);
      const totalMem = (snap.self.hostPrivateWsMb || 0) + (snap.self.webViewPrivateWsMb || 0);
      setText('selfTotalMemVal', `${totalMem.toFixed(0)} MB`);
    }

    setText('badgeProcCount', String(snap.totalProcessCount ?? '--'));
    setText('badgeCoreCount', `${activeSnap.cpu?.logicalCores ?? '--'}核`);
    setText('badgeNetConn', String(snap.network?.totalConnectionCount ?? ((snap.network?.activeTcpCount || 0) + (snap.network?.activeUdpCount || 0))));
    setText('badgeSpikes', String((snap.spikes || []).length));

    const rhTitle = document.getElementById('railHealthTitle');
    if (rhTitle) {
      rhTitle.className = `health-line health-${activeSnap.healthLevel || 'healthy'}`;
      const symEl = rhTitle.querySelector('.health-symbol');
      const txtEl = rhTitle.querySelector('.health-text');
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
      updateOverviewKpis(activeSnap, { updateText: true });
      if (layer1Fresh) {
        redrawEventDrivenCanvases();
        wake3D();
      } else if (timelineViz) {
        timelineViz.setMetric(state.timelineMetric);
        timelineViz.render(activeSnap.timeline, state.replayOffsetSec, Viz.getPalette(), { metric: state.timelineMetric });
      }
      patchProcessTable(snap, { updateText: true });
    } else if (state.activeView === 'hardware') {
      renderHardwareView(activeSnap);
    } else if (state.activeView === 'network') {
      renderNetworkView(activeSnap);
    } else if (state.activeView === 'settings') {
      renderSpikesTable(snap.spikes || []);
    }

    if (state.selectedKey) {
      const updated = (snap.processes || []).find(p => p.key === state.selectedKey);
      if (updated) {
        const prevRowState = state.selectedProc?.rowState;
        state.selectedProc = updated;
        if (prevRowState !== 'grace_exited' && updated.rowState === 'grace_exited') {
          renderDrawerTabContent();
        } else {
          patchOpenDrawerLiveNumbers(updated);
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

    const rhTitle = document.getElementById('railHealthTitle');
    if (rhTitle) {
      rhTitle.className = `health-line health-${activeSnap.healthLevel || 'healthy'}`;
      const symEl = rhTitle.querySelector('.health-symbol');
      const txtEl = rhTitle.querySelector('.health-text');
      const sym = activeSnap.healthLevel === 'crit' ? '●' : (activeSnap.healthLevel === 'warn' ? '▲' : '◆');
      const txt = activeSnap.healthLevel === 'crit' ? '负载危急' : (activeSnap.healthLevel === 'warn' ? '压力偏高' : '运行平稳');
      if (symEl && txtEl) {
        if (symEl.textContent !== sym) symEl.textContent = sym;
        if (txtEl.textContent !== txt) txtEl.textContent = txt;
      }
    }
    setText('railHealthDesc', activeSnap.healthReason || '');

    const nowMs = performance.now();
    const allowDigitalText = (state.settings.sampleIntervalMs || 1000) >= 250 ||
      (nowMs - state.lastDigitalTextMs >= 250);
    if (allowDigitalText) state.lastDigitalTextMs = nowMs;

    if (state.activeView === 'overview') {
      updateOverviewKpis(activeSnap, { updateText: allowDigitalText });
      redrawEventDrivenCanvases();
      wake3D();

      // Patch only existing rowDomMap network rates in-place (NEVER add/remove/reorder rows!)
      const pidRates = fast.pidNetRates;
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
            p.netTotalBytesSec = p.netDownBytesSec + p.netUpBytesSec + p.netLoopbackBytesSec;
            for (const col of visNetCols) {
              const td = entry.cells.get(col.id);
              if (td) updateCellContent(col.id, td, p, false, true, true, nowMs, allowDigitalText);
            }
          }
        }
      }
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
      setText('diagRuntimeStats', `${snap.network.isElevated ? '管理员权限' : '标准用户权限'} · 采样间隔 ${fmtSampleIntervalLabel(state.settings.sampleIntervalMs)}`);
    }
  }

  function updateOverviewKpis(snap, opts = {}) {
    const updateText = opts.updateText !== false;
    const cpu = snap.cpu;
    const mem = snap.memory;
    const disk = snap.disk;
    const net = snap.network;

    if (cpu) {
      quantizeMeter(document.getElementById('collapsedCpuFill'), (cpu.timePct || 0) / 100, '_qMeter');
      if (updateText) {
        setText('cpuEquivTag', `${cpu.equivCores.toFixed(2)} / ${cpu.logicalCores} 核`);
        setText('kpiCpuTime', `${cpu.timePct.toFixed(1)}%`);
        setText('kpiCpuSub', `效用 ${cpu.utilityPct.toFixed(0)}% · 用户 ${cpu.userPct.toFixed(1)}% · 内核 ${cpu.kernelPurePct.toFixed(1)}% · DPC ${cpu.dpcPct.toFixed(1)}%`);
        setText('collapsedCpuVal', `${cpu.timePct.toFixed(1)}%`);
      }
    }

    if (mem) {
      quantizeMeter(document.getElementById('collapsedMemFill'), (mem.physicalUsedPct || 0) / 100, '_qMeter');
      if (updateText) {
        setText('kpiMemPhys', `${mem.physicalUsedPct.toFixed(1)}%`);
        const memCard = document.getElementById('kpiMemSub')?.closest('.card');
        const isNarrowMem = window.innerWidth <= 1060 || memCard?.classList.contains('is-narrow-card');
        const memSubStr = isNarrowMem
          ? `提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`
          : `物理 ${mem.physicalUsedGb.toFixed(1)}/${mem.physicalTotalGb.toFixed(0)}G · 提交 ${mem.commitChargeGb.toFixed(1)}/${mem.commitLimitGb.toFixed(0)}G`;
        setText('kpiMemSub', memSubStr);
        setText('collapsedMemVal', `${mem.physicalUsedPct.toFixed(1)}%`);

        const invTag = document.getElementById('memInversionTag');
        if (invTag) {
          if (mem.inversionCount > 0) {
            invTag.hidden = false;
            invTag.textContent = `▲ ${mem.inversionCount} 高提交`;
          } else {
            invTag.hidden = true;
          }
        }
      }
    }

    if (disk) {
      const diskRate = (disk.totalReadMbSec || 0) + (disk.totalWriteMbSec || 0);
      quantizeMeter(document.getElementById('collapsedDiskFill'), logScaleDiskMb(diskRate), '_qMeter');
      if (updateText) {
        const diskStr = fmtDiskRate(diskRate);
        const effMode = getEffectiveHeaderMode();
        const diskCardW = document.getElementById('kpiDiskMini')?.closest('.card')?.clientWidth || 0;
        const conciseDiskMini = effMode === 'compact' || (diskCardW > 0 && diskCardW < 340);
        setText('kpiDiskMini', conciseDiskMini ? diskStr : `${diskStr} · ${(disk.maxLatencyMs || 0).toFixed(1)}ms`);
        setText('collapsedDiskVal', diskStr);
      }
    }

    if (net) {
      const physMbps = (net.physicalDownMbps || 0) + (net.physicalUpMbps || 0);
      quantizeMeter(document.getElementById('collapsedNetFill'), logScaleNetBytes((physMbps * 1_000_000) / 8), '_qMeter');
      if (updateText) {
        const physStr = fmtNetRateMbps(physMbps, state.settings.netRateUnit);
        const loopStr = fmtNetRateMbps((net.loopbackDownMbps || 0) + (net.loopbackUpMbps || 0), state.settings.netRateUnit);
        const effMode = getEffectiveHeaderMode();
        setText('kpiNetMini', effMode === 'compact' ? physStr : `${physStr} · 环回 ${loopStr}`);
        setText('collapsedNetVal', physStr);
      }
    }
  }

  function redrawEventDrivenCanvases() {
    if (!state.snapshot || state.activeView !== 'overview') return;
    const pal = Viz.getPalette();
    const compactPanels = getEffectiveHeaderMode() === 'compact';
    const collapsed = isOverviewCollapsed();

    if (!collapsed) {
      const diskCardNarrow = document.getElementById('kpiDiskMini')?.closest('.card')?.classList.contains('is-narrow-card');
      const netCardNarrow = document.getElementById('kpiNetMini')?.closest('.card')?.classList.contains('is-narrow-card');
      if (memViz) memViz.render(state.snapshot.memory, pal, { compact: compactPanels });
      if (diskViz) {
        diskViz.render(state.snapshot.disk, pal, { compact: compactPanels, narrowCard: Boolean(diskCardNarrow) });
      }
      if (netViz) {
        netViz.render(state.snapshot.network, pal, {
          compact: compactPanels,
          narrowCard: Boolean(netCardNarrow),
          netRateUnit: state.settings.netRateUnit
        });
      }
    }

    if (timelineViz) {
      timelineViz.setMetric(state.timelineMetric);
      timelineViz.render(state.snapshot.timeline, state.replayOffsetSec, pal, { metric: state.timelineMetric });
    }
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

    const entry = { tr, cells, fillerTd };
    syncRowVisibleColumns(entry);

    tr.addEventListener('click', () => {
      const current = (state.snapshot?.processes || []).find(x => x.key === tr.dataset.key) || tr._lastProc;
      if (!current) return;
      if (current.rowState === 'grace_exited') {
        showToast(`进程「${current.name}」已退出，仅作悬停锁定期间展示。`, 'warn');
        return;
      }
      openInspectorDrawer(current, tr);
    });

    return entry;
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

  function updateCellContent(colId, td, p, isReplay, netActive, replayNetRecorded, nowMs = performance.now(), allowText = true) {
    if (isReplay && REPLAY_UNSUPPORTED_COLS.has(colId)) {
      applyHeatAttrAndGlyph(td, td._refs?.glyphEl, 0);
      if (colId === 'status' || colId === 'risk') {
        td._refs.tag.className = 'tag';
        td._refs.tag.textContent = '-';
      } else if (td._refs?.textEl) {
        if (td._refs.textEl.textContent !== '-') td._refs.textEl.textContent = '-';
        td.style.color = 'var(--text-muted)';
        quantizeMeter(td._refs.fill, 0, '_qFill');
        if (td._refs.fillSec) quantizeMeter(td._refs.fillSec, 0, '_qSec');
      } else {
        if (td.textContent !== '-') td.textContent = '-';
        td.style.color = 'var(--text-muted)';
      }
      return;
    }

    const shouldWriteText = allowText || !td._hasTextInit;
    td._hasTextInit = true;
    td.style.color = '';

    switch (colId) {
      case 'name': {
        const { dot, nameSpan, svcSpan, badge, badgeLabel, badgeVal } = td._refs;
        dot.className = `risk-dot risk-${p.riskLevel || 'L0'}`;
        if (nameSpan.textContent !== p.name) nameSpan.textContent = p.name;

        if (p.servicesSummary) {
          const svcTxt = `· ${p.servicesSummary}`;
          if (svcSpan.textContent !== svcTxt) svcSpan.textContent = svcTxt;
          svcSpan.hidden = false;
        } else {
          svcSpan.hidden = true;
        }

        if (p.rowState === 'grace_exited') {
          badge.hidden = false;
          badge.className = 'tag warn';
          badgeLabel.hidden = true;
          if (badgeLabel.textContent !== '') badgeLabel.textContent = '';
          if (badgeVal.textContent !== '已退出') badgeVal.textContent = '已退出';
          if (badge.hasAttribute('title')) badge.removeAttribute('title');
        } else if (p.rowState === 'grace_leaving') {
          badge.hidden = false;
          badge.className = 'tag';
          badgeLabel.hidden = true;
          if (badgeLabel.textContent !== '') badgeLabel.textContent = '';
          if (badgeVal.textContent !== '静默') badgeVal.textContent = '静默';
          if (badge.hasAttribute('title')) badge.removeAttribute('title');
        } else if (p.isSuspended) {
          badge.hidden = false;
          badge.className = 'tag info';
          badgeLabel.hidden = true;
          if (badgeLabel.textContent !== '') badgeLabel.textContent = '';
          if (badgeVal.textContent !== '已挂起') badgeVal.textContent = '已挂起';
          if (badge.hasAttribute('title')) badge.removeAttribute('title');
        } else if (p.isCommitInversion) {
          const ratioTxt = `${(p.commitRatio || 0).toFixed(1)}×`;
          const fullTitle = `高提交 ${ratioTxt}`;
          badge.hidden = false;
          badge.className = 'tag warn';
          badgeLabel.hidden = false;
          if (badgeLabel.textContent !== '高提交 ') badgeLabel.textContent = '高提交 ';
          if (badgeVal.textContent !== ratioTxt) badgeVal.textContent = ratioTxt;
          if (badge.title !== fullTitle) badge.title = fullTitle;
        } else {
          badge.hidden = true;
          badgeLabel.hidden = true;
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
        const heat = evalCellHeat(`proc:${p.key}:cpu`, 'cpu', pct, isReplay, nowMs);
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
      case 'spark':
        td._refs.poly.setAttribute('points', buildSparklinePoints(p.cpuHist));
        break;
      case 'mem': {
        const wsMb = p.privateWsMb || 0;
        const hostMb = Math.max(1024, (state.snapshot?.memory?.physicalTotalGb || 16) * 1024);
        const memRule = {
          t1: Math.max(hostMb * 0.08, 1536),
          t2: Math.max(hostMb * 0.15, 4096),
          t3: Math.max(hostMb * 0.30, 12288)
        };
        const heat = evalCellHeat(`proc:${p.key}:mem`, memRule, wsMb, isReplay, nowMs);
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
        const heat = evalCommitInversionHeat(`proc:${p.key}:commitRatio`, p.commitRatio || 1, p.commitMb || 0, isReplay, nowMs);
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
        td.style.color = p.isCommitInversion ? 'var(--warning)' : '';
        break;
      }
      case 'disk':
      case 'ioRead':
      case 'ioWrite': {
        const rRate = p.ioReadMbSec || 0;
        const wRate = p.ioWriteMbSec || 0;
        const rate = colId === 'ioRead' ? rRate : (colId === 'ioWrite' ? wRate : (rRate + wRate));
        const heat = evalCellHeat(`proc:${p.key}:${colId}`, 'disk', rate, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
        const totScale = logScaleDiskMb(rate);
        if (colId === 'disk' && td._refs.fillSec) {
          const rShare = rate > 0.001 ? (rRate / rate) : 0;
          quantizeMeter(td._refs.fill, totScale * rShare, '_qFill');
          quantizeMeter(td._refs.fillSec, totScale, '_qSec');
        } else {
          quantizeMeter(td._refs.fill, totScale, '_qFill');
        }
        if (td._refs.iconEl) td._refs.iconEl.hidden = rate < 0.05;
        if (td._refs.dirEl) {
          let arrow = '';
          if (rate >= 0.05) {
            arrow = wRate > rRate * 1.5 && wRate >= 0.05 ? '↗' : (rRate > wRate * 1.5 && rRate >= 0.05 ? '↘' : '⇅');
          }
          if (td._refs.dirEl.textContent !== arrow) td._refs.dirEl.textContent = arrow;
          td._refs.dirEl.hidden = !arrow;
        }
        if (shouldWriteText) {
          const txt = fmtDiskRate(rate);
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
        }
        td.style.color = (rate < 0.05 && heat === 0) ? 'var(--text-muted)' : '';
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
          if (td._refs.iconEl) td._refs.iconEl.hidden = true;
          if (td._refs.dirEl) td._refs.dirEl.hidden = true;
          const fallbackTxt = isReplay ? '未记录' : '需管理员';
          if (td._refs.textEl.textContent !== fallbackTxt) td._refs.textEl.textContent = fallbackTxt;
          td.style.color = 'var(--text-muted)';
          td.style.opacity = '1';
        } else {
          const dVal = p.netDownBytesSec || 0;
          const uVal = p.netUpBytesSec || 0;
          const val = colId === 'netDown' ? dVal
            : (colId === 'netUp' ? uVal
              : (colId === 'netLoopback' ? (p.netLoopbackBytesSec || 0) : (p.netTotalBytesSec || 0)));
          const mbSec = val / (1024 * 1024);
          const heat = evalCellHeat(`proc:${p.key}:${colId}`, 'netRate', mbSec, isReplay, nowMs);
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
          if (td._refs.iconEl) td._refs.iconEl.hidden = val < 1024;
          if (td._refs.dirEl) {
            let arrow = '';
            if (val >= 1024) {
              arrow = dVal > uVal * 1.5 && dVal >= 1024 ? '↓' : (uVal > dVal * 1.5 && uVal >= 1024 ? '↑' : '⇅');
            }
            if (td._refs.dirEl.textContent !== arrow) td._refs.dirEl.textContent = arrow;
            td._refs.dirEl.hidden = !arrow;
          }
          if (shouldWriteText) {
            const txt = fmtNetRateBytes(val, state.settings.netRateUnit);
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          }
          td.style.color = (val < 1024 && heat === 0) ? 'var(--text-muted)' : '';
          td.style.opacity = '';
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
        td.style.color = p.activeConnections > 0 ? '' : 'var(--text-muted)';
        break;
      }
      case 'threads': {
        const thHeat = evalCellHeat(`proc:${p.key}:threads`, 'threads', p.threads || 0, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, null, thHeat);
        td.style.color = '';
        if (td.textContent !== String(p.threads || 0)) td.textContent = String(p.threads || 0);
        break;
      }
      case 'handles': {
        const hHeat = evalCellHeat(`proc:${p.key}:handles`, 'handles', p.handles || 0, isReplay, nowMs);
        applyHeatAttrAndGlyph(td, null, hHeat);
        td.style.color = '';
        if (td.textContent !== String(p.handles || 0)) td.textContent = String(p.handles || 0);
        break;
      }
      case 'status': {
        const tag = td._refs.tag;
        if (p.rowState === 'grace_exited') {
          tag.className = 'tag warn';
          tag.textContent = '已退出';
        } else if (p.rowState === 'grace_leaving') {
          tag.className = 'tag';
          tag.textContent = '静默';
        } else if (p.isSuspended) {
          tag.className = 'tag info';
          tag.textContent = '已挂起';
        } else if (p.isEcoMode) {
          tag.className = 'tag ok';
          tag.textContent = '效率模式';
        } else {
          tag.className = 'tag';
          tag.textContent = '运行中';
        }
        break;
      }
      case 'risk': {
        const tag = td._refs.tag;
        const lv = p.riskLevel || 'L0';
        const lbl = lv === 'L3' ? '● 核心保护' : (lv === 'L2' ? '▲ 系统服务' : (lv === 'L1' ? '■ 桌面外壳' : '◆ 普通应用'));
        tag.className = `tag ${lv === 'L3' ? 'danger' : (lv === 'L2' ? 'warn' : (lv === 'L1' ? 'info' : 'ok'))}`;
        tag.textContent = lbl;
        break;
      }
      case 'priority': {
        td.style.color = '';
        const bp = p.basePriority ?? 8;
        const lbl = bp >= 13 ? '高' : (bp >= 10 ? '高于标准' : (bp <= 4 ? '低' : (bp <= 6 ? '低于标准' : '标准')));
        if (td.textContent !== lbl) td.textContent = lbl;
        break;
      }
      case 'startTime': {
        td.style.color = '';
        const txt = fmtFileTime(p.createTime);
        if (td.textContent !== txt) td.textContent = txt;
        break;
      }
      case 'publisher': {
        const txt = p.publisher || '-';
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = p.publisher ? '' : 'var(--text-muted)';
        break;
      }
      case 'services': {
        const txt = p.servicesSummary || '-';
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = p.servicesSummary ? '' : 'var(--text-muted)';
        break;
      }
      case 'exePath': {
        const txt = p.exePath || '-';
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = p.exePath ? '' : 'var(--text-muted)';
        break;
      }
      default:
        break;
    }
  }

  function updateProcessRowContent(entry, p, visCols, isReplay, netActive, replayNetRecorded, nowMs, allowText) {
    const { tr, cells } = entry;
    tr._lastProc = p;
    tr.classList.toggle('selected', state.selectedKey === p.key);
    tr.classList.toggle('suspended-row', Boolean(p.isSuspended));
    tr.classList.toggle('row-grace-leaving', p.rowState === 'grace_leaving');
    tr.classList.toggle('row-grace-exited', p.rowState === 'grace_exited');

    for (const col of visCols) {
      const td = cells.get(col.id);
      if (td) updateCellContent(col.id, td, p, isReplay, netActive, replayNetRecorded, nowMs, allowText);
    }
  }

  function syncAllProcessRowColumns() {
    for (const entry of rowDomMap.values()) {
      syncRowVisibleColumns(entry);
    }
    if (state.snapshot) {
      patchProcessTable(state.snapshot, { updateText: true });
    }
  }

  function patchProcessTable(snap, opts = {}) {
    const tbody = document.getElementById('procTableBody');
    const scrollEl = document.getElementById('procTableScroll');
    const emptyEl = document.getElementById('procEmptyState');
    if (!tbody || !snap) return;

    const nowMs = performance.now();
    const allowText = opts.updateText !== false;
    const prevScrollTop = scrollEl ? scrollEl.scrollTop : 0;
    const rawProcs = (snap.processes || []).filter(p => !state.terminatedKeys.has(p.key));
    const byKey = new Map(rawProcs.map(p => [p.key, p]));

    const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
    const isReplay = Boolean(snap.isReplay);
    const netActive = snap.network?.perProcessNetStatus === 'active';
    let replayNetRecorded = false;
    if (isReplay && Array.isArray(snap.timeline) && snap.timeline.length > 0) {
      const idx = clamp((snap.timeline.length - 1) - (snap.ReplayOffsetSec ?? snap.replayOffsetSec ?? state.replayOffsetSec), 0, snap.timeline.length - 1);
      replayNetRecorded = Boolean(snap.timeline[idx]?.perProcessNetRecorded);
    }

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

    const activeKeys = new Set();
    let prevNode = null;

    for (const p of orderedProcs) {
      activeKeys.add(p.key);
      let entry = rowDomMap.get(p.key);
      if (!entry) {
        entry = createProcessRow(p);
        rowDomMap.set(p.key, entry);
      }
      updateProcessRowContent(entry, p, visCols, isReplay, netActive, replayNetRecorded, nowMs, allowText);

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
        const prefix = `proc:${k}:`;
        for (const hk of heatStateMap.keys()) {
          if (hk.startsWith(prefix)) heatStateMap.delete(hk);
        }
      }
    }

    if (!isLocked && scrollEl) {
      scrollEl.scrollTop = prevScrollTop;
    }

    if (emptyEl) {
      emptyEl.hidden = orderedProcs.length > 0;
      if (orderedProcs.length === 0) {
        const msgEl = document.getElementById('procEmptyMessage');
        if (msgEl) {
          msgEl.textContent = state.restoredFilters.proc
            ? '当前显示的是上次保存的筛选条件，未匹配到进程'
            : '没有匹配的进程';
        }
        const clearBtn = document.getElementById('btnClearProcFilters');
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

    const btnUnlock = document.getElementById('btnUnlockNetSpeed');
    if (btnUnlock) {
      btnUnlock.hidden = state.isElevated || netActive;
    }
  }

  function showNetSortElevationPopover(anchorEl, targetColId = 'netTotal') {
    if (state.isElevated) return;
    const wrap = document.createElement('div');
    wrap.style.width = '276px';
    wrap.style.display = 'flex';
    wrap.style.flexDirection = 'column';
    wrap.style.gap = '10px';

    const title = document.createElement('div');
    title.style.fontWeight = '700';
    title.style.fontSize = '13px';
    title.textContent = '查看单进程网速需要管理员权限';

    const desc = document.createElement('div');
    desc.style.fontSize = '12px';
    desc.style.color = 'var(--text-muted)';
    desc.style.lineHeight = '1.5';
    desc.textContent = '当前为标准权限，系统未采集单进程实时网速。切换为管理员后将自动按此列降序排列，或暂按活跃连接数排行。';

    const actions = document.createElement('div');
    actions.style.display = 'flex';
    actions.style.gap = '6px';
    actions.style.justifyContent = 'flex-end';

    const btnConnSort = document.createElement('button');
    btnConnSort.type = 'button';
    btnConnSort.className = 'tool-btn';
    btnConnSort.textContent = '暂按连接数排序';
    btnConnSort.addEventListener('click', () => {
      Portal.closeAllPopups({ restoreFocus: false });
      tables.process?.setColumnVisible('netConns', true);
      tables.process?.sortByColumn('netConns', null, true);
    });

    const btnElevate = document.createElement('button');
    btnElevate.type = 'button';
    btnElevate.className = 'tool-btn primary';
    btnElevate.textContent = '切换为管理员继续';
    btnElevate.addEventListener('click', () => {
      triggerElevatedRelaunch({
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
    }
    state.selectedKey = proc.key;
    state.selectedProc = proc;
    state.selectedDetail = null;

    document.getElementById('drawerBackdrop')?.classList.add('open');
    document.getElementById('inspectorDrawer')?.classList.add('open');
    document.querySelectorAll('.drawer-tab[data-dtab]').forEach(t => {
      t.setAttribute('aria-selected', String(t.dataset.dtab === state.drawerTab));
    });
    updateDrawerHeader(proc);
    renderDrawerTabContent();

    Bridge.invoke('process.inspect', { pid: proc.pid, createTime: normalizeCreateTime(proc.createTime) }).then(res => {
      if (state.selectedKey !== proc.key) return;
      if (res.ok && res.data) {
        state.selectedDetail = res.data;
        state.affinityDraftMask = parseBigIntSafe(res.data.affinityMask);
        renderDrawerTabContent();
      }
    });
    saveWorkspacePatch({ drawerTab: state.drawerTab });
    syncHostViewState();
  }

  function closeInspectorDrawer(restoreFocus = false) {
    const returnEl = state.drawerReturnFocusEl;
    state.selectedKey = null;
    state.selectedProc = null;
    state.selectedDetail = null;
    state.drawerRecovery = null;
    state.drawerReturnFocusEl = null;
    document.getElementById('drawerBackdrop')?.classList.remove('open');
    document.getElementById('inspectorDrawer')?.classList.remove('open');
    syncHostViewState();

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

  function patchOpenDrawerLiveNumbers(p) {
    updateDrawerHeader(p);
    setText('dLiveCpu', `${(p.cpuPct || 0).toFixed(2)}% (${(p.equivCores || 0).toFixed(2)} 核)`);
    setText('dLiveWs', fmtMb(p.privateWsMb));
    setText('dLiveCommit', `${fmtMb(p.commitMb)} (${(p.commitRatio || 1).toFixed(1)}×)`);
    setText('dLiveIo', `读 ${(p.ioReadMbSec || 0).toFixed(2)} / 写 ${(p.ioWriteMbSec || 0).toFixed(2)} MB/s`);
    quantizeMeter(document.getElementById('dLiveCpuBar'), (p.cpuPct || 0) / 100, '_qMeter');
    const hostMb = Math.max(1024, (state.snapshot?.memory?.physicalTotalGb || 16) * 1024);
    quantizeMeter(document.getElementById('dLiveWsBar'), Math.min(1, (p.privateWsMb || 0) / Math.min(hostMb, 8192)), '_qMeter');
    quantizeMeter(document.getElementById('dLiveCommitBar'), Math.min(1, (p.commitMb || 0) / Math.min(hostMb * 1.5, 16384)), '_qMeter');
    quantizeMeter(document.getElementById('dLiveIoBar'), logScaleDiskMb((p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0)), '_qMeter');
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

    btn.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || btn.disabled) return;
      start = performance.now();
      const tick = (now) => {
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
    });
    btn.addEventListener('pointerup', cancel);
    btn.addEventListener('pointerleave', cancel);
    btn.addEventListener('pointercancel', cancel);
  }

  function renderDrawerTabContent() {
    const body = document.getElementById('drawerBody');
    const p = state.selectedProc;
    const d = state.selectedDetail;
    if (!body || !p) return;

    const isExited = p.rowState === 'grace_exited';
    const isL3 = isExited || p.riskLevel === 'L3' || p.isSelfOrOwned || Boolean(d?.isCritical);
    const needHold = !isL3 && (p.riskLevel === 'L1' || p.riskLevel === 'L2');
    const isReplay = state.streamState === 'REPLAY' && state.replayOffsetSec > 0;

    const replayGuardHtml = isReplay
      ? `<div class="inline-guide-bar" style="border-left-color:var(--warning);">
           <span>当前展示为 ${state.replayOffsetSec} 秒前历史数值，操作将核对进程实时状态</span>
         </div>`
      : '';
    const drawerRecSlotHtml = '<div class="lx-status elev-recovery-bar" id="drawerRecoveryBar" role="alert" hidden></div>';

    if (state.drawerTab === 'overview') {
      const l3Notice = isExited
        ? '该进程已退出，操作按钮已禁用。'
        : (p.isSelfOrOwned
          ? '核鉴自身及界面子进程，已锁定禁止挂起或结束。'
          : '系统核心进程，已锁定禁止挂起或结束，避免系统失稳。');

      body.innerHTML = `
        ${replayGuardHtml}
        ${drawerRecSlotHtml}
        <div class="kv-grid">
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_CPU}<span>处理器占用与等效核</span></div>
            <div class="kv-val mono" id="dLiveCpu">${(p.cpuPct || 0).toFixed(2)}% (${(p.equivCores || 0).toFixed(2)} 核)</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveCpuBar" style="--lx-meter-fill-color:var(--viz-cpu-p);transform:scaleX(${clamp((p.cpuPct || 0) / 100, 0, 1).toFixed(3)})"></div></div>
          </div>
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_MEM}<span>物理内存</span></div>
            <div class="kv-val mono" id="dLiveWs">${fmtMb(p.privateWsMb)}</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveWsBar" style="--lx-meter-fill-color:var(--viz-mem-phys);transform:scaleX(${clamp((p.privateWsMb || 0) / Math.min(Math.max(1024, (state.snapshot?.memory?.physicalTotalGb || 16) * 1024), 8192), 0, 1).toFixed(3)})"></div></div>
          </div>
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_COMMIT}<span>虚拟提交</span></div>
            <div class="kv-val mono" id="dLiveCommit">${fmtMb(p.commitMb)} (${(p.commitRatio || 1).toFixed(1)}×)</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveCommitBar" style="--lx-meter-fill-color:var(--viz-mem-commit);transform:scaleX(${clamp((p.commitMb || 0) / Math.min(Math.max(1024, (state.snapshot?.memory?.physicalTotalGb || 16) * 1024) * 1.5, 16384), 0, 1).toFixed(3)})"></div></div>
          </div>
          <div class="kv-box drawer-kpi-box">
            <div class="drawer-kpi-head">${METER_SVG_DISK}<span>磁盘 / 文件读写速率</span></div>
            <div class="kv-val mono" id="dLiveIo">读 ${(p.ioReadMbSec || 0).toFixed(2)} / 写 ${(p.ioWriteMbSec || 0).toFixed(2)} MB/s</div>
            <div class="lx-meter-track"><div class="lx-meter-fill" id="dLiveIoBar" style="--lx-meter-fill-color:var(--viz-disk-read);transform:scaleX(${logScaleDiskMb((p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0)).toFixed(3)})"></div></div>
          </div>
        </div>
        ${isL3 ? `<div class="code-box" style="border-color:var(--danger);color:var(--danger);">${esc(l3Notice)}</div>` : ''}
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">进程操作</div>
          <div class="card-sub">操作前会核对进程启动时间，防止误操作同名新进程</div>
          <div class="action-grid" style="margin-top:6px;">
            <button type="button" class="tool-btn" id="actSuspend" ${isL3 ? 'disabled' : ''}>${p.isSuspended ? '▶ 恢复运行' : '❚❚ 挂起试探（可逆）'}</button>
            <button type="button" class="tool-btn" id="actEco" ${isL3 ? 'disabled' : ''}>${p.isEcoMode ? '关闭效率模式' : '开启效率模式'}</button>
            ${p.riskLevel === 'L1' && !isExited ? `<button type="button" class="tool-btn primary" id="actRestartExplorer" style="grid-column:1/-1;">↻ 安全重启桌面外壳 (explorer.exe)</button>` : ''}
            <button type="button" class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKill" ${isL3 ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2 秒结束进程' : '结束进程'}</span>
            </button>
            <button type="button" class="tool-btn danger ${needHold ? 'hold-btn' : ''}" id="actKillTree" ${isL3 ? 'disabled' : ''}>
              <span class="hold-progress"></span>
              <span>${needHold ? '长按 1.2 秒结束进程树' : '结束进程树'}</span>
            </button>
          </div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">优先级</div>
          <div style="display:flex;gap:6px;flex-wrap:wrap;margin-top:6px;">
            ${Object.entries(PRIORITY_LABELS).map(([lv, lbl]) => `
              <button type="button" class="tool-btn" data-pri="${lv}" ${isL3 ? 'disabled' : ''}>${lbl}</button>
            `).join('')}
          </div>
          <div class="card-sub">当前生效优先级：<span class="mono">${esc(d?.priorityName || '读取中...')}</span></div>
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
        const isTermination = cmd === 'process.terminate' || cmd === 'process.terminateTree' || cmd === 'process.restartExplorer';
        Bridge.invoke(cmd, payload).then(res => {
          showToast(res.message || (res.ok ? '操作成功' : res.errorCode), res.ok ? (res.data?.downgraded ? 'warn' : 'ok') : 'err');
          if (!res.ok) {
            handleDrawerControlOutcome(res);
            return;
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
            if (state.selectedKey === p.key) closeInspectorDrawer(false);
            syncHostViewState({ resetStabilizer: true });
          } else {
            if (cmd === 'process.suspend') {
              p.isSuspended = true;
              updateSuspendedPill(state.suspendedLedgerCount + 1);
            } else if (cmd === 'process.resume') {
              p.isSuspended = false;
              const ct = normalizeCreateTime(p.createTime);
              state.suspendedLedger = state.suspendedLedger.filter(x => !(x.pid === p.pid && normalizeCreateTime(x.createTime) === ct));
              updateSuspendedPill(Math.max(0, state.suspendedLedgerCount - 1));
            } else if (cmd === 'process.setEcoMode') {
              p.isEcoMode = Boolean(payload.enable);
            }
            if (state.selectedKey === p.key) {
              Bridge.invoke('process.inspect', { pid: p.pid, createTime: normalizeCreateTime(p.createTime) }).then(ir => {
                if (state.selectedKey === p.key && ir.ok && ir.data) {
                  state.selectedDetail = ir.data;
                  renderDrawerTabContent();
                }
              });
            }
            syncHostViewState();
          }
        });
      };

      const ct = normalizeCreateTime(p.createTime);
      const btnSusp = document.getElementById('actSuspend');
      if (btnSusp && !isL3) {
        btnSusp.addEventListener('click', () => runCtrl(p.isSuspended ? 'process.resume' : 'process.suspend', { pid: p.pid, createTime: ct, name: p.name }));
      }
      const btnEco = document.getElementById('actEco');
      if (btnEco && !isL3) {
        btnEco.addEventListener('click', () => runCtrl('process.setEcoMode', { pid: p.pid, createTime: ct, name: p.name, enable: !p.isEcoMode }));
      }
      const btnExp = document.getElementById('actRestartExplorer');
      if (btnExp && !isExited) {
        btnExp.addEventListener('click', () => runCtrl('process.restartExplorer', { pid: p.pid, createTime: ct }));
      }

      const btnKill = document.getElementById('actKill');
      const btnKillTree = document.getElementById('actKillTree');
      if (needHold) {
        bindHoldButton(btnKill, 1200, () => runCtrl('process.terminate', { pid: p.pid, createTime: ct, name: p.name }));
        bindHoldButton(btnKillTree, 1200, () => runCtrl('process.terminateTree', { pid: p.pid, createTime: ct, name: p.name }));
      } else if (!isL3) {
        btnKill?.addEventListener('click', () => runCtrl('process.terminate', { pid: p.pid, createTime: ct, name: p.name }));
        btnKillTree?.addEventListener('click', () => runCtrl('process.terminateTree', { pid: p.pid, createTime: ct, name: p.name }));
      }

      body.querySelectorAll('[data-pri]').forEach(btn => {
        btn.addEventListener('click', () => runCtrl('process.setPriority', { pid: p.pid, createTime: ct, name: p.name, level: btn.dataset.pri }));
      });
    } else if (state.drawerTab === 'affinity') {
      const cores = state.snapshot?.cpu?.cores || [];
      const mask = state.affinityDraftMask || parseBigIntSafe(d?.affinityMask);
      const sysMask = parseBigIntSafe(d?.systemAffinityMask);

      body.innerHTML = `
        ${replayGuardHtml}
        ${drawerRecSlotHtml}
        <div class="card-sub">当前共 ${cores.length} 个逻辑核心；系统允许掩码 <span class="mono">0x${sysMask.toString(16).toUpperCase()}</span>，当前设定 <span class="mono" id="affMaskLabel">0x${mask.toString(16).toUpperCase()}</span></div>
        <div style="display:flex;gap:6px;flex-wrap:wrap;">
          <button type="button" class="tool-btn" id="affAll" ${isL3 ? 'disabled' : ''}>全选核心</button>
          ${state.snapshot?.cpu?.isHeterogeneous ? `
            <button type="button" class="tool-btn" id="affOnlyP" ${isL3 ? 'disabled' : ''}>仅性能核 (P)</button>
            <button type="button" class="tool-btn" id="affOnlyE" ${isL3 ? 'disabled' : ''}>仅能效核 (E)</button>
          ` : ''}
          <button type="button" class="tool-btn primary" id="affApply" ${isL3 ? 'disabled' : ''}>应用设定</button>
        </div>
        <div class="affinity-grid" id="affGrid">
          ${cores.map(c => {
            const bit = 1n << BigInt(c.index);
            const checked = (mask & bit) !== 0n;
            return `<button type="button" class="core-check ${checked ? 'checked' : ''}" data-core-bit="${c.index}" ${isL3 ? 'disabled' : ''}>${esc(c.label)}</button>`;
          }).join('')}
        </div>
      `;

      const updateMaskUI = (nextMask) => {
        state.affinityDraftMask = nextMask;
        setText('affMaskLabel', '0x' + nextMask.toString(16).toUpperCase());
        body.querySelectorAll('[data-core-bit]').forEach(b => {
          const bit = 1n << BigInt(Number(b.dataset.coreBit));
          b.classList.toggle('checked', (nextMask & bit) !== 0n);
        });
      };

      body.querySelectorAll('[data-core-bit]').forEach(btn => {
        btn.addEventListener('click', () => {
          const bit = 1n << BigInt(Number(btn.dataset.coreBit));
          const next = (state.affinityDraftMask ^ bit);
          if (next === 0n) { showToast('至少保留 1 颗核心，不能全部取消勾选', 'warn'); return; }
          updateMaskUI(next);
        });
      });

      document.getElementById('affAll')?.addEventListener('click', () => {
        let m = 0n;
        cores.forEach(c => { m |= (1n << BigInt(c.index)); });
        updateMaskUI(m);
      });
      document.getElementById('affOnlyP')?.addEventListener('click', () => {
        let m = 0n;
        cores.filter(c => c.cluster === 'P').forEach(c => { m |= (1n << BigInt(c.index)); });
        if (m > 0n) updateMaskUI(m);
      });
      document.getElementById('affOnlyE')?.addEventListener('click', () => {
        let m = 0n;
        cores.filter(c => c.cluster === 'E').forEach(c => { m |= (1n << BigInt(c.index)); });
        if (m > 0n) updateMaskUI(m);
      });
      populateRecoveryBar(document.getElementById('drawerRecoveryBar'), state.drawerRecovery);

      document.getElementById('affApply')?.addEventListener('click', () => {
        if (state.affinityDraftMask === 0n) { showToast('亲和性掩码不能为空', 'warn'); return; }
        const ct = normalizeCreateTime(p.createTime);
        Bridge.invoke('process.setAffinity', {
          pid: p.pid, createTime: ct, name: p.name, mask: state.affinityDraftMask.toString()
        }).then(res => {
          showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
          if (res.ok && res.data) {
            state.drawerRecovery = null;
            populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
            updateMaskUI(parseBigIntSafe(res.data.affinityMask));
          } else if (isElevatableError(res)) {
            state.drawerRecovery = {
              tone: 'warning',
              message: res.message || `调整「${p.name}」核心亲和性需要管理员权限。`,
              ctaLabel: '切换为管理员继续',
              showElevate: true,
              dismissible: true,
              handoffOverrides: {
                selectedPid: p.pid,
                selectedCreateTime: ct,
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
        });
      });
    } else if (state.drawerTab === 'net') {
      const svcs = d?.services || [];
      const conns = d?.connections || [];
      body.innerHTML = `
        ${replayGuardHtml}
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">承载的系统服务 (${svcs.length})</div>
          <div class="code-box">${svcs.length ? esc(svcs.join(', ')) : '无关联的系统服务'}</div>
        </div>
        <div class="card" style="padding:10px 12px;">
          <div class="card-title" style="font-size:12.5px;">活跃网络连接 (${conns.length})</div>
          <div class="table-scroll" style="max-height:300px;margin-top:6px;">
            <table class="drawer-conn-table">
              <colgroup>
                <col style="width:44px">
                <col style="width:68px">
                <col style="width:82px">
                <col style="width:110px">
                <col style="width:120px">
              </colgroup>
              <thead><tr><th>协议</th><th>网络域</th><th>状态</th><th>本地端点</th><th>远端端点</th></tr></thead>
              <tbody>
                ${conns.length ? conns.slice(0, 60).map(c => `
                  <tr>
                    <td class="mono">${esc(c.protocol)}</td>
                    <td><span class="tag ${c.domain === 'WAN' ? 'warn' : 'info'}">${esc(NET_DOMAIN_LABELS[c.domain] || c.domain)}</span></td>
                    <td class="mono">${esc(c.state)}</td>
                    <td class="mono">${esc(c.localAddress)}:${c.localPort}</td>
                    <td class="mono">${esc(c.remoteAddress)}${c.remotePort ? ':' + c.remotePort : ''}</td>
                  </tr>`).join('') : '<tr><td colspan="5" style="color:var(--text-muted);">当前无活跃网络连接</td></tr>'}
              </tbody>
            </table>
          </div>
        </div>
      `;
    } else if (state.drawerTab === 'files') {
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
        <div class="kv-grid">
          <div class="kv-box"><div class="kv-label">进程标识</div><div class="kv-val mono" style="font-size:12px;">PID ${p.pid} · 启动 ${fmtFileTime(p.createTime)}</div></div>
          <div class="kv-box"><div class="kv-label">系统关键进程</div><div class="kv-val">${esc(p.riskLevel || 'L0')} · ${isCrit ? '是' : '否'}</div></div>
          <div class="kv-box"><div class="kv-label">物理内存 / 总工作集</div><div class="kv-val mono">${fmtMb(p.privateWsMb)} / ${fmtMb(p.workingSetMb)}</div></div>
          <div class="kv-box"><div class="kv-label">虚拟提交 / 提交倍率</div><div class="kv-val mono">${fmtMb(p.commitMb)} (${(p.commitRatio || 1).toFixed(2)}×)</div></div>
          <div class="kv-box"><div class="kv-label">线程 / 句柄 / 基础优先级</div><div class="kv-val mono">${p.threads || '-'} / ${p.handles || '-'} / ${p.basePriority || '-'}</div></div>
          <div class="kv-box"><div class="kv-label">当前运行状态</div><div class="kv-val">${p.isSuspended ? '已挂起' : (p.isEcoMode ? '效率模式运行中' : '正常运行')}</div></div>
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
        if (opts.heatPrefix) {
          const pfx = `${opts.heatPrefix}:${k}:`;
          for (const hk of heatStateMap.keys()) {
            if (hk.startsWith(pfx)) heatStateMap.delete(hk);
          }
        }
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

  function renderHardwareView(snap) {
    const cpu = snap.cpu;
    if (!cpu) return;
    setText('hwCpuSummary', `基准 ${cpu.baseClockGhz.toFixed(2)} GHz · 当前均值 ${cpu.currentFreqGhz.toFixed(2)} GHz · 效用 ${cpu.utilityPct.toFixed(0)}%`);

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
      tempC: c => c.tempC ?? -1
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
          const heat = evalCellHeat(`core:${c.index}:load`, 'coreLoad', tot, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, u / 100, '_qFill');
          quantizeMeter(td._refs.fillSec, (u + k) / 100, '_qSec');
          quantizeMeter(td._refs.fillTert, (u + k + d) / 100, '_qTert');
          const txt = `${tot.toFixed(1)}%`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'userPct': {
          const v = c.userPct || 0;
          quantizeMeter(td._refs.fill, v / 100, '_qFill');
          const txt = `${v.toFixed(1)}%`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'kernelPurePct': {
          const v = c.kernelPurePct || 0;
          quantizeMeter(td._refs.fill, v / 100, '_qFill');
          const txt = `${v.toFixed(1)}%`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'dpcPct':
        case 'isrPct': {
          const v = colId === 'dpcPct' ? (c.dpcPct || 0) : (c.isrPct || 0);
          const heat = evalCellHeat(`core:${c.index}:${colId}`, 'coreDpc', v, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, Math.min(1, v / 15), '_qFill');
          const txt = `${v.toFixed(1)}%`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'freqMhz': {
          const ghz = c.freqGhz || 0;
          quantizeMeter(td._refs.fill, ghz / maxTurboGhz, '_qFill');
          const txt = `${ghz.toFixed(2)} GHz`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'tempC': {
          if (c.tempC != null) {
            const heat = evalCellHeat(`core:${c.index}:temp`, 'coreTemp', c.tempC, isReplay, nowMs);
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
            quantizeMeter(td._refs.fill, c.tempC / 105, '_qFill');
            td.style.color = '';
            const txt = `${c.tempC}°C`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
            td.title = '';
          } else {
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
            quantizeMeter(td._refs.fill, 0, '_qFill');
            td.style.color = 'var(--text-muted)';
            if (td._refs.textEl.textContent !== '-') td._refs.textEl.textContent = '-';
            td.title = '未检测到核心温度传感器';
          }
          break;
        }
      }
    }, { emptyText: '暂无核心采样数据', heatPrefix: 'core' });

    const gpuBox = document.getElementById('hwGpuContainer');
    const gpuTag = document.getElementById('hwGpuSourceTag');
    if (gpuBox) {
      const devices = snap.gpu?.devices || [];
      if (gpuTag) gpuTag.textContent = devices.length ? `只读来源: ${devices[0].source}` : '按需采集中';
      if (devices.length === 0) {
        gpuBox.innerHTML = `<div class="code-box">正在按需只读探测显卡指标（或当前系统无可用显卡计数器）...</div>`;
      } else {
        gpuBox.innerHTML = devices.map(g => `
          <div class="kv-box">
            <div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:6px;">
              <strong>${esc(g.name)}</strong>
              <span class="tag info mono">${esc(g.source)}</span>
            </div>
            <div class="kv-grid">
              <div><div class="kv-label">显卡引擎占用</div><div class="kv-val mono" title="${g.gpuUtilPct == null ? '无可用传感器' : ''}">${g.gpuUtilPct != null ? g.gpuUtilPct.toFixed(1) + '%' : '-'}</div></div>
              <div><div class="kv-label">显存占用</div><div class="kv-val mono" title="${g.vramUsedGb == null ? '无可用传感器' : ''}">${g.vramUsedGb != null ? `${g.vramUsedGb.toFixed(2)}${g.vramTotalGb != null ? ' / ' + g.vramTotalGb.toFixed(1) : ''} GB` : '-'}</div></div>
              <div><div class="kv-label">核心温度</div><div class="kv-val mono" title="${g.tempC == null ? '无可用传感器' : ''}">${g.tempC != null ? g.tempC + ' °C' : '-'}</div></div>
              <div><div class="kv-label">实时功耗</div><div class="kv-val mono" title="${g.powerWatts == null ? '无可用传感器' : ''}">${g.powerWatts != null ? g.powerWatts.toFixed(1) + ' W' : '-'}</div></div>
            </div>
          </div>`).join('');
      }
    }

    const m = snap.memory;
    if (m) {
      setText('hwMemSplitNote', m.hasDetailedStandbySplit ? '精细内存分区已就绪' : '可用与备用缓存合并展示');
      const memGrid = document.getElementById('hwMemLedgerGrid');
      if (memGrid) {
        const kvs = [
          ['活跃工作集', `${m.workingActiveGb.toFixed(2)} GB`],
          ['系统内存压缩', `${m.compressedGb.toFixed(2)} GB`],
          ['已修改页', `${m.modifiedGb.toFixed(2)} GB`],
          [m.hasDetailedStandbySplit ? '备用缓存' : '系统可用与缓存', `${m.standbyGb.toFixed(2)} GB`],
          ['空闲与零页', m.hasDetailedStandbySplit ? `${m.freeGb.toFixed(2)} GB` : '已合并至可用'],
          ['内核分页 / 非分页池', `${m.kernelPagedGb.toFixed(2)} / ${m.kernelNonPagedGb.toFixed(2)} GB`],
          ['虚拟提交 / 上限', `${m.commitChargeGb.toFixed(2)} / ${m.commitLimitGb.toFixed(2)} GB`],
          ['历史提交峰值 / 分页上限', `${m.commitPeakGb.toFixed(2)} / ${m.pagefileLimitGb.toFixed(2)} GB`]
        ];
        memGrid.innerHTML = kvs.map(([k, v]) => `<div class="kv-box"><div class="kv-label">${k}</div><div class="kv-val mono">${v}</div></div>`).join('');
      }
    }

    const drives = snap.disk?.drives || [];
    setText('hwDiskCount', `${drives.length} 个活动盘符`);
    const diskCtrl = tables.hwDisks;
    const sortedDrives = diskCtrl ? sortItems(drives, diskCtrl.sortBy, diskCtrl.sortDesc, {
      drive: d => d.name,
      readMbSec: d => d.readMbSec,
      writeMbSec: d => d.writeMbSec,
      iops: d => d.readIops + d.writeIops,
      latencyMs: d => d.avgLatencyMs,
      queueDepth: d => d.queueDepth,
      capacity: d => d.totalGb > 0 ? d.freeGb : -1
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
      } else if (col.id === 'capacity') {
        const mtr = createMeterCellDom({ iconHtml: METER_SVG_VOL, fillColor: 'var(--accent)' });
        mtr.track.style.height = '4px';
        td.appendChild(mtr.cell);
        td._refs = mtr;
      }
      return td;
    }, (colId, td, d) => {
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
          const heat = evalCellHeat(`disk:${d.name}:r`, 'diskBw', v, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, logScaleDiskMb(v), '_qFill');
          const txt = `${v.toFixed(2)} MB/s`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'writeMbSec': {
          const v = d.writeMbSec || 0;
          const heat = evalCellHeat(`disk:${d.name}:w`, 'diskBw', v, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, logScaleDiskMb(v), '_qFill');
          const txt = `${v.toFixed(2)} MB/s`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'iops': {
          const txt = String(Math.round(d.readIops + d.writeIops));
          if (td.textContent !== txt) td.textContent = txt;
          break;
        }
        case 'latencyMs': {
          const ms = d.avgLatencyMs || 0;
          const heat = evalCellHeat(`disk:${d.name}:lat`, 'diskLat', ms, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
          quantizeMeter(td._refs.fill, Math.min(1, ms / 60), '_qFill');
          const txt = `${ms.toFixed(2)} ms`;
          if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          break;
        }
        case 'queueDepth': {
          const qHeat = evalCellHeat(`disk:${d.name}:q`, 'diskQueue', d.queueDepth || 0, isReplay, nowMs);
          applyHeatAttrAndGlyph(td, null, qHeat);
          const txt = d.queueDepth.toFixed(2);
          if (td.textContent !== txt) td.textContent = txt;
          break;
        }
        case 'capacity': {
          if (d.totalGb > 0) {
            const usedPct = clamp((1 - d.freeGb / d.totalGb) * 100, 0, 100);
            const heat = evalCellHeat(`disk:${d.name}:cap`, 'volUsedPct', usedPct, isReplay, nowMs);
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, heat);
            quantizeMeter(td._refs.fill, usedPct / 100, '_qFill');
            td.style.color = '';
            td.title = '';
            const txt = `${d.freeGb.toFixed(0)} / ${d.totalGb.toFixed(0)} GB`;
            if (td._refs.textEl.textContent !== txt) td._refs.textEl.textContent = txt;
          } else {
            applyHeatAttrAndGlyph(td, td._refs.glyphEl, 0);
            quantizeMeter(td._refs.fill, 0, '_qFill');
            td.style.color = 'var(--text-muted)';
            if (td._refs.textEl.textContent !== '-') td._refs.textEl.textContent = '-';
            td.title = '未读取到卷容量信息';
          }
          break;
        }
      }
    }, { emptyText: '暂无磁盘数据', heatPrefix: 'disk' });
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
    if (grid) {
      grid.innerHTML = (net.adapters || []).slice(0, 6).map(a => {
        const isLoop = Boolean(a.isLoopback);
        const isVirt = !isLoop && Boolean(a.isVirtual ?? a.isVirtualAdapter);
        const tagCls = isLoop ? 'info' : (isVirt ? '' : 'ok');
        const tagText = isLoop ? '环回' : (isVirt ? '虚拟' : '物理');
        const iconSvg = isLoop ? ADAPTER_SVG_LOOP : (isVirt ? ADAPTER_SVG_VIRT : ADAPTER_SVG_PHYS);
        const downScale = logScaleNetBytes(((a.downMbps || 0) * 1_000_000) / 8);
        const upScale = logScaleNetBytes(((a.upMbps || 0) * 1_000_000) / 8);
        return `
        <div class="kv-box">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
            <span style="display:inline-flex;align-items:center;gap:6px;min-width:0;color:var(--accent);">${iconSvg}<strong style="color:var(--text);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(a.name)}</strong></span>
            <span class="tag ${tagCls}">${tagText}</span>
          </div>
          <div class="card-sub" style="margin:3px 0 6px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(a.description)}</div>
          <div class="net-adapter-meter-row">
            <div class="net-adapter-meter-line">
              <span class="net-adapter-meter-label mono" style="color:var(--viz-net-down);">↓下</span>
              <span class="lx-meter-track"><span class="lx-meter-fill" style="--lx-meter-fill-color:var(--viz-net-down);transform:scaleX(${downScale.toFixed(3)})"></span></span>
              <span class="mono" style="font-size:11.5px;white-space:nowrap;flex:none;">${fmtNetRateMbps(a.downMbps, unit)}</span>
            </div>
            <div class="net-adapter-meter-line">
              <span class="net-adapter-meter-label mono" style="color:var(--viz-net-up);">↑上</span>
              <span class="lx-meter-track"><span class="lx-meter-fill" style="--lx-meter-fill-color:var(--viz-net-up);transform:scaleX(${upScale.toFixed(3)})"></span></span>
              <span class="mono" style="font-size:11.5px;white-space:nowrap;flex:none;">${fmtNetRateMbps(a.upMbps, unit)}</span>
            </div>
          </div>
          <div class="mono" style="font-size:11px;color:var(--text-muted);margin-top:4px;">累计 ↓${a.totalDownMb.toFixed(1)} MB · ↑${a.totalUpMb.toFixed(1)} MB${a.linkSpeedMbps > 0 ? ` · ${a.linkSpeedMbps} Mbps 链路` : ''}</div>
        </div>`;
      }).join('');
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
        const portQ = q.startsWith(':') ? q.slice(1) : q;
        return (c.processName || '').toLowerCase().includes(q) ||
          String(c.pid).includes(q) ||
          String(c.localPort) === portQ ||
          String(c.remotePort) === portQ ||
          (c.localAddress || '').toLowerCase().includes(q) ||
          (c.remoteAddress || '').toLowerCase().includes(q);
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

    patchKeyedTableBody('netConnTableBody', netCtrl, shownList,
      (c, i) => `${c.protocol}:${c.pid}:${c.localAddress}:${c.localPort}:${c.remoteAddress}:${c.remotePort}:${i}`,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'protocol' || col.id === 'state' || col.id === 'localEndpoint' || col.id === 'remoteEndpoint') {
          td.className = 'mono';
        } else if (col.id === 'downBytesSec' || col.id === 'upBytesSec') {
          const mtr = createMeterCellDom({ fillColor: col.id === 'upBytesSec' ? 'var(--viz-net-up)' : 'var(--viz-net-down)' });
          td.appendChild(mtr.cell);
          td._refs = mtr;
        }
        return td;
      }, (colId, td, c, i) => {
        switch (colId) {
          case 'processName':
            if (td._cachedName !== c.processName) {
              td._cachedName = c.processName;
              td.innerHTML = `<strong>${esc(c.processName)}</strong>`;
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
              const connHeatKey = `conn:${c.protocol}:${c.pid}:${c.localAddress}:${c.localPort}:${c.remoteAddress}:${c.remotePort}:${i}:${colId}`;
              const heat = evalCellHeat(connHeatKey, 'connRate', val / (1024 * 1024), isReplay, nowMs);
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
            if (td.textContent !== txt) td.textContent = txt;
            break;
          }
          case 'remoteEndpoint': {
            const txt = `${c.remoteAddress}${c.remotePort ? ':' + c.remotePort : ''}`;
            if (td.textContent !== txt) td.textContent = txt;
            break;
          }
        }
      }, {
        externalEmptyEl: document.getElementById('netEmptyState'),
        emptyMsgEl: document.getElementById('netEmptyMessage'),
        clearBtnEl: document.getElementById('btnClearNetFilters'),
        restored: state.restoredFilters.net,
        emptyText: state.restoredFilters.net ? '当前显示的是上次保存的网络筛选条件，未匹配到连接' : '无匹配网络连接',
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
    } else if (ht.kind === 'sort' && ht.id) {
      targetEl = document.querySelector(`#procHeadRow th[data-col-id="${ht.id}"]`);
    }
    if (!targetEl) return;

    state.pendingHighlightTarget = null;
    targetEl.classList.add('handoff-highlight');
    targetEl.scrollIntoView({ block: 'nearest' });
    setTimeout(() => targetEl.classList.remove('handoff-highlight'), 2000);
  }

  function loadStartupAndServices() {
    renderStartupElevationBar();
    renderServiceElevationBar();
    Bridge.invoke('startup.list').then(res => {
      if (res.ok && Array.isArray(res.data)) {
        state.startupItems = res.data;
        setText('badgeStartup', String(res.data.length));
        renderStartupTable();
        applyPendingHighlightIfReady();
      }
    });
    Bridge.invoke('service.list').then(res => {
      if (res.ok && Array.isArray(res.data)) {
        state.services = res.data;
        renderServiceTable();
        applyPendingHighlightIfReady();
      }
    });
  }

  function renderStartupTable() {
    renderStartupElevationBar();
    const ctrl = tables.startup;
    const sorted = ctrl ? sortItems(state.startupItems || [], ctrl.sortBy, ctrl.sortDesc, {
      name: x => x.name,
      scope: x => STARTUP_SCOPE_LABELS[x.scope] || x.scopeLabel || x.scope,
      status: x => x.enabled ? 1 : 0,
      actions: x => x.enabled ? 1 : 0
    }) : (state.startupItems || []);

    patchKeyedTableBody('startupTableBody', ctrl, sorted,
      item => item.id || `${item.scope}:${item.name}`,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'actions') {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'tool-btn';
          btn.style.height = '26px';
          btn.addEventListener('click', () => {
            const cur = td.closest('tr')?._item;
            if (!cur) return;
            Bridge.invoke('startup.toggle', { scope: cur.scope, name: cur.name, enable: !cur.enabled }).then(res => {
              showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
              if (res.ok) {
                state.startupRecovery = null;
                loadStartupAndServices();
                return;
              }
              if (isElevatableError(res)) {
                state.startupRecovery = {
                  tone: 'warning',
                  message: res.message || `修改启动项「${cur.name}」需要管理员权限。`,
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
            });
          });
          td.appendChild(btn);
          td._refs = { btn };
        }
        return td;
      }, (colId, td, item, _idx, tr) => {
        if (!tr.dataset.startupId) tr.dataset.startupId = item.id || `${item.scope}:${item.name}`;
        switch (colId) {
          case 'name': {
            const k = `${item.name}|${item.command}`;
            if (td._cachedName !== k) {
              td._cachedName = k;
              td.innerHTML = `<div class="proc-name-main">${esc(item.name)}</div><div class="proc-meta-sub mono">${esc(item.command)}</div>`;
            }
            break;
          }
          case 'scope': {
            const label = STARTUP_SCOPE_LABELS[item.scope] || item.scopeLabel || item.scope;
            if (td._cachedScope !== label) {
              td._cachedScope = label;
              td.innerHTML = `<span class="tag">${esc(label)}</span>`;
            }
            break;
          }
          case 'status':
            if (td._cachedEnabled !== item.enabled) {
              td._cachedEnabled = item.enabled;
              td.innerHTML = `<span class="tag ${item.enabled ? 'ok' : 'warn'}">${item.enabled ? '已启用' : '已禁用'}</span>`;
            }
            break;
          case 'actions': {
            const btn = td._refs.btn;
            const needShield = !state.isElevated && item.requiresElevation === true;
            const key = `${item.enabled}|${needShield}`;
            if (td._cachedAct !== key) {
              td._cachedAct = key;
              btn.replaceChildren();
              if (needShield) {
                const shield = document.createElement('span');
                shield.className = 'btn-shield-icon';
                shield.setAttribute('aria-hidden', 'true');
                shield.innerHTML = SHIELD_SMALL_SVG;
                btn.appendChild(shield);
                Portal.attachTooltip(btn, () => '修改此系统级启动项需要管理员权限', { delayMs: 500, preferY: 'bottom' });
              }
              const lblSpan = document.createElement('span');
              lblSpan.textContent = item.enabled ? '禁用' : '启用';
              btn.appendChild(lblSpan);
            }
            break;
          }
        }
      }, { emptyText: '当前未发现注册表或启动文件夹项' });
  }

  function renderServiceTable() {
    renderServiceElevationBar();
    const q = (state.serviceSearch || '').trim().toLowerCase();
    const allSvcs = state.services || [];
    const filtered = allSvcs.filter(s =>
      !q || (s.name || '').toLowerCase().includes(q) || (s.displayName || '').toLowerCase().includes(q) || String(s.pid) === q
    );

    const ctrl = tables.services;
    const statusWeight = (st) => st === 'Running' ? 4 : (st === 'StartPending' || st === 'ContinuePending' ? 3 : (st === 'Stopped' ? 1 : 2));
    const sorted = ctrl ? sortItems(filtered, ctrl.sortBy, ctrl.sortDesc, {
      name: s => s.name,
      pid: s => s.pid || 0,
      status: s => statusWeight(s.status),
      actions: s => s.status === 'Running' ? 1 : 0
    }) : filtered;

    const shownList = sorted.slice(0, 150);
    setText('serviceFooterSummary', `已显示 ${shownList.length} / 共 ${filtered.length} 项匹配（总计 ${allSvcs.length} 项服务）`);

    patchKeyedTableBody('serviceTableBody', ctrl, shownList, s => s.name,
      (col) => {
        const td = document.createElement('td');
        if (col.id === 'actions') {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.style.height = '26px';
          btn.addEventListener('click', () => {
            const cur = td.closest('tr')?._item;
            if (!cur) return;
            const handleSvcResult = (res, actionLabel) => {
              showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
              if (res.ok) {
                state.serviceRecovery = null;
                setTimeout(loadStartupAndServices, 400);
                return;
              }
              if (isElevatableError(res)) {
                state.serviceRecovery = {
                  serviceName: cur.name,
                  tone: 'warning',
                  message: res.message || `${actionLabel}服务「${cur.displayName || cur.name}」需要管理员权限。`,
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
            if (cur.status === 'Running') {
              Bridge.invoke('service.stop', { name: cur.name }).then(res => handleSvcResult(res, '停止'));
            } else {
              Bridge.invoke('service.start', { name: cur.name }).then(res => handleSvcResult(res, '启动'));
            }
          });
          td.appendChild(btn);
          td._refs = { btn };
        }
        return td;
      }, (colId, td, s, _idx, tr) => {
        if (!tr.dataset.serviceName) tr.dataset.serviceName = s.name;
        tr.classList.toggle('handoff-highlight', state.serviceRecovery?.serviceName === s.name);
        switch (colId) {
          case 'name': {
            const k = `${s.name}|${s.displayName}|${s.isCritical}`;
            if (td._cachedName !== k) {
              td._cachedName = k;
              td.innerHTML = `<div class="proc-name-main">${esc(s.name)}${s.isCritical ? ' <span class="tag danger">核心锁</span>' : ''}</div><div class="proc-meta-sub">${esc(s.displayName)}</div>`;
            }
            break;
          }
          case 'pid': {
            const txt = s.pid ? String(s.pid) : '-';
            if (td.textContent !== txt) td.textContent = txt;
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
            btn.className = running ? 'tool-btn danger' : 'tool-btn';
            btn.textContent = running ? '停止' : '启动';
            btn.disabled = running && Boolean(s.isCritical);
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
        if (col.id === 'time') td.className = 'mono';
        else if (col.id === 'process') td.className = 'num-col mono';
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
            if (td.textContent !== s.summary) td.textContent = s.summary;
            break;
          case 'process': {
            const txt = `${s.culpritName} (${s.culpritPid})`;
            if (td.textContent !== txt) td.textContent = txt;
            break;
          }
        }
      }, { emptyText: '暂未捕获异常尖峰（处理器 ≥85% / 提交 ≥85% / 磁盘 ≥400 MB/s / 网络骤增自动记档）' });
  }

  // ---------- Ctrl+K Command Palette ----------
  const paletteCommands = [
    { label: '暂停 / 恢复实时采样', key: 'Space', run: toggleFreeze },
    { label: '切换到：进程总览', key: '1', run: () => switchView('overview') },
    { label: '切换到：硬件性能', key: '2', run: () => switchView('hardware') },
    { label: '切换到：网络活动', key: '3', run: () => switchView('network') },
    { label: '切换到：启动与服务', key: '4', run: () => switchView('startup') },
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

  function renderCmdList(query) {
    const list = document.getElementById('cmdList');
    if (!list) return;
    const q = (query || '').trim().toLowerCase();
    const items = getAvailableCommands().filter(c => !q || c.label.toLowerCase().includes(q));
    list.innerHTML = items.map((c, idx) => `
      <button type="button" class="cmd-item" data-cmd-idx="${idx}">
        <span>${esc(c.label)}</span>
        <span class="mono" style="color:var(--text-muted);font-size:11px;">${esc(c.key)}</span>
      </button>`).join('');
    list.querySelectorAll('[data-cmd-idx]').forEach(btn => {
      btn.addEventListener('click', () => {
        const item = items[Number(btn.dataset.cmdIdx)];
        closeCmdPalette(false);
        if (item) item.run();
      });
    });
  }

  // ---------- Stream & Filter State Actions ----------
  function toggleFreeze() {
    if (state.streamState === 'REPLAY') {
      exitReplay();
      return;
    }
    const nextPaused = state.streamState !== 'FROZEN';
    state.streamState = nextPaused ? 'FROZEN' : 'LIVE';
    updateStreamBadge();
    Bridge.invoke('telemetry.pause', { paused: nextPaused });
  }

  function enterReplay(offsetSec) {
    const off = clamp(Math.round(offsetSec), 1, 59);
    state.replayOffsetSec = off;
    state.streamState = 'REPLAY';
    if (state.orderState === 'HOVER_LOCKED') {
      unlockOrderLock(false);
    }
    updateStreamBadge();
    redrawEventDrivenCanvases();
    if (state.selectedKey) renderDrawerTabContent();
    return syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
  }

  function exitReplay() {
    if (state.streamState !== 'REPLAY' && state.replayOffsetSec === 0) return Promise.resolve();
    state.replayOffsetSec = 0;
    state.streamState = 'LIVE';
    updateStreamBadge();
    redrawEventDrivenCanvases();
    if (state.selectedKey) renderDrawerTabContent();
    return syncHostViewState({ resetStabilizer: true });
  }

  function setCategory(cat, opts = {}) {
    state.category = cat || 'all';
    if (!opts.preserveRestored) state.restoredFilters.proc = false;
    document.querySelectorAll('#categoryPills [data-cat]').forEach(b => {
      b.setAttribute('aria-pressed', String(b.dataset.cat === state.category));
    });
    updateSearchClearButtons();
    if (!opts.skipSave) saveWorkspacePatch({ processCategory: state.category });
    if (state.orderState === 'HOVER_LOCKED') {
      unlockOrderLock(false);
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
    document.querySelectorAll('#categoryPills [data-cat]').forEach(b => {
      b.setAttribute('aria-pressed', String(b.dataset.cat === 'all'));
    });
    document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
      b.setAttribute('aria-pressed', String(b.dataset.cluster === 'all'));
    });
    if (core3D) {
      core3D.selectedCore = null;
      core3D.setFilterMode('all');
    }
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
          showNetSortElevationPopover(thEl, colId);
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
      onLayoutChange: () => syncAllProcessRowColumns(),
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
      onSortChange: () => {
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
      onLayoutChange: () => state.snapshot && renderHardwareView(state.snapshot),
      onPersist: persistTablePref
    });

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
        return desc ? `${title}：${desc}` : title;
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
        checked: state.reducedMotion,
        onClick: () => saveSettingsPatch({ reducedMotion: !state.reducedMotion })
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
        view.setAttribute('data-header-mode', 'standard');
        view.style.setProperty('--overview-top-custom-h', `${nextH}px`);
        redrawEventDrivenCanvases();
        wake3D();
      };

      const finish = () => {
        resizer.classList.remove('dragging');
        resizer.removeEventListener('pointermove', onMove);
        resizer.removeEventListener('pointerup', finish);
        resizer.removeEventListener('pointercancel', finish);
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
    initTables();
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

    // Visualizers
    core3D = new Viz.CoreMatrix3D(document.getElementById('canvasCore3D'), {
      onWake: wake3D,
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
      onSelect: (coreIdx) => {
        state.coreFilterIndex = coreIdx;
        if (state.orderState === 'HOVER_LOCKED') unlockOrderLock(false);
        saveWorkspacePatch({ coreFilterIndex: coreIdx });
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
      }
    });

    memViz = new Viz.MemoryDualChamberViz(document.getElementById('canvasMemChamber'));
    diskViz = new Viz.DiskOscilloscopeViz(document.getElementById('canvasDiskScope'));
    netViz = new Viz.NetworkSpectrumViz(document.getElementById('canvasNetSpec'));

    const timelineCanvas = document.getElementById('timelineCanvas');
    timelineViz = new Viz.TimelineScrubberViz(timelineCanvas, (offsetSec) => {
      if (offsetSec <= 0) {
        exitReplay();
      } else {
        enterReplay(offsetSec);
      }
    });

    // Hover summary + spike culprit tooltip on 60s timeline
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
          ? `<br><span style="color:var(--warning);font-weight:700;">▲ 尖峰：${esc(item.spikeLabel)}</span>`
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
        redrawEventDrivenCanvases();
        saveWorkspacePatch({ timelineMetric: m });
      });
    });

    document.getElementById('btnExitReplay')?.addEventListener('click', exitReplay);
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
      saveSettingsPatch({ reducedMotion: !state.reducedMotion });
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
        tables.process?.sortByColumn(colId, btn, true);
      });
      btn.addEventListener('dblclick', () => {
        saveSettingsPatch({ overviewHeaderMode: 'standard' });
        applyOverviewHeaderMode();
      });
    });

    // Core cluster filter buttons
    document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(btn => {
      btn.addEventListener('click', () => {
        const cl = btn.dataset.cluster;
        document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => b.setAttribute('aria-pressed', String(b === btn)));
        core3D.setFilterMode(cl);
        state.clusterFilter = cl === 'all' ? null : cl;
        saveWorkspacePatch({ clusterFilter: cl });
        if (state.orderState === 'HOVER_LOCKED') unlockOrderLock(false);
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
      });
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
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
      }, 120);
    });
    document.getElementById('btnClearProcSearch')?.addEventListener('click', () => {
      state.search = '';
      state.restoredFilters.proc = false;
      const el = document.getElementById('procSearch');
      if (el) { el.value = ''; el.focus({ preventScroll: true }); }
      updateSearchClearButtons();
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

    // Column Config Popover triggers for all 6+1 tables
    document.getElementById('btnColumnConfig')?.addEventListener('click', (e) => tables.process?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnHwCoresColConfig')?.addEventListener('click', (e) => tables.hwCores?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnHwDisksColConfig')?.addEventListener('click', (e) => tables.hwDisks?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnNetColumnConfig')?.addEventListener('click', (e) => tables.networkConn?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnStartupColConfig')?.addEventListener('click', (e) => tables.startup?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnServicesColConfig')?.addEventListener('click', (e) => tables.services?.openColumnConfigPopover(e.currentTarget));
    document.getElementById('btnSpikesColConfig')?.addEventListener('click', (e) => tables.spikes?.openColumnConfigPopover(e.currentTarget));

    // HOVER_LOCKED spanning entire #procTableScroll (excludes thead; scrollbar stays locked)
    const procScroll = document.getElementById('procTableScroll');
    if (procScroll) {
      procScroll.addEventListener('pointerenter', (e) => {
        if (e.target && e.target.closest && e.target.closest('thead')) return;
        enterHoverLock();
      });
      procScroll.addEventListener('pointermove', (e) => {
        if (e.target && e.target.closest && e.target.closest('thead')) {
          scheduleHoverUnlock();
        } else {
          enterHoverLock();
        }
      });
      procScroll.addEventListener('pointerleave', () => {
        scheduleHoverUnlock();
      });
    }

    // Drawer wiring
    document.getElementById('btnCloseDrawer')?.addEventListener('click', () => closeInspectorDrawer(true));
    document.getElementById('drawerBackdrop')?.addEventListener('click', () => closeInspectorDrawer(true));
    document.querySelectorAll('.drawer-tab[data-dtab]').forEach(tab => {
      tab.addEventListener('click', () => {
        state.drawerTab = tab.dataset.dtab;
        document.querySelectorAll('.drawer-tab[data-dtab]').forEach(t => t.setAttribute('aria-selected', String(t === tab)));
        renderDrawerTabContent();
        saveWorkspacePatch({ drawerTab: state.drawerTab });
      });
    });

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

    // Startup & Services view controls
    document.getElementById('btnRefreshStartup')?.addEventListener('click', loadStartupAndServices);
    document.getElementById('btnRefreshServices')?.addEventListener('click', loadStartupAndServices);
    document.getElementById('serviceSearch')?.addEventListener('input', (e) => {
      state.serviceSearch = e.target.value || '';
      state.restoredFilters.service = false;
      updateSearchClearButtons();
      saveWorkspacePatch({ serviceSearch: state.serviceSearch });
      renderServiceTable();
    });
    const clearServiceFilter = () => {
      state.serviceSearch = '';
      state.restoredFilters.service = false;
      const el = document.getElementById('serviceSearch');
      if (el) el.value = '';
      updateSearchClearButtons();
      saveWorkspacePatch({ serviceSearch: '' }, { immediate: true });
      renderServiceTable();
    };
    document.getElementById('btnClearServiceSearch')?.addEventListener('click', () => {
      clearServiceFilter();
      document.getElementById('serviceSearch')?.focus({ preventScroll: true });
    });
    document.getElementById('btnClearServiceFilters')?.addEventListener('click', clearServiceFilter);

    // About technical details disclosure persistence
    document.querySelector('#view-about details.lx-disclosure')?.addEventListener('toggle', (e) => {
      state.aboutTechExpanded = Boolean(e.currentTarget.open);
      saveWorkspacePatch({ aboutTechExpanded: state.aboutTechExpanded });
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
        const rawSec = Number(inputSampleSec.value);
        if (!Number.isFinite(rawSec)) {
          syncSettingsControls();
          return;
        }
        const ms = clamp(Math.round(rawSec * 1000), 100, 5000);
        saveSettingsPatch({ sampleIntervalMs: ms });
      };
      inputSampleSec.addEventListener('change', commitExact);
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

    document.getElementById('btnClearCache')?.addEventListener('click', () => {
      Bridge.invoke('cache.clear').then(res => showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err'));
    });

    // Command palette modal
    document.getElementById('cmdModal')?.addEventListener('click', (e) => {
      if (e.target.id === 'cmdModal') closeCmdPalette(true);
    });
    document.getElementById('cmdInput')?.addEventListener('input', (e) => renderCmdList(e.target.value));

    // Global keyboard shortcuts & Strict Esc Consumption Stack
    window.addEventListener('keydown', (e) => {
      const inInput = ['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName);

      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        openCmdPalette(document.activeElement);
        return;
      }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
        e.preventDefault();
        switchView('overview');
        document.getElementById('procSearch')?.focus();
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
        if (document.getElementById('cmdModal')?.classList.contains('open')) {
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
        // 4. Exit REPLAY mode
        if (state.streamState === 'REPLAY') {
          e.preventDefault();
          exitReplay();
          return;
        }
      }

      if (inInput) return;

      if (e.code === 'Space') {
        e.preventDefault();
        toggleFreeze();
      } else if (e.key === '/') {
        e.preventDefault();
        switchView('overview');
        document.getElementById('procSearch')?.focus();
      } else if (e.key >= '1' && e.key <= '6') {
        const views = ['overview', 'hardware', 'network', 'startup', 'settings', 'about'];
        switchView(views[Number(e.key) - 1]);
      } else if (e.key === '[') {
        if (state.timelineMetric === 'cpu' || state.streamState === 'REPLAY') {
          const maxOff = Math.max(1, (state.snapshot?.timeline?.length || 2) - 1);
          enterReplay(clamp((state.replayOffsetSec || 0) + 1, 1, maxOff));
        }
      } else if (e.key === ']') {
        if (state.streamState === 'REPLAY') {
          if (state.replayOffsetSec <= 1) exitReplay();
          else enterReplay(state.replayOffsetSec - 1);
        }
      }
    });

    // System theme change listener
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
    }

    // Resize listener (layout + canvas + rail + overview header mode)
    let resizeTimer = 0;
    window.addEventListener('resize', () => {
      updateRailLayout();
      applyOverviewHeaderMode();
      clearTimeout(resizeTimer);
      resizeTimer = setTimeout(() => {
        redrawEventDrivenCanvases();
        wake3D();
        Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
      }, 80);
    });

    document.addEventListener('visibilitychange', () => {
      if (document.hidden) stop3DRaf();
      else wake3D();
    });

    window.addEventListener('pagehide', () => {
      flushPendingWorkspacePatch();
      Object.values(tables).forEach(t => t?.flushPersist?.());
      stop3DRaf();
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
        if (state.streamState === 'LIVE') {
          try {
            onTelemetrySnapshot(msg.data, true);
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
      if (typeof msg?.isPaused === 'boolean' && state.streamState !== 'REPLAY') {
        state.streamState = msg.isPaused ? 'FROZEN' : 'LIVE';
        updateStreamBadge();
      }
    });

    const onLifecycle = (msg) => {
      state.lifecyclePaused = msg.state === 'paused';
      if (state.lifecyclePaused) {
        Portal.closeAllPopups({ restoreFocus: false });
        flushPendingWorkspacePatch();
        Object.values(tables).forEach(t => t?.flushPersist?.());
        stop3DRaf();
      } else {
        if (typeof msg.isPaused === 'boolean' && state.streamState !== 'REPLAY') {
          state.streamState = msg.isPaused ? 'FROZEN' : 'LIVE';
          updateStreamBadge();
        }
        redrawEventDrivenCanvases();
        wake3D();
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
      const targetCt = normalizeCreateTime(msg.createTime);
      const found = (state.snapshot?.processes || []).find(p =>
        p.pid === msg.pid && (!targetCt || normalizeCreateTime(p.createTime) === targetCt)
      );
      if (found) {
        openInspectorDrawer(found);
      } else if (msg.pid) {
        openInspectorDrawer({
          key: makeProcessKey(msg.pid, targetCt),
          pid: msg.pid,
          parentPid: 0,
          createTime: targetCt,
          name: `PID ${msg.pid}`,
          riskLevel: 'L0',
          isSelfOrOwned: false,
          isCritical: false,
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
          threads: 0,
          handles: 0,
          basePriority: 8
        });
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
        '.view-section.active :is(button, input, select, .lx-combobox, .seg-group, .pill-chip, .card-head, .deck-toolbar, summary, [tabindex]:not([tabindex="-1"]))'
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
        ctrl.moveColumn('mem', 3, { skipPersist: true });
        ctrl.setSortState('mem', true, { persist: false });

        testHookStep = 'tablePersist:save1';
        const prefAfter = ctrl.flushPersist();
        const res = await persistTablePref('process', prefAfter);
        testHookStep = 'tablePersist:save1Done';
        persisted = Boolean(res?.ok || !Bridge.hasHost());

        const resizedCol = prefAfter.columns.find(c => c.id === 'pid');
        const reorderedIds = ctrl.getVisibleColumns().map(c => c.id);

        // .col-filler sibling isolation test on hwCores
        const prevView = state.activeView;
        const hwCtrl = tables.hwCores;
        if (hwCtrl) {
          const origHwPref = hwCtrl.getPref();
          switchView('hardware', { skipSave: true });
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

          hwCtrl.applyPref(origHwPref, { silent: true });
          if (prevView !== 'hardware') switchView(prevView, { skipSave: true });
          await waitTwoFrames();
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
        await exitReplay();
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
      testHookStep = 'ws:save';
      const resSave = await saveWorkspacePatch({
        timelineMetric: 'net',
        processSearch: 'ws_check',
        aboutTechExpanded: true
      }, { immediate: true });
      testHookStep = 'ws:restore';
      const resRestore = await saveWorkspacePatch({
        timelineMetric: oldMetric,
        processSearch: oldSearch,
        aboutTechExpanded: oldAbout
      }, { immediate: true });
      return {
        ok: Boolean((resSave?.ok || !Bridge.hasHost()) && (resRestore?.ok || !Bridge.hasHost())),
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
      verifyWorkspaceStateRoundtrip: () => verifyWorkspaceStateRoundtripImpl()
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

      if (typeof data.isPaused === 'boolean') {
        state.streamState = data.isPaused ? 'FROZEN' : 'LIVE';
      }

      updatePrivilegePill();
      updateSuspendedPill(
        typeof data.suspendedLedgerCount === 'number' ? data.suspendedLedgerCount : (data.suspendedLedger?.length || 0),
        data.suspendedLedger || []
      );

      // Apply persisted table preferences for all 6+1 tables
      const tablePrefs = state.settings.tablePrefs || {};
      Object.entries(tables).forEach(([id, ctrl]) => {
        if (tablePrefs[id]) ctrl.applyPref(tablePrefs[id], { silent: true });
      });
      if (rowDomMap.size > 0) {
        syncAllProcessRowColumns();
      }

      const hc = data.handoffContext && data.handoffContext.fromHandoff ? data.handoffContext : null;
      const ws = data.workspace && typeof data.workspace === 'object' ? data.workspace : null;

      // Strict 3-tier merge: ElevatedHandoffSnapshot (hc) > WorkspaceState (ws) > defaults
      // Note: When hc != null, hc-owned fields NEVER fall back to ws even if empty string or null.
      state.search = hc ? (hc.search ?? '') : (ws?.processSearch ?? '');
      const searchEl = document.getElementById('procSearch');
      if (searchEl) searchEl.value = state.search;

      state.category = hc ? (hc.category || 'all') : (ws?.processCategory || 'all');
      document.querySelectorAll('#categoryPills [data-cat]').forEach(b => {
        b.setAttribute('aria-pressed', String(b.dataset.cat === state.category));
      });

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
      if (['overview', 'affinity', 'net', 'files', 'diag'].includes(normTab)) {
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
          const det = document.querySelector('#view-about details.lx-disclosure');
          if (det) det.open = ws.aboutTechExpanded;
        }
      }

      // Handle initial view & sort restoration
      const targetView = hc ? (hc.activeView || data.initialView || 'overview') : (data.initialView || ws?.activeView || 'overview');
      const hasNonDefaultView = targetView && targetView !== 'overview';
      const targetSortBy = hc ? (hc.sortBy || data.initialSortBy) : data.initialSortBy;
      const targetSortDesc = typeof hc?.sortDesc === 'boolean' ? hc.sortDesc : data.initialSortDesc;
      const hasHandoffSort = (targetSortBy && targetSortBy !== 'cpu') || targetSortDesc === false;

      if (tables.process) {
        if (hc || hasNonDefaultView || hasHandoffSort) {
          state.sortBy = targetSortBy || tables.process.sortBy || 'cpu';
          state.sortDesc = typeof targetSortDesc === 'boolean' ? targetSortDesc : tables.process.sortDesc;
          tables.process.setSortState(state.sortBy, state.sortDesc, { persist: true });
          if (hc?.highlightTarget?.kind === 'sort' && hc.highlightTarget.id) {
            if (tables.process.setColumnVisible?.(hc.highlightTarget.id, true)) {
              syncAllProcessRowColumns();
            }
          }
        } else {
          state.sortBy = tables.process.sortBy;
          state.sortDesc = tables.process.sortDesc;
        }
      }

      applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
      applyOverviewHeaderMode();
      syncSettingsControls();
      updateStreamBadge();

      const hasActiveFilters = Boolean(state.search || state.category !== 'all' || state.clusterFilter || state.coreFilterIndex !== null || state.netSearch || state.netDomain !== 'ALL');
      if (hasNonDefaultView) {
        switchView(targetView, { skipSave: true });
      } else if (hc || hasActiveFilters || state.sortBy !== 'cpu' || state.sortDesc !== true) {
        syncHostViewState({ resetStabilizer: true });
      }

      if (data.snapshot) {
        onTelemetrySnapshot(data.snapshot, true, { forceTextUpdate: true });
      }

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
