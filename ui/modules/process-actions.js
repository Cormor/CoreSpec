// A hold or a confirmation prevents a slip; it does not reserve the operation.
// Share only in-flight writes, never read permissions or results, across surfaces.
(function () {
  'use strict';

  window.CoreSpecProcessActions = function ({ keyOf, invoke, changed }) {
    const families = {
      'process.terminate': 'exit', 'process.terminateTree': 'exit', 'process.restartExplorer': 'exit',
      'process.suspend': 'suspension', 'process.resume': 'suspension', 'process.resumeAllLedger': 'suspension',
      'process.setEcoMode': 'eco', 'process.setPriorityBoost': 'boost', 'process.trimWorkingSet': 'trim'
    };
    const active = new Map();
    const id = (cmd, item) => keyOf(item) + '/' + families[cmd];
    const pending = (cmd, item) => active.get(id(cmd, item));

    async function run(cmd, owners, send) {
      if (!families[cmd]) return send();
      const ids = owners.map(item => id(cmd, item));
      if (ids.some(key => active.has(key))) {
        return { ok: false, errorCode: 'IN_PROGRESS', message: '正在等待同一进程的操作结果，请勿重复提交。' };
      }
      for (const key of ids) active.set(key, cmd);
      try {
        changed();
        const result = await send();
        // An expired request is not a rejection from the OS or permission to
        // replay the operation. Only the user can request another attempt.
        return result.errorCode === 'TIMEOUT' ? {
          ...result, message: '等待超时，结果尚未确认。请先核对该进程的状态。'
        } : result;
      } finally {
        for (const key of ids) active.delete(key);
        changed();
      }
    }

    return {
      pending,
      terminating: cmd => families[cmd] === 'exit',
      submit(cmd, payload, owners = [payload]) {
        return run(cmd, owners, () => invoke(cmd, payload));
      },
      run
    };
  };
})();
