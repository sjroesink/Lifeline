import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner reviews a source change before applying a sleep correction", async ({ page }) => {
  const day = "2019-10-27";
  const source = "00000000-0000-4000-8000-000000000022";
  await page.clock.setFixedTime(new Date(day + "T10:00:00Z"));
  let originalSeconds = 21600;
  let version = 0;
  await page.route("**/api/v1/days/" + day, (route) => route.fulfill({ json: {
    night: { day, hasNight: true, sourceId: source, hrv: 40, seconds: version ? 22050 : originalSeconds,
      score: version ? 0 : 80, durationCorrected: version > 0, scoreCorrected: version > 0 },
    sources: [{ id: source, label: "Fixture watch" }], environment: [], stages: {}, beforeSleep: [], coverage: [],
  } }));
  await page.route("**/api/v1/days/" + day + "/sources/" + source + "/sleep-correction", (route) => {
    if (route.request().method() === "GET") return route.fulfill({ json: {
      original: { seconds: originalSeconds, score: 80 },
      latest: version ? { version, seconds: 22050, score: 0, originalSeconds: 21660, originalScore: 80,
        recordedAt: day + "T09:00:00Z" } : null,
    } });
    const body = route.request().postDataJSON();
    expect(body).toEqual({ expectedRevision: 0, originalSeconds, originalScore: 80, seconds: 22050, score: 0 });
    if (originalSeconds === 21600) {
      originalSeconds = 21660;
      return route.fulfill({ status: 409, json: {} });
    }
    originalSeconds = 22200;
    version++;
    return route.fulfill({ status: 204 });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.viewNight }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByText(labels.sleepCorrection, { exact: true }).click();
  const duration = dialog.getByLabel(labels.correctedSleepDuration, { exact: true });
  const score = dialog.getByLabel(labels.correctedSleepScore, { exact: true });
  const save = dialog.getByRole("button", { name: labels.save, exact: true });
  await duration.fill("6:07:30");
  await score.fill("0");
  await save.click();
  await expect(dialog.getByText(labels.sleepCorrectionConflict)).toBeVisible();
  await expect(duration).toHaveValue("6:07:30");
  await expect(save).toBeDisabled();
  await dialog.getByRole("button", { name: labels.reloadSleepCorrection }).click();
  await expect(dialog.getByText(labels.importedSleepValues, { exact: false })).toContainText("6:01");
  await expect(duration).toHaveValue("");
  await duration.fill("6:07:30");
  await score.fill("0");
  await save.click();
  await expect(dialog.getByText(labels.ownerCorrected, { exact: true })).toHaveCount(2);
  await expect(dialog.getByText(labels.importedSleepValues, { exact: false })).toContainText("6:10");
  await expect(dialog.getByText(labels.sleepSourceAtCorrection, { exact: false })).toContainText("6:01");
  await expect(score).toHaveValue("0");
  await expect(save).toBeDisabled();
});
