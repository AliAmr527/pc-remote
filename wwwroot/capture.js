'use strict';

(() => {
  const header = document.querySelector('main > header');
  if (!header) return;

  const open = document.createElement('button');
  open.type = 'button';
  open.className = 'capture-entry';
  open.textContent = 'Quick capture';
  open.setAttribute('aria-haspopup', 'dialog');
  open.setAttribute('aria-controls', 'quick-capture');
  (header.querySelector('.top-actions') || header).append(open);

  const dialog = document.createElement('dialog');
  dialog.id = 'quick-capture';
  dialog.className = 'handoff-dialog';
  dialog.setAttribute('aria-labelledby', 'capture-heading');
  dialog.innerHTML = `<h2 id="capture-heading">Quick capture</h2>
    <form id="capture-form">
      <label for="capture-title">Title</label><input id="capture-title" maxlength="120">
      <label for="capture-body">Thought or link</label><textarea id="capture-body" rows="4" maxlength="20000"></textarea>
      <label for="capture-photo">Attach a photo</label>
      <input id="capture-photo" type="file" accept="image/png,image/jpeg,image/webp,image/avif,image/gif,.heic,.heif">
      <p id="capture-feedback" role="status"></p>
      <div class="handoff-actions"><button type="submit" class="primary">Save note</button>
      <button id="capture-close" type="button">Close</button></div>
    </form>`;
  document.body.append(dialog);
  const form = dialog.querySelector('form');
  const title = dialog.querySelector('#capture-title');
  const body = dialog.querySelector('#capture-body');
  const photo = dialog.querySelector('#capture-photo');
  const feedback = dialog.querySelector('#capture-feedback');
  const close = dialog.querySelector('#capture-close');
  const save = form.querySelector('[type=submit]');
  const route = pcView ? 'portal/extra/' : 'extra/';
  let busy = false;
  let attachment;

  open.addEventListener('click', () => {
    dialog.showModal();
    if (matchMedia('(pointer: fine)').matches) body.focus();
  });
  close.addEventListener('click', () => dialog.close());
  dialog.addEventListener('cancel', event => { if (busy) event.preventDefault(); });
  photo.addEventListener('change', () => { attachment = undefined; });

  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (busy) return;
    const file = photo.files[0];
    const text = body.value.trim();
    const heading = title.value.trim();
    if (!text && !heading && !file) {
      feedback.textContent = 'Write a note or choose a photo.';
      return;
    }
    if (file && (file.size > 25_000_000 || !/\.(png|jpe?g|webp|avif|gif|heic|heif)$/i.test(file.name))) {
      feedback.textContent = 'Choose a supported photo up to 25 MB.';
      return;
    }

    busy = true;
    const fields = [title, body, photo, close, save];
    for (const field of fields) field.disabled = true;
    feedback.textContent = 'Saving note…';
    try {
      if (file && !attachment) attachment = await uploadPersonalFile(file, route);
      const saved = await api(`${route}personal/notes`, {
        title: heading || (text.split('\n')[0] || file?.name || 'Quick note').slice(0, 120),
        body: text, revision: 0, photo: attachment?.id
      });
      form.reset();
      attachment = undefined;
      const link = document.createElement('a');
      link.href = appHref('/personal/', { note: saved.id });
      link.textContent = 'Open note';
      feedback.replaceChildren('Saved. ', link);
    } catch (error) {
      feedback.textContent = error.status === 401 ? 'Pair this device before saving a note.' : error.message;
    } finally {
      busy = false;
      for (const field of fields) field.disabled = false;
    }
  });
})();
