import { readFile } from "node:fs/promises";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner downloads exactly the selected measurement series and reporting dates", async ({ page }) => {
  const source = "00000000-0000-4000-8000-000000000057";
  await page.setViewportSize({ width: 390, height: 780 });
  await page.route(url => url.pathname === "/api/v1/series" && url.search === "", route => route.fulfill({ json: [
    { source, label: "Fixture", dataset: "history", metric: "environment", unit: "°C",
      first: "2020-01-01", last: "2024-10-27" },
    { source, label: "Fixture", dataset: "history", metric: "state", unit: "",
      first: "2021-01-01", last: "2024-11-01" },
  ] }));
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  await page.getByText(labels.measurementExport, { exact: true }).click();
  const panel = page.getByText(labels.measurementExport, { exact: true }).locator("..");
  await panel.getByLabel(labels.selectQuestionSeries).selectOption({ label: `Fixture · state · ${labels.noUnitSpecified} · history · 2021-01-01 – 2024-11-01` });
  await expect(panel.getByLabel(labels.periodStart)).toHaveValue("2024-10-03");
  await expect(panel.getByLabel(labels.periodEnd)).toHaveValue("2024-11-01");
  await panel.getByRole("button", { name: labels.seriesCalendarAvailable }).click();
  await expect(panel.getByLabel(labels.periodStart)).toHaveValue("2021-01-01");
  await panel.getByLabel(labels.periodStart).fill("2024-10-26");
  await panel.getByLabel(labels.periodEnd).fill("2024-10-25");
  const submit = panel.getByRole("button", { name: labels.measurementExportDownload });
  await expect(submit).toBeDisabled();
  await panel.getByLabel(labels.periodEnd).fill("2024-10-27");
  const pending = page.waitForEvent("download");
  await submit.click();
  const download = await pending;
  expect(download.suggestedFilename()).toBe("lifeline-measurements-2024-10-26-2024-10-27.csv");
  const url = new URL(download.url());
  expect(url.pathname).toBe(`/api/v1/series/${source}/export`);
  expect(Object.fromEntries(url.searchParams)).toEqual({
    dataset: "history", metric: "state", unit: "", from: "2024-10-26", to: "2024-10-27",
  });
  expect(await readFile(await download.path(), "utf8"))
    .toMatch(/^source_id,source_label,dataset,metric,unit,reporting_day,observed_at_utc,observed_at_local,reporting_zone,value,state,value_status\r\n$/u);
});
