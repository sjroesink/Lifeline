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
  const historyUrl = "/api/mobile/v1/location-history/day?day=2012-09-10";
  const history = () => request.get(historyUrl, { headers: { Authorization: "Bearer " + token } });
  expect((await history()).status()).toBe(403);
  await section.getByRole("button", { name: labels.refreshPhones }).click();
  const locationAccess = section.locator("p").filter({ hasText: "Test Android" })
    .getByRole("checkbox", { name: labels.phoneLocationAccess });
  const nameAccess = section.getByRole("checkbox", { name: labels.phoneLocationNameEdit });
  const manualAccess = section.getByRole("checkbox", { name: labels.phoneLocationManualEdit });
  const manualTripAccess = section.getByRole("checkbox", { name: labels.phoneLocationManualTripEdit });
  const importAccess = section.getByRole("checkbox", { name: labels.phoneGoogleTimelineImport });
  const googleAccess = () => request.get("/api/mobile/v1/location-history/google/access", {
    headers: { Authorization: "Bearer " + token },
  });
  await expect(locationAccess).not.toBeChecked();
  await expect(nameAccess).toHaveCount(0);
  await expect(manualAccess).toHaveCount(0);
  await expect(manualTripAccess).toHaveCount(0);
  await locationAccess.click();
  await expect(locationAccess).toBeChecked();
  await expect(nameAccess).not.toBeChecked();
  await nameAccess.click();
  await expect(nameAccess).toBeChecked();
  await expect(manualAccess).not.toBeChecked();
  await manualAccess.click();
  await expect(manualAccess).toBeChecked();
  await expect(manualTripAccess).not.toBeChecked();
  await manualTripAccess.click();
  await expect(manualTripAccess).toBeChecked();
  await expect(importAccess).not.toBeChecked();
  expect((await googleAccess()).status()).toBe(403);
  await importAccess.click();
  await expect(importAccess).toBeChecked();
  expect((await googleAccess()).status()).toBe(204);
  const report = await (await history()).json();
  expect(report.phone).toHaveLength(1);
  expect(report.canManageManualVisits).toBe(true);
  expect(report.canManageManualTrips).toBe(true);
  await locationAccess.click();
  await expect(locationAccess).not.toBeChecked();
  await expect(nameAccess).toHaveCount(0);
  expect((await history()).status()).toBe(403);
  await locationAccess.click();
  await expect(manualAccess).not.toBeChecked();
  await expect(manualTripAccess).not.toBeChecked();
  await expect(importAccess).not.toBeChecked();
  expect((await googleAccess()).status()).toBe(403);
  expect((await (await history()).json()).canManageManualVisits).toBe(false);
  expect((await (await history()).json()).canManageManualTrips).toBe(false);
  await locationAccess.click();
  await expect(locationAccess).not.toBeChecked();
  const screenBatch = { requestId: crypto.randomUUID(), installationKey: crypto.randomUUID().replaceAll("-", "").repeat(2),
    intervals: [{ id: crypto.randomUUID(), startMs: sampleTime, endMs: sampleTime + 60000, interactive: true }] };
  const screenUpload = () => request.post("/api/mobile/v1/screen/batch", {
    headers: { "X-Life-Request": "1", Authorization: "Bearer " + token }, data: screenBatch,
  });
  expect((await screenUpload()).ok()).toBeTruthy();
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const screen = page.locator("section").filter({ has: page.getByRole("heading", { name: labels.screenSleep, exact: true }) });
  await expect(screen.getByText(labels.screenUsable.replace("{count}", "0").replace("{days}", "7"))).toBeVisible();
  await expect(screen.locator("tbody tr").first().locator("td").nth(1)).toHaveText(labels.unknown);
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  const storage = page.locator("section").filter({ has: page.getByRole("heading", { name: labels.screenStorage }) });
  await storage.getByText(labels.screenErase, { exact: true }).click();
  await storage.getByLabel(labels.periodStart).fill("2012-09-10");
  await storage.getByLabel(labels.periodEnd).fill("2012-09-10");
  await storage.getByRole("button", { name: labels.screenReviewErasure }).click();
  await storage.getByRole("button", { name: labels.screenEraseConfirm }).click();
  await expect(storage.getByRole("status")).toHaveText(labels.screenErased);
  expect((await (await screenUpload()).json()).erased).toEqual([screenBatch.intervals[0].id]);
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
