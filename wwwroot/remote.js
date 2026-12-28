'use strict';

const byId = (id) => document.getElementById(id);
const pairing = byId('pairing');
const remote = byId('remote');
const notice = byId('notice');
const connection = byId('connection');
const transport = [...document.querySelectorAll('[data-action]')];
const volumeButtons = [...document.querySelectorAll('[data-volume]')];
const mute = document.querySelector('[data-volume="mute"]');
const volumeStatus = byId('volume-status');
const volumeMeter = byId('volume-meter');
const play = byId('play-toggle');
const commandList = byId('command-list');
const screenOff = byId('screen-off');
const screenOn = byId('screen-on');
const mic = byId('mute-microphone');
const saveScreenshot = byId('save-phone-screenshot');
const screenshotInput = byId('phone-screenshot');
const quickCommandNote = byId('quick-command-note');
const playbackScreen = document.querySelector('.screen');
const restart = byId('restart');
const powerButtons = [...document.querySelectorAll('[data-power]')];
const powerConfirmation = byId('confirm-power');
const playerSelect = byId('player');
const timeline = byId('playback-timeline');
const seek = byId('seek');
const trackArt = byId('track-art');
const routineList = byId('routine-list');
const confirmation = byId('confirm-restart');
const notepadKeyboard = byId('notepad-keyboard');
const notepadText = byId('notepad-text');
const notepadNotice = byId('notepad-notice');
const notepadSubmit = byId('send-notepad-text');
const chatPanel = byId('chat-panel');
const chatButton = byId('show-chat');
const controlsButton = byId('show-controls');
const keyboardPanel = byId('keyboard-panel');
const keyboardButton = byId('show-keyboard');
let pointerSpeed = 100;
const keyboardReady = setupKeyboard(keyboardPanel, () => pointerSpeed);
const unread = byId('chat-unread');
const views = new Map([['controls', controlsButton], ['keyboard', keyboardButton], ['chat', chatButton]]);
let defaultView = 'controls';
function requestedView() {
  const view = new URLSearchParams(location.search).get('view');
  return views.has(view) ? view : defaultView;
}
const skipButtons = transport.filter(button => ['rewind', 'forward'].includes(button.dataset.action));
const routinesPanel = byId('routines-panel');
const chat = createChat(chatPanel, { isPc: false });
const homePins = setupHomePins();
chat.setThread('chat');
let available = [];
let audioAvailable = false;
let microphoneMuted = null;
let uploadingScreenshot = false;
let commandSignature;
let connected = false;
let refreshing;
let sending = false;
let lastRead;
let currentPlayer = '';
let playerSignature;
let routineSignature;
let canSleep = false;
let pendingPower;
let currentProgress;
let progressAt = 0;
let activeTrack;
let seeking;
let artworkPath = '';
let startResolved = false;
let showTimeline = true;
let confirmDisplayOff = false;
let skipSeconds = 10;
let actualDisplay;
let pendingDisplay;
let lastSeen = 0;
let savedSeen = 0;
try { lastRead = localStorage.getItem('pc-remote-last-read'); } catch {}
try { currentPlayer = localStorage.getItem('pc-remote-player') || ''; } catch {}
try { lastSeen = Number(localStorage.getItem('pc-remote-last-seen')) || 0; } catch {}

function setConnection(state) {
  connected = state === 'connected';
  if (connected) {
    lastSeen = Date.now();
    if (lastSeen - savedSeen >= 10000) {
      savedSeen = lastSeen;
      try { localStorage.setItem('pc-remote-last-seen', String(lastSeen)); } catch {}
    }
  }
  if (connection.dataset.state !== state) {
    connection.dataset.state = state;
    connection.textContent = { connected: 'Connected', offline: 'PC offline', pairing: 'Pairing needed' }[state];
  }
  chat.setReady(connected);
  keyboardReady(connected && !keyboardPanel.hidden);
  updateButtons();
}

function updateButtons() {
  for (const button of transport) {
    button.disabled = !connected || !available.includes(button.dataset.action);
  }
  for (const button of volumeButtons) button.disabled = !connected || !audioAvailable;
  for (const button of commandList.children) button.disabled = !connected;
  screenOff.disabled = screenOn.disabled = !connected;
  mic.disabled = !connected || microphoneMuted === null;
  saveScreenshot.disabled = !connected || uploadingScreenshot;
  for (const button of routineList.children) button.disabled = !connected;
  for (const button of powerButtons) button.disabled = !connected || (button.dataset.power === 'sleep' && !canSleep);
  seek.disabled = !connected || !currentProgress?.canSeek;
  playerSelect.disabled = !connected;
  restart.disabled = !connected;
  notepadSubmit.disabled = !connected || !notepadText.value.length;
  homePins.update([...commandList.children, ...routineList.children].map(button => [button.dataset.pin, button]), connected);
}

function setText(element, text) {
  if (element.textContent !== text) element.textContent = text;
}

function render({ playback, mediaError, commandError, commands, volume, players, selected, routines, microphoneMuted: micState, canSleep: sleepAllowed, displayState, preferences }) {
  if (preferences) {
    window.pcRemoteTheme.apply(preferences);
    pointerSpeed = preferences.pointerSpeed;
    showTimeline = preferences.showTimeline;
    confirmDisplayOff = preferences.confirmDisplayOff;
    routinesPanel.hidden = !preferences.showRoutines;
    if (skipSeconds !== preferences.seekSeconds) {
      skipSeconds = preferences.seekSeconds;
      for (const button of skipButtons) {
        const forward = button.dataset.action === 'forward';
        button.textContent = `${forward ? '+' : '−'}${skipSeconds}s`;
        button.setAttribute('aria-label', `Skip ${forward ? 'forward' : 'back'} ${skipSeconds} seconds`);
      }
    }
  }
  if (!startResolved) {
    startResolved = true;
    defaultView = views.has(preferences?.startView) ? preferences.startView : 'controls';
    showView(requestedView());
  }
  canSleep = sleepAllowed;
  actualDisplay = displayState;
  setText(byId('display-status'), ({ on: 'Display on', off: 'Display off', dimmed: 'Display dimmed' })[actualDisplay] || '');
  if (pendingDisplay && (actualDisplay === pendingDisplay.state || Date.now() >= pendingDisplay.until)) {
    setText(notice, actualDisplay === pendingDisplay.state ? `Windows reports the display is ${actualDisplay}.` :
      'Windows accepted the request. Display state could not be confirmed.');
    pendingDisplay = null;
  }
  if (!mediaError && currentPlayer !== (selected || '')) setPlayer(selected || '');
  const signatureOfPlayers = JSON.stringify(players);
  if (playerSignature !== signatureOfPlayers) {
    playerSignature = signatureOfPlayers;
    playerSelect.replaceChildren(new Option('Automatic', ''), ...players.map(player => new Option(player.label, player.id)));
  }
  if (playerSelect.value !== currentPlayer) playerSelect.value = currentPlayer;
  const playing = playback?.status === 'Playing';
  if (playbackScreen.dataset.playing !== String(playing)) playbackScreen.dataset.playing = String(playing);
  const source = playback?.playerLabel || playback?.source.replace(/\.exe$/i, '');
  const activeTitle = playback?.title || source || 'Untitled media';
  setText(byId('track'), playback ? activeTitle : 'Nothing playing');
  setText(byId('artist'), playback
    ? (playback.artist || '')
    : (mediaError || 'Start playback on your PC.'));
  byId('artist').hidden = Boolean(playback && !playback.artist);
  setText(byId('track-album'), playback?.album || '');
  byId('track-album').hidden = !playback?.album;
  setText(byId('active-player'), source || '');
  byId('active-player').hidden = !source || source === activeTitle;
  activeTrack = playback?.trackKey;
  renderArtwork(playback);
  setText(byId('playback-status'), playback?.status || 'Idle');
  const action = playing ? 'pause' : 'play';
  if (play.dataset.action !== action) {
    play.dataset.action = action;
    play.lastChild.textContent = playing ? 'Pause' : 'Play';
  }
  available = playback?.actions || [];
  renderProgress(playback?.progress);
  byId('media-note').hidden = !playback || transport.every(button => available.includes(button.dataset.action));

  audioAvailable = Boolean(volume);
  volumeMeter.hidden = !volume;
  if (volume) {
    if (volumeMeter.value !== volume.level) volumeMeter.value = volume.level;
    if (volumeMeter.dataset.muted !== String(volume.muted)) volumeMeter.dataset.muted = String(volume.muted);
  }
  const volumeLabel = volume ? `${volume.level}%${volume.muted ? ' · Muted' : ''}` : 'Unavailable';
  if (volumeStatus.textContent !== volumeLabel) volumeStatus.textContent = volumeLabel;
  const muteLabel = volume?.muted ? 'Unmute' : 'Mute';
  if (mute.textContent !== muteLabel) mute.textContent = muteLabel;
  microphoneMuted = typeof micState === 'boolean' ? micState : null;
  const micLabel = microphoneMuted ? 'Unmute microphone' : 'Mute microphone';
  if (mic.lastChild.textContent !== micLabel) mic.lastChild.textContent = micLabel;
  mic.setAttribute('aria-pressed', String(microphoneMuted === true));
  mic.dataset.muted = String(microphoneMuted === true);
  mic.title = microphoneMuted === null ? 'No default Windows microphone is available.' : 'Default Windows communications microphone';

  const signature = JSON.stringify(commands);
  if (commandSignature !== signature) {
    commandSignature = signature;
    commandList.replaceChildren(...commands.map(({ id, label, opensNotepad }) => {
      const button = document.createElement('button');
      button.type = 'button';
      button.dataset.pin = `command:${id}`;
      button.textContent = label;
      const path = `commands/${encodeURIComponent(id)}`;
      if (opensNotepad) {
        button.setAttribute('aria-haspopup', 'dialog');
        button.setAttribute('aria-controls', 'notepad-keyboard');
        button.addEventListener('click', () => {
          notepadKeyboard.showModal();
          notepadText.focus();
          send(path, {}, '', notepadNotice);
        });
      } else {
        button.addEventListener('click', () => send(path, {}, `Started ${label}.`));
      }
      return button;
    }));
  }
  const note = byId('command-note');
  if (commandError) {
    setText(note, commandError);
  } else if (!note.querySelector('strong')) {
    const label = document.createElement('strong');
    label.textContent = 'Edit Commands';
    note.replaceChildren('On your PC, open ', label, ' to add a button.');
  }
  const signatureOfRoutines = JSON.stringify(routines);
  if (routineSignature !== signatureOfRoutines) {
    routineSignature = signatureOfRoutines;
    routineList.replaceChildren(...routines.map(routine => {
      const button = document.createElement('button');
      button.type = 'button';
      button.dataset.pin = `routine:${routine.id}`;
      button.textContent = routine.label;
      button.addEventListener('click', () => send(`routines/${routine.id}/run`, {}, `Finished ${routine.label}.`));
      return button;
    }));
  }
  byId('no-routines').hidden = routines.length > 0;
}

function setPlayer(id) {
  currentPlayer = id;
  try { localStorage.setItem('pc-remote-player', currentPlayer); } catch {}
}

function playerQuery(id = currentPlayer) {
  return id ? `?player=${encodeURIComponent(id)}` : '';
}

function formatDuration(value) {
  const total = Math.max(0, Math.floor(value));
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor(total / 60) % 60;
  const seconds = String(total % 60).padStart(2, '0');
  return hours ? `${hours}:${String(minutes).padStart(2, '0')}:${seconds}` : `${minutes}:${seconds}`;
}

function showTime(progress, position) {
  setText(byId('elapsed-time'), formatDuration(position - progress.start));
  setText(byId('remaining-time'), formatDuration(progress.end - progress.start));
  const description = `${byId('elapsed-time').textContent} of ${byId('remaining-time').textContent}`;
  if (seek.getAttribute('aria-valuetext') !== description) seek.setAttribute('aria-valuetext', description);
}

function renderArtwork(playback) {
  const path = playback?.hasArtwork && /^[a-f0-9]{64}$/i.test(playback.trackKey)
    ? `/api/media/artwork/${playback.trackKey}${playerQuery()}` : '';
  if (artworkPath === path) return;
  artworkPath = path;
  trackArt.replaceChildren();
  delete trackArt.dataset.cover;
  if (!path) return;
  const image = document.createElement('img');
  image.alt = '';
  image.hidden = true;
  image.decoding = 'async';
  image.onload = () => {
    if (image.parentElement !== trackArt) return;
    image.hidden = false;
    trackArt.dataset.cover = '';
  };
  image.onerror = () => image.remove();
  trackArt.append(image);
  image.src = path;
}

function renderProgress(progress) {
  currentProgress = progress;
  progressAt = performance.now();
  timeline.hidden = !showTimeline || !progress;
  if (!progress || seeking) return;
  seek.min = progress.canSeek ? progress.min : progress.start;
  seek.max = progress.canSeek ? progress.max : progress.end;
  seek.value = progress.position;
  showTime(progress, progress.position);
}

function tickProgress() {
  if (!connected || document.hidden || timeline.hidden || seeking || sending || !currentProgress?.rate) return;
  const { position, rate, start, end } = currentProgress;
  const elapsed = (performance.now() - progressAt) / 1000;
  const current = Math.max(start, Math.min(end, position + elapsed * rate));
  seek.value = current;
  showTime(currentProgress, current);
}

playerSelect.addEventListener('change', () => {
  setPlayer(playerSelect.value);
  available = [];
  activeTrack = undefined;
  renderArtwork(null);
  renderProgress(null);
  updateButtons();
  refresh();
});
seek.addEventListener('input', () => {
  if (!currentProgress) return;
  seeking ||= { track: activeTrack, player: currentPlayer, progress: currentProgress };
  showTime(seeking.progress, Number(seek.value));
});
seek.addEventListener('change', () => {
  const drag = seeking;
  seeking = null;
  if (!drag || !currentProgress?.canSeek || drag.track !== activeTrack || drag.player !== currentPlayer) {
    renderProgress(currentProgress);
    return;
  }
  send(`media/seek${playerQuery(drag.player)}`, { position: Number(seek.value), trackKey: drag.track });
});
function cancelSeek() {
  if (!seeking) return;
  seeking = null;
  renderProgress(currentProgress);
}
seek.addEventListener('blur', cancelSeek);
seek.addEventListener('pointercancel', cancelSeek);

function showPairing() {
  if (notepadKeyboard.open) notepadKeyboard.close();
  pairing.hidden = false;
  remote.hidden = true;
  setConnection('pairing');
}

function refresh() {
  refreshing ||= readStatus().finally(() => { refreshing = null; });
  return refreshing;
}

async function readStatus() {
  try {
    let requestedPlayer;
    let status;
    do {
      requestedPlayer = currentPlayer;
      status = await api(`status${playerQuery(requestedPlayer)}`);
    } while (requestedPlayer !== currentPlayer);
    if (sending) return;
    render(status);
    pairing.hidden = true;
    remote.hidden = false;
    if (connection.dataset.state === 'offline') notice.textContent = '';
    setConnection('connected');
    if (!chatPanel.hidden && await chat.refresh() && status.latestPcMessage) {
      lastRead = status.latestPcMessage;
      try { localStorage.setItem('pc-remote-last-read', lastRead); } catch {}
    }
    unread.hidden = !status.latestPcMessage || status.latestPcMessage === lastRead;
  } catch (error) {
    if (sending) return;
    if (error.status === 401) {
      showPairing();
    } else {
      setConnection('offline');
      const seen = lastSeen ? ` Last seen ${new Date(lastSeen).toLocaleString()}.` : '';
      setText(notice, `Check that PC Remote is running and both devices are on your home network.${seen}`);
    }
  }
}

function showView(view) {
  byId('controls-panel').hidden = view !== 'controls';
  chatPanel.hidden = view !== 'chat';
  keyboardPanel.hidden = view !== 'keyboard';
  appNav.select(view);
  keyboardReady(connected && view === 'keyboard');
  if (view === 'chat') refresh();
}
for (const [view, link] of views) {
  link.addEventListener('click', event => {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    if (location.href !== link.href) history.pushState(null, '', link.href);
    showView(view);
    window.scrollTo(0, 0);
  });
}
window.addEventListener('popstate', () => showView(requestedView()));

async function send(path, body, done = '', feedback = notice) {
  if (sending || !connected) return false;
  sending = true;
  if (path.startsWith('routines/')) setText(feedback, 'Running routine…');
  let sent = false;
  try {
    await api(path, body);
    sent = true;
    setText(feedback, done);
  } catch (error) {
    if (error.status === 401) showPairing();
    feedback.textContent = error.status ? error.message : 'Connection lost. Check the PC before trying again.';
  } finally {
    await refreshing;
    sending = false;
  }
  await refresh();
  return sent;
}

async function requestDisplay(state, confirm = false) {
  if (sending || !connected) return;
  pendingDisplay = { state, until: Date.now() + 5500 };
  const accepted = await send(`power/display-${state}`, confirm ? { confirm } : {}, 'Waiting for Windows to report the display state…');
  if (!accepted) pendingDisplay = null;
}

screenOff.addEventListener('click', () => {
  if (sending) return;
  if (confirmDisplayOff) openPowerConfirmation('display-off');
  else requestDisplay('off');
});
screenOn.addEventListener('click', () => requestDisplay('on'));
mic.addEventListener('click', () => {
  if (microphoneMuted === null) return;
  const muted = !microphoneMuted;
  send('microphone/mute', { muted }, muted ? 'Microphone muted.' : 'Microphone unmuted.');
});
saveScreenshot.addEventListener('click', () => screenshotInput.click());
screenshotInput.addEventListener('change', async () => {
  const file = screenshotInput.files[0];
  screenshotInput.value = '';
  if (!file || uploadingScreenshot || !connected) return;
  if (!file.type.startsWith('image/') && !/\.(png|jpe?g|heic|heif|webp|gif|avif)$/i.test(file.name)) {
    quickCommandNote.textContent = 'Choose a screenshot or image from Photos or Files.';
    return;
  }
  uploadingScreenshot = true;
  updateButtons();
  quickCommandNote.textContent = 'Saving screenshot to the PC…';
  try {
    await uploadPersonalFile(file);
    const link = document.createElement('a');
    link.href = '/personal/?view=files';
    link.textContent = 'View files';
    quickCommandNote.replaceChildren('Screenshot saved. ', link);
  } catch (error) {
    if (error.status === 401) showPairing();
    quickCommandNote.textContent = error.message || 'Could not save the screenshot.';
  } finally { uploadingScreenshot = false; updateButtons(); }
});

byId('close-notepad-keyboard').addEventListener('click', () => notepadKeyboard.close());
notepadText.addEventListener('input', () => {
  notepadNotice.textContent = '';
  updateButtons();
});
byId('notepad-form').addEventListener('submit', async event => {
  event.preventDefault();
  const text = notepadText.value;
  if (await send('notepad/text', { text }, 'Typed in Notepad.', notepadNotice) && notepadText.value === text) {
    notepadText.value = '';
    updateButtons();
  }
});

const pairForm = byId('pair-form');
pairForm.addEventListener('submit', async (event) => {
  event.preventDefault();
  const submit = pairForm.querySelector('button');
  submit.disabled = true;
  notice.textContent = '';
  try {
    await api('pair', { code: byId('code').value, remember: byId('remember').checked });
    pairForm.reset();
    await refresh();
  } catch (error) {
    notice.textContent = error.status ? error.message : 'Could not reach the PC. Check the connection.';
  } finally {
    submit.disabled = false;
  }
});

for (const button of transport) {
  button.addEventListener('click', () => send(`media/${button.dataset.action}${playerQuery()}`, {}));
}
for (const button of volumeButtons) {
  button.addEventListener('click', () => send(`volume/${button.dataset.volume}`, {}));
}
restart.addEventListener('click', () => {
  if (sending) return;
  confirmation.returnValue = 'cancel';
  confirmation.showModal();
});
confirmation.addEventListener('close', () => {
  if (confirmation.returnValue === 'restart') send('restart', { confirm: true }, 'Restart requested.');
});
function openPowerConfirmation(action) {
  if (sending) return;
  pendingPower = action;
  const [heading, message, label] = {
    'display-off': ['Turn off the PC displays?', 'The PC will stay awake.', 'Screen off'],
    sleep: ['Put this PC to sleep?', 'The remote disconnects until the computer wakes up.', 'Sleep PC'],
    lock: ['Lock this PC?', 'Sign in on the PC to use the Windows desktop again.', 'Lock PC']
  }[action];
  byId('power-heading').textContent = heading;
  byId('power-message').textContent = message;
  byId('approve-power').textContent = label;
  powerConfirmation.returnValue = 'cancel';
  powerConfirmation.showModal();
}
for (const button of powerButtons) button.addEventListener('click', () => openPowerConfirmation(button.dataset.power));
powerConfirmation.addEventListener('close', () => {
  if (powerConfirmation.returnValue !== 'confirm') return;
  if (pendingPower === 'display-off') {
    requestDisplay('off', true);
  } else {
    send(`power/${pendingPower}`, { confirm: true });
  }
});

document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });
setInterval(tickProgress, 250);
setInterval(() => { if (!document.hidden && !sending) refresh(); }, 2200);
refresh();
