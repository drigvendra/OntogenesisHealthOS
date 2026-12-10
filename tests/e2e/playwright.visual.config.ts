import { defineConfig, devices } from "@playwright/test";

// Visual tour (no backend): builds and serves the web app, mocks the API with synthetic data, screenshots every main page.
// Run: pnpm --filter @healthos/e2e visual   → tests/e2e/visual-output/*.png
export default defineConfig({
  testDir: "./visual",
  timeout: 300_000,
  retries: 0,
  workers: 2,
  reporter: [["list"]],
  use: { baseURL: "http://localhost:4179", ...devices["Desktop Chrome"] },
  webServer: {
    command: "pnpm --filter @healthos/admin-web exec vite build && pnpm --filter @healthos/admin-web exec vite preview --port 4179 --strictPort",
    url: "http://localhost:4179",
    reuseExistingServer: false,
    timeout: 180_000,
  },
});
