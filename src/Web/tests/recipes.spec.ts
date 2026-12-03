import { randomUUID } from "node:crypto";
import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test("a prepared recipe and its consumed portion survive offline reload and keep separate ingredient snapshots", async ({
  page,
  context,
}) => {
  const name = "Oat recipe " + randomUUID();
  await page.goto("/");
  await expect
    .poll(() =>
      page.evaluate(
        () =>
          !!navigator.serviceWorker.controller &&
          !!localStorage.getItem("daglicht.types"),
      ),
    )
    .toBe(true);
  await context.setOffline(true);
  await page.getByRole("button", { name: labels.myRecipes }).click();
  const form = page.getByRole("dialog");
  await form.getByRole("button", { name: labels.prepareRecipe }).click();
  await form.getByLabel(journal["Recipe name"], { exact: true }).fill(name);
  await form.getByLabel(journal["Batch servings"], { exact: true }).fill("4");
  await form.getByRole("button", { name: labels.addIngredient }).click();
  await form.getByLabel(labels.ingredient, { exact: true }).fill("Oats");
  await form.getByLabel(labels.grams, { exact: true }).fill("160");
  await form
    .getByRole("combobox", { name: labels.portionOrigin })
    .selectOption("measured");
  await form.getByRole("button", { name: labels.addIngredient }).click();
  await form
    .getByLabel(labels.ingredient, { exact: true })
    .nth(1)
    .fill("Cinnamon");
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(page.getByRole("button", {name: labels.oneOnDevice})).toBeVisible();
  await page.reload();
  await page.getByRole("button", { name: labels.serveRecipe }).click();
  await form.getByLabel(labels.servingsEaten).fill("5");
  await expect(
    form.getByRole("button", { name: labels.openPortionMeal }),
  ).toBeDisabled();
  await form.getByLabel(labels.servingsEaten).fill("1.5");
  await form.getByRole("button", { name: labels.openPortionMeal }).click();
  await expect(
    form.getByLabel(labels.grams, { exact: true }).first(),
  ).toHaveValue("60");
  await expect(
    form.getByLabel(labels.grams, { exact: true }).nth(1),
  ).toHaveValue("");
  await form
    .getByRole("combobox", { name: journal.Kind, exact: true })
    .selectOption(journal.Lunch);
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await context.setOffline(false);
  const rows = async () =>
    (await (await page.request.get("/api/v1/export")).json()).entries.filter(
      (e: { values_json: { name?: string } }) => e.values_json.name === name,
    );
  await expect.poll(async () => (await rows()).length).toBe(2);
  const batch = (await rows()).find(
    (e: { type: string }) => e.type === "journal.recipe",
  );
  const meal = async () =>
    (await rows()).find((e: { type: string }) => e.type === "meal").values_json;
  expect(batch.values_json.ingredients[0]).toMatchObject({
    name: "Oats",
    grams: 160,
    portionOrigin: "measured",
  });
  expect(await meal()).toMatchObject({
    recipe: {
      entryId: batch.id,
      batchServings: 4,
      servings: 1.5,
      ingredients: batch.values_json.ingredients,
    },
    ingredients: [
      { name: "Oats", grams: 60, portionOrigin: "estimated" },
      { name: "Cinnamon" },
    ],
  });
  await page.reload();
  await page.getByRole("button", { name: labels.myRecipes }).click();
  await form.getByLabel(labels.findRecipeByName).fill(name);
  await form.getByRole("button", { name: labels.searchRecipes }).click();
  await form.getByRole("button", { name: new RegExp(name) }).click();
  await expect(form.getByLabel(labels.servingsEaten)).toHaveValue("1");
  await form.getByRole("button", { name: labels.close }).click();
  await page
    .getByRole("button", {
      name: new RegExp(journal["Recipe prepared"] + ".*" + name),
    })
    .click();
  await form.getByLabel(labels.grams, { exact: true }).first().fill("240");
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect
    .poll(
      async () =>
        (await rows()).find(
          (e: { type: string }) => e.type === "journal.recipe",
        ).values_json.ingredients[0].grams,
    )
    .toBe(240);
  await page
    .getByRole("button", {
      name: new RegExp(journal["Meal or snack"] + ".*" + name),
    })
    .click();
  await form.getByText(new RegExp(labels.recipePortion)).click();
  await form.getByLabel(labels.servingsEaten).fill("1");
  await form
    .getByRole("button", { name: labels.replacePortion, exact: true })
    .click();
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect
    .poll(meal)
    .toMatchObject({
      recipe: { servings: 1, ingredients: batch.values_json.ingredients },
      ingredients: [{ name: "Oats", grams: 40 }, { name: "Cinnamon" }],
    });
});
