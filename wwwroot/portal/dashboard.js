'use strict';

const byId = id => document.getElementById(id);
const deviceList = byId('devices');
const conversation = byId('conversation');
const heading = byId('conversation-heading');
const connection = byId('server-status');
const deviceSettings = byId('device-settings');
const deviceName = byId('device-name');
const deviceNote = byId('device-note');
const pairCode = byId('pair-code');
const copyPairCode = byId('copy-pair-code');
const copyStatus = byId('pair-copy-status');
const chat = createChat(byId('desktop-chat'), { isPc: true });
const timeFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
let devices = [];
let selected = null;
let refreshing = false;
let deviceSignature;
let addressSignature;
let wakeSignature;
let online = false;

function select(id) {
  const previous = selected?.id;
  selected = devices.find(device => device.id === id) || null;
  conversation.hidden = !selected;
  chat.setThread(selected ? `portal/devices/${selected.id}/chat` : null);
  heading.textContent = selected ? `Chat with ${selected.label}` : 'Device chat';
  byId('conversation-status').textContent = !selected ? 'Choose a paired device to start chatting.' :
    !online ? 'PC Remote is offline.' : selected.online ? 'Device is connected' : 'Messages will appear when this device reconnects.';
  if (previous !== selected?.id) {
    deviceSettings.open = false;
    deviceName.value = selected?.label || '';
    deviceNote.textContent = '';
  } else if (selected && !deviceSettings.open) deviceName.value = selected.label;
  for (const button of deviceSettings.querySelectorAll('button')) button.disabled = !online;
  for (const button of deviceList.querySelectorAll('button')) {
    button.setAttribute('aria-pressed', String(button.dataset.id === selected?.id));
  }
}

function deviceRow(device) {
  const row = document.createElement('li');
  const button = document.createElement('button');
  button.className = 'device-button';
  button.type = 'button';
  button.dataset.id = device.id;
  const name = document.createElement('span');
  name.textContent = device.label;
  const state = document.createElement('span');
  state.className = 'connection';
  state.dataset.state = device.online ? 'connected' : 'offline';
  state.textContent = device.online ? 'Connected' : 'Offline';
  const detail = document.createElement('span');
  detail.className = 'device-meta';
  detail.textContent = device.online ? device.address :
    `${device.address} · Last seen ${timeFormat.format(new Date(device.lastSeen))}`;
  button.append(name, state, detail);
  button.addEventListener('click', async () => {
    select(device.id);
    await chat.refresh();
  });
  row.append(button);
  return row;
}

async function copyPairingDetail(value, label) {
  copyStatus.textContent = await copyChatText(value) ? `${label} copied.` : `Select and copy the ${label.toLowerCase()}.`;
}

copyPairCode.addEventListener('click', () => copyPairingDetail(pairCode.textContent, 'Pairing code'));

function renderPairing(addresses, code) {
  const nextAddressSignature = JSON.stringify(addresses);
  if (addressSignature !== nextAddressSignature) {
    addressSignature = nextAddressSignature;
    const rows = addresses ? addresses.map(address => {
      const item = document.createElement('li');
      const link = document.createElement('a');
      link.href = address;
      link.textContent = address;
      link.target = '_blank';
      link.rel = 'noopener';
      const copy = document.createElement('button');
      copy.type = 'button';
      copy.textContent = 'Copy';
      copy.setAttribute('aria-label', `Copy iPhone link ${address}`);
      copy.addEventListener('click', () => copyPairingDetail(address, 'iPhone link'));
      item.append(link, copy);
      return item;
    }) : [];
    if (!rows.length) {
      const empty = document.createElement('li');
      empty.textContent = addresses ? 'No home network address yet.' : 'PC Remote is offline.';
      rows.push(empty);
    }
    byId('addresses').replaceChildren(...rows);
  }
  if (pairCode.textContent !== (code || '—')) {
    pairCode.textContent = code || '—';
    copyStatus.textContent = '';
  }
  copyPairCode.disabled = !code;
}

function render(data) {
  byId('computer').textContent = data.computer;
  renderPairing(data.addresses, data.pairingCode);

  devices = data.devices;
  byId('cpu-usage').textContent = data.system.cpuPercent == null ? '—' : `${data.system.cpuPercent}%`;
  byId('memory-usage').textContent = data.system.memoryPercent == null ? '—' : `${data.system.memoryPercent}%`;
  const gib = 1024 ** 3;
  byId('memory-detail').textContent = data.system.totalMemory ?
    `${(data.system.usedMemory / gib).toFixed(1)} of ${(data.system.totalMemory / gib).toFixed(1)} GiB in use` : '';
  const nextWakeSignature = JSON.stringify(data.wake);
  if (nextWakeSignature !== wakeSignature) {
    wakeSignature = nextWakeSignature;
    byId('wake-setup').hidden = !data.wake.length;
    byId('wake-empty').hidden = data.wake.length > 0;
    byId('wake-addresses').replaceChildren(...data.wake.flatMap(item => [
      ['Ethernet MAC', item.mac], ['Broadcast address', item.broadcast], ['UDP port', item.port]
    ].flatMap(([name, value]) => {
      const label = document.createElement('dt');
      const detail = document.createElement('dd');
      label.textContent = name;
      detail.textContent = value;
      return [label, detail];
    })));
  }
  renderRoutinePanel(data.routines, data.commands);
  byId('online-count').textContent = `${devices.filter(device => device.online).length} online`;
  byId('no-devices').hidden = devices.length > 0;
  const nextDeviceSignature = JSON.stringify(devices.map(device => [device.id, device.label, device.address, device.online,
    device.online ? null : device.lastSeen]));
  if (deviceSignature !== nextDeviceSignature) {
    deviceSignature = nextDeviceSignature;
    deviceList.replaceChildren(...devices.map(deviceRow));
  }
  select(devices.some(device => device.id === selected?.id) ? selected.id : devices[0]?.id);
}

byId('rename-device').addEventListener('submit', async event => {
  event.preventDefault();
  if (!selected || !online) return;
  try {
    await api(`portal/devices/${selected.id}/rename`, { name: deviceName.value });
    deviceNote.textContent = 'Device renamed.';
    await refresh();
  } catch (error) { deviceNote.textContent = error.message; }
});

byId('revoke-device').addEventListener('click', async () => {
  if (!selected || !online || !window.confirm(`Remove access for ${selected.label}? It will need a fresh pairing code.`)) return;
  try {
    await api(`portal/devices/${selected.id}/revoke`, {});
    await refresh();
  } catch (error) { deviceNote.textContent = error.message; }
});

async function refresh() {
  if (refreshing) return;
  refreshing = true;
  try {
    const data = await api('portal/status');
    online = true;
    connection.textContent = 'Server online';
    connection.dataset.state = 'connected';
    chat.setReady(true);
    render(data);
    await chat.refresh();
  } catch {
    online = false;
    renderPairing(null, null);
    connection.textContent = 'Server offline';
    connection.dataset.state = 'offline';
    byId('online-count').textContent = '';
    byId('cpu-usage').textContent = '—';
    byId('memory-usage').textContent = '—';
    byId('memory-detail').textContent = '';
    for (const state of deviceList.querySelectorAll('.connection')) {
      state.dataset.state = '';
      state.textContent = 'Status unavailable';
    }
    deviceSignature = undefined;
    chat.setReady(false);
    select(selected?.id);
  } finally {
    refreshing = false;
  }
}

document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });
setInterval(() => { if (!document.hidden) refresh(); }, 1700);
refresh();
