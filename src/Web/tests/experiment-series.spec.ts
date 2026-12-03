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
      page.getByText("Garmin FIT · heart.sample · bpm · fit-v1", {
        exact: false,
      }),
    ).toBeVisible();
    await page.getByText(labels.studyTimeline, { exact: true }).click();
    await expect(page.getByText("2012-10-28 · A").locator("..")).toContainText(
      "65 bpm",
    );
    await expect(page.getByText("2012-10-29 · B").locator("..")).toContainText(
      "—",
    );
  } finally {
    expect(
      (
        await page.request.delete("/api/v1/experiments/" + id, { headers })
      ).ok(),
    ).toBe(true);
  }
});
