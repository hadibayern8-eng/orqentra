import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { resolve } from 'path';

export default defineConfig({
  plugins: [react()],
  resolve: {
    alias: {
      '@': resolve(__dirname, 'src'),
    },
  },
  server: {
    // Fixed, not a default: orqentra-iam's CORS allowlist and the operator restart procedure
    // both hardcode 5174. strictPort makes an occupied port a startup failure instead of a
    // silent fallback to 5175+, which would desync from IAM's CORS config without any error.
    port: 5174,
    strictPort: true,
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test-setup.ts'],
    css: false,
  },
} as Parameters<typeof defineConfig>[0]);
