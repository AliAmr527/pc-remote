'use strict';

const form = el('settings-form');
const note = el('settings-note');
const save = el('save-settings');
const reload = el('reload-settings');
const fields = form.elements;
const path = pcView ? 'portal/settings' : 'settings';
const defaults = {
  theme: 'undercity', motion: 'system', density: 'comfortable', textSize: 'standard',
  volumeStep: 5, seekSeconds: 10, pointerSpeed: 100, startView: 'controls',
  confirmDisplayOff: false, showTimeline: true, showRoutines: true
};
let current;
let pending = false;

function formValues() {
  return Object.fromEntries(Object.keys(defaults).map(name => {
    const input = fields.namedItem(name);
    return [name, typeof defaults[name] === 'boolean' ? input.checked : typeof defaults[name] === 'number' ? Number(input.value) : input.value];
  }));
}

function changed(values) { return current && Object.keys(defaults).some(name => values[name] !== current.preferences[name]); }

function update() {
  const values = formValues();
  const edited = changed(values);
  el('volume-step').value = `${values.volumeStep}%`;
  el('seek-seconds').value = `${values.seekSeconds}s`;
  el('pointer-speed').value = `${values.pointerSpeed}%`;
  save.disabled = pending || !edited;
  window.pcRemoteTheme.preview(edited ? values : null);
}

function fill(values) {
  for (const name of Object.keys(defaults)) {
    const input = fields.namedItem(name);
    if (typeof defaults[name] === 'boolean') input.checked = values[name];
    else input.value = values[name];
  }
  update();
}

async function load() {
  try {
    current = await api(path);
    window.pcRemoteTheme.apply(current.preferences);
    form.hidden = false;
    el('settings-access').hidden = true;
    reload.hidden = true;
    status(note);
    connection(true);
    fill(current.preferences);
  } catch (error) {
    connection(false, error);
    el('settings-access').hidden = false;
    status(el('settings-access'), error.status === 401 ? 'Pair this device in Controls to change settings.' : errorText(error), true);
  }
}

form.addEventListener('input', event => { if (event.target.matches('input, select')) { update(); status(note); } });
el('settings-defaults').addEventListener('click', () => {
  fill(defaults);
  status(note, changed(defaults) ? 'Default settings previewed. Save to apply them.' : 'Already using the default settings.');
});
reload.addEventListener('click', load);

form.addEventListener('submit', async event => {
  event.preventDefault();
  if (!current || pending || save.disabled) return;
  const preferences = formValues();
  pending = true;
  for (const field of form.querySelectorAll('input, select, button')) field.disabled = true;
  status(note, 'Saving…');
  try {
    current = await api(path, { revision: current.revision, preferences });
    window.pcRemoteTheme.apply(current.preferences);
    reload.hidden = true;
    fill(current.preferences);
    status(note, 'Settings saved on the PC.');
  } catch (error) {
    status(note, errorText(error), true);
    if (error.status === 409) reload.hidden = false;
  } finally {
    pending = false;
    for (const field of form.querySelectorAll('input, select, button')) field.disabled = false;
    update();
  }
});
load();
