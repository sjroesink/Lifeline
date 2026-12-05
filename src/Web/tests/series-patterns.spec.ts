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
  const cells = [-1, 0].flatMap(band => Array.from({ length: 7 }, (_, index) => {
    const weekday = index + 1;
    const monday = weekday === 1;
    return { weekday, band, possible: weekday === 7 ? 7 : 6, reported: monday ? 5 : weekday === 7 && band === -1 ? 3 : 0,
      excluded: monday ? 1 : 0, lower: monday ? (band === -1 ? 350 : 330) : null,
      median: monday ? (band === -1 ? 405 : 375) : null, upper: monday ? (band === -1 ? 480 : 428) : null };
  }));
  await page.route("**/api/v1/series/*/patterns?**", route => {
    requests.push(new URL(route.request().url()));
    return route.fulfill({ json: {
      method: "series-calendar-median-v1", zone: "Europe/Amsterdam", minimumDays: 5, cells,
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
  await panel.getByText(labels.shareSeriesPatterns, { exact: true }).click();
  const payload = JSON.parse(await panel.getByLabel(labels.reportPreview).innerText());
  expect(payload).toEqual({ tool: "summarize_patterns", selection: "series-pattern", result: {
    source: "CO₂ slaapkamer", dataset: "history", metric: "environment", unit: "ppm", from: "2024-10-06", to: "2024-11-17",
    method: "series-calendar-median-v1", zone: "Europe/Amsterdam", minimumDays: 5, band: 0, cells: cells.filter(cell => cell.band === 0),
  } });
  expect(await panel.getByLabel(labels.reportPreview).innerText()).not.toContain(source);
  await panel.getByRole("button", { name: labels.grantOnce }).click();
  const grant = panel.getByLabel(labels.mcpCode);
  await expect(grant).toBeVisible();
  const code = await grant.inputValue();
  const redeem = (tool: string) => page.request.post("/api/v1/shares/redeem", {
    headers: { "X-Life-Request": "1" }, data: { tool, grant: code },
  });
  expect((await redeem("get_series")).status()).toBe(404);
  expect(await (await redeem("summarize_patterns")).json()).toEqual(payload);
  expect((await redeem("summarize_patterns")).status()).toBe(404);
  await panel.getByLabel(labels.patternsTimeBand).selectOption("-1");
  const wholeDay = JSON.parse(await panel.getByLabel(labels.reportPreview).innerText());
  expect(wholeDay.result.cells).toEqual(cells.filter(cell => cell.band === -1));
  await expect(grant).toHaveCount(0);
  await panel.getByLabel(labels.periodEnd).fill("2024-11-03");
  await expect(panel.getByRole("table")).toHaveCount(0);
});
