import '@fontsource-variable/manrope';
import '@meety-labs/ui/styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { Client } from './app';
import { browser } from './platform/browser';
import { Api } from './protocol';
import { App } from './ui/App';
import './ui/styles.css';

const root = document.getElementById('root');
if (!root) {
  throw new Error('Missing #root element');
}

createRoot(root).render(
  <StrictMode>
    <App client={new Client(new Api(), browser)} />
  </StrictMode>,
);
