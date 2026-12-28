'use strict';

async function api(path, body) {
  const controller = new AbortController();
  const upload = body instanceof FormData;
  const restoring = path.includes('/layouts/') && path.endsWith('/restore');
  const timeout = setTimeout(() => controller.abort(), restoring ? 90000 : upload ? 50000 : path.startsWith('routines/') ? 55000 : 6500);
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

async function uploadPersonalFile(file, prefix = 'extra/', onProgress) {
  if (file.size === 0) throw new Error('Choose a file with content.');
  if (file.size > 10_000_000_000) throw new Error('Choose a file up to 10 GB.');
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    let stallTimer;
    function watchProgress() {
      clearTimeout(stallTimer);
      stallTimer = setTimeout(() => request.abort(), 180000);
    }
    request.upload.addEventListener('progress', ({ loaded }) => {
      watchProgress();
      onProgress?.(Math.min(1, loaded / file.size));
    });
    request.upload.addEventListener('load', () => {
      watchProgress();
      onProgress?.(1);
    });
    request.addEventListener('load', () => {
      if (request.status >= 200 && request.status < 300) resolve(request.response);
      else {
        const error = { 413: 'Choose a file up to 10 GB.', 429: 'Too many uploads are running. Try this file again shortly.' };
        reject(Object.assign(new Error(request.response?.message || error[request.status] || `Upload failed (${request.status}).`),
          { status: request.status }));
      }
    });
    request.addEventListener('error', () => reject(new Error('Connection lost. Choose the file to try again.')));
    request.addEventListener('abort', () => reject(new Error('The upload stopped making progress. Choose the file to try again.')));
    request.addEventListener('loadend', () => clearTimeout(stallTimer));
    request.open('POST', `/api/${prefix}personal/files?name=${encodeURIComponent(file.name)}`);
    request.responseType = 'json';
    request.setRequestHeader('Content-Type', 'application/octet-stream');
    request.setRequestHeader('X-PC-Remote', '1');
    request.send(file);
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
