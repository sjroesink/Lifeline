import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test.use({ serviceWorkers: "block" });

test("a relative day remains editable and a draft with no clock needs an explicit occurrence before confirmation", async ({ page }) => {
  const fragment = "Gisteren om half drie water gedronken.";
  const id = crypto.randomUUID();
  await page.route("**/api/v1/ai/providers", route => route.fulfill({ json: { local: true } }));
  await page.route("**/api/v1/ai/drafts/preview", route => route.fulfill({ json: {
    provider: "local", model: "fixture", payload: fragment, approval: "fixture",
  } }));
  await page.route("**/api/v1/ai/drafts", route => route.fulfill({ json: [{
    id, fragment, type: "water", typeVersion: 1, values: { ml: 200 }, observedAt: null,
    dayHint: { day: "1998-10-25", quote: "Gisteren" },
    clockHint: { quote: "om half drie", clocks: ["02:30", "14:30"] },
  }] }));
  await page.goto("/");
  await page.getByRole("button", { name: labels.captureFromText }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel(labels.journalText).fill(fragment);
  await dialog.getByRole("button", { name: labels.reviewRequest }).click();
  await dialog.getByRole("button", { name: labels.sendRequest }).click();
  const save = dialog.getByRole("button", { name: new RegExp(labels.confirm + " 1 ") });
  let confirmations = 0;
  page.on("request", r => { if (r.url().endsWith("/ai/drafts/confirm")) confirmations++; });
  const clock = dialog.locator('input[type="time"]');
  await expect(clock).toHaveValue("");
  await expect(dialog.getByText("Gisteren", { exact: true })).toBeVisible();
  await save.click();
  await expect(clock).toBeFocused();
  const early = dialog.getByRole("button", { name: "1998-10-25 · 02:30" });
  await expect(early).toHaveAttribute("aria-pressed", "false");
  await early.click();
  await expect(clock).toHaveValue("02:30");
  const occurrence = dialog.getByLabel(labels.repeatedClockTime);
  await expect(occurrence).toHaveValue("");
  await save.click();
  expect(confirmations).toBe(0);
  await occurrence.selectOption("+01:00");
  await dialog.getByRole("button", { name: labels.changeDraftDate }).click();
  await expect(dialog.locator('input[type="datetime-local"]')).toHaveValue("1998-10-25T02:30");
  await expect(occurrence).toHaveValue("+01:00");
  await dialog.locator('input[type="datetime-local"]').fill("1998-10-26T14:15");
  const response = page.waitForResponse(r => r.url().endsWith("/ai/drafts/confirm"));
  await save.click();
  expect((await response).ok()).toBe(true);
  expect(confirmations).toBe(1);
  const entries = await (await page.request.get("/api/v1/entries?day=1998-10-26")).json();
  const saved = entries.find((e: { id: string }) => e.id === id);
  expect(new Date(saved.observedAt).toISOString()).toBe("1998-10-26T13:15:00.000Z");
  expect(saved.inputMethod).toBe("ai-confirmed");
  expect((await page.request.delete("/api/v1/entries/" + id, {
    headers: { "X-Life-Request": "1", "If-Match": '"' + saved.version + '"' },
  })).ok()).toBe(true);
});
