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
  await page
    .getByRole("searchbox", { name: labels.findQuestion })
    .fill("afwijking " + end);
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
