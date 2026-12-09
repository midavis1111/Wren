/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The dev backend's port; keep in step with Wren:Port in src/Wren.Server/appsettings.json. The release Wren (5170, Mike's
// real Ops board) is never proxied unless WREN_PORT says so.
const backendPort = process.env.WREN_PORT ?? '5171';

export default defineConfig({
  plugins: [react()],
  build: {
    // The server serves the built app from its wwwroot.
    outDir: '../src/Wren.Server/wwwroot',
    emptyOutDir: true,
  },
  server: {
    host: 'localhost',
    proxy: {
      // changeOrigin makes the Host header localhost:<backendPort>, which the server's Host guard accepts.
      '/api': { target: `http://localhost:${backendPort}`, changeOrigin: true },
    },
  },
  test: {
    environment: 'happy-dom',
    include: ['src/**/*.test.{ts,tsx}'],
  },
});
