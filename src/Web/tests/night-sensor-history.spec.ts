import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("night details preserve sensor outages, full Recorder hours and repeated wall times", async ({ page }) => {
  const nightSource = "00000000-0000-4000-8000-000000000001";
  const sensor = "00000000-0000-4000-8000-000000000002";
  const day = "2017-10-29";
  const first = "2017-10-29T00:00:00Z";
  const second = "2017-10-29T01:00:00Z";
  const end = "2017-10-29T02:00:00Z";
  await page.clock.setFixedTime(new Date("2017-10-29T09:00:00Z"));
  await page.route(/\/api\/v1\/days\/\d{4}-\d{2}-\d{2}$/, (route) => route.fulfill({ json: {
    night: { day, startAt: first, endAt: end, seconds: 7200, sourceId: nightSource },
    sources: [{ id: nightSource, label: "Fixture watch" }], environment: [], beforeSleep: [],
    stages: {}, sleepRespiration: null, coverage: [],
  } }));
  await page.route("**/api/v1/connections", (route) => route.fulfill({ json: [
    { id: sensor, label: "Fixture sensor", kind: "ha", entity: "sensor.fixture" },
    { id: nightSource, label: "Fixture watch", kind: "garmin" },
  ] }));
  const offsets: string[] = [];
  await page.route("**/api/v1/days/*/environment?*", (route) => {
    const url = new URL(route.request().url());
    expect(url.pathname).toBe("/api/v1/days/" + day + "/environment");
    expect(url.searchParams.get("nightSource")).toBe(nightSource);
    expect(url.searchParams.get("sensor")).toBe(sensor);
    const offset = url.searchParams.get("offset")!;
    offsets.push(offset);
    const intervals = offset === "0" ? [
      { starts: first, ends: second, kind: "gap", value: null, state: null, unit: null },
      { starts: first, ends: second, kind: "hourly", value: 0, state: null, unit: "°C" },
    ] : [{ starts: second, ends: end, kind: "unavailable", value: null, state: "unknown", unit: null }];
    return route.fulfill({ json: { intervals, nextOffset: offset === "0" ? 100 : null } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.viewNight }).click();
  const dialog = page.getByRole("dialog");
  await expect(dialog.getByText("Fixture watch", { exact: false })).toBeVisible();
  expect(offsets).toEqual([]);
  await dialog.getByText(labels.sensorHistory, { exact: true }).click();
  await expect(dialog.getByRole("combobox", { name: labels.roomSensor, exact: true })).toHaveValue(sensor);
  const table = dialog.getByRole("table", { name: labels.sensorHistory });
  const gap = table.getByRole("row").filter({ hasText: labels.sensorHistoryGap });
  await expect(gap.getByRole("cell").nth(0)).toContainText(/02:00:00 GMT\+2/);
  await expect(gap.getByRole("cell").nth(1)).toContainText(/02:00:00 GMT\+1/);
  await expect(table.getByRole("row").filter({ hasText: labels.sensorHistoryHourly })).toContainText("0 °C");
  await dialog.getByRole("button", { name: labels.nextMeasurements }).click();
  await expect(table.getByRole("row").filter({ hasText: labels.sensorHistoryUnavailable })).toContainText("unknown");
  await dialog.getByRole("button", { name: labels.previousMeasurements }).click();
  await expect(gap).toBeVisible();
  expect(offsets).toEqual(["0", "100", "0"]);
});
