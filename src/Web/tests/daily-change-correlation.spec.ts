import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner compares daily values and changes on matching dates and can inspect the changed pairs", async ({ page }) => {
  const calls: unknown[] = [];
  await page.setViewportSize({ width: 390, height: 780 });
  await page.route(url => url.pathname === "/api/v1/analyses/series-correlation", async route => {
    const body = route.request().postDataJSON();
    calls.push(body);
    await route.fulfill({ json: {
      summary: { from: "2024-10-01", end: "2024-10-31", lag: body.lag, zone: "Europe/Amsterdam",
        method: "spearman-series-day-median-v1", n: 10, missing: 21 - body.lag, rho: 0.9, interval: null },
      points: [],
      ...(body.includeDailyChanges && { dailyChanges: {
        method: "spearman-matched-first-differences-v1", n: 2, missing: 26, levelRho: null, changeRho: null,
        points: [
          { xDay: "2024-10-03", yDay: "2024-10-05", x: 27, y: -3 },
          { xDay: "2024-10-04", yDay: "2024-10-06", x: -18, y: 1 },
        ],
      } }),
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("HRV in oktober 2024");
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  await page.getByLabel(labels.lagDays).selectOption("2");
  const checkbox = page.getByRole("checkbox", { name: labels.correlationDailyChanges });
  await expect(checkbox).not.toBeChecked();
  await checkbox.check();
  const result = page.getByRole("heading", { name: labels.correlationDailyChanges }).locator("..");
  await expect(result).toBeVisible();
  expect(calls.at(-1)).toMatchObject({ lag: 2, includeDailyChanges: true, x: { recovery: "sleep" }, y: { recovery: "hrv" } });
  await expect(result.getByText("2 / 28")).toBeVisible();
  await expect(result.getByText(labels.correlationChangeCoefficient).locator("..")).toContainText("—");
  await result.getByText(labels.correlationChangePoints, { exact: true }).click();
  await expect(result.getByRole("img", { name: /Verandering in .*→ Verandering in/u })).toBeVisible();
  await result.getByText(labels.pairedReadings, { exact: true }).click();
  await expect(result.getByRole("row", { name: "2024-10-03 27 2024-10-05 -3" })).toBeVisible();

  await page.getByText(labels.shareCorrelationPair, { exact: true }).click();
  const preview = page.getByLabel(labels.reportPreview);
  await expect(preview).toBeVisible();
  expect(JSON.parse(await preview.innerText()).result).toMatchObject({ n: 10, rho: 0.9 });
  expect(JSON.parse(await preview.innerText()).result).not.toHaveProperty("dailyChanges");
  await page.getByLabel(labels.secondMetric).selectOption("headache");
  await expect(checkbox).toHaveCount(0);
  await expect(result).toHaveCount(0);
  await expect.poll(() => calls.at(-1)).toMatchObject({ y: { headache: true } });
  expect(calls.at(-1)).not.toHaveProperty("includeDailyChanges");
});
