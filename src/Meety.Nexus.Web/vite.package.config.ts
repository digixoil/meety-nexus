import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The client as a package for other programs (`scripts/pack-client.mjs`): ES modules, with React,
// the UI library and the icons left to the program that uses it.
export default defineConfig({
  plugins: [react()],
  // Icons, licences and the manifest belong to the page of the server, not to the package.
  publicDir: false,
  build: {
    outDir: 'package-build/dist',
    emptyOutDir: true,
    sourcemap: false,
    minify: false,
    assetsInlineLimit: 0,
    lib: {
      entry: {
        core: 'src/package/core.ts',
        browser: 'src/package/browser.ts',
        views: 'src/package/views.ts',
      },
      formats: ['es'],
      cssFileName: 'views',
    },
    rollupOptions: {
      external: [
        /^react($|\/)/,
        /^react-dom($|\/)/,
        /^@meety-labs\/ui($|\/)/,
        'lucide-react',
        'uqr',
      ],
      output: { chunkFileNames: 'shared-[hash].js' },
    },
  },
});
