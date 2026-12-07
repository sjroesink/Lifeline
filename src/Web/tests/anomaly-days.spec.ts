import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner traces a flagged HRV day to its reference nights and shares the counts", async ({
  page,
}) => {
  const end = "2011-03-29";
  const references = Array.from({ length: 28 }, (_, index) => ({
    day: "2011-03-" + String(index + 1).padStart(2, "0"),
    value: 59 + 2 * (index % 2),
  }));
  const counts = {
    method: "rolling-source-mad-v1",
    metric: "hrv",
    zone: "Europe/Amsterdam",
    from: end,
    end,
    days: 1,
    lookback: 28,
    minimumReference: 14,
    threshold: 3.5,
    high: 1,
    low: 0,
    typical: 0,
    missing: 0,
    insufficient: 0,
    zeroMad: 0,
  };
  await page.route("**/api/v1/analyses/anomalies/days?*", (route) => {
    const url = new URL(route.request().url());
    const metric = url.searchParams.get("metric");
    expect(url.searchParams.get("days")).toBe("1");
    expect(url.searchParams.get("end")).toBe(end);
    return route.fulfill({
      json:
        metric === "hrv"
          ? {
              unit: "ms",
              summary: counts,
              flagged: [
                {
                  day: end,
                  source: "00000000-0000-4000-8000-000000000001",
                  label: "Fixture watch",
                  value: 85,
                  median: 60,
                  mad: 1,
                  high: true,
                  references,
                },
              ],
            }
          : {
              unit: "bpm",
              summary: { ...counts, metric, high: 0, missing: 1 },
              flagged: [],
            },
    });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  const search = page.getByRole("searchbox", { name: labels.findQuestion });
  await search.fill("HRV");
  await expect(page.getByRole("button", { name: labels.anomalyQuestion })).toBeVisible();
  await search.fill("afwijking " + end);
  await page.getByRole("button", { name: labels.anomalyQuestion }).click();
  await expect(page.getByText(labels.noFlaggedDays)).toBeVisible();
  await page
    .getByRole("combobox", { name: labels.metric, exact: true })
    .selectOption("hrv");
  await page
    .getByText(end + " · " + labels.higherThanBaseline + " · 85 ms", {
      exact: true,
    })
    .click();
  const baseline = page.getByRole("table", {
    name: labels.referenceDays + " (28)",
  });
  await expect(baseline.getByRole("row")).toHaveCount(29);
  await expect(baseline.getByRole("row").last()).toContainText("2011-03-28");
  await page.getByText(labels.shareAnomalyCounts, { exact: true }).click();
  expect(
    JSON.parse(await page.getByLabel(labels.reportPreview).innerText()),
  ).toEqual({
    tool: "detect_anomalies",
    selection: "hrv",
    result: counts,
  });
  await page.getByRole("button", { name: labels.openAnomalyDay }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(end);
});

test("the owner selects an exact sensor series, inspects its baseline and approves only aggregate counts", async ({ page }) => {
  const end = "2017-04-02";
  const source = "00000000-0000-4000-8000-000000000003";
  const series = { source, dataset: "history", metric: "fixture.temperature", unit: "°C" };
  const catalog = { ...series, label: "Fixture bedroom", first: "2017-03-01", last: end };
  const summary = {
    ...series, method: "rolling-series-day-median-mad-v1", zone: "Europe/Amsterdam",
    from: "2017-03-29", end, days: 5, lookback: 28, minimumReference: 14, threshold: 3.5,
    high: 1, low: 0, typical: 2, missing: 1, insufficient: 0, zeroMad: 0, excluded: 1,
  };
  const day = "2017-03-29";
  const references = Array.from({ length: 14 }, (_, index) => ({
    day: "2017-03-" + String(index + 1).padStart(2, "0"), value: 20 + index % 3,
  }));
  await page.route(/\/api\/v1\/series\?numericOnly=true$/, (route) => route.fulfill({ json: [catalog, { ...catalog, dataset: "hourly" }] }));
  await page.route(`**/api/v1/series/${source}/anomalies?*`, (route) => {
    const query = new URL(route.request().url()).searchParams;
    expect(Object.fromEntries(query)).toEqual({ dataset: "history", metric: series.metric, unit: series.unit, end, days: "5" });
    return route.fulfill({ json: { unit: series.unit, summary, flagged: [{
      day, source, label: catalog.label, value: 31, median: 21, mad: 1, high: true, references,
      context: { illnessOnDay: true, illnessReferenceDays: [references[0].day], sourceChange: null,
        mappingChange: { day: "2017-03-24", effectiveAt: "2017-03-24T05:30:00Z",
          previousEntity: "sensor.fixture_previous", nextEntity: "sensor.fixture_next" } },
    }] } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("uitschieter 2017-03-29 t/m " + end);
  await page.getByRole("button", { name: labels.anomalyQuestion }).click();
  const choice = page.getByRole("combobox", { name: labels.metric, exact: true });
  await choice.selectOption({ label: `${catalog.label} · ${series.metric} · ${series.unit} · history` });
  await expect(page.getByRole("list", { name: labels.anomalyDayContext })).toHaveCount(0);
  await page.getByText(`${day} · ${labels.higherThanBaseline} · 31 °C`, { exact: true }).click();
  const context = page.getByRole("list", { name: labels.anomalyDayContext });
  await expect(context.getByText(labels.anomalyDayIllness)).toBeVisible();
  await expect(context.getByText(/sensor\.fixture_previous → sensor\.fixture_next/)).toContainText("06:30");
  const table = page.getByRole("table", { name: `${labels.referenceDays} (14)` });
  await expect(table.getByRole("row")).toHaveCount(15);
  await expect(table.getByRole("row", { name: /2017-03-01/ })).toContainText(labels.anomalyIllnessRecorded);
  await expect(table.getByRole("row", { name: /2017-03-02/ })).not.toContainText(labels.anomalyIllnessRecorded);
  await expect(page.getByText(labels.anomalyExcludedDays, { exact: true }).locator("..").locator("dd")).toHaveText("1");
  await page.getByText(labels.shareAnomalyCounts, { exact: true }).click();
  expect(JSON.parse(await page.getByLabel(labels.reportPreview).innerText())).toEqual({
    tool: "detect_anomalies", selection: "series", result: summary,
  });
  await page.getByRole("button", { name: labels.openAnomalyDay }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
});
