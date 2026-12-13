import { defineConfig } from 'vite';
import { svelte } from '@sveltejs/vite-plugin-svelte';

// Interface de Clip ta mère : construite en fichiers statiques (ui/dist), servis localement par WebView2.
export default defineConfig({
  plugins: [svelte()],
  base: './',
  build: { target: 'chrome120', outDir: 'dist', emptyOutDir: true, assetsInlineLimit: 0, chunkSizeWarningLimit: 1500 },
  server: { port: 5199, strictPort: true },
});
