import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner opens calendar trends and confirms the grouping and dates from a local question", async ({ page }) => {
  const source = "00000000-0000-4000-8000-000000000057";
  const catalog = [{ source, label: "CO₂ slaapkamer", dataset: "history", metric: "environment", unit: "ppm",
    first: "2021-01-01", last: "2024-03-31" }];
  const requests: URL[] = [];
  await page.setViewportSize({ width: 390, height: 780 });
  await page.route("**/api/v1/series?numericOnly=true", route => route.fulfill({ json: catalog }));
  await page.route("**/api/v1/series/*/calendar?**", route => {
    const url = new URL(route.request().url());
    requests.push(url);
    return route.fulfill({ json: url.searchParams.get("groupBy") === "year"
      ? [{ period: "2021-01-01", from: "2021-01-01", to: "2021-12-31", calendarDays: 365, possible: 365,
        reported: 0, excluded: 0, minimum: null, median: null, maximum: null }]
      : [{ period: "2024-02-26", from: "2024-02-28", to: "2024-03-03", calendarDays: 7, possible: 5,
        reported: 1, excluded: 1, minimum: 405, median: 405, maximum: 405 },
        { period: "2024-03-04", from: "2024-03-04", to: "2024-03-10", calendarDays: 7, possible: 7,
          reported: 5, excluded: 0, minimum: 390, median: 410, maximum: 440 }] });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill("2024-03-31");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const panel = page.getByRole("heading", { name: labels.seriesCalendar, level: 2 }).locator("..");
  await panel.getByText(labels.seriesCalendarOpen).click();
  await panel.getByLabel(labels.selectQuestionSeries).selectOption({ label: "CO₂ slaapkamer · environment · ppm · history" });
  await panel.getByLabel(labels.seriesCalendarGroup).selectOption("week");
  await panel.getByLabel(labels.periodStart).fill("2024-02-28");
  await panel.getByLabel(labels.periodEnd).fill("2024-03-10");
  expect(requests).toHaveLength(0);
  await panel.getByRole("button", { name: labels.seriesCalendarCompute }).click();
  await expect(panel.getByRole("img", { name: /CO₂ slaapkamer/u })).toBeVisible();
  await expect(panel.getByRole("row", { name: /2024-02-28.*Deelperiode.*405.*1\/5.*1 gewist/u })).toBeVisible();
  await expect(panel.getByRole("row", { name: /2024-03-04.*390.*410.*440.*5\/7.*2 zonder bruikbare waarde/u })).toBeVisible();
  expect(Object.fromEntries(requests[0].searchParams)).toEqual({
    dataset: "history", metric: "environment", unit: "ppm", groupBy: "week", from: "2024-02-28", to: "2024-03-10",
  });
  await panel.getByText(labels.seriesCalendarShare, { exact: true }).click();
  const previewText = panel.getByLabel(labels.reportPreview);
  await expect(previewText).toBeVisible();
  const preview = JSON.parse(await previewText.innerText());
  expect(preview).toEqual({ tool: "summarize_calendar", selection: "series-calendar", result: {
    method: "calendar-series-day-median-v1", source: "CO₂ slaapkamer", dataset: "history", metric: "environment", unit: "ppm",
    from: "2024-02-28", to: "2024-03-10", groupBy: "week", minimumDays: 5,
    buckets: [
      { from: "2024-02-28", to: "2024-03-03", possible: 5, reported: 1, excluded: 1, median: null },
      { from: "2024-03-04", to: "2024-03-10", possible: 7, reported: 5, excluded: 0, median: 410 },
    ],
  } });
  await panel.getByRole("button", { name: labels.grantOnce }).click();
  const grant = panel.getByLabel(labels.mcpCode);
  await expect(grant).toBeVisible();
  const code = await grant.inputValue();
  const redeem = (tool: string) => page.request.post("/api/v1/shares/redeem", {
    headers: { "X-Life-Request": "1" }, data: { tool, grant: code },
  });
  expect((await redeem("get_series")).status()).toBe(404);
  expect(await (await redeem(preview.tool)).json()).toEqual(preview);
  expect((await redeem(preview.tool)).status()).toBe(404);
  await panel.getByRole("button", { name: labels.seriesCalendarAvailable }).click();
  await expect(panel.getByLabel(labels.periodStart)).toHaveValue("2021-01-01");
  await expect(panel.getByLabel(labels.periodEnd)).toHaveValue("2024-03-31");
  await expect(panel.getByRole("table")).toHaveCount(0);
  await expect(grant).toHaveCount(0);

  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  const answer = page.getByRole("heading", { name: labels.seriesCalendar, level: 3 }).locator("..");
  for (const [query, groupBy, from, to] of [
    ["CO₂ per week vorige maand", "week", "2024-02-01", "2024-02-29"],
    ["CO₂ per maand in 2024", "month", "2024-01-01", "2024-03-31"],
    ["CO₂ per jaar sinds 2021", "year", "2021-01-01", "2024-03-31"],
  ]) {
    // The sample questions are user input in the interface language.
    await finder.fill(query);
    await expect(answer.getByLabel(labels.seriesCalendarGroup)).toHaveValue(groupBy);
    await expect(answer.getByLabel(labels.periodStart)).toHaveValue(from);
    await expect(answer.getByLabel(labels.periodEnd)).toHaveValue(to);
    await expect(answer.getByLabel(labels.selectQuestionSeries)).not.toHaveValue("");
  }
  expect(requests).toHaveLength(1);
  await answer.getByRole("button", { name: labels.seriesCalendarCompute }).click();
  await expect(answer.getByText(labels.seriesCalendarNoMeasurements)).toBeVisible();
  expect(Object.fromEntries(requests[1].searchParams)).toMatchObject({ groupBy: "year", from: "2021-01-01", to: "2024-03-31" });
  await finder.fill("CO₂ per maand sinds 2000");
  await expect(answer.getByText(labels.seriesCalendarRangeHelp)).toBeVisible();
  await expect(answer.getByRole("button", { name: labels.seriesCalendarCompute })).toHaveCount(0);
  await finder.fill("CO₂ per week na 14:00");
  await expect(answer.getByText(labels.seriesCalendarClockHelp)).toBeVisible();
  await expect(answer.getByRole("button", { name: labels.seriesCalendarCompute })).toHaveCount(0);
});
