import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner compares the same lagged pair without diary periods and keeps the share on the original analysis", async ({ page }) => {
  const calls: unknown[] = [];
  await page.setViewportSize({ width: 390, height: 780 });
  await page.route(url => url.pathname === "/api/v1/analyses/series-correlation", async route => {
    const body = route.request().postDataJSON();
    calls.push(body);
    await route.fulfill({ json: {
      summary: { from: "2024-10-01", end: "2024-10-31", lag: body.lag, zone: "Europe/Amsterdam",
        method: "spearman-series-day-median-v1", n: 10, missing: 21 - body.lag, rho: -0.3, interval: null },
      points: [],
      ...(body.includeJournalPeriods && { sensitivity: {
        withoutIllness: { n: 7, excluded: 3, rho: 0.25 },
        withoutVacation: { n: 7, excluded: 3, rho: 1 },
        withoutEither: { n: 4, excluded: 6, rho: null },
      } }),
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("HRV in oktober 2024");
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  const checkbox = page.getByRole("checkbox", { name: labels.correlationJournalSensitivity });
  const result = page.getByRole("table", { name: labels.correlationJournalSensitivity });
  await expect(checkbox).not.toBeChecked();
  await expect(result).toHaveCount(0);
  expect(calls.at(-1)).not.toHaveProperty("includeJournalPeriods");
  await page.getByLabel(labels.lagDays).selectOption("1");
  await checkbox.check();
  await expect(result).toBeVisible();
  expect(calls.at(-1)).toMatchObject({ lag: 1, includeJournalPeriods: true, x: { recovery: "sleep" }, y: { recovery: "hrv" } });
  await expect(result.getByRole("row", { name: /Alle bruikbare paren 10 0 -0,3/u })).toBeVisible();
  await expect(result.getByRole("row", { name: /Zonder geregistreerde ziektedagen 7 3 0,25/u })).toBeVisible();
  await expect(result.getByRole("row", { name: /Zonder geregistreerde vakantiedagen 7 3 1/u })).toBeVisible();
  await expect(result.getByRole("row", { name: /Zonder ziekte of vakantie 4 6 —/u })).toBeVisible();
  await page.getByText(labels.shareCorrelationPair, { exact: true }).click();
  const preview = page.getByLabel(labels.reportPreview);
  await expect(preview).toBeVisible();
  const review = JSON.parse(await preview.innerText());
  expect(review.result).toMatchObject({ n: 10, rho: -0.3 });
  expect(review.result).not.toHaveProperty("sensitivity");
  expect(review.result).not.toHaveProperty("withoutIllness");
  await checkbox.uncheck();
  await expect(result).toHaveCount(0);
  await expect.poll(() => calls.at(-1)).not.toHaveProperty("includeJournalPeriods");
});
