import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner creates and revokes a separate raw MCP key", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  const section = page.getByRole("region", { name: labels.rawAccess });
  await section.getByText(labels.rawManageKeys, { exact: true }).click();
  await section.getByLabel(labels.rawClientName).fill("Fixture raw agent");
  await section.getByLabel(labels.rawLifetime).fill("1");
  await section.getByRole("button", { name: labels.rawCreateKey }).click();
  await expect(section.getByLabel(labels.rawNewKey)).toHaveValue(/^[A-F0-9]{64}$/);
  const downloadRequest = page.waitForEvent("download");
  await section.getByRole("button", { name: labels.rawDownloadKey }).click();
  const keyFile = await downloadRequest;
  expect(keyFile.suggestedFilename()).toBe("lifeline-mcp.key");
  await keyFile.delete();
  await section.getByRole("button", { name: labels.rawHideKey }).click();
  await expect(section.getByLabel(labels.rawNewKey)).toHaveCount(0);
  const credential = section.getByRole("listitem").filter({ hasText: "Fixture raw agent" });
  await expect(credential).toBeVisible();
  await credential.getByRole("button", { name: labels.rawRevoke }).click();
  await expect(credential).toHaveCount(0);
});
