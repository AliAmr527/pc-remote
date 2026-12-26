'use strict';

const extraPrefix = pcView ? 'portal/extra/' : 'extra/';
const extraApi = (route, body) => api(extraPrefix + route, body);
const el = id => document.getElementById(id);

function action(label, run) {
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = label;
  button.addEventListener('click', run);
  return button;
}

function status(target, message = '', error = false) {
  target.textContent = message;
  target.classList.toggle('error', error);
}

function connection(ok, error) {
  const indicator = el('extra-connection');
  indicator.dataset.state = ok ? 'connected' : 'offline';
  indicator.textContent = ok ? 'Connected' : error?.status === 401 ? 'Pairing needed' : 'PC offline';
}

function errorText(error) { return error?.status ? error.message : 'Could not connect to PC Remote.'; }

function downloadLink(label, route) {
  const link = document.createElement('a');
  link.href = `/api/${extraPrefix}${route}`;
  link.target = '_blank';
  link.rel = 'noopener noreferrer';
  link.textContent = label;
  return link;
}
