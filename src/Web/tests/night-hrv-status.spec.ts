import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("today opens the selected day and distinguishes missing HRV from an unimported recovery feed", async ({ page }) => {
  const day = "2024-06-02";
  const source = "00000000-0000-4000-8000-000000000001";
  await page.clock.setFixedTime(new Date(day + "T10:00:00Z"));
  let status = "missing";
  let retryFailed = false;
  await page.route("**/api/v1/days/" + day, (route) => route.fulfill({ json: {
    night: { day, startAt: null, endAt: null, seconds: 21600, hrv: null, sourceId: source },
    sources: [{ id: source, label: "Fixture watch" }],
    hrvSource: { id: source, kind: "garmin", label: "Fixture watch", nextRun: day + "T12:00:00Z",
      paused: false, startDay: "2024-01-01" },
    environment: [], beforeSleep: [], stages: {}, sleepRespiration: null, coverage: [],
  } }));
  const path = "**/api/v1/connections/" + source + "/coverage";
  await page.route(path, (route) => route.fulfill({ json: [] }));
  await page.route(path + "/summary?*", (route) => route.fulfill({ json: {
    counts: { populated: 1, empty: 0, unsupported: 0, unimported: 0, excluded: 0 }, datasets: [],
  } }));
  await page.route(path + "/garmin-recovery?*", (route) => {
    const query = new URL(route.request().url()).searchParams;
    expect([query.get("from"), query.get("to")]).toEqual([day, day]);
    const metric = { value: null, status, checkedAt: null };
    return route.fulfill({ json: {
      from: day, to: day, source, method: "fixture", zone: "Europe/Amsterdam",
      availableDays: { sleep: 1, hrv: 0, score: 0, rest: 0 },
      days: [{ day, retryFailed, metrics: { sleep: { ...metric, value: 21600, status: "available" },
        hrv: metric, score: metric, rest: metric } }],
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.hrvCheckedMissing }).click();
  const dialog = page.getByRole("dialog");
  await expect(dialog.getByLabel(labels.selectedDay)).toHaveValue(day);
  await expect(dialog.getByRole("row").filter({ hasText: labels.nightHrv })).toContainText(labels.recoveryMissing);
  await dialog.getByRole("button", { name: labels.close }).click();
  status = "unimported";
  await page.reload();
  await expect(page.getByRole("button", { name: labels.recoveryUnimported })).toBeVisible();
  retryFailed = true;
  await page.reload();
  await expect(page.getByRole("button", { name: labels.recoverySyncFailed })).toBeVisible();
});
