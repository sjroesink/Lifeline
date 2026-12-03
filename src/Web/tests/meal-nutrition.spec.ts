import { randomUUID } from "node:crypto";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test("the owner reviews protein coverage, opens the meal day and confirms the food journal", async ({
  page,
}) => {
  const day = "2018-11-18";
  const meal = await page.request.post("/api/v1/entries", {
    headers: { "X-Life-Request": "1" },
    data: {
      id: randomUUID(),
      type: "meal",
      typeVersion: 1,
      observedAt: day + "T11:00:00Z",
      recordedAt: day + "T18:00:00Z",
      zone: "Europe/Amsterdam",
      values: {
        name: "Fixture lunch",
        moment: journal.Lunch,
        ingredients: [
          { name: "Beans", grams: 125, protein: 8, portionOrigin: "estimated" },
        ],
      },
    },
  });
  expect(meal.ok()).toBe(true);
  await page.goto("/");
  async function report() {
    await page
      .getByRole("button", { name: labels.insights, exact: true })
      .click();
    await page
      .getByRole("searchbox", { name: labels.findQuestion })
      .fill("Hoeveel eiwit at ik 2018-11-09 t/m 2018-11-18?");
    await page
      .getByRole("button", { name: labels.mealNutritionQuestion })
      .click();
    await expect(
      page.getByRole("combobox", { name: labels.nutrient, exact: true }),
    ).toHaveValue("protein");
  }
  await report();
  const table = page.getByRole("table", { name: labels.mealNutritionByDay });
  const row = table
    .getByRole("row")
    .filter({ has: page.getByRole("button", { name: day }) });
  await expect(row.getByRole("cell").nth(0)).toHaveText(labels.unknown);
  await expect(row.getByRole("cell").nth(1)).toContainText("10 g");
  await expect(row).toContainText(labels.includesEstimate);
  await page.getByRole("button", { name: labels.olderMealDays }).click();
  await expect(table.getByRole("button", { name: "2018-11-09" })).toBeVisible();
  await page.getByRole("button", { name: labels.newerMealDays }).click();
  await row.getByRole("button", { name: day }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await page.getByRole("button", { name: labels.confirmFoodDay }).click();
  const form = page.getByRole("dialog");
  await expect(
    form.getByLabel(journal["Confirmed day"], { exact: true }),
  ).toHaveValue(day);
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect
    .poll(async () => {
      const data = await (
        await page.request.get(
          "/api/v1/analyses/meal-nutrition?end=" +
            day +
            "&days=1&nutrient=protein",
        )
      ).json();
      return data.completeDays;
    })
    .toBe(1);
  await report();
  await expect(row.getByRole("cell").nth(0)).toHaveText("10 g");
  await expect(
    page.getByRole("img", { name: labels.completeMealTrend }),
  ).toBeVisible();
  await page.getByText(labels.shareMealNutrition, { exact: true }).click();
  const preview = JSON.parse(
    await page.getByLabel(labels.reportPreview).innerText(),
  );
  expect(preview).toEqual({
    tool: "summarize_period",
    selection: "meal-nutrition",
    result: {
      method: "meal-nutrition-v1",
      nutrient: "protein",
      unit: "g",
      from: "2018-11-09",
      to: day,
      zone: "Europe/Amsterdam",
      dailyMean: 10,
      completeDays: 1,
      daysInPeriod: 10,
      completeDaysWithEstimates: 1,
    },
  });
  await page.getByRole("button", { name: labels.grantOnce }).click();
  const code = page.getByLabel(labels.mcpCode);
  await expect(code).toBeVisible();
  const payload = { tool: "summarize_period", grant: await code.inputValue() };
  const redeem = () =>
    page.request.post("/api/v1/shares/redeem", {
      headers: { "X-Life-Request": "1" },
      data: payload,
    });
  expect(await (await redeem()).json()).toEqual(preview);
  expect((await redeem()).status()).toBe(404);
  await page
    .getByRole("combobox", { name: labels.nutrient, exact: true })
    .selectOption("fat");
  await expect(row.getByRole("cell").nth(0)).toHaveText(labels.unknown);
  await expect(row.getByRole("cell").nth(1)).toHaveText(labels.unknown);
});
