'use strict';

function setupKeyboard(panel, getSpeed, sendRemote) {
  const pad = panel.querySelector('.trackpad');
  const buttons = [...panel.querySelectorAll('[data-pointer], [data-key], [data-scroll]')];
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
  let scrollDistance = 0;
  let scrollStarted = false;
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
    const scroll = Math.max(-720, Math.min(720, wheel));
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
      await sendRemote('input', motion || next.input);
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

  function start(id, x, y) {
    if (!pointers.size) {
      began = performance.now();
      moved = multiTouch = scrollStarted = false;
      tapTravel = scrollDistance = 0;
    }
    if (pointers.size) { moved = true; multiTouch = true; }
    pointers.set(id, { x, y });
  }

  function scrollByPixels(delta) {
    scrollDistance += delta;
    let steps = Math.trunc(scrollDistance / 16);
    if (!scrollStarted && steps === 0 && Math.abs(scrollDistance) >= 5) {
      steps = Math.sign(scrollDistance);
      scrollDistance = 0;
    } else {
      scrollDistance -= steps * 16;
    }
    if (!steps) return;
    scrollStarted = true;
    wheel += steps * 120;
    schedule();
  }

  function move(points) {
    if (!ready || !pointers.size) return;
    let x = 0;
    let y = 0;
    for (const { id, clientX, clientY } of points) {
      const point = pointers.get(id);
      if (!point) continue;
      x += clientX - point.x;
      y += clientY - point.y;
      pointers.set(id, { x: clientX, y: clientY });
    }
    tapTravel += Math.hypot(x, y);
    if (tapTravel > 5) moved = true;
    if (pointers.size > 1) scrollByPixels(y / pointers.size);
    else if (moved && !multiTouch) {
      const sensitivity = 1.4 * getSpeed() / 100;
      xDelta += x * sensitivity;
      yDelta += y * sensitivity;
      schedule();
    }
  }

  function finish(id, tap) {
    if (!pointers.delete(id)) return;
    if (!tap) moved = true;
    if (tap && !pointers.size && !moved && performance.now() - began < 450) enqueue({ action: 'click' });
  }

  pad.addEventListener('pointerdown', event => {
    if (!ready || event.button !== 0 || event.pointerType === 'touch') return;
    start(`pointer:${event.pointerId}`, event.clientX, event.clientY);
    pad.setPointerCapture(event.pointerId);
  });
  pad.addEventListener('pointermove', event => {
    if (event.pointerType !== 'touch') move([{ id: `pointer:${event.pointerId}`, clientX: event.clientX, clientY: event.clientY }]);
  });
  pad.addEventListener('pointerup', event => finish(`pointer:${event.pointerId}`, true));
  pad.addEventListener('pointercancel', event => finish(`pointer:${event.pointerId}`, false));
  pad.addEventListener('lostpointercapture', event => finish(`pointer:${event.pointerId}`, false));

  const nonPassive = { passive: false };
  pad.addEventListener('touchstart', event => {
    if (!ready) return;
    event.preventDefault();
    for (const touch of event.changedTouches) start(`touch:${touch.identifier}`, touch.clientX, touch.clientY);
  }, nonPassive);
  pad.addEventListener('touchmove', event => {
    if (!ready) return;
    event.preventDefault();
    move(Array.from(event.changedTouches, touch => ({ id: `touch:${touch.identifier}`, clientX: touch.clientX, clientY: touch.clientY })));
  }, nonPassive);
  pad.addEventListener('touchend', event => {
    if (!ready) return;
    event.preventDefault();
    for (const touch of event.changedTouches) finish(`touch:${touch.identifier}`, true);
  }, nonPassive);
  pad.addEventListener('touchcancel', event => {
    for (const touch of event.changedTouches) finish(`touch:${touch.identifier}`, false);
  });
  pad.addEventListener('wheel', event => {
    if (!ready || event.ctrlKey || !event.deltaY) return;
    event.preventDefault();
    const scale = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? 80 : 1;
    scrollByPixels(-event.deltaY * scale);
  }, nonPassive);

  for (const button of buttons) button.addEventListener('click', () => {
    if (button.dataset.scroll) enqueue({ action: 'scroll', y: Number(button.dataset.scroll) });
    else enqueue(button.dataset.pointer ? { action: button.dataset.pointer } : { action: 'key', key: button.dataset.key });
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
      xDelta = yDelta = wheel = scrollDistance = 0;
      scrollStarted = false;
      for (const request of queued.splice(0)) request.done(false);
    }
    update();
  };
}
