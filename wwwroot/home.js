'use strict';

function setupHomePins() {
  const get = id => document.getElementById(id);
  const defaults = ['volume-down', 'volume-up', 'screen-off', 'latest-note'];
  const storageKey = 'pc-remote-home-pins';
  const limit = 10;
  const grid = get('pin-list');
  const editor = get('pin-editor');
  const order = get('pin-order');
  const choice = get('pin-choice');
  const add = get('pin-add-form').querySelector('button');
  const tiles = new Map();
  const options = new Map([
    ['volume-down', { label: 'Volume down', target: document.querySelector('[data-volume="down"]') }],
    ['volume-up', { label: 'Volume up', target: document.querySelector('[data-volume="up"]') }],
    ['volume-mute', { label: 'Mute or unmute PC', target: document.querySelector('[data-volume="mute"]') }],
    ['screen-off', { label: 'Screen off', target: get('screen-off') }],
    ['screen-on', { label: 'Screen on', target: get('screen-on') }],
    ['microphone', { label: 'Mute or unmute microphone', target: get('mute-microphone') }],
    ['latest-note', { label: 'Latest note' }]
  ]);
  let saved = [...defaults];
  let draft = [];
  let latestNote;
  let nextNoteRead = 0;
  let noteReading = false;
  let online = false;
  let signature = '';

  try {
    const stored = JSON.parse(localStorage.getItem(storageKey));
    if (Array.isArray(stored)) saved = [...new Set(stored.filter(id => typeof id === 'string' && id.length <= 80))].slice(0, limit);
  } catch {}

  function button(label, handler) {
    const control = document.createElement('button');
    control.type = 'button';
    control.textContent = label;
    control.addEventListener('click', handler);
    return control;
  }

  function update(optionsFromPc, connected) {
    online = connected;
    if (!online) {
      latestNote = undefined;
      nextNoteRead = 0;
    }
    for (const key of options.keys()) {
      if (key.startsWith('command:') || key.startsWith('routine:')) options.delete(key);
    }
    for (const [id, target] of optionsFromPc) options.set(id, { label: target.textContent, target });
    render();
    readNote();
  }

  function render() {
    const next = JSON.stringify(saved.map(id => [id, options.get(id)?.label]));
    if (next !== signature) {
      signature = next;
      tiles.clear();
      grid.replaceChildren(...saved.map(id => {
        const entry = options.get(id);
        if (id === 'latest-note') {
          const link = document.createElement('a');
          const label = document.createElement('strong');
          label.textContent = 'Latest note';
          const detail = document.createElement('span');
          link.append(label, detail);
          tiles.set(id, link);
          return link;
        }
        const control = button(entry?.label || 'Unavailable shortcut', () => options.get(id)?.target?.click());
        tiles.set(id, control);
        return control;
      }));
    }
    get('pins-empty').hidden = saved.length > 0;
    for (const [id, control] of tiles) {
      if (id === 'latest-note') {
        control.href = appHref('/personal/', latestNote ? { note: latestNote.id } : undefined);
        const label = latestNote?.title || 'Open notes';
        if (control.lastElementChild.textContent !== label) control.lastElementChild.textContent = label;
        continue;
      }
      const target = options.get(id)?.target;
      control.disabled = !online || !target || target.disabled;
      const label = id === 'volume-mute' && target ? `${target.textContent} PC` :
        (id === 'microphone' && target ? target.textContent : options.get(id)?.label || 'Unavailable shortcut');
      if (control.textContent !== label) control.textContent = label;
    }
  }

  async function readNote() {
    if (!online || !saved.includes('latest-note') || document.hidden || noteReading || Date.now() < nextNoteRead) return;
    nextNoteRead = Date.now() + 15000;
    noteReading = true;
    try {
      const notes = await api(pcView ? 'portal/extra/personal/notes' : 'extra/personal/notes');
      if (online) latestNote = notes.items[0];
    } catch (error) {
      if (error.status === 401 || !online) latestNote = undefined;
    } finally {
      noteReading = false;
      render();
    }
  }

  function editOrder(focusAt, focusAction) {
    order.replaceChildren(...draft.map((id, index) => {
      const row = document.createElement('li');
      const label = document.createElement('span');
      label.textContent = options.get(id)?.label || 'Unavailable shortcut';
      const tools = document.createElement('div');
      for (const [action, glyph, offset] of [['Move up', '↑', -1], ['Move down', '↓', 1], ['Remove', '×', 0]]) {
        const target = index + offset;
        const control = button(glyph, () => {
          if (offset) [draft[index], draft[target]] = [draft[target], draft[index]];
          else draft.splice(index, 1);
          editOrder(offset ? target : Math.min(index, draft.length - 1), action);
        });
        control.dataset.operation = action;
        control.setAttribute('aria-label', `${action} ${label.textContent}`);
        control.disabled = target < 0 || target >= draft.length;
        tools.append(control);
      }
      row.append(label, tools);
      return row;
    }));
    const available = [...options].filter(([id]) => !draft.includes(id));
    const current = choice.value;
    choice.replaceChildren(...available.map(([id, entry]) => new Option(entry.label, id)));
    if (available.some(([id]) => id === current)) choice.value = current;
    choice.disabled = add.disabled = draft.length >= limit || available.length === 0;
    get('pin-editor-note').textContent = draft.length >= limit ? 'You can pin up to 10 shortcuts.' : '';
    if (focusAction) {
      const controls = [...(order.children[focusAt]?.querySelectorAll('button') || [])];
      const focus = controls.find(control => control.dataset.operation === focusAction && !control.disabled) ||
        controls.find(control => !control.disabled);
      (focus || choice).focus();
    }
  }

  get('edit-pins').addEventListener('click', () => {
    draft = [...saved];
    editOrder();
    editor.returnValue = 'cancel';
    editor.showModal();
  });
  get('pin-add-form').addEventListener('submit', event => {
    event.preventDefault();
    if (add.disabled || !choice.value) return;
    draft.push(choice.value);
    editOrder(draft.length - 1, 'Remove');
  });
  get('reset-pins').addEventListener('click', () => {
    draft = [...defaults];
    editOrder();
  });
  editor.addEventListener('close', () => {
    if (editor.returnValue !== 'save') return;
    saved = [...draft];
    try { localStorage.setItem(storageKey, JSON.stringify(saved)); }
    catch { get('notice').textContent = 'This browser could only save shortcuts for the current page.'; }
    render();
    readNote();
  });

  return { update };
}
