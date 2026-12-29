'use strict';

window.pcRemoteTheme = (() => {
  const key = 'pc-remote-appearance';
  const root = document.documentElement;
  let saved = { theme: 'studio', motion: 'system', density: 'comfortable', textSize: 'standard' };
  let preview = null;
  let inFlight = false;

  function normalized(input) {
    return {
      theme: ['studio', 'undercity', 'candy-skies', 'berk'].includes(input?.theme) ? input.theme : 'studio',
      motion: input?.motion === 'reduced' ? 'reduced' : 'system',
      density: input?.density === 'compact' ? 'compact' : 'comfortable',
      textSize: input?.textSize === 'large' ? 'large' : 'standard'
    };
  }

  function draw() {
    for (const [name, value] of Object.entries(preview || saved)) {
      if (root.dataset[name] !== value) root.dataset[name] = value;
    }
    const meta = document.querySelector('meta[name="theme-color"]');
    const color = ({ studio: '#f6f5f1', undercity: '#151d20', 'candy-skies': '#fff7ef', berk: '#191f2a' })[(preview || saved).theme];
    if (meta && meta.content !== color) meta.content = color;
  }

  function apply(input) {
    const appearance = normalized(input);
    const changed = Object.keys(appearance).some(name => appearance[name] !== saved[name]);
    saved = appearance;
    if (changed) {
      try { localStorage.setItem(key, JSON.stringify(saved)); } catch {}
    }
    draw();
  }

  async function sync() {
    if (inFlight || document.hidden) return;
    inFlight = true;
    try {
      const response = await fetch('/api/appearance', { cache: 'no-store', signal: AbortSignal.timeout(4000) });
      if (response.ok) apply(await response.json());
    } catch { /* Keep the most recent appearance while the PC is unavailable. */ }
    finally { inFlight = false; }
  }

  try { saved = normalized(JSON.parse(localStorage.getItem(key))); } catch {}
  draw();
  document.addEventListener('visibilitychange', () => { if (!document.hidden) sync(); });
  setInterval(sync, 4500);
  sync();

  return {
    apply,
    preview(input) { preview = input ? normalized(input) : null; draw(); }
  };
})();
