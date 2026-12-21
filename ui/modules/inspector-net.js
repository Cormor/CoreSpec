// Inspector-only rendering. The full process scan owns connection rows;
// rate history arrives independently and must never rebuild that table.
(() => {
  'use strict';

  const pane = `
    <div class="drawer-net-pane">
      <div class="drawer-net-kpis">
        <div class="kv-box"><div class="kv-label">总速率</div><div class="kv-val mono" id="dNetTot">—</div></div>
        <div class="kv-box"><div class="kv-label">下行 ↓</div><div class="kv-val mono" id="dNetDown">—</div></div>
        <div class="kv-box"><div class="kv-label">上行 ↑</div><div class="kv-val mono" id="dNetUp">—</div></div>
        <div class="kv-box"><div class="kv-label">环回</div><div class="kv-val mono" id="dNetLoop">—</div></div>
      </div>
      <div class="lx-status elev-recovery-bar" data-tone="info" role="status" id="drawerNetNotice" hidden>
        <span class="elev-recovery-msg" id="drawerNetReason"></span>
        <button type="button" class="tool-btn" id="btnDrawerNetElev" hidden>切换管理员</button>
      </div>
      <div class="drawer-net-chart" id="dNetChartBox" hidden>
        <div class="prio-group-head"><strong>近 60 秒</strong><span class="mono" id="dNetPeakLbl">—</span>
          <span class="conn-series-down">实线下行</span><span class="conn-series-up">虚线上行</span>
        </div>
        <span class="drawer-net-hint" id="dNetChartHint"></span>
        <svg class="lx-sparkline" viewBox="0 0 360 56" preserveAspectRatio="none" aria-hidden="true">
          <path id="dNetSparkDown"></path>
          <path id="dNetSparkUp" class="lx-sparkline__secondary"></path>
        </svg>
      </div>
      <div class="prio-group-head">
        <strong id="dNetConnCount">活跃网络连接</strong>
        <span class="card-sub" id="dNetCadence"></span>
      </div>
      <div class="lx-table-scroll drawer-net-scroll" tabindex="0" role="region" aria-labelledby="dNetConnCount">
        <table class="lx-table lx-table--sticky lx-table--compact drawer-conn-table" aria-label="进程连接，每条连接下方为本地到远端的地址">
          <colgroup><col class="conn-protocol"><col class="conn-domain"><col><col class="conn-rate"><col class="conn-rate"></colgroup>
          <thead><tr>
            <th scope="col">协议</th><th scope="col">网络域</th><th scope="col">状态</th>
            <th scope="col" class="lx-table__num">下行</th><th scope="col" class="lx-table__num">上行</th>
          </tr></thead>
          <tbody id="dNetConnBody"></tbody>
        </table>
      </div>
    </div>`;

  function endpoint(address, port) {
    const host = address || '*';
    if (!port) return host;
    return (host.includes(':') && !host.startsWith('[') ? '[' + host + ']' : host) + ':' + port;
  }

  function createPair(body) {
    const row = body.insertRow();
    row.className = 'conn-summary';
    row.innerHTML = '<td class="mono"></td><td><span class="tag"></span></td><td class="mono"></td>' +
      '<td class="lx-table__num mono"></td><td class="lx-table__num mono"></td>';
    const route = body.insertRow();
    route.className = 'conn-route';
    route.innerHTML = '<td colspan="5" class="mono"><span></span> <b>→</b> <span></span></td>';
    return row;
  }

  function write(node, value) {
    if (node.textContent !== value) node.textContent = value;
  }

  function updatePair(row, c, label, format) {
    const cells = row.cells;
    const tag = cells[1].firstChild;
    write(cells[0], c.protocol || '—');
    write(tag, label || c.domain || '—');
    const tone = c.domain === 'WAN' ? 'tag warn' : 'tag info';
    if (tag.className !== tone) tag.className = tone;
    write(cells[2], c.state || '—');
    write(cells[3], format(c.downBytesSec));
    write(cells[4], format(c.upBytesSec));
    const route = row.nextElementSibling.cells[0];
    write(route.firstElementChild, endpoint(c.localAddress, c.localPort));
    write(route.lastElementChild, endpoint(c.remoteAddress, c.remotePort));
  }

  function ratePath(series, field, options) {
    const points = [];
    for (const sample of series) {
      if (sample.t < options.from || sample.t > options.to) continue;
      if (sample.breakBefore && points.length) points.push({t: sample.t, v: null});
      const value = valid(sample[field]);
      // Collapse only collinear plateaus at paint time. Preserve both end
      // times, including zero, and every sample in the underlying history.
      const end = points.length - 1;
      if (end >= 1 && points[end].v === value && points[end - 1].v === value) points[end].t = sample.t;
      else points.push({t: sample.t, v: value});
    }
    return window.CoreSpecViz.connectedRatePath(points, options);
  }

  const empty = Object.freeze([]);
  const valid = value => Number.isFinite(value) && value >= 0 ? value : null;

  function chartHint(paused, focus, hasReading) {
    if (paused) return '已暂停，恢复采集后继续';
    if (focus?.etwAvailable === false) return '暂时无法读取这个进程的网速';
    return hasReading ? '已有读数，等待连续采样' : '等待第一笔网速读数';
  }

  window.CoreSpecInspectorNet = function ({ sameProcess, instanceTime, format, labels, setText }) {
    let prior;
    let series = [];
    let owner;
    let interrupted = false;
    let retiredEpoch = -1;
    function reset() {
      series = [];
      owner = prior = null;
      interrupted = false;
    }

    // The next tab may render synchronously, before the host has answered
    // either request. Never flash the last subscription on a quick reopen.
    function retire(epoch = owner?.epoch) {
      if (Number.isSafeInteger(epoch)) {
        if (owner?.epoch > epoch) return false;
        retiredEpoch = Math.max(retiredEpoch, epoch);
      }
      reset();
      return true;
    }

    function patchTable(proc, snap, detail, focus, unit, ready, fmt, waiting) {
      const body = document.getElementById('dNetConnBody');
      if (!body) return;
      const source = waiting ? null : focus?.connections ?? snap.network?.connections;
      const count = focus?.connectionCount;
      const fallback = !focus && !waiting && sameProcess(proc, detail) ? detail.connections : null;
      if (prior && prior.body === body && prior.source === source && prior.count === count &&
          prior.waiting === waiting && prior.fallback === fallback && prior.ready === ready && prior.unit === unit) return;
      prior = { body, source, count, fallback, unit, ready, waiting };
      const matches = c => sameProcess(proc, c);
      let rows = (source || []).filter(matches);
      if (!rows.length && fallback) rows = fallback.filter(matches);
      const total = Math.max(rows.length, count || 0);
      const shown = total > rows.length ? rows.length + '/' + total : rows.length;
      setText('dNetConnCount', waiting ? '活跃网络连接' : '活跃网络连接 (' + shown + ')');
      if (!rows.length) {
        if (!body.firstElementChild?.classList.contains('conn-empty')) {
          body.innerHTML = '<tr class="conn-empty"><td colspan="5" class="lx-table__empty" role="status"></td></tr>';
        }
        write(body.rows[0].cells[0], waiting || '当前无活跃网络连接');
        return;
      }
      if (body.firstElementChild?.classList.contains('conn-empty')) body.replaceChildren();
      let node = body.firstElementChild;
      for (const row of rows) {
        node ||= createPair(body);
        updatePair(node, row, labels[row.domain], fmt);
        node = node.nextElementSibling.nextElementSibling;
      }
      while (node) {
        const next = node.nextElementSibling;
        node.remove();
        node = next;
      }
    }

    function patch(proc, snap, detail, ready, unit, allowText, paused) {
      const net = snap.network;
      const live = net?.focusEpoch != null;
      if (!sameProcess(proc, owner) || owner.epoch !== net?.focusEpoch) {
        reset();
        owner = {pid:proc.pid, createTime:proc.createTime, epoch:net?.focusEpoch};
      }
      const ended = proc.rowState === 'grace_exited';
      const subscribed = !live || (net.focus?.subscriptionId || net.focusEpoch) > retiredEpoch;
      const focus = !ended && subscribed && sameProcess(proc, net?.focus) ? net.focus : null;
      const measured = live || (focus && Object.hasOwn(focus, 'rateTimestampMs'));
      const available = !ended && ready && (!live || !!focus) && focus?.etwAvailable !== false;
      const down = available ? valid(focus ? focus.downBytesSec : proc.netDownBytesSec) : null;
      const up = available ? valid(focus ? focus.upBytesSec : proc.netUpBytesSec) : null;
      const total = down != null && up != null ? down + up : measured ? null : proc.netTotalBytesSec;
      const loop = live ? focus?.loopbackBytesSec : proc.netLoopbackBytesSec;
      const fmt = v => available ? format(v, unit) : '—';
      const box = document.getElementById('dNetChartBox');
      const mask = Number(down != null) | (Number(up != null) << 1) | (Number(loop != null) << 2) | (Number(total != null) << 3);
      const paintText = allowText || box._mask !== mask || box._unit !== unit || available !== prior?.ready;
      if (paintText) {
        box._mask = mask;
        box._unit = unit;
        setText('dNetTot', fmt(total));
        setText('dNetDown', fmt(down));
        setText('dNetUp', fmt(up));
        setText('dNetLoop', fmt(loop));
      }
      const waiting = ended ? '该进程实例已退出，连接监测已结束。'
        : live && (!focus || focus.connectionsPending || !Number.isInteger(focus.connectionCount))
        ? !instanceTime(proc.createTime) ? '未确认进程身份，无法核对连接。'
          : paused ? '已暂停，恢复采集后读取连接。' : '正在读取这个进程的连接…'
        : '';
      patchTable(proc, snap, detail, focus, unit, available, fmt, waiting);
      setText('dNetCadence', ended ? '' : paused ? '已暂停采集' : '约每秒采集 · 随界面刷新');
      box.hidden = ended || !ready;
      if (box.hidden) {
        interrupted = true;
        if (box._painted) {
          box._painted = null;
          box._peak = null;
          setText('dNetChartHint', '');
          setText('dNetPeakLbl', '单向峰值 —');
          document.getElementById('dNetSparkDown').removeAttribute('d');
          document.getElementById('dNetSparkUp').removeAttribute('d');
        }
        return;
      }

      // Modern hosts already bound and ordered the entire 60s trajectory.
      // Keep its points by reference. Older recordings can only add a reading
      // at a real host timestamp, never at the time of a repaint.
      // The process scan may still be from before a clock correction.
      // Use the focus clock even on a missing harvest. Older hosts expose
      // only a valid rate time; their gaps fall back to the frame clock.
      const now = measured
        ? focus?.observedAtMs ?? focus?.rateTimestampMs ??
          Math.max(focus?.history?.at(-1)?.t || 0, snap.timestampMs || net?.sampledAtMs || 0)
        : proc.netRateTimestampMs || net?.sampledAtMs || snap.timestampMs;
      if (measured) {
        series = focus?.history || empty;
      } else if (now > (series.at(-1)?.t || 0)) {
        if (series === empty) series = [];
        const split = interrupted || now - (series.at(-1)?.t || 0) > 6000;
        series.push({ t:now, downBytesSec:down, upBytesSec:up, breakBefore:split });
        while (series.length && now - series[0].t > 60000) series.shift();
      }
      interrupted = false;
      const previousPeak = box._peak;
      if (box._painted !== series || box._timestamp !== now) {
        box._painted = series;
        box._timestamp = now;
        box._peak = window.CoreSpecViz.networkPeak(series, now);
        const options = { width:360, height:56, min:0, max:Math.max(1000, box._peak || 0), from:now - 60000, to:now };
        const downPath = ratePath(series, 'downBytesSec', options);
        const upPath = ratePath(series, 'upBytesSec', options);
        box._hasLine = Boolean(downPath || upPath);
        document.getElementById('dNetSparkDown').setAttribute('d', downPath);
        document.getElementById('dNetSparkUp').setAttribute('d', upPath);
      }
      // An unavailable current rate neither invalidates this subscription's
      // past peak nor turns its isolated readings into connected samples.
      setText('dNetChartHint', box._hasLine ? '' : chartHint(paused, focus, box._peak != null));
      if (paintText || previousPeak !== box._peak) {
        setText('dNetPeakLbl', '单向峰值 ' + format(box._peak, unit));
      }
    }

    return { pane, patch, reset, retire, interrupt() { interrupted = true; } };
  };
})();
