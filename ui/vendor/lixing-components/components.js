/* Generated from definitions.json sha256=362650f513c05f093ef086a0e8564c2fca5971dd909cb7a24606d4892250c7cd and src/web/runtime.js */
(() => {
const componentVersion = "0.1.6";
const componentDigest = "362650f513c05f093ef086a0e8564c2fca5971dd909cb7a24606d4892250c7cd";
const componentDefinitions = {"schema":1,"designVersion":"3.0.0","focus":{"width":3,"offset":3,"role":"focus","selectedRole":"focusOnSelection"},"components":{"C02":{"parts":["icon","label"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.4","paddingBlock":"space.2","gap":"space.2","icon":"icon.default","persistentEdge":3,"underlineOffsetEm":0.16,"pressedInset":1},"states":{"default":{"fill":"surface","text":"text","edge":"borderControl","hover":"controlHover","pressed":"controlPressed","focus":"focus"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"activate":["Enter","Space"]},"effect":"invokeOnce","toggleEffect":"requestOppositeOnce","statePriority":["disabled","pressed","hover","default"],"focusIndependent":true},"variants":{"primary":{"fill":"accentFill","text":"onAccentFill","edge":"accentEdge","hover":"primaryHover","pressed":"primaryPressed","focus":"onAccentFill"},"quiet":{"fill":"transparent","text":"text","edge":"transparent","hover":"controlHover","pressed":"controlPressed","focus":"focus"},"danger":{"fill":"surface","text":"danger","edge":"danger","hover":"controlHover","pressed":"controlPressed","pointerFill":"danger","pointerText":"onDanger","focus":"focus"},"selected":{"fill":"selection","text":"onSelection","edge":"accentEdge","hover":"selectionHover","pressed":"selectionPressed","focus":"focusOnSelection"}}},"C03":{"parts":["indicator","label","content"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.2","indicator":"icon.min"},"states":{"default":{"fill":"surface","text":"text","edge":"borderControl","hover":"controlHover","pressed":"controlPressed","focus":"focus"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"activate":["Enter","Space"]},"effect":"toggleExpanded","focusOnClose":"trigger"}},"C05":{"parts":["label","input","hint","error"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.2"},"states":{"default":{"fill":"surface","text":"text","edge":"borderControl","hover":"controlHover","pressed":"controlPressed","focus":"focus"},"invalid":{"edge":"danger"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"effect":"editText","preserveDraft":true}},"C07":{"parts":["label","track","thumb","value"],"geometry":{"height":"target.default","track":"space.1","thumb":"icon.default","thumbBorder":2,"compactHeight":32,"touchHeight":"target.comfortable"},"states":{"default":{"track":"borderControl","thumb":"surfaceRaised","thumbEdge":"accentEdge"},"hover":{"thumb":"controlHover"},"pressed":{"thumb":"controlPressed"},"disabled":{"track":"disabledEdge","thumb":"disabledFill"}},"interaction":{"keys":{"step":["ArrowLeft","ArrowRight","ArrowUp","ArrowDown"],"boundary":["Home","End"]},"effect":"updateValueDirectly"}},"C08":{"parts":["edge","icon","message","action"],"geometry":{"radius":"radius.md","border":1,"toneEdge":3,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.2"},"states":{"info":{"edge":"info"},"success":{"edge":"success"},"warning":{"edge":"warning"},"danger":{"edge":"danger"},"default":{"fill":"surface","text":"text","border":"border"}}},"C09":{"parts":["currentMark","icon","label"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.1","contentGap":"space.2","marker":3,"icon":"icon.default"},"states":{"default":{"fill":"transparent","text":"text","edge":"transparent","hover":"controlHover","pressed":"controlPressed","focus":"focus"},"current":{"fill":"selection","text":"onSelection","edge":"transparent","hover":"selectionHover","pressed":"selectionPressed","focus":"focusOnSelection","marker":"onSelection"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge","marker":"disabledText"}},"interaction":{"keys":{"activate":["Enter","Space"]},"effect":"navigate","currentSeparateFromFocus":true}},"C10":{"parts":["title","content","actions"],"geometry":{"radius":"radius.lg","border":1,"padding":"space.4"},"states":{"default":{"fill":"surface","text":"text","edge":"border"},"raised":{"fill":"surfaceRaised","text":"text","edge":"border"}}},"C12":{"parts":["trigger","value","indicator","popup","option","optionLabel","selectedMark"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.2","indicator":"icon.min","popupPadding":"space.2","popupRadius":"radius.lg","visibleRows":6,"anchorGap":"space.1","workMargin":"space.4","innerFocus":2},"states":{"default":{"fill":"surface","text":"text","edge":"borderControl","hover":"controlHover","pressed":"controlPressed","focus":"focus"},"popup":{"fill":"surfaceRaised","edge":"border"},"option":{"fill":"transparent","text":"text","edge":"transparent","hover":"controlHover","pressed":"controlPressed"},"selected":{"fill":"selection","text":"onSelection","edge":"accentEdge","hover":"selectionHover","pressed":"selectionPressed","focus":"focusOnSelection"},"active":{"edge":"focus","fill":"surface"},"selectedActive":{"edge":"focusOnSelection"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"activate":["Enter","Space"],"open":["ArrowDown","ArrowUp","F4"],"move":["ArrowDown","ArrowUp"],"boundary":["Home","End"],"page":["PageUp","PageDown"],"cancel":["Escape"],"leave":["Tab"]},"prefixMilliseconds":500,"cancelKeepsValue":true,"selectionSeparateFromActivity":true,"skipDisabled":true,"commit":"activeOptionOnce","focusOnCancel":"trigger","focusOnTab":"continueTraversal","triggerPointerEffect":"toggleOnRelease","outsidePressEffect":"dismissAndPassThrough"}},"C17":{"parts":["trigger","menu","item","separator"],"geometry":{"height":"target.default","paddingInline":"space.3","panelPadding":"space.2","panelRadius":"radius.lg"},"states":{"default":{"fill":"surface","text":"text","edge":"border"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"move":["ArrowUp","ArrowDown"],"activate":["Enter","Space"],"cancel":["Escape"],"submenus":["ArrowLeft","ArrowRight"]},"focusOnCancel":"trigger","nativeMenu":true}},"C18":{"parts":["mark","label"],"geometry":{"height":"target.default","marker":18,"markerRadius":"radius.sm","gap":"space.2"},"states":{"default":{"fill":"surface","edge":"borderControl","text":"text"},"selected":{"fill":"choiceFill","edge":"accentEdge","mark":"onChoiceFill"},"mixed":{"fill":"choiceFill","edge":"accentEdge","mark":"onChoiceFill"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"toggle":["Space"]},"effect":"toggleChecked"}},"C19":{"parts":["label","track","knob"],"geometry":{"height":"target.default","trackWidthEm":2.25,"trackHeightEm":1.25,"knobEm":0.75,"border":1,"radius":"radius.pill"},"states":{"default":{"edge":"borderControl","knob":"text"},"on":{"edge":"accentEdge","fill":"choiceFill","knob":"onChoiceFill"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"toggle":["Enter","Space"]},"effect":"toggleChecked","appliesImmediately":true}},"C20":{"parts":["mark","label"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.2","mark":18,"dot":10,"focusOffset":2},"states":{"default":{"fill":"transparent","text":"text","edge":"borderControl","hover":"controlHover","pressed":"controlPressed","focus":"focus","markFill":"surface","markEdge":"borderControl"},"selected":{"fill":"selection","text":"onSelection","edge":"accentEdge","hover":"selectionHover","pressed":"selectionPressed","focus":"focusOnSelection","markFill":"surface","markEdge":"accentEdge","dotFill":"choiceFill","dotEdge":"onChoiceFill"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge","markFill":"disabledFill","markEdge":"disabledEdge","dotFill":"disabledText","dotEdge":"disabledText"}},"interaction":{"keys":{"move":["ArrowLeft","ArrowRight","ArrowUp","ArrowDown"],"activate":["Enter","Space"]},"effect":"selectValue"}},"C21":{"parts":["label","editor","suggestionTrigger","hint","error","popup"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.2","triggerWidth":"target.default"},"states":{"default":{"fill":"surface","text":"text","edge":"borderControl","hover":"controlHover","pressed":"controlPressed","focus":"focus"},"invalid":{"edge":"danger"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"open":["F4","ArrowDown","ArrowUp"],"commit":["Enter"],"restore":["Escape"]},"popup":"C12","preserveDraftUntilCommit":true}},"C25":{"parts":["tab","label","selectedMark","panel"],"geometry":{"height":"target.default","radius":"radius.md","border":1,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.1","selectedEdge":3,"panelGap":"space.3"},"states":{"default":{"fill":"transparent","text":"text"},"selected":{"edge":"accentEdge","text":"text"},"disabled":{"fill":"disabledFill","text":"disabledText","edge":"disabledEdge"}},"interaction":{"keys":{"move":["ArrowLeft","ArrowRight","ArrowUp","ArrowDown"],"boundary":["Home","End"],"activate":["Enter","Space"]},"effect":"selectPanel","focusIndependent":true}},"C31":{"parts":["status","message","dismiss"],"geometry":{"radius":"radius.md","border":1,"toneEdge":3,"paddingInline":"space.3","paddingBlock":"space.2","gap":"space.2"},"states":{"info":{"edge":"info"},"success":{"edge":"success"},"warning":{"edge":"warning"},"danger":{"edge":"danger"},"default":{"fill":"surface","text":"text","border":"border"}},"interaction":{"effect":"announceResult","persistentWhenActionRequired":true,"nativeTransientMessage":true}},"C32":{"parts":["label","track","fill"],"geometry":{"height":"space.2","border":1,"radius":"radius.pill"},"states":{"default":{"track":"dataTrack","fill":"progressFill","edge":"borderControl"}},"interaction":{"effect":"displayTaskProgress","indeterminateWhenTotalUnknown":true}},"C34":{"parts":["heading","row","cell"],"geometry":{"paddingInline":"space.3","paddingBlock":"space.2","divider":1,"hoverEdge":1,"pressedEdge":2,"focusInset":3,"markerInset":7,"marker":3,"markerGap":"space.2"},"states":{"default":{"fill":"surface","text":"text","divider":"border","hover":"controlHover","pressed":"controlPressed","interactionEdge":"borderControl","focus":"focus","pressedFocus":"accentEdge"},"heading":{"fill":"surfaceRaised","text":"text"},"selected":{"fill":"selection","text":"onSelection","edge":"accentEdge","hover":"selectionHover","pressed":"selectionPressed","focus":"focusOnSelection","interactionEdge":"onSelection","marker":"onSelection","pressedFocus":"focusOnSelection"}},"interaction":{"effect":"compareRows","numericAlignment":"end"}},"C38":{"parts":["label","track","fill","value"],"geometry":{"heightEm":1,"border":1,"radius":"radius.pill"},"states":{"default":{"track":"dataTrack","fill":"meterFill","edge":"borderControl"},"warning":{"fill":"warning"},"danger":{"fill":"danger"}},"interaction":{"effect":"displayMeasuredValue","missingDistinctFromZero":true}}}};
// Host adapter for the generated shared component contract.
(() => {
  "use strict";
  const documents = new WeakMap();
  const contract = componentDefinitions.components.C12;
  const rules = contract.interaction;
  function part(name, node) {
    if (!contract.parts.includes(name)) throw new Error(`Unmapped C12 part: ${name}`);
    node.dataset.lxPart = name;
    return node;
  }

  const keyFor = (event) => event.key === " " ? "Space" : event.key;
  const chevron = '<svg class="lx-icon lx-chevron" viewBox="0 0 16 16" aria-hidden="true"><path d="m4 6 4 4 4-4"/></svg>';
  const mark = '<svg class="lx-icon" viewBox="0 0 16 16" aria-hidden="true"><path d="m3 8 3 3 7-7"/></svg>';

  function documentState(doc) {
    let state = documents.get(doc);
    if (state) return state;
    const view = doc.defaultView;
    const items = new Set();
    const outside = event => {
      for (const item of items) {
        if (item.opened && !item.el.contains(event.target) && !item.list.contains(event.target)) item.close(false);
      }
    };
    const position = () => {
      for (const item of items) if (item.opened) item.position();
    };
    doc.addEventListener("pointerdown", outside);
    view.addEventListener("resize", position);
    view.addEventListener("scroll", position, true);
    state = {
      items,
      next: 0,
      destroy() {
        doc.removeEventListener("pointerdown", outside);
        view.removeEventListener("resize", position);
        view.removeEventListener("scroll", position, true);
        documents.delete(doc);
      },
    };
    documents.set(doc, state);
    return state;
  }

  function cssMetric(style, key) {
    return Number.parseFloat(style.getPropertyValue(`--lx-c12-g-${key}`));
  }

  class Select {
    constructor(container, {label, options = [], value, onChange}) {
      this.el = container;
      this.doc = container.ownerDocument;
      this.view = this.doc.defaultView;
      this.state = documentState(this.doc);
      this.id = `lx-choice-${++this.state.next}`;
      this.onChange = onChange;
      this.active = -1;
      this.opened = false;
      this.composing = false;
      this.prefix = "";
      this.prefixAt = 0;

      this.button = part("trigger", this.doc.createElement("button"));
      this.button.type = "button";
      this.button.className = "lx-combobox";
      this.button.dataset.lxComponent = "C12";
      this.button.setAttribute("role", "combobox");
      this.button.setAttribute("aria-label", label);
      this.button.setAttribute("aria-haspopup", "listbox");
      this.button.setAttribute("aria-expanded", "false");
      this.button.setAttribute("aria-controls", this.id);
      this.button.innerHTML = '<span class="lx-combobox__value"></span>' + chevron;
      this.valueNode = part("value", this.button.firstElementChild);
      part("indicator", this.button.lastElementChild);

      this.list = part("popup", this.doc.createElement("div"));
      this.list.id = this.id;
      this.list.className = "lx-listbox";
      this.list.setAttribute("role", "listbox");
      this.list.setAttribute("aria-label", label);
      this.list.hidden = true;
      this.doc.body.append(this.list);
      this.el.replaceChildren(this.button);

      this.button.onclick = () => this.opened ? this.close() : this.open();
      this.button.onkeydown = event => this.key(event);
      this.button.oncompositionstart = () => {
        this.composing = true;
        this.prefix = "";
      };
      this.button.oncompositionend = event => {
        this.composing = false;
        if (event.data) this.typePrefix(event.data);
      };
      this.list.onpointerdown = event => event.preventDefault();
      this.list.onclick = event => {
        const index = this.rowIndex(event);
        if (index !== -1) this.choose(index);
      };
      this.list.onpointermove = event => {
        const index = this.rowIndex(event);
        if (index !== -1 && !this.options[index].disabled && index !== this.active) {
          this.active = index;
          this.renderActivity();
        }
      };
      this.state.items.add(this);
      this.update(options, value);
    }

    rowIndex(event) {
      const row = event.target.closest("[data-index]");
      return row && this.list.contains(row) ? Number(row.dataset.index) : -1;
    }

    update(options = this.options, value = this.value) {
      const activeValue = this.options?.[this.active]?.value;
      const previous = this.options?.find(option => option.value === this.value);
      const current = options.find(option => option.value === value);
      const label = current?.label ?? (value === this.value ? previous?.label ?? this.currentLabel : undefined);
      this.options = options;
      this.value = value;
      this.currentLabel = label;
      this.valueNode.textContent = label ?? "请选择";
      this.button.title = label ?? "";
      this.list.replaceChildren(...options.map((option, index) => this.optionRow(option, index)));
      if (this.opened) {
        const enabled = this.available();
        if (!enabled.length || this.button.disabled) {
          this.close(false);
          return;
        }
        const previousIndex = options.findIndex(option => option.value === activeValue && !option.disabled);
        this.active = previousIndex !== -1 ? previousIndex : this.initialIndex(enabled);
        this.position();
        this.renderActivity();
      }
    }

    optionRow(option, index) {
      const row = part("option", this.doc.createElement("div"));
      row.id = `${this.id}-${index}`;
      row.className = "lx-option";
      row.dataset.index = index;
      row.setAttribute("role", "option");
      row.setAttribute("aria-selected", String(option.value === this.value));
      row.setAttribute("aria-disabled", String(Boolean(option.disabled)));
      const text = part("optionLabel", this.doc.createElement("span"));
      text.className = "lx-option__label";
      text.textContent = option.label;
      const selection = part("selectedMark", this.doc.createElement("span"));
      selection.className = "lx-option__mark";
      selection.setAttribute("aria-hidden", "true");
      selection.innerHTML = mark;
      const children = {optionLabel: text, selectedMark: selection};
      row.append(...contract.parts.filter(name => name in children).map(name => children[name]));
      return row;
    }

    position() {
      const anchor = this.button.getBoundingClientRect();
      const style = this.view.getComputedStyle(this.button);
      const margin = cssMetric(style, "work-margin");
      const gap = cssMetric(style, "anchor-gap");
      const rowHeight = Number.parseFloat(style.getPropertyValue("--lx-control-height"));
      const padding = cssMetric(style, "popup-padding");
      const availableWidth = Math.max(1, this.view.innerWidth - 2 * margin);
      const width = Math.min(Math.max(anchor.width, 240), availableWidth);
      const below = Math.max(0, this.view.innerHeight - anchor.bottom - margin - gap);
      const above = Math.max(0, anchor.top - margin - gap);
      const desired = Math.min(this.options.length, contract.geometry.visibleRows) * rowHeight + 2 * padding + 2;
      const upward = below < desired && above > below;
      const height = Math.max(1, Math.min(desired, upward ? above : below));
      const scope = this.button.closest("[data-theme],[data-palette],[data-a11y]");
      for (const [axis, fallback] of Object.entries({theme:"dark",palette:"gold",a11y:"standard"})) {
        this.list.dataset[axis] = scope?.dataset[axis] ?? fallback;
      }
      const density = this.button.closest("[data-density]");
      if (density) this.list.dataset.density = density.dataset.density;
      else delete this.list.dataset.density;
      this.list.style.font = style.font;
      this.list.style.setProperty("--lx-control-height", `${rowHeight}px`);
      this.list.style.setProperty("--lx-listbox-width", `${width}px`);
      this.list.style.setProperty("--lx-listbox-space", `${height}px`);
      this.list.style.left = `${Math.max(margin, Math.min(anchor.left, this.view.innerWidth-width-margin))}px`;
      this.list.style.top = `${upward ? Math.max(margin, anchor.top-height-gap) : anchor.bottom+gap}px`;
    }

    available() {
      return this.options.flatMap((option, index) => option.disabled ? [] : [index]);
    }

    initialIndex(enabled, preferLast = false) {
      const selected = this.options.findIndex(option => option.value === this.value && !option.disabled);
      return selected !== -1 ? selected : preferLast ? enabled.at(-1) : enabled[0];
    }

    open(preferLast = false) {
      const enabled = this.available();
      if (this.button.disabled || !enabled.length) return;
      for (const item of this.state.items) if (item !== this && item.opened) item.close(false);
      this.opened = true;
      this.active = this.initialIndex(enabled, preferLast);
      this.list.hidden = false;
      this.button.setAttribute("aria-expanded", "true");
      this.position();
      this.renderActivity();
    }

    close(restoreFocus = true) {
      if (!this.opened) return;
      this.opened = false;
      this.prefix = "";
      this.prefixAt = 0;
      this.active = -1;
      this.list.hidden = true;
      this.button.setAttribute("aria-expanded", "false");
      this.button.removeAttribute("aria-activedescendant");
      for (const row of this.list.children) row.removeAttribute("data-active");
      if (restoreFocus) this.button.focus();
    }

    renderActivity() {
      for (const row of this.list.children) row.dataset.active = String(Number(row.dataset.index) === this.active);
      const row = this.list.children[this.active];
      if (row) {
        this.button.setAttribute("aria-activedescendant", row.id);
        row.scrollIntoView({block: "nearest"});
      }
    }

    choose(index) {
      const option = this.options[index];
      if (!this.opened || !option || option.disabled || this.button.disabled) return;
      this.close();
      this.update(this.options, option.value);
      this.onChange?.(option.value);
    }

    typePrefix(text) {
      const now = this.view.performance.now();
      const prefix = (now - this.prefixAt <= rules.prefixMilliseconds ? this.prefix : "") + text.toLocaleLowerCase();
      if (!this.opened) this.open();
      if (!this.opened) return;
      this.prefix = prefix;
      this.prefixAt = now;
      const index = this.options.findIndex(option => !option.disabled && option.label.trimStart().toLocaleLowerCase().startsWith(prefix));
      if (index !== -1) {
        this.active = index;
        this.renderActivity();
      }
    }

    key(event) {
      if (event.isComposing || this.composing || event.keyCode === 229) return;
      const key = keyFor(event);
      const keys = rules.keys;
      if (keys.leave.includes(key)) {
        this.close(false);
        return;
      }
      const operation = Object.keys(keys).find(name => keys[name].includes(key));
      if (operation === "cancel" && !this.opened) return;
      if (!operation && (event.ctrlKey || event.metaKey || event.altKey || [...key].length !== 1)) return;
      event.preventDefault();
      event.stopPropagation();
      if (operation === "cancel") this.close(rules.focusOnCancel === "trigger");
      else if (operation === "activate") this.opened ? this.choose(this.active) : this.open();
      else if (operation === "boundary" || operation === "move" || operation === "open" || operation === "page") {
        if (!this.opened) {
          this.open(key === "ArrowUp" || key === "End");
          if (!this.opened || keys.open.includes(key)) return;
        }
        if (key === "F4") { this.close(); return; }
        const enabled = this.available();
        const old = enabled.indexOf(this.active);
        const step = key === "ArrowUp" || key === "PageUp" ? -1 : 1;
        const delta = operation === "page" ? step * contract.geometry.visibleRows : step;
        this.active = operation === "boundary" ? (key === "Home" ? enabled[0] : enabled.at(-1))
          : enabled[Math.min(enabled.length - 1, Math.max(0, old + delta))];
        this.renderActivity();
      } else this.typePrefix(key);
    }

    destroy() {
      this.close(false);
      this.button.remove();
      this.list.remove();
      this.state.items.delete(this);
      if (!this.state.items.size) this.state.destroy();
    }
  }

  function disclosure(button, content) {
    button.classList.add("lx-disclosure");
    button.dataset.lxComponent = "C03";
    button.setAttribute("aria-expanded", String(!content.hidden));
    button.setAttribute("aria-controls", content.id);
    const toggle = () => {
      if (componentDefinitions.components.C03.interaction.focusOnClose === "trigger" &&
          !content.hidden && content.contains(content.ownerDocument.activeElement)) button.focus();
      content.hidden = !content.hidden;
      button.setAttribute("aria-expanded", String(!content.hidden));
    };
    button.addEventListener("click", toggle);
    return () => button.removeEventListener("click", toggle);
  }

  function closePopups(doc = globalThis.document) {
    for (const item of documents.get(doc)?.items ?? []) item.close(false);
  }

  globalThis.LixingComponents = Object.freeze({
    version: componentVersion, definitionDigest: componentDigest, Select, disclosure, closePopups,
  });
})();
})();
