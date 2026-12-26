'use strict';

el('owner-tools').hidden = !pcView;
el('layout-form').hidden = !pcView;
el('app-settings').hidden = !pcView;
const preview = el('preview');
const output = el('output-device');
const mixerList = el('mixer-list');
const pageNote = el('tools-feedback');
const wakeDisplays = el('wake-displays');
const signatures = new Map();
let screenUrl;
let windows = [];
let ready = false;
let refreshing = false;
let audioChanges = 0;
let homeUrl;
let currentTimers;
let appProfiles = [];
let appCommands = [];
let wakingDisplays = false;

wakeDisplays.addEventListener('click', async () => {
  if (!ready || wakingDisplays) return;
  wakingDisplays = true;
  const feedback = el('peek-note');
  const route = pcView ? 'portal/power/display-on' : 'power/display-on';
  try {
    await api(route, {});
    status(feedback, 'Screen on request sent.');
  } catch (error) { status(feedback, errorText(error), true); }
  finally { wakingDisplays = false; }
});

function changed(name, value) {
  const signature = JSON.stringify(value);
  if (signature === signatures.get(name)) return false;
  signatures.set(name, signature);
  return true;
}

async function perform(route, body, feedback, message) {
  try {
    const result = await extraApi(route, body);
    status(feedback, typeof message === 'function' ? message(result) : message || '');
    return true;
  } catch (error) { status(feedback, errorText(error), true); return false; }
}

function showDesktop(data) {
  windows = data.desktop.windows;
  const monitors = data.desktop.monitors;
  if (changed('monitors', monitors)) {
    const selected = el('display-choice').value;
    el('display-choice').replaceChildren(...monitors.map(display => new Option(display.name, display.index)));
    if (monitors.some(display => String(display.index) === selected)) el('display-choice').value = selected;
  }
  el('take-peek').disabled = !monitors.length;
  const context = data.desktop.context;
  if (changed('context', context)) {
    el('context-title').textContent = context ? `Active app: ${context.app}` : 'No active desktop window';
    el('context-buttons').replaceChildren(...(context?.buttons || []).map(button => action(button.label, () =>
      perform('desktop/context', { id: context.id, action: button.action }, el('window-note')))));
  }
  if (changed('windows', windows)) {
    el('window-list').replaceChildren(...windows.map(window => {
      const row = document.createElement('li');
      const button = action(window.title, async () => {
        if (await perform(`desktop/focus/${encodeURIComponent(window.id)}`, {}, el('window-note'), `Switched to ${window.app}.`)) refresh();
      });
      button.className = 'row-button';
      const app = document.createElement('span');
      app.textContent = window.app;
      app.className = 'muted';
      row.append(button, app);
      return row;
    }));
  }
  if (changed('layouts', data.layouts)) {
    el('layout-empty').hidden = data.layouts.length > 0;
    el('layout-list').replaceChildren(...data.layouts.map(layout => {
      const row = document.createElement('li');
      const name = document.createElement('strong');
      name.textContent = `${layout.label} · ${layout.windows} window${layout.windows === 1 ? '' : 's'}`;
      const actions = document.createElement('div');
      actions.className = 'list-actions';
      const restore = action('Restore layout', async () => {
        restore.disabled = true;
        status(el('layout-note'), 'Restoring layout…');
        try {
          await perform(`layouts/${layout.id}/restore`, {}, el('layout-note'), result =>
            `${result.moved} window${result.moved === 1 ? '' : 's'} restored.${result.missing.length ? ` Unavailable: ${result.missing.join(', ')}.` : ''}`);
        } finally { restore.disabled = false; }
      });
      actions.append(restore);
      if (pcView) actions.append(action('Delete layout', async () => {
        if (window.confirm(`Delete ${layout.label}?`) && await perform(`layouts/${layout.id}/remove`, {}, el('layout-note'), 'Layout deleted.')) refresh();
      }));
      row.append(name, actions);
      return row;
    }));
  }
}

function clearPreview() {
  if (screenUrl) URL.revokeObjectURL(screenUrl);
  screenUrl = undefined;
  preview.removeAttribute('src');
  preview.hidden = true;
  el('close-peek').hidden = true;
}
el('close-peek').addEventListener('click', clearPreview);
window.addEventListener('pagehide', clearPreview);
el('take-peek').addEventListener('click', async event => {
  const button = event.currentTarget;
  button.disabled = true;
  status(el('peek-note'), 'Capturing the display…');
  try {
    const response = await fetch(`/api/${extraPrefix}desktop/peek/${el('display-choice').value}`, {
      method: 'POST', headers: { 'X-PC-Remote': '1' }
    });
    if (!response.ok) {
      const failure = await response.json().catch(() => ({}));
      throw new Error(failure.message || 'The display could not be captured.');
    }
    clearPreview();
    screenUrl = URL.createObjectURL(await response.blob());
    preview.src = screenUrl;
    preview.hidden = false;
    el('close-peek').hidden = false;
    status(el('peek-note'), `Captured at ${new Date().toLocaleTimeString()}.`);
  } catch (error) { status(el('peek-note'), error.message, true); }
  finally { button.disabled = false; }
});

function showMixer(data) {
  if (audioChanges || mixerList.contains(document.activeElement)) return;
  if (changed('outputs', data.outputs)) output.replaceChildren(...data.outputs.map(device => new Option(device.label, device.id)));
  output.value = data.output || '';
  output.disabled = data.outputs.length < 2;
  el('mixer-empty').hidden = data.channels.length > 0;
  if (!changed('channels', data.channels)) return;
  mixerList.replaceChildren(...data.channels.map(channel => {
    const row = document.createElement('li');
    const group = document.createElement('div');
    group.className = 'mixer-row';
    const label = document.createElement('div');
    label.className = 'mixer-label';
    const name = document.createElement('strong');
    name.textContent = channel.label;
    const level = document.createElement('span');
    level.textContent = `${channel.level}%`;
    const slider = document.createElement('input');
    slider.type = 'range'; slider.min = 0; slider.max = 100; slider.value = channel.level;
    slider.setAttribute('aria-label', `${channel.label} volume`);
    slider.addEventListener('input', () => { level.textContent = `${slider.value}%`; });
    slider.addEventListener('change', async () => {
      audioChanges++;
      try { await perform('mixer/channel', { id: channel.id, level: Number(slider.value) }, el('mixer-note')); }
      finally { audioChanges--; }
    });
    const mute = action(channel.muted ? 'Unmute' : 'Mute', async () => {
      const muted = mute.textContent === 'Mute';
      mute.disabled = true;
      audioChanges++;
      try {
        if (await perform('mixer/channel', { id: channel.id, muted }, el('mixer-note')))
          mute.textContent = muted ? 'Unmute' : 'Mute';
      } finally { audioChanges--; mute.disabled = false; }
    });
    label.append(name, level);
    group.append(label, slider, mute);
    row.append(group);
    return row;
  }));
}
output.addEventListener('change', async () => {
  audioChanges++;
  output.disabled = true;
  try { await perform('mixer/output', { id: output.value }, el('mixer-note')); }
  finally { audioChanges--; output.disabled = false; refresh(); }
});

function showTimers(timers) {
  currentTimers = timers;
  const countdown = value => {
    const seconds = Math.max(0, Math.ceil((new Date(value).getTime() - Date.now()) / 1000));
    const hours = Math.floor(seconds / 3600);
    const minutes = Math.floor(seconds % 3600 / 60);
    return `${hours ? `${hours}h ` : ''}${minutes}m ${String(seconds % 60).padStart(2, '0')}s remaining`;
  };
  el('pause-readout').textContent = timers.pauseAt ? countdown(timers.pauseAt) : timers.lastPause || 'No playback timer running.';
  el('awake-readout').textContent = timers.awakeUntil ? countdown(timers.awakeUntil) : 'No keep-awake timer running.';
  el('cancel-pause').disabled = !timers.pauseAt;
  el('cancel-awake').disabled = !timers.awakeUntil;
}
for (const kind of ['pause', 'awake']) {
  const set = async minutes => {
    if (await perform(`timers/${kind}`, { minutes }, el('timer-note'), minutes ? 'Timer started.' : 'Timer cancelled.'))
      showTimers(await extraApi('timers'));
  };
  el(`${kind}-timer`).addEventListener('submit', event => { event.preventDefault(); set(Number(el(`${kind}-minutes`).value)); });
  el(`cancel-${kind}`).addEventListener('click', () => set(0));
}
setInterval(() => { if (currentTimers && ready) showTimers(currentTimers); }, 1000);

el('choose-windows').addEventListener('click', async () => {
  if (!ready) return;
  try {
    const commands = await extraApi('commands');
    el('window-choices').replaceChildren(...windows.map(item => {
      const row = document.createElement('li');
      const group = document.createElement('div'); group.className = 'window-pick';
      const checkbox = document.createElement('input'); checkbox.type = 'checkbox'; checkbox.id = `window-${item.id}`; checkbox.value = item.id;
      const label = document.createElement('label'); label.textContent = item.title; label.htmlFor = checkbox.id;
      const launch = document.createElement('select'); launch.setAttribute('aria-label', `Launch command for ${item.title}`);
      launch.append(new Option('Restore if already open', ''), ...commands.map(command => new Option(command.label, command.id)));
      group.append(checkbox, label, launch);
      row.append(group);
      return row;
    }));
    el('layout-picker').hidden = false;
  } catch (error) { status(el('layout-note'), errorText(error), true); }
});
el('layout-form').addEventListener('submit', async event => {
  event.preventDefault();
  const choices = [...el('window-choices').querySelectorAll('li')].filter(row => row.querySelector('input').checked)
    .map(row => ({ id: row.querySelector('input').value, command: row.querySelector('select').value || null }));
  if (await perform('layouts', { label: el('layout-name').value, windows: choices }, el('layout-note'), 'Layout saved.')) {
    event.target.reset();
    el('layout-picker').hidden = true;
    refresh();
  }
});

function showAppCommands() {
  const selected = el('app-choice').value;
  const profile = appProfiles.find(item => item.app.toLowerCase() === selected.toLowerCase());
  el('app-commands').replaceChildren(...appCommands.map(command => {
    const label = document.createElement('label');
    const check = document.createElement('input');
    check.type = 'checkbox'; check.value = command.id; check.checked = profile?.commands.includes(command.id) || false;
    label.append(check, document.createTextNode(command.label));
    return label;
  }));
}

async function loadAppControls() {
  const choice = el('app-choice');
  const selected = choice.value;
  try {
    [appProfiles, appCommands] = await Promise.all([extraApi('app-controls'), extraApi('commands')]);
    const apps = new Map();
    for (const app of [...windows, ...appProfiles]) apps.set(app.app.toLowerCase(), app.app);
    choice.replaceChildren(new Option('Choose an app', ''), ...[...apps.values()].sort().map(app => new Option(app, app)));
    if ([...apps.values()].includes(selected)) choice.value = selected;
    showAppCommands();
    status(el('app-controls-note'), apps.size ? '' : 'Open a Windows app to add controls for it.');
  } catch (error) { status(el('app-controls-note'), errorText(error), true); }
}

el('app-settings').addEventListener('toggle', () => { if (pcView && el('app-settings').open) loadAppControls(); });
el('app-choice').addEventListener('change', showAppCommands);
el('app-controls-form').addEventListener('submit', async event => {
  event.preventDefault();
  const app = el('app-choice').value;
  const commands = [...el('app-commands').querySelectorAll('input:checked')].map(input => input.value);
  if (await perform('app-controls', { app, commands }, el('app-controls-note'))) {
    await loadAppControls();
    status(el('app-controls-note'), 'App controls saved.');
    refresh();
  }
});

function showGuest(guest) {
  el('guest-count').textContent = `${guest.sessions} active`;
  el('guest-invite').hidden = !guest.invitation;
  el('guest-code').hidden = !guest.invitation;
  el('end-guests').disabled = !guest.sessions && !guest.invitation;
  if (!guest.invitation) return;
  el('guest-code').textContent = guest.invitation.code;
  el('guest-invite').textContent = `Open ${homeUrl ? `${homeUrl}/guest/` : 'the guest page on home Wi-Fi'}. Code expires at ${new Date(guest.invitation.expires).toLocaleTimeString()}.`;
}
el('guest-form').addEventListener('submit', async event => {
  event.preventDefault();
  if (await perform('guest', { minutes: Number(el('guest-minutes').value) }, el('guest-note'))) refresh();
});
el('end-guests').addEventListener('click', async () => {
  if (window.confirm('End all current guest sessions and invitations?') && await perform('guest/end', {}, el('guest-note'), 'Guest access ended.')) refresh();
});
el('copy-shortcut').addEventListener('click', async () => {
  if (homeUrl) status(el('shortcut-note'), await copyChatText(`${homeUrl}/`) ? 'Address copied.' : 'Select the address and copy it.');
});

async function refresh() {
  if (refreshing) return;
  refreshing = true;
  try {
    const [desktop, audio, timers] = await Promise.all([extraApi('desktop'), extraApi('mixer'), extraApi('timers')]);
    ready = true;
    wakeDisplays.disabled = false;
    connection(true);
    pageNote.hidden = true;
    showDesktop(desktop);
    showMixer(audio);
    showTimers(timers);
    if (pcView) {
      const [network, guests] = await Promise.all([api('portal/status'), extraApi('guest')]);
      homeUrl = network.addresses[0];
      el('shortcut-url').textContent = homeUrl ? `${homeUrl}/` : 'No home Wi-Fi address is available.';
      el('copy-shortcut').disabled = !homeUrl;
      showGuest(guests);
    }
  } catch (error) {
    ready = false;
    wakeDisplays.disabled = true;
    connection(false, error);
    pageNote.hidden = false;
    status(pageNote, error.status === 401 ? 'Open Controls and pair this iPhone to use Desktop tools.' : errorText(error), true);
  } finally { refreshing = false; }
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });
setInterval(() => { if (!document.hidden) refresh(); }, 3200);
refresh();
