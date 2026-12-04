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
  await add("meal", onset, "09:00", { name: "Fixture meal", moment: journal.Breakfast, ingredients: [{ name: "Oats" }] });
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
  await page.getByLabel(labels.foodSymptomName).fill("Other");
  await expect(page.getByText(labels.symptomPairs + " 1 / 1")).toHaveCount(0);
  await page.getByRole("button", { name: labels.compareSymptom }).click();
  await expect(page.getByText(labels.symptomPairs + " 0 / 0")).toBeVisible();
});
