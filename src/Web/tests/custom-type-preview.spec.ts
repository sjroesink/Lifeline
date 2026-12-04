import { randomUUID } from "node:crypto";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("a revised custom type previews actual fields and an offline shortcut never relabels an old quantity", async ({ page, context }) => {
  const key = "custom_" + randomUUID().replaceAll("-", "");
  const name = "Fixture amount";
  const fav = "Fixture portion";
  const created = await page.request.post("/api/v1/entry-types", {
    headers: { "X-Life-Request": "1" },
    data: { key, label: name, version: 1, fields: [
      { key: "weight", label: "Weight", kind: "number", min: 0, required: true, unit: "kg" },
      { key: "item", label: "Item", kind: "text", required: true },
      { key: "batch", label: "Batch", kind: "text" },
    ] },
  });
  expect(created.ok()).toBe(true);
  await page.goto("/");
  await page.getByRole("button", { name: labels.addEntry }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel(labels.entryType).selectOption(key);
  await dialog.getByLabel("Weight (kg)").fill("2");
  await dialog.getByLabel("Item", { exact: true }).fill("Rice");
  await dialog.getByLabel("Batch", { exact: false }).fill("Original");
  await dialog.getByText(labels.saveAsFavorite, { exact: true }).click();
  await dialog.getByLabel(labels.shortcutName).fill(fav);
  await dialog.getByRole("button", { name: labels.saveFavorite }).click();
  const firstWrite = page.waitForResponse((response) =>
    response.url().endsWith("/api/v1/entries") && response.request().method() === "POST");
  await dialog.getByRole("button", { name: labels.save, exact: true }).click();
  expect((await firstWrite).ok()).toBe(true);

  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  await page.getByText(labels.editType, { exact: true }).click();
  const editor = page.getByRole("heading", { name: labels.customEntryTypes }).locator("..");
  await editor.getByRole("combobox", { name: labels.typeLabel, exact: true }).selectOption(key);
  await editor.getByLabel(labels.fieldUnit).fill("g");
  await editor.getByRole("spinbutton", { name: new RegExp(labels.fieldDefault) }).fill("75");
  await editor.locator("fieldset").last().getByRole("button", { name: labels.removeTypeField }).click();
  await editor.getByRole("button", { name: labels.previewEntryType }).click();
  await expect(dialog.getByLabel("Weight (g)")).toHaveValue("75");
  await dialog.getByLabel("Weight (g)").fill("900");
  await expect(dialog.getByLabel("Item", { exact: true })).toBeVisible();
  await expect(dialog.getByLabel(/Batch/)).toHaveCount(0);
  await dialog.getByRole("button", { name: labels.backToTypeEditor }).click();
  const updated = page.waitForResponse((response) =>
    response.url().endsWith("/api/v1/entry-types") && response.request().method() === "POST");
  await editor.getByRole("button", { name: labels.saveType }).click();
  expect((await updated).ok()).toBe(true);
  await expect(editor.getByRole("combobox", { name: labels.typeLabel, exact: true })).toHaveValue("");
  await page.getByRole("button", { name: labels.today, exact: true }).click();
  await context.setOffline(true);
  await page.getByRole("button", { name: fav }).click();
  await expect(dialog.getByText(labels.reviewRepeatedType)).toBeVisible();
  await expect(dialog.getByLabel("Weight (g)")).toHaveValue("");
  await expect(dialog.getByRole("textbox", { name: "Item", exact: true })).toHaveValue("Rice");
  await dialog.getByLabel("Weight (g)").fill("300");
  await dialog.getByText(labels.saveAsFavorite, { exact: true }).click();
  await expect(dialog.getByLabel(labels.shortcutName)).toHaveValue(fav);
  await dialog.getByRole("button", { name: labels.saveFavorite }).click();
  await dialog.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(dialog).toHaveCount(0);
  await page.getByRole("button", { name: fav }).click();
  await expect(dialog).toHaveCount(0);
  await context.setOffline(false);
  const day = await page.evaluate(() => new Intl.DateTimeFormat("sv-SE", { timeZone: "Europe/Amsterdam" }).format(new Date()));
  await expect.poll(async () => {
    const records = await (await page.request.get("/api/v1/entries?day=" + day)).json();
    return records.filter((row: { type: string }) => row.type === key)
      .map((row: { typeVersion: number; values: Record<string, unknown> }) => [row.typeVersion, row.values])
      .sort((a: [number, unknown], b: [number, unknown]) => a[0] - b[0]);
  }).toEqual([
    [1, { weight: 2, item: "Rice", batch: "Original" }],
    [2, { weight: 300, item: "Rice" }], [2, { weight: 300, item: "Rice" }],
  ]);
});

test("custom field defaults prefill new offline entries and a correction preserves a cleared field", async ({ page, context }) => {
  const key = "custom_" + randomUUID().replaceAll("-", "");
  const definition = {
    key, label: "Fixture defaults", version: 1, fields: [
      { key: "quantity", kind: "number", label: "Quantity", min: 0, max: 10, defaultValue: 0 },
      { key: "shared", kind: "bool", label: "Shared", defaultValue: false },
      { key: "portion", kind: "choice", label: "Portion", options: ["Klein", "Groot"], defaultValue: "Klein" },
    ],
  };
  const headers = { "X-Life-Request": "1" };
  const create = (data: unknown) => page.request.post("/api/v1/entry-types", { headers, data });
  for (const [field, invalid] of [[0, 11], [1, "false"], [2, "Medium"]] as const) {
    const fields = definition.fields.map((f, index) => index === field ? { ...f, defaultValue: invalid } : f);
    expect((await create({ ...definition, fields })).status()).toBe(400);
  }
  expect((await create(definition)).ok()).toBe(true);
  await page.goto("/");
  await page.getByRole("button", { name: labels.addEntry }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel(labels.entryType).selectOption(key);
  await context.setOffline(true);
  await expect(dialog.getByRole("spinbutton", { name: /Quantity/ })).toHaveValue("0");
  await expect(dialog.getByRole("combobox", { name: /Shared/ })).toHaveValue("false");
  await expect(dialog.getByRole("combobox", { name: /Portion/ })).toHaveValue("Klein");
  await dialog.getByRole("spinbutton", { name: /Quantity/ }).fill("");
  await dialog.getByRole("combobox", { name: /Portion/ }).selectOption("Groot");
  await dialog.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(dialog).toHaveCount(0);
  await context.setOffline(false);
  const day = await page.evaluate(() => new Intl.DateTimeFormat("sv-SE", { timeZone: "Europe/Amsterdam" }).format(new Date()));
  await expect.poll(async () => {
    const rows = await (await page.request.get("/api/v1/entries?day=" + day)).json();
    return rows.filter((row: { type: string }) => row.type === key).map((row: { values: unknown }) => row.values);
  }).toEqual([{ shared: false, portion: "Groot" }]);
  await page.getByRole("button", { name: /Fixture defaults.*Groot/ }).click();
  await expect(dialog.getByRole("spinbutton", { name: /Quantity/ })).toHaveValue("");
  await expect(dialog.getByRole("combobox", { name: /Portion/ })).toHaveValue("Groot");
});
