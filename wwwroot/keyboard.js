'use strict';

function setupKeyboard(panel, getSpeed) {
  const pad = panel.querySelector('.trackpad');
  const buttons = [...panel.querySelectorAll('[data-pointer], [data-key]')];
  const form = panel.querySelector('#keyboard-form');
  const text = form.querySelector('textarea');
  const submit = form.querySelector('button');
  const note = panel.querySelector('#keyboard-note');
  const pointers = new Map();
  const queued = [];
  let ready = false;
  let sendingText = false;
  let pumping = false;
  let timer = 0;
  let xDelta = 0;
  let yDelta = 0;
  let wheel = 0;
  let moved = false;
  let multiTouch = false;
  let tapTravel = 0;
  let began = 0;

  function update() {
    for (const button of buttons) button.disabled = !ready;
    text.disabled = !ready;
    submit.disabled = !ready || sendingText || !text.value.length;
  }

  function schedule() {
    if (!timer && !pumping) timer = setTimeout(pump, 28);
  }

  function takeMotion() {
    const x = Math.trunc(Math.max(-512, Math.min(512, xDelta)));
    const y = Math.trunc(Math.max(-512, Math.min(512, yDelta)));
    if (x || y) {
      xDelta -= x;
      yDelta -= y;
      return { action: 'move', x, y };
    }
    const scroll = Math.max(-720, Math.min(720, Math.trunc(wheel / 120) * 120));
    if (scroll) {
      wheel -= scroll;
      return { action: 'scroll', y: scroll };
    }
    return null;
  }

  async function pump() {
    timer = 0;
    if (!ready || pumping) return;
    let motion = takeMotion();
    const next = motion ? null : queued.shift();
    if (!motion && !next) return;
    pumping = true;
    try {
      await api('input', motion || next.input);
      next?.done(true);
      if (note.dataset.error === 'true') note.textContent = '';
      note.dataset.error = '';
    } catch (error) {
      next?.done(false);
      note.textContent = error.status ? error.message : 'Could not reach the PC.';
      note.dataset.error = 'true';
    } finally {
      pumping = false;
      schedule();
    }
  }

  function enqueue(input) {
    return new Promise(done => {
      if (!ready || queued.length >= 35) { done(false); return; }
      queued.push({ input, done });
      schedule();
    });
  }

  pad.addEventListener('pointerdown', event => {
    if (!ready || event.button !== 0) return;
    if (!pointers.size) { began = performance.now(); moved = false; multiTouch = false; tapTravel = 0; wheel = 0; }
    if (pointers.size) { moved = true; multiTouch = true; }
    pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
    pad.setPointerCapture(event.pointerId);
  });
  pad.addEventListener('pointermove', event => {
    const point = pointers.get(event.pointerId);
    if (!ready || !point) return;
    const x = event.clientX - point.x;
    const y = event.clientY - point.y;
    pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
    tapTravel += Math.hypot(x, y);
    if (tapTravel > 5) moved = true;
    if (pointers.size > 1) wheel -= y * 4;
    else if (moved && !multiTouch) {
      const sensitivity = 1.4 * getSpeed() / 100;
      xDelta += x * sensitivity;
      yDelta += y * sensitivity;
    }
    schedule();
  });
  pad.addEventListener('pointerup', event => {
    if (!pointers.delete(event.pointerId)) return;
    if (!pointers.size && !moved && performance.now() - began < 450) enqueue({ action: 'click' });
  });
  pad.addEventListener('pointercancel', event => pointers.delete(event.pointerId));
  pad.addEventListener('lostpointercapture', event => pointers.delete(event.pointerId));

  for (const button of buttons) button.addEventListener('click', () => {
    enqueue(button.dataset.pointer ? { action: button.dataset.pointer } : { action: 'key', key: button.dataset.key });
  });
  text.addEventListener('input', update);
  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (submit.disabled) return;
    const draft = text.value;
    sendingText = true;
    update();
    if (await enqueue({ action: 'text', text: draft })) {
      if (text.value === draft) text.value = '';
      note.textContent = 'Typed on the PC.';
    }
    sendingText = false;
    update();
  });

  return value => {
    ready = value;
    if (!ready) {
      pointers.clear();
      xDelta = yDelta = wheel = 0;
      for (const request of queued.splice(0)) request.done(false);
    }
    update();
  };
}
