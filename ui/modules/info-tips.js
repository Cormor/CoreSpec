// Feature info badges: C30 Tooltip on hover / keyboard focus, C10 Popover on
// click, Enter or Space. Controllers are created on first use and released
// when their badge leaves the document, so rebuilt cards never leak them.
// Copy follows docs/ue/process-governance-and-rules.md and the host engine.
(function (root) {
  'use strict';

  // key: [name, one-line summary, detail (user-facing effect, when to use, key caveat)]
  const TIPS = {
    'gov.master': ['治理引擎总开关',
      '所有自动治理的总闸，关闭时只保存配置、不改动任何进程。',
      '打开后，你配置好的永久规则、ProBalance、SmartTrim、性能模式、限流和看门狗才会按条件自动生效。想先调好规则再观察，或排查问题时想先全部停手，关掉它即可；关闭后，正在生效的临时限速、降权和性能模式电源方案也会随之复原。点一下立即生效，不需要再点「应用更改」。'],
    'gov.recalibrate': ['运行中校准亲和性',
      '防止游戏或软件在运行途中把你设好的绑核改回默认。',
      '有些游戏或软件启动后会自己重置核心分配，让绑核失效。打开后，核鉴会在运行期间每分钟复查一次，发现被改回就重新扳回你设好的核心；若程序本身锁定权限无法重设会自动停手。如果你的程序从不乱改核心，关着即可——默认只在启动和修改规则时设置一次。'],
    'gov.rulePriority': ['规则匹配优先级',
      '命中即停：列表越靠前（序号越小）越先生效，命中第 1 条后停止继续匹配。',
      '同一进程按列表顺序从上到下匹配，命中第 1 条已启用规则后整条生效并立即停止，排在后面的永久规则不再匹配（含调度设置与禁止运行、保活、实例上限、性能模式、ProBalance 豁免）。动态限流与看门狗在独立页签中各自评估，不受此列表截断。在无筛选且按「优先级」升序时，可拖动行或点击 ↑ ↓ 调整顺序；新建非全量兜底规则会自动插入在底部 * 兜底规则之前。'],

    'pb.enabled': ['启用 ProBalance',
      '电脑很忙时自动压住抢 CPU 的后台程序，保住当前窗口流畅。',
      '适合边编译、渲染、解压缩边办公或玩游戏的场景。一旦整机 CPU 快满载、某个后台程序又占着不少处理器，核鉴会临时把它压低，让鼠标、网页和游戏尽量不卡顿；忙完后自动复原，默认不会影响你正在用的程序，也不触碰系统关键进程。'],
    'pb.excludeForeground': ['排除前台进程（ProBalance）',
      '保证你正在使用的前台窗口不被临时压低。',
      '建议保持开启，避免把正在操作的软件或游戏当成后台程序降权，影响操作手感或游戏帧率。只有当你明确希望前台高负载程序也被自动限制时，再考虑关闭。'],
    'pb.cpuTotalThresholdPct': ['整机 CPU 触发 %',
      '整机 CPU 忙到这个比例以上，才开始干预后台程序（默认 80%）。',
      '调低会让 ProBalance 更早出手，电脑稍忙就护住前台；调高则只在快满载、明显可能卡顿时才介入。日常办公和游戏保持默认的 80% 就很稳妥。'],
    'pb.processCpuThresholdPct': ['单进程 CPU %',
      '单个后台程序占用超过这个比例，才会被临时压低（默认 10%）。',
      '用来区分真正吃 CPU 的后台大户和普通小工具。调低会管得更宽，轻度后台任务也可能被降权；调高则只盯住特别吃性能的程序。该程序占用回落到这个值以下后，也会自动解除限制。'],
    'pb.triggerHoldSec': ['持续秒数',
      '高负载连续保持这么久才出手，避开瞬间尖峰（默认 3 秒）。',
      '打开网页、切换应用时 CPU 经常瞬间冲高一两秒，留出缓冲可以避免误伤。想反应更灵敏可以调小到 1–2 秒；如果觉得触发太勤，调大到 5 秒左右即可。'],
    'pb.restoreTotalThresholdPct': ['恢复阈值 %',
      '整机 CPU 低于此值后准备放开后台（默认 60%）。',
      '设得比「整机 CPU 触发 %」低一截（例如 80% 触发、60% 恢复），可以防止系统在临界点附近反复压低又放开。想让后台任务更早恢复全速可以适当调高，但不要超过触发阈值。'],
    'pb.restoreHoldSec': ['恢复持续秒数',
      'CPU 降下来后稳住这么久，才彻底放开限制（默认 5 秒）。',
      '防止系统刚松一口气、还没稳住就急着放开后台，结果立刻又卡回去。调小可以让后台更快恢复全速，调大则让前台流畅期保持得更稳。'],
    'pb.cooldownSec': ['冷却秒数（ProBalance）',
      '某个程序刚恢复后，至少休息这么久不再被压低（默认 15 秒）。',
      '给刚解除限制的后台程序留出缓冲，避免它在几秒内被反复降权和恢复来回折腾。如果某个后台任务老是反复冲高拖慢电脑，可以把冷却改短一点。'],
    'pb.action': ['抑制策略',
      '选择怎么按住抢资源的后台程序：降优先级、挪去能效核或两者并用。',
      '「低于标准」最温和，后台还能跑，只是排在前台后面；「空闲」最彻底，只有电脑闲着才让它算。「仅 E-Core」把后台挪到能效核，把性能核留给游戏和主力软件（需大小核处理器）；「联合抑制」同时降优先级并挪到能效核，护前台效果最强。忙完或退出核鉴都会自动复原。'],
    'pb.excludeServices': ['排除服务',
      '不压低当前用户会话里的系统服务进程，保持后台稳定（默认开启）。',
      '建议保持开启。通知、同步、剪贴板等后台功能常跑在当前用户会话的 svchost.exe 等服务进程里，压低它们可能让系统后台变慢。只有在明确遇到这类用户服务长期抢占 CPU 导致卡顿时，才建议临时关闭。'],

    'trim.enabled': ['启用 SmartTrim',
      '物理内存快不够用时，自动清出大内存程序的闲置占用。',
      '当内存紧张时，请系统把长时间没用到的闲置页面先腾出来，让新打开的软件和游戏有空间可用。这不会关闭程序或丢数据，但被清理的程序切回去时可能会轻微顿一下。已豁免或处于性能模式的程序不会被清理。'],
    'trim.excludeForeground': ['排除前台进程（SmartTrim）',
      '不清理你正在使用的前台窗口，避免操作时突然卡一下。',
      '建议保持开启，保证正在用的软件和游戏数据始终留在物理内存里。关闭后，前台大内存程序在内存吃紧时也会被清理，可能引起短暂掉帧或卡顿。'],
    'trim.ramThresholdPct': ['物理内存压力 %',
      '物理内存用到这个比例以上才开始清理（默认 85%）。',
      '内存宽裕时留着缓存反而更快，没必要频繁清理。调低会更早腾空间，适合小内存机器；调高则只在快满时救急。手动点「立即执行智能修剪」也受这个阈值限制。'],
    'trim.minWorkingSetMb': ['最小工作集 MiB',
      '只清理物理内存占用超过这个大小的“大户”（默认 512 MiB）。',
      '清理几 MB 的小进程省不了多少内存，反而徒增硬盘读写。设在 512 MiB 左右能专门针对浏览器、剪辑软件等内存大户动手，收益更高。'],
    'trim.cooldownMin': ['冷却分钟数',
      '同一个程序被清理后，至少隔这么久才再次清理（默认 10 分钟）。',
      '清理得太勤，程序刚腾出去的数据又得立刻读回内存，反而更卡。拉长间隔可以让系统更平稳，内存实在吃紧时再适当调短。'],

    'power.enabled': ['启用性能模式',
      '指定的大型游戏或主力软件运行时，自动切到高性能电源方案。',
      '省去每次进游戏前手动切电源计划的麻烦。只要在永久规则里勾了「性能模式」的程序在运行，就自动切到下方选好的方案；等它们全部退出后再切回原方案。如果你中途自己手动换过方案，核鉴不会再强行改回去。'],
    'power.targetPlanGuid': ['本机目标方案',
      '进入性能模式后要切换到的本机电源方案。',
      '只列出电脑上已有的电源计划，不会擅自新建方案。选「自动选择高性能方案」时会优先挑「卓越性能」，没有就用「高性能」，两者都没有则保持不变。'],

    'rule.enabled': ['启用规则',
      '临时开关这条规则，关掉后保留配置但暂不生效。',
      '想排查某条规则有没有副作用、或暂时不想干预这个程序时，关掉即可，不用删掉重写。如果同一程序命中多条已启用规则，优先级、亲和性等调度设置以列表里排在最前面的那一条为准。'],
    'rule.cpuPriority': ['CPU 优先级',
      '决定电脑繁忙时，这个程序排在前面还是靠后拿到 CPU。',
      '把游戏、直播或音频软件设为「高于标准」或「高」，能在后台很忙时更跟手；把下载、转码、同步等后台任务设为「低于标准」或「低」，能避免拖慢日常操作。为防卡死系统，永久规则不提供「实时」档。'],
    'rule.ioPriority': ['I/O 优先级',
      '决定同时读写硬盘时谁先排队、谁先让路（0～3）。',
      '下载器、备份、扫描和文件索引很适合设为「低」或「极低」，避免占满硬盘导致游戏加载慢或系统卡顿。「高」只建议留给真正对读写延迟敏感的关键任务。'],
    'rule.memoryPriority': ['内存优先级',
      '内存紧张时，决定系统优先腾出谁的物理内存（1 极低 ～ 5 正常）。',
      '把常驻后台又不急着用的软件调低，内存吃紧时系统就会先把它们的闲置页面移到虚拟内存，尽量把物理内存留给游戏和主力软件。设得太低时，切回那个后台软件可能会慢半拍。'],
    'rule.priorityBoostDisabled': ['动态优先级提升',
      '控制是否允许 Windows 在交互或读写完成时临时给它加速。',
      'Windows 默认开启，能让日常软件响应更轻快。只有在对游戏帧时间抖动或音频延迟特别敏感的场景下，才需要选「关闭」换取更平稳的调度；平时选「不指定」保持默认即可。'],
    'rule.ecoMode': ['效率模式',
      '让程序以省电、低发热的方式慢跑（EcoQoS）。',
      '适合启动器、网页后台、同步工具等不需要全速运转的软件：在大小核处理器上会更倾向放在能效核，降低发热和风扇噪音。开启时会顺带把 CPU 优先级降为「低（空闲）」，关闭时则会恢复为「标准」；如果你在上面单独设了 CPU 优先级，会按你设的来。'],
    'rule.maxInstances': ['最大实例数',
      '限制程序最多同时开几个实例，超出的新开实例会自动关闭。',
      '填 0 表示不限制；填 1 可防止容易误点重开的软件同时跑出多个副本吃光资源。超出数量时，会保留最早打开的几个，关掉最新启动的多余实例（系统关键进程和资源管理器受保护）。'],
    'rule.instanceBalance': ['多实例核均衡',
      '同一程序多开时，自动把每个实例错开分到不同物理核上运行。',
      '适合多开客户端、模拟器或并行渲染节点，避免几个实例挤在同一颗物理核上互相抢性能。开启后，本规则下方单独选的软亲和核心（CPU Sets）不再同时生效。'],
    'rule.excludeFromProBalance': ['ProBalance 豁免',
      '免受 ProBalance 降权和 SmartTrim 清理内存。',
      '适合游戏、音频工作站、录屏推流这类切到后台也不能掉链子的软件。豁免只影响这两项自动引擎，你为它单独配的永久规则、限流和看门狗照常生效。'],
    'rule.performanceMode': ['性能模式',
      '这个程序运行时，自动切换电脑到性能模式电源方案。',
      '适合大型游戏、渲染或编译工具，启动时自动切入高性能方案、退出后自动切回原方案。需要同时在「引擎总控」打开性能模式开关才会生效；标记后它也会自动免受 ProBalance 降权和 SmartTrim 清理。'],
    'rule.disallowed': ['禁止运行',
      '一旦发现这个程序启动，立刻自动结束它。',
      '适合拦截老是偷偷自启的后台更新器或广告弹窗。它会在程序刚启动后立刻关闭，可能一闪而过；不能和「崩溃保活」同时开启，系统核心程序和资源管理器也无法禁止。'],
    'rule.keepRunning': ['崩溃保活',
      '这个程序意外闪退或关闭后，自动帮你重新打开。',
      '适合需要一直常驻后台的工具软件，开启后需填写完整 .exe 路径。核鉴会以普通权限尽量在后台重开，10 分钟内最多拉起 3 次，达到上限后自动暂停，防止反复崩溃陷入死循环。'],
    'rule.gpuPriority': ['GPU 优先级',
      '多程序同时用显卡时，决定这个程序的显卡调度先后（0–3）。',
      '边玩游戏边看视频或跑 AI 推理时，可把游戏设为「3 高于正常」、次要程序设为「0 空闲」来稳住帧率。4「高」和 5「实时」风险较高，只限在单个进程检查器里手动临时试用；系统音频等受保护进程不能修改。'],
    'rule.affinity': ['CPU 亲和力',
      '指定程序可以使用哪些 CPU 核心，把性能核和能效核分开用。',
      '「优先使用 · CPU Sets」是软建议，系统会尽量把程序放在所选核心上，忙不过来时还能借用其他核，适合大多数软件。「仅允许 · 硬亲和性」是硬隔离，程序只在所选核心上运行，适合把游戏固定在性能核或把后台锁在能效核；核心别选太少，否则会明显变慢。'],
    'rule.recalibrateAffinity': ['运行中校准',
      '覆盖全局设置，单独决定这条规则是否每分钟防改回。',
      '选「跟随全局」时按永久规则页顶部的总开关决定。如果你只想盯住某几款会重置绑核的游戏、不想扫其他日常软件，可以把全局开关保持关闭，只在这里对游戏规则选「开启」；反之也可以在全局开启时对个别规则选「关闭」。'],
    'rule.forceScope': ['强制启用',
      '仅对本规则放开跨用户、SYSTEM 及其他会话进程的自动治理范围。',
      '开启后将对匹配的目标执行本规则的全部动作（含终止、挂起、禁止运行与调度设置）。全量兜底规则（如 *、*.*、**、.*）禁止开启；关键进程、静态 L3、核鉴自身及受保护音频 GPU 优先级仍永久锁定。若核鉴未以管理员身份运行，系统仍会拒绝跨权写入。'],
    'rule.note': ['规则备注',
      '给自己看的简短标签，方便在规则表里一眼认出用途。',
      '例如写上「主力游戏」「后台兜底」或「录屏白名单」，最多 80 字。备注只用于展示和搜索，不会影响规则匹配或系统调度。'],
    'rule.matchMode': ['路径与目标匹配方式',
      '支持完整路径、目录、部分路径、路径正则、同名程序和通配符 6 种模式。',
      '「部分路径」对规范正斜杠路径执行子串包含或前锚定通配（如 SteamLibrary/steamapps/common 或 Games/*/app.exe），不会擅自补尾部通配；「路径正则」使用 .NET 正则匹配正斜杠路径，内置静态防回溯预检、20ms 单条硬超时与连续 3 次自动熔断保护。'],
    'rule.dryRun': ['演练影响（零副作用预览）',
      '在真正保存前，纯内存模拟规则改动对当前运行进程的影响差异。',
      '不会写盘，也不会改动任何运行中的进程；会列出新增命中、脱离命中、胜出规则切换明细以及批量命中或终止冲突等风险提示，确认无误后再保存规则。'],

    'limiter.cpuThresholdPct': ['CPU 阈值 %',
      '程序自身 CPU 占用超过这个比例，就开始准备限流。',
      '用来管住偶尔失控飙满 CPU 的程序（例如网页卡死或后台编译）。想平时不打扰、只在跑飞时才按住，可以把阈值设高一些（如 50%–70%）。'],
    'limiter.triggerSeconds': ['触发秒数',
      'CPU 占用超标连续持续这么久，才真正动手限流。',
      '留几秒缓冲可以躲开打开软件或加载画面时的正常瞬间冲高，只针对持续霸占 CPU 的情况出手。'],
    'limiter.restrictSeconds': ['限制秒数',
      '每次限流持续多久，到点自动恢复原样。',
      '限流只是阶段性降温，时间一到就会把核心还给它；期间如果你手动改过它的核心分配，核鉴不会覆盖你的改动。'],
    'limiter.targetMode': ['限流方式',
      '选定限流时怎么收窄可用核心：挪去能效核，或直接减少核数。',
      '「仅 E-Core」把吃资源的程序暂时挪去能效核，把性能核腾给前台（需大小核处理器）；「缩减核心数」直接拿掉一部分可用核心（至少留 1 核），全大核处理器也适用。到期或退出核鉴都会自动复原。'],
    'limiter.reduceCoresBy': ['减少核心数',
      '每次限流拿掉几个可用逻辑核心，至少给它留 1 个核。',
      '只在选了「缩减核心数」时生效。拿掉越多、腾给其他程序的算力就越充裕，但被限流的程序自身也会跑得更慢。'],
    'limiter.cooldownSeconds': ['冷却秒数（限流）',
      '一次限流结束恢复后，至少隔这么久才允许再次限流。',
      '用来避免程序在限流和放开之间来回跳动。想让它一超标就继续按住可以改短，想多留点缓冲就改长。'],

    'watchdog.metric': ['监测指标',
      '决定看门狗盯住这个程序的哪项数值：CPU、内存、读写或数量。',
      '按你想防的问题来选：防卡死选 CPU 占用，防内存越吃越多选私有工作集或提交量，防疯狂扫盘选 I/O 速率，防失控多开选实例数。'],
    'watchdog.threshold': ['触发阈值',
      '所选指标达到或超过这个数值，就开始倒计时准备处置。',
      '单位会跟着上面的指标自动变化（%、MiB、MiB/s 或个）。建议设在高于平时正常峰值、低于明显卡顿的位置，减少误触发。'],
    'watchdog.durationSeconds': ['持续秒数（看门狗）',
      '超标状态连续维持这么久，才执行触发动作。',
      '避免短暂波动误伤正常工作的软件。如果动作选的是「挂起」「结束」或「重启」，建议把时间设长一些（例如 15–30 秒）。'],
    'watchdog.action': ['触发动作',
      '超标确认后替你做什么：从仅记录到降权、挂起、结束或重启。',
      '拿不准阈值时建议先选「仅记录」观察；想温和缓解选「修剪工作集」「降低 CPU / I/O 优先级」「仅 E 核」；遇到假死或内存泄漏再选「挂起」「结束」或「重启」。只有「降低 I/O 优先级」会在负载回落后自动复原，其余调整不会自动撤销；「重启」以普通权限拉起，遇到管理员程序不会强关。'],
    'watchdog.cooldownSeconds': ['冷却秒数（看门狗）',
      '这条看门狗触发过一次后，至少隔这么久才会再次出手。',
      '给上次处置留出观察和生效的时间，避免几秒钟内连续修剪、降权或重复记日志。'],
    'watchdog.maxTriggersPerHour': ['每小时熔断上限',
      '这条看门狗一小时内最多触发几次，到上限就暂停出手。',
      '一道安全保险丝：万一程序彻底异常一直超标，触发满上限后会自动停手，防止无限重启、结束或刷屏拖慢系统。'],

    'drawer.cpu': ['CPU 优先级',
      '临时调整这个进程拿 CPU 的排队先后，关闭程序后失效。',
      '电脑卡顿时可以把前台主力软件调高，或把抢资源的后台程序调低。只对当前这个进程实例生效，程序重启后恢复默认；想长期生效请保存为永久规则。'],
    'drawer.io': ['I/O 优先级',
      '临时调整这个进程读写硬盘的排队先后，关闭程序后失效。',
      '后台下载、解压或备份把硬盘跑满时，调低它就能让前台软件立刻顺畅。只对当前实例生效；如果是看门狗临时降下去的，旁边会提供一键恢复。'],
    'drawer.memory': ['内存优先级',
      '临时决定内存吃紧时，系统会不会优先清出它的物理内存。',
      '数值越低（1 极低 ～ 5 正常），内存紧张时越容易先把它的闲置数据移出物理内存，把空间腾给前台程序。只对当前实例生效。'],
    'drawer.gpu': ['GPU 调度优先级',
      '临时调整多个程序同时用显卡时的调度先后（0 最低 ～ 5 最高）。',
      '日常调到 3 就能照顾主力画面；4「高」和 5「实时」风险较高，可能导致桌面掉帧，只建议临时测试，生效后可一键恢复原档位。只对当前实例生效，系统音频等受保护进程不可改。'],
    'drawer.eco': ['效率模式',
      '临时让这个进程进入省电、低发热的慢跑模式（EcoQoS）。',
      '适合把吵闹的后台进程暂时按下去降温省电，系统会放慢它的速度并把 CPU 优先级降为「低（空闲）」；关闭后撤销节能并将 CPU 优先级恢复为「标准」。在「进程操作」里切换，只对当前实例生效。'],
    'drawer.boost': ['动态优先级提升',
      '临时开关 Windows 对这个进程交互与读写时的瞬时提速。',
      '默认开启，让日常软件点起来更跟手；关闭可让调度节奏更平稳，适合排查音频爆音或游戏帧时间抖动时使用。只对当前实例生效。']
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
      // Position info-tip tooltips vertically clearing the Windows arrow cursor body
      // (strict vertical stacking preserves L.Tooltip.inGap() hoverability and theme scoping).
      tooltipCtrl.position = function positionInfoTip() {
        const view = tooltip.ownerDocument.defaultView;
        const margin = 12;
        const scope = button.closest('[data-theme],[data-palette],[data-a11y],[data-density]');
        for (const attr of ['data-theme', 'data-palette', 'data-a11y', 'data-density']) {
          const val = scope?.getAttribute(attr);
          if (val != null) tooltip.setAttribute(attr, val);
          else tooltip.removeAttribute(attr);
        }
        const vw = view.document.documentElement.clientWidth || view.innerWidth;
        const vh = view.document.documentElement.clientHeight || view.innerHeight;
        const availW = Math.max(1, vw - 2 * margin);
        const availH = Math.max(1, vh - 2 * margin);
        tooltip.style.setProperty('--lx-floating-width', `${availW}px`);
        tooltip.style.setProperty('--lx-floating-space', `${availH}px`);
        const rect = button.getBoundingClientRect();
        const tw = tooltip.offsetWidth || 0;
        const th = tooltip.offsetHeight || 0;
        const aboveGap = 10;
        const belowGap = 26;
        const fitsAbove = rect.top - th - aboveGap >= margin;
        const upward = fitsAbove || (rect.top > vh - rect.bottom && rect.top >= margin + th);
        const top = upward ? rect.top - aboveGap - th : rect.bottom + belowGap;
        const left = rect.left;
        tooltip.dataset.lxPlacement = upward ? 'above' : 'below';
        tooltip.style.left = `${Math.max(margin, Math.min(left, Math.max(margin, vw - tw - margin)))}px`;
        tooltip.style.top = `${Math.max(margin, Math.min(top, Math.max(margin, vh - th - margin)))}px`;
      };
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
