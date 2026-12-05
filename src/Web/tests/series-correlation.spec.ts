import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the configurable matrix loads summaries together and opens the chosen ordered pair", async ({ page }) => {
  const source = "00000000-0000-4000-8000-000000000033";
  const sensor = {
    source, label: "Fixture bedroom", metric: "temperature", dataset: "history", unit: "°C",
    first: "2024-01-01", last: "2024-11-30",
  };
  const sensorLabel = "Fixture bedroom · temperature · °C · history";
  await page.route("**/api/v1/series", (route) => route.fulfill({ json: [sensor] }));
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("HRV in oktober 2024");
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  await page.getByLabel(labels.lagDays).selectOption("1");
  await page.getByText(labels.matrixChooseAxes, { exact: true }).click();
  await page.getByRole("button", { name: labels.matrixAddAxis }).click();
  await expect(page.getByRole("combobox", { name: labels.matrixAxisNumber.replace("{number}", "5") })).toHaveValue(
    JSON.stringify([source, sensor.dataset, sensor.metric, sensor.unit]),
  );
  const updated = page.waitForResponse((response) =>
    response.url().endsWith("/analyses/series-correlation-matrix") &&
    response.request().postDataJSON().axes.length === 5,
  );
  await page.getByRole("button", { name: labels.matrixApplyAxes }).click();
  const matrix = await updated;
  expect(matrix.ok()).toBe(true);
  expect(matrix.request().postDataJSON()).toMatchObject({
    end: "2024-10-31", days: 31, lag: 1,
    axes: expect.arrayContaining([{ source, metric: "temperature", dataset: "history", unit: "°C" }]),
  });
  const report = await matrix.json();
  expect(report.cells).toHaveLength(25);
  expect(report).not.toHaveProperty("points");
  const pair = page.getByRole("button", { name: sensorLabel + " → " + labels.nightHrv, exact: true });
  await expect(pair).toHaveAccessibleDescription(/n=0/);
  const detail = page.waitForResponse((response) => response.url().endsWith("/analyses/series-correlation") &&
    response.request().postDataJSON().x.source === source && response.request().postDataJSON().y.recovery === "hrv",
  );
  await pair.click();
  expect((await detail).ok()).toBe(true);
  await expect(pair).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByRole("heading", { name: sensorLabel + " → " + labels.nightHrv })).toBeVisible();
});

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

test("Ollama proposes ordered axes and a delay without running the proposed correlation before review", async ({ page }) => {
  const sensor = {
    source: "00000000-0000-4000-8000-000000000033", label: "Temperatuur testkamer", metric: "environment",
    dataset: "history", unit: "°C", first: "2024-01-01", last: "2024-11-30",
  };
  const sensorLabel = "Temperatuur testkamer · environment · °C · history";
  await page.route("**/api/v1/series", route => route.fulfill({ json: [sensor] }));
  await page.route("**/api/v1/ai/question-plan", route => route.fulfill({ json: { available: true } }));
  const sent: { question: string; candidates: string[] }[] = [];
  await page.route("**/api/v1/ai/correlation-plan", route => {
    const body = route.request().postDataJSON();
    sent.push(body);
    return route.fulfill({ json: { first: body.candidates.indexOf(sensorLabel), second: body.candidates.indexOf(labels.nightHrv), lag: 2 } });
  });
  const calculated: { x: { source?: string } }[] = [];
  await page.route("**/api/v1/analyses/series-correlation", route => {
    calculated.push(route.request().postDataJSON());
    return route.continue();
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const question = "Hoe hangt de temperatuur in de testkamer samen met HRV twee dagen later in oktober 2024?";
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill(question);
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  const suggest = page.getByRole("button", { name: labels.correlationPlannerAction });
  await expect(suggest).toBeEnabled();
  expect(sent).toHaveLength(0);
  await suggest.click();
  await expect(page.getByRole("heading", { name: labels.correlationPlannerReview })).toBeVisible();
  expect(sent).toEqual([{ question, candidates: expect.arrayContaining([sensorLabel, labels.nightHrv]) }]);
  expect(sent[0].candidates).not.toContain(sensor.source);
  expect(calculated.filter(call => call.x.source === sensor.source)).toHaveLength(0);
  const response = page.waitForResponse(item => item.url().endsWith("/analyses/series-correlation")
    && item.request().postDataJSON().x.source === sensor.source);
  await page.getByRole("button", { name: labels.correlationPlannerApply }).click();
  const applied = await response;
  expect(applied.ok()).toBe(true);
  expect(applied.request().postDataJSON()).toEqual({ x: { source: sensor.source, dataset: "history", metric: "environment", unit: "°C" },
    y: { recovery: "hrv" }, end: "2024-10-31", days: 31, lag: 2 });
  await expect(page.getByRole("heading", { name: sensorLabel + " → " + labels.nightHrv })).toBeVisible();
});
