import { defineConfig } from "vite";
export default defineConfig({
  build: { outDir: "../Host/wwwroot", emptyOutDir: true },
  server: { proxy: { "/api": "http://localhost:5080" } },
});
