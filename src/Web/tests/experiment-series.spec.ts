import { randomUUID } from "node:crypto";
import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("a planned experiment uses the selected series after the owner reopens its protocol", async ({
  page,
}) => {
  // Synthetic FIT MonitoringB file with two heart rates, 62 and 68 bpm, on 2012-10-28.
  const data = Buffer.from(
    "DiDnUiMAAAAuRklUjmdAAAAAAAEAAQAAIEAAADcAAv0EhhsBAgBA0u8qPgCo0+8qRO9F",
    "base64",
  );
  const headers = {
    "X-Life-Request": "1",
    "Content-Type": "application/octet-stream",
  };
  const preview = await page.request.post("/api/v1/garmin-files/preview", {
    data,
    headers,
  });
  expect(preview.ok()).toBe(true);
  const { digest } = await preview.json();
  expect(
    (
      await page.request.post("/api/v1/garmin-files/import", {
        data,
        headers: { ...headers, "If-Match": '"' + digest + '"' },
      })
    ).ok(),
  ).toBe(true);
  expect((await page.request.post("/api/v1/entries", {
    headers: { "X-Life-Request": "1" }, data: {
      id: randomUUID(), type: "energy", typeVersion: 1, observedAt: "2012-10-28T13:00:00Z",
      recordedAt: "2012-10-28T14:00:00Z", zone: "Europe/Amsterdam", values: { score: 3 },
    },
  })).ok()).toBe(true);
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page.getByRole("button", { name: labels.newExperiment }).click();
  await page
    .getByLabel(labels.hypothesis)
    .fill("Fixture heart rate experiment");
  await page
    .getByRole("combobox", { name: labels.primaryOutcome })
    .selectOption("series");
  const pick = page.getByRole("combobox", {
    name: labels.studyMeasurementSeries,
  });
  await pick.selectOption({
    label: "Garmin FIT · heart.sample · bpm · fit-v1",
  });
  await page.getByRole("button", { name: labels.studyAddSecondary }).click();
  await page.getByRole("combobox", { name: labels.studySecondaryOutcome.replace("{number}", "1") }).selectOption("energy");
  await page.getByLabel(labels.exposureRule).fill("Two routines");
  await page.getByLabel(labels.measurementSchedule).fill("Daily measurements");
  await page.getByLabel(labels.baselineStart).fill("2012-10-28");
  await page.getByLabel(labels.interventionStart).fill("2012-10-29");
  await page.getByLabel(labels.endFirstCycle).fill("2012-10-30");
  const saved = page.waitForResponse(
    (r) =>
      r.url().endsWith("/api/v1/experiments") &&
      r.request().method() === "POST",
  );
  await page.getByRole("button", { name: labels.saveExperiment }).click();
  const response = await saved;
  expect(response.ok()).toBe(true);
  const { id } = await response.json();
  try {
    await page.reload();
    await page
      .getByRole("button", { name: labels.insights, exact: true })
      .click();
    await page.getByLabel(labels.selectExperiment).selectOption(id);
    await expect(
      page.getByRole("heading", { name: "Fixture heart rate experiment" }),
    ).toBeVisible();
    await expect(
      page.getByRole("paragraph").filter({ hasText: "Garmin FIT · heart.sample · bpm · fit-v1" }),
    ).toBeVisible();
    await page.getByText(labels.studyTimeline, { exact: true }).click();
    await expect(page.getByText("2012-10-28 · A").locator("..")).toContainText(
      "65 bpm",
    );
    await expect(page.getByText("2012-10-29 · B").locator("..")).toContainText(
      "—",
    );
    const outcome = page.getByRole("combobox", { name: labels.studyReportOutcome });
    await outcome.selectOption("1");
    await page.getByText(labels.studyTimeline, { exact: true }).click();
    await expect(page.getByText("2012-10-28 · A").locator("..")).toContainText(`3 ${labels.scoreUnit}`);
    await outcome.selectOption("0");
    await page.getByText(labels.studyTimeline, { exact: true }).click();
    await expect(page.getByText("2012-10-28 · A").locator("..")).toContainText("65 bpm");

    await page.getByRole("button", { name: labels.settings, exact: true }).click();
    const share = page.getByRole("region", { name: labels.shareAnalysis });
    await share.getByText(labels.selectReport, { exact: true }).click();
    await share.getByLabel(labels.analysis, { exact: true }).selectOption("analyze_experiment");
    await share.getByLabel(labels.selectExperiment).selectOption(id);
    await share.getByRole("button", { name: labels.calculatePreview }).click();
    const preview = share.getByLabel(labels.reportPreview);
    await expect(preview).toBeVisible();
    const { result } = JSON.parse(await preview.innerText());
    expect(result).toMatchObject({ outcome: "series", unit: "bpm" });
    expect(result).not.toHaveProperty("secondaryOutcomes");
  } finally {
    expect(
      (
        await page.request.delete("/api/v1/experiments/" + id, { headers })
      ).ok(),
    ).toBe(true);
  }
});
