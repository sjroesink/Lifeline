import { randomUUID } from "node:crypto";
import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test("the owner compares equally weighted cycles and changes the exclusions", async ({ page }) => {
  const headers = { "X-Life-Request": "1" };
  const first = Date.parse("2009-03-01T12:00:00Z");
  const time = (offset: number) => new Date(first + offset * 86_400_000).toISOString();
  const day = (offset: number) => time(offset).slice(0, 10);
  const values = [1, 3, 3, 4];
  const measurements = await Promise.all(Array.from({ length: 20 }, (_, offset) =>
    page.request.post("/api/v1/entries", { headers, data: {
      id: randomUUID(), type: "energy", typeVersion: 1, observedAt: time(offset), recordedAt: time(offset),
      zone: "Europe/Amsterdam", values: { score: values[Math.floor(offset / 5)] },
    } }),
  ));
  for (const saved of measurements) expect(saved.ok()).toBe(true);
  expect((await page.request.post("/api/v1/entries", { headers, data: {
    id: randomUUID(), type: "journal.illness", typeVersion: 1, observedAt: time(15), recordedAt: time(15),
    zone: "Europe/Amsterdam", values: { last_day: day(15) },
  } })).ok()).toBe(true);
  const experiment = await page.request.post("/api/v1/experiments", { headers, data: {
    name: "Fixture repeated energy comparison", outcome: "energy", baselineStart: day(0),
    changeStart: day(5), endDay: day(9), repeats: 2,
  } });
  expect(experiment.ok()).toBe(true);
  const { id } = await experiment.json();
  try {
    expect((await page.request.put(`/api/v1/experiments/${id}/days/${day(0)}`, { headers, data: {
      version: 1, adherence: "missed", illness: false, travel: false, note: "Fixture missed routine",
    } })).ok()).toBe(true);
    await page.goto("/");
    await page.getByRole("button", { name: labels.insights, exact: true }).click();
    await page.getByLabel(labels.selectExperiment).selectOption(id);
    await page.getByText(labels.studyCycleComparison, { exact: true }).click();
    const region = page.getByRole("region", { name: labels.studyCycleComparison });
    const average = page.getByText(labels.studyCycleAverage, { exact: false });
    await expect(average).toContainText("1,5 " + labels.scoreUnit);
    await expect(region.getByRole("row", { name: /^1 · A/ })).toContainText(`2 ${labels.scoreUnit}`);
    const filter = page.getByRole("combobox", { name: labels.studyCycleFilter });
    await filter.selectOption("checkIns");
    await expect(average).toContainText(labels.notEstimable);
    await expect(region.getByRole("row", { name: /^1 · A/ })).toContainText(`1 ${labels.studyCycleExcludedDays}`);
    await filter.selectOption("journal");
    await expect(region.getByRole("row", { name: /^2 · A/ })).toContainText(labels.notEstimable);
    await expect(page.getByText(labels.studyComparableCycles.replace("{available}", "0").replace("{planned}", "2"))).toBeVisible();

    await page.getByRole("button", { name: labels.settings, exact: true }).click();
    const share = page.getByRole("region", { name: labels.shareAnalysis });
    await share.getByText(labels.selectReport, { exact: true }).click();
    await share.getByLabel(labels.analysis, { exact: true }).selectOption("analyze_experiment");
    await share.getByLabel(labels.selectExperiment).selectOption(id);
    await share.getByRole("button", { name: labels.calculatePreview }).click();
    const preview = share.getByLabel(labels.reportPreview);
    await expect(preview).toBeVisible();
    const { result } = JSON.parse(await preview.innerText());
    expect(result).not.toHaveProperty("cycleComparison");
    expect(result).not.toHaveProperty("journalSensitivity");
  } finally {
    expect((await page.request.delete(`/api/v1/experiments/${id}`, { headers })).ok()).toBe(true);
  }
});

test("the owner sees confirmed, conflicting and missing headache days in the experiment timeline", async ({
  page,
}) => {
  const headers = { "X-Life-Request": "1" };
  for (const [day, type] of [
    ["01", "headache"],
    ["02", "journal.headache_free"],
    ["03", "headache"],
    ["03", "journal.headache_free"],
  ]) {
    const date = "2008-05-" + day;
    const observedAt = date + "T12:00:00Z";
    const response = await page.request.post("/api/v1/entries", {
      headers,
      data: {
        id: randomUUID(),
        type,
        typeVersion: 1,
        observedAt,
        recordedAt: observedAt,
        zone: "Europe/Amsterdam",
        values:
          type === "headache" ? { severity: journal.Mild } : { day: date },
      },
    });
    expect(response.ok()).toBe(true);
  }
  const vacation = await page.request.post("/api/v1/entries", {
    headers,
    data: {
      id: randomUUID(),
      type: "journal.vacation",
      typeVersion: 1,
      observedAt: "2008-05-03T09:00:00Z",
      recordedAt: "2008-05-04T12:00:00Z",
      zone: "Europe/Amsterdam",
      values: { last_day: "2008-05-04" },
    },
  });
  expect(vacation.ok()).toBe(true);
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page.getByRole("button", { name: labels.newExperiment }).click();
  await page.getByLabel(labels.hypothesis).fill("Fixture diary comparison");
  const outcome = page.getByLabel(labels.primaryOutcome);
  await outcome.selectOption("energy");
  await expect(page.getByText(labels.studyRatingMethod)).toBeVisible();
  await outcome.selectOption("headache-days");
  await page.getByLabel(labels.exposureRule).fill("Regular meals");
  await page.getByLabel(labels.measurementSchedule).fill("Evening check-in");
  await page.getByLabel(labels.baselineStart).fill("2008-05-01");
  await page.getByLabel(labels.interventionStart).fill("2008-05-03");
  await page.getByLabel(labels.endFirstCycle).fill("2008-05-04");
  await page.getByRole("button", { name: labels.saveExperiment }).click();
  await expect(
    page.getByRole("heading", { name: "Fixture diary comparison" }),
  ).toBeVisible();
  await expect(page.getByText("50 %", { exact: true })).toBeVisible();
  await expect(
    page.getByText(labels.journalSensitivityDifference, { exact: false }),
  ).toContainText(labels.notEstimable);
  await expect(
    page.getByText(labels.journalSensitivityCounts, { exact: false }),
  ).toContainText("2/2");
  const studyId = await page.getByLabel(labels.selectExperiment).inputValue();
  await page.getByText(labels.studyTimeline, { exact: true }).click();
  for (const [day, expected] of [
    ["01 · A", labels.headache],
    ["02 · A", labels.studyHeadacheAbsent],
    ["03 · B", labels.studyHeadacheConflict],
    ["04 · B", "—"],
  ]) {
    await expect(page.getByText("2008-05-" + day).locator("..")).toContainText(
      expected,
    );
  }
  await expect(
    page.getByText(labels.studyJournalVacation, { exact: false }),
  ).toHaveCount(2);
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  const share = page.getByRole("region", { name: labels.shareAnalysis });
  await share.getByText(labels.selectReport, { exact: true }).click();
  await share
    .getByLabel(labels.analysis, { exact: true })
    .selectOption("analyze_experiment");
  await share.getByLabel(labels.selectExperiment).selectOption(studyId);
  await share.getByRole("button", { name: labels.calculatePreview }).click();
  const preview = share.getByLabel(labels.reportPreview);
  await expect(preview).toBeVisible();
  const { result } = JSON.parse(await preview.innerText());
  expect(result).toMatchObject({
    outcome: "headache-days",
    unit: "%",
    differenceUnit: "percentage-points",
  });
  expect(result).not.toHaveProperty("points");
  expect(result).not.toHaveProperty("definition");
  expect(result).not.toHaveProperty("journalSensitivity");
  const approved = JSON.parse(await preview.innerText());
  const malformed = structuredClone(approved);
  malformed.result.sensitivity.notes = ["Fixture private note"];
  const refused = await page.request.post("/api/v1/shares", { headers, data: { tool: approved.tool, result: malformed } });
  expect(refused.status()).toBe(400);
  await share.getByRole("button", { name: labels.grantOnce }).click();
  const code = share.getByLabel(labels.mcpCode);
  await expect(code).toBeVisible();
  const released = await page.request.post("/api/v1/shares/redeem", { headers, data: { tool: approved.tool, grant: await code.inputValue() } });
  expect(released.ok()).toBe(true);
  expect(await released.json()).toEqual(approved);
});
