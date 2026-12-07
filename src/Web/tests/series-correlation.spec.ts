import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test("the owner compares measured days with headache and explicitly headache-free days", async ({ page }) => {
  const headers = { "X-Life-Request": "1" };
  const add = async (type: string, day: string, values: Record<string, number | string>) => {
    const observedAt = day + "T12:00:00Z";
    const saved = await page.request.post("/api/v1/entries", { headers, data: {
      id: crypto.randomUUID(), type, typeVersion: 1, observedAt, recordedAt: observedAt, zone: "Europe/Amsterdam", values,
    } });
    expect(saved.ok()).toBe(true);
  };
  for (let index = 1; index <= 10; index++) {
    const day = "2011-01-" + String(index).padStart(2, "0");
    const affected = index % 2 === 1;
    await add("caffeine", day, { mg: affected ? 200 : 50 });
    if (affected) await add("headache", day, { severity: journal.Mild });
    else await add("journal.headache_free", day, { day });
  }
  await add("caffeine", "2011-01-11", { mg: 300 });
  await add("headache", "2011-01-11", { severity: journal.Mild });
  await add("journal.headache_free", "2011-01-11", { day: "2011-01-11" });
  await add("caffeine", "2011-01-12", { mg: 10 });

  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const question = page.getByRole("searchbox", { name: labels.findQuestion });
  const open = page.getByRole("button", { name: labels.headacheCorrelationQuestion });
  await question.fill("Welke factoren hangen samen met hoofdpijn gisteren?");
  await expect(open).toBeDisabled();
  await expect(page.getByText(labels.questionHeadacheMinimum)).toBeVisible();
  await question.fill("Welke factoren hangen samen met hoofdpijn in januari 2011?");
  await open.click();
  await expect(page.getByLabel(labels.secondMetric)).toHaveValue("headache");
  await expect(page.getByRole("button", { name: labels.sleepDuration + " → " + labels.correlationHeadacheAxis, exact: true })).toBeVisible();
  const detail = page.waitForResponse(response => response.url().endsWith("/analyses/series-correlation")
    && response.request().postDataJSON().x.journal?.type === "caffeine");
  await page.getByLabel(labels.firstMetric).selectOption(JSON.stringify(["journal", "caffeine", 1, "mg", "median"]));
  const result = await detail;
  expect(result.ok()).toBe(true);
  const report = await result.json();
  expect(report.summary).toMatchObject({ method: "spearman-confirmed-headache-days-v1", n: 10, missing: 21, rho: 1,
    interval: null, headacheY: { affected: 5, confirmedFree: 5 } });
  expect(report.points.map(({ y }: { y: number }) => y)).toEqual([1, 0, 1, 0, 1, 0, 1, 0, 1, 0]);
  await expect(page.getByText(labels.correlationHeadacheCounts.replace("{affected}", "5").replace("{confirmedFree}", "5"))).toBeVisible();
  await expect(page.getByText(labels.correlationHeadacheMethod, { exact: true })).toBeVisible();
  await page.getByText(labels.shareCorrelationPair, { exact: true }).click();
  const preview = JSON.parse((await page.getByLabel(labels.reportPreview).textContent())!);
  expect(preview.result).toMatchObject({ n: 10, missing: 21, headacheY: { affected: 5, confirmedFree: 5 } });
  expect(preview.result).not.toHaveProperty("points");
  await page.getByRole("button", { name: labels.grantOnce, exact: true }).click();
  const code = page.getByLabel(labels.mcpCode, { exact: true });
  await expect(code).toHaveValue(/^[A-F0-9]{64}$/);
  const grant = { headers, data: { tool: preview.tool, grant: await code.inputValue() } };
  const released = await page.request.post("/api/v1/shares/redeem", grant);
  expect(released.ok()).toBe(true);
  expect(await released.json()).toEqual(preview);
});

test("a named symptom can be compared locally and its name is shared only by choice", async ({ page }) => {
  const headers = { "X-Life-Request": "1" };
  const symptom = "Fixture dizziness";
  async function add(type: string, day: string, values: Record<string, number | string>) {
    const observedAt = day + "T12:00:00Z";
    const response = await page.request.post("/api/v1/entries", { headers, data: {
      id: crypto.randomUUID(), type, typeVersion: 1, observedAt, recordedAt: observedAt, zone: "Europe/Amsterdam", values,
    } });
    expect(response.ok()).toBe(true);
  }
  for (let index = 1; index <= 10; index++) {
    const day = "2015-04-" + String(index).padStart(2, "0");
    const affected = index % 2 === 1;
    await add("caffeine", day, { mg: affected ? 220 : 40 });
    if (affected) await add("symptom", day, { name: symptom, severity: 3 });
    else await add("journal.symptom_free", day, { name: symptom.toUpperCase(), day });
  }
  await add("caffeine", "2015-04-11", { mg: 180 });
  await add("journal.symptom_free", "2015-04-11", { name: "Fixture other symptom", day: "2015-04-11" });

  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("Welke meetreeksen hangen samen met duizeligheid in april 2015?");
  await page.getByRole("button", { name: labels.symptomCorrelationQuestion }).click();
  await expect(page.locator(`datalist option[value="${symptom}"]`)).toHaveCount(1);
  await page.getByLabel(labels.foodSymptomName).fill(symptom);
  await page.getByRole("button", { name: labels.correlationUseSymptom }).click();
  const symptomLabel = `${labels.correlationNamedSymptom} · ${symptom}`;
  await expect(page.getByRole("button", { name: labels.sleepDuration + " → " + symptomLabel })).toBeVisible();
  const pair = page.waitForResponse(response => response.url().endsWith("/analyses/series-correlation")
    && response.request().postDataJSON().x.journal?.type === "caffeine"
    && response.request().postDataJSON().y.symptom === symptom);
  await page.getByLabel(labels.firstMetric).selectOption(JSON.stringify(["journal", "caffeine", 1, "mg", "median"]));
  const response = await pair;
  expect(response.ok()).toBe(true);
  expect(await response.json()).toMatchObject({ summary: {
    method: "spearman-confirmed-symptom-days-v1", n: 10, missing: 20, rho: 1, interval: null,
    symptomY: { affected: 5, confirmedFree: 5 },
  } });
  await expect(page.getByText(labels.correlationSymptomCounts.replace("{affected}", "5").replace("{confirmedFree}", "5"))).toBeVisible();
  await page.getByText(labels.shareCorrelationPair, { exact: true }).click();
  const preview = page.getByLabel(labels.reportPreview);
  const optIn = page.getByRole("checkbox", { name: labels.shareCorrelationSymptomNames });
  await expect(optIn).not.toBeChecked();
  await expect(preview).not.toContainText(symptom);
  await optIn.check();
  await expect(preview).toContainText(symptomLabel);
  await optIn.uncheck();
  await expect(preview).not.toContainText(symptom);
  const reviewed = JSON.parse((await preview.textContent())!);
  expect(reviewed.result).toMatchObject({ y: labels.correlationNamedSymptom, symptomY: { affected: 5, confirmedFree: 5 } });
  expect(reviewed.result).not.toHaveProperty("points");
  await page.getByRole("button", { name: labels.grantOnce, exact: true }).click();
  const code = page.getByLabel(labels.mcpCode, { exact: true });
  await expect(code).toHaveValue(/^[A-F0-9]{64}$/);
  const released = await page.request.post("/api/v1/shares/redeem", { headers, data: { tool: reviewed.tool, grant: await code.inputValue() } });
  expect(await released.json()).toEqual(reviewed);
});

test("custom journal values and explicitly confirmed beverage zeros can be compared", async ({ page }) => {
  const headers = { "X-Life-Request": "1" };
  const type = "matrix_" + crypto.randomUUID().replaceAll("-", "");
  const definition = { key: type, label: "Fixture intake", fields: [{ key: "quantity", label: "Volume", kind: "number", unit: "ml" }] };
  for (const version of [1, 2]) {
    const saved = await page.request.post("/api/v1/entry-types", { headers, data: { ...definition, version } });
    expect(saved.status()).toBe(204);
  }
  const add = async (entryType: string, version: number, observedAt: string, values: Record<string, number | string>) => {
    const saved = await page.request.post("/api/v1/entries", { headers, data: {
      id: crypto.randomUUID(), type: entryType, typeVersion: version, observedAt,
      recordedAt: new Date().toISOString(), zone: "Europe/Amsterdam", values,
    } });
    expect(saved.ok()).toBe(true);
  };
  await add(type, 1, "2016-10-28T10:00:00Z", { quantity: 0 });
  await add(type, 2, "2016-10-29T10:00:00Z", { quantity: 42 });
  await add(type, 1, "2016-10-30T00:30:00Z", { quantity: 10 });
  await add(type, 2, "2016-10-30T01:30:00Z", { quantity: 30 });
  await add("water", 1, "2016-10-30T01:30:00Z", { ml: 375 });
  await add("complete", 1, "2016-10-29T10:00:00Z", { day: "2016-10-28" });
  await add("complete", 1, "2016-10-31T10:00:00Z", { day: "2016-10-30" });

  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("Verband in oktober 2016");
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  await page.getByText(labels.matrixChooseAxes, { exact: true }).click();
  const slot = (number: number) => page.getByRole("combobox", {
    name: labels.matrixAxisNumber.replace("{number}", String(number)),
  });
  const journalLabel = [labels.correlationJournal, definition.label, "Volume", "ml", labels.correlationJournalMedian, "v2"].join(" · ");
  await expect(slot(1).locator("option").filter({ hasText: "Fixture intake" })).toHaveCount(2);
  await slot(1).selectOption({ label: journalLabel });
  const beverage = slot(2).locator("option").filter({ hasText: labels.correlationJournalConfirmed })
    .filter({ hasText: /\bWater\b/i });
  const beverageLabel = await beverage.textContent();
  await slot(2).selectOption({ label: beverageLabel! });
  await page.getByRole("button", { name: labels.matrixApplyAxes }).click();
  const cell = page.getByRole("button", { name: journalLabel + " → " + beverageLabel, exact: true });
  await expect(cell).toHaveAccessibleDescription(/n=2/);
  const detail = page.waitForResponse((response) =>
    response.url().endsWith("/analyses/series-correlation") &&
    response.request().postDataJSON().x.journal?.type === type);
  await cell.click();
  const result = await detail;
  expect(result.ok()).toBe(true);
  expect(await result.json()).toMatchObject({
    summary: { n: 2, missing: 29, rho: null },
    points: [{ xDay: "2016-10-28", x: 0, y: 0 }, { xDay: "2016-10-30", x: 20, y: 375 }],
  });
  await expect(page.getByText(labels.correlationJournalMethod, { exact: true })).toBeVisible();
  await page.getByText(labels.shareCorrelationPair, { exact: true }).click();
  const reviewed = JSON.parse((await page.getByLabel(labels.reportPreview).textContent())!);
  expect(reviewed).toEqual({ tool: "compute_correlation", selection: "series-correlation", result: {
    x: journalLabel, y: beverageLabel, from: "2016-10-01", end: "2016-10-31", lag: 0,
    zone: "Europe/Amsterdam", method: "spearman-series-journal-calendar-v1", n: 2, missing: 29, rho: null, interval: null,
  } });
  expect(JSON.stringify(reviewed)).not.toContain(type);
  await page.getByRole("button", { name: labels.grantOnce, exact: true }).click();
  const code = page.getByLabel(labels.mcpCode, { exact: true });
  await expect(code).toHaveValue(/^[A-F0-9]{64}$/);
  const read = { headers, data: { tool: reviewed.tool, grant: await code.inputValue() } };
  const released = await page.request.post("/api/v1/shares/redeem", read);
  expect(released.ok()).toBe(true);
  expect(await released.json()).toEqual(reviewed);
  expect((await page.request.post("/api/v1/shares/redeem", read)).status()).toBe(404);
});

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
