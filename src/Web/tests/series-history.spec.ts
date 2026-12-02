import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the selected series opens a bounded daily chart and exposes gaps in its table", async ({
  page,
}) => {
  const source = "00000000-0000-4000-8000-000000000001";
  await page.route("**/api/v1/series", (route) =>
    route.fulfill({
      json: [
        {
          source,
          label: "Fixture",
          dataset: "history",
          metric: "environment",
          unit: "°C",
          first: "2024-10-25",
          last: "2024-10-27",
        },
      ],
    }),
  );
  await page.route("**/api/v1/series/*/daily?*", (route) => {
    const url = new URL(route.request().url());
    expect(Object.fromEntries(url.searchParams)).toEqual({
      from: "2024-10-21",
      to: "2024-10-27",
      metric: "environment",
      dataset: "history",
      unit: "°C",
    });
    return route.fulfill({
      json: Array.from({ length: 7 }, (_, i) => ({
        day: "2024-10-" + (21 + i),
        records: i === 6 ? 2 : 0,
        numeric: i === 6 ? 2 : 0,
        minimum: i === 6 ? 18 : null,
        median: i === 6 ? 19 : null,
        maximum: i === 6 ? 20 : null,
      })),
    });
  });
  await page.route("**/api/v1/series/*/points?*", (route) => {
    const query = new URL(route.request().url()).searchParams;
    expect(query.get("pageSize")).toBe("100");
    expect(query.get("dataset")).toBe("history");
    const next = query.has("cursor");
    if (next) expect(query.get("cursor")).toBe("next-fixture");
    return route.fulfill({
      json: {
        points: [
          {
            at: next ? "2024-10-27T01:15:00Z" : "2024-10-27T00:15:00Z",
            dataset: "history",
            value: next ? 20 : 18,
            state: null,
            unit: "°C",
          },
        ],
        nextCursor: next ? null : "next-fixture",
      },
    });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill("2024-10-27");
  await page.getByText(labels.viewSeries, { exact: true }).click();
  await expect(page.getByText("18 °C", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: labels.nextMeasurements }).click();
  await expect(page.getByText("20 °C", { exact: true })).toBeVisible();
  await expect(
    page.getByRole("button", { name: labels.nextMeasurements }),
  ).toHaveCount(0);
  await page.getByRole("button", { name: labels.previousMeasurements }).click();
  await expect(page.getByText("18 °C", { exact: true })).toBeVisible();
  await page
    .getByRole("combobox", { name: labels.period, exact: true })
    .selectOption("7");
  await expect(
    page.getByRole("img", { name: labels.seriesHistoryLegend }),
  ).toBeVisible();
  await expect(
    page.getByText("1 / 7 " + labels.daysWithRecords, { exact: false }),
  ).toBeVisible();
  await page.getByText(labels.seriesDailyTable, { exact: true }).click();
  const table = page
    .getByRole("table")
    .filter({ hasText: labels.numericValues });
  await expect(table.getByRole("row")).toHaveCount(8);
  await expect(table.getByRole("row", { name: /2024-10-21/ })).toContainText(
    "—",
  );
  await expect(
    table
      .getByRole("row", { name: /2024-10-27/ })
      .getByRole("cell")
      .nth(3),
  ).toHaveText("19");
});
