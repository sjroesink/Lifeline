import { expect, test } from "./owner";
import type { Page } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

const training = {
  source: "37e0a565-193f-4e16-9b2c-edbb0b4ddc29", dataset: "activities", metric: "activity.activityTrainingLoad", unit: "score",
};
const trainingLabel = "Fixture watch";
const east = { ...training, dataset: "history", label: "Temperatuur oost", metric: "environment.east", unit: "°C" };
const west = { ...east, label: "Temperatuur west", metric: "environment.west" };
const state = { ...east, label: "Temperatuurmodus", metric: "environment.state", unit: "" };
const trainingKey = JSON.stringify([training.source, training.dataset, training.metric, training.unit]);

async function openQuestion(page: Page) {
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  return page.getByRole("searchbox", { name: labels.findQuestion });
}

async function prepare(page: Page) {
  const analysis: unknown[] = [];
  const planner: unknown[] = [];
  page.on("request", request => {
    const path = new URL(request.url()).pathname;
    if (path.startsWith("/api/v1/analyses/series-correlation")) analysis.push(request.postDataJSON());
    if (path.startsWith("/api/v1/ai/") && request.method() === "POST") planner.push(path);
  });
  await page.route(url => url.pathname === "/api/v1/series", route => {
    const numericOnly = new URL(route.request().url()).searchParams.get("numericOnly") === "true";
    const catalog = [{ ...training, label: trainingLabel }, east, west, ...(!numericOnly ? [state] : [])];
    return route.fulfill({ json: catalog.map(source => ({ ...source, first: "2024-01-01", last: "2024-12-31" })) });
  });
  return { analysis, planner };
}

test("a Dutch question proposes two series, a control day and a lag before running the owner analysis", async ({ page }) => {
  const { analysis, planner } = await prepare(page);
  const question = await openQuestion(page);
  await question.fill("Hoe hangt de slaapduur samen met nachtelijke HRV twee dagen later in oktober 2024, rekening houdend met trainingsbelasting op de dag van de tweede meting?");
  await expect(page.getByRole("heading", { name: labels.correlationQuestionReview })).toBeVisible();
  const selected = (name: string) => page.getByRole("combobox", { name, exact: true });
  await expect(selected(labels.firstMetric)).toHaveValue("sleep");
  await expect(selected(labels.secondMetric)).toHaveValue("hrv");
  await expect(selected(labels.correlationControlMetric)).toHaveValue(trainingKey);
  await expect(selected(labels.lagDays)).toHaveValue("2");
  await expect(selected(labels.correlationControlDay)).toHaveValue("second");
  await expect(page.getByRole("button", { name: labels.correlationPlannerAction })).toHaveCount(0);
  expect(analysis).toHaveLength(0);
  expect(planner).toHaveLength(0);

  await selected(labels.firstMetric).selectOption("rest");
  const result = page.waitForResponse(item =>
    new URL(item.url()).pathname === "/api/v1/analyses/series-correlation");
  await page.getByRole("button", { name: labels.correlationQuestionCalculate }).click();
  const response = await result;
  expect(response.ok()).toBe(true);
  expect(response.request().postDataJSON()).toEqual({
    end: "2024-10-31", days: 31, lag: 2, x: { recovery: "rest" }, y: { recovery: "hrv" },
    control: { axis: training, onOutcomeDay: true },
  });
  expect((await response.json()).adjustment).toMatchObject({ method: "partial-spearman-single-control-v1" });
  await expect(page.getByRole("heading", { name: new RegExp(labels.correlationControlResult.split("{metric}")[0]) })).toBeVisible();
  expect(planner).toHaveLength(0);
});

test("an ambiguous numeric control stays empty until chosen, while unsupported timing stays in the question view", async ({ page }) => {
  const { analysis, planner } = await prepare(page);
  const question = await openQuestion(page);
  await question.fill("Wat is de correlatie tussen slaapduur en slaapscore één dag later, gecorrigeerd voor temperatuur in oktober 2024?");
  const choice = page.getByRole("combobox", { name: labels.correlationControlMetric, exact: true });
  await expect(choice).toHaveValue("");
  await expect(page.getByRole("combobox", { name: labels.lagDays, exact: true })).toHaveValue("1");
  await expect(page.getByRole("combobox", { name: labels.correlationControlDay, exact: true })).toHaveValue("first");
  await expect(choice.getByRole("option", { name: /Temperatuurmodus/ })).toHaveCount(0);
  const calculate = page.getByRole("button", { name: labels.correlationQuestionCalculate });
  await expect(calculate).toBeDisabled();
  await choice.selectOption(JSON.stringify([west.source, west.dataset, west.metric, west.unit]));
  await expect(calculate).toBeEnabled();
  expect(analysis).toHaveLength(0);

  await question.fill("Hoe hangt slaapduur samen met HRV acht dagen later in oktober 2024, rekening houdend met trainingsbelasting?");
  await expect(page.getByText(labels.correlationQuestionSyntaxHelp)).toBeVisible();
  await question.fill("Hoe hangt slaapduur samen met HRV na 14:00 in oktober 2024, rekening houdend met trainingsbelasting?");
  await expect(page.getByText(labels.correlationQuestionClockHelp)).toBeVisible();
  await expect(calculate).toHaveCount(0);
  expect(analysis).toHaveLength(0);
  expect(planner).toHaveLength(0);
});
