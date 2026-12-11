/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// In development, `npm run dev` passes requests on to the server's port for Nexus Admin.
const server = process.env.NEXUS_ADMIN_URL ?? 'http://127.0.0.1:8091';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    sourcemap: false,
    // Fonts stay files: the server allows no font inside a style sheet.
    assetsInlineLimit: 0,
  },
  server: {
    host: '127.0.0.1',
    port: 5184,
    strictPort: true,
    proxy: { '/admin/v1': server },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
  },
});
