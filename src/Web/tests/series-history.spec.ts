import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("two sources align by calendar day and retain their units, gaps and selections", async ({
  page,
}) => {
  const first = {
    source: "00000000-0000-4000-8000-000000000011",
    label: "Fixture watch",
    metric: "hrv.night",
    dataset: "hrv",
    unit: "ms",
    first: "2024-10-21",
    last: "2024-10-28",
  };
  const second = {
    ...first,
    source: "00000000-0000-4000-8000-000000000012",
    label: "Fixture room",
    metric: "environment",
    dataset: "history",
    unit: "°C",
  };
  let requests = 0;
  await page.route("**/api/v1/series", (route) =>
    route.fulfill({
      json: ++requests === 1 ? [first, second] : [second, first],
    }),
  );
  await page.route("**/api/v1/series/*/points?*", (route) =>
    route.fulfill({ json: { points: [], nextCursor: null } }),
  );
  await page.route("**/api/v1/series/*/daily?*", (route) => {
    const url = new URL(route.request().url());
    const room = url.pathname.includes(second.source);
    const series = room ? second : first;
    for (const key of ["dataset", "metric", "unit"] as const)
      expect(url.searchParams.get(key)).toBe(series[key]);
    const from = Date.parse(url.searchParams.get("from")!);
    const rows = Array.from({ length: 7 }, (_, i) => {
      const day = new Date(from + i * 86400000).toISOString().slice(0, 10);
      const value = room
        ? i === 6
          ? 0
          : i === 4
            ? 18
            : null
        : i === 6
          ? 52
          : i === 5
            ? 54
            : null;
      return {
        day,
        records: value !== null || (i === 5 && room) ? 1 : 0,
        numeric: value !== null ? 1 : 0,
        median: value,
        minimum: value,
        maximum: value,
        rollingDays: room
          ? Number(i >= 4) + Number(i === 6)
          : Number(i >= 5) + Number(i === 6),
        rollingMean: value === null ? null : i !== 6 ? value : room ? 9 : 53,
      };
    });
    return route.fulfill({ json: room ? rows.reverse() : rows });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill("2024-10-27");
  await page.getByText(labels.viewSeries, { exact: true }).click();
  await page
    .getByRole("combobox", { name: labels.period, exact: true })
    .selectOption("7");
  const compare = page.getByRole("combobox", {
    name: labels.compareWithSeries,
    exact: true,
  });
  await compare.selectOption({ index: 1 });
  await expect(
    page.getByText(
      labels.pairedSeriesDays.replace("{paired}", "1").replace("{days}", "7"),
    ),
  ).toBeVisible();
  const charts = page.locator("figure.series-history");
  await expect(charts).toHaveCount(2);
  await expect(charts.first().locator("figcaption")).toContainText("ms");
  await expect(charts.last().locator("figcaption")).toContainText("°C");
  await expect(charts.first().locator("rect.weekly-trend")).toHaveCount(2);
  await expect(charts.first().locator("path.weekly-trend")).toHaveCount(1);
  await expect(charts.last().locator("rect.weekly-trend")).toHaveCount(2);
  await expect(charts.last().locator("path.weekly-trend")).toHaveCount(0);
  const x = await charts
    .first()
    .locator("g")
    .filter({ hasText: "2024-10-27" })
    .locator("circle")
    .getAttribute("cx");
  await expect(
    charts
      .last()
      .locator("g")
      .filter({ hasText: "2024-10-27" })
      .locator("circle"),
  ).toHaveAttribute("cx", x!);
  await page.getByText(labels.compareSeriesTable, { exact: true }).click();
  const table = page.getByRole("table").filter({ hasText: second.label });
  await expect(
    table.getByRole("row", { name: /2024-10-26/ }).getByRole("cell"),
  ).toHaveText([
    "1",
    "1",
    "54",
    "54 · 1/7 " + labels.days,
    "1",
    "0",
    "—",
    "— · 1/7 " + labels.days,
  ]);
  await expect(
    table.getByRole("row", { name: /2024-10-27/ }).getByRole("cell"),
  ).toHaveText([
    "1",
    "1",
    "52",
    "53 · 2/7 " + labels.days,
    "1",
    "1",
    "0",
    "9 · 2/7 " + labels.days,
  ]);
  await page
    .getByRole("checkbox", { name: labels.seriesRollingMean })
    .uncheck();
  await expect(charts.locator(".weekly-trend")).toHaveCount(0);
  await page.getByLabel(labels.timelineDate).fill("2024-10-28");
  await expect(
    table.getByRole("row", { name: /2024-10-28/ }).getByRole("cell"),
  ).toHaveText(["1", "1", "52", "1", "1", "0"]);
  expect(requests).toBeGreaterThan(1);
  await compare.selectOption("");
  await expect(charts).toHaveCount(1);
  await expect(
    page.getByText(labels.seriesDailyTable, { exact: true }),
  ).toBeVisible();
});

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
        rollingDays: i === 6 ? 1 : 0,
        rollingMean: i === 6 ? 19 : null,
      })),
    });
  });
  const resolutions: number[] = [];
  await page.route("**/api/v1/series/*/bins?*", (route) => {
    const url = new URL(route.request().url());
    const minutes = Number(url.searchParams.get("minutes"));
    resolutions.push(minutes);
    expect(url.pathname).toBe("/api/v1/series/" + source + "/bins");
    expect(Object.fromEntries(url.searchParams)).toEqual({
      metric: "environment",
      dataset: "history",
      unit: "°C",
      day: "2024-10-27",
      minutes: String(minutes),
    });
    return route.fulfill({
      json: [
        {
          start: "2024-10-27T00:15:00Z",
          records: 3,
          numeric: 2,
          mean: 19,
          minimum: 18,
          maximum: 20,
        },
        {
          start: "2024-10-27T01:15:00Z",
          records: 1,
          numeric: 0,
          mean: null,
          minimum: null,
          maximum: null,
        },
      ],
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
  expect(resolutions).toEqual([]);
  const resolution = page.getByLabel(labels.dayResolution);
  for (const minutes of [5, 15]) {
    await resolution.selectOption(String(minutes));
    const bins = page.getByRole("table").filter({ hasText: labels.binCounts });
    await expect(bins.getByRole("row").nth(1).getByRole("cell")).toHaveText([
      "19",
      "18",
      "20",
      "2 / 3",
    ]);
    await expect(bins.getByRole("row").nth(2).getByRole("cell")).toHaveText([
      "—",
      "—",
      "—",
      "0 / 1",
    ]);
    const times = await bins.locator("time").allTextContents();
    expect(new Set(times).size).toBe(2);
  }
  expect(resolutions).toEqual([5, 15]);
  await resolution.selectOption("0");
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
