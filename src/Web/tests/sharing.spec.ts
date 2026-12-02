import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test.use({ actionTimeout: 8000, navigationTimeout: 12000 });

test("the owner releases only the reviewed measurement page", async ({
  page,
}) => {
  const source = "00000000-0000-4000-8000-000000000003";
  await page.route("**/api/v1/series", (route) =>
    route.fulfill({
      json: [
        {
          source,
          metric: "fixture",
          unit: "°C",
          dataset: "history",
          label: "Fixture",
        },
      ],
    }),
  );
  await page.route("**/api/v1/series/*/points?*", (route) => {
    const query = new URL(route.request().url()).searchParams;
    const second = query.get("cursor") === "private-test-cursor";
    return route.fulfill({
      json: {
        points: [
          {
            at: "2020-04-04T00:00:00Z",
            dataset: "history",
            state: null,
            value: second ? 26 : 18,
            unit: "°C",
          },
        ],
        nextCursor: second ? null : "private-test-cursor",
      },
    });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  const panel = page.getByRole("region", { name: labels.shareAnalysis });
  await panel.getByText(labels.selectReport, { exact: true }).click();
  await panel
    .getByRole("combobox", { name: labels.analysis, exact: true })
    .selectOption("get_series");
  await expect(panel.getByRole("option", { name: /Fixture/ })).toBeAttached();
  await panel.getByRole("button", { name: labels.calculatePreview }).click();
  await panel.getByRole("button", { name: labels.nextMeasurements }).click();
  await expect(panel.locator("pre")).toContainText('"page": 2');
  const preview = JSON.parse(await panel.locator("pre").innerText());
  expect(preview.result.map((r: { value: number }) => r.value)).toEqual([26]);
  expect(JSON.stringify(preview)).not.toContain("private-test-cursor");
  await panel.getByRole("button", { name: labels.grantOnce }).click();
  const grant = await panel.getByLabel(labels.mcpCode).inputValue();
  const redeemed = await page.request.post("/api/v1/shares/redeem", {
    headers: { "X-Life-Request": "1" },
    data: { tool: "get_series", grant },
  });
  expect(redeemed.ok()).toBe(true);
  expect(await redeemed.json()).toEqual(preview);
});

test("the owner previews a period summary and releases that exact report", async ({
  page,
}) => {
  await page.goto("/", { waitUntil: "domcontentloaded" });
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  const panel = page.getByRole("region", { name: labels.shareAnalysis });
  await panel.getByText(labels.selectReport, { exact: true }).click();
  await panel
    .getByRole("combobox", { name: labels.analysis, exact: true })
    .selectOption("summarize_period");
  await panel.getByRole("button", { name: labels.previousYear }).click();
  await panel.getByRole("button", { name: labels.calculatePreview }).click();
  await expect(panel.locator("pre")).toContainText("daily-period-summary-v1");
  const fits = await panel.locator("pre").evaluate((preview) => {
    const box = preview.getBoundingClientRect();
    return (
      box.right <= document.documentElement.clientWidth &&
      box.height <= window.innerHeight / 2
    );
  });
  expect(fits).toBe(true);
  const preview = JSON.parse(await panel.locator("pre").innerText());
  expect(preview.result.selected.metrics).toHaveLength(4);
  await panel.getByRole("button", { name: labels.grantOnce }).click();
  await expect(panel.getByLabel(labels.mcpCode)).toBeVisible();
  const grant = await panel.getByLabel(labels.mcpCode).inputValue();
  const redeemed = await page.request.post("/api/v1/shares/redeem", {
    timeout: 8000,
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
