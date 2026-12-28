'use strict';

const access = el('personal-access');
const noteForm = el('note-form');
const title = el('note-title');
const body = el('note-body');
const upload = el('file-upload');
const uploadProgress = el('file-upload-progress');
const uploadSelected = el('upload-selected');
const pickers = [...upload.querySelectorAll('[data-file-picker]')];
let stagedUploads = [];
let uploadingFile = false;
let storageAvailable = false;
let view = 'notes';
let current = null;
let dirty = false;
let saving = false;
let loadingNotes = false;
let healthy = false;
let notesPage = 0;
let filesPage = 0;
let shelfPage = 0;
let activeFolder = null;
let folderPath = '';
let notesSignature;
let filesSignature;
let inboxSignature;

function updateNote() {
  noteForm.querySelector('[type="submit"]').disabled = !healthy || !dirty || saving;
  el('remove-note').hidden = !current;
  el('remove-note').disabled = !healthy || saving;
  el('note-sync').textContent = dirty ? 'Unsaved changes' : current ? 'Saved on PC' : '';
  for (const row of el('note-list').querySelectorAll('button')) row.setAttribute('aria-pressed', String(row.dataset.note === current?.id));
}

function useNote(note) {
  current = note;
  title.value = note?.title || '';
  body.value = note?.body || '';
  el('note-photo').hidden = !note?.photo;
  if (note?.photo) el('note-photo-open').href = `/api/${extraPrefix}personal/files/${encodeURIComponent(note.photo)}?preview=true`;
  dirty = false;
  el('reload-note').hidden = true;
  el('duplicate-note').hidden = true;
  status(el('note-feedback'));
  updateNote();
}

function ok() {
  healthy = true;
  connection(true);
  access.hidden = true;
}

function offline(error) {
  healthy = false;
  connection(false, error);
  access.hidden = false;
  status(access, error?.status === 401 ? 'Open Controls and pair this iPhone to use Personal.' : errorText(error), true);
  updateNote();
}

function pages(id, page, more) {
  const group = el(id);
  group.hidden = !page && !more;
  group.firstElementChild.disabled = page === 0;
  group.lastElementChild.disabled = !more;
}

function replaceDraft() { return !saving && (!dirty || window.confirm('Replace the unsaved note on this screen?')); }

async function chooseNote(id) {
  if (id === current?.id || !replaceDraft()) return;
  try { useNote(await extraApi(`personal/notes/${encodeURIComponent(id)}`)); }
  catch (error) { status(el('note-feedback'), errorText(error), true); }
}

async function loadNotes(sync = true) {
  if (loadingNotes) return;
  loadingNotes = true;
  try {
    const data = await extraApi(`personal/notes?q=${encodeURIComponent(el('note-search').value)}&page=${notesPage}`);
    ok();
    el('notes-empty').hidden = data.items.length > 0;
    const signature = JSON.stringify(data);
    if (signature !== notesSignature) {
      notesSignature = signature;
      el('note-list').replaceChildren(...data.items.map(note => {
        const row = document.createElement('li');
        const open = action(note.title, () => chooseNote(note.id));
        open.className = 'row-button';
        open.dataset.note = note.id;
        const stamp = document.createElement('span');
        stamp.className = 'muted';
        stamp.textContent = new Date(note.modified).toLocaleString();
        row.append(open, stamp);
        return row;
      }));
    }
    pages('note-pages', notesPage, data.more);
    updateNote();
    if (sync && current && !dirty && !saving) {
      const id = current.id;
      const summary = data.items.find(item => item.id === id);
      if (summary?.revision === current.revision) return;
      try {
        const latest = await extraApi(`personal/notes/${id}`);
        if (current?.id === id && !dirty && !saving && latest.revision !== current.revision) useNote(latest);
      } catch (error) {
        if (error.status === 404 && current?.id === id && !dirty) {
          useNote(null);
          status(el('note-feedback'), 'This note was deleted from another device.');
        }
      }
    }
  } catch (error) { offline(error); }
  finally { loadingNotes = false; }
}

async function saveNote(asNew = false) {
  if (!healthy || saving || (!dirty && !asNew)) return;
  const original = current;
  const draft = { title: title.value, body: body.value, revision: original?.revision || 0 };
  if (asNew && original?.photo) draft.photo = original.photo;
  const route = original && !asNew ? `personal/notes/${original.id}` : 'personal/notes';
  saving = true;
  updateNote();
  status(el('note-feedback'), 'Saving…');
  try {
    const saved = await extraApi(route, draft);
    if (title.value === draft.title && body.value === draft.body) useNote(saved);
    else { current = saved; dirty = true; }
    status(el('note-feedback'), 'Saved.');
    await loadNotes(false);
  } catch (error) {
    status(el('note-feedback'), errorText(error), true);
    if (error.status === 409 && original) {
      el('reload-note').hidden = false;
      el('duplicate-note').hidden = false;
    }
  } finally { saving = false; updateNote(); }
}

noteForm.addEventListener('submit', event => { event.preventDefault(); saveNote(); });
noteForm.addEventListener('input', () => { dirty = true; updateNote(); });
el('new-note').addEventListener('click', () => { if (replaceDraft()) { useNote(null); title.focus(); } });
el('duplicate-note').addEventListener('click', () => saveNote(true));
el('reload-note').addEventListener('click', async () => {
  if (!current || !replaceDraft()) return;
  try { useNote(await extraApi(`personal/notes/${current.id}`)); }
  catch (error) { status(el('note-feedback'), errorText(error), true); }
});
el('remove-note').addEventListener('click', async () => {
  if (!current || saving || !window.confirm(`Delete “${current.title}”?`)) return;
  saving = true;
  updateNote();
  try { await extraApi(`personal/notes/${current.id}/remove`, { revision: current.revision }); useNote(null); await loadNotes(false); }
  catch (error) { status(el('note-feedback'), errorText(error), true); }
  finally { saving = false; updateNote(); }
});

function formatSize(bytes) {
  return bytes < 1024 ? `${bytes} B` : bytes < 1024 ** 2 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / 1024 ** 2).toFixed(1)} MB`;
}

function canPreview(name) { return /\.(pdf|jpe?g|png|gif|webp|avif|txt|log|csv|md|json|mp4|mp3)$/i.test(name); }

function shelfActions(row, path, openPath, canOpen, feedback) {
  const tools = document.createElement('div');
  tools.className = 'list-actions';
  tools.append(downloadLink('Download', path));
  if (canOpen) {
    tools.append(downloadLink('Preview', `${path}${path.includes('?') ? '&' : '?'}preview=true`));
    tools.append(action('Open on PC', async () => {
      try { await openPath(); status(feedback, 'Opened on the PC.'); }
      catch (error) { status(feedback, errorText(error), true); }
    }));
  }
  row.append(tools);
  return tools;
}

async function loadFiles() {
  try {
    const data = await extraApi(`personal/files?q=${encodeURIComponent(el('file-search').value)}&page=${filesPage}`);
    ok();
    storageAvailable = data.available;
    updateUploadControls();
    el('files-empty').hidden = data.files.items.length > 0;
    el('file-location').hidden = !data.location;
    el('file-location').textContent = data.location || '';
    if (!data.available) status(el('file-feedback'), 'The PC Remote storage folder is unavailable.', true);
    const signature = JSON.stringify(data);
    if (filesSignature !== signature) {
      filesSignature = signature;
      el('file-list').replaceChildren(...data.files.items.map(file => {
        const row = document.createElement('li');
        const name = document.createElement('strong');
        name.textContent = file.name;
        const meta = document.createElement('span');
        meta.className = 'muted';
        meta.textContent = `${formatSize(file.bytes)} · ${new Date(file.added).toLocaleDateString()}`;
        row.append(name, meta);
        const path = `personal/files/${file.id}`;
        const tools = shelfActions(row, path, () => extraApi(`${path}/open`, {}), canPreview(file.name), el('file-feedback'));
        tools.append(action('Delete', async () => {
          if (!window.confirm(`Delete ${file.name} from PC Remote storage?`)) return;
          try { await extraApi(`${path}/remove`, {}); status(el('file-feedback'), 'File deleted.'); await loadFiles(); }
          catch (error) { status(el('file-feedback'), errorText(error), true); }
        }));
        return row;
      }));
    }
    pages('file-pages', filesPage, data.files.more);
  } catch (error) {
    storageAvailable = false;
    updateUploadControls();
    offline(error);
  }
}

function updateUploadControls() {
  const blocked = uploadingFile || !storageAvailable;
  for (const button of pickers) button.disabled = blocked;
  uploadSelected.disabled = blocked || !stagedUploads.length;
  const count = stagedUploads.length;
  uploadSelected.textContent = count ? `Upload ${count} ${count === 1 ? 'file' : 'files'}` : 'Upload';
  for (const row of stagedUploads) row.remove.disabled = uploadingFile;
}

function uploadRow(file) {
  const item = document.createElement('li');
  const label = document.createElement('strong');
  label.textContent = file.name;
  const detail = document.createElement('span');
  detail.className = 'muted';
  detail.textContent = formatSize(file.size);
  const meter = document.createElement('progress');
  meter.max = 1;
  meter.value = 0;
  meter.hidden = true;
  meter.setAttribute('aria-label', `Upload progress for ${file.name}`);
  const remove = action('Remove', async () => {
    if (uploadingFile) return;
    stagedUploads = stagedUploads.filter(entry => entry !== row);
    item.remove();
    uploadProgress.hidden = !uploadProgress.childElementCount;
    updateUploadControls();
    try { await discardPersonalUpload(file); }
    catch { status(el('file-feedback'), 'The PC could not clear the unfinished transfer. It will expire.', true); }
  });
  remove.className = 'remove-upload';
  remove.setAttribute('aria-label', `Remove ${file.name} from the upload queue`);
  item.append(label, remove, detail, meter);
  const row = { file, item, detail, meter, remove };
  return row;
}

for (const button of pickers) {
  const picker = el(button.dataset.filePicker);
  button.addEventListener('click', () => picker.click());
  picker.addEventListener('change', () => {
    const chosen = Array.from(picker.files);
    picker.value = '';
    if (!chosen.length || uploadingFile) return;
    stagedUploads.push(...chosen.map(uploadRow));
    uploadProgress.replaceChildren(...stagedUploads.map(row => row.item));
    uploadProgress.hidden = false;
    status(el('file-feedback'));
    updateUploadControls();
  });
}

async function transferFile({ file, item, detail, meter }) {
  item.dataset.state = 'uploading';
  detail.textContent = 'Uploading…';
  meter.value = 0;
  meter.hidden = false;
  try {
    await uploadPersonalFile(file, extraPrefix, fraction => {
      meter.value = fraction;
      if (fraction === 1) detail.textContent = 'Saving on the PC…';
    });
    detail.textContent = 'Saved on the PC';
    item.dataset.state = 'saved';
    return true;
  } catch (error) {
    detail.textContent = error.message || 'Upload failed.';
    item.dataset.state = 'failed';
    return false;
  } finally { meter.hidden = true; }
}

upload.addEventListener('submit', async event => {
  event.preventDefault();
  if (uploadSelected.disabled) return;
  const rows = [...stagedUploads];
  uploadingFile = true;
  const pending = rows.values();
  updateUploadControls();
  const feedback = el('file-feedback');
  const count = rows.length;
  const unit = count === 1 ? 'file' : 'files';
  status(feedback, `Uploading ${count} ${unit}…`);
  let saved = 0;
  async function uploadQueuedFiles() {
    for (const row of pending) {
      if (await transferFile(row)) {
        row.remove.hidden = true;
        saved++;
      }
    }
  }
  try {
    await Promise.all([uploadQueuedFiles(), uploadQueuedFiles()]);
    stagedUploads = rows.filter(row => row.item.dataset.state !== 'saved');
    const result = `${saved} of ${count} ${unit} saved.`;
    status(feedback, stagedUploads.length ? `${result} Retry or remove the remaining files.` : result, stagedUploads.length > 0);
    if (saved) filesPage = 0;
  }
  finally {
    uploadingFile = false;
    updateUploadControls();
    await loadFiles();
  }
});

async function loadShelf() {
  try {
    const folders = await extraApi('personal/shelf');
    ok();
    el('shelf-empty').hidden = folders.length > 0;
    el('folder-list').replaceChildren(...folders.map(folder => {
      const row = document.createElement('li');
      row.append(action(folder.label, () => { activeFolder = folder; folderPath = ''; shelfPage = 0; browse(); }));
      if (pcView) {
        const details = document.createElement('span');
        details.className = 'muted';
        details.textContent = folder.path;
        row.append(details, action('Remove access', async () => {
          if (!window.confirm(`Remove ${folder.label} from the shelf?`)) return;
          try {
            await extraApi(`personal/shelf/${folder.id}/remove`, {});
            if (activeFolder?.id === folder.id) { activeFolder = null; el('folder-browse').hidden = true; }
            await loadShelf();
          } catch (error) { status(el('shelf-feedback'), errorText(error), true); }
        }));
      }
      return row;
    }));
  } catch (error) { offline(error); }
}

async function browse() {
  if (!activeFolder) return;
  const folder = activeFolder;
  const relative = folderPath;
  try {
    const base = `personal/shelf/${folder.id}`;
    const data = await extraApi(`${base}?path=${encodeURIComponent(relative)}&page=${shelfPage}`);
    if (activeFolder?.id !== folder.id || folderPath !== relative) return;
    el('folder-browse').hidden = false;
    el('folder-current').textContent = relative ? `${folder.label} / ${relative}` : folder.label;
    el('shelf-list').replaceChildren(...data.entries.map(entry => {
      const row = document.createElement('li');
      const path = relative ? `${relative}/${entry.name}` : entry.name;
      if (entry.directory) row.append(action(`${entry.name}/`, () => { folderPath = path; shelfPage = 0; browse(); }));
      else {
        const label = document.createElement('strong');
        label.textContent = `${entry.name} · ${formatSize(entry.bytes)}`;
        row.append(label);
        shelfActions(row, `${base}/file?path=${encodeURIComponent(path)}`, () => extraApi(`${base}/open`, { path }), entry.preview, el('shelf-feedback'));
      }
      return row;
    }));
    pages('shelf-pages', shelfPage, data.more);
    status(el('shelf-feedback'), data.entries.length ? '' : 'This folder is empty.');
  } catch (error) { status(el('shelf-feedback'), errorText(error), true); }
}

el('approve-shelf').hidden = !pcView;
el('approve-shelf').addEventListener('submit', async event => {
  event.preventDefault();
  try {
    await extraApi('personal/shelf', { label: el('folder-label').value, path: el('folder-path').value });
    event.target.reset();
    status(el('shelf-feedback'), 'Folder added.');
    await loadShelf();
  } catch (error) { status(el('shelf-feedback'), errorText(error), true); }
});
el('folder-up').addEventListener('click', () => {
  if (!folderPath) { activeFolder = null; el('folder-browse').hidden = true; return; }
  folderPath = folderPath.split('/').slice(0, -1).join('/');
  shelfPage = 0;
  browse();
});

function wireSearch(id, reset, load) {
  let pending;
  el(id).addEventListener('input', () => { clearTimeout(pending); pending = setTimeout(() => { reset(); load(); }, 250); });
}
wireSearch('note-search', () => { notesPage = 0; }, loadNotes);
wireSearch('file-search', () => { filesPage = 0; }, loadFiles);
for (const button of document.querySelectorAll('[data-note-page]')) button.addEventListener('click', () => { notesPage += Number(button.dataset.notePage); loadNotes(); });
for (const button of document.querySelectorAll('[data-file-page]')) button.addEventListener('click', () => { filesPage += Number(button.dataset.filePage); loadFiles(); });
for (const button of document.querySelectorAll('[data-shelf-page]')) button.addEventListener('click', () => { shelfPage += Number(button.dataset.shelfPage); browse(); });
const tabs = [...document.querySelectorAll('[data-view]')];
for (const tab of tabs) tab.addEventListener('click', () => {
  view = tab.dataset.view;
  for (const button of tabs) {
    const active = button.dataset.view === view;
    el(button.dataset.view).hidden = !active;
    button.setAttribute('aria-pressed', String(active));
  }
  if (view === 'files') { loadFiles(); loadInbox(); }
  else if (view === 'shelf') loadShelf();
  else loadNotes();
});
document.addEventListener('visibilitychange', () => { if (!document.hidden && view === 'notes') loadNotes(); });
setInterval(() => { if (!document.hidden && view === 'notes') loadNotes(); }, 3200);
async function loadInbox() {
  if (document.hidden || view !== 'files' || pcView) return;
  try {
    const files = await api('file-inbox');
    const signature = JSON.stringify(files);
    if (signature === inboxSignature) return;
    inboxSignature = signature;
    el('file-inbox').hidden = !files.length;
    el('inbox-list').replaceChildren(...files.map(file => {
      const row = document.createElement('li');
      const link = downloadLink(file.name, `personal/files/${file.id}`);
      const dismiss = action('Dismiss', async () => {
        try { await api(`file-inbox/${file.id}/dismiss`, {}); await loadInbox(); }
        catch (error) { status(el('file-feedback'), errorText(error), true); }
      });
      const detail = document.createElement('span');
      detail.textContent = formatSize(file.bytes);
      row.append(link, detail, dismiss);
      return row;
    }));
  } catch (error) {
    if (error.status === 401) { el('file-inbox').hidden = true; inboxSignature = undefined; }
  }
}
setInterval(loadInbox, 4500);
useNote(null);
const initialView = new URLSearchParams(location.search).get('view');
const initialTab = tabs.find(tab => tab.dataset.view === initialView && initialView !== 'notes');
if (initialTab) initialTab.click();
else {
  const note = new URLSearchParams(location.search).get('note');
  loadNotes().then(() => { if (healthy && note && !dirty) return chooseNote(note); });
}
