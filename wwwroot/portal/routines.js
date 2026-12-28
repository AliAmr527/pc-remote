'use strict';

const renderRoutinePanel = (() => {
  const form = document.getElementById('routine-form');
  const name = document.getElementById('routine-name');
  const steps = document.getElementById('routine-steps');
  const list = document.getElementById('dashboard-routines');
  const note = document.getElementById('routine-note');
  const empty = document.getElementById('empty-routines');
  const add = document.getElementById('add-step');
  let commands = [];
  let outputs = [];
  let current = null;
  let signature;

  function makeButton(text, label, callback) {
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = text;
    if (label) button.setAttribute('aria-label', label);
    button.addEventListener('click', callback);
    return button;
  }

  function addStep(step = { action: 'volume', value: '30' }) {
    if (steps.children.length >= 8) return;
    const row = document.createElement('li');
    const type = document.createElement('select');
    type.setAttribute('aria-label', 'Step action');
    type.append(new Option('Set volume', 'volume'), new Option('Run command', 'command'), new Option('Wait', 'wait'),
      new Option('Set audio output', 'output'), new Option('Play', 'play'), new Option('Pause', 'pause'),
      new Option('Next track', 'next'), new Option('Previous track', 'previous'), new Option('Stop playback', 'stop'),
      new Option('Mute microphone', 'mic-mute'), new Option('Unmute microphone', 'mic-unmute'));
    type.value = step.action;
    const value = document.createElement('span');
    function updateValue(supplied) {
      value.replaceChildren();
      if (type.value === 'command' || type.value === 'output') {
        const output = type.value === 'output';
        const picker = document.createElement('select');
        picker.setAttribute('aria-label', output ? 'Audio output' : 'Command');
        picker.required = true;
        const choices = output ? outputs : commands;
        picker.append(new Option(output ? 'Choose an audio output' : 'Choose a command', ''),
          ...choices.map(choice => new Option(choice.label, choice.id)));
        if (supplied && !choices.some(choice => choice.id === supplied)) picker.add(new Option('Previously selected (unavailable)', supplied));
        picker.value = supplied || '';
        value.append(picker);
      } else if (type.value === 'volume' || type.value === 'wait') {
        const number = document.createElement('input');
        number.type = 'number';
        number.className = 'field-input';
        number.required = true;
        number.min = type.value === 'volume' ? 0 : 1;
        number.max = type.value === 'volume' ? 100 : 5;
        number.value = supplied || (type.value === 'volume' ? '30' : '2');
        number.setAttribute('aria-label', type.value === 'volume' ? 'Volume percent' : 'Seconds to wait');
        value.append(number, document.createTextNode(type.value === 'volume' ? ' %' : ' sec'));
      }
    }
    updateValue(step.value);
    type.addEventListener('change', () => updateValue(null));
    const up = makeButton('↑', 'Move step up', () => { if (row.previousElementSibling) steps.insertBefore(row, row.previousElementSibling); });
    const remove = makeButton('Remove', 'Remove step', () => { row.remove(); add.disabled = false; });
    row.append(type, value, up, remove);
    steps.append(row);
    add.disabled = steps.children.length >= 8;
  }

  async function edit(routine) {
    try { outputs = (await api('portal/extra/mixer')).outputs; }
    catch { outputs = []; }
    current = routine?.id || null;
    name.value = routine?.label || '';
    note.textContent = '';
    steps.replaceChildren();
    if (routine) routine.steps.forEach(addStep);
    else addStep();
    form.hidden = false;
    name.focus();
  }

  document.getElementById('new-routine').addEventListener('click', () => edit(null));
  document.getElementById('cancel-routine').addEventListener('click', () => { form.hidden = true; });
  add.addEventListener('click', () => addStep());
  form.addEventListener('submit', async event => {
    event.preventDefault();
    const draft = { label: name.value, steps: [...steps.children].map(row => ({
      action: row.firstElementChild.value,
      value: row.children[1].querySelector('input, select')?.value || null
    })) };
    const save = form.querySelector('[type="submit"]');
    save.disabled = true;
    try {
      await api(current ? `portal/routines/${current}` : 'portal/routines', draft);
      note.textContent = 'Routine saved.';
      form.hidden = true;
      await refresh();
    } catch (error) { note.textContent = error.message; }
    finally { save.disabled = false; }
  });

  return (routines, availableCommands) => {
    commands = availableCommands;
    const nextSignature = JSON.stringify(routines);
    if (signature === nextSignature) return;
    signature = nextSignature;
    empty.hidden = routines.length > 0;
    list.replaceChildren(...routines.map(routine => {
      const row = document.createElement('li');
      const label = document.createElement('span');
      label.textContent = routine.label;
      const modify = makeButton('Edit', `Edit ${routine.label}`, () => edit(routine));
      const remove = makeButton('Remove', `Remove ${routine.label}`, async () => {
        if (!window.confirm(`Remove the routine “${routine.label}”?`)) return;
        try { await api(`portal/routines/${routine.id}/remove`, {}); await refresh(); }
        catch (error) { note.textContent = error.message; }
      });
      row.append(label, modify, remove);
      return row;
    }));
  };
})();
