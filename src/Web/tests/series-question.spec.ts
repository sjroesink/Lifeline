import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner resolves a free-form measurement question and sends only bounded series parameters", async ({ page }) => {
  const source = "00000000-0000-4000-8000-000000000057";
  const series = ["history", "hourly"].map(dataset => ({
    source, dataset, label: "CO₂ slaapkamer", metric: "environment", unit: "ppm", first: "2024-01-01", last: "2024-12-31",
  }));
  await page.route("**/api/v1/series", route => route.fulfill({ json: series }));
  const calls: URL[] = [];
  await page.route("**/api/v1/series/*/summary?**", route => {
    calls.push(new URL(route.request().url()));
    return route.fulfill({ json: {
      records: 5, numeric: 4, daysWithRecords: 3, daysWithNumbers: 2,
      minimum: 250, maximum: 802, mean: 456, median: 350,
      maximumAt: "2024-10-27T01:15:00Z", minimumAt: "2024-10-22T05:30:00Z",
      latestAt: "2024-10-28T05:10:00Z", latestState: "unknown", latestValue: null,
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  const select = page.getByRole("combobox", { name: labels.selectQuestionSeries, exact: true });
  const calculate = page.getByRole("button", { name: labels.computeSeriesAnswer });
  await finder.fill("Wat was de hoogste CO2 in mijn slaapkamer tussen 22:00 en 07:00 in oktober 2024?");
  await expect(page.getByLabel(labels.seriesOperation)).toHaveValue("maximum");
  await expect(select).toHaveValue("");
  await expect(calculate).toBeDisabled();
  expect(calls).toHaveLength(0);
  await select.selectOption({ label: "CO₂ slaapkamer · environment · ppm · history" });
  await calculate.click();
  await expect(page.getByText("802 ppm", { exact: true })).toBeVisible();
  await expect(page.locator('time[datetime="2024-10-27T01:15:00Z"]')).toContainText("02:15");
  expect(Object.fromEntries(calls[0].searchParams)).toEqual({ dataset: "history", metric: "environment", unit: "ppm",
    from: "2024-10-01", to: "2024-10-31", fromClock: "22:00", untilClock: "07:00" });
  await page.getByText(labels.shareSeriesAnswer, { exact: true }).click();
  const preview = JSON.parse(await page.getByLabel(labels.reportPreview).innerText());
  expect(preview).toEqual({ tool: "summarize_period", selection: "series", result: {
    method: "observed-series-summary-v1", source: "CO₂ slaapkamer", dataset: "history", metric: "environment", unit: "ppm",
    from: "2024-10-01", to: "2024-10-31", zone: "Europe/Amsterdam", fromClock: "22:00", untilClock: "07:00",
    operation: "maximum", value: 802, resultUnit: "ppm", records: 5, numeric: 4, daysWithRecords: 3, daysWithNumbers: 2,
  } });
  await page.getByRole("button", { name: labels.grantOnce }).click();
  const code = page.getByLabel(labels.mcpCode);
  await expect(code).toBeVisible();
  const data = { tool: "summarize_period", grant: await code.inputValue() };
  const redeem = () => page.request.post("/api/v1/shares/redeem", { headers: { "X-Life-Request": "1" }, data });
  expect(await (await redeem()).json()).toEqual(preview);
  expect((await redeem()).status()).toBe(404);
  await finder.fill("Wat was de laatste waarde van CO₂ history na 14:00 gisteren?");
  await expect(page.getByLabel(labels.seriesOperation)).toHaveValue("latest");
  await expect(page.getByText("802 ppm", { exact: true })).toHaveCount(0);
  await calculate.click();
  await expect(page.getByText("unknown", { exact: true })).toBeVisible();
  await expect(page.getByText(labels.shareSeriesAnswer, { exact: true })).toHaveCount(0);
  expect(calls[1].searchParams.get("strictStart")).toBe("true");
  await finder.fill("Wat was de hoogste CO2 vanaf 25:90?");
  await expect(page.getByText(labels.seriesClockHelp)).toBeVisible();
  await expect(calculate).toHaveCount(0);
  await finder.fill("Hoogste en laagste CO2 history in oktober 2024");
  await expect(page.getByLabel(labels.seriesOperation)).toHaveValue("");
  await expect(calculate).toBeDisabled();
  expect(calls).toHaveLength(2);
});

test("an Ollama proposal stays editable and does not run the measurement query until confirmed", async ({ page }) => {
  const source = "00000000-0000-4000-8000-000000000057";
  await page.route("**/api/v1/series", route => route.fulfill({ json: [{
    source, dataset: "history", label: "CO₂ slaapkamer", metric: "environment", unit: "ppm", first: "2024-01-01", last: "2024-12-31",
  }] }));
  const prompts: unknown[] = [];
  await page.route("**/api/v1/ai/question-plan", route => {
    if (route.request().method() === "GET") return route.fulfill({ json: { available: true } });
    prompts.push(route.request().postDataJSON());
    return route.fulfill({ json: { choice: 0, operation: "mean" } });
  });
  const calculations: URL[] = [];
  await page.route("**/api/v1/series/*/summary?**", route => {
    calculations.push(new URL(route.request().url()));
    return route.fulfill({ json: { records: 5, numeric: 5, daysWithRecords: 3, daysWithNumbers: 3, mean: 417, median: 405 } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const question = "Wat was een typische CO₂-waarde in de slaapkamer in oktober 2024?";
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill(question);
  await page.getByRole("button", { name: labels.askSeries, exact: true }).click();
  const propose = page.getByRole("button", { name: labels.seriesPlannerAction });
  await expect(propose).toBeEnabled();
  expect(prompts).toEqual([]);
  expect(calculations).toEqual([]);
  await propose.click();
  await expect(page.getByText(labels.seriesPlannerReview)).toBeVisible();
  const operation = page.getByLabel(labels.seriesOperation);
  await expect(operation).toHaveValue("mean");
  expect(prompts).toEqual([{ question, candidates: ["CO₂ slaapkamer · environment · ppm · history"] }]);
  expect(calculations).toEqual([]);
  await operation.selectOption("median");
  await page.getByRole("button", { name: labels.computeSeriesAnswer }).click();
  await expect(page.getByText("405 ppm", { exact: true })).toBeVisible();
  expect(calculations).toHaveLength(1);
  expect(Object.fromEntries(calculations[0].searchParams)).toEqual({ dataset: "history", metric: "environment", unit: "ppm",
    from: "2024-10-01", to: "2024-10-31" });
});
