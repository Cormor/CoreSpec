/* Navigation stays relative to the same ordered ring used by the canvas. */
(function () {
  'use strict';
  const metrics = {
    cpu: ['CPU 时间', 'cpuTimePct'],
    mem: ['物理内存', 'physicalUsedPct'],
    commit: ['虚拟提交', 'commitPct'],
    disk: ['磁盘读写合计', 'diskTotalMbSec'],
    net: ['物理上下行合计', 'netPhysicalMbps']
  };

  function timeLabel(tick) {
    if (tick?.timeLabel) return tick.timeLabel;
    if (!Number.isFinite(tick?.timestampMs)) return '—';
    const when = new Date(tick.timestampMs);
    return Number.isFinite(when.getTime()) ? when.toTimeString().slice(0, 8) : '—';
  }

  function peakOf(ticks, metric) {
    const field = metrics[metric][1];
    const windowStart = ticks.length ? ticks[0].timestampMs : -Infinity;
    let peak = null;
    for (let i = ticks.length - 1; i >= 0; i--) {
      const tick = ticks[i];
      const value = tick[field];
      const offset = ticks.length - 1 - i;
      if (Number.isFinite(value) && (!peak || value > peak.value)) {
        peak = { value, offset, time: timeLabel(tick), subSample: false };
      }
      if ((metric === 'net' || metric === 'disk')) {
        const checkBatch = (samples, targetOffset, minTs) => {
          if (!Array.isArray(samples)) return;
          for (let j = samples.length - 1; j >= 0; j--) {
            const s = samples[j];
            if (!s || (metric === 'net' ? s.netSampled === false : s.diskSampled === false)) continue;
            if (Number.isFinite(minTs) && Number.isFinite(s.timestampMs) && s.timestampMs < minTs) continue;
            const a = metric === 'net' ? s.netDownMbps : s.diskReadMbSec;
            const b = metric === 'net' ? s.netUpMbps : s.diskWriteMbSec;
            if (!Number.isFinite(a) || !Number.isFinite(b) || a < 0 || b < 0) continue;
            const total = a + b;
            if (!peak || total > peak.value) {
              const sampleTime = Number.isFinite(s.timestampMs) ? timeLabel({ timestampMs: s.timestampMs }) : timeLabel(tick);
              peak = { value: total, offset: targetOffset, time: sampleTime, subSample: true };
            }
          }
        };
        checkBatch(tick.rateSamples, offset, -Infinity);
        checkBatch(tick.priorRateSamples, ticks.length - 1 - Math.max(0, i - 1), windowStart);
      }
    }
    return peak;
  }

  const sign = n => n > 0 ? '+' : n < 0 ? '−' : '';

  function compareTime(tick, base) {
    if (!Number.isFinite(tick.timestampMs) || !Number.isFinite(base.timestampMs)) return '';
    const diff = tick.timestampMs - base.timestampMs;
    if (!diff) return '';
    const duration = Math.abs(diff) < 100 ? Math.abs(diff) + ' ms'
      : Number((Math.abs(diff) / 1000).toFixed(1)) + ' s';
    return ' · ' + sign(diff) + duration;
  }

  // One captured pointer can scrub across all five rows, even outside its
  // original hit target. Cancellation leaves the last selected point intact.
  function bindScrub(graph, count, cursor, select) {
    let pointer = null;
    function move(event) {
      if (event.pointerId !== pointer) return;
      const rect = graph.getBoundingClientRect();
      if (!rect.width) return;
      const position = Math.min(1, Math.max(0, (event.clientX - rect.left) / rect.width));
      const index = Math.round(position * (count - 1));
      if (index !== cursor.valueAsNumber) select(index);
    }
    graph.onpointerdown = event => {
      if (event.button !== 0 || !event.isPrimary || pointer !== null) return;
      event.preventDefault(); // Keep native mousedown from taking focus back off the range.
      graph.setPointerCapture(event.pointerId);
      pointer = event.pointerId;
      cursor.focus({ preventScroll: true });
      move(event);
    };
    graph.onpointermove = move;
    graph.onpointerup = event => {
      move(event);
      if (event.pointerId === pointer) pointer = null;
    };
    graph.onpointercancel = graph.onlostpointercapture = event => {
      if (event.pointerId === pointer) pointer = null;
    };
  }

  // Episodes are a view over the frozen ring, not an independent alert log.
  // Never infer which process caused a system reading from the retained leader.
  const pressureNames = { cpu:'CPU', mem:'物理内存', commit:'虚拟提交', dpc:'DPC', latency:'磁盘延迟', queue:'磁盘队列' };
  const spikeNames = { CPU:'CPU', MEMORY:'物理内存', COMMIT:'虚拟提交', DISK:'磁盘吞吐', NET:'物理网络' };

  function episodesOf(ticks) {
    const runs = [];
    ticks.forEach((tick, i) => {
      const key = tick.pressure ? tick.pressure.metric + ':' + tick.pressure.level :
        tick.hasSpike ? 'spike:' + tick.spikeType : '';
      if (!key) return;
      const last = runs[runs.length - 1];
      if (last && key === last.key && last.end === i - 1 && !window.CoreSpecViz.hasHistoryGap(ticks, i)) last.end = i;
      else runs.push({ key, start:i, end:i });
    });
    return runs;
  }

  function describeEvent(tick, format, unit) {
    const v = tick.pressure;
    if (v) {
      const suffix = v.metric === 'queue' ? '' : v.metric === 'latency' ? ' ms' : '%';
      const level = v.level === 'crit' ? '●' : '▲';
      const name = pressureNames[v.metric] || '负载';
      return `${level} ${name} ${v.value.toFixed(1)}${suffix} · 提示线 ${v.threshold}${suffix}`;
    }
    const kind = tick.spikeType;
    const metric = kind === 'NET' ? 'net' : kind === 'DISK' ? 'disk' : 'cpu';
    const peak = Number.isFinite(tick.spikeValue) ? ' ' + format(tick.spikeValue, metric, unit) : '';
    return '◆ ' + (spikeNames[kind] || '负载') + '尖峰' + peak;
  }

  function normalizeCreateTime(value) {
    if (typeof value === 'string') return value.trim();
    if (typeof value === 'number' && Number.isSafeInteger(value) && value > 0) return String(value);
    return '';
  }

  function instanceTime(value) {
    const text = normalizeCreateTime(value);
    return (typeof value === 'string' || Number.isSafeInteger(value)) && /^[1-9]\d*$/.test(text) ? text : '';
  }

  // Capture a stable window on open. No timer, live listener or background index.
  function bindReview(state, seek, format, announce, focusTimeline, onLeaderSelect) {
    const get = id => document.getElementById(id);
    const panel = get('reviewDialog');
    const cursor = get('reviewCursor');
    const rows = get('reviewRows');
    const status = get('reviewStatus');
    const go = get('reviewGo');
    const clock = get('reviewClock');
    const period = get('reviewPeriod');
    const pin = get('reviewPin');
    const reference = get('reviewReference');
    const compare = get('reviewCompare');
    const peers = get('reviewPeers');
    const scope = get('reviewScope');
    const observation = get('reviewFollowUp');
    const events = get('reviewEvents'), eventReading = get('reviewEventReading');
    const previous = get('reviewPrev'), next = get('reviewNext');
    const description = scope.textContent;
    const leaderSelect = typeof onLeaderSelect === 'function' ? onLeaderSelect : onLeaderSelect?.onLeaderSelect;
    const series = [
      ['cpu', 'CPU 时间', 'cpu-p'], ['mem', '物理内存', 'mem-phys'],
      ['commit', '虚拟提交', 'mem-commit'], ['disk', '磁盘读写', 'disk-read'], ['net', '物理网络', 'net-up']
    ];
    let ticks, tracks, capturedUnit, baseline, leaders, episodes;
    let preceding, following;
    let pinRequested = false;
    let keepReviewPin = false;
    const header = panel.querySelector('header');
    const dragCtrl = header && window.CoreSpecPortal?.makeDraggable?.(panel, header, {
      isDialog: true,
      pad: 8
    });
    const dialog = new window.LixingComponents.Dialog(panel, {
      initialFocus: cursor,
      onClose() {
        const shouldRelease = pinRequested && !keepReviewPin;
        pinRequested = false;
        keepReviewPin = false;
        dragCtrl?.reset();
        ticks = tracks = baseline = leaders = episodes = null;
        rows.replaceChildren();
        showObservation(null);
        if (shouldRelease) {
          window.CoreSpecBridge?.invoke?.('history.releaseReviewPin', {}).catch(() => {});
        }
      }
    });
    if (dragCtrl) {
      window.addEventListener('resize', () => {
        if (panel.open) dragCtrl.clamp();
      });
    }

    function canFollowLatest(index) {
      const tick = ticks?.[index];
      if (!tick || index !== ticks.length - 1 || tick.pressure || tick.hasSpike) return false;
      if (state.backendPaused || state.streamState === 'REPLAY' || state.snapshot?.isReplay) return false;
      const current = state.snapshot?.timeline;
      const liveLastTs = current?.length ? current[current.length - 1].timestampMs : 0;
      return liveLastTs === tick.timestampMs;
    }

    function updateGoLabel(index) {
      if (!panel.open || !ticks || index < 0 || index >= ticks.length) return;
      go.textContent = canFollowLatest(index) ? '查看最新' : '回看此刻';
    }

    // One lookup for the frozen set, no round trips while scrubbing. It is
    // deliberately independent of live sorting and the selection in the table.
    async function loadLeaders(source) {
      const timestamps = source.map(tick => tick.timestampMs);
      pinRequested = true;
      const reply = await window.CoreSpecBridge.invoke('history.leaders', { timestamps }).catch(() => null);
      if (source !== ticks) return;
      const data = reply?.ok && Array.isArray(reply.data) ? reply.data : null;
      leaders = data || [];
      scope.textContent = data ? description : '此窗口没有可用的同期进程记录。';
      for (const track of tracks) track.showLeader(cursor.valueAsNumber);
    }

    function leaderValue(key, value) {
      if (key === 'net') return format(value / 125000, 'net', capturedUnit);
      if (key === 'cpu') return (value === 0 ? '0.0' : value < 0.05 ? '<0.1' : value.toFixed(1)) + '%';
      if (key === 'disk') return 'I/O ' + format(value, 'disk');
      if (value >= 1023.95) return (value / 1024).toFixed(2) + ' GiB';
      if (value > 0 && value < 0.05) return '<0.1 MiB';
      return value.toFixed(value >= 100 ? 0 : 1) + ' MiB';
    }

    peers.onclick = () => {
      const show = panel.toggleAttribute('data-peers');
      peers.setAttribute('aria-pressed', String(show));
      cursor.focus({ preventScroll: true });
    };

    function jumpTo(run) {
      if (!run || !ticks) return;
      select(run.start);
      cursor.focus({ preventScroll:true });
    }
    previous.onclick = () => jumpTo(preceding);
    next.onclick = () => jumpTo(following);

    // Follow-ups are separate, non-interactive evidence. Do not put a later
    // process in the contemporaneous table, clipboard text or a replay row.
    function showObservation(tick) {
      const item = tick?.followUp;
      panel.toggleAttribute('data-follow-up', Boolean(item));
      observation.hidden = !item;
      const [time, name, reading] = observation.children;
      if (!item) {
        time.textContent = name.textContent = reading.textContent = observation.title = '';
        return;
      }
      const { metric, delayMs, windowMs, leader } = item;
      const label = { cpu: 'CPU', disk: '进程 I/O', mem: '私有工作集', commit: '私有提交' }[metric];
      const when = windowMs ? delayMs + '–' + (delayMs + windowMs) : String(delayMs);
      const trigger = { cpu:'CPU 尖峰', disk:'磁盘尖峰', mem:'内存压力', commit:'提交尖峰' }[metric];
      time.textContent = trigger + ' · ' + tick.timeLabel + ' 后 ' + when + ' ms';
      name.textContent = leader ? leader.name : '未见突出占用';
      reading.textContent = leader
        ? (metric === 'disk' ? '进程 ' : label + ' ') + leaderValue(metric, leader.value)
        : label;
      observation.title = [time.textContent, name.textContent, reading.textContent,
        metric === 'disk' ? '进程读写含非磁盘 I/O，不能据此断定磁盘压力来源。' : '触发后观测，不代表发生时的占用或原因。'].join(' · ');
    }

    function eventAt(index) {
      if (!episodes.length) { showObservation(null); return ''; }
      const pos = episodes.findIndex(run => run.end >= index);
      const at = pos >= 0 && episodes[pos].start <= index ? episodes[pos] : null;
      let observed;
      if (at) {
        const current = ticks[index];
        const metric = current.pressure?.metric ?? ({ MEMORY:'mem' }[current.spikeType] || current.spikeType?.toLowerCase());
        // A simultaneous spike can trigger a different observation from the
        // pressure shown here. Only carry the displayed metric along a run.
        for (let i = index; i >= at.start; --i) {
          const sample = ticks[i].followUp;
          if (sample && (i === index || sample.metric === metric)) { observed = ticks[i]; break; }
        }
      }
      showObservation(observed);
      preceding = episodes[(pos === -1 ? episodes.length : pos) - 1];
      following = pos === -1 ? null : episodes[at ? pos + 1 : pos];
      previous.disabled = !preceding;
      next.disabled = !following;
      previous.title = preceding ? '回看 ' + ticks[preceding.start].timeLabel : '已到最早一段';
      next.title = following ? '回看 ' + ticks[following.start].timeLabel : '已到最近一段';
      const tick = ticks[index];
      const text = at ? describeEvent(tick, format, capturedUnit) : '此刻未记录压力或尖峰';
      const duration = at && at.end > at.start ? ' · 连续 ' + (at.end - at.start + 1) + ' 点' : '';
      eventReading.textContent = text + duration;
      eventReading.dataset.level = at ? tick.pressure?.level || 'spike' : '';
      eventReading.title = at ? ticks[at.start].timeLabel + ' – ' + ticks[at.end].timeLabel +
        (tick.pressure ? ' · 优先显示一项压力指标' : ' · 尖峰取自采样间隔内，可能与刻度值不同') : '';
      get('reviewEventCount').textContent = at ? `第 ${pos + 1}/${episodes.length} 段` : `共 ${episodes.length} 段`;
      return text + duration;
    }

    function select(index) {
      cursor.value = String(index);
      const tick = ticks[index];
      clock.textContent = tick.timeLabel;
      clock.dataset.timestampMs = tick.timestampMs;
      const offset = baseline === null ? '' : compareTime(tick, ticks[baseline]);
      if (baseline !== null) reference.textContent = '基准 ' + ticks[baseline].timeLabel + offset;
      const event = eventAt(index);
      cursor.setAttribute('aria-valuetext', [tick.timeLabel, event, observation.title, baseline === null ? '' : reference.textContent].filter(Boolean).join('，'));
      go.textContent = canFollowLatest(index) ? '查看最新' : '回看此刻';
      status.textContent = '';
      rows.style.setProperty('--cursor', (100 * index / (ticks.length - 1)) + '%');
      for (const track of tracks) track.render(index);
    }

    function setBaseline(index) {
      baseline = index;
      const active = index !== null;
      reference.hidden = !active;
      pin.setAttribute('aria-pressed', String(active));
      pin.textContent = active ? '清除基准' : '设为基准';
      compare.textContent = active ? '较基准' : '平均';
      rows.toggleAttribute('data-pinned', active);
      if (active) rows.style.setProperty('--pin', (100 * index / (ticks.length - 1)) + '%');
    }

    function buildTrack([key, label, token]) {
      const field = metrics[key][1];
      const values = ticks.map(t => t[field]);
      const valid = values.filter(Number.isFinite);
      const peak = peakOf(ticks, key);
      const percent = key !== 'disk' && key !== 'net';
      const max = percent ? 100 : Math.max(peak?.value || 0, .01);
      // Preserve the scrubber's point positions. A null between two points
      // breaks C38's stroke without changing either point's horizontal index.
      const points = [];
      for (let i = 0; i < values.length; ++i) {
        if (window.CoreSpecViz.hasHistoryGap(ticks, i, key)) points.push({t: i - .5, v: null});
        points.push({t: i, v: values[i]});
      }
      const draw = percent ? window.LixingComponents.sparklinePath : window.CoreSpecViz.connectedRatePath;
      const path = draw(points, { width: 320, height: 36, max });
      const row = document.createElement('div');
      row.className = 'review-line review-track';
      row.style.setProperty('--signal', 'var(--viz-' + token + ')');
      row.innerHTML = '<span class="review-label"></span>' +
        '<div class="review-graph"><svg viewBox="0 0 320 36" preserveAspectRatio="none" aria-hidden="true">' +
        '<path fill="none" stroke="currentColor" stroke-width="1.6" vector-effect="non-scaling-stroke"/></svg><i aria-hidden="true"></i></div>' +
        '<strong class="mono"></strong><span class="mono"></span><button type="button" class="mono"></button>' +
        '<span class="review-leader"><b></b><small></small></span>';
      const [name, graph, value, comparison, button, leader] = row.children;
      const [process, details] = leader.children;
      const leaderBtn = document.createElement('button');
      leaderBtn.type = 'button';
      leaderBtn.className = 'review-leader-btn';
      let currentLeader = null;
      leaderBtn.onclick = () => {
        if (!currentLeader || !ticks) return;
        const idx = cursor.valueAsNumber;
        const chosen = ticks[idx];
        if (!chosen) return;
        const timestampMs = chosen.timestampMs;
        const current = state.snapshot?.timeline || [];
        const curIdx = current.findIndex(tick => tick.timestampMs === timestampMs);
        const offset = curIdx < 0
          ? Math.max(1, ticks.length - 1 - idx)
          : Math.max(1, current.length - 1 - curIdx);
        const target = { ...currentLeader };
        keepReviewPin = true;
        dialog.close();
        if (typeof leaderSelect === 'function') {
          leaderSelect({
            timestampMs,
            offset,
            metric: key,
            leader: target
          });
        } else {
          focusTimeline(false);
          seek(offset, timestampMs);
        }
      };
      const dot = graph.querySelector('i');
      name.textContent = label;
      graph.querySelector('path').setAttribute('d', path);
      const mean = valid.length ? format(valid.reduce((sum, v) => sum + v, 0) / valid.length, key, capturedUnit) : '—';
      button.textContent = peak ? format(peak.value, key, capturedUnit) : '—';
      button.disabled = !peak;
      button.title = peak ? label + (peak.subSample ? '秒内子采样峰值 · ' : '峰值 · ') + peak.time : '未记录';
      button.setAttribute('aria-label', button.title + ' ' + button.textContent);
      button.onclick = event => {
        select(ticks.length - 1 - peak.offset);
        if (event.detail > 0) cursor.focus({ preventScroll: true });
      };
      bindScrub(graph, values.length, cursor, select);
      rows.append(row);
      const read = i => Number.isFinite(values[i]) ? format(values[i], key, capturedUnit) : '—';
      function delta(i) {
        if (!Number.isFinite(values[i]) || !Number.isFinite(values[baseline])) return '—';
        if (i === baseline) return '基准';
        const diff = values[i] - values[baseline];
        const magnitude = Math.abs(diff);
        const text = percent ? (diff && magnitude < .05 ? '<0.1' : magnitude.toFixed(1)) + '个百分点'
          : format(magnitude, key, capturedUnit);
        return sign(diff) + text;
      }
      function showLeader(i) {
        const frame = leaders?.[i];
        const item = frame?.timestampMs === ticks[i].timestampMs ? frame?.[key] : null;
        if (item?.name && item.pid > 0 && Number.isFinite(item.value) && item.value > 0) {
          const valText = leaderValue(key, item.value);
          const ct = instanceTime(item.createTime);
          process.textContent = item.name;
          details.textContent = 'PID ' + item.pid + ' · ' + valText;
          if (ct) {
            currentLeader = {
              pid: item.pid,
              createTime: ct,
              name: item.name,
              value: item.value,
              key: item.pid + ':' + ct,
              metric: key
            };
            leaderBtn.dataset.pid = String(item.pid);
            leaderBtn.dataset.createTime = ct;
            leaderBtn.title = item.name + ' · PID ' + item.pid + ' · ' + valText + ' · 点击定格此刻并在进程表定位';
            leaderBtn.setAttribute('aria-label', item.name + '，PID ' + item.pid + '，' + valText + '，定格此刻并在进程表中定位');
            leader.title = '';
            if (leaderBtn.parentNode !== leader) {
              leaderBtn.replaceChildren(process, details);
              leader.replaceChildren(leaderBtn);
            }
          } else {
            currentLeader = null;
            leader.title = item.name + ' · ' + details.textContent;
            if (process.parentNode !== leader) {
              leader.replaceChildren(process, details);
            }
          }
        } else {
          currentLeader = null;
          process.textContent = leaders ? '—' : '…';
          details.textContent = '';
          leader.title = leaders ? '未留存有效读数' : '正在读取同期进程';
          if (process.parentNode !== leader) {
            leader.replaceChildren(process, details);
          }
        }
      }
      function render(i) {
        value.textContent = read(i);
        comparison.textContent = baseline === null ? mean : delta(i);
        showLeader(i);
        dot.hidden = !Number.isFinite(values[i]);
        if (!dot.hidden) {
          // Match C38's 1.5px vertical inset in the 36px viewBox.
          const fraction = Math.min(1, Math.max(0, values[i] / max));
          dot.style.top = ((34.5 - 33 * fraction) / 36 * 100) + '%';
        }
      }
      return { label, read, render, showLeader, mean, peak: button.textContent, delta };
    }

    function open(trigger, timestampMs = 0, signal = '', showPeers = Boolean(signal)) {
      const list = state.snapshot?.timeline;
      if (!list || list.length < 2) return announce('至少需要两次采样才能对照。', 'info');
      const index = timestampMs ? list.findIndex(tick => tick.timestampMs === timestampMs)
        : Math.max(0, list.length - 1 - state.replayOffsetSec);
      if (index < 0) return announce('该时刻已移出回顾范围。', 'info');
      if (dialog.opened) {
        keepReviewPin = true;
        dialog.close();
      }
      ticks = list.map(tick => tick.timeLabel ? tick : { ...tick, timeLabel: timeLabel(tick) });
      episodes = episodesOf(ticks);
      events.hidden = !episodes.length;
      leaders = null;
      scope.textContent = description;
      panel.toggleAttribute('data-peers', showPeers);
      peers.setAttribute('aria-pressed', String(showPeers));
      capturedUnit = state.settings.netRateUnit;
      const interrupted = ticks.some((_, i) => window.CoreSpecViz.hasHistoryGap(ticks, i));
      period.textContent = ticks[0].timeLabel + ' – ' + ticks[ticks.length - 1].timeLabel + ' · ' +
        ticks.length + (interrupted ? ' 点 · 有间断' : ' 个采样点');
      cursor.max = String(ticks.length - 1);
      tracks = series.map(buildTrack);
      const focusRow = series.findIndex(([key]) => key === signal);
      if (focusRow >= 0) rows.children[focusRow].classList.add('review-source');
      setBaseline(null);
      select(index);
      dialog.open(trigger);
      loadLeaders(ticks);
    }
    get('btnReview').addEventListener('click', event => open(event.isTrusted ? event.currentTarget : document.activeElement));
    open.fromStatus = (trigger, timestampMs = 0) => {
      const list = state.snapshot?.timeline || [];
      let tick;
      if (timestampMs) {
        tick = list.find(t => t.timestampMs === timestampMs);
        if (!tick && list.length >= 2) tick = list[list.length - 1];
      } else {
        for (let i = list.length - 1; i >= 0; --i) {
          if (list[i].pressure || list[i].hasSpike) { tick = list[i]; break; }
        }
      }
      open(trigger, tick?.timestampMs || 0, '', true);
      if (tick && timestampMs && timestampMs !== tick.timestampMs) {
        status.textContent = '原时刻已移出，显示最新';
      }
    };
    get('railFooter').addEventListener('click', e => open.fromStatus(e.currentTarget));
    cursor.addEventListener('input', () => select(cursor.valueAsNumber));
    pin.onclick = () => {
      const index = cursor.valueAsNumber;
      setBaseline(baseline === null ? index : null);
      select(index);
      cursor.focus({ preventScroll: true });
    };
    go.onclick = () => {
      const idx = cursor.valueAsNumber;
      const chosen = ticks[idx];
      const timestamp = chosen.timestampMs;
      const current = state.snapshot?.timeline || [];
      const index = current.findIndex(tick => tick.timestampMs === timestamp);
      const follow = canFollowLatest(idx);
      const offset = follow ? 0 : index < 0 ? Math.max(1, ticks.length - 1 - idx) : (timestamp ? current.length - 1 - index : Math.max(1, current.length - 1 - index));
      keepReviewPin = !follow;
      dialog.close();
      focusTimeline(follow);
      seek(offset, follow ? 0 : timestamp);
    };
    get('reviewCopy').onclick = async () => {
      const source = ticks;
      const index = cursor.valueAsNumber;
      const headings = baseline === null ? [] : ['基准 ' + ticks[baseline].timeLabel, '较基准'];
      const summary = ['核鉴 · ' + period.textContent,
        ['指标', clock.textContent, ...headings, '平均', '峰值'].join('\t'),
        ...tracks.map(t => {
          const values = baseline === null ? [] : [t.read(baseline), t.delta(index)];
          return [t.label, t.read(index), ...values, t.mean, t.peak].join('\t');
        })];
      try {
        await navigator.clipboard.writeText(summary.join('\n'));
        if (ticks === source) status.textContent = '已复制摘要';
      } catch (_) {
        if (ticks === source) status.textContent = '无法写入剪贴板';
      }
    };
    open.close = () => dialog.close();
    open.refreshAction = () => updateGoLabel(cursor.valueAsNumber);
    return open;
  }

  // The scope uses elapsed time, unlike the review (one slot per saved tick).
  // Pin by timestamp at pointer-down, never by a moving array index.
  function bindScope(canvas, metric, state, getBounds, open, format, announce) {
    const marker = document.createElement('span');
    marker.className = 'scope-marker';
    marker.setAttribute('aria-hidden', 'true');
    const caption = marker.appendChild(document.createElement('b'));
    canvas.after(marker);
    canvas.tabIndex = 0;
    canvas.setAttribute('role', 'button');
    canvas.setAttribute('aria-label', '回顾' + metrics[metric][0] + '，按回车查看时间窗内峰值');
    let pointerX = null, shown = null, pressed = null;
    function hit(clientX) {
      const bounds = getBounds(metric);
      if (!bounds?.width || !bounds.endTimestampMs) return null;
      const x = clientX - canvas.getBoundingClientRect().left;
      const fraction = Math.max(0, Math.min(1, (x - bounds.x) / bounds.width));
      const end = bounds.endTimestampMs;
      const target = end - (1 - fraction) * 30000;
      let distance = 850, nearest = null;
      for (const tick of state.snapshot?.timeline || []) {
        const age = end - tick.timestampMs;
        const delta = Math.abs(tick.timestampMs - target);
        if (age >= 0 && age <= 30000 && delta <= distance) {
          nearest = tick;
          distance = delta;
        }
      }
      // A missing sample still owns its time slot. Do not snap across it.
      if (!nearest || !Number.isFinite(nearest[metrics[metric][1]])) return null;
      const anchor = 1 - (end - nearest.timestampMs) / 30000;
      return { tick: nearest, x: bounds.x + bounds.width * anchor, anchor };
    }
    function clear() {
      marker.hidden = true;
      pointerX = shown = pressed = null;
    }
    clear();
    canvas.addEventListener('pointerleave', clear);
    canvas.addEventListener('pointercancel', clear);
    function refresh() {
      if (pointerX === null || pressed) return;
      const match = shown = hit(pointerX);
      marker.hidden = !match;
      if (!match) return;
      marker.style.left = match.x + 'px';
      caption.style.transform = 'translateX(' + (-match.anchor * 100) + '%)';
      const label = timeLabel(match.tick) + ' · ' + format(match.tick[metrics[metric][1]], metric);
      if (label !== caption.textContent) caption.textContent = label;
    }
    canvas.addEventListener('pointermove', event => {
      if (event.buttons || event.pointerType === 'touch') return;
      pointerX = event.clientX;
      refresh();
    });
    canvas.addEventListener('pointerdown', event => {
      if (event.button === 0) pressed = { match: event.clientX === pointerX ? shown : hit(event.clientX) };
    });
    canvas.addEventListener('click', event => {
      const source = pressed ? pressed.match : event.detail ? hit(event.clientX) : null;
      clear();
      if (!event.detail) return openPeak();
      if (source) open(canvas, source.tick.timestampMs, metric);
      else announce('此处没有秒级记录，请选择有读数的时刻。', 'info');
    });
    function openPeak() {
      const end = getBounds(metric)?.endTimestampMs;
      const points = (state.snapshot?.timeline || []).filter(t => end >= t.timestampMs && end - t.timestampMs <= 30000);
      const peak = peakOf(points, metric);
      if (peak) open(canvas, points[points.length - 1 - peak.offset].timestampMs, metric);
      else announce('还没有可回顾的记录。', 'info');
    }
    canvas.addEventListener('keydown', event => {
      if (event.key !== 'Enter' && event.key !== ' ') return;
      event.preventDefault();
      event.stopPropagation();
      if (!event.repeat) openPeak();
    });
    return refresh;
  }

  function bind(state, seek, formatRate, announce, focusTimeline, getBounds, onLeaderSelect) {
    const canvas = document.getElementById('timelineCanvas');
    const button = document.getElementById('historyPeak');
    const number = button.querySelector('strong');
    const ticks = () => state.snapshot?.timeline || [];
    const format = (value, metric, unit = state.settings.netRateUnit) => {
      if (metric === 'net') return formatRate(value, unit);
      if (metric === 'disk') return window.CoreSpecViz.diskRateLabel(value);
      return value.toFixed(1) + '%';
    };
    const open = bindReview(state, seek, format, announce, focusTimeline, onLeaderSelect);
    const disk = bindScope(document.getElementById('canvasDiskScope'), 'disk', state, getBounds, open, format, announce);
    const net = bindScope(document.getElementById('canvasNetSpec'), 'net', state, getBounds, open, format, announce);
    let last;
    function update() {
      open.refreshAction();
      const list = ticks();
      const metric = state.timelineMetric;
      if (last && last.list === list && last.metric === metric && last.offset === state.replayOffsetSec &&
          last.unit === state.settings.netRateUnit) return;
      if (!last || last.metric !== metric)
        button.parentElement.toggleAttribute('data-rate', metric === 'net' || metric === 'disk');
      last = { list, metric, offset: state.replayOffsetSec, unit: state.settings.netRateUnit };
      const [label, field] = metrics[metric];
      const peak = peakOf(list, metric);
      const maximum = Math.max(0, list.length - 1);
      const current = Math.max(0, maximum - state.replayOffsetSec);
      const now = list[current];
      const value = peak ? format(peak.value, metric) : '—';
      const hint = peak && maximum ? label + (peak.subSample ? '秒内子采样峰值 ' : '峰值 ') + value + ' · ' + (peak.time || '') +
        (peak.offset ? ' · 点击回看' : ' · 最新采样') : maximum ? label + '未记录' : '正在积累采样';
      if (number.textContent !== value) number.textContent = value;
      button.disabled = !peak || !maximum;
      button.title = hint;
      button.setAttribute('aria-label', hint);
      canvas.setAttribute('aria-valuemax', maximum);
      canvas.setAttribute('aria-valuenow', current);
      canvas.setAttribute('aria-disabled', String(!maximum));
      let valueText = '暂无采样';
      if (now) {
        if (Number.isFinite(now[field])) {
          const parts = [timeLabel(now), label, format(now[field], metric)];
          if (metric === 'net' && Number.isFinite(now.netDownMbps) && Number.isFinite(now.netUpMbps)) {
            parts.push(`↓ ${format(now.netDownMbps, 'net')} ↑ ${format(now.netUpMbps, 'net')}`);
          } else if (metric === 'disk' && Number.isFinite(now.diskReadMbSec) && Number.isFinite(now.diskWriteMbSec)) {
            parts.push(`读 ${format(now.diskReadMbSec, 'disk')} 写 ${format(now.diskWriteMbSec, 'disk')}`);
          }
          valueText = parts.join(' ');
        } else {
          valueText = timeLabel(now) + ' ' + label + '未记录';
        }
      }
      canvas.setAttribute('aria-valuetext', valueText);
    }

    button.addEventListener('click', () => {
      const peak = peakOf(ticks(), state.timelineMetric);
      if (!peak || ticks().length < 2) return;
      seek(peak.offset);
      if (!peak.offset) announce('峰值就在最新采样', 'info');
    });
    canvas.addEventListener('keydown', event => {
      if (event.altKey || event.ctrlKey || event.metaKey) return;
      const max = ticks().length - 1;
      const offset = state.replayOffsetSec;
      const next = { Home: max, End: 0, ArrowLeft: offset + 1, ArrowDown: offset + 1,
        ArrowRight: offset - 1, ArrowUp: offset - 1, PageUp: offset - 10, PageDown: offset + 10 };
      if (!Object.prototype.hasOwnProperty.call(next, event.key)) return;
      event.preventDefault();
      if (max > 0) seek(Math.min(max, Math.max(0, next[event.key])));
    });
    update();
    update.refreshScopes = () => { disk(); net(); };
    update.closeReview = open.close;
    update.openFromStatus = open.fromStatus;
    return update;
  }
  window.CoreSpecHistory = { bind, peakOf, timeLabel };
})();
