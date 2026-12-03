import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner pairs and revokes a phone from settings", async ({ page, request }) => {
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  const section = page.locator("section").filter({ has: page.getByRole("heading", { name: labels.pairedPhones }) });
  await section.getByLabel(labels.phoneName).fill("Test Android");
  await section.getByRole("button", { name: labels.createPhoneCode }).click();
  const code = await section.getByRole("status").locator("strong").innerText();
  const response = await request.post("/api/mobile/v1/pair", {
    headers: { "X-Life-Request": "1" }, data: { code },
  });
  expect(response.status()).toBe(200);
  const { token } = await response.json();
  const sampleTime = Date.parse("2012-09-10T12:00:00Z");
  const sample = { id: crypto.randomUUID(), sessionId: crypto.randomUUID(), latitude: 0, longitude: 0, observedAt: sampleTime,
    receivedAt: sampleTime, elapsedNanos: 100, accuracyMeters: 3, profile: "MOVING", intervalSeconds: 30,
    provider: "test", precisePermission: true, gapBefore: false, zone: "UTC", mock: true };
  const uploaded = await request.post("/api/mobile/v1/routes/batch", {
    headers: { "X-Life-Request": "1", Authorization: "Bearer " + token },
    data: { requestId: crypto.randomUUID(), installationKey: crypto.randomUUID().replaceAll("-", "").repeat(2), points: [sample] },
  });
  expect(uploaded.ok()).toBeTruthy();
  const routes = page.locator("section").filter({ has: page.getByRole("heading", { name: labels.phoneRoutes }) });
  await routes.getByLabel(labels.periodStart).fill("2012-09-10");
  await routes.getByLabel(labels.periodEnd).fill("2012-09-10");
  await routes.getByRole("button", { name: labels.reviewRoutes }).click();
  const download = page.waitForEvent("download");
  await routes.getByRole("link", { name: labels.routeGpx }).click();
  expect((await download).suggestedFilename()).toBe("lifeline-2012-09-10-2012-09-10.gpx");
  await routes.getByRole("button", { name: labels.routeErase, exact: true }).click();
  await routes.getByRole("button", { name: labels.routeEraseConfirm }).click();
  await expect(routes.getByRole("status")).toHaveText(labels.routeErased);
  await section.getByRole("button", { name: labels.refreshPhones }).click();
  const phone = section.locator("p").filter({ hasText: "Test Android" });
  await expect(phone).toBeVisible();
  await phone.getByRole("button", { name: labels.revokePhone }).click();
  await expect(phone).toHaveCount(0);
});
