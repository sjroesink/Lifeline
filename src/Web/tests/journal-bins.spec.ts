import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("a nightly summary keeps its source date and never acquires a midnight reading in the combined timeline", async ({
  page,
}) => {
  const day = "2016-10-31";
  await page.route("**/api/v1/series", (route) =>
    route.fulfill({
      json: [
        {
          source: crypto.randomUUID(),
          dataset: "hrv",
          metric: "hrv.night",
          unit: "ms",
          label: "Fixture nightly HRV",
          first: day,
          last: day,
        },
      ],
    }),
  );
  await page.route("**/api/v1/series/*/bins?*", (route) => {
    expect(new URL(route.request().url()).searchParams.has("calendarDay")).toBe(
      false,
    );
    return route.fulfill({
      json: [
        {
          start: "2016-10-30T23:00:00Z",
          records: 1,
          numeric: 1,
          mean: 45,
          minimum: 45,
          maximum: 45,
        },
      ],
    });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  await page.getByText(labels.viewSeries, { exact: true }).click();
  await page.getByLabel(labels.dayResolution).selectOption("15");
  await page.getByLabel(labels.combineWithJournal).check();
  const summary = page
    .getByText(labels.sourceDayValue + " · " + day, { exact: true })
    .locator("..");
  await expect(summary).toContainText("45");
  await expect(summary.locator("time")).toHaveCount(0);
  await expect(page.getByText(labels.noTimedEntries)).toBeVisible();
});

test("journal entries align with measured bins across both clock occurrences and remain accessible in gaps", async ({
  page,
}) => {
  const day = "2016-10-30";
  const name = "Overnight fixture " + crypto.randomUUID();
  const headers = { "X-Life-Request": "1" };
  for (const [type, observedAt, values] of [
    [
      "symptom",
      "2016-10-29T21:40:00Z",
      { name, severity: 3, end: day + "T02:12" },
    ],
    ["note", day + "T03:02:00Z", { text: "Fixture with no sensor reading" }],
    ["complete", day + "T22:59:00Z", { day }],
  ] as const) {
    const result = await page.request.post("/api/v1/entries", {
      headers,
      data: {
        id: crypto.randomUUID(),
        type,
        typeVersion: 1,
        observedAt,
        recordedAt: observedAt,
        zone: "Europe/Amsterdam",
        values,
      },
    });
    expect(result.ok()).toBe(true);
  }
  const series = {
    source: crypto.randomUUID(),
    dataset: "history",
    metric: "environment",
    unit: "°C",
    label: "Fixture room",
    first: day,
    last: day,
  };
  await page.route("**/api/v1/series", (route) =>
    route.fulfill({ json: [series] }),
  );
  await page.route("**/api/v1/series/*/bins?*", (route) => {
    const query = new URL(route.request().url()).searchParams;
    return route.fulfill({
      json:
        query.get("calendarDay") === "true"
          ? [
              {
                start: day + "T00:10:00Z",
                records: 2,
                numeric: 2,
                mean: 0,
                minimum: 0,
                maximum: 0,
              },
              {
                start: day + "T01:10:00Z",
                records: 1,
                numeric: 0,
                mean: null,
                minimum: null,
                maximum: null,
              },
            ]
          : [],
    });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  await page.getByText(labels.viewSeries, { exact: true }).click();
  await page.getByLabel(labels.dayResolution).selectOption("5");
  await page.getByLabel(labels.combineWithJournal).check();
  const table = page.getByRole("table", { name: /Fixture room/ });
  const rows = table.getByRole("row");
  await expect(rows).toHaveCount(5);
  await expect(rows.nth(1)).toContainText(labels.ongoingAtMidnight);
  await expect(rows.nth(2)).toContainText("0 °C");
  await expect(rows.nth(2)).toContainText(labels.intervalActive);
  await expect(rows.nth(3)).toContainText(labels.noNumericReadings);
  await expect(rows.nth(3)).toContainText(labels.intervalEnd);
  expect(await rows.nth(2).getByRole("rowheader").innerText()).not.toBe(
    await rows.nth(3).getByRole("rowheader").innerText(),
  );
  await expect(rows.nth(4)).toContainText(labels.noBinReadings);
  await expect(
    page.getByText(labels.calendarEntries, { exact: true }),
  ).toBeVisible();
  await rows
    .nth(4)
    .getByRole("button", { name: /Fixture with no sensor reading/ })
    .click();
  await expect(page.getByRole("dialog").locator("textarea")).toHaveValue(
    "Fixture with no sensor reading",
  );
});
