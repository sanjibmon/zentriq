import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

// Frontend unit tests (Phase 1): components render in jsdom with React Testing Library; `npm test` runs them once.
export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    setupFiles: ['src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    // CSS is not processed in tests, except tokens.css, which the token test reads as text (?raw).
    css: { include: [/tokens\.css/] },
    reporters: ['default', 'junit'],
    outputFile: { junit: 'test-results/frontend-junit.xml' },
  },
});
