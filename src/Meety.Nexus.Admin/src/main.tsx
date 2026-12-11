import '@fontsource-variable/manrope';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { Session } from './api';
import { App } from './ui/App';
import './ui/styles.css';

const root = document.getElementById('root');
if (!root) {
  throw new Error('Missing #root element');
}

// From a setup link. The code does not stay in the address or the history of the browser.
const setup = '#setup=';
const setupCode = location.hash.startsWith(setup) ? location.hash.slice(setup.length) : null;
if (setupCode !== null) {
  history.replaceState(null, '', location.pathname);
}
window.addEventListener('hashchange', () => {
  if (location.hash.startsWith(setup)) {
    location.reload(); // Such a link was put into the address of an open page.
  }
});

const session = new Session();
for (const event of ['pointerdown', 'keydown']) {
  window.addEventListener(event, () => session.acted(), { capture: true, passive: true });
}
document.addEventListener('visibilitychange', () => session.look());

createRoot(root).render(
  <StrictMode>
    <App session={session} setupCode={setupCode} />
  </StrictMode>,
);
