import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

// Frontend unit tests (Phase 1): components render in jsdom with React Testing Library; `npm test` runs them once.
export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    setupFiles: ['src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    css: false,
    reporters: ['default', 'junit'],
    outputFile: { junit: 'test-results/frontend-junit.xml' },
  },
});
