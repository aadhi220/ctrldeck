import { defineConfig } from 'vitest/config';
import { svelte } from '@sveltejs/vite-plugin-svelte';
import pkg from './package.json' with { type: 'json' };

// `npm run dev` serves the UI with hot reload and forwards /ws to a hub on this PC
// (start one with CTRLDECK_HUB_CONFIG pointing at a dev hub.json, plus tools/CtrlDeck.FakeAgent).
const hub = process.env.CTRLDECK_HUB ?? 'http://127.0.0.1:7700';

export default defineConfig({
  plugins: [svelte()],
  define: { __APP_VERSION__: JSON.stringify(pkg.version) },
  base: './',
  build: { target: 'es2022', outDir: 'dist', emptyOutDir: true, assetsInlineLimit: 0 },
  server: {
    host: true,
    proxy: { '/ws': { target: hub, ws: true, changeOrigin: true } },
  },
  test: { environment: 'node', include: ['src/**/*.test.ts'] },
});
