import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner checks a numeric control and may explicitly include its aggregate in a release", async ({ page }) => {
  const numeric = { source: "37e0a565-193f-4e16-9b2c-edbb0b4ddc29", dataset: "history", metric: "fixture.training", unit: "min" };
  const categorical = { ...numeric, metric: "fixture.presence", unit: "" };
  const numericKey = JSON.stringify([numeric.source, numeric.dataset, numeric.metric, numeric.unit]);
  const last = "2024-10-31";
  const descriptor = { label: "Fixture source", first: "2024-10-01", last };
  const calls: unknown[] = [];
  await page.route(url => url.pathname === "/api/v1/series", async route => {
    const numericOnly = new URL(route.request().url()).searchParams.get("numericOnly") === "true";
    await route.fulfill({ json: numericOnly ? [{ ...descriptor, ...numeric }]
      : [{ ...descriptor, ...numeric }, { ...descriptor, ...categorical }] });
  });
  await page.route(url => url.pathname === "/api/v1/analyses/series-correlation", async route => {
    const body = route.request().postDataJSON();
    calls.push(body);
    await route.fulfill({ json: {
      summary: { from: "2024-10-01", end: last, lag: body.lag, zone: "Europe/Amsterdam",
        method: "spearman-series-day-median-v1", n: 14, missing: 31 - body.lag - 14, rho: 0.9, interval: null },
      points: [],
      ...(body.control && { adjustment: {
        method: "partial-spearman-single-control-v1", n: 12, missingControl: 2, minimumPairs: 10,
        unadjustedRho: 0.51, adjustedRho: -1,
        points: [{ xDay: "2024-10-03", yDay: "2024-10-05",
          controlDay: body.control.onOutcomeDay ? "2024-10-05" : "2024-10-03", x: 420, y: 30, control: 75 }],
      } }),
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("HRV in oktober 2024");
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  await page.getByLabel(labels.lagDays).selectOption("2");
  await expect.poll(() => calls.at(-1)).toMatchObject({ lag: 2 });
  expect(calls.at(-1)).not.toHaveProperty("control");
  await page.getByText(labels.correlationControlTitle, { exact: true }).click();
  const selector = page.getByRole("combobox", { name: labels.correlationControlMetric, exact: true });
  await selector.selectOption(numericKey);
  await expect(selector.getByRole("option", { name: /fixture.presence/ })).toHaveCount(0);
  await expect.poll(() => calls.at(-1)).toMatchObject({
    x: { recovery: "sleep" }, y: { recovery: "hrv" }, lag: 2,
    control: { axis: numeric, onOutcomeDay: false },
  });
  const adjustment = page.getByRole("heading", {
    name: new RegExp(labels.correlationControlResult.split("{metric}")[0]),
  }).locator("..");
  await expect(adjustment.getByText(labels.correlationUnadjusted).locator("..")).toContainText("0,51");
  await expect(adjustment.getByText(labels.correlationAdjusted).locator("..")).toContainText("-1");
  await page.getByRole("combobox", { name: labels.correlationControlDay, exact: true }).selectOption("second");
  await expect.poll(() => calls.at(-1)).toMatchObject({ control: { onOutcomeDay: true } });
  await adjustment.getByText(labels.correlationControlPoints, { exact: true }).click();
  await expect(adjustment.getByRole("row", { name: "2024-10-03 · 420 2024-10-05 · 30 2024-10-05 · 75" })).toBeVisible();

  await page.getByText(labels.shareCorrelationPair, { exact: true }).click();
  const preview = page.getByLabel(labels.reportPreview);
  await expect(preview).toBeVisible();
  const result = JSON.parse(await preview.innerText()).result;
  expect(result).toMatchObject({ n: 14, rho: 0.9 });
  expect(result).not.toHaveProperty("control");
  expect(result).not.toHaveProperty("adjustment");
  const include = page.getByRole("checkbox", { name: labels.shareCorrelationAdjustment });
  await expect(include).not.toBeChecked();
  await include.check();
  const approvedPreview = JSON.parse(await preview.innerText());
  expect(approvedPreview.result).toEqual({ ...result, adjustment: {
    method: "partial-spearman-single-control-v1", control: "Fixture source · fixture.training · min · history",
    onOutcomeDay: true, minimumPairs: 10, n: 12, missingControl: 2, unadjustedRho: 0.51, adjustedRho: -1,
  } });
  const approval = page.waitForResponse(response => new URL(response.url()).pathname === "/api/v1/shares");
  await page.getByRole("button", { name: labels.grantOnce, exact: true }).click();
  const approved = await approval;
  expect(approved.ok()).toBe(true);
  expect(approved.request().postDataJSON().result).toEqual(approvedPreview);
  await expect(page.getByLabel(labels.mcpCode)).toBeVisible();

  await page.getByLabel(labels.lagDays).selectOption("1");
  await page.getByText(labels.shareCorrelationPair, { exact: true }).click();
  await expect(include).not.toBeChecked();
  expect(JSON.parse(await preview.innerText()).result).not.toHaveProperty("adjustment");

  await page.getByRole("combobox", { name: labels.firstMetric, exact: true }).selectOption(numericKey);
  await expect(selector).toHaveValue("");
  await expect(adjustment).toHaveCount(0);
  await expect.poll(() => calls.at(-1)).toMatchObject({ x: numeric });
  expect(calls.at(-1)).not.toHaveProperty("control");
});
