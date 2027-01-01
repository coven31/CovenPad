import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  base: '/',
  build: {
    outDir: 'dist',
    sourcemap: false,
  },
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://127.0.0.1:47892',
      '/hubs': { target: 'http://127.0.0.1:47892', ws: true },
      '/health': 'http://127.0.0.1:47892',
    },
  },
  // E2E uses the production assets with mocked API routes. Never proxy to a live desktop.
  preview: { host: '127.0.0.1', proxy: {} },
})
