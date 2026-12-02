import { randomUUID } from "node:crypto";
import { expect, test } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test("the owner explores an ingredient and sees why a longer lookback loses its pair", async ({
  page,
}) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  const headers = { "X-Life-Request": "1" };
  expect(
    (
      await page.request.post("/api/v1/login", { headers, data: { password } })
    ).ok(),
  ).toBe(true);
  const ago = (days: number) =>
    new Date(Date.now() - days * 86400000).toISOString().slice(0, 10);
  const onset = ago(2),
    control = ago(9);
  async function add(type: string, day: string, hour: string, values: object) {
    const observedAt = day + "T" + hour + ":00Z";
    const response = await page.request.post("/api/v1/entries", {
      headers,
      data: {
        id: randomUUID(),
        type,
        typeVersion: 1,
        observedAt,
        recordedAt: observedAt,
        zone: "Europe/Amsterdam",
        values,
      },
    });
    expect(response.ok()).toBe(true);
  }
  await add("headache", onset, "14:00", { severity: journal.Mild });
  await add("journal.headache_free", control, "21:00", { day: control });
  for (const day of [control, onset])
    await add("journal.food_complete", day, "21:00", { day });
  await add("meal", onset, "12:00", {
    name: "Fixture meal",
    moment: journal.Lunch,
    ingredients: [{ name: "Oats" }, { name: "Milk" }],
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page.getByRole("button", { name: labels.foodHeadacheQuestion }).click();
  await page
    .getByRole("combobox", { name: labels.ingredient, exact: true })
    .selectOption("Oats");
  await expect(page.getByText(labels.needFivePairs)).toBeVisible();
  await expect(page.getByText(labels.headachePairs + " 1 / 1")).toBeVisible();
  await page
    .getByRole("combobox", { name: labels.foodLookback })
    .selectOption("24");
  await expect(page.getByText(labels.headachePairs + " 0 / 1")).toBeVisible();
  await page.getByText(labels.foodCoverage).click();
  await expect(
    page.getByText(labels.missingFoodDiary).locator("..").locator("dd"),
  ).toHaveText("1");
});
