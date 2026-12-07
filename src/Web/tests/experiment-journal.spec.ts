import { randomUUID } from "node:crypto";
import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test("the owner prespecifies a custom journal field and shares only the reviewed experiment summary", async ({ page }) => {
  const headers = { "X-Life-Request": "1" };
  const type = "fixture_study_" + randomUUID().slice(0, 8);
  const version = 1;
  const field = "distance";
  const label = "Fixture walking distance";
  const first = Date.parse("2018-03-23T12:00:00Z");
  const time = (offset: number) => new Date(first + offset * 86_400_000).toISOString();
  const day = (offset: number) => time(offset).slice(0, 10);
  const definition = { key: type, label, version, fields: [{ key: field, kind: "number", label, unit: "km" }] };
  expect((await page.request.post("/api/v1/entry-types", { headers, data: definition })).ok()).toBe(true);
  const records = await Promise.all(Array.from({ length: 10 }, (_, offset) =>
    page.request.post("/api/v1/entries", { headers, data: {
      id: randomUUID(), type, typeVersion: version, observedAt: time(offset), recordedAt: time(offset),
      zone: "Europe/Amsterdam", values: { [field]: offset < 5 ? 2 : 5 },
    } }),
  ));
  for (const response of records) expect(response.ok()).toBe(true);

  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("button", { name: labels.newExperiment }).click();
  await page.getByLabel(labels.hypothesis).fill("Fixture walking experiment");
  await page.getByLabel(labels.primaryOutcome).selectOption("journal");
  await page.getByLabel(labels.studyJournalField).selectOption(JSON.stringify(["journal", type, version, field, "sum"]));
  await page.getByRole("button", { name: labels.studyAddSecondary }).click();
  await page.getByLabel(labels.studySecondaryOutcome.replace("{number}", "1")).selectOption("journal");
  await page.getByLabel(labels.studySecondaryJournalField.replace("{number}", "1"))
    .selectOption(JSON.stringify(["journal", type, version, field, "median"]));
  await page.getByLabel(labels.exposureRule).fill("Longer walk");
  await page.getByLabel(labels.measurementSchedule).fill("After each walk");
  await page.getByLabel(labels.baselineStart).fill(day(0));
  await page.getByLabel(labels.interventionStart).fill(day(5));
  await page.getByLabel(labels.endFirstCycle).fill(day(9));
  const saved = page.waitForResponse(response => response.url().endsWith("/api/v1/experiments") && response.request().method() === "POST");
  await page.getByRole("button", { name: labels.saveExperiment }).click();
  const { id } = await (await saved).json();
  expect(id).toBeTruthy();
  try {
    await expect(page.getByRole("heading", { name: "Fixture walking experiment" })).toBeVisible();
    await expect(page.getByText(labels.phaseDifference + " · 3 km", { exact: true })).toBeVisible();
    await expect(page.getByText(labels.correlationJournalMethod, { exact: true })).toBeVisible();
    const secondary = page.waitForResponse(response => response.url().includes(`/experiments/${id}/report?`) && response.url().endsWith("secondary=1"));
    await page.getByLabel(labels.studyReportOutcome).selectOption("1");
    expect(await (await secondary).json()).toMatchObject({ outcomeIndex: 1, method: "phase-journal-field-day-median-block7-v1" });

    expect((await page.request.post("/api/v1/entry-types", { headers, data: { ...definition, version: 2 } })).ok()).toBe(true);
    await page.goto("/");
    await page.getByRole("button", { name: labels.insights, exact: true }).click();
    await page.getByLabel(labels.selectExperiment).selectOption(id);
    await page.getByRole("button", { name: labels.reviseProtocol }).click();
    await expect(page.getByLabel(labels.studyJournalField)).toHaveValue(JSON.stringify(["journal", type, version, field, "sum"]));
    await page.getByRole("button", { name: labels.close, exact: true }).click();

    await page.getByRole("button", { name: labels.settings, exact: true }).click();
    const share = page.getByRole("region", { name: labels.shareAnalysis });
    await share.getByText(labels.selectReport, { exact: true }).click();
    await share.getByLabel(labels.analysis, { exact: true }).selectOption("analyze_experiment");
    await share.getByLabel(labels.selectExperiment).selectOption(id);
    await share.getByRole("button", { name: labels.calculatePreview }).click();
    const preview = share.getByLabel(labels.reportPreview);
    await expect(preview).toBeVisible();
    const report = JSON.parse(await preview.innerText());
    expect(report.result).toMatchObject({ outcome: "journal", method: "phase-journal-field-day-total-block7-v1", difference: 3, unit: "km" });
    expect(JSON.stringify(report)).not.toContain(type);
    expect(report.result).not.toHaveProperty("points");
    await share.getByRole("button", { name: labels.grantOnce }).click();
    const grant = share.getByLabel(labels.mcpCode);
    await expect(grant).toBeVisible();
    const redeemed = await page.request.post("/api/v1/shares/redeem", { headers, data: { tool: "analyze_experiment", grant: await grant.inputValue() } });
    expect(await redeemed.json()).toEqual(report);
  } finally {
    expect((await page.request.delete(`/api/v1/experiments/${id}`, { headers })).ok()).toBe(true);
  }
});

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
