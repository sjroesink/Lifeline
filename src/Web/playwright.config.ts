import { defineConfig, devices } from "@playwright/test";
export default defineConfig({
  testDir: "./tests",
  workers: 1,
  timeout: 45000,
  use: {
    ...devices["iPhone 13"],
    defaultBrowserType: "chromium",
    channel: process.env.LIFE_BROWSER_CHANNEL || undefined,
    baseURL: process.env.LIFE_TEST_URL || "http://127.0.0.1:5087",
    timezoneId: "Europe/Amsterdam",
  },
});
