import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
// Fonts ship inside the build (open-license, from npm), so Wren looks the same offline.
import '@fontsource-variable/inter';
import '@fontsource-variable/jetbrains-mono';
import { App } from './App';
import './styles.css';

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
