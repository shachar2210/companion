import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// Desktop UI development (`npm run web:dev`) proxies the control socket to a host running on this PC.
const hostOrigin = `http://127.0.0.1:${process.env.COMPANION_PORT ?? 47615}`

export default defineConfig({
  plugins: [react()],
  build: {
    // The host serves the client from its wwwroot (see src/host/Companion.Host).
    outDir: '../host/Companion.Host/wwwroot',
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/ws': {
        target: hostOrigin.replace('http', 'ws'),
        ws: true,
        changeOrigin: true,
        // The host only accepts its own origin on the socket.
        headers: { origin: hostOrigin },
      },
    },
  },
})
