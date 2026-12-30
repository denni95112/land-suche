import vue from '@vitejs/plugin-vue';
import { defineConfig } from 'vite';

const server = 'http://127.0.0.1:5110';

export default defineConfig({
    plugins: [vue()],
    build: { outDir: '../src/LandSearch.Server/wwwroot', emptyOutDir: true, target: ['chrome107', 'firefox104', 'safari16'], chunkSizeWarningLimit: 900 },
    // npm run dev: pages from here, data from the running program
    server: { fs: { allow: ['..'] }, proxy: { '/api': server } }
});
