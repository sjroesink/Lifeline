import { randomUUID } from "node:crypto";
import type { Page } from "@playwright/test";
import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

async function openOfflineMeal(page: Page, name: string) {
  await page.goto("/");
  await expect(
    page.getByRole("heading", { name: labels.today, exact: true }),
  ).toBeVisible();
  await expect
    .poll(() =>
      page.evaluate(
        () =>
          !!navigator.serviceWorker.controller &&
          !!localStorage.getItem("daglicht.types"),
      ),
    )
    .toBe(true);
  const types = await (await page.request.get("/api/v1/entry-types")).json();
  const fields = types.find(
    (type: { key: string }) => type.key === "meal",
  ).fields;
  const field = (key: string) =>
    fields.find((value: { key: string }) => value.key === key);
  await page.context().setOffline(true);
  await page.getByRole("button", { name: labels.addEntry }).click();
  const form = page.getByRole("dialog");
  await form.getByLabel(labels.entryType).selectOption("meal");
  await form.getByLabel(field("name").label, { exact: true }).fill(name);
  await form
    .getByRole("combobox", { name: field("moment").label, exact: true })
    .selectOption(field("moment").options[0]);
  await form.getByRole("button", { name: labels.addIngredient }).click();
  return form;
}

test("an offline food lookup preserves the ingredient and exports its nutrient snapshot", async ({
  page,
  context,
}) => {
  const name = "Reference meal " + randomUUID();
  const form = await openOfflineMeal(page, name);
  await form.getByLabel(labels.ingredient, { exact: true }).fill("My banana");
  await form.getByLabel(labels.grams, { exact: true }).fill("200");
  await form.getByText(labels.findFoodReference, { exact: true }).click();
  await form.getByLabel(labels.foodSearch).fill("banaan rauw");
  await form.getByRole("button", { name: "Bananas, raw", exact: true }).click();
  await expect(
    form.getByRole("cell", { name: "178", exact: true }),
  ).toBeVisible();
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await context.setOffline(false);
  const exported = async () => {
    const result = await (await page.request.get("/api/v1/export")).json();
    return result.entries.find(
      (row: { values_json: { name?: string } }) =>
        row.values_json.name === name,
    )?.values_json.ingredients[0];
  };
  await expect.poll(exported).toMatchObject({
    name: "My banana",
    grams: 200,
    kcal: 89,
    protein: 1.09,
    carbs: 22.84,
    fat: 0.33,
    nutritionOrigin: "reference",
    reference: "USDA SR Legacy 2018-04 · FDC 173944 · Bananas, raw",
  });
  await page.reload();
  await page.getByRole("button", { name: new RegExp(name) }).click();
  await form.getByText(labels.nutritionPer100g, { exact: true }).click();
  await form.getByLabel(labels.energyKcal, { exact: true }).fill("90");
  await expect(form.getByLabel(labels.nutritionOrigin)).toHaveValue(
    "estimated",
  );
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect.poll(exported).toEqual({
    name: "My banana",
    grams: 200,
    kcal: 90,
    protein: 1.09,
    carbs: 22.84,
    fat: 0.33,
    nutritionOrigin: "estimated",
  });
});

test("a household portion converts fractional source units offline and detaches after weighing", async ({
  page,
  context,
}) => {
  const name = "Portion meal " + randomUUID();
  const form = await openOfflineMeal(page, name);
  await form.getByText(labels.findFoodReference, { exact: true }).click();
  await form.getByLabel(labels.foodSearch).fill("arugula");
  await form.getByRole("button", { name: "Arugula, raw", exact: true }).click();
  await form
    .getByRole("combobox", { name: labels.householdMeasure })
    .selectOption("84771");
  const quantity = form.getByLabel(labels.quantityConsumed, { exact: false });
  await expect(quantity).toHaveValue("0.5");
  expect(
    await form.evaluate((dialog) => dialog.scrollWidth <= dialog.clientWidth),
  ).toBe(true);
  await quantity.fill("0");
  await expect(
    form.getByRole("button", { name: labels.applyWeightEstimate }),
  ).toBeDisabled();
  await quantity.fill("0.75");
  await form
    .getByRole("button", { name: labels.applyWeightEstimate + " (15 g)" })
    .click();
  await expect(form.getByLabel(labels.grams, { exact: true })).toHaveValue(
    "15",
  );
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(
    page.getByRole("button", { name: labels.oneOnDevice }),
  ).toBeVisible();
  await page.reload();
  await page.getByRole("button", { name: new RegExp(name) }).click();
  await expect(
    form.getByText(/USDA SR Legacy 2018-04 · FDC 169387/),
  ).toBeVisible();
  await context.setOffline(false);
  const exported = async () => {
    const data = await (await page.request.get("/api/v1/export")).json();
    return data.entries.find(
      (row: { values_json: { name?: string } }) =>
        row.values_json.name === name,
    )?.values_json.ingredients[0];
  };
  await expect.poll(exported).toMatchObject({
    grams: 15,
    portionOrigin: "estimated",
    portionReference: {
      source: "USDA SR Legacy 2018-04",
      foodId: 169387,
      portionId: 84771,
      description: "cup",
      referenceAmount: 0.5,
      referenceGrams: 10,
      quantity: 0.75,
    },
  });
  await form.getByLabel(labels.grams, { exact: true }).fill("17");
  await form
    .getByRole("combobox", { name: labels.portionOrigin })
    .selectOption("measured");
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect.poll(exported).toMatchObject({
    grams: 17,
    portionOrigin: "measured",
    nutritionOrigin: "reference",
  });
  expect(await exported()).not.toHaveProperty("portionReference");
});
