'use strict';

const pairing = document.getElementById('guest-pairing');
const controls = document.getElementById('guest-controls');
const notice = document.getElementById('guest-notice');
const connection = document.getElementById('guest-connection');
const buttons = [...document.querySelectorAll('[data-command]')];
let busy = false;

function show(state) {
  pairing.hidden = state !== 'pairing';
  controls.hidden = state !== 'connected';
  connection.dataset.state = state;
  connection.textContent = state === 'connected' ? 'Connected' : state === 'pairing' ? 'Guest code needed' : 'PC offline';
}

async function refreshGuest() {
  try {
    const volume = await api('guest/status');
    document.getElementById('guest-volume').textContent = volume ? `${volume.level}%${volume.muted ? ' · Muted' : ''}` : 'Output unavailable';
    document.getElementById('guest-mute').textContent = volume?.muted ? 'Unmute' : 'Mute';
    for (const button of buttons) button.disabled = !volume && button.dataset.command.startsWith('volume/');
    show('connected');
  } catch (error) { show(error.status === 401 ? 'pairing' : 'offline'); }
}

document.getElementById('guest-pair').addEventListener('submit', async event => {
  event.preventDefault();
  if (busy) return;
  busy = true;
  notice.textContent = '';
  try {
    await api('guest/pair', { code: document.getElementById('code').value });
    event.target.reset();
    await refreshGuest();
  } catch (error) { notice.textContent = error.status ? error.message : 'Could not connect to PC Remote.'; }
  finally { busy = false; }
});

for (const button of buttons) button.addEventListener('click', async () => {
  if (busy) return;
  busy = true;
  notice.textContent = '';
  try { await api(`guest/${button.dataset.command}`, {}); }
  catch (error) { notice.textContent = error.status ? error.message : 'Could not reach the PC.'; }
  finally { await refreshGuest(); busy = false; }
});

setInterval(() => { if (!busy && !document.hidden) refreshGuest(); }, 2700);
refreshGuest();
