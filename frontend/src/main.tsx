import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './app/App';
import { initTheme } from './app/theme';
import './styles/zentriq.css';
import './styles/app.css';
import './styles/modern.css';
// Design system (Phase 1): tokens and component styles, last so they take precedence over the sheets above.
import './styles/tokens.css';
import './styles/components.css';
import './styles/shell.css';

initTheme();

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
