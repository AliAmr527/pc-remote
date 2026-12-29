'use strict';

async function api(path, body) {
  const controller = new AbortController();
  const upload = body instanceof FormData;
  const restoring = path.includes('/layouts/') && path.endsWith('/restore');
  const timeout = setTimeout(() => controller.abort(), restoring ? 90000 : upload ? 50000 : /^(portal\/remote\/)?routines\//.test(path) ? 55000 : 6500);
  const options = { cache: 'no-store', signal: controller.signal };
  if (body !== undefined) {
    options.method = 'POST';
    options.headers = { 'X-PC-Remote': '1' };
    if (!upload) options.headers['Content-Type'] = 'application/json';
    options.body = upload ? body : JSON.stringify(body);
  }
  try {
    const response = await fetch(`/api/${path}`, options);
    const data = response.headers.get('Content-Type')?.includes('json') ? await response.json() : null;
    if (response.ok) return data;

    const message = response.status === 429 ? 'Too many attempts. Try again in a minute.' :
      data?.message || 'The PC could not complete the request.';
    const error = new Error(message);
    error.status = response.status;
    throw error;
  } finally {
    clearTimeout(timeout);
  }
}

const uploads = new WeakMap();
const resumeStorage = 'pc-remote-resumable-uploads';
const resumeLifetime = 24 * 60 * 60 * 1000;

function resumeEntries() {
  try {
    const entries = JSON.parse(localStorage.getItem(resumeStorage));
    return Array.isArray(entries) ? entries.filter(entry => entry && entry.until > Date.now() && /^[a-f0-9]{32}$/.test(entry.id)) : [];
  } catch { return []; }
}

function rememberUpload(upload, pending) {
  try {
    const entries = resumeEntries().filter(entry => entry.key !== upload.key);
    if (pending) entries.unshift({ key: upload.key, id: upload.id, until: Date.now() + resumeLifetime });
    localStorage.setItem(resumeStorage, JSON.stringify(entries.slice(0, 32)));
  } catch {}
}

async function uploadKey(file, prefix) {
  // A small sample distinguishes reselected files without reading the entire file or storing its contents.
  let checksum = 2166136261;
  function mix(bytes) {
    for (const byte of bytes) checksum = Math.imul(checksum ^ byte, 16777619);
  }
  mix(new TextEncoder().encode(JSON.stringify([prefix, file.name, file.size, file.lastModified])));
  const block = 32768;
  const offsets = new Set([0, Math.max(0, Math.floor((file.size - block) / 2)), Math.max(0, file.size - block)]);
  for (const start of offsets) mix(new Uint8Array(await file.slice(start, start + block).arrayBuffer()));
  return `${file.size}:${(checksum >>> 0).toString(16)}`;
}

async function uploadPersonalFile(file, prefix = 'extra/', onProgress) {
  if (file.size === 0) throw new Error('Choose a file with content.');
  if (file.size > 10_000_000_000) throw new Error('Choose a file up to 10 GB.');

  let upload = uploads.get(file);
  if (!upload || upload.prefix !== prefix) {
    const key = await uploadKey(file, prefix);
    const saved = resumeEntries().find(entry => entry.key === key);
    upload = { prefix, key, id: saved?.id || messageId() };
    uploads.set(file, upload);
  }
  rememberUpload(upload, true);
  const draft = { name: file.name, size: file.size };
  const routeForUpload = () => `${prefix}personal/uploads/${upload.id}`;
  let state;
  try { state = await api(routeForUpload(), draft); }
  catch (error) {
    if (error.status !== 404) throw error;
    // A new pairing can no longer resume files from the previous device identity.
    upload.id = messageId();
    rememberUpload(upload, true);
    state = await api(routeForUpload(), draft);
  }
  onProgress?.(state.offset / file.size);

  while (!state.file) {
    const offset = state.offset;
    if (!Number.isSafeInteger(offset) || offset < 0 || offset >= file.size) throw new Error('The PC reported an invalid upload position.');
    const chunk = file.slice(offset, offset + 8 * 1024 * 1024);
    state = await sendFileChunk(routeForUpload(), chunk, offset, fraction => onProgress?.(Math.min(1, (offset + fraction * chunk.size) / file.size)));
    if (!state || state.offset <= offset) throw new Error('The upload could not advance. Retry to resume it.');
  }
  rememberUpload(upload, false);
  return state.file;
}

async function discardPersonalUpload(file) {
  const upload = uploads.get(file);
  if (!upload) return;
  await api(`${upload.prefix}personal/uploads/${upload.id}/cancel`, {});
  rememberUpload(upload, false);
  uploads.delete(file);
}

function sendFileChunk(route, chunk, offset, onProgress) {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    let stallTimer;
    function watchProgress() {
      clearTimeout(stallTimer);
      stallTimer = setTimeout(() => request.abort(), 180000);
    }
    request.upload.addEventListener('progress', ({ loaded }) => {
      watchProgress();
      onProgress(loaded / chunk.size);
    });
    request.upload.addEventListener('load', watchProgress);
    request.addEventListener('load', () => {
      if (request.status >= 200 && request.status < 300) resolve(request.response);
      else reject(Object.assign(new Error(request.response?.message ||
        (request.status === 429 ? 'Too many uploads are running. Retry this file shortly.' : `Upload failed (${request.status}).`)),
        { status: request.status }));
    });
    request.addEventListener('error', () => reject(new Error('Connection lost. Retry to resume from the saved position.')));
    request.addEventListener('abort', () => reject(new Error('The upload stalled. Retry to resume from the saved position.')));
    request.addEventListener('loadend', () => clearTimeout(stallTimer));
    request.open('POST', `/api/${route}/chunk?offset=${offset}`);
    request.responseType = 'json';
    request.setRequestHeader('Content-Type', 'application/octet-stream');
    request.setRequestHeader('X-PC-Remote', '1');
    request.send(chunk);
    watchProgress();
  });
}

function messageId() {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, '0')).join('');
}

function webAddress(text) {
  if (!/^https?:\/\/[^\s]+$/i.test(text)) return null;
  try {
    const url = new URL(text);
    return !url.username && !url.password ? url.href : null;
  } catch { return null; }
}

async function copyChatText(text, root = document.body) {
  if (navigator.clipboard?.writeText) {
    try { await navigator.clipboard.writeText(text); return true; } catch {}
  }
  const field = document.createElement('textarea');
  field.className = 'copy-buffer';
  field.value = text;
  field.readOnly = true;
  const focused = document.activeElement;
  root.append(field);
  field.focus({ preventScroll: true });
  field.select();
  field.setSelectionRange(0, field.value.length);
  try { return document.execCommand('copy'); }
  catch { return false; }
  finally { field.remove(); focused?.focus({ preventScroll: true }); }
}

function setupClipboardHandoff(root, actions) {
  const open = document.createElement('button');
  open.type = 'button';
  open.textContent = 'Clipboard';
  open.setAttribute('aria-haspopup', 'dialog');
  actions.append(open);

  const dialog = document.createElement('dialog');
  dialog.className = 'handoff-dialog';
  dialog.setAttribute('aria-labelledby', 'handoff-title');
  dialog.innerHTML = `<h2 id="handoff-title">Clipboard handoff</h2>
    <form id="handoff-send">
      <label for="handoff-out">Text to send</label>
      <textarea id="handoff-out" rows="3" maxlength="20000" placeholder="Paste text here"></textarea>
      <button id="handoff-paste" type="button" hidden>Paste from clipboard</button>
      <button class="primary" type="submit">Send text</button>
    </form>
    <label for="handoff-in">Received text</label>
    <textarea id="handoff-in" rows="3" readonly></textarea>
    <div class="handoff-actions"><button id="handoff-refresh" type="button">Refresh</button>
    <button id="handoff-copy" type="button" disabled>Copy</button></div>
    <p id="handoff-note" role="status"></p>
    <form method="dialog"><button value="close">Close</button></form>`;
  root.append(dialog);
  const out = dialog.querySelector('#handoff-out');
  const incoming = dialog.querySelector('#handoff-in');
  const copy = dialog.querySelector('#handoff-copy');
  const feedback = dialog.querySelector('#handoff-note');
  const paste = dialog.querySelector('#handoff-paste');
  paste.hidden = !navigator.clipboard?.readText;
  paste.addEventListener('click', async () => {
    const path = current;
    try {
      const text = await navigator.clipboard.readText();
      if (dialog.open && current === path) out.value = text.slice(0, out.maxLength);
    } catch {
      out.focus();
      feedback.textContent = 'Paste directly into the text box.';
    }
  });
  let current;
  let expiryTimer;

  async function refresh() {
    const path = current;
    if (!path) return;
    try {
      const { item } = await api(path);
      if (current !== path || !dialog.open) return;
      clearTimeout(expiryTimer);
      incoming.value = item?.text || '';
      copy.disabled = !incoming.value;
      feedback.textContent = incoming.value ? 'Text expires 15 minutes after sending.' : 'No recent clipboard text.';
      if (item) expiryTimer = setTimeout(() => {
        incoming.value = '';
        copy.disabled = true;
        feedback.textContent = 'Clipboard text expired.';
      }, Math.max(0, Date.parse(item.expiresAt) - Date.now()));
    } catch (error) {
      if (current === path && dialog.open) feedback.textContent = error.message;
    }
  }

  open.addEventListener('click', () => {
    incoming.value = '';
    copy.disabled = true;
    feedback.textContent = '';
    dialog.showModal();
    out.focus();
    refresh();
  });
  dialog.addEventListener('close', () => {
    clearTimeout(expiryTimer);
    incoming.value = '';
  });
  dialog.querySelector('#handoff-refresh').addEventListener('click', refresh);
  copy.addEventListener('click', async () => {
    if (await copyChatText(incoming.value, dialog)) feedback.textContent = 'Copied.';
    else {
      incoming.focus();
      incoming.select();
      feedback.textContent = 'Touch and hold the selected text and choose Copy.';
    }
  });
  dialog.querySelector('#handoff-send').addEventListener('submit', async event => {
    event.preventDefault();
    const path = current;
    if (!path || !out.value.trim()) return;
    const send = event.submitter;
    const text = out.value;
    send.disabled = true;
    try {
      await api(path, { text });
      if (path !== current) return;
      if (out.value === text) out.value = '';
      feedback.textContent = 'Sent to the other device.';
    } catch (error) {
      if (path === current) feedback.textContent = error.message;
    } finally { send.disabled = false; }
  });

  return {
    update(thread, ready) {
      const endpoint = thread?.replace(/chat$/, 'clipboard');
      if (endpoint !== current) {
        if (dialog.open) dialog.close();
        current = endpoint;
        out.value = '';
      }
      open.disabled = !ready || !endpoint;
      if (!ready && dialog.open) dialog.close();
    }
  };
}

function shareButton(label, click) {
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = label;
  button.addEventListener('click', click);
  return button;
}

function shareLink(label, href, newPage = false) {
  const link = document.createElement('a');
  link.href = href;
  link.textContent = label;
  if (newPage) { link.target = '_blank'; link.rel = 'noopener noreferrer'; }
  return link;
}

async function quickShare(message, asset, isPc) {
  if (!asset && navigator.share) {
    try { await navigator.share({ text: message.text }); return; }
    catch (error) { if (error.name === 'AbortError') return; }
  }

  const dialog = document.createElement('dialog');
  const heading = document.createElement('h2');
  const detail = document.createElement('p');
  const options = document.createElement('div');
  const controller = new AbortController();
  dialog.className = 'quick-share';
  heading.id = 'quick-share-title';
  heading.textContent = asset ? 'Share photo' : 'Share text';
  dialog.setAttribute('aria-labelledby', heading.id);
  detail.className = 'quick-share-detail';
  detail.setAttribute('role', 'status');
  options.className = 'quick-share-actions';
  const done = shareButton('Done', () => dialog.close());

  if (asset) {
    detail.textContent = isPc ? message.text : 'Open the photo and touch and hold it to share, or download it to Files.';
    options.append(shareLink('Open photo', asset, true), shareLink('Download photo', `${asset}?download=true`));
    if (navigator.share && navigator.canShare) {
      fetch(asset, { signal: controller.signal }).then(async response => {
        if (!response.ok) return;
        const file = new File([await response.blob()], message.text, { type: message.photo.type });
        if (!dialog.open || !navigator.canShare({ files: [file] })) return;
        options.prepend(shareButton('Share photo', async () => {
          try { await navigator.share({ files: [file] }); dialog.close(); }
          catch (error) { if (error.name !== 'AbortError') detail.textContent = 'Open or download the photo to share it.'; }
        }));
      }).catch(() => {});
    }
  } else {
    detail.textContent = 'Copy the message or start an email draft.';
    options.append(shareButton('Copy text', async () => {
      detail.textContent = await copyChatText(message.text, dialog) ? 'Copied.' : 'Select the message text to copy it.';
    }), shareLink('Email draft', `mailto:?body=${encodeURIComponent(message.text)}`));
    const text = document.createElement('p');
    text.className = 'quick-share-sample';
    text.textContent = message.text;
    dialog.append(heading, text, detail, options);
  }

  options.append(done);
  if (asset) dialog.append(heading, detail, options);
  dialog.addEventListener('close', () => { controller.abort(); dialog.remove(); }, { once: true });
  document.body.append(dialog);
  dialog.showModal();
}

function setupFileSend(root, actions) {
  const open = document.createElement('button');
  open.type = 'button';
  open.textContent = 'Send files';
  open.setAttribute('aria-haspopup', 'dialog');
  actions.append(open);
  const dialog = document.createElement('dialog');
  dialog.className = 'handoff-dialog';
  dialog.setAttribute('aria-labelledby', 'send-files-heading');
  dialog.innerHTML = `<h2 id="send-files-heading">Send files to device</h2>
    <form>
      <label for="send-files-picker">Choose files</label>
      <input type="file" id="send-files-picker" multiple required>
      <ul aria-label="File transfer progress"></ul>
      <p role="status"></p>
      <div class="handoff-actions"><button class="primary" type="submit">Send files</button><button type="button" id="send-files-close">Close</button></div>
    </form>`;
  root.append(dialog);
  const form = dialog.querySelector('form');
  const picker = form.querySelector('input');
  const list = form.querySelector('ul');
  const feedback = form.querySelector('p');
  const close = form.querySelector('#send-files-close');
  const send = form.querySelector('[type=submit]');
  let target;
  let ready = false;
  let busy = false;
  let rows = [];

  picker.addEventListener('change', () => {
    for (const row of rows.filter(row => !row.shared)) discardPersonalUpload(row.file).catch(() => {});
    rows = [...picker.files].map(file => {
      const row = document.createElement('li');
      const label = document.createElement('strong');
      label.textContent = file.name;
      const meter = document.createElement('progress');
      meter.max = 1;
      meter.value = 0;
      meter.setAttribute('aria-label', `Transfer progress for ${file.name}`);
      const detail = document.createElement('span');
      row.append(label, meter, detail);
      return { file, row, meter, detail, shared: false };
    });
    list.replaceChildren(...rows.map(item => item.row));
  });

  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (!target || !ready || busy) return;
    const destination = target;
    busy = true;
    close.disabled = send.disabled = picker.disabled = true;
    const waiting = rows.filter(row => !row.shared);
    const total = waiting.length;
    feedback.textContent = 'Sending files…';
    try {
      await Promise.all([0, 1].map(async () => {
        while (waiting.length && target === destination && ready) {
          const item = waiting.shift();
          try {
            item.detail.textContent = 'Uploading…';
            const saved = await uploadPersonalFile(item.file, 'portal/extra/', progress => { item.meter.value = progress; });
            await api(`${destination}/${saved.id}`, {});
            item.shared = true;
            item.detail.textContent = 'Ready to download';
          } catch (error) { item.detail.textContent = error.message; }
        }
      }));
      feedback.textContent = rows.every(row => row.shared)
        ? (total ? 'Sent. Find these files under Personal → Files on the receiving device.' : 'Files already sent.')
        : 'Retry to continue the remaining transfers.';
    } finally {
      busy = false;
      close.disabled = picker.disabled = false;
      send.disabled = !ready || !target;
    }
  });
  open.addEventListener('click', () => dialog.showModal());
  close.addEventListener('click', () => dialog.close());
  dialog.addEventListener('cancel', event => { if (busy) event.preventDefault(); });

  return {
    update(thread, connected) {
      const next = thread?.replace(/chat$/, 'files');
      if (next !== target && !busy) {
        for (const row of rows.filter(row => !row.shared)) discardPersonalUpload(row.file).catch(() => {});
        rows = [];
        form.reset();
        list.replaceChildren();
        feedback.textContent = '';
      }
      target = next;
      ready = connected;
      open.disabled = !connected || !target;
      if (!busy) send.disabled = open.disabled;
    }
  };
}

function createChat(root, { isPc }) {
  const form = root.querySelector('.chat-compose');
  const input = form.querySelector('textarea');
  const send = form.querySelector('button');
  const photoForm = root.querySelector('.chat-photo');
  const photoInput = photoForm.querySelector('input');
  const sendPhoto = photoForm.querySelector('button');
  const log = root.querySelector('.chat-log');
  const empty = root.querySelector('.chat-empty');
  const feedback = root.querySelector('[data-chat-feedback]');
  const clear = root.querySelector('.chat-clear');
  const clearAll = root.querySelector('.all-chats-clear');
  const heading = root.querySelector('h2');
  const actions = document.createElement('div');
  actions.className = 'chat-accessories';
  photoForm.after(actions);
  const clipboard = setupClipboardHandoff(root, actions);
  const fileSend = isPc ? setupFileSend(root, actions) : null;
  const dialog = document.createElement('dialog');
  dialog.className = 'chat-delete-dialog';
  dialog.innerHTML = `<h2 id="chat-delete-heading"></h2><p id="chat-delete-detail"></p>
    <form method="dialog"><button value="cancel" autofocus>Cancel</button>
    <button class="danger-text" value="delete">Delete</button></form>`;
  dialog.setAttribute('aria-labelledby', 'chat-delete-heading');
  dialog.setAttribute('aria-describedby', 'chat-delete-detail');
  root.append(dialog);
  const drafts = new Map();
  const retries = new Map();
  const timeFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
  let thread = null;
  let ready = false;
  let sending = null;
  let rendered = [];
  let loadVersion = 0;
  let readError = '';
  let photoRetry;
  let deletion;
  let deleting = false;

  function update() {
    input.disabled = !ready || !thread || sending === thread || deleting;
    send.disabled = input.disabled || Boolean(sending) || !input.value.trim();
    photoInput.disabled = input.disabled;
    sendPhoto.disabled = photoInput.disabled || Boolean(sending) || !photoInput.files.length;
    const canDelete = ready && !sending && !deleting;
    clear.disabled = !canDelete || !thread || !rendered.length;
    if (clearAll) clearAll.disabled = !canDelete;
    for (const button of log.querySelectorAll('.message-delete')) button.disabled = !canDelete;
    clipboard.update(thread, ready);
    fileSend?.update(thread, ready);
  }

  function setThread(path) {
    if (thread === path) return;
    thread = path;
    loadVersion++;
    rendered = [];
    log.replaceChildren();
    empty.hidden = true;
    feedback.textContent = '';
    readError = '';
    photoForm.reset();
    photoRetry = undefined;
    input.value = drafts.get(thread) || '';
    update();
  }

  function setReady(value) {
    if (ready === value) return;
    ready = value;
    update();
  }

  function confirmDeletion(path, title, detail, success) {
    deletion = { path, success, thread };
    dialog.querySelector('h2').textContent = title;
    dialog.querySelector('p').textContent = detail;
    dialog.returnValue = 'cancel';
    dialog.showModal();
  }

  clear.addEventListener('click', () => confirmDeletion(`${thread}/clear`, 'Clear this chat?',
    'This permanently deletes every message and photo in this conversation from the PC and the paired device.',
    'Chat cleared.'));
  clearAll?.addEventListener('click', () => confirmDeletion('portal/chat/clear', 'Clear all chats?',
    'This permanently deletes all messages and chat photos for every paired device.',
    'All chats cleared.'));

  dialog.addEventListener('close', async () => {
    const request = deletion;
    deletion = undefined;
    const all = request?.path === 'portal/chat/clear';
    if (dialog.returnValue !== 'delete' || !request || !ready || deleting || sending || (!all && request.thread !== thread)) return;
    deleting = true;
    update();
    feedback.textContent = 'Deleting…';
    try {
      const result = await api(request.path, {});
      await refresh();
      if (all || request.thread === thread) {
        feedback.textContent = result.cleanupPending
          ? `${request.success} Some photos could not be removed from disk. PC Remote will retry during the next photo upload or chat deletion.`
          : request.success;
        if (!document.activeElement || document.activeElement === document.body) heading.focus({ preventScroll: true });
      }
    } catch (error) {
      if (all || request.thread === thread)
        feedback.textContent = error.status ? error.message : 'Could not confirm deletion. Check the chat before retrying.';
    } finally {
      deleting = false;
      update();
    }
  });

  function bubble(message) {
    const item = document.createElement('li');
    item.className = 'chat-message';
    if (message.fromPc === isPc) item.classList.add('mine');

    const text = document.createElement('p');
    text.textContent = message.text;
    const time = document.createElement('time');
    time.dateTime = message.sentAt;
    time.textContent = timeFormat.format(new Date(message.sentAt));
    const sender = document.createElement('span');
    sender.className = 'sr-only';
    sender.textContent = message.fromPc === isPc ? 'You sent' : (isPc ? 'Device sent' : 'PC sent');
    item.append(sender);
    const tools = document.createElement('div');
    tools.className = 'message-tools';
    if (message.photo) {
      const asset = `/api/${thread}/photo/${message.id}`;
      if (message.photo.type !== 'image/heic') {
        const image = document.createElement('img');
        image.src = asset;
        image.alt = message.text;
        image.loading = 'lazy';
        image.addEventListener('error', () => { image.hidden = true; });
        item.append(image);
      }
      const share = shareButton('Share', () => quickShare(message, asset, isPc));
      share.className = 'message-share';
      share.setAttribute('aria-label', `Share photo ${message.text}`);
      const download = shareLink(`Download ${message.text}`, `${asset}?download=true`);
      download.setAttribute('aria-label', `Download ${message.text}`);
      tools.append(share, download);
    } else {
      item.append(text);
      const copy = document.createElement('button');
      copy.type = 'button';
      copy.textContent = 'Copy';
      copy.addEventListener('click', async () => {
        feedback.textContent = await copyChatText(message.text) ? 'Copied.' : 'Touch and hold the message to copy it.';
      });
      const share = shareButton('Share', () => quickShare(message, null, isPc));
      share.className = 'message-share';
      share.setAttribute('aria-label', 'Share text message');
      tools.append(share, copy);
      const address = webAddress(message.text);
      if (address && isPc) {
        const link = document.createElement('a');
        link.href = address;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.textContent = 'Open link';
        tools.append(link);
      } else if (address) {
        const open = document.createElement('button');
        open.type = 'button';
        open.textContent = 'Open on PC';
        open.addEventListener('click', async () => {
          open.disabled = true;
          try { await api('link/open', { address }); feedback.textContent = 'Opened on the PC.'; }
          catch (error) { feedback.textContent = error.status ? error.message : 'Could not reach the PC.'; }
          finally { open.disabled = false; }
        });
        tools.append(open);
      }
    }
    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'message-delete';
    remove.textContent = 'Delete';
    remove.setAttribute('aria-label', message.photo ? `Delete photo ${message.text}` : 'Delete message');
    remove.addEventListener('click', () => confirmDeletion(`${thread}/delete/${message.id}`,
      message.photo ? 'Delete this photo?' : 'Delete this message?',
      'It will be permanently removed from this chat on both devices.',
      message.photo ? 'Photo deleted.' : 'Message deleted.'));
    tools.append(remove);
    item.append(tools, time);
    return item;
  }

  async function refresh() {
    if (!thread || !ready) return;
    const version = ++loadVersion;
    try {
      const messages = await api(thread);
      if (version !== loadVersion) return;
      const ids = messages.map(message => message.id);
      const previousCount = rendered.length;
      const canAppend = rendered.every((id, index) => id === ids[index]);
      const scrollTop = log.scrollTop;
      const atBottom = log.scrollHeight - log.scrollTop - log.clientHeight < 36;
      if (canAppend) {
        const arrivals = messages.slice(rendered.length).map(bubble);
        if (rendered.length) for (const item of arrivals) item.classList.add('chat-arrival');
        log.append(...arrivals);
      }
      else log.replaceChildren(...messages.map(bubble));
      rendered = ids;
      empty.hidden = ids.length > 0;
      if (!canAppend || ids.length !== previousCount) update();
      if (atBottom) log.scrollTop = log.scrollHeight;
      else if (!canAppend) log.scrollTop = scrollTop;
      if (readError && feedback.textContent === readError) feedback.textContent = '';
      readError = '';
      return true;
    } catch (error) {
      if (version !== loadVersion) return;
      empty.hidden = true;
      if (!feedback.textContent || feedback.textContent === readError) {
        readError = error.status ? error.message : 'Could not load messages. Reconnecting…';
        feedback.textContent = readError;
      }
    }
  }

  input.addEventListener('input', () => {
    drafts.set(thread, input.value);
    feedback.textContent = '';
    update();
  });

  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (send.disabled || sending) return;
    const path = thread;
    const text = input.value.trim();
    let draft = retries.get(path);
    if (draft?.text !== text) {
      draft = { id: messageId(), text };
      retries.set(path, draft);
    }
    sending = path;
    feedback.textContent = '';
    update();
    try {
      await api(path, draft);
      retries.delete(path);
      drafts.delete(path);
      if (thread === path) {
        input.value = '';
        await refresh();
        log.scrollTop = log.scrollHeight;
      }
    } catch (error) {
      if (thread === path) feedback.textContent = error.status ? error.message : 'Connection lost. Try sending again.';
    } finally {
      sending = null;
      update();
    }
  });

  photoInput.addEventListener('change', () => {
    photoRetry = undefined;
    feedback.textContent = '';
    update();
  });
  photoForm.addEventListener('submit', async event => {
    event.preventDefault();
    if (sendPhoto.disabled || sending) return;
    const path = thread;
    const photo = photoInput.files[0];
    if (photo.size > 12 * 1024 * 1024) { feedback.textContent = 'Choose a photo up to 12 MB.'; return; }
    const data = new FormData();
    photoRetry ||= messageId();
    data.append('id', photoRetry);
    data.append('photo', photo);
    sending = path;
    update();
    feedback.textContent = 'Sending photo…';
    try {
      await api(`${path}/photo`, data);
      if (thread === path) {
        photoRetry = undefined;
        photoForm.reset();
        feedback.textContent = '';
        await refresh();
        log.scrollTop = log.scrollHeight;
      }
    } catch (error) {
      if (thread === path) feedback.textContent = error.status ? error.message : 'Connection lost. Try sending again.';
    } finally {
      sending = null;
      update();
    }
  });

  update();
  return { setThread, setReady, refresh };
}
