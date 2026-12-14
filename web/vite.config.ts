/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// base './': relative Assets, der Server setzt den Http:BaseUrl-Präfix zur Laufzeit (ARCHITECTURE §8).
// Der Build landet in Server/wwwroot (ARCHITECTURE §3).
export default defineConfig({
  base: './',
  plugins: [react()],
  build: {
    outDir: '../src/Snugshelf.Server/wwwroot',
    emptyOutDir: true,
  },
  test: {
    environment: 'jsdom',
    include: ['src/**/*.test.{ts,tsx}', 'tests/**/*.test.ts'],
    setupFiles: ['tests/setup.ts'],
  },
});
