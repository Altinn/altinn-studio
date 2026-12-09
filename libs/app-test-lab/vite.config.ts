import { defineConfig } from 'vite';

const DEFAULT_LAB_PORT = 4400;

export default defineConfig({
  root: 'src/ui',
  oxc: { jsx: { runtime: 'automatic' } },
  build: { outDir: '../../dist/ui', emptyOutDir: true },
  server: {
    proxy: {
      '/api': {
        target: `http://127.0.0.1:${process.env.APP_TEST_LAB_PORT ?? DEFAULT_LAB_PORT}`,
        changeOrigin: true,
      },
    },
  },
});
