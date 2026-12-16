// Feature info badges: C30 Tooltip on hover / keyboard focus, C10 Popover on
// click, Enter or Space. Controllers are created on first use and released
// when their badge leaves the document, so rebuilt cards never leak them.
// Copy follows docs/ue/process-governance-and-rules.md and the host engine.
(function (root) {
  'use strict';

  // key: [name, one-line summary, detail (2-4 sentences)]
  const TIPS = {
    'gov.master': ['治理引擎总开关',
      '所有自动治理的总闸，关闭时规则只保存、不执行。',
      '开启后，ProBalance、SmartTrim、性能模式、永久规则、CPU 限流和看门狗按各自设置自动执行。关闭时配置照常可以编辑和保存，但不会再改动任何进程，已施加的临时抑制会按条件恢复。这个开关点一下立即生效，不经过右侧「应用更改」。'],
    'gov.recalibrate': ['运行中校准亲和性',
      '定期复查永久规则设下的核心分配，被改回就重设。',
      '开启后，永久规则施加过的硬亲和性和 CPU Sets 每 60 秒检查一次，发现被程序自己或其他工具改回就重新设置。被拒绝或超出权限范围、无法重设时会记下原因，并停止对这个进程的校准。关闭时只在进程启动时设置一次（管理员运行时启动瞬间即尝试），之后不再检查；保存或调整规则后也会重新设置一次。'],

    'pb.enabled': ['启用 ProBalance',
      '整机繁忙时，临时压低抢占 CPU 的后台进程。',
      '整机 CPU 达到触发阈值、某个后台进程自身占用也超过阈值并持续一段时间后，按「抑制策略」临时降低它的优先级或改到 E 核。负载回落后，先确认现值仍是核鉴设的才恢复原值，你中途手动改过的不会被覆盖。系统关键进程、核鉴自身和规则里豁免的进程不受影响。'],
    'pb.excludeForeground': ['排除前台进程（ProBalance）',
      '不压低你正在使用的前台窗口所属进程。',
      '开启时（默认），当前前台窗口的进程不参与抑制，无法识别前台进程时也按安全策略跳过。关闭后前台进程也可能被抑制，可能影响正在交互的窗口或游戏帧率；系统核心保护不变。'],
    'pb.cpuTotalThresholdPct': ['整机 CPU 触发 %',
      '整机 CPU 达到这个值才开始考虑抑制，默认 80%。',
      '整机 CPU 占用达到或超过该值，是 ProBalance 触发的前提。整机读数暂时缺失时不当作 0%，只中断这一段计时。'],
    'pb.processCpuThresholdPct': ['单进程 CPU %',
      '进程自身 CPU 达到这个值才可能被抑制，默认 10%。',
      '只有自身占用达到或超过该值的后台进程会被选中。被抑制后，它的占用回落到该值以下并保持「恢复持续秒数」，也会恢复。刚出现、还没有速率基线的进程不参与判断。'],
    'pb.triggerHoldSec': ['持续秒数',
      '整机和单进程条件需同时持续这么久才触发，默认 3 秒。',
      '两个条件需在连续采样中一直满足；中途任一条件不满足或采样断档都会重新计时，避免瞬时尖峰误伤。'],
    'pb.restoreTotalThresholdPct': ['恢复阈值 %',
      '整机 CPU 低于这个值并保持一段时间后恢复，默认 60%。',
      '应低于整机触发阈值，以免在临界值附近反复抑制和恢复。整机回落和单进程回落各自计时，任一项满足「恢复持续秒数」就恢复。'],
    'pb.restoreHoldSec': ['恢复持续秒数',
      '回落条件需保持这么久才恢复，默认 5 秒。',
      '整机或单进程的低负载需在连续采样中保持该时长，避免负载刚降一下就恢复、随后又被抑制。'],
    'pb.cooldownSec': ['冷却秒数（ProBalance）',
      '同一进程恢复后，至少等这么久才会再次被抑制，默认 15 秒。',
      '冷却按进程分别计算，用来避免同一个程序被反复压低又恢复。'],
    'pb.action': ['抑制策略',
      '被选中的进程如何压低：降优先级、改到 E 核或两者都做。',
      '「低于标准优先级」和「空闲优先级」只调整 CPU 优先级，原本已是空闲的不再改动。「仅 E-Core CPU Sets」把进程放到能效核上运行，只在识别到 E 核的处理器上有效；「联合抑制」同时做两项。改动都会记入恢复账本，核鉴退出或意外中断后也会按条件恢复。'],
    'pb.excludeServices': ['排除服务',
      '不压低承载 Windows 服务的进程，默认开启。',
      '开启时，承载系统服务的进程（例如 svchost.exe）不参与抑制。关闭后服务进程也可能被临时降优先级，可能拖慢后台系统功能。'],

    'trim.enabled': ['启用 SmartTrim',
      '物理内存吃紧时，修剪占用较大的进程的工作集。',
      '整机物理内存使用率达到阈值后，对私有工作集超过下限的进程调用系统修剪，把暂时不用的页面移出物理内存。这不会结束进程或丢失数据，但被修剪的程序再次用到那些页面时可能短暂变慢。同一进程有冷却间隔；ProBalance 豁免和性能模式进程不会被修剪。'],
    'trim.excludeForeground': ['排除前台进程（SmartTrim）',
      '不修剪你正在使用的前台窗口所属进程。',
      '开启时（默认），当前前台窗口的进程不会被修剪。关闭后正在使用的程序也可能被修剪，切回操作时可能短暂卡顿；系统核心保护不变。'],
    'trim.ramThresholdPct': ['物理内存压力 %',
      '整机物理内存使用率达到这个值才修剪，默认 85%。',
      '低于该值时 SmartTrim 不做任何事，「立即执行智能修剪」同样受这个阈值限制。'],
    'trim.minWorkingSetMb': ['最小工作集 MiB',
      '私有工作集至少这么大的进程才会被修剪，默认 512 MiB。',
      '只挑占用明显的进程处理，小进程修剪收益很低，反而可能增加页面换入。'],
    'trim.cooldownMin': ['冷却分钟数',
      '同一进程两次修剪至少间隔这么久，默认 10 分钟。',
      '频繁修剪会让程序不断把页面读回内存，冷却用来避免这种来回折腾。'],

    'power.enabled': ['启用性能模式',
      '标记为「性能模式」的程序运行时，自动切换电源方案。',
      '在永久规则里打开「性能模式」的程序运行时，切换到下面选择的本机电源方案；这些程序全部退出后恢复原方案。若你中途手动换过电源方案，核鉴不会再改回去。只使用本机已有的方案，不新建方案。'],
    'power.targetPlanGuid': ['本机目标方案',
      '性能模式触发时切换到的电源方案。',
      '列出本机已有的电源方案。「自动选择高性能方案」优先使用「卓越性能」，其次「高性能」；两者都没有时不切换。'],

    'rule.enabled': ['启用规则',
      '关闭后规则仍保留，但不再执行。',
      '用于临时停用而不丢失配置。规则只在治理引擎总开关开启时执行；同一进程命中多条永久规则时，优先级、亲和性等设置只采用列表最靠前的那一条。'],
    'rule.cpuPriority': ['CPU 优先级',
      '把命中的进程设为指定的 CPU 优先级。',
      'CPU 紧张时，系统优先调度优先级高的进程。调高可让关键程序更跟手，但可能挤占其他程序；调低适合后台批处理。永久规则不提供「实时」档。'],
    'rule.ioPriority': ['I/O 优先级',
      '磁盘读写排队时的优先级，从 0 极低到 3 高。',
      '调低可让下载、备份、索引等后台读写少抢前台程序的磁盘；高档只建议给确实需要的程序。若看门狗正在临时降低该进程的 I/O，永久规则会先让行，等看门狗恢复后再设置。'],
    'rule.memoryPriority': ['内存优先级',
      '内存紧张时，优先级低的进程页面先被移出物理内存。',
      '取值 1 极低到 5 正常。把后台程序设低，可在内存吃紧时多保护前台程序的页面；设得太低的程序重新活跃时，可能要花更多时间把页面读回。'],
    'rule.priorityBoostDisabled': ['动态优先级提升',
      '是否允许 Windows 临时调高该进程线程的优先级。',
      'Windows 默认会在线程等到输入或 I/O 完成后短暂提高它的优先级，让交互更跟手。选「关闭」可让这个进程的调度更平稳、可预期，适合对延迟抖动敏感的程序；「不指定」保持系统现状。'],
    'rule.ecoMode': ['效率模式',
      '请求 Windows 以节能方式运行该进程（EcoQoS）。',
      '开启时请求系统降低该进程的执行速度以省电、降温，在大小核处理器上通常更多运行在能效核上，同时把 CPU 优先级设为空闲；关闭时撤销节能请求，并把优先级设回标准。同一规则另设了 CPU 优先级时，以那一项为准。'],
    'rule.maxInstances': ['最大实例数',
      '同时运行的实例超过这个数时，结束最新启动的那些。',
      '按启动时间排序，保留最早的若干个实例，多出来的会被结束；0 表示不限制。只统计能核实程序路径的实例，系统关键进程、核鉴自身和资源管理器不受影响。同一目标同时开了崩溃保活或看门狗重启时，后两者会被自动抑制，避免结束了又拉起。'],
    'rule.instanceBalance': ['多实例核均衡',
      '把同一程序的多个实例轮流分配到不同物理核。',
      '适合同时运行多个同类进程，例如多开客户端或渲染节点。实例按启动顺序各分到一颗物理核的全部线程（CPU Sets），开启后本规则另设的 CPU Sets 不再生效。处理器拓扑无法可靠识别或缺少 CPU Set ID 时跳过并记录原因，其他设置照常执行。'],
    'rule.excludeFromProBalance': ['ProBalance 豁免',
      '该程序不会被 ProBalance 压低，也不会被 SmartTrim 修剪。',
      '适合需要稳定性能的程序，例如游戏、音频工作站或录屏软件。豁免只影响这两个自动引擎，本规则的其他设置、CPU 限流和看门狗照常生效。'],
    'rule.performanceMode': ['性能模式',
      '该程序运行时，切换到性能模式电源方案。',
      '需要在「引擎总控」里启用性能模式卡片。命中的程序运行期间切到目标电源方案，全部退出后恢复原方案。这类程序同时不会被 ProBalance 压低或被 SmartTrim 修剪。'],
    'rule.disallowed': ['禁止运行',
      '程序启动后会被立即结束。',
      '核鉴不阻止程序启动，而是在下一次采样发现它时结束进程，所以它可能短暂运行一下。系统关键进程、核鉴自身和资源管理器不能被禁止；不能与「崩溃保活」同时开启。'],
    'rule.keepRunning': ['崩溃保活',
      '程序没在运行时，自动按指定路径重新启动。',
      '需要填写完整的本地 .exe 路径。核鉴以普通权限、不抢焦点的方式启动它，10 分钟内最多拉起 3 次，避免程序反复崩溃时无限重启。第三方程序启动后仍可能自己弹出窗口。同一目标有禁止运行、实例上限或看门狗结束规则时，保活会被自动抑制。'],
    'rule.gpuPriority': ['GPU 优先级',
      '为命中的进程设置持续生效的显卡调度优先级（0–3）。',
      '0 为空闲、2 为正常、3 为高于正常；4「高」和 5「实时」风险较高，只限在单个进程检查器里手动临时调整。系统音频进程（如 audiodg.exe）等受保护目标不能设置此项。选「不修改」保持系统现状。'],
    'rule.affinity': ['CPU 亲和力',
      '限定该程序可以使用哪些 CPU 核心。',
      '「优先使用 · CPU Sets」是软限制，系统尽量把进程放在所选核心上，适合大多数场景。「仅允许 · 硬亲和性」是硬限制，进程只能在所选核心上运行，选得太少会拖慢它。「不限制」不改动；「保留原设置」原样沿用旧规则。'],

    'limiter.cpuThresholdPct': ['CPU 阈值 %',
      '进程 CPU 达到这个值并持续一段时间后开始限流。',
      '按进程自身的 CPU 占用判断。刚出现、还没有速率基线的进程不参与判断。'],
    'limiter.triggerSeconds': ['触发秒数',
      'CPU 超过阈值需持续这么久才限流。',
      '中途回落到阈值以下或采样断档会重新计时。'],
    'limiter.restrictSeconds': ['限制秒数',
      '每次限流维持多久，到期按条件恢复。',
      '到期时先确认现值仍是核鉴设的，才恢复原来的核心分配；你中途手动改过的不会被覆盖。'],
    'limiter.targetMode': ['限流方式',
      '「仅 E-Core」改到能效核，「缩减核心数」减少可用的逻辑处理器。',
      '「仅 E-Core」把进程的 CPU Sets 改为全部能效核，处理器没有 E 核时不生效。「缩减核心数」从进程当前的硬亲和性中去掉若干个逻辑处理器，至少保留 1 个。两种方式都记入恢复账本，到期或核鉴退出后按条件恢复。'],
    'limiter.reduceCoresBy': ['减少核心数',
      '每次限流去掉的逻辑处理器个数，至少保留 1 个。',
      '只在「缩减核心数」方式下生效。'],
    'limiter.cooldownSeconds': ['冷却秒数（限流）',
      '恢复后至少等这么久才会再次限流。',
      '用来避免同一个程序在限流和恢复之间来回切换。'],

    'watchdog.metric': ['监测指标',
      '看门狗盯住的数值：CPU、内存、提交、I/O 或实例数。',
      'CPU 占用 % 和 I/O MiB/s 按进程速率计算，进程刚出现时没有基线不判断；私有工作集和提交量以 MiB 计；实例数统计同一规则命中、能核实路径的实例个数。'],
    'watchdog.threshold': ['触发阈值',
      '指标达到或超过这个值开始计时。',
      '单位跟随所选指标；实例数只接受整数。'],
    'watchdog.durationSeconds': ['持续秒数（看门狗）',
      '指标需持续达到阈值这么久才执行动作。',
      '中途回落或采样断档会重新计时。'],
    'watchdog.action': ['触发动作',
      '条件满足后执行的动作，从仅记录到结束、重启。',
      '「仅记录」只写审计日志；「修剪工作集」「降低 CPU 优先级」「降低 I/O 优先级」「仅 E 核」调整资源；「挂起」「结束」「重启」会中断程序，保存前需要确认。「重启」以普通权限拉起，遇到管理员进程不会结束它。只有降低 I/O 会在指标回落并稳定 5 秒后自动恢复，其他调整不会自动撤销。'],
    'watchdog.cooldownSeconds': ['冷却秒数（看门狗）',
      '同一规则两次触发之间至少间隔这么久。',
      '冷却和每小时上限按规则分别计算。'],
    'watchdog.maxTriggersPerHour': ['每小时熔断上限',
      '同一规则一小时内最多触发的次数。',
      '达到上限后暂停触发，直到最近一小时内的次数回落，防止异常程序引发连续处置。'],

    'drawer.cpu': ['CPU 优先级',
      'CPU 紧张时系统按这个优先级分配处理器时间。',
      '这里的修改只对当前这个进程实例生效，进程重启后失效；需要长期生效请保存为永久规则。调到「高」可能挤占其他程序，后台任务适合调低。'],
    'drawer.io': ['I/O 优先级',
      '磁盘读写排队时的优先级。',
      '调低可让后台读写少抢前台程序的磁盘。只对当前实例生效；看门狗正在临时降档时会显示恢复入口。'],
    'drawer.memory': ['内存优先级',
      '内存紧张时，优先级低的进程页面先被移出物理内存。',
      '取值 1 极低到 5 正常，只对当前实例生效。把后台程序设低，可在内存吃紧时多保护前台程序。'],
    'drawer.gpu': ['GPU 调度优先级',
      '多个程序同时使用显卡时的调度先后。',
      '只对当前实例生效。4「高」会提示风险，5「实时」需要二次确认，生效后可一键恢复原档位。系统音频进程等受保护目标不能修改。'],
    'drawer.eco': ['效率模式',
      '请求 Windows 以节能方式运行该进程（EcoQoS）。',
      '开启时系统降低它的执行速度以省电、降温，并把 CPU 优先级设为空闲；关闭时撤销节能请求并恢复标准优先级。在「进程操作」里切换，只对当前实例生效。'],
    'drawer.boost': ['动态优先级提升',
      'Windows 是否会临时调高该进程线程的优先级。',
      '默认开启：线程等到输入或 I/O 完成后会短暂提速，让交互更跟手。关闭可让调度更平稳，适合对延迟抖动敏感的程序。只对当前实例生效。']
  };

  const ICON = '<svg class="lx-icon" viewBox="0 0 16 16" aria-hidden="true" focusable="false">' +
    '<circle cx="8" cy="8" r="6.25"/><path d="M8 7.2v4"/><path d="M8 4.6v.1"/></svg>';
  const live = new Set();

  function sweep() {
    for (const entry of [...live]) if (!entry.button.isConnected) entry.destroy();
  }

  function dismiss(container = null) {
    for (const entry of [...live]) {
      if (!entry.button.isConnected || (container && container.contains(entry.button))) {
        entry.destroy();
      } else if (!container) {
        entry.popover.close?.();
      }
    }
  }

  function has(key) { return Object.hasOwn(TIPS, key); }

  function create(key) {
    const tip = TIPS[key];
    const L = root.LixingComponents;
    if (!tip || !L?.Tooltip || !L?.Popover) return null;
    sweep();
    const [name, summary, detail] = tip;
    const doc = root.document;
    const button = doc.createElement('button');
    button.type = 'button';
    button.className = 'lx-button lx-button--quiet lx-icon-button info-tip';
    button.dataset.info = key;
    button.dataset.lxComponent = 'C11';
    button.setAttribute('aria-label', name + '说明');
    button.innerHTML = ICON;
    let entry = null;

    function ensure() {
      if (entry) return entry;
      sweep();
      const tooltip = doc.createElement('div');
      tooltip.className = 'info-tip__tooltip';
      tooltip.textContent = summary;
      const panel = doc.createElement('div');
      panel.className = 'info-tip__panel';
      panel.addEventListener('keydown', event => {
        if (event.code === 'Space' && event.target === panel) event.preventDefault();
      });
      const title = doc.createElement('strong');
      title.className = 'info-tip__title';
      title.textContent = name;
      const body = doc.createElement('p');
      body.className = 'info-tip__body';
      body.textContent = detail;
      panel.append(title, body);
      doc.body.append(tooltip, panel);
      const tooltipCtrl = new L.Tooltip(button, tooltip);
      const popover = new L.Popover(button, panel, { label: name + '说明' });
      entry = {
        button, popover,
        destroy() {
          live.delete(entry);
          entry = null;
          tooltipCtrl.destroy();
          popover.destroy();
          tooltip.remove();
          panel.remove();
        }
      };
      live.add(entry);
      return entry;
    }

    // Replay the first activation to the controllers it just created.
    button.addEventListener('pointerenter', event => {
      if (entry || event.pointerType === 'touch') return;
      ensure();
      button.dispatchEvent(new PointerEvent('pointerenter', { pointerType: event.pointerType || 'mouse' }));
    });
    button.addEventListener('focus', () => {
      if (entry) return;
      ensure();
      button.dispatchEvent(new FocusEvent('focus'));
    });
    button.addEventListener('click', () => {
      if (entry) return;
      ensure().popover.open();
    });
    return button;
  }

  // Label span + badge for a single-name field; returns the badge or null.
  function attach(host, key) {
    const badge = host && create(key);
    if (badge) host.append(badge);
    return badge;
  }

  root.CoreSpecInfoTips = Object.freeze({ create, attach, has, sweep, dismiss, keys: () => Object.keys(TIPS), text: key => TIPS[key]?.slice() });
})(window);
