/* C29 owns modal focus, backdrop, Esc and motion. Only the request ID and
 * the user's decision cross the bridge; the descriptions stay on this page. */
(function () {
  'use strict';

  const elevate = ['切换到管理员权限后，新的主控台不会保留这些修改。', '舍弃并切换'];
  const reasons = {
    timed: [seconds => `收起后 ${seconds} 秒内未重新打开主控台，这些修改会丢失。`, '仍然收起'],
    release: ['收起到托盘会立即释放界面，这些修改会丢失。', '舍弃并收起'],
    rebuild: ['加速设置已变，本次收起将立即释放界面并丢失修改。', '舍弃并收起'],
    exit: ['关闭主窗口将退出核鉴，这些修改会丢失。', '舍弃并退出'],
    trayExit: ['退出核鉴后，这些修改会丢失。', '舍弃并退出'],
    trayElevate: elevate,
    cache: ['主窗口将关闭并清理 WebView2 缓存。这些修改会丢失，已保存的设置不受影响。', '舍弃并清理'],
    update: ['应用更新会重启核鉴，这些修改会丢失。', '舍弃并更新'],
    elevate
  };

  function create({ describe, reply, prepare }) {
    const panel = document.getElementById('draftDialog');
    const minimize = document.getElementById('draftMinimize');
    const proceed = document.getElementById('draftProceed');
    let current = null;

    const dialog = new window.LixingComponents.Dialog(panel, {
      initialFocus: document.getElementById('draftContinue'),
      onClose() {
        const request = current;
        current = null;
        if (!request) return; // The host already withdrew this request.
        if (request.callback) {
          if (request.choice === 'proceed') request.callback();
        } else reply(request.id, request.choice);
      }
    });
    panel.addEventListener('keydown', event => {
      event.stopPropagation();
      if ((event.ctrlKey || event.metaKey) && ['k','f'].includes(event.key.toLowerCase())) event.preventDefault();
    });
    function choose(choice) {
      if (!current || !dialog.opened) return;
      current.choice = choice;
      dialog.close();
    }
    minimize.addEventListener('click', () => { if (!minimize.hidden) choose('minimize'); });
    proceed.addEventListener('click', () => choose('proceed'));

    function cancel(id) {
      if (!current || (id != null && id !== current.id)) return;
      current = null;
      dialog.close();
    }

    function begin(request) {
      const {id, reason, seconds, callback} = request;
      if (current || !Array.isArray(reasons[reason]) || (reason === 'timed' && !(seconds > 0))) {
        if (!callback && current?.id !== id) reply(id, 'cancel');
        return;
      }
      const kinds = describe();
      if (!kinds.length) return callback ? callback() : reply(id, 'proceed');

      const [effect, action] = reasons[reason];
      document.getElementById('draftKinds').textContent = kinds.join('、');
      document.getElementById('draftEffect').textContent = reason === 'timed' ? effect(seconds) : effect;
      minimize.hidden = !['timed', 'release', 'rebuild', 'exit'].includes(reason);
      proceed.textContent = action;
      current = request;
      current.choice = 'cancel';
      dialog.open(prepare());
      if (!callback && current === request) {
        // Only an explicit rejection retires this dialog. The host may have
        // accepted 'prompt' even if its acknowledgement timed out.
        reply(id, 'prompt').then(result => {
          if (current === request && result?.errorCode === 'STALE_CLOSE') cancel(id);
        });
      }
    }

    return {
      request: ({id, reason, seconds}) => begin({id, reason, seconds}),
      confirm: (reason, callback) => begin({reason, callback}),
      cancel,
      get opened() { return dialog.opened; }
    };
  }

  window.CoreSpecDraftGuard = { create };
})();
