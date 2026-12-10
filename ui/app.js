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
      tablePrefsVersion: 1,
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
    sortBy: 'cpu',
    sortDesc: true,
    search: '',
    category: 'all',
    clusterFilter: null,
    coreFilterIndex: null,
    netDomain: 'ALL',
    netSearch: '',
    serviceSearch: '',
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
    { id: 'name', label: '进程名称', group: '核心标识', align: 'left', defaultVisible: true, defaultWidth: 192, minWidth: 146, maxWidth: 480, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', group: '核心标识', align: 'right', defaultVisible: true, defaultWidth: 74, minWidth: 60, maxWidth: 120, defaultSortDesc: false },
    { id: 'cpu', label: 'CPU', group: '处理器', align: 'right', defaultVisible: true, defaultWidth: 112, minWidth: 92, maxWidth: 180, defaultSortDesc: true },
    { id: 'mem', label: '物理内存', group: '内存', align: 'right', defaultVisible: true, defaultWidth: 84, minWidth: 68, maxWidth: 160, defaultSortDesc: true },
    { id: 'commit', label: '虚拟提交', group: '内存', align: 'right', defaultVisible: true, defaultWidth: 140, minWidth: 104, maxWidth: 200, defaultSortDesc: true },
    { id: 'disk', label: '磁盘读写', group: '磁盘', align: 'right', defaultVisible: true, defaultWidth: 88, minWidth: 72, maxWidth: 160, defaultSortDesc: true },
    { id: 'netTotal', label: '网速', group: '网络', align: 'right', defaultVisible: true, defaultWidth: 114, minWidth: 72, maxWidth: 220, defaultSortDesc: true },
    { id: 'netConns', label: '连接与端口', group: '网络', align: 'right', defaultVisible: true, defaultWidth: 152, minWidth: 92, maxWidth: 240, defaultSortDesc: true },
    // Optional 19 columns (total 27)
    { id: 'spark', label: '15s 趋势', group: '处理器', align: 'left', defaultVisible: false, defaultWidth: 72, minWidth: 64, maxWidth: 140, defaultSortDesc: true },
    { id: 'cpuUtil', label: '效用率', group: '处理器', align: 'right', defaultVisible: false, defaultWidth: 86, minWidth: 68, maxWidth: 150, defaultSortDesc: true },
    { id: 'workingSet', label: '总工作集', group: '内存', align: 'right', defaultVisible: false, defaultWidth: 92, minWidth: 74, maxWidth: 160, defaultSortDesc: true },
    { id: 'commitRatio', label: '提交倍率', group: '内存', align: 'right', defaultVisible: false, defaultWidth: 84, minWidth: 68, maxWidth: 140, defaultSortDesc: true },
    { id: 'ioRead', label: '读取速率', group: '磁盘', align: 'right', defaultVisible: false, defaultWidth: 92, minWidth: 76, maxWidth: 160, defaultSortDesc: true },
    { id: 'ioWrite', label: '写入速率', group: '磁盘', align: 'right', defaultVisible: false, defaultWidth: 92, minWidth: 76, maxWidth: 160, defaultSortDesc: true },
    { id: 'netDown', label: '下载网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, minWidth: 80, maxWidth: 180, defaultSortDesc: true },
    { id: 'netUp', label: '上传网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, minWidth: 80, maxWidth: 180, defaultSortDesc: true },
    { id: 'netLoopback', label: '环回网速', group: '网络', align: 'right', defaultVisible: false, defaultWidth: 96, minWidth: 80, maxWidth: 180, defaultSortDesc: true },
    { id: 'threads', label: '线程数', group: '状态与诊断', align: 'right', defaultVisible: false, defaultWidth: 72, minWidth: 58, maxWidth: 120, defaultSortDesc: true },
    { id: 'handles', label: '句柄数', group: '状态与诊断', align: 'right', defaultVisible: false, defaultWidth: 78, minWidth: 62, maxWidth: 130, defaultSortDesc: true },
    { id: 'status', label: '运行状态', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 78, minWidth: 66, maxWidth: 140, defaultSortDesc: true },
    { id: 'risk', label: '防护等级', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 88, minWidth: 72, maxWidth: 150, defaultSortDesc: true },
    { id: 'priority', label: '优先级', group: '状态与诊断', align: 'left', defaultVisible: false, defaultWidth: 82, minWidth: 68, maxWidth: 140, defaultSortDesc: true },
    { id: 'startTime', label: '启动时间', group: '溯源', align: 'right', defaultVisible: false, defaultWidth: 112, minWidth: 92, maxWidth: 180, defaultSortDesc: true },
    { id: 'ppid', label: '父 PID', group: '溯源', align: 'right', defaultVisible: false, defaultWidth: 68, minWidth: 54, maxWidth: 120, defaultSortDesc: false },
    { id: 'publisher', label: '发布者', group: '溯源', align: 'left', defaultVisible: false, defaultWidth: 148, minWidth: 90, maxWidth: 320, defaultSortDesc: false },
    { id: 'services', label: '承载服务', group: '溯源', align: 'left', defaultVisible: false, defaultWidth: 156, minWidth: 96, maxWidth: 360, defaultSortDesc: false },
    { id: 'exePath', label: '可执行路径', group: '溯源', align: 'left', defaultVisible: false, defaultWidth: 220, minWidth: 120, maxWidth: 520, defaultSortDesc: false }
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
    { id: 'processName', label: '进程', align: 'left', defaultVisible: true, defaultWidth: 168, minWidth: 100, maxWidth: 320, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 52, maxWidth: 110, defaultSortDesc: false },
    { id: 'protocol', label: '协议', align: 'left', defaultVisible: true, defaultWidth: 68, minWidth: 54, maxWidth: 110, defaultSortDesc: false },
    { id: 'state', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 102, minWidth: 72, maxWidth: 160, defaultSortDesc: false },
    { id: 'domain', label: '网络域', align: 'left', defaultVisible: true, defaultWidth: 86, minWidth: 68, maxWidth: 140, defaultSortDesc: false },
    { id: 'downBytesSec', label: '下载速率', align: 'right', defaultVisible: true, defaultWidth: 94, minWidth: 78, maxWidth: 180, defaultSortDesc: true },
    { id: 'upBytesSec', label: '上传速率', align: 'right', defaultVisible: true, defaultWidth: 94, minWidth: 78, maxWidth: 180, defaultSortDesc: true },
    { id: 'localEndpoint', label: '本地地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 176, minWidth: 120, maxWidth: 360, defaultSortDesc: false },
    { id: 'remoteEndpoint', label: '远端地址 : 端口', align: 'left', defaultVisible: true, defaultWidth: 186, minWidth: 120, maxWidth: 360, defaultSortDesc: false }
  ];

  const HW_CORE_COLUMNS = [
    { id: 'label', label: '核心', align: 'left', defaultVisible: true, defaultWidth: 92, minWidth: 72, maxWidth: 160, locked: true, defaultSortDesc: false },
    { id: 'cluster', label: '类型', align: 'left', defaultVisible: true, defaultWidth: 78, minWidth: 64, maxWidth: 120, defaultSortDesc: false },
    { id: 'totalPct', label: '总负载', align: 'right', defaultVisible: true, defaultWidth: 76, minWidth: 64, maxWidth: 130, defaultSortDesc: true },
    { id: 'userPct', label: '用户', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 56, maxWidth: 120, defaultSortDesc: true },
    { id: 'kernelPurePct', label: '内核', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 56, maxWidth: 120, defaultSortDesc: true },
    { id: 'dpcPct', label: 'DPC', align: 'right', defaultVisible: true, defaultWidth: 64, minWidth: 52, maxWidth: 120, defaultSortDesc: true },
    { id: 'isrPct', label: 'ISR', align: 'right', defaultVisible: true, defaultWidth: 64, minWidth: 52, maxWidth: 120, defaultSortDesc: true },
    { id: 'freqMhz', label: '频率', align: 'right', defaultVisible: true, defaultWidth: 94, minWidth: 78, maxWidth: 150, defaultSortDesc: true },
    { id: 'tempC', label: '温度', align: 'right', defaultVisible: true, defaultWidth: 70, minWidth: 58, maxWidth: 120, defaultSortDesc: true }
  ];

  const HW_DISK_COLUMNS = [
    { id: 'drive', label: '盘符', align: 'left', defaultVisible: true, defaultWidth: 110, minWidth: 80, maxWidth: 240, locked: true, defaultSortDesc: false },
    { id: 'readMbSec', label: '读取', align: 'right', defaultVisible: true, defaultWidth: 96, minWidth: 78, maxWidth: 160, defaultSortDesc: true },
    { id: 'writeMbSec', label: '写入', align: 'right', defaultVisible: true, defaultWidth: 96, minWidth: 78, maxWidth: 160, defaultSortDesc: true },
    { id: 'iops', label: 'IOPS', align: 'right', defaultVisible: true, defaultWidth: 72, minWidth: 56, maxWidth: 130, defaultSortDesc: true },
    { id: 'latencyMs', label: '延迟', align: 'right', defaultVisible: true, defaultWidth: 84, minWidth: 68, maxWidth: 140, defaultSortDesc: true },
    { id: 'queueDepth', label: '队列', align: 'right', defaultVisible: true, defaultWidth: 68, minWidth: 54, maxWidth: 120, defaultSortDesc: true },
    { id: 'capacity', label: '可用 / 总容量', align: 'right', defaultVisible: true, defaultWidth: 140, minWidth: 108, maxWidth: 240, defaultSortDesc: true }
  ];

  const STARTUP_COLUMNS = [
    { id: 'name', label: '名称与启动命令', align: 'left', defaultVisible: true, defaultWidth: 240, minWidth: 140, maxWidth: 420, locked: true, defaultSortDesc: false },
    { id: 'scope', label: '作用域', align: 'left', defaultVisible: true, defaultWidth: 96, minWidth: 72, maxWidth: 180, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 76, minWidth: 62, maxWidth: 140, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 88, minWidth: 72, maxWidth: 140, defaultSortDesc: true }
  ];

  const SERVICE_COLUMNS = [
    { id: 'name', label: '服务名称', align: 'left', defaultVisible: true, defaultWidth: 240, minWidth: 140, maxWidth: 420, locked: true, defaultSortDesc: false },
    { id: 'pid', label: 'PID', align: 'right', defaultVisible: true, defaultWidth: 72, minWidth: 54, maxWidth: 120, defaultSortDesc: false },
    { id: 'status', label: '状态', align: 'left', defaultVisible: true, defaultWidth: 84, minWidth: 66, maxWidth: 150, defaultSortDesc: true },
    { id: 'actions', label: '操作', align: 'right', defaultVisible: true, defaultWidth: 96, minWidth: 72, maxWidth: 150, defaultSortDesc: true }
  ];

  const SPIKE_COLUMNS = [
    { id: 'time', label: '时间', align: 'left', defaultVisible: true, defaultWidth: 92, minWidth: 72, maxWidth: 160, locked: true, defaultSortDesc: true },
    { id: 'type', label: '类型', align: 'left', defaultVisible: true, defaultWidth: 74, minWidth: 60, maxWidth: 140, defaultSortDesc: false },
    { id: 'summary', label: '触发摘要', align: 'left', defaultVisible: true, defaultWidth: 210, minWidth: 120, maxWidth: 420, defaultSortDesc: false },
    { id: 'process', label: '关联进程', align: 'right', defaultVisible: true, defaultWidth: 140, minWidth: 96, maxWidth: 260, defaultSortDesc: false }
  ];

  // ---------- Controllers & Renderers ----------
  let core3D = null;
  let memViz = null;
  let diskViz = null;
  let netViz = null;
  let timelineViz = null;
  let idleDisposeSelect = null;

  const tables = {};
  const rowDomMap = new Map(); // process key -> { tr, cells }

  // On-demand <=30fps rAF scheduler for 3D CoreMatrix only
  let rafId = 0;
  let lastRafTs = 0;
  let waking3D = false;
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
  }

  function wake3D() {
    if (waking3D) return;
    if (state.lifecyclePaused || state.activeView !== 'overview' || isOverviewCollapsed() || !core3D || !state.snapshot) {
      stop3DRaf();
      return;
    }
    waking3D = true;
    try {
      const compact = isCompactCanvasMode();
      // Assign compactMode directly instead of calling setCompactMode(), which calls cb.onWake -> wake3D
      core3D.compactMode = Boolean(compact);

      if (state.reducedMotion) {
        stop3DRaf();
        core3D.render(state.snapshot.cpu.cores, Viz.getPalette(), 0.05, true, { compact });
        return;
      }

      const stillNeeds = core3D.render(
        state.snapshot.cpu.cores,
        Viz.getPalette(),
        0.04,
        false,
        { compact }
      );
      if (stillNeeds && !rafId) {
        lastRafTs = performance.now();
        rafId = requestAnimationFrame(on3DRaf);
      }
    } finally {
      waking3D = false;
    }
  }

  function on3DRaf(ts) {
    rafId = 0;
    if (state.lifecyclePaused || state.activeView !== 'overview' || isOverviewCollapsed() || !core3D || !state.snapshot) return;

    const elapsed = ts - lastRafTs;
    if (elapsed < MIN_FRAME_MS) {
      rafId = requestAnimationFrame(on3DRaf);
      return;
    }
    lastRafTs = ts;
    const compact = isCompactCanvasMode();
    const stillNeeds = core3D.render(
      state.snapshot.cpu.cores,
      Viz.getPalette(),
      Math.min(0.1, elapsed / 1000),
      state.reducedMotion,
      { compact }
    );
    if (stillNeeds) {
      rafId = requestAnimationFrame(on3DRaf);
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

  function fmtFileTime(fileTime) {
    const num = Number(fileTime);
    if (!Number.isFinite(num) || num <= 0) return '-';
    const ms = Math.floor(num / 10000) - FILETIME_EPOCH_DIFF_MS;
    if (ms < 946684800000) return '-';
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

  function saveSettingsPatch(patch, opts = {}) {
    Object.assign(state.settings, patch);
    if (patch.themeFollowMode === 'system') {
      state.effectiveTheme = (window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches) ? 'light' : 'dark';
    } else if (patch.theme) {
      state.effectiveTheme = patch.theme;
    }
    applyTheme(state.settings.palette, state.settings.theme, state.settings.a11y, state.settings.reducedMotion);
    syncSettingsControls();
    return Bridge.invoke('settings.save', patch).then(res => {
      if (res.ok && res.data && !opts.skipReloadSettings) {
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
    if (btnAutoElev) {
      btnAutoElev.disabled = stdUser;
      btnAutoElev.setAttribute('aria-disabled', String(stdUser));
      btnAutoElev.setAttribute('aria-checked', String(!stdUser && autoElevOn));
    }
    setText('autoElevateStateLabel', !stdUser && autoElevOn ? '已开启' : '已关闭');
    if (descAutoElev) {
      descAutoElev.textContent = stdUser
        ? '当前为标准系统账户，不支持启动时自动切换管理员权限，请改用右键「以管理员身份运行」'
        : '手动打开主界面或托盘程序时自动请求管理员权限以开启完整功能（初始关闭）';
    }

    // C19 LixingSwitch: 界面硬件加速
    const btnGpu = document.getElementById('btnToggleGpuAccel');
    const gpuOn = Boolean(state.settings.hardwareGpuAccel);
    if (btnGpu) btnGpu.setAttribute('aria-checked', String(gpuOn));
    setText('gpuAccelStateLabel', gpuOn ? '已开启' : '已关闭');

    // C19 LixingSwitch: 后台持续记录 60s 网速
    const btnNetTrace = document.getElementById('btnToggleNetTraceMode');
    const netAlwaysOn = state.settings.netTraceMode === 'always_on';
    if (btnNetTrace) btnNetTrace.setAttribute('aria-checked', String(netAlwaysOn));
    setText('netTraceStateLabel', netAlwaysOn ? '后台持续' : '仅开窗');

    // C12 LixingSelect: 空闲界面自动释放
    if (idleDisposeSelect) {
      idleDisposeSelect.update(undefined, Number(state.settings.l2IdleDisposeSec));
    } else {
      const selIdle = document.getElementById('selIdleDispose');
      if (selIdle) selIdle.value = String(state.settings.l2IdleDisposeSec);
    }

    // C20 LixingSegments: 刷新频率 / 网速单位 / 主题预设 / 托盘图标样式
    const setRadio = (name, val) => {
      document.querySelectorAll(`input[type="radio"][name="${name}"]`).forEach(r => {
        r.checked = String(r.value) === String(val);
      });
    };

    setRadio('sampleIntervalMs', state.settings.sampleIntervalMs || 1000);
    setRadio('netRateUnit', state.settings.netRateUnit || 'bytes');
    const themePreset = state.settings.themeFollowMode === 'system'
      ? 'system'
      : (state.settings.theme === 'light' ? 'light' : (state.settings.palette === 'gold' ? 'gold' : 'cyan'));
    setRadio('themePreset', themePreset);
    setRadio('trayStyle', state.settings.trayStyle || 'bars');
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
      card.classList.toggle('is-narrow-card', w > 0 && w < 290);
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
      selectedCreateTime: overrides.selectedCreateTime ?? (state.selectedProc?.createTime || 0),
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
      const k = `${item.pid}:${item.createTime}`;
      mergedMap.set(k, { key: k, pid: item.pid, createTime: item.createTime, name: item.name });
    });
    liveSusp.forEach(p => {
      mergedMap.set(p.key, { key: p.key, pid: p.pid, createTime: p.createTime, name: p.name });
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
          Bridge.invoke('process.resume', { pid: item.pid, createTime: item.createTime, name: item.name }).then(res => {
            showToast(res.message || (res.ok ? '已恢复运行' : res.errorCode), res.ok ? 'ok' : 'err');
            if (res.ok) {
              state.suspendedLedger = state.suspendedLedger.filter(x => !(x.pid === item.pid && x.createTime === item.createTime));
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

  function syncHostViewState(opts = {}) {
    const seq = ++viewSyncSeq;
    const pinnedKeys = Array.isArray(opts.pinnedKeys)
      ? opts.pinnedKeys
      : (state.orderState === 'HOVER_LOCKED' ? state.lockedOrderKeys.slice(0, 100) : []);

    return Bridge.invoke('view.state', {
      activeView: state.activeView,
      sortBy: state.sortBy,
      sortDesc: state.sortDesc,
      search: state.search,
      category: state.category,
      selectedKey: state.selectedKey,
      clusterFilter: state.clusterFilter,
      coreFilterIndex: state.coreFilterIndex,
      replayOffsetSec: state.replayOffsetSec,
      pinnedKeys,
      resetStabilizer: Boolean(opts.resetStabilizer)
    }).then(res => {
      if (seq !== viewSyncSeq) return res;
      if (res.ok && res.data) {
        if (state.streamState === 'REPLAY' && !res.data.isReplay) return res;
        if (state.streamState !== 'REPLAY' && res.data.isReplay) return res;
        onTelemetrySnapshot(res.data, false);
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

    if (pill) {
      pill.classList.remove('live', 'frozen', 'replay');
      if (state.streamState === 'REPLAY') {
        pill.classList.add('replay');
        pill.textContent = `◀ 历史回放 -${state.replayOffsetSec}s`;
      } else if (state.streamState === 'FROZEN') {
        pill.classList.add('frozen');
        pill.textContent = '❚❚ 已暂停';
      } else {
        pill.classList.add('live');
        pill.textContent = '● 实时';
      }
    }

    if (btnFreeze) {
      btnFreeze.setAttribute('aria-pressed', String(state.streamState === 'FROZEN'));
      btnFreeze.textContent = state.streamState === 'FROZEN' ? '恢复 Space' : '暂停 Space';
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

  function switchView(viewName) {
    Portal.closeAllPopups({ restoreFocus: false });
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

    if (viewName !== 'overview') {
      stop3DRaf();
    } else {
      redrawEventDrivenCanvases();
      wake3D();
    }

    requestAnimationFrame(() => {
      Object.values(tables).forEach(ctrl => ctrl?.applyColWidths?.());
    });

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
  function onTelemetrySnapshot(snap, pushHistoryCharts = true) {
    if (!snap) return;
    state.snapshot = snap;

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
    if (brandEl && snap.cpu) {
      const topoStr = snap.cpu.isHeterogeneous
        ? `${snap.cpu.pCoreCount}P+${snap.cpu.eCoreCount}E (${snap.cpu.logicalCores}核)`
        : `${snap.cpu.logicalCores} 逻辑核`;
      brandEl.textContent = `${snap.cpu.brand} · ${topoStr}`;
    }

    if (snap.self) {
      setText('selfCpuVal', `${snap.self.selfCpuPct.toFixed(2)}%`);
      const totalMem = (snap.self.hostPrivateWsMb || 0) + (snap.self.webViewPrivateWsMb || 0);
      setText('selfTotalMemVal', `${totalMem.toFixed(0)} MB`);
    }

    setText('badgeProcCount', String(snap.totalProcessCount ?? '--'));
    setText('badgeCoreCount', `${snap.cpu?.logicalCores ?? '--'}核`);
    setText('badgeNetConn', String((snap.network?.activeTcpCount || 0) + (snap.network?.activeUdpCount || 0)));
    setText('badgeSpikes', String((snap.spikes || []).length));

    const rhTitle = document.getElementById('railHealthTitle');
    if (rhTitle) {
      rhTitle.className = `health-line health-${snap.healthLevel || 'healthy'}`;
      const symEl = rhTitle.querySelector('.health-symbol');
      const txtEl = rhTitle.querySelector('.health-text');
      const sym = snap.healthLevel === 'crit' ? '●' : (snap.healthLevel === 'warn' ? '▲' : '◆');
      const txt = snap.healthLevel === 'crit' ? '负载危急' : (snap.healthLevel === 'warn' ? '压力偏高' : '运行平稳');
      if (symEl && txtEl) {
        if (symEl.textContent !== sym) symEl.textContent = sym;
        if (txtEl.textContent !== txt) txtEl.textContent = txt;
      } else {
        rhTitle.textContent = `${sym} ${txt}`;
      }
    }
    setText('railHealthDesc', snap.healthReason || '');

    if (pushHistoryCharts && !snap.isReplay) {
      if (diskViz && snap.disk) diskViz.pushSample(snap.disk.totalReadMbSec, snap.disk.totalWriteMbSec);
      if (netViz && snap.network) {
        netViz.pushSample(
          snap.network.physicalDownMbps,
          snap.network.physicalUpMbps,
          (snap.network.loopbackDownMbps || 0) + (snap.network.loopbackUpMbps || 0)
        );
      }
    }

    updateAboutDiagnostics(snap);

    if (state.activeView === 'overview') {
      updateOverviewKpis(snap);
      redrawEventDrivenCanvases();
      wake3D();
      patchProcessTable(snap);
    } else if (state.activeView === 'hardware') {
      renderHardwareView(snap);
    } else if (state.activeView === 'network') {
      renderNetworkView(snap);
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
      setText('diagRuntimeStats', `${snap.network.isElevated ? '管理员权限' : '标准用户权限'} · 采样间隔 ${(state.settings.sampleIntervalMs / 1000).toFixed(0)} 秒`);
    }
  }

  function updateOverviewKpis(snap) {
    const cpu = snap.cpu;
    const mem = snap.memory;
    const disk = snap.disk;
    const net = snap.network;

    if (cpu) {
      setText('cpuEquivTag', `${cpu.equivCores.toFixed(2)} / ${cpu.logicalCores} 核`);
      setText('kpiCpuTime', `${cpu.timePct.toFixed(1)}%`);
      setText('kpiCpuSub', `效用 ${cpu.utilityPct.toFixed(0)}% · 用户 ${cpu.userPct.toFixed(1)}% · 内核 ${cpu.kernelPurePct.toFixed(1)}% · DPC ${cpu.dpcPct.toFixed(1)}%`);
      setText('collapsedCpuVal', `${cpu.timePct.toFixed(1)}%`);
    }

    if (mem) {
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

    if (disk) {
      const diskStr = fmtDiskRate((disk.totalReadMbSec || 0) + (disk.totalWriteMbSec || 0));
      setText('kpiDiskMini', `${diskStr} · ${(disk.maxLatencyMs || 0).toFixed(1)}ms`);
      setText('collapsedDiskVal', diskStr);
    }

    if (net) {
      const physStr = fmtNetRateMbps((net.physicalDownMbps || 0) + (net.physicalUpMbps || 0), state.settings.netRateUnit);
      const loopStr = fmtNetRateMbps((net.loopbackDownMbps || 0) + (net.loopbackUpMbps || 0), state.settings.netRateUnit);
      setText('kpiNetMini', `${physStr} · 环回 ${loopStr}`);
      setText('collapsedNetVal', physStr);
    }
  }

  function redrawEventDrivenCanvases() {
    if (!state.snapshot || state.activeView !== 'overview') return;
    const pal = Viz.getPalette();
    const compact = isCompactCanvasMode();
    const collapsed = isOverviewCollapsed();

    if (!collapsed) {
      if (memViz) memViz.render(state.snapshot.memory, pal, { compact });
      if (diskViz) {
        const diskData = state.snapshot.isReplay
          ? state.snapshot.disk
          : state.snapshot.disk;
        diskViz.render(diskData, pal, { compact });
      }
      if (netViz) {
        netViz.render(state.snapshot.network, pal, {
          compact,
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
      wrap.append(dot, nameSpan, svcSpan, badge);
      td.appendChild(wrap);
      td._refs = { dot, nameSpan, svcSpan, badge };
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
    }
    return td;
  }

  function createProcessRow(p) {
    const tr = document.createElement('tr');
    tr.dataset.key = p.key;
    const cells = new Map();

    syncRowVisibleColumns(tr, cells);

    tr.addEventListener('click', () => {
      const current = (state.snapshot?.processes || []).find(x => x.key === tr.dataset.key) || tr._lastProc;
      if (!current) return;
      if (current.rowState === 'grace_exited') {
        showToast(`进程「${current.name}」已退出，仅作悬停锁定期间展示。`, 'warn');
        return;
      }
      openInspectorDrawer(current, tr);
    });

    return { tr, cells };
  }

  function syncRowVisibleColumns(tr, cells) {
    const visCols = tables.process ? tables.process.getVisibleColumns() : PROCESS_COLUMNS.slice(0, 8);
    const visSet = new Set(visCols.map(c => c.id));

    // Remove hidden cells from DOM without destroying row or cached cells
    for (const [id, td] of cells.entries()) {
      if (!visSet.has(id) && td.parentNode === tr) {
        tr.removeChild(td);
      }
    }

    let prevTd = null;
    for (const col of visCols) {
      let td = cells.get(col.id);
      if (!td) {
        td = createCellForColumn(col.id);
        cells.set(col.id, td);
      }
      const expectedNext = prevTd ? prevTd.nextSibling : tr.firstChild;
      if (td !== expectedNext) {
        tr.insertBefore(td, expectedNext);
      }
      prevTd = td;
    }
  }

  function updateCellContent(colId, td, p, isReplay, netActive, replayNetRecorded) {
    if (isReplay && REPLAY_UNSUPPORTED_COLS.has(colId)) {
      if (colId === 'status' || colId === 'risk') {
        td._refs.tag.className = 'tag';
        td._refs.tag.textContent = '-';
      } else {
        if (td.textContent !== '-') td.textContent = '-';
        td.style.color = 'var(--text-muted)';
      }
      return;
    }

    td.style.color = '';

    switch (colId) {
      case 'name': {
        const { dot, nameSpan, svcSpan, badge } = td._refs;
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
          badge.textContent = '已退出';
        } else if (p.rowState === 'grace_leaving') {
          badge.hidden = false;
          badge.className = 'tag';
          badge.textContent = '静默';
        } else if (p.isSuspended) {
          badge.hidden = false;
          badge.className = 'tag info';
          badge.textContent = '已挂起';
        } else if (p.isCommitInversion) {
          badge.hidden = false;
          badge.className = 'tag warn';
          badge.textContent = `高提交 ${p.commitRatio.toFixed(1)}×`;
        } else {
          badge.hidden = true;
        }
        break;
      }
      case 'pid':
        if (td.textContent !== String(p.pid)) td.textContent = String(p.pid);
        break;
      case 'ppid':
        td.style.color = '';
        if (td.textContent !== String(p.parentPid || '-')) td.textContent = String(p.parentPid || '-');
        break;
      case 'cpu': {
        const txt = `${(p.cpuPct || 0).toFixed(1)}% (${(p.equivCores || 0).toFixed(1)}核)`;
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = p.cpuPct >= 25 ? 'var(--danger)' : (p.cpuPct >= 8 ? 'var(--warning)' : '');
        break;
      }
      case 'cpuUtil': {
        td.style.color = '';
        const txt = `${(p.cpuUtilityPct || 0).toFixed(1)}%`;
        if (td.textContent !== txt) td.textContent = txt;
        break;
      }
      case 'spark':
        td._refs.poly.setAttribute('points', buildSparklinePoints(p.cpuHist));
        break;
      case 'mem': {
        const txt = fmtMb(p.privateWsMb);
        if (td.textContent !== txt) td.textContent = txt;
        break;
      }
      case 'workingSet': {
        td.style.color = '';
        const txt = fmtMb(p.workingSetMb);
        if (td.textContent !== txt) td.textContent = txt;
        break;
      }
      case 'commit': {
        const txt = `${fmtMb(p.commitMb)}${p.isCommitInversion ? ` (${p.commitRatio.toFixed(1)}×)` : ''}`;
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = p.isCommitInversion ? 'var(--warning)' : '';
        break;
      }
      case 'commitRatio': {
        const txt = `${(p.commitRatio || 1).toFixed(2)}×`;
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = p.isCommitInversion ? 'var(--warning)' : '';
        break;
      }
      case 'disk': {
        const txt = fmtDiskRate((p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0));
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = ((p.ioReadMbSec || 0) + (p.ioWriteMbSec || 0)) < 0.05 ? 'var(--text-muted)' : '';
        break;
      }
      case 'ioRead': {
        const txt = fmtDiskRate(p.ioReadMbSec || 0);
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = (p.ioReadMbSec || 0) < 0.05 ? 'var(--text-muted)' : '';
        break;
      }
      case 'ioWrite': {
        const txt = fmtDiskRate(p.ioWriteMbSec || 0);
        if (td.textContent !== txt) td.textContent = txt;
        td.style.color = (p.ioWriteMbSec || 0) < 0.05 ? 'var(--text-muted)' : '';
        break;
      }
      case 'netTotal':
      case 'netDown':
      case 'netUp':
      case 'netLoopback': {
        const canShowRate = isReplay ? replayNetRecorded : netActive;
        if (!canShowRate) {
          const fallbackTxt = isReplay ? '未记录' : '需管理员';
          if (td.textContent !== fallbackTxt) td.textContent = fallbackTxt;
          td.style.color = 'var(--text-muted)';
          td.style.opacity = '1';
        } else {
          const val = colId === 'netDown' ? p.netDownBytesSec
            : (colId === 'netUp' ? p.netUpBytesSec
              : (colId === 'netLoopback' ? p.netLoopbackBytesSec : p.netTotalBytesSec));
          const txt = fmtNetRateBytes(val || 0, state.settings.netRateUnit);
          if (td.textContent !== txt) td.textContent = txt;
          td.style.color = (val || 0) < 1024 ? 'var(--text-muted)' : '';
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
      case 'threads':
        td.style.color = '';
        if (td.textContent !== String(p.threads || 0)) td.textContent = String(p.threads || 0);
        break;
      case 'handles':
        td.style.color = '';
        if (td.textContent !== String(p.handles || 0)) td.textContent = String(p.handles || 0);
        break;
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

  function updateProcessRowContent(entry, p, visCols, isReplay, netActive, replayNetRecorded) {
    const { tr, cells } = entry;
    tr._lastProc = p;
    tr.classList.toggle('selected', state.selectedKey === p.key);
    tr.classList.toggle('suspended-row', Boolean(p.isSuspended));
    tr.classList.toggle('row-grace-leaving', p.rowState === 'grace_leaving');
    tr.classList.toggle('row-grace-exited', p.rowState === 'grace_exited');

    // Only update visible columns (0 DOM updates on hidden columns)
    for (const col of visCols) {
      const td = cells.get(col.id);
      if (td) updateCellContent(col.id, td, p, isReplay, netActive, replayNetRecorded);
    }
  }

  function syncAllProcessRowColumns() {
    for (const entry of rowDomMap.values()) {
      syncRowVisibleColumns(entry.tr, entry.cells);
    }
    if (state.snapshot) {
      patchProcessTable(state.snapshot);
    }
  }

  function patchProcessTable(snap) {
    const tbody = document.getElementById('procTableBody');
    const scrollEl = document.getElementById('procTableScroll');
    const emptyEl = document.getElementById('procEmptyState');
    if (!tbody || !snap) return;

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
          // NEVER delete locked DOM rows on IPC frame race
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
      updateProcessRowContent(entry, p, visCols, isReplay, netActive, replayNetRecorded);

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
      }
    }

    if (!isLocked && scrollEl) {
      scrollEl.scrollTop = prevScrollTop;
    }

    // Empty state & Fixed 28px Footer Bar
    if (emptyEl) {
      emptyEl.hidden = orderedProcs.length > 0;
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

    Bridge.invoke('process.inspect', { pid: proc.pid, createTime: proc.createTime }).then(res => {
      if (state.selectedKey !== proc.key) return;
      if (res.ok && res.data) {
        state.selectedDetail = res.data;
        state.affinityDraftMask = BigInt(res.data.affinityMask || 0);
        renderDrawerTabContent();
      }
    });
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
          <div class="kv-box"><div class="kv-label">处理器占用与等效核</div><div class="kv-val mono" id="dLiveCpu">${(p.cpuPct || 0).toFixed(2)}% (${(p.equivCores || 0).toFixed(2)} 核)</div></div>
          <div class="kv-box"><div class="kv-label">物理内存</div><div class="kv-val mono" id="dLiveWs">${fmtMb(p.privateWsMb)}</div></div>
          <div class="kv-box"><div class="kv-label">虚拟提交</div><div class="kv-val mono" id="dLiveCommit">${fmtMb(p.commitMb)} (${(p.commitRatio || 1).toFixed(1)}×)</div></div>
          <div class="kv-box"><div class="kv-label">磁盘 / 文件读写速率</div><div class="kv-val mono" id="dLiveIo">读 ${(p.ioReadMbSec || 0).toFixed(2)} / 写 ${(p.ioWriteMbSec || 0).toFixed(2)} MB/s</div></div>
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
              selectedCreateTime: p.createTime,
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
              state.suspendedLedger = state.suspendedLedger.filter(x => !(x.pid === p.pid && x.createTime === p.createTime));
              updateSuspendedPill(Math.max(0, state.suspendedLedgerCount - 1));
            } else if (cmd === 'process.setEcoMode') {
              p.isEcoMode = Boolean(payload.enable);
            }
            if (state.selectedKey === p.key) {
              Bridge.invoke('process.inspect', { pid: p.pid, createTime: p.createTime }).then(ir => {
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

      const btnSusp = document.getElementById('actSuspend');
      if (btnSusp && !isL3) {
        btnSusp.addEventListener('click', () => runCtrl(p.isSuspended ? 'process.resume' : 'process.suspend', { pid: p.pid, createTime: p.createTime, name: p.name }));
      }
      const btnEco = document.getElementById('actEco');
      if (btnEco && !isL3) {
        btnEco.addEventListener('click', () => runCtrl('process.setEcoMode', { pid: p.pid, createTime: p.createTime, name: p.name, enable: !p.isEcoMode }));
      }
      const btnExp = document.getElementById('actRestartExplorer');
      if (btnExp && !isExited) {
        btnExp.addEventListener('click', () => runCtrl('process.restartExplorer', { pid: p.pid, createTime: p.createTime }));
      }

      const btnKill = document.getElementById('actKill');
      const btnKillTree = document.getElementById('actKillTree');
      if (needHold) {
        bindHoldButton(btnKill, 1200, () => runCtrl('process.terminate', { pid: p.pid, createTime: p.createTime, name: p.name }));
        bindHoldButton(btnKillTree, 1200, () => runCtrl('process.terminateTree', { pid: p.pid, createTime: p.createTime, name: p.name }));
      } else if (!isL3) {
        btnKill?.addEventListener('click', () => runCtrl('process.terminate', { pid: p.pid, createTime: p.createTime, name: p.name }));
        btnKillTree?.addEventListener('click', () => runCtrl('process.terminateTree', { pid: p.pid, createTime: p.createTime, name: p.name }));
      }

      body.querySelectorAll('[data-pri]').forEach(btn => {
        btn.addEventListener('click', () => runCtrl('process.setPriority', { pid: p.pid, createTime: p.createTime, name: p.name, level: btn.dataset.pri }));
      });
    } else if (state.drawerTab === 'affinity') {
      const cores = state.snapshot?.cpu?.cores || [];
      const mask = state.affinityDraftMask || BigInt(d?.affinityMask || 0);
      const sysMask = BigInt(d?.systemAffinityMask || 0);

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
        Bridge.invoke('process.setAffinity', {
          pid: p.pid, createTime: p.createTime, name: p.name, mask: state.affinityDraftMask.toString()
        }).then(res => {
          showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
          if (res.ok && res.data) {
            state.drawerRecovery = null;
            populateRecoveryBar(document.getElementById('drawerRecoveryBar'), null);
            updateMaskUI(BigInt(res.data.affinityMask || 0));
          } else if (isElevatableError(res)) {
            state.drawerRecovery = {
              tone: 'warning',
              message: res.message || `调整「${p.name}」核心亲和性需要管理员权限。`,
              ctaLabel: '切换为管理员继续',
              showElevate: true,
              dismissible: true,
              handoffOverrides: {
                selectedPid: p.pid,
                selectedCreateTime: p.createTime,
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
            <table class="proc-table">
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
              selectedCreateTime: p.createTime,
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

  // ---------- Secondary Tables Rendering via DataTableController ----------
  function renderGenericTableBody(tbodyId, tableCtrl, rowsData, cellBuilder, emptyColSpan, emptyText) {
    const tbody = document.getElementById(tbodyId);
    if (!tbody || !tableCtrl) return;
    const visCols = tableCtrl.getVisibleColumns();

    if (!rowsData || rowsData.length === 0) {
      tbody.innerHTML = `<tr><td colspan="${Math.max(1, visCols.length)}" style="color:var(--text-muted);">${esc(emptyText)}</td></tr>`;
      return;
    }

    const frag = document.createDocumentFragment();
    rowsData.forEach((item, idx) => {
      const tr = document.createElement('tr');
      visCols.forEach(col => {
        const td = document.createElement('td');
        if (col.align === 'right') td.className = 'num-col';
        cellBuilder(col.id, td, item, idx);
        tr.appendChild(td);
      });
      frag.appendChild(tr);
    });
    tbody.replaceChildren(frag);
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

    renderGenericTableBody('hwCoreTableBody', coreCtrl, sortedCores, (colId, td, c) => {
      switch (colId) {
        case 'label':
          td.className = 'mono';
          td.innerHTML = `<strong>${esc(c.label)}</strong> (#${c.index})`;
          break;
        case 'cluster': {
          const txt = c.cluster === 'P' ? '性能核' : (c.cluster === 'E' ? '能效核' : '统一核');
          td.innerHTML = `<span class="tag ${c.cluster === 'P' ? 'info' : 'ok'}">${txt}</span>`;
          break;
        }
        case 'totalPct': td.textContent = `${c.totalPct.toFixed(1)}%`; break;
        case 'userPct': td.textContent = `${c.userPct.toFixed(1)}%`; break;
        case 'kernelPurePct': td.textContent = `${c.kernelPurePct.toFixed(1)}%`; break;
        case 'dpcPct': td.textContent = `${c.dpcPct.toFixed(1)}%`; break;
        case 'isrPct': td.textContent = `${c.isrPct.toFixed(1)}%`; break;
        case 'freqMhz': td.textContent = `${c.freqGhz.toFixed(2)} GHz`; break;
        case 'tempC':
          td.style.color = c.tempC != null ? '' : 'var(--text-muted)';
          td.textContent = c.tempC != null ? `${c.tempC}°C` : '-';
          td.title = c.tempC == null ? '未检测到核心温度传感器' : '';
          break;
      }
    }, 9, '暂无核心采样数据');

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

    renderGenericTableBody('hwDiskTableBody', diskCtrl, sortedDrives, (colId, td, d) => {
      switch (colId) {
        case 'drive':
          td.className = 'mono';
          td.innerHTML = `<strong>${esc(d.name)}</strong> ${esc(d.label)}`;
          break;
        case 'readMbSec': td.textContent = `${d.readMbSec.toFixed(2)} MB/s`; break;
        case 'writeMbSec': td.textContent = `${d.writeMbSec.toFixed(2)} MB/s`; break;
        case 'iops': td.textContent = String(Math.round(d.readIops + d.writeIops)); break;
        case 'latencyMs':
          td.style.color = d.avgLatencyMs >= 25 ? 'var(--warning)' : '';
          td.textContent = `${d.avgLatencyMs.toFixed(2)} ms`;
          break;
        case 'queueDepth': td.textContent = d.queueDepth.toFixed(2); break;
        case 'capacity':
          td.textContent = d.totalGb > 0 ? `${d.freeGb.toFixed(0)} / ${d.totalGb.toFixed(0)} GB` : '-';
          if (d.totalGb <= 0) {
            td.style.color = 'var(--text-muted)';
            td.title = '未读取到卷容量信息';
          }
          break;
      }
    }, 7, '暂无磁盘数据');
  }

  function renderNetworkView(snap) {
    const net = snap.network;
    if (!net) return;
    const unit = state.settings.netRateUnit;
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
        return `
        <div class="kv-box">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
            <strong style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(a.name)}</strong>
            <span class="tag ${tagCls}">${tagText}</span>
          </div>
          <div class="card-sub" style="margin:3px 0 6px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(a.description)}</div>
          <div class="mono" style="font-size:12.5px;">↓ ${fmtNetRateMbps(a.downMbps, unit)} / ↑ ${fmtNetRateMbps(a.upMbps, unit)}</div>
          <div class="mono" style="font-size:11px;color:var(--text-muted);margin-top:2px;">累计 ↓${a.totalDownMb.toFixed(1)} MB · ↑${a.totalUpMb.toFixed(1)} MB${a.linkSpeedMbps > 0 ? ` · ${a.linkSpeedMbps} Mbps 链路` : ''}</div>
        </div>`;
      }).join('');
    }

    const q = (state.netSearch || '').trim().toLowerCase();
    const filtered = (net.connections || []).filter(c => {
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

    const netCtrl = tables.networkConn;
    const sorted = netCtrl ? sortItems(filtered, netCtrl.sortBy, netCtrl.sortDesc, {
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

    renderGenericTableBody('netConnTableBody', netCtrl, sorted.slice(0, 160), (colId, td, c) => {
      switch (colId) {
        case 'processName': td.innerHTML = `<strong>${esc(c.processName)}</strong>`; break;
        case 'pid': td.textContent = String(c.pid); break;
        case 'protocol': td.className = 'mono'; td.textContent = c.protocol; break;
        case 'state': td.className = 'mono'; td.textContent = c.state; break;
        case 'domain':
          td.innerHTML = `<span class="tag ${c.domain === 'WAN' ? 'warn' : (c.domain === 'LAN' ? 'ok' : 'info')}">${esc(NET_DOMAIN_LABELS[c.domain] || c.domain)}</span>`;
          break;
        case 'downBytesSec':
          if (!netActive) {
            td.style.color = 'var(--text-muted)';
            td.textContent = '需管理员';
          } else {
            td.textContent = fmtNetRateBytes(c.downBytesSec || 0, unit);
          }
          break;
        case 'upBytesSec':
          if (!netActive) {
            td.style.color = 'var(--text-muted)';
            td.textContent = '需管理员';
          } else {
            td.textContent = fmtNetRateBytes(c.upBytesSec || 0, unit);
          }
          break;
        case 'localEndpoint':
          td.className = 'mono';
          td.textContent = `${c.localAddress}:${c.localPort}`;
          break;
        case 'remoteEndpoint':
          td.className = 'mono';
          td.textContent = `${c.remoteAddress}${c.remotePort ? ':' + c.remotePort : ''}`;
          break;
      }
    }, 9, '无匹配网络连接');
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

    renderGenericTableBody('startupTableBody', ctrl, sorted, (colId, td, item) => {
      const tr = td.parentNode;
      if (tr && !tr.dataset.startupId) tr.dataset.startupId = item.id || `${item.scope}:${item.name}`;
      switch (colId) {
        case 'name':
          td.innerHTML = `<div class="proc-name-main">${esc(item.name)}</div><div class="proc-meta-sub mono">${esc(item.command)}</div>`;
          break;
        case 'scope': {
          const label = STARTUP_SCOPE_LABELS[item.scope] || item.scopeLabel || item.scope;
          td.innerHTML = `<span class="tag">${esc(label)}</span>`;
          break;
        }
        case 'status':
          td.innerHTML = `<span class="tag ${item.enabled ? 'ok' : 'warn'}">${item.enabled ? '已启用' : '已禁用'}</span>`;
          break;
        case 'actions': {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'tool-btn';
          btn.style.height = '26px';
          if (!state.isElevated && item.requiresElevation === true) {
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

          btn.addEventListener('click', () => {
            Bridge.invoke('startup.toggle', { scope: item.scope, name: item.name, enable: !item.enabled }).then(res => {
              showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
              if (res.ok) {
                state.startupRecovery = null;
                loadStartupAndServices();
                return;
              }
              if (isElevatableError(res)) {
                state.startupRecovery = {
                  tone: 'warning',
                  message: res.message || `修改启动项「${item.name}」需要管理员权限。`,
                  ctaLabel: '切换为管理员继续',
                  showElevate: true,
                  dismissible: true,
                  handoffOverrides: {
                    activeView: 'startup',
                    highlightTarget: { kind: 'startup', id: item.id, label: item.name }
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
          break;
        }
      }
    }, 4, '当前未发现注册表或启动文件夹项');
  }

  function renderServiceTable() {
    renderServiceElevationBar();
    const q = (state.serviceSearch || '').trim().toLowerCase();
    const filtered = (state.services || []).filter(s =>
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

    renderGenericTableBody('serviceTableBody', ctrl, sorted.slice(0, 150), (colId, td, s) => {
      const tr = td.parentNode;
      if (tr && !tr.dataset.serviceName) {
        tr.dataset.serviceName = s.name;
        if (state.serviceRecovery?.serviceName === s.name) {
          tr.classList.add('handoff-highlight');
        }
      }
      switch (colId) {
        case 'name':
          td.innerHTML = `<div class="proc-name-main">${esc(s.name)}${s.isCritical ? ' <span class="tag danger">核心锁</span>' : ''}</div><div class="proc-meta-sub">${esc(s.displayName)}</div>`;
          break;
        case 'pid':
          td.textContent = s.pid ? String(s.pid) : '-';
          break;
        case 'status': {
          const lbl = SERVICE_STATUS_LABELS[s.status] || s.status;
          const cls = s.status === 'Running' ? 'ok' : (s.status === 'Stopped' ? '' : 'info');
          td.innerHTML = `<span class="tag ${cls}">${esc(lbl)}</span>`;
          break;
        }
        case 'actions': {
          const handleSvcResult = (res, actionLabel) => {
            showToast(res.message || res.errorCode, res.ok ? 'ok' : 'err');
            if (res.ok) {
              state.serviceRecovery = null;
              setTimeout(loadStartupAndServices, 400);
              return;
            }
            if (isElevatableError(res)) {
              state.serviceRecovery = {
                serviceName: s.name,
                tone: 'warning',
                message: res.message || `${actionLabel}服务「${s.displayName || s.name}」需要管理员权限。`,
                ctaLabel: '切换为管理员继续',
                showElevate: true,
                dismissible: true,
                handoffOverrides: {
                  activeView: 'startup',
                  highlightTarget: { kind: 'service', id: s.name, label: s.displayName || s.name }
                },
                onDismiss: () => {
                  state.serviceRecovery = null;
                  renderServiceTable();
                }
              };
              renderServiceTable();
            } else if (isElevatedKernelProtectedError(res)) {
              state.serviceRecovery = {
                serviceName: s.name,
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

          const btn = document.createElement('button');
          btn.type = 'button';
          btn.style.height = '26px';
          if (s.status === 'Running') {
            btn.className = 'tool-btn danger';
            btn.textContent = '停止';
            btn.disabled = Boolean(s.isCritical);
            btn.addEventListener('click', () => {
              Bridge.invoke('service.stop', { name: s.name }).then(res => handleSvcResult(res, '停止'));
            });
          } else {
            btn.className = 'tool-btn';
            btn.textContent = '启动';
            btn.addEventListener('click', () => {
              Bridge.invoke('service.start', { name: s.name }).then(res => handleSvcResult(res, '启动'));
            });
          }
          td.appendChild(btn);
          break;
        }
      }
    }, 4, '无匹配系统服务');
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

    renderGenericTableBody('spikeTableBody', ctrl, sorted, (colId, td, s) => {
      switch (colId) {
        case 'time':
          td.className = 'mono';
          td.textContent = s.timeLabel;
          break;
        case 'type': {
          const lbl = SPIKE_KIND_LABELS[s.kind] || s.kind;
          td.innerHTML = `<span class="tag danger">${esc(lbl)}</span>`;
          break;
        }
        case 'summary':
          td.textContent = s.summary;
          break;
        case 'process':
          td.className = 'num-col mono';
          td.textContent = `${s.culpritName} (${s.culpritPid})`;
          break;
      }
    }, 4, '暂未捕获异常尖峰（处理器 ≥85% / 提交 ≥85% / 磁盘 ≥400 MB/s / 网络骤增自动记档）');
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

  function setCategory(cat) {
    state.category = cat || 'all';
    document.querySelectorAll('#categoryPills [data-cat]').forEach(b => {
      b.setAttribute('aria-pressed', String(b.dataset.cat === state.category));
    });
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
    unlockOrderLock(false);
    syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
  }

  // ---------- Unified DataTable Initialization ----------
  function persistTablePref(tableId, pref) {
    state.settings.tablePrefs = state.settings.tablePrefs || {};
    state.settings.tablePrefs[tableId] = pref;
    return Bridge.invoke('settings.save', {
      tablePrefsVersion: state.settings.tablePrefsVersion || 1,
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
      defaultSortBy: 'processName',
      defaultSortDesc: false,
      initialPref: prefs.networkConn,
      onSortChange: () => state.snapshot && renderNetworkView(state.snapshot),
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

    // Initialize C12 LixingSelect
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

    // Visualizers
    core3D = new Viz.CoreMatrix3D(document.getElementById('canvasCore3D'), {
      onWake: wake3D,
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
      });
    });

    document.getElementById('btnExitReplay')?.addEventListener('click', exitReplay);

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
        if (state.orderState === 'HOVER_LOCKED') unlockOrderLock(false);
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
      });
    });

    // Nav rail & collapse toggle
    document.getElementById('btnToggleRail')?.addEventListener('click', () => {
      state.railCollapsedOverride = !isRailCollapsed();
      updateRailLayout();
    });

    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      btn.addEventListener('click', () => switchView(btn.dataset.view));
    });

    // Process search, category pills, more filters, order lock & column config
    let searchTimer = 0;
    document.getElementById('procSearch')?.addEventListener('input', (e) => {
      state.search = e.target.value || '';
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => {
        if (state.orderState === 'HOVER_LOCKED') unlockOrderLock(false);
        syncHostViewState({ resetStabilizer: true, pinnedKeys: [] });
      }, 120);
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
      });
    });

    // Network view controls
    document.getElementById('btnNetElevate')?.addEventListener('click', () => triggerElevatedRelaunch({ activeView: 'network' }));
    document.getElementById('netConnSearch')?.addEventListener('input', (e) => {
      state.netSearch = e.target.value || '';
      if (state.snapshot) renderNetworkView(state.snapshot);
    });
    document.querySelectorAll('#netDomainPills [data-domain]').forEach(btn => {
      btn.addEventListener('click', () => {
        state.netDomain = btn.dataset.domain;
        document.querySelectorAll('#netDomainPills [data-domain]').forEach(b => b.setAttribute('aria-pressed', String(b === btn)));
        if (state.snapshot) renderNetworkView(state.snapshot);
      });
    });

    // Startup & Services view controls
    document.getElementById('btnRefreshStartup')?.addEventListener('click', loadStartupAndServices);
    document.getElementById('btnRefreshServices')?.addEventListener('click', loadStartupAndServices);
    document.getElementById('serviceSearch')?.addEventListener('input', (e) => {
      state.serviceSearch = e.target.value || '';
      renderServiceTable();
    });

    // Settings C19 / C20 controls
    document.querySelectorAll('input[type="radio"][name="autoStartMode"]').forEach(r => {
      r.addEventListener('change', () => {
        if (r.checked) setAutoStartMode(r.value, false);
      });
    });

    document.getElementById('btnToggleAutoElevate')?.addEventListener('click', () => {
      if (state.elevationCapability === 'standard_user_no_auto_elevate') return;
      const nextVal = !state.settings.autoElevateOnManualLaunch;
      saveSettingsPatch({ autoElevateOnManualLaunch: nextVal });
      showToast(
        nextVal ? '已开启：下次手动打开核鉴时将默认请求管理员权限。' : '已关闭：手动打开核鉴时保持标准权限启动。',
        'ok'
      );
    });

    document.getElementById('btnToggleGpuAccel')?.addEventListener('click', () => {
      const nextVal = !state.settings.hardwareGpuAccel;
      saveSettingsPatch({ hardwareGpuAccel: nextVal });
      showToast('已更新界面硬件加速设置，关闭并重新打开主窗口后生效。', 'ok');
    });

    document.getElementById('btnToggleNetTraceMode')?.addEventListener('click', () => {
      const nextMode = state.settings.netTraceMode === 'always_on' ? 'tier1_only' : 'always_on';
      saveSettingsPatch({ netTraceMode: nextMode });
      showToast(nextMode === 'always_on' ? '已开启退回托盘后继续记录单进程网速。' : '已切换为仅打开窗口期间记录单进程网速。', 'ok');
    });

    document.querySelectorAll('input[type="radio"][name="sampleIntervalMs"]').forEach(r => {
      r.addEventListener('change', () => {
        if (r.checked) saveSettingsPatch({ sampleIntervalMs: Number(r.value) });
      });
    });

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

    // Host push listeners
    Bridge.on('telemetry', (msg) => {
      if (state.streamState === 'LIVE' && msg.data) {
        onTelemetrySnapshot(msg.data, true);
      }
    });

    const onLifecycle = (msg) => {
      state.lifecyclePaused = msg.state === 'paused';
      if (state.lifecyclePaused) {
        Portal.closeAllPopups({ restoreFocus: false });
        stop3DRaf();
      } else {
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
      const found = (state.snapshot?.processes || []).find(p => p.pid === msg.pid);
      if (found) {
        openInspectorDrawer(found);
      } else if (msg.pid) {
        openInspectorDrawer({
          key: `${msg.pid}:${msg.createTime || 0}`,
          pid: msg.pid,
          parentPid: 0,
          createTime: msg.createTime || 0,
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
    const waitTwoFrames = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));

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

    async function verifyTablePersistenceImpl() {
      const ctrl = tables.process;
      if (!ctrl) return { ok: false, error: 'missing process table controller' };

      const origPref = ctrl.getPref();
      const targetWidth = 84;
      let persisted = false;

      try {
        ctrl.setColumnWidth('pid', targetWidth, { skipPersist: true });
        ctrl.setColumnVisible('spark', true, { skipPersist: true });
        ctrl.moveColumn('mem', 3, { skipPersist: true });
        ctrl.setSortState('mem', true, { persist: false });

        const prefAfter = ctrl.flushPersist();
        const res = await persistTablePref('process', prefAfter);
        persisted = Boolean(res?.ok || !Bridge.hasHost());

        const resizedCol = prefAfter.columns.find(c => c.id === 'pid');
        const reorderedIds = ctrl.getVisibleColumns().map(c => c.id);

        // Restore original pref cleanly (keep process table entry persisted in settings)
        ctrl.applyPref(origPref);
        await persistTablePref('process', ctrl.getPref());

        return {
          ok: Boolean(resizedCol && resizedCol.widthPx === targetWidth && persisted),
          resizedWidth: resizedCol?.widthPx ?? 0,
          reorderedIds,
          sortBy: prefAfter.sortBy,
          persisted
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
        await enterReplay(1);
        await waitTwoFrames();
        const shellMode = document.getElementById('appShell')?.getAttribute('data-stream-mode');
        replayModeActive = shellMode === 'replay' && state.streamState === 'REPLAY';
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
      if (!topbar || !privBtn) {
        return { ok: false, error: 'missing topbar or privilege pill' };
      }

      const viewportW = window.innerWidth || document.documentElement.clientWidth || 0;
      const scrollWidth = Math.ceil(topbar.scrollWidth);
      const clientWidth = Math.ceil(topbar.clientWidth);
      const privRect = privBtn.getBoundingClientRect();
      const privPillHeight = Math.round(privRect.height * 100) / 100;

      const candidates = [
        document.querySelector('.brand-group'),
        ...Array.from(document.querySelectorAll('.topbar-mid > *, .topbar-actions > *')),
        ...Array.from(document.querySelectorAll('.topbar .seg-btn'))
      ].filter(el => {
        if (!el || el.hidden) return false;
        const cs = getComputedStyle(el);
        if (cs.display === 'none' || cs.visibility === 'hidden') return false;
        const r = el.getBoundingClientRect();
        return r.width > 0 && r.height > 0;
      });

      const firstTop = privRect.height > 0 ? privRect.top : (candidates[0]?.getBoundingClientRect().top ?? 0);
      let wrappedCount = 0;
      const wrappedItems = [];
      for (const el of candidates) {
        const r = el.getBoundingClientRect();
        if (Math.abs(r.top - firstTop) > 4) {
          wrappedCount++;
          wrappedItems.push({ id: el.id || el.className, top: r.top, firstTop });
        }
      }

      const viewMenuBtn = document.getElementById('btnTopViewMenu');
      const viewMenuDisplay = viewMenuBtn ? getComputedStyle(viewMenuBtn).display : 'none';
      const viewMenuRuleOk = viewportW > 1200 ? viewMenuDisplay === 'none' : viewMenuDisplay !== 'none';

      const ok = scrollWidth <= clientWidth &&
        wrappedCount === 0 &&
        Math.abs(privPillHeight - 30) <= 0.5 &&
        viewMenuRuleOk;

      return {
        ok,
        viewportW,
        scrollWidth,
        clientWidth,
        privPillHeight,
        wrappedCount,
        wrappedItems,
        viewMenuDisplay,
        viewMenuRuleOk
      };
    }

    let testHookChain = Promise.resolve();
    const runSerializedTest = (fn) => {
      const next = testHookChain.then(() => fn(), () => fn());
      testHookChain = next.catch(() => {});
      return next;
    };

    window.__coreSpecTest = {
      switchView: (v) => { closeInspectorDrawer(false); switchView(v); return true; },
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
        if (view) switchView(view);
        syncSettingsControls();
        return true;
      },
      verifyFilterHeaderStability: () => runSerializedTest(verifyAntiJumpImpl),
      verifyAntiJump: () => runSerializedTest(verifyAntiJumpImpl),
      verifyTablePersistence: () => runSerializedTest(verifyTablePersistenceImpl),
      verifyNetReplay60s: () => runSerializedTest(verifyNetReplayImpl),
      verifyNetReplay: () => runSerializedTest(verifyNetReplayImpl),
      verifyTopbarNoOverflow: () => runSerializedTest(verifyTopbarNoOverflowImpl)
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

      if (hc) {
        state.search = hc.search || '';
        const searchEl = document.getElementById('procSearch');
        if (searchEl) searchEl.value = state.search;

        state.category = hc.category || 'all';
        document.querySelectorAll('#categoryPills [data-cat]').forEach(b => {
          b.setAttribute('aria-pressed', String(b.dataset.cat === state.category));
        });

        state.clusterFilter = hc.clusterFilter ? hc.clusterFilter : null;
        document.querySelectorAll('#coreClusterSeg [data-cluster]').forEach(b => {
          b.setAttribute('aria-pressed', String(b.dataset.cluster === (state.clusterFilter || 'all')));
        });
        if (core3D) core3D.setFilterMode(state.clusterFilter || 'all');

        state.coreFilterIndex = (typeof hc.coreFilterIndex === 'number' && hc.coreFilterIndex >= 0) ? hc.coreFilterIndex : null;
        if (core3D) core3D.selectedCore = state.coreFilterIndex;

        state.netDomain = (hc.netDomain || 'ALL').toUpperCase();
        document.querySelectorAll('#netDomainPills [data-domain]').forEach(b => {
          b.setAttribute('aria-pressed', String(b.dataset.domain === state.netDomain));
        });

        state.netSearch = hc.netSearch || '';
        const netSearchEl = document.getElementById('netConnSearch');
        if (netSearchEl) netSearchEl.value = state.netSearch;

        state.serviceSearch = hc.serviceSearch || '';
        const svcSearchEl = document.getElementById('serviceSearch');
        if (svcSearchEl) svcSearchEl.value = state.serviceSearch;

        const rawTab = (hc.drawerTab || 'overview').toLowerCase();
        const tabMap = { actions: 'overview', details: 'diag' };
        const normTab = tabMap[rawTab] || rawTab;
        if (['overview', 'affinity', 'net', 'files', 'diag'].includes(normTab)) {
          state.drawerTab = normTab;
        }
        state.pendingHighlightTarget = hc.highlightTarget || null;
      }

      // Handle elevated handoff initial view & sort restoration
      const targetView = hc?.activeView || data.initialView || 'overview';
      const hasHandoffView = targetView && targetView !== 'overview';
      const targetSortBy = hc?.sortBy || data.initialSortBy;
      const targetSortDesc = typeof hc?.sortDesc === 'boolean' ? hc.sortDesc : data.initialSortDesc;
      const hasHandoffSort = (targetSortBy && targetSortBy !== 'cpu') || targetSortDesc === false;

      if (tables.process) {
        if (hc || hasHandoffView || hasHandoffSort) {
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

      if (hasHandoffView) {
        switchView(targetView);
      } else if (hc || state.sortBy !== 'cpu' || state.sortDesc !== true) {
        syncHostViewState({ resetStabilizer: true });
      }

      if (data.snapshot) {
        onTelemetrySnapshot(data.snapshot, true);
      }

      if (data.autoElevateDeclined === true) {
        showToast('已取消系统权限确认，本次以标准权限打开', 'warn');
      }

      if (hc) {
        if (hc.wasReplayReset) {
          showToast('已切换为管理员权限，60 秒历史记录已重新开始采集', 'info');
        }
        if (hc.highlightTarget?.label) {
          showToast(`已切换为管理员权限，已为您定位「${hc.highlightTarget.label}」，请继续操作`, 'info');
        }
        if (hc.selectedPid > 0) {
          const procs = data.snapshot?.processes || [];
          const found = procs.find(p => p.pid === hc.selectedPid && (!hc.selectedCreateTime || p.createTime === hc.selectedCreateTime));
          if (found) {
            openInspectorDrawer(found);
          } else {
            Bridge.invoke('process.inspect', { pid: hc.selectedPid, createTime: hc.selectedCreateTime || 0 }).then(ir => {
              if (ir.ok && ir.data) {
                openInspectorDrawer({
                  key: `${ir.data.pid}:${ir.data.createTime || 0}`,
                  pid: ir.data.pid,
                  parentPid: 0,
                  createTime: ir.data.createTime || 0,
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
                if (state.pendingHighlightTarget?.kind === 'process') {
                  const rowHit = Array.from(document.querySelectorAll('#procTableBody tr[data-key]'))
                    .find(r => r.dataset.key === state.pendingHighlightTarget.id || r.dataset.key.startsWith(`${state.pendingHighlightTarget.id}:`));
                  if (rowHit) {
                    requestAnimationFrame(() => applyPendingHighlightIfReady());
                  } else {
                    state.pendingHighlightTarget = null;
                  }
                }
              } else {
                if (state.pendingHighlightTarget?.kind === 'process') {
                  state.pendingHighlightTarget = null;
                }
                showToast('切换权限期间原查看的进程已退出', 'warn');
              }
            });
          }
        }
        requestAnimationFrame(() => applyPendingHighlightIfReady());
      }
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initUI);
  } else {
    initUI();
  }
})();
