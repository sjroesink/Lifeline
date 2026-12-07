import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("local question dates reach the selected report and conflicting ranges require clarification", async ({
  page,
}) => {
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill("2024-03-31");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  const question = page.getByRole("button", { name: labels.caffeineQuestion });
  const apiCalls: URL[] = [];
  page.on("request", (r) => {
    const url = new URL(r.url());
    if (url.pathname === "/api/v1/analyses/compare") apiCalls.push(url);
  });
  // These are synthetic user queries in the interface language.
  for (const [query, start, end, days] of [
    ["Koffie vorige maand", "2024-02-01", "2024-02-29", "29"],
    ["Koffie afgelopen 14 dagen", "2024-03-18", "2024-03-31", "14"],
    ["Koffie afgelopen twee weken", "2024-03-18", "2024-03-31", "14"],
    ["Koffie 2024-03-24 t/m 2024-03-31", "2024-03-24", "2024-03-31", "8"],
    ["Espresso in februari 2024", "2024-02-01", "2024-02-29", "29"],
    ["Koffie gisteren", "2024-03-30", "2024-03-30", "1"],
    ["Koffie vorige week", "2024-03-18", "2024-03-24", "7"],
  ]) {
    const before = apiCalls.length;
    await finder.fill(query);
    await expect(finder.locator("..")).toContainText(start + " – " + end);
    expect(apiCalls.length).toBe(before);
    const reply = page.waitForResponse((r) =>
      r.url().includes("/api/v1/analyses/compare?"),
    );
    await question.click();
    expect((await reply).ok()).toBe(true);
    await expect(finder).toBeEnabled();
    expect(Object.fromEntries(apiCalls.at(-1)!.searchParams)).toEqual({
      end,
      days,
    });
  }
  for (const query of [
    "Koffie vorige maand en gisteren",
    "Koffie 2024-02-30",
    "Koffie laatste 500 dagen",
    "Koffie sinds februari",
  ]) {
    await finder.fill(query);
    await expect(page.getByText(labels.questionRangeHelp)).toBeVisible();
    await expect(question).toBeDisabled();
  }
  await finder.fill("Mijn slaapkwaliteit na koffie na 12.30 uur vorige maand");
  await question.click();
  const section = finder.locator("..");
  const cutoff = section.getByLabel(labels.caffeineCutoff, { exact: false });
  const metric = section.getByRole("combobox", { name: labels.trainingOutcome, exact: true });
  await expect(cutoff).toHaveValue("12:30");
  await expect(metric).toHaveValue("score");
  await expect(section.getByText(labels.caffeineMissingOutcome)).toBeVisible();
  expect(Object.fromEntries(apiCalls.at(-1)!.searchParams)).toEqual({
    end: "2024-02-29",
    days: "29",
    outcome: "score",
    cutoff: "12:30",
  });
  let detailCalls = 0;
  await page.route("**/api/v1/analyses/compare/nights?*", (route) => {
    const params = new URL(route.request().url()).searchParams;
    expect(Object.fromEntries(params)).toMatchObject({ end: "2024-02-29", days: "29", outcome: "score", cutoff: "12:30" });
    detailCalls++;
    return route.fulfill({ json: [
      { day: "2024-02-29", exposure: "unknown", reason: "incompleteDiary", value: 0 },
      { day: "2024-02-28", exposure: "without", reason: "without", value: null },
    ] });
  });
  await section.getByText(labels.caffeineViewNights, { exact: true }).click();
  const nightTable = section.getByRole("table", { name: labels.caffeineViewNights });
  await expect(nightTable.getByRole("row")).toHaveCount(3);
  await section.getByRole("combobox", { name: labels.caffeineGroup }).selectOption("unknown");
  await expect(nightTable.getByRole("row")).toHaveCount(2);
  await expect(nightTable.getByRole("cell", { name: "0", exact: true })).toBeVisible();
  await expect(nightTable.getByText(labels.caffeineIncompleteDiary)).toBeVisible();
  expect(detailCalls).toBe(1);
  await section.getByText(labels.shareCaffeineReport, { exact: true }).click();
  const preview = JSON.parse(
    await section.getByLabel(labels.reportPreview).innerText(),
  );
  expect(preview).toMatchObject({
    tool: "compare_periods",
    result: {
      end: "2024-02-29",
      days: 29,
      outcome: "score",
      unit: "points",
      cutoff: "12:30",
    },
  });
  expect(preview.result).not.toHaveProperty("nights");
  expect(JSON.stringify(preview)).not.toContain("incompleteDiary");
  await finder.fill("Slaapscore na cafeïne na 12:00 of na 15:00");
  await question.click();
  await expect(cutoff).toHaveValue("");
  await expect(section.getByText(labels.caffeineTimeHelp)).toBeVisible();
  const response = page.waitForResponse(
    (r) => new URL(r.url()).searchParams.get("cutoff") === "13:15",
  );
  await cutoff.fill("13:15");
  expect((await response).ok()).toBe(true);
  const previous = apiCalls.length;
  await finder.fill("Mijn slaapduur en slaapscore na koffie na 12 uur");
  await question.click();
  await expect(cutoff).toHaveValue("12:00");
  await expect(metric).toHaveValue("");
  await expect(section.getByText(labels.caffeineOutcomeHelp)).toBeVisible();
  expect(apiCalls).toHaveLength(previous);
});

test("the default caffeine groups open the underlying night from a small sample", async ({ page }) => {
  await page.route("**/api/v1/analyses/compare/nights?*", (route) => {
    const query = new URL(route.request().url()).searchParams;
    expect(query.get("cutoff")).toBe("14:00");
    const day = query.get("end")!;
    return route.fulfill({ json: [{ day, exposure: "late", reason: "late", value: 25200 }] });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByText(labels.caffeineViewNights, { exact: true }).click();
  const table = page.getByRole("table", { name: labels.caffeineViewNights });
  await expect(table.getByRole("cell", { name: "420 min" })).toBeVisible();
  const date = table.getByRole("button");
  const day = await date.innerText();
  await date.click();
  await expect(page.getByRole("dialog")).toContainText(day);
  await expect(page.getByRole("heading", { name: labels.nightDetails })).toBeVisible();
});

test("the owner reviews two calendar periods before comparing a journal field or measurement", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill("2024-03-08");
  const headers = { "X-Life-Request": "1" };
  for (const [month, score] of [["02", 2], ["03", 4]] as const) {
    for (let day = 1; day <= 5; day++) {
      const observedAt = `2024-${month}-0${day}T08:30:00Z`;
      const saved = await page.request.post("/api/v1/entries", { headers, data: {
        id: crypto.randomUUID(), type: "energy", typeVersion: 2, values: { score }, observedAt,
        recordedAt: observedAt, zone: "Europe/Amsterdam",
      }});
      expect(saved.ok()).toBe(true);
    }
  }
  const series = { source: "00000000-0000-4000-8000-000000000033", label: "Fixture CO2",
    metric: "co2", dataset: "history", unit: "ppm", first: "2024-02-01", last: "2024-03-08" };
  await page.route("**/api/v1/series?numericOnly=true", (route) => route.fulfill({ json: [series] }));
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const find = page.getByRole("searchbox", { name: labels.findQuestion });
  const panel = page.getByRole("region", { name: labels.periodQuestionTitle });
  const calculate = panel.getByRole("button", { name: labels.comparePeriods, exact: true });
  const requests: URL[] = [];
  page.on("request", request => {
    const url = new URL(request.url());
    if (url.pathname === "/api/v1/analyses/periods") requests.push(url);
  });
  await find.fill("Vergelijk mijn energie deze maand met vorige maand");
  await expect(panel.getByLabel(labels.periodJournalField).locator("option:checked")).toContainText(/energie/i);
  await expect(panel.getByRole("group", { name: labels.referencePeriod }).getByLabel(labels.periodEnd)).toHaveValue("2024-02-29");
  await expect(panel.getByRole("group", { name: labels.selectedPeriod }).getByLabel(labels.periodEnd)).toHaveValue("2024-03-08");
  expect(requests).toHaveLength(0);
  await calculate.click();
  const entries = panel.getByRole("table", { name: labels.periodResults });
  const cells = entries.getByRole("row").last().getByRole("cell");
  await expect(cells.nth(0)).toContainText("5/29 dagen");
  await expect(cells.nth(1)).toContainText("5/8 dagen");
  await expect(cells.nth(2)).toHaveText("2");
  expect(Object.fromEntries(requests[0].searchParams)).toMatchObject({ journalType: "energy", journalField: "score", journalOperation: "median" });
  await panel.getByText(labels.shareJournalComparison, { exact: true }).click();
  const journalPreview = panel.getByLabel(labels.reportPreview);
  await expect(journalPreview).toBeVisible();
  const approved = JSON.parse(await journalPreview.innerText());
  expect(approved).toEqual({ tool: "compare_periods", selection: "journal-periods", result: {
    method: "period-journal-daily-v1", zone: "Europe/Amsterdam", minimumDays: 5,
    label: expect.stringMatching(/energie/i), aggregation: "median", unit: "score", medianChange: 2,
    selected: { from: "2024-03-01", to: "2024-03-08", days: 8, n: 5, missing: 3, median: 4, mean: 4 },
    reference: { from: "2024-02-01", to: "2024-02-29", days: 29, n: 5, missing: 24, median: 2, mean: 2 },
  } });
  async function redeem() {
    await panel.getByRole("button", { name: labels.grantOnce }).click();
    const code = panel.getByLabel(labels.mcpCode);
    await expect(code).toBeVisible();
    const data = { tool: "compare_periods", grant: await code.inputValue() };
    const claim = () => page.request.post("/api/v1/shares/redeem", { headers, data });
    const result = await (await claim()).json();
    expect((await claim()).status()).toBe(404);
    return result;
  }
  expect(await redeem()).toEqual(approved);

  await find.fill("Wat is het verschil tussen mijn HRV in februari 2024 en maart 2024?");
  await expect(panel.getByRole("combobox", { name: labels.metric, exact: true })).toHaveValue("hrv");
  await calculate.click();
  await expect(panel.getByRole("rowheader", { name: /HRV/ })).toBeVisible();
  expect(Object.fromEntries(requests.at(-1)!.searchParams)).toMatchObject({
    from: "2024-03-01", to: "2024-03-31", referenceFrom: "2024-02-01", referenceTo: "2024-02-29", recoveryMetric: "hrv",
  });
  await panel.getByText(labels.shareSeriesComparison, { exact: true }).click();
  const recoveryPreview = panel.getByLabel(labels.reportPreview);
  await expect(recoveryPreview).toBeVisible();
  const approvedRecovery = JSON.parse(await recoveryPreview.innerText());
  expect(approvedRecovery.result.selected.metrics.map((metric: { key: string }) => metric.key)).toEqual(["hrv"]);
  expect(await redeem()).toEqual(approvedRecovery);

  await find.fill("CO2 afgelopen twee weken versus de periode ervoor");
  await expect(panel.getByRole("combobox", { name: labels.selectQuestionSeries, exact: true }).locator("option:checked")).toContainText("Fixture CO2");
  await calculate.click();
  await expect(panel.getByRole("rowheader", { name: /Fixture CO2/ })).toBeVisible();
  expect(Object.fromEntries(requests.at(-1)!.searchParams)).toMatchObject({
    from: "2024-02-24", to: "2024-03-08", referenceFrom: "2024-02-10", referenceTo: "2024-02-23", source: series.source,
  });

  await find.fill("Vergelijk HRV deze maand met gisteren");
  await expect(page.getByText(labels.periodQuestionDates)).toBeVisible();
  await find.fill("Vergelijk temperatuur na 14:00 deze maand met vorige maand");
  await expect(page.getByText(labels.periodQuestionFilters)).toBeVisible();
  expect(requests).toHaveLength(3);
});
