import { test, expect } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner previews a period summary and releases that exact report", async ({
  page,
}) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  await page.goto("/");
  await page.getByLabel(labels.ownerPassword).fill(password);
  await page.getByRole("button", { name: labels.signIn, exact: true }).click();
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  await page.getByText(labels.selectReport, { exact: true }).click();
  const panel = page
    .getByRole("heading", { name: labels.shareAnalysis })
    .locator("..");
  await panel
    .getByLabel(labels.analysis, { exact: true })
    .selectOption("summarize_period");
  await panel.getByRole("button", { name: labels.previousYear }).click();
  await panel.getByRole("button", { name: labels.calculatePreview }).click();
  await expect(panel.locator("pre")).toContainText("daily-period-summary-v1");
  const preview = JSON.parse(await panel.locator("pre").innerText());
  expect(preview.result.selected.metrics).toHaveLength(4);
  await panel.getByRole("button", { name: labels.grantOnce }).click();
  await expect(panel.getByLabel(labels.mcpCode)).toBeVisible();
  const grant = await panel.getByLabel(labels.mcpCode).inputValue();
  const redeemed = await page.request.post("/api/v1/shares/redeem", {
    headers: { "X-Life-Request": "1" },
    data: { tool: "summarize_period", grant },
  });
  expect(redeemed.ok()).toBe(true);
  expect(await redeemed.json()).toEqual(preview);
  await panel
    .getByLabel(labels.analysis, { exact: true })
    .selectOption("get_coverage");
  await expect(panel.getByLabel(labels.coverageSource)).toBeVisible();
  await expect(
    panel.getByRole("button", { name: labels.calculatePreview }),
  ).toBeDisabled();
  await expect(panel.locator("pre")).toHaveCount(0);
});
