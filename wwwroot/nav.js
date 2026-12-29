'use strict';

const appPage = location.pathname.split('/')[1];
const appQuery = new URLSearchParams(location.search);
const pcView = ['127.0.0.1', 'localhost'].includes(location.hostname.toLowerCase())
  && (appPage === 'portal' || appQuery.get('from') === 'pc');

function appHref(path, params) {
  const query = new URLSearchParams(params);
  if (pcView) query.set('from', 'pc');
  const search = query.toString();
  return search ? path + '?' + search : path;
}

function setAppConnection(indicator, state) {
  const label = { connected: 'PC online', offline: 'PC offline', pairing: 'Pairing needed' }[state];
  if (indicator.dataset.state !== state || indicator.textContent !== label) {
    indicator.dataset.state = state;
    indicator.textContent = label;
  }
}

const appNav = (() => {
  const nav = document.getElementById('app-nav');
  if (!nav) return null;
  const main = nav.closest('main');
  const remoteHref = view => appHref('/', { view });
  const portalChat = pcView && appPage === 'portal' && appQuery.get('view') === 'chat';
  const links = new Map();
  const entries = [
    ['controls', 'Home', pcView ? appHref('/') : remoteHref('controls'), pcView ? 6 : 0],
    ...(!pcView ? [['keyboard', 'Controls', remoteHref('keyboard'), 1]] : []),
    ['chat', 'Chat', pcView ? '/portal/?view=chat' : remoteHref('chat'), 2],
    ['personal', 'Personal', appHref('/personal/'), 4],
    ['settings', 'Settings', appHref('/settings/'), 5]
  ];
  document.documentElement.dataset.appMode = pcView ? 'pc' : 'phone';
  if (portalChat) document.body.classList.add('portal-chat-view');
  if (pcView && appPage === 'portal' && appQuery.get('view') === 'manage') {
    document.body.classList.add('portal-manage-view');
  }
  if (pcView && document.body.classList.contains('remote-home')) document.body.classList.add('desktop-remote');

  const frame = document.createElement('div');
  frame.className = 'app-frame';
  main.before(frame);
  const sidebar = document.createElement('aside');
  sidebar.className = 'app-sidebar';
  const brand = document.createElement('a');
  brand.className = 'app-brand';
  brand.href = pcView ? appHref('/') : remoteHref('controls');
  const brandIcon = document.createElement('span');
  brandIcon.className = 'app-icon';
  const brandMark = document.createElement('span');
  brandMark.className = 'app-brand-mark';
  brandMark.setAttribute('aria-hidden', 'true');
  brandMark.append(brandIcon);
  brand.append(brandMark, 'PC Remote');
  sidebar.append(nav);
  frame.append(sidebar, main);

  const skip = document.createElement('a');
  skip.className = 'app-skip';
  skip.href = '#app-content';
  skip.textContent = 'Skip to content';
  frame.before(skip);
  const topbar = document.createElement('header');
  topbar.className = 'app-topbar';
  const indicator = main.querySelector('#connection, #extra-connection, #server-status');
  topbar.append(brand);
  if (indicator) topbar.append(indicator);
  frame.prepend(topbar);
  document.body.classList.add('review-app');
  const content = main.querySelector('h1');
  if (content) {
    if (document.body.classList.contains("portal-chat-view")) content.textContent = "Chat";
    if (!content.id) content.id = 'app-content';
    content.tabIndex = -1;
    skip.href = '#' + content.id;
  }

  for (const [view, label, path, icon] of entries) {
    const link = document.createElement('a');
    link.href = path;
    link.id = 'show-' + view;
    const glyph = document.createElement('span');
    glyph.className = 'app-icon';
    glyph.style.setProperty('--glyph', icon);
    glyph.setAttribute('aria-hidden', 'true');
    const caption = document.createElement('span');
    caption.className = 'app-nav-label';
    caption.textContent = label;
    link.append(glyph, caption);
    if (!pcView && view === 'chat' && document.body.classList.contains('remote-home')) {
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
  const activePage = ({
    portal: portalChat ? 'chat' : 'controls',
    tools: pcView ? 'controls' : 'keyboard',
    personal: 'personal',
    settings: 'settings'
  })[appPage];
  const requested = appQuery.get('view');
  const remoteView = !pcView && (requested === 'keyboard' || requested === 'chat') ? requested : 'controls';
  select(activePage || remoteView);
  return { select };
})();
