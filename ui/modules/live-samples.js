// The host can deliver a fast tick before the process scan for the same tick.
// Field ownership matters: a view reply may contain new sensors for old rates.
(() => {
  'use strict';

  function cpuWithThermals(current, full) {
    if (!current || !full) return full || current;
    const sensors = full.cores || [];
    const cores = current.cores?.map((row, i) => {
      const match = sensors[i]?.index === row.index ? sensors[i] : sensors.find(c => c.index === row.index);
      if (!match || !('tempC' in match) || match.tempC === row.tempC) return row;
      return { ...row, tempC: match.tempC };
    });
    return { ...full, ...current, cores: cores || sensors,
      packageTempC: full.packageTempC, tempSource: full.tempSource };
  }

  function mergePhysicalDisksWithDetails(rates, details) {
    // Never resurrect stale physical-disk rates from an older full projection when the current frame cleared them (null/[]).
    if (!rates || !rates.length || !details?.length) return rates === undefined ? details : rates;
    if (rates.length === details.length && rates.every((row, i) => {
      const old = details[i];
      return row.diskIndex === old.diskIndex && row.model === old.model && row.totalGb === old.totalGb &&
        row.freeGb === old.freeGb && row.tempC === old.tempC && row.tempStatus === old.tempStatus &&
        row.tempWarningC === old.tempWarningC && row.tempCriticalC === old.tempCriticalC;
    })) return rates;
    const byIdx = new Map();
    for (const row of rates) byIdx.set(row.diskIndex, row);
    const out = [];
    for (const detail of details) {
      const newer = byIdx.get(detail.diskIndex);
      if (!newer) continue;
      byIdx.delete(detail.diskIndex);
      const volume = newer.totalGb > 0 ? newer : detail;
      const sensor = newer.tempC != null || newer.tempStatus === 'elevation_required' ? newer : detail;
      const model = newer.model || detail.model || '';
      out.push({ ...newer, model, totalGb: volume.totalGb, freeGb: volume.freeGb,
        tempC: sensor.tempC, tempStatus: sensor.tempStatus,
        tempWarningC: sensor.tempWarningC, tempCriticalC: sensor.tempCriticalC });
    }
    for (const row of byIdx.values()) out.push(row);
    return out;
  }

  function diskWithDetails(current, full) {
    if (!current || !full) return full || current;
    // Keep the newest drive membership and counters. A late full projection
    // can supply missing metadata, never a removed drive or a stale rate.
    const rates = current.drives;
    const details = full.drives;
    const physicalDisks = mergePhysicalDisksWithDetails(current.physicalDisks, full.physicalDisks);
    if (!rates || !rates.length || !details?.length) {
      return physicalDisks !== current.physicalDisks
        ? { ...full, ...current, physicalDisks }
        : { ...full, ...current };
    }
    // Both lanes usually carry the same hardware cache. In that case keep
    // the existing array and avoid allocating a map and per-drive copies.
    if (rates.length === details.length && rates.every((row, i) => {
      const old = details[i];
      return row.name === old.name && row.label === old.label && row.totalGb === old.totalGb &&
        row.freeGb === old.freeGb && row.tempC === old.tempC && row.tempStatus === old.tempStatus &&
        row.tempWarningC === old.tempWarningC && row.tempCriticalC === old.tempCriticalC &&
        row.physicalDiskIndex === old.physicalDiskIndex && row.physicalDiskName === old.physicalDiskName;
    })) {
      return physicalDisks !== current.physicalDisks
        ? { ...full, ...current, physicalDisks }
        : { ...full, ...current };
    }
    const byName = new Map();
    for (const row of rates) byName.set(row.name, row);
    const drives = [];
    for (const detail of details) {
      const newer = byName.get(detail.name);
      if (!newer) continue;
      byName.delete(detail.name);
      const volume = newer.totalGb > 0 ? newer : detail;
      const sensor = newer.tempC != null || newer.tempStatus === 'elevation_required' ? newer : detail;
      drives.push({ ...newer, label: volume.label, totalGb: volume.totalGb,
        freeGb: volume.freeGb, tempC: sensor.tempC, tempStatus: sensor.tempStatus,
        tempWarningC: sensor.tempWarningC, tempCriticalC: sensor.tempCriticalC,
        physicalDiskIndex: newer.physicalDiskIndex ?? detail.physicalDiskIndex ?? null,
        physicalDiskName: newer.physicalDiskName || detail.physicalDiskName || '' });
    }
    for (const row of byName.values()) drives.push(row);
    return { ...full, ...current, drives, physicalDisks };
  }

  function memoryWithProcessStats(current, full) {
    if (!current || !full) return full || current;
    // Compression and active memory are a coupled breakdown of physical usage.
    // Keep that breakdown intact; the inversion summary lives on the scan lane.
    return { ...full, ...current, inversionCount: full.inversionCount,
      topInversionRatio: full.topInversionRatio, topInversionName: full.topInversionName };
  }

  function sameBirth(a, b) {
    return (typeof a === 'string' || Number.isSafeInteger(a)) &&
      (typeof b === 'string' || Number.isSafeInteger(b)) &&
      /^[1-9]\d*$/.test(a) && String(a) === String(b);
  }

  // A full projection supplies the series and the connection table. The
  // contemporaneous fast lane has only the most recent harvest (including
  // explicit nulls); a sparse PID tuple must never override that observation.
  function withFocusRows(net) {
    const focus = net.focus;
    if (!focus || !Number.isInteger(focus.connectionCount) || focus.connections) return focus;
    return { ...focus, connections:net.connections };
  }

  // The fast lane carries a single rate observation. Its projection order
  // cannot become the version of a connection table it merely inherited.
  function tableOrder(focus) {
    return Number.isInteger(focus.connectionCount) ? (focus.tableProjectionId ?? focus.projectionId ?? 0) : -1;
  }

  function joinFocus(current, detail, fast) {
    const live = fast ? current.focus : withFocusRows(current);
    const full = withFocusRows(detail);
    const head = current.focusEpoch ?? -1, back = detail.focusEpoch ?? -1;
    if (head < back) return full;
    if (head > back) {
      // Pause/resume and clock resets split the graph, not the subscription.
      // A new subscription to the very same PID must never borrow its rows.
      if (fast && live?.subscriptionId > 0 && live.subscriptionId === full?.subscriptionId &&
          !live.connectionsPending && tableOrder(full) >= 0 &&
          live.pid === full.pid && sameBirth(live.createTime, full.createTime))
        return { ...live, connections:full.connections, connectionCount:full.connectionCount,
          tableProjectionId:tableOrder(full) };
      return live;
    }
    // A view reply captured just after a tray trim can have no rows at
    // all. It cannot invalidate a later observation in the same epoch.
    if (live === null || !full) return live;
    if (!live || !Object.hasOwn(live, 'rateTimestampMs')) return full;
    if (live.pid !== full.pid || !sameBirth(live.createTime, full.createTime)) return live;

    const at = live.rateTimestampMs;
    const base = full.history || [];
    const tail = live.history || [];
    const end = base.at(-1)?.t || 0;
    const reset = head < 0 && fast && at && at < end && tail.at(-1)?.breakBefore;
    // Projection IDs also order explicit unavailability (null timestamp).
    // Old recordings without IDs still compare real measurement times.
    const ordered = live.projectionId > 0 && full.projectionId > 0;
    const useFull = ordered ? full.projectionId > live.projectionId :
      !reset && at && full.rateTimestampMs >= at;
    const value = useFull ? full : live;
    let history = base;
    if (reset || !end) history = tail;
    else if (tail.at(-1)?.t > end) {
      const extra = fast ? tail : tail.filter(point => point.t > end);
      const start = tail.at(-1).t - 60000;
      let i = 0;
      while (i < base.length && base[i].t < start) i++;
      history = (i ? base.slice(i) : base).concat(extra);
    }
    const rows = tableOrder(live) > tableOrder(full) ? live : full;
    return { ...value, history, connectionCount:rows.connectionCount,
      connectionsPending:rows.connectionsPending, connections:rows.connections,
      tableProjectionId:tableOrder(rows) };
  }

  function networkWithConnections(current, full, fast = false) {
    if (!current || !full) return full || current;
    const result = { ...full, ...current,
      activeTcpCount:full.activeTcpCount, activeUdpCount:full.activeUdpCount,
      loopbackConnCount:full.loopbackConnCount, lanConnCount:full.lanConnCount, wanConnCount:full.wanConnCount,
      totalConnectionCount:full.totalConnectionCount, filteredConnectionCount:full.filteredConnectionCount,
      connections:full.connections, sampledAtMs:full.sampledAtMs,
      focus:joinFocus(current, full, fast) };
    if (full.focusEpoch > (current.focusEpoch ?? -1)) result.focusEpoch = full.focusEpoch;
    return result;
  }

  function sameOwner(row, rates) {
    return sameBirth(row.createTime, rates.pidNetCreateTimes?.[row.pid]);
  }

  function applyRate(row, rates) {
    if (!row || (row.rowState !== 'normal' && row.rowState !== 'pinned_hold')) return false;
    const tuple = rates.pidNetRates?.[row.pid];
    if (!Array.isArray(tuple) || !sameOwner(row, rates)) return false;
    row.netRateTimestampMs = rates.timestampMs;
    row.netDownBytesSec = Number(tuple[0]) || 0;
    row.netUpBytesSec = Number(tuple[1]) || 0;
    row.netLoopbackBytesSec = Number(tuple[2]) || 0;
    row.netTotalBytesSec = row.netDownBytesSec + row.netUpBytesSec;
    return true;
  }

  function applyFocus(network, row, rates) {
    const focus = network?.focus;
    if (!focus || focus.etwAvailable === false || focus.pid !== row.pid || !sameOwner(focus, rates)) return;
    // The sparse PID lane has no gap or quarantine semantics. It is only
    // a fallback for hosts without timestamped focus measurements.
    if (network.focusEpoch != null || focus.connectionCount != null || focus.history?.at(-1)?.breakBefore != null ||
        rates.network?.focus || rates.hasFocus) return;
    network.focus = { ...focus, downBytesSec: row.netDownBytesSec, upBytesSec: row.netUpBytesSec,
      rateTimestampMs: rates.timestampMs };
  }

  // Only the most recent sparse map may cross the two delivery lanes. Never
  // accumulate a PID index for exited processes or carry a live map into replay.
  class LiveSamples {
    static applyRate = applyRate;
    static applyFocus = applyFocus;

    projectRates(snap) {
      const rates = this.rates;
      if (!rates || rates.seq !== snap.frameSeq || snap.network?.perProcessNetStatus !== 'active') return;
      for (const row of snap.processes || []) {
        if (applyRate(row, rates)) applyFocus(snap.network, row, rates);
      }
      if (applyRate(snap.selectedProcess, rates)) applyFocus(snap.network, snap.selectedProcess, rates);
    }

    fast(previous, tick, seq) {
      this.detailSeq = tick.detailsOmitted ? 0 : null;
      const net = previous.network || {};
      const network = tick.network ? networkWithConnections(tick.network, net, true) : net;
      this.rates = seq > 0 && network.perProcessNetStatus === 'active' && tick.pidNetRates
        ? { seq, timestampMs: tick.timestampMs,
          pidNetRates: tick.pidNetRates, pidNetCreateTimes: tick.pidNetCreateTimes,
          hasFocus: Boolean(tick.network?.focus) } : null;
      return {
        ...previous, frameSeq: seq, detailsOmitted: tick.detailsOmitted === true,
        timestampMs: tick.timestampMs ?? previous.timestampMs,
        timeLabel: tick.timeLabel ?? previous.timeLabel,
        healthLevel: tick.healthLevel ?? previous.healthLevel,
        healthReason: tick.healthReason ?? previous.healthReason,
        cpu: tick.cpu ? { ...previous.cpu, ...tick.cpu } : previous.cpu,
        memory: tick.memory ? { ...previous.memory, ...tick.memory } : previous.memory,
        disk: tick.disk ? { ...previous.disk, ...tick.disk } : previous.disk,
        network
      };
    }

    full(previous, snap, seq) {
      const currentSeq = Number(previous?.frameSeq ?? previous?.FrameSeq ?? 0);
      if (!previous || previous.isReplay || snap.isReplay || !seq || seq >= currentSeq) {
        this.rates = null;
        this.detailSeq = snap.detailsOmitted ? 0 : null;
        const prior = previous?.network;
        const next = snap.network;
        // A sensor can advance, stop, or become unavailable between two
        // projections of the same slow process frame. Order those observations
        // independently of the process sequence and the connection table.
        const staleFocus = prior && next && (prior.focusEpoch > next.focusEpoch ||
          (prior.focusEpoch != null && prior.focusEpoch === next.focusEpoch && prior.focus &&
            (next.focus
              ? prior.focus.projectionId > next.focus.projectionId ||
                (next.focus.connectionsPending && Number.isInteger(prior.focus.connectionCount))
              : seq === currentSeq)));
        if (seq && !previous?.isReplay && !snap.isReplay && staleFocus) {
          return { ...snap, network:{ ...next, focusEpoch:prior.focusEpoch,
            focus:joinFocus(prior, next, false) } };
        }
        return snap;
      }
      // Slim overview snapshots intentionally lack both lists. The first
      // detailed view response may have an older sequence than their totals.
      // Track only that projection's list sequence until a complete tick wins.
      const projected = this.detailSeq != null || previous.detailsOmitted;
      const supply = projected && !snap.detailsOmitted && seq >= (this.detailSeq || 0);
      const details = supply ? snap : previous;
      const merged = {
        ...snap, frameSeq: currentSeq,
        timestampMs: previous.timestampMs ?? snap.timestampMs,
        timeLabel: previous.timeLabel ?? snap.timeLabel,
        healthLevel: previous.healthLevel ?? snap.healthLevel,
        healthReason: previous.healthReason ?? snap.healthReason,
        cpu: cpuWithThermals(previous.cpu, snap.cpu),
        memory: memoryWithProcessStats(previous.memory, snap.memory),
        disk: projected || snap.detailsOmitted ? previous.disk : diskWithDetails(previous.disk, snap.disk),
        network: networkWithConnections(previous.network, snap.network),
        detailsOmitted: details.detailsOmitted === true
      };
      if (supply) {
        this.detailSeq = seq;
        merged.disk = { ...previous.disk, drives: snap.disk?.drives || [], physicalDisks: snap.disk?.physicalDisks };
        merged.network = { ...merged.network, adapters: snap.network?.adapters || [] };
      }
      if (snap.network?.perProcessNetStatus === 'active') this.projectRates(merged);
      return merged;
    }
  }

  window.CoreSpecLiveSamples = LiveSamples;
})();
