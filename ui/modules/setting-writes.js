/* The host normalizes scalar preferences. Resolve each edited key separately:
 * a late theme reply cannot revoke a newer choice or undo a tray style edit.
 * Table layouts and workspace patches have their own merge semantics. */
(function () {
  'use strict';

  class SettingWrites {
    constructor(settings) {
      this.fields = new Map();
      this.serial = 0;
      this.accept(settings);
    }

    accept(settings) {
      for (const [key, value] of Object.entries(settings)) {
        if (value === undefined || typeof value === 'object') continue;
        this.fields.set(key, { value, saved: this.serial, last: this.serial, pending: new Map() });
      }
    }

    busy(key) {
      return this.fields.get(key)?.pending.size > 0;
    }

    begin(patch) {
      const id = ++this.serial;
      const keys = Object.keys(patch);
      for (const key of keys) {
        const field = this.fields.get(key);
        if (!field) continue;
        field.pending.set(id, patch[key]);
        field.last = id;
      }
      return reply => {
        const effective = {};
        let current = false;
        for (const key of keys) {
          const field = this.fields.get(key);
          if (!field?.pending.delete(id)) continue;
          if (reply.ok && id > field.saved) {
            field.saved = id;
            field.value = reply.data?.[key] ?? patch[key];
            for (const earlier of field.pending.keys()) {
              if (earlier < id) field.pending.delete(earlier);
            }
          }
          if (id === field.last) current = true;
          let value = field.value;
          for (const preview of field.pending.values()) value = preview;
          effective[key] = value;
        }
        return { effective, current };
      };
    }
  }
  window.CoreSpecSettingWrites = SettingWrites;
})();
