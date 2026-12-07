import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner sees today's ERA5 day waiting for publication", async ({ page }) => {
  const label = "Weather publication fixture";
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  await page.getByText(labels.connectOtherSource, { exact: true }).click();
  const sourceType = page.getByRole("combobox", { name: labels.source, exact: true });
  const form = page.locator("form").filter({ has: sourceType });
  await sourceType.selectOption("weather");
  await form.getByLabel(labels.name, { exact: true }).fill(label);
  await form.getByLabel(labels.weatherLocation).fill("52.1,5.1");
  const start = form.getByLabel(labels.historyFrom, { exact: true });
  await start.fill((await start.getAttribute("max"))!);
  const connection = page.waitForResponse(response => response.url().endsWith("/api/v1/connections") && response.request().method() === "POST");
  await form.getByRole("button", { name: labels.connect, exact: true }).click();
  const created = await connection;
  expect(created.ok()).toBe(true);
  const { id } = await created.json();
  try {
    const summary = page.getByText(`${label} · ${labels.weatherArchivePending}`, { exact: true });
    const sourceCard = page.locator("details").filter({ has: summary });
    await summary.click();
    await expect(sourceCard.getByText(labels.weatherArchiveWaitingDays.replace("{days}", "1"))).toBeVisible();
    await expect(sourceCard.getByText(`· 0 ${labels.openPeriods}`, { exact: false })).toBeVisible();
    const coverage = await page.request.get(`/api/v1/connections/${id}/coverage`);
    expect(await coverage.json()).toEqual([]);
  } finally {
    await page.request.post(`/api/v1/connections/${id}/sync`, {
      headers: { "X-Life-Request": "1" }, data: { action: "pause" },
    });
  }
});

test("the owner compares two Home Assistant dates without queuing an import", async ({ page }) => {
  const id = "00000000-0000-4000-8000-000000000033";
  const recent = "2024-10-27";
  const older = "2024-10-26";
  const requests: string[] = [];
  const imports: string[] = [];
  await page.clock.setFixedTime(new Date("2024-10-28T12:00:00Z"));
  await page.route("**/api/v1/connections", (route) => route.fulfill({ json: [{
    id, kind: "ha", label: "Fixture thermostat", entity: "climate.fixture", attribute: "current_temperature",
    paused: true, intervalMinutes: 30, startDay: "2024-10-01", pending: 0, lastSuccess: null, lastError: null,
  }] }));
  const base = `**/api/v1/connections/${id}/coverage`;
  await page.route(base, (route) => route.fulfill({ json: [] }));
  await page.route(base + "/summary?*", (route) => route.fulfill({
    json: { counts: { populated: 2, empty: 0, unsupported: 0, excluded: 0, unimported: 0 }, datasets: [] },
  }));
  await page.route(base + "/home-assistant?*", (route) => route.fulfill({ json: {
    day: new URL(route.request().url()).searchParams.get("day"), zone: "Europe/Amsterdam",
    excluded: false, retryFailed: false, history: null, recorder: null, readings: [],
  } }));
  page.on("request", (request) => {
    if (new URL(request.url()).pathname === `/api/v1/connections/${id}/sync`) imports.push(request.method());
  });
  await page.route(base + "/home-assistant/compare", (route) => {
    const request = route.request();
    expect(request.method()).toBe("POST");
    expect(request.headers()["x-life-request"]).toBe("1");
    const { day } = request.postDataJSON();
    requests.push(day);
    const retained = { value: 19, state: null, unit: "°C" };
    const summary = (sample, fromSource) => ({
      status: fromSource ? "available" : "empty", retained: 1, fromSource, matching: 0,
      different: fromSource, onlyRetained: 1 - fromSource, onlySource: 0, ambiguous: 0, samples: [sample],
    });
    const history = day === recent
      ? summary({ at: "2024-10-27T00:15:00Z", metric: "environment", status: "different",
          retained, fromSource: { ...retained, value: 20 } }, 1)
      : summary({ at: "2024-10-26T08:00:00Z", metric: "environment", status: "onlyRetained",
          retained, fromSource: null }, 0);
    return route.fulfill({ json: {
      day, zone: "Europe/Amsterdam", checkedAt: "2024-10-28T12:00:00Z", excluded: false, history,
      recorder: { status: "unsupported", retained: 0, samples: [] },
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  await page.getByText("Fixture thermostat · " + labels.paused, { exact: true }).click();
  await page.getByRole("button", { name: labels.showCoverage }).click();
  const period = page.getByRole("group", { name: labels.selectedPeriod, exact: true });
  await period.getByLabel(labels.periodEnd).fill(recent);
  await period.getByLabel(labels.periodStart).fill(older);
  await page.getByText(labels.inspectHomeDay, { exact: true }).click();
  const picker = page.getByLabel(labels.selectedDay, { exact: true });
  await picker.fill(recent);
  expect(requests).toEqual([]);
  await page.getByRole("button", { name: labels.homeComparisonTitle }).click();
  const detail = page.getByRole("region", { name: labels.homeComparisonHistory, exact: true });
  await expect(detail.getByRole("row").last()).toContainText(labels.homeComparisonDifferent);
  await expect(detail.getByRole("row").last()).toContainText("20 °C");
  await expect(detail.getByRole("row").last()).toContainText("GMT+2");
  await expect(page.getByRole("region", { name: labels.homeComparisonRecorder })).toContainText(labels.recorderUnsupported);
  await picker.fill(older);
  await expect(detail).toHaveCount(0);
  await page.getByRole("button", { name: labels.homeComparisonTitle }).click();
  await expect(detail).toContainText(labels.homeComparisonEmpty);
  await expect(detail.getByRole("row").last()).toContainText(labels.homeComparisonOnlyRetained);
  expect(requests).toEqual([recent, older]);
  expect(imports).toEqual([]);
});

test("the owner opens the first retained Garmin reading directly from its lifetime history", async ({
  page,
}) => {
  const id = "00000000-0000-4000-8000-000000000022";
  const day = "2016-02-29";
  let historyRequests = 0;
  const liveRequests: string[] = [];
  await page.route("**/api/v1/connections", (route) =>
    route.fulfill({
      json: [
        {
          id,
          kind: "garmin",
          label: "Fixture watch",
          entity: "",
          paused: true,
          intervalMinutes: 60,
          startDay: "2020-01-01",
          pending: 0,
          lastSuccess: null,
          lastError: null,
        },
      ],
    }),
  );
  const base = "**/api/v1/connections/" + id + "/coverage";
  await page.route(base, (route) => route.fulfill({ json: [] }));
  await page.route(base + "/summary?*", (route) =>
    route.fulfill({
      json: {
        counts: {
          populated: 1,
          empty: 0,
          unsupported: 0,
          excluded: 0,
          unimported: 0,
        },
        datasets: [],
      },
    }),
  );
  await page.route(base + "/garmin-recovery/history", (route) => {
    historyRequests++;
    return route.fulfill({
      json: ["sleep", "score", "hrv", "rest"].map((metric) =>
        metric === "rest"
          ? { metric, firstDay: day, lastDay: "2020-03-01", measuredDays: 2 }
          : { metric, firstDay: null, lastDay: null, measuredDays: 0 },
      ),
    });
  });
  await page.route(base + "/garmin-recovery?*", (route) => {
    const dates = new URL(route.request().url()).searchParams;
    expect(dates.get("from")).toBe(day);
    expect(dates.get("to")).toBe(day);
    const metrics = Object.fromEntries(
      ["sleep", "score", "hrv", "rest"].map((key) => [
        key,
        {
          status: key === "rest" ? "retained" : "missing",
          value: key === "rest" ? 61 : null,
          checkedAt: null,
        },
      ]),
    );
    return route.fulfill({
      json: {
        from: day,
        to: day,
        zone: "Europe/Amsterdam",
        source: id,
        availableDays: { sleep: 0, score: 0, hrv: 0, rest: 1 },
        days: [{ day, retryFailed: false, metrics }],
      },
    });
  });
  await page.route(base + "/garmin-recovery/compare", (route) => {
    const request = route.request();
    expect(request.method()).toBe("POST");
    expect(request.headers()["x-life-request"]).toBe("1");
    liveRequests.push(request.postDataJSON().day);
    return route.fulfill({ json: {
      day, zone: "Europe/Amsterdam", checkedAt: "2024-10-28T12:00:00Z", excluded: false,
      metrics: [
        { metric: "sleep", stored: null, fromApi: 21600, apiStatus: "available", status: "onlyApi" },
        { metric: "score", stored: null, fromApi: null, apiStatus: "empty", status: "bothMissing" },
        { metric: "hrv", stored: null, fromApi: null, apiStatus: "unavailable", status: "unverified" },
        { metric: "rest", stored: 61, fromApi: 61, apiStatus: "available", status: "matching" },
      ],
    } });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  await page
    .getByText("Fixture watch · " + labels.paused, { exact: true })
    .click();
  await page.getByRole("button", { name: labels.showCoverage }).click();
  expect(historyRequests).toBe(0);
  await page.getByText(labels.garminHistory, { exact: true }).click();
  const history = page.getByRole("table", { name: labels.garminHistory });
  await expect(
    history
      .getByRole("row", { name: new RegExp(labels.nightHrv) })
      .getByRole("cell"),
  ).toHaveText(["—", "—", "0"]);
  await history
    .getByRole("button", {
      name: [labels.firstMeasuredDay, labels.restingHeartRate, day].join(" · "),
    })
    .click();
  await expect(
    page.getByRole("table", { name: labels.recoveryByDay }),
  ).toContainText("61 bpm");
  const selection = page.getByRole("group", { name: labels.selectedPeriod, exact: true });
  await expect(selection.getByLabel(labels.periodStart)).toHaveValue(day);
  await expect(selection.getByLabel(labels.periodEnd)).toHaveValue(day);
  expect(historyRequests).toBe(1);
  expect(liveRequests).toEqual([]);
  await page.getByRole("button", { name: labels.garminApiCompare, exact: true }).click();
  const comparison = page.getByRole("table", { name: labels.garminApiCompare });
  await expect(comparison.getByRole("row", { name: new RegExp(labels.sleepDuration) })).toContainText(labels.garminApiOnlyApi);
  await expect(comparison.getByRole("row", { name: new RegExp(labels.sleepScore) })).toContainText(labels.garminApiBothMissing);
  await expect(comparison.getByRole("row", { name: new RegExp(labels.nightHrv) })).toContainText(labels.garminApiUnavailable);
  expect(liveRequests).toEqual([day]);
});

test("the owner extends an existing paused source after reviewing the additional days", async ({
  page,
}) => {
  const id = "00000000-0000-4000-8000-000000000002";
  let startDay = "2024-03-01";
  let intervalMinutes = 60;
  const requests: unknown[] = [];
  await page.route("**/api/v1/connections", (route) =>
    route.fulfill({
      json: [
        {
          id,
          kind: "garmin",
          label: "Fixture recovery",
          entity: "",
          paused: true,
          startDay,
          pending: 0,
          intervalMinutes,
          lastSuccess: null,
          lastError: null,
        },
      ],
    }),
  );
  await page.route("**/api/v1/connections/" + id + "/interval", (route) => {
    expect(route.request().method()).toBe("PUT");
    expect(route.request().postDataJSON()).toEqual({
      minutes: 5,
      expectedMinutes: 60,
    });
    intervalMinutes = 5;
    return route.fulfill({ status: 204 });
  });
  await page.route("**/api/v1/connections/" + id + "/sync", (route) => {
    const body = route.request().postDataJSON();
    requests.push(body);
    startDay = body.from;
    return route.fulfill({ json: { startDay, queued: 28 } });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  await page
    .getByText("Fixture recovery · " + labels.paused, { exact: true })
    .click();
  await page.getByText(labels.extendHistory, { exact: true }).click();
  const save = page.getByRole("button", { name: labels.saveInterval });
  const interval = page
    .locator("form")
    .filter({ has: save })
    .getByRole("spinbutton");
  await expect(save).toBeDisabled();
  await interval.fill("5");
  await save.click();
  await expect(save).toBeDisabled();
  await expect(interval).toHaveValue("5");
  await expect(
    page.getByText("Fixture recovery · " + labels.paused, { exact: true }),
  ).toBeVisible();
  const schedule = page.getByRole("button", { name: labels.scheduleHistory });
  await expect(schedule).toBeDisabled();
  await page.getByLabel(labels.earlierStartDate).fill("2024-02-01");
  await expect(
    page.getByText(labels.earlierHistoryDays.replace("{count}", "29")),
  ).toBeVisible();
  await expect(page.getByText(labels.earlierHistoryPaused)).toBeVisible();
  expect(requests).toHaveLength(0);
  await schedule.click();
  await expect(
    page.getByText(
      labels.extendedHistoryResult
        .replace("{date}", "2024-02-01")
        .replace("{count}", "28"),
    ),
  ).toBeVisible();
  expect(requests).toEqual([{ action: "extend-history", from: "2024-02-01" }]);
  await expect(page.getByLabel(labels.earlierStartDate)).toHaveAttribute(
    "max",
    "2024-01-31",
  );
});
