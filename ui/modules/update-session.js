/* The host owns a transfer. A fresh page reconstructs the card from facts,
 * not from another document's callbacks, request ids or install decision. */
(function () {
  'use strict';

  function bytes(value) {
    if (!Number.isFinite(value) || value <= 0) return '0 B';
    if (value < 1024) return value + ' B';
    if (value < 1048576) return (value / 1024).toFixed(1) + ' KiB';
    return (value / 1048576).toFixed(1) + ' MiB';
  }

  function bind({ bridge, guard, toast, onLayoutChange }) {
    const el = id => document.getElementById(id);
    const check = el('btnCheckUpdate'), download = el('btnDownloadUpdate'), apply = el('btnApplyUpdate');
    const progress = el('aboutUpdateProgressWrap'), fill = el('aboutUpdateProgressFill');
    const label = el('aboutUpdateProgressText'), status = el('aboutUpdateStatus'), notice = el('aboutUpdateNotice');
    const history = el('aboutReleaseHistoryBody');
    let phase = 'idle', latest = null, revision = 0, ticket = 0, transfer = 0;
    const busy = () => ['checking','downloading','cancelling','applying','started'].includes(phase);
    const verifiedUpgrade = () => latest?.verified && latest.available;

    let previousEntries = [];
    function renderHistory(entries) {
      entries = entries || [];
      // Fresh transfer snapshots repeat the same signed notes. Preserve the
      // reader's selection and scroll position instead of rebuilding on each one.
      if (entries.length === previousEntries.length && entries.every((entry, i) =>
        entry.version === previousEntries[i].version && entry.notes === previousEntries[i].notes)) return;
      previousEntries = entries;
      history.textContent = '';
      el('aboutVerifiedReleases').hidden = !entries.length;
      el('aboutReleaseHistoryTitle').textContent = entries.length ? '本版说明与发布记录' : '本版说明';
      for (const entry of entries) {
        const row = document.createElement('div'), version = document.createElement('div');
        const notes = document.createElement('pre');
        row.className = 'about-release-history-item';
        version.className = 'about-release-history-ver mono';
        version.textContent = 'v' + entry.version;
        notes.className = 'about-release-history-notes';
        notes.textContent = entry.notes;
        row.append(version, notes);
        history.appendChild(row);
      }
    }

    function renderProgress(received = 0, total = 0, verified = false) {
      const pct = verified ? 100 : total > 0 ? Math.min(99, Math.floor(received / total * 100)) : 0;
      fill.style.transform = 'scaleX(' + pct / 100 + ')';
      progress.setAttribute('aria-valuenow', String(pct));
      if (verified) label.textContent = '100% (' + bytes(latest.assetSize) + ')';
      else if (total > 0 && received >= total) label.textContent = '正在校验更新包…';
      else label.textContent = pct + '%' + (total > 0 ? ' (' + bytes(received) + '/' + bytes(total) + ')' : '');
      progress.setAttribute('aria-valuetext', label.textContent);
    }

    function describe(error) {
      if (phase === 'checking') return '正在连接 GitHub 并校验签名清单…';
      if (phase === 'downloading') return '最小化或收起到托盘后继续下载，退出核鉴会中断。校验通过后不会自动安装。';
      if (phase === 'cancelling') return '正在取消下载…';
      if (phase === 'cancelled') return '已取消下载。需要时可重新下载。';
      if (phase === 'applying') return '正在重新验证更新包和安装目录…';
      if (phase === 'started') return '更新程序已启动，核鉴即将重启。';
      if (!latest) return '请重新检查更新。';
      const version = 'v' + latest.latestVersion;
      if (!latest.verified) return '发布信息未通过校验，已停用下载和安装。';
      if (phase === 'staged') return version + (error ? ' 已下载，尚未安装。' :
        ' 已下载，签名和 SHA-256 校验通过。准备好后，点击「安装并重启」。');
      if (latest.available) return '发现已验签的新版本 ' + version + '（' + latest.assetName + '，' + bytes(latest.assetSize) + '）。';
      if (latest.currentVersion !== latest.latestVersion)
        return '本机 v' + latest.currentVersion + ' 高于已验签的公开版 ' + version + '，无需更新，不提供降级。';
      return '当前 ' + version + ' 与最新公开版相同，发布清单已验签。';
    }

    function render(next, info, error, metrics = {}) {
      phase = next;
      if (latest !== info) {
        latest = info;
        renderHistory(latest?.verified ? latest.versionHistory : null);
      }
      const ready = verifiedUpgrade() && ['staged','applying','started'].includes(phase);
      const inProgress = phase === 'downloading' || phase === 'cancelling';
      // Only a host snapshot can authorize cancellation. A progress delta never
      // changes which transfer this button targets, even after a page rebuild.
      transfer = inProgress && Number.isSafeInteger(metrics.transfer) && metrics.transfer > 0 ? metrics.transfer : 0;
      check.disabled = apply.disabled = busy();
      download.hidden = !(verifiedUpgrade() && latest.canDownload && !ready);
      download.disabled = busy() && !(phase === 'downloading' && transfer);
      download.textContent = phase === 'cancelling' ? '正在取消…' :
        phase === 'downloading' ? (transfer ? '取消下载' : '下载中…') : '下载更新';
      apply.hidden = !ready;
      progress.hidden = !ready && !inProgress;
      if (!progress.hidden) renderProgress(metrics.received, metrics.total || latest?.assetSize, ready);
      status.textContent = describe(error);
      const problem = error || latest?.trustError || '';
      notice.hidden = !problem;
      notice.textContent = problem;
      notice.classList.toggle('is-warn', Boolean(problem) && (ready || !error));
      notice.classList.toggle('is-danger', Boolean(error) && !ready);
      // The controls and status above the disclosure can also wrap or shrink.
      // Measure once the whole card has changed, never on progress deltas.
      onLayoutChange?.();
    }

    function takeRevision(msg) {
      if (!Number.isSafeInteger(msg.revision) || msg.revision <= revision) return false;
      revision = msg.revision;
      return true;
    }

    bridge.on('update.session', msg => {
      if (msg.phase === 'downloading' && !('latest' in msg)) {
        if (phase === 'downloading' && takeRevision(msg)) renderProgress(msg.received, msg.total);
        return;
      }
      if (!takeRevision(msg)) return;
      ++ticket; // This state supersedes any reply still in the bridge queue.
      render(msg.phase, msg.latest || null, msg.error, msg);
    });
    bridge.on('update.progress', msg => {
      if (phase !== 'downloading' || (msg.revision != null && !takeRevision(msg))) return;
      renderProgress(msg.received, msg.total);
    });

    // Optimistic feedback while the command reaches the host. Normal session
    // events own the result. Still settle local errors and reply-only bridges.
    async function start(cmd, pending, timeout) {
      if (busy()) return;
      const id = ++ticket;
      render(pending, pending === 'checking' ? null : latest);
      const res = await bridge.invoke(cmd, {}, timeout);
      if (id !== ticket) return;
      if (!res.ok || (!res.data && pending !== 'applying')) {
        render(pending === 'applying' ? 'staged' : 'checked', latest, res.message || '操作未完成，请重试。');
      } else if (pending === 'checking') {
        render(res.data.canApply ? 'staged' : 'checked', res.data);
      } else render(pending === 'applying' ? 'started' : 'staged', latest);
    }

    async function cancelDownload() {
      const current = ticket;
      download.disabled = true;
      download.textContent = '正在取消…';
      status.textContent = '正在取消下载…';
      const res = await bridge.invoke('update.cancelDownload', { transfer });
      // Only the transfer can settle to cancelled or staged. A late response
      // must not flip the controls for an already completed or retried file.
      if (current !== ticket || res.ok) return;
      download.disabled = false;
      download.textContent = '取消下载';
      status.textContent = describe();
      toast(res.message || '未能取消，请重试。', 'warn');
    }

    check.addEventListener('click', () => start('update.check', 'checking', 35000));
    download.addEventListener('click', () => {
      if (phase === 'downloading' && transfer) return cancelDownload();
      if ((phase === 'checked' || phase === 'cancelled') && verifiedUpgrade() && latest.canDownload)
        start('update.download', 'downloading', 190000);
    });
    apply.addEventListener('click', () => {
      if (phase !== 'staged' || !verifiedUpgrade()) return;
      const confirmed = ticket;
      guard().confirm('update', () => {
        if (confirmed === ticket && phase === 'staged') start('update.apply', 'applying', 30000);
      });
    });
    el('btnOpenReleaseUrl').addEventListener('click', async () => {
      const url = latest?.releaseUrl || 'https://github.com/Cormor/CoreSpec/releases';
      const res = await bridge.invoke('update.openReleaseUrl', { url });
      if (!res.ok) toast(res.message || '打开 Release 页面失败', 'warn');
    });
  }

  window.CoreSpecUpdateSession = { bind };
})();
