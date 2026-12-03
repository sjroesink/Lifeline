import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner pairs and revokes a phone from settings", async ({ page, request }) => {
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  const section = page.locator("section").filter({ has: page.getByRole("heading", { name: labels.pairedPhones }) });
  await section.getByLabel(labels.phoneName).fill("Test Android");
  await section.getByRole("button", { name: labels.createPhoneCode }).click();
  const code = await section.getByRole("status").locator("strong").innerText();
  const response = await request.post("/api/mobile/v1/pair", {
    headers: { "X-Life-Request": "1" }, data: { code },
  });
  expect(response.status()).toBe(200);
  await section.getByRole("button", { name: labels.refreshPhones }).click();
  const phone = section.locator("p").filter({ hasText: "Test Android" });
  await expect(phone).toBeVisible();
  await phone.getByRole("button", { name: labels.revokePhone }).click();
  await expect(phone).toHaveCount(0);
});
