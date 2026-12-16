/* ==========================================================================
   核鉴 CoreSpec — Zero-Port WebView2 Secure Message Bridge
   Protocol: { reqId, cmd, payload } -> { type: "reply", reqId, ok, errorCode, win32Error, message, data }
   ========================================================================== */
(function (root) {
  'use strict';

  const pending = new Map();
  const listeners = new Map();
  let seq = 1;

  function hasHost() {
    return Boolean(root.chrome && root.chrome.webview && typeof root.chrome.webview.postMessage === 'function');
  }

  function emit(type, payload) {
    const set = listeners.get(type);
    if (!set) return;
    for (const fn of set) {
      try { fn(payload); } catch (_) {}
    }
  }

  if (hasHost()) {
    root.chrome.webview.addEventListener('message', (ev) => {
      const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
      if (!msg || typeof msg !== 'object') return;
      // A closed document, completed call or timed-out download no longer
      // owns the progress UI, even if its host transfer is still finishing.
      if (msg.type === 'update.progress' && pending.get(msg.reqId)?.cmd !== 'update.download') return;

      if (msg.type === 'reply' && msg.reqId && pending.has(msg.reqId)) {
        const entry = pending.get(msg.reqId);
        pending.delete(msg.reqId);
        clearTimeout(entry.timer);
        entry.resolve(msg);
        return;
      }

      if (msg.type) {
        emit(msg.type, msg);
      }
    });
  }

  function invoke(cmd, payload, timeoutMs = 15000) {
    if (!hasHost()) {
      return Promise.resolve({
        ok: false,
        errorCode: 'NO_HOST',
        win32Error: 0,
        message: '当前未连接到 CoreSpec 原生宿主。',
        data: null
      });
    }

    const reqId = `r_${seq++}_${Date.now()}`;
    return new Promise((resolve) => {
      const timer = setTimeout(() => {
        if (pending.has(reqId)) {
          pending.delete(reqId);
          resolve({
            ok: false,
            errorCode: 'TIMEOUT',
            win32Error: 0,
            message: `调用宿主指令 ${cmd} 超时（>${timeoutMs}ms）。`,
            data: null
          });
        }
      }, timeoutMs);

      pending.set(reqId, { cmd, resolve, timer });
      try {
        root.chrome.webview.postMessage({ reqId, cmd, payload: payload || {} });
      } catch (err) {
        clearTimeout(timer);
        pending.delete(reqId);
        resolve({
          ok: false,
          errorCode: 'POST_FAILED',
          win32Error: 0,
          message: String(err && err.message ? err.message : err),
          data: null
        });
      }
    });
  }

  function on(type, handler) {
    if (!listeners.has(type)) listeners.set(type, new Set());
    listeners.get(type).add(handler);
    return () => {
      const set = listeners.get(type);
      if (set) set.delete(handler);
    };
  }

  root.CoreSpecBridge = {
    hasHost,
    invoke,
    on
  };
})(window);
