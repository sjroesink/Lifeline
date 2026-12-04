import { randomUUID } from "node:crypto";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test("the owner confirms one symptom-free day and compares meals for that named symptom", async ({ page }) => {
  const control = "2012-05-04", onset = "2012-05-11", symptom = "Fixture cramps";
  async function add(type: string, day: string, hour: string, values: object) {
    const observedAt = day + "T" + hour + ":00Z";
    const response = await page.request.post("/api/v1/entries", {
      headers: { "X-Life-Request": "1" },
      data: { id: randomUUID(), type, typeVersion: 1, observedAt, recordedAt: observedAt, zone: "Europe/Amsterdam", values },
    });
    expect(response.ok()).toBe(true);
  }
  await add("symptom", onset, "12:00", { name: symptom, severity: 3 });
  await add("meal", onset, "09:00", { name: "Fixture meal", moment: journal.Breakfast, ingredients: [{ name: "Oats" }, { name: "Unshared" }] });
  for (const day of [control, onset]) await add("journal.food_complete", day, "21:00", { day });
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(control);
  await page.getByRole("button", { name: labels.confirmSymptomFreeDay }).click();
  const dialog = page.getByRole("dialog");
  await expect(dialog.getByLabel(journal["Confirmed day"])).toHaveValue(control);
  await dialog.getByRole("textbox", { name: journal.Symptom, exact: true }).fill(symptom);
  const posted = page.waitForResponse(r => r.url().endsWith("/api/v1/entries") && r.request().method() === "POST");
  await dialog.getByRole("button", { name: labels.save, exact: true }).click();
  expect((await posted).ok()).toBe(true);
  const confirmation = page.getByRole("article").filter({ hasText: journal["Day without a named symptom"] });
  await confirmation.getByRole("button", { name: labels.repeat }).click();
  await expect(dialog.getByLabel(journal["Confirmed day"])).toHaveValue("");
  await expect(dialog.getByRole("textbox", { name: journal.Symptom, exact: true })).toHaveValue(symptom);
  await dialog.getByRole("button", { name: labels.close }).click();
  await page.getByLabel(labels.timelineDate).fill(onset);
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("button", { name: labels.foodSymptomQuestion }).click();
  await expect(page.locator("#food-symptom-names option")).toHaveAttribute("value", symptom);
  await page.getByLabel(labels.foodSymptomName).fill(symptom);
  await page.getByRole("button", { name: labels.compareSymptom }).click();
  await expect(page.getByText(labels.symptomPairs + " 1 / 1")).toBeVisible();
  await expect(page.getByRole("combobox", { name: labels.ingredient, exact: true })).toHaveValue("Oats");
  await expect(page.getByText(labels.needFivePairs)).toBeVisible();
  await page.getByText(labels.foodPairedCounts, { exact: true }).click();
  await expect(page.getByText(labels.foodOnlyAtOnset, { exact: true }).locator("..").locator("dd")).toHaveText("1");
  await page.getByText(labels.shareFoodIngredient, { exact: true }).click();
  const preview = async () => JSON.parse(await page.getByLabel(labels.reportPreview).innerText());
  const expected = {
    tool: "compare_periods", selection: "matched-food-windows", result: {
      method: "food-named-symptom-week-matched-v1", from: "2012-05-05", end: onset, zone: "Europe/Amsterdam",
      hours: 6, controlDaysEarlier: 7, ingredient: "Oats", onsetDays: 1, eligiblePairs: 1,
      onsetOnly: 1, controlOnly: 0, both: 0, neither: 0, differencePoints: null,
      exclusions: { conflicting: 0, missingControl: 0, clock: 0, missingDiary: 0, unknownMeals: 0 },
    },
  };
  await expect.poll(preview).toEqual(expected);
  const grant = page.getByLabel(labels.mcpCode);
  await page.getByRole("button", { name: labels.grantOnce }).click();
  const code = await grant.inputValue();
  await page.getByLabel(labels.shareFoodSymptomName).check();
  await expect(grant).toHaveCount(0);
  await expect.poll(preview).toEqual({ ...expected, result: { ...expected.result, symptom } });
  const redeem = (tool: string, token = code) => page.request.post("/api/v1/shares/redeem", {
    headers: { "X-Life-Request": "1" }, data: { tool, grant: token },
  });
  expect((await redeem("search_events")).status()).toBe(404);
  expect(await (await redeem("compare_periods")).json()).toEqual(expected);
  expect((await redeem("compare_periods")).status()).toBe(404);
  await page.getByRole("button", { name: labels.grantOnce }).click();
  const namedGrant = await grant.inputValue();
  expect(await (await redeem("compare_periods", namedGrant)).json()).toEqual({
    ...expected, result: { ...expected.result, symptom },
  });
  await page.getByLabel(labels.foodSymptomName).fill("Other");
  await expect(page.getByText(labels.symptomPairs + " 1 / 1")).toHaveCount(0);
  await page.getByRole("button", { name: labels.compareSymptom }).click();
  await expect(page.getByText(labels.symptomPairs + " 0 / 0")).toBeVisible();
});
