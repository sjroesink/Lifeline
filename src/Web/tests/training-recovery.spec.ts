import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner sees sleep coverage and can switch the recovery outcome to energy", async ({
  page,
}) => {
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page
    .getByRole("button", { name: labels.trainingRecoveryQuestion })
    .click();
  const difference = page.getByText(labels.trainingDifference, { exact: true }).locator("..").locator("dd");
  await expect(difference).toHaveText(labels.needFiveNights);
  await page.getByText(labels.trainingCoverage, { exact: true }).click();
  await expect(
    page.getByText(labels.missingWakeWindow).locator("..").locator("dd"),
  ).toHaveText("7");
  const reply = page.waitForResponse(
    (r) =>
      r.url().includes("/analyses/training-recovery?") &&
      new URL(r.url()).searchParams.get("metric") === "energy",
  );
  await page
    .getByRole("combobox", { name: labels.trainingOutcome })
    .selectOption("energy");
  expect(await (await reply).json()).toMatchObject({
    metric: "energy",
    trained: 0,
    without: 0,
    difference: null,
  });
  await expect(
    page
      .getByText(labels.afterTraining, { exact: true })
      .locator("..")
      .locator("dd"),
  ).toContainText("n=0");
});
