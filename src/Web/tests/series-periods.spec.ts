import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner compares a catalog series for two weeks and shares those aggregates once", async ({
  page,
}) => {
  const series = {
    source: "00000000-0000-4000-8000-000000000033",
    label: "Fixture room",
    metric: "temperature",
    dataset: "history",
    unit: "°C",
    first: "2014-10-01",
    last: "2014-10-31",
  };
  await page.route("**/api/v1/series?numericOnly=true", (route) =>
    route.fulfill({ json: [series] }),
  );
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page.getByText(labels.selectPeriods, { exact: true }).click();
  await page.getByRole("button", { name: labels.previousWeek }).click();
  await page.getByLabel(labels.compareImportedPeriods).check();
  const calculate = page.getByRole("button", {
    name: labels.comparePeriods,
    exact: true,
  });
  await expect(calculate).toBeDisabled();
  await page
    .getByRole("combobox", { name: labels.selectQuestionSeries, exact: true })
    .selectOption({ index: 1 });
  await calculate.click();
  const table = page.getByRole("table", { name: labels.periodResults });
  await expect(table.getByRole("row")).toHaveCount(2);
  await expect(table.getByRole("cell").first()).toContainText("0/7");
  await expect(table.getByRole("cell").last()).toHaveText("—");
  await page.getByText(labels.shareSeriesComparison, { exact: true }).click();
  const preview = JSON.parse(
    await page.getByLabel(labels.reportPreview).innerText(),
  );
  expect(preview).toMatchObject({
    tool: "compare_periods",
    selection: "series",
    result: {
      method: "period-series-day-median-v1",
      source: series.label,
      unit: series.unit,
      dataset: series.dataset,
      metric: series.metric,
      selected: { days: 7 },
      reference: { days: 7 },
      minimumDays: 5,
      differences: [
        { key: series.metric, unit: series.unit, medianChange: null },
      ],
    },
  });
  await page.getByRole("button", { name: labels.grantOnce }).click();
  const code = page.getByLabel(labels.mcpCode);
  await expect(code).toBeVisible();
  const data = { tool: "compare_periods", grant: await code.inputValue() };
  const redeem = () =>
    page.request.post("/api/v1/shares/redeem", {
      headers: { "X-Life-Request": "1" },
      data,
    });
  expect(await (await redeem()).json()).toEqual(preview);
  expect((await redeem()).status()).toBe(404);
  await page.getByRole("button", { name: labels.previousMonth }).click();
  await expect(table).toHaveCount(0);
  await expect(code).toHaveCount(0);
});
