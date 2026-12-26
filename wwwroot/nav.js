'use strict';

const pcView = ['127.0.0.1', 'localhost'].includes(location.hostname.toLowerCase())
  && (location.pathname.startsWith('/portal') || new URLSearchParams(location.search).get('from') === 'pc');

const appNav = (() => {
  const nav = document.getElementById('app-nav');
  if (!nav) return null;
  const suffix = pcView ? '?from=pc' : '';
  const shared = [
    ['desktop', 'Desktop', '/tools/' + suffix, 3],
    ['personal', 'Personal', '/personal/' + suffix, 4],
    ['settings', 'Settings', '/settings/' + suffix, 5]
  ];
  const entries = pcView ? [['dashboard', 'Dashboard', '/portal/', 6], ...shared] : [
    ['controls', 'Remote', '/?view=controls', 0],
    ['keyboard', 'Keys', '/?view=keyboard', 1],
    ['chat', 'Chat', '/?view=chat', 2],
    ...shared
  ];
  document.documentElement.dataset.appMode = pcView ? 'pc' : 'phone';
  const links = new Map();
  for (const [view, label, path, icon] of entries) {
    const link = document.createElement('a');
    link.href = path;
    link.id = `show-${view}`;
    if (view === 'keyboard') link.setAttribute('aria-label', 'Keys (keyboard and trackpad)');
    const glyph = document.createElement('span');
    glyph.className = 'app-icon';
    glyph.style.setProperty('--glyph', icon);
    glyph.setAttribute('aria-hidden', 'true');
    const caption = document.createElement('span');
    caption.className = 'app-nav-label';
    caption.textContent = label;
    link.append(glyph, caption);
    if (view === 'chat' && document.body.classList.contains('remote-home')) {
      const unread = document.createElement('span');
      unread.id = 'chat-unread';
      unread.hidden = true;
      const description = document.createElement('span');
      description.className = 'sr-only';
      description.textContent = ' (new message)';
      unread.append(description);
      link.append(unread);
    }
    links.set(view, link);
    nav.append(link);
  }

  function select(view) {
    for (const [name, link] of links) {
      if (name === view) link.setAttribute('aria-current', 'page');
      else link.removeAttribute('aria-current');
    }
  }

  const path = location.pathname.split('/')[1];
  const activePage = ({ portal: 'dashboard', tools: 'desktop', personal: 'personal', settings: 'settings' })[path];
  select(activePage || new URLSearchParams(location.search).get('view') || 'controls');
  return { select };
})();
