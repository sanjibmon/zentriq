import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// CI and developers only, never part of the product: the screenshot gallery (src/dev/gallery.tsx) and the design-system
// gallery (src/dev/design-system.tsx), built to dist-gallery/. `npm run gallery` serves both locally.
export default defineConfig({
  plugins: [react()],
  build: { outDir: 'dist-gallery', rollupOptions: { input: { gallery: 'gallery.html', 'design-system': 'design-system.html' } }, chunkSizeWarningLimit: 2000 },
});
