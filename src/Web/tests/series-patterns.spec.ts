import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner compares weekdays and local time bands while sparse estimates stay blank", async ({ page }) => {
  const source = "00000000-0000-4000-8000-000000000057";
  await page.setViewportSize({ width: 390, height: 780 });
  let catalogs = 0;
  await page.route("**/api/v1/series?numericOnly=true", route => {
    catalogs++;
    return route.fulfill({ json: [{ source, label: "CO₂ slaapkamer", dataset: "history", metric: "environment", unit: "ppm",
      first: "2024-01-01", last: "2024-11-17" }] });
  });
  const requests: URL[] = [];
  await page.route("**/api/v1/series/*/patterns?**", route => {
    requests.push(new URL(route.request().url()));
    return route.fulfill({ json: {
      method: "series-calendar-median-v1", zone: "Europe/Amsterdam", minimumDays: 5, cells: [
        { weekday: 1, band: -1, possible: 6, reported: 5, excluded: 1, lower: 350, median: 405, upper: 480 },
        { weekday: 7, band: -1, possible: 7, reported: 3, excluded: 0, lower: null, median: null, upper: null },
        { weekday: 1, band: 0, possible: 6, reported: 5, excluded: 1, lower: 330, median: 375, upper: 428 },
        { weekday: 7, band: 0, possible: 7, reported: 0, excluded: 0, lower: null, median: null, upper: null },
      ],
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  expect(catalogs).toBe(0);
  await page.getByText(labels.openPatterns, { exact: true }).click();
  const panel = page.locator("section").filter({ has: page.getByRole("heading", { name: labels.seriesPatterns, exact: true }) });
  await panel.getByLabel(labels.selectQuestionSeries).selectOption({ label: "CO₂ slaapkamer · environment · ppm · history" });
  await panel.getByLabel(labels.periodStart).fill("2024-10-06");
  await panel.getByLabel(labels.periodEnd).fill("2024-11-17");
  expect(requests).toHaveLength(0);
  await panel.getByRole("button", { name: labels.computePatterns }).click();
  await expect(panel.getByRole("row", { name: /ma 405 350–480 5\/6 1 gewist/u })).toBeVisible();
  await expect(panel.getByRole("row", { name: /zo — 3\/7/u })).toBeVisible();
  await panel.getByLabel(labels.patternsTimeBand).selectOption("0");
  await expect(panel.getByRole("row", { name: /ma 375 330–428 5\/6/u })).toBeVisible();
  await expect(panel.getByRole("row", { name: /zo — 0\/7/u })).toBeVisible();
  expect(requests).toHaveLength(1);
  expect(requests[0].pathname).toBe(`/api/v1/series/${source}/patterns`);
  expect(Object.fromEntries(requests[0].searchParams)).toEqual({ dataset: "history", metric: "environment", unit: "ppm",
    from: "2024-10-06", to: "2024-11-17" });
  await panel.getByLabel(labels.periodEnd).fill("2024-11-03");
  await expect(panel.getByRole("table")).toHaveCount(0);
});
