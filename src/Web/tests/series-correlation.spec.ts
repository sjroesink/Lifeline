import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("a chosen source stays selected when the lag changes and the matrix restores recovery axes", async ({
  page,
}) => {
  const sensor = {
    source: "00000000-0000-4000-8000-000000000033",
    label: "Fixture bedroom",
    metric: "temperature",
    dataset: "history",
    unit: "°C",
    first: "2014-10-21",
    last: "2014-10-29",
  };
  await page.route("**/api/v1/series", (route) =>
    route.fulfill({ json: [sensor] }),
  );
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("HRV");
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  const x = page.getByRole("combobox", { name: labels.firstMetric, exact: true });
  const y = page.getByRole("combobox", { name: labels.secondMetric, exact: true });
  await x.selectOption({ label: [sensor.label, sensor.metric, sensor.unit, sensor.dataset].join(" · ") });
  await y.selectOption("sleep");
  const response = page.waitForResponse(
    (response) =>
      response.url().endsWith("/analyses/series-correlation") &&
      response.request().postDataJSON().lag === 1,
  );
  await page.getByLabel(labels.lagDays).selectOption("1");
  const result = await response;
  expect(result.ok()).toBe(true);
  const { summary, points } = await result.json();
  expect(summary.x).toMatchObject({
    source: sensor.source,
    metric: sensor.metric,
    dataset: sensor.dataset,
    unit: sensor.unit,
  });
  expect(summary.y.recovery).toBe("sleep");
  expect(summary.rho).toBeNull();
  expect(points).toEqual([]);
  await expect(
    page.getByRole("heading", { name: /Fixture bedroom.*→/ }),
  ).toBeVisible();
  await page
    .getByRole("button", {
      name: labels.nightHrv + " → " + labels.restingHeartRate,
      exact: true,
    })
    .click();
  await expect(x).toHaveValue("hrv");
  await expect(y).toHaveValue("rest");
});
