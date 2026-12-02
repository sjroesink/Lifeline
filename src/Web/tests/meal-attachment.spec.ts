import { test, expect } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

test.use({ actionTimeout: 8000 });

test("a meal photo survives offline reload, syncs once and can be removed separately", async ({
  page,
  context,
}) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  await page.goto("/");
  await page.getByLabel(labels.ownerPassword).fill(password);
  await page.getByRole("button", { name: labels.signIn, exact: true }).click();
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
  const fields = types.find((t: { key: string }) => t.key === "meal").fields;
  const moment = fields.find((f: { key: string }) => f.key === "moment");
  const name = "Offline meal " + crypto.randomUUID();
  const photo = await page.evaluate(() => {
    const canvas = document.createElement("canvas");
    canvas.width = 2;
    canvas.height = 2;
    const ctx = canvas.getContext("2d")!;
    ctx.fillStyle = "#113355";
    ctx.fillRect(0, 0, 2, 2);
    return canvas.toDataURL("image/png").split(",")[1];
  });
  await context.setOffline(true);
  await page.getByRole("button", { name: labels.addEntry }).click();
  const form = page.getByRole("dialog");
  await form.getByLabel(labels.entryType).selectOption("meal");
  await form
    .getByRole("textbox", {
      name: fields.find((f: { key: string }) => f.key === "name").label,
      exact: true,
    })
    .fill(name);
  await form
    .getByRole("combobox", { name: moment.label, exact: true })
    .selectOption(moment.options[0]);
  await form.getByLabel(labels.chooseMealPhoto).setInputFiles({
    name: "fixture.png",
    mimeType: "image/png",
    buffer: Buffer.from(photo, "base64"),
  });
  await expect(form.getByAltText(labels.savedMealImage)).toBeVisible();
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(
    page.getByRole("button", { name: labels.oneOnDevice }),
  ).toBeVisible();
  await page.reload();
  const row = page.getByRole("button", { name: new RegExp(name) });
  await row.click();
  const preview = form.getByAltText(labels.savedMealImage);
  await expect
    .poll(() =>
      preview.evaluate((img) => (img as HTMLImageElement).naturalWidth),
    )
    .toBe(2);
  await context.setOffline(false);
  await expect(page.locator("header.mast button")).toHaveText(labels.queue);
  // Keep the original local editor open while a separate tab reads the confirmed attachment.
  const viewer = await context.newPage();
  await viewer.goto("/");
  await viewer.getByRole("button", { name: new RegExp(name) }).click();
  const storedPreview = viewer.getByAltText(labels.savedMealImage);
  await expect
    .poll(() =>
      storedPreview.evaluate((img) => (img as HTMLImageElement).naturalWidth),
    )
    .toBe(2);
  const url = await storedPreview.getAttribute("src");
  expect(url).toMatch(/^\/api\/v1\/entries\/[\da-f-]+\/photo/);
  const saved = await page.request.get(url!);
  expect((await saved.body()).subarray(54, 60)).toEqual(
    Buffer.from([85, 51, 17, 85, 51, 17]),
  );
  await viewer.close();
  await form.getByRole("button", { name: labels.removeMealImage }).click();
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(form).toHaveCount(0);
  expect((await page.request.get(url!)).status()).toBe(404);
  await expect(row).toHaveCount(1);
});
