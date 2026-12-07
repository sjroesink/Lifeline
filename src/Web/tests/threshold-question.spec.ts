import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("a threshold question previews its clock, checks units and runs only after confirmation", async ({ page }) => {
  const bedroom = { source: "00000000-0000-4000-8000-000000000041", label: "Fixture CO₂ slaapkamer",
    metric: "co2", dataset: "history", unit: "ppm", first: "2024-10-01", last: "2024-10-31" };
  await page.route("**/api/v1/series?numericOnly=true", (route) => route.fulfill({ json: [
    bedroom,
    { ...bedroom, source: "00000000-0000-4000-8000-000000000042", label: "Fixture CO₂ woonkamer" },
    { ...bedroom, source: "00000000-0000-4000-8000-000000000043", unit: "°C" },
  ] }));
  const sent: unknown[] = [];
  await page.route("**/api/v1/analyses/threshold", (route) => {
    sent.push(route.request().postDataJSON());
    return route.fulfill({ json: { from: "2024-10-01", to: "2024-10-31", zone: "Europe/Amsterdam", unit: "ppm",
      matchingDays: 1, otherDays: 0, missingDays: 30, excludedDays: 0,
      days: [{ day: "2024-10-08", status: "match", value: "1222", records: 2, numeric: 2 }],
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  await finder.fill("Op hoeveel dagen kwam CO₂ in de slaapkamer tussen 22:00 en 07:00 boven 1.200 ppm in oktober 2024?");
  const report = page.getByRole("region", { name: labels.thresholdQuestion });
  await expect(report).toContainText("2024-10-01 – 2024-10-31");
  await expect(report).toContainText(/22:00.*07:00/);
  await expect(report.getByLabel(labels.thresholdLimit)).toHaveValue("1200");
  const source = report.getByLabel(labels.thresholdReading);
  await expect(source.locator("option:checked")).toContainText("Fixture CO₂ slaapkamer");
  await expect(source.locator("option").filter({ hasText: "°C" })).toBeDisabled();
  expect(sent).toHaveLength(0);
  await report.getByRole("button", { name: labels.thresholdRun }).click();
  expect(sent).toEqual([{ from: "2024-10-01", to: "2024-10-31", fromClock: "22:00", untilClock: "07:00",
    series: { source: bedroom.source, dataset: bedroom.dataset, metric: bedroom.metric, unit: bedroom.unit },
    direction: "above", limit: "1200", aggregation: "any" }]);
  const days = report.getByRole("table", { name: labels.thresholdDays });
  await expect(days.getByRole("cell", { name: "1222" })).toBeVisible();
  await days.getByRole("button", { name: /8 okt/ }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue("2024-10-08");

  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await finder.fill("CO₂ boven 1.200 ppm of onder 500 ppm in oktober 2024");
  await expect(report.getByText(labels.thresholdMultiple)).toBeVisible();
  await expect(report.getByRole("button", { name: labels.thresholdRun })).toBeDisabled();
  expect(sent).toHaveLength(1);
  await finder.fill("Op hoeveel dagen was CO₂ in de slaapkamer niet hoger dan 1.200 ppm in oktober 2024?");
  await expect(report.getByLabel(labels.thresholdDirection)).toHaveValue("atOrBelow");
  await expect(report.getByLabel(labels.thresholdLimit)).toHaveValue("1200");
  await finder.fill("CO₂ boven 1e3 ppm in oktober 2024");
  await expect(report.getByText(labels.thresholdNumberHelp)).toBeVisible();
  await expect(report.getByRole("button", { name: labels.thresholdRun })).toBeDisabled();
});

test("journal thresholds count each recorded day once and keep missing days visible", async ({ page }) => {
  const headers = { "X-Life-Request": "1" };
  for (const [time, score] of [["2006-10-25T10:00:00Z", 2], ["2006-10-25T12:00:00Z", 4], ["2006-10-26T10:00:00Z", 4]] as const) {
    const saved = await page.request.post("/api/v1/entries", { headers, data: {
      id: crypto.randomUUID(), type: "energy", typeVersion: 2, observedAt: time,
      recordedAt: time, zone: "Europe/Amsterdam", values: { score },
    } });
    expect(saved.ok()).toBe(true);
  }
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill(
    "Op hoeveel dagen had ik een gemiddelde energie van maximaal 3 punten van 2006-10-25 t/m 2006-10-27?",
  );
  const report = page.getByRole("region", { name: labels.thresholdQuestion });
  await expect(report.getByLabel(labels.thresholdReading).locator("option:checked")).toContainText(/energie/i);
  await expect(report.getByLabel(labels.thresholdCalculation)).toHaveValue("mean");
  await expect(report.getByLabel(labels.thresholdDirection)).toHaveValue("atOrBelow");
  await report.getByRole("button", { name: labels.thresholdRun }).click();
  const table = report.getByRole("table", { name: labels.thresholdDays });
  const first = table.getByRole("row").filter({ hasText: /25 okt/ });
  await expect(first.getByRole("cell")).toHaveText(["3", "2 / 2", labels.thresholdStatuses.match]);
  await expect(table.getByRole("row").filter({ hasText: /26 okt/ })).toContainText(labels.thresholdStatuses.other);
  await expect(table.getByRole("row").filter({ hasText: /27 okt/ })).toContainText(labels.thresholdStatuses.missing);
});
