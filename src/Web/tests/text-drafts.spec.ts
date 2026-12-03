import { randomUUID } from "node:crypto";
import { expect, test } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

test.use({ serviceWorkers: "block" });

test("the owner corrects a draft category without losing edits or saving the model's discarded values", async ({
  page,
}) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  const login = await page.request.post("/api/v1/login", {
    headers: { "X-Life-Request": "1" },
    data: { password },
  });
  expect(login.ok()).toBe(true);
  const id = randomUUID();
  const fragment = "Om 10:15 dronk ik een glas water.";
  await page.route("**/api/v1/ai/providers", (route) =>
    route.fulfill({ json: { local: true } }),
  );
  await page.route("**/api/v1/ai/drafts/preview", (route) =>
    route.fulfill({
      json: {
        provider: "local",
        model: "fixture",
        payload: fragment,
        approval: "fixture",
      },
    }),
  );
  await page.route("**/api/v1/ai/drafts", (route) =>
    route.fulfill({
      json: [
        {
          id,
          type: "coffee",
          typeVersion: 1,
          fragment,
          values: { cups: 1 },
          observedAt: "2016-04-04T10:15:00+02:00",
        },
      ],
    }),
  );
  await page.goto("/");
  await page.getByRole("button", { name: labels.captureFromText }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel(labels.journalText).fill(fragment);
  await dialog.getByRole("button", { name: labels.reviewRequest }).click();
  await dialog.getByRole("button", { name: labels.sendRequest }).click();
  const category = dialog.getByLabel(labels.entryType);
  await expect(category).toHaveValue("coffee");
  await expect(
    category.locator('option[value="journal.headache_free"]'),
  ).toHaveCount(0);
  const amount = dialog.getByRole("spinbutton");
  await amount.fill("2");
  await category.selectOption("water");
  await expect(amount).toHaveValue("");
  await amount.fill("250");
  await category.selectOption("coffee");
  await expect(amount).toHaveValue("2");
  await category.selectOption("water");
  await expect(amount).toHaveValue("250");
  await expect(dialog.getByText(fragment, { exact: true })).toBeVisible();
  const save = page.waitForResponse(
    (response) =>
      response.url().endsWith("/api/v1/ai/drafts/confirm") &&
      response.request().method() === "POST",
  );
  await dialog
    .getByRole("button", { name: new RegExp(labels.confirm + " 1 ") })
    .click();
  expect((await save).ok()).toBe(true);
  const daily = await page.request.get("/api/v1/entries?day=2016-04-04");
  expect(daily.ok()).toBe(true);
  const entry = (
    (await daily.json()) as { id: string; observedAt: string; values: object }[]
  ).find((entry) => entry.id === id);
  expect(entry).toMatchObject({
    type: "water",
    typeVersion: 1,
    inputMethod: "ai-confirmed",
  });
  expect(entry?.values).toEqual({ ml: 250 });
  expect(new Date(entry!.observedAt).toISOString()).toBe(
    "2016-04-04T08:15:00.000Z",
  );
});
