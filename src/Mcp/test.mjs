import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { mkdtempSync, rmdirSync, unlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const url = process.env.LIFE_TEST_URL;
if (!url || !process.env.LIFE_TEST_PASSWORD)
  throw new Error(
    "Provide LIFE_TEST_URL and LIFE_TEST_PASSWORD for an isolated test installation.",
  );
if (!["127.0.0.1", "localhost", "[::1]"].includes(new URL(url).hostname))
  throw new Error("The check requires a loopback host.");
const headers = { "Content-Type": "application/json", "X-Life-Request": "1" };
const login = await fetch(new URL("/api/v1/login", url), {
  method: "POST",
  headers,
  body: JSON.stringify({ password: process.env.LIFE_TEST_PASSWORD }),
});
assert.equal(login.status, 204);
const cookie = login.headers
  .getSetCookie()
  .map((s) => s.split(";")[0])
  .join("; ");
const catalog = await fetch(new URL("/api/v1/metrics", url), { headers: { cookie } });
assert.equal(catalog.status, 200);
const sample = { tool: "list_metrics", selection: "/metrics", result: await catalog.json() };
const approval = await fetch(new URL("/api/v1/shares", url), {
  method: "POST",
  headers: { ...headers, cookie },
  body: JSON.stringify({ tool: "list_metrics", result: sample }),
});
assert.equal(approval.status, 200);
const { grant } = await approval.json();
const transport = new StdioClientTransport({
  command: process.execPath,
  args: [fileURLToPath(new URL("./server.mjs", import.meta.url))],
  env: { LIFE_BASE_URL: url },
});
const client = new Client({ name: "integration-check", version: "1" });
try {
  await client.connect(transport);
  const { tools } = await client.listTools();
  assert.equal(tools.length, 12);
  assert.match(tools.find(t => t.name === "compare_periods").description, /matched symptom and control windows/);
  assert.ok(tools.some((t) => t.name === "get_coverage"));
  assert.ok(tools.every((tool) => tool.annotations?.readOnlyHint));
  for (const { inputSchema } of tools) {
    assert.deepEqual(inputSchema.required, ["grant"]);
    const { type, minLength, maxLength } = inputSchema.properties.grant;
    assert.deepEqual({ type, minLength, maxLength }, { type: "string", minLength: 30, maxLength: 100 });
  }
  const read = await client.callTool({
    name: "list_metrics",
    arguments: { grant },
  });
  assert.deepEqual(JSON.parse(read.content[0].text), sample);
  const workoutTool = "get_workouts";
  const workoutTotals = { count: 1, withDistance: 1, withDuration: 1, distanceMeters: 10000, durationSeconds: 3600, longestMeters: 10000 };
  const workoutDates = { from: "2024-04-01", to: "2024-04-07", verifiedDays: 7 };
  const workoutReport = { tool: workoutTool, selection: "workouts", result: {
    method: "recorded-workouts-v1", sport: "running", ...workoutDates, zone: "Europe/Amsterdam", unknownSport: 0,
    conflicts: 0, totals: workoutTotals, weeks: [{ ...workoutDates, totals: workoutTotals }],
    sessions: [{ day: "2024-04-02", sport: "running", distanceMeters: 10000, durationSeconds: 3600 }],
  } };
  const workoutApproval = await fetch(new URL("/api/v1/shares", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({ tool: workoutTool, result: workoutReport }),
  });
  assert.equal(workoutApproval.status, 200);
  const workoutArgs = { grant: (await workoutApproval.json()).grant };
  assert.equal((await client.callTool({ name: "get_series", arguments: workoutArgs })).isError, true);
  const workoutResult = await client.callTool({ name: workoutTool, arguments: workoutArgs });
  assert.deepEqual(JSON.parse(workoutResult.content[0].text), workoutReport);
  assert.equal((await client.callTool({ name: workoutTool, arguments: workoutArgs })).isError, true);
  const selection = "/analyses/periods?from=2018-01-01&to=2018-01-31";
  const preview = await fetch(new URL("/api/v1" + selection, url), {
    headers: { cookie },
  });
  assert.equal(preview.status, 200);
  const report = {
    tool: "summarize_period",
    selection,
    result: await preview.json(),
  };
  assert.equal(report.result.selected.metrics.length, 4);
  for (const metric of report.result.selected.metrics)
    assert.deepEqual(Object.keys(metric).sort(), [
      "key",
      "mean",
      "median",
      "missing",
      "n",
      "unit",
    ]);
  const release = await fetch(new URL("/api/v1/shares", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({ tool: report.tool, result: report }),
  });
  assert.equal(release.status, 200);
  const code = (await release.json()).grant;
  assert.equal(
    (
      await client.callTool({
        name: "search_events",
        arguments: { grant: code },
      })
    ).isError,
    true,
  );
  const delivered = await client.callTool({
    name: report.tool,
    arguments: { grant: code },
  });
  assert.deepEqual(JSON.parse(delivered.content[0].text), report);
  const anomalySelection =
    "/analyses/anomalies?end=2018-01-31&days=30&metric=rest";
  const anomalyResponse = await fetch(
    new URL("/api/v1" + anomalySelection, url),
    { headers: { cookie } },
  );
  assert.equal(anomalyResponse.status, 200);
  const anomalies = {
    tool: "detect_anomalies",
    selection: anomalySelection,
    result: await anomalyResponse.json(),
  };
  assert.equal(anomalies.result.method, "rolling-source-mad-v1");
  assert.equal(
    ["high", "low", "typical", "missing", "insufficient", "zeroMad"].reduce(
      (total, key) => total + anomalies.result[key],
      0,
    ),
    30,
  );
  for (const [tool, preview] of [
    ["detect_anomalies", { ...anomalies, result: { ...anomalies.result, flagged: [{ day: "2018-01-31", value: 99 }] } }],
    ["summarize_period", { ...report, result: { ...report.result, selected: { ...report.result.selected, entries: [] } } }],
    ["get_coverage", []],
  ]) {
    const denied = await fetch(new URL("/api/v1/shares", url), {
      method: "POST", headers: { ...headers, cookie }, body: JSON.stringify({ tool, result: preview }),
    });
    assert.equal(denied.status, 400);
  }
  const approvalForCounts = await fetch(new URL("/api/v1/shares", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({ tool: anomalies.tool, result: anomalies }),
  });
  assert.equal(approvalForCounts.status, 200);
  const counts = await client.callTool({
    name: anomalies.tool,
    arguments: { grant: (await approvalForCounts.json()).grant },
  });
  assert.deepEqual(JSON.parse(counts.content[0].text), anomalies);
  const seriesAnomalies = { tool: anomalies.tool, selection: "series", result: {
    ...anomalies.result, method: "rolling-series-day-median-mad-v1", source: "00000000-0000-4000-8000-000000000001",
    dataset: "history", metric: "fixture.temperature", unit: "°C", excluded: 1, missing: 29,
  } };
  for (const result of [{ ...seriesAnomalies.result, excluded: 2 }, { ...seriesAnomalies.result, references: [] },
    { ...seriesAnomalies.result, context: { illnessOnDay: true, mappingChange: { previousEntity: "sensor.fixture" } } }]) {
    const denied = await fetch(new URL("/api/v1/shares", url), {
      method: "POST", headers: { ...headers, cookie },
      body: JSON.stringify({ tool: seriesAnomalies.tool, result: { ...seriesAnomalies, result } }),
    });
    assert.equal(denied.status, 400);
  }
  const seriesApproval = await fetch(new URL("/api/v1/shares", url), {
    method: "POST", headers: { ...headers, cookie },
    body: JSON.stringify({ tool: seriesAnomalies.tool, result: seriesAnomalies }),
  });
  assert.equal(seriesApproval.status, 200);
  const seriesGrant = { grant: (await seriesApproval.json()).grant };
  const deliveredSeries = await client.callTool({ name: seriesAnomalies.tool, arguments: seriesGrant });
  assert.deepEqual(JSON.parse(deliveredSeries.content[0].text), seriesAnomalies);
  assert.equal((await client.callTool({ name: seriesAnomalies.tool, arguments: seriesGrant })).isError, true);
  const pattern = {
    tool: "summarize_patterns", selection: "series-pattern", result: {
      method: "series-calendar-median-v1", source: "Fixture", dataset: "history", metric: "environment", unit: "ppm",
      from: "2024-01-01", to: "2024-01-07", zone: "Europe/Amsterdam", minimumDays: 5, band: -1,
      cells: Array.from({ length: 7 }, (_, index) => ({
        weekday: index + 1, band: -1, possible: 1, reported: 0, excluded: 0, lower: null, median: null, upper: null,
      })),
    },
  };
  const approvalForPattern = await fetch(new URL("/api/v1/shares", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({ tool: pattern.tool, result: pattern }),
  });
  assert.equal(approvalForPattern.status, 200);
  const patternArgs = { grant: (await approvalForPattern.json()).grant };
  assert.equal((await client.callTool({ name: "get_series", arguments: patternArgs })).isError, true);
  const matchingPattern = await client.callTool({ name: pattern.tool, arguments: patternArgs });
  assert.deepEqual(JSON.parse(matchingPattern.content[0].text), pattern);
  assert.equal((await client.callTool({ name: pattern.tool, arguments: patternArgs })).isError, true);
  const calendar = {
    tool: "summarize_calendar", selection: "series-calendar", result: {
      method: "calendar-series-day-median-v1", source: "Fixture", dataset: "history", metric: "environment", unit: "ppm",
      from: "2024-02-27", to: "2024-03-07", groupBy: "month", minimumDays: 5,
      buckets: [
        { from: "2024-02-27", to: "2024-02-29", possible: 3, reported: 2, excluded: 1, median: null },
        { from: "2024-03-01", to: "2024-03-07", possible: 7, reported: 6, excluded: 1, median: 405 },
      ],
    },
  };
  assert.match(tools.find(tool => tool.name === calendar.tool).description, /week, month or year/);
  const calendarApproval = await fetch(new URL("/api/v1/shares", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({ tool: calendar.tool, result: calendar }),
  });
  assert.equal(calendarApproval.status, 200);
  const calendarArgs = { grant: (await calendarApproval.json()).grant };
  assert.equal((await client.callTool({ name: pattern.tool, arguments: calendarArgs })).isError, true);
  const receivedCalendar = await client.callTool({ name: calendar.tool, arguments: calendarArgs });
  assert.deepEqual(JSON.parse(receivedCalendar.content[0].text), calendar);
  assert.equal((await client.callTool({ name: calendar.tool, arguments: calendarArgs })).isError, true);
  const pairResponse = await fetch(new URL("/api/v1/analyses/series-correlation", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({
      x: { journal: { type: "water", version: 1, field: "ml", operation: "confirmed-sum" } },
      y: { recovery: "hrv" }, end: "2018-01-31", days: 30, lag: 1,
      control: { axis: { recovery: "rest" }, onOutcomeDay: true },
    }),
  });
  assert.equal(pairResponse.status, 200);
  const { summary: { x, y, ...statistics }, adjustment } = await pairResponse.json();
  const pair = {
    tool: "compute_correlation", selection: "series-correlation",
    result: { x: "Fixture water (ml)", y: "Fixture HRV (ms)", ...statistics },
  };
  const adjustedPair = { ...pair, result: { ...pair.result, adjustment: {
    method: adjustment.method, control: "Fixture resting heart rate (bpm)", onOutcomeDay: true,
    n: adjustment.n, missingControl: adjustment.missingControl, minimumPairs: adjustment.minimumPairs,
    unadjustedRho: adjustment.unadjustedRho, adjustedRho: adjustment.adjustedRho,
  } } };
  assert.match(tools.find(tool => tool.name === pair.tool).description, /partial Spearman/);
  const approvePair = result => fetch(new URL("/api/v1/shares", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({ tool: pair.tool, result }),
  });
  const injectedControl = structuredClone(adjustedPair);
  injectedControl.result.adjustment.points = adjustment.points;
  assert.equal((await approvePair(injectedControl)).status, 400);
  for (const reviewed of [pair, adjustedPair]) {
    const pairApproval = await approvePair(reviewed);
    assert.equal(pairApproval.status, 200);
    const pairArgs = { grant: (await pairApproval.json()).grant };
    assert.equal((await client.callTool({ name: "get_series", arguments: pairArgs })).isError, true);
    const matchingPair = await client.callTool({ name: pair.tool, arguments: pairArgs });
    assert.deepEqual(JSON.parse(matchingPair.content[0].text), reviewed);
    assert.equal((await client.callTool({ name: pair.tool, arguments: pairArgs })).isError, true);
  }
  const compareTool = "compare_periods";
  const journalResponse = await fetch(new URL(
    "/api/v1/analyses/periods?from=2018-01-08&to=2018-01-14&referenceFrom=2018-01-01&referenceTo=2018-01-07" +
      "&journalType=energy&journalVersion=2&journalField=score&journalOperation=median", url), { headers: { cookie } });
  assert.equal(journalResponse.status, 200);
  const comparison = await journalResponse.json();
  const period = ({ from, to, days, metrics: [{ n, missing, median, mean }] }) => ({ from, to, days, n, missing, median, mean });
  const journal = { tool: compareTool, selection: "journal-periods", result: {
    method: comparison.method, zone: comparison.zone, minimumDays: comparison.minimumDays, label: "Fixture energy",
    aggregation: "median", unit: comparison.selected.metrics[0].unit, selected: period(comparison.selected),
    reference: period(comparison.reference), medianChange: comparison.differences[0].medianChange,
  } };
  const approveComparison = preview => fetch(new URL("/api/v1/shares", url), {
    method: "POST", headers: { ...headers, cookie }, body: JSON.stringify({ tool: compareTool, result: preview }),
  });
  const injected = structuredClone(journal);
  injected.result.selected.notes = ["Synthetic note outside the aggregate"];
  assert.equal((await approveComparison(injected)).status, 400);
  async function checkComparison(preview) {
    const approval = await approveComparison(preview);
    assert.equal(approval.status, 200);
    const args = { grant: (await approval.json()).grant };
    assert.equal((await client.callTool({ name: "search_events", arguments: args })).isError, true);
    const delivered = await client.callTool({ name: compareTool, arguments: args });
    assert.deepEqual(JSON.parse(delivered.content[0].text), preview);
    assert.equal((await client.callTool({ name: compareTool, arguments: args })).isError, true);
  }
  await checkComparison(journal);
  for (const selection of ["/analyses/periods?from=2018-01-08&to=2018-01-14&referenceFrom=2018-01-01&referenceTo=2018-01-07",
    "/analyses/compare?end=2018-01-14&days=7"]) {
    const source = await fetch(new URL("/api/v1" + selection, url), { headers: { cookie } });
    assert.equal(source.status, 200);
    const result = await source.json();
    await checkComparison({ tool: compareTool, selection, result });
    assert.equal((await approveComparison({ tool: compareTool, selection: selection.replace(/&\w+=([^&]+)$/, "&unexpected=$1"), result })).status, 400);
    if (selection.startsWith("/analyses/compare?")) {
      await checkComparison({ tool: compareTool, selection: "caffeine-sleep", result: { ...result, end: "2018-01-14", days: 7 } });
    }
  }
  assert.equal(
    (await client.callTool({ name: "list_metrics", arguments: { grant } }))
      .isError,
    true,
  );
  console.log(
    `${tools.length} read-only tools discovered. Aggregate report grants are scoped, single-use and match the approved preview.`,
  );
} finally {
  await client.close();
}

const label = "Fixture raw adapter " + crypto.randomUUID();
const credentialsUrl = new URL("/api/v1/mcp/raw-credentials", url);
const issued = await fetch(credentialsUrl, {
  method: "POST",
  headers: { ...headers, cookie },
  body: JSON.stringify({ label, days: 1 }),
});
assert.equal(issued.status, 200);
const { token } = await issued.json();
const stored = await fetch(credentialsUrl, { headers: { cookie } });
assert.equal(stored.status, 200);
const credential = (await stored.json()).find(item => item.label === label);
assert.ok(credential);
const directory = mkdtempSync(join(tmpdir(), "lifeline-mcp-fixture-"));
const keyFile = join(directory, "token");
const rawTransport = new StdioClientTransport({
  command: process.execPath,
  args: [fileURLToPath(new URL("./server.mjs", import.meta.url))],
  env: { LIFE_BASE_URL: url, LIFE_RAW_TOKEN_FILE: keyFile },
});
const rawClient = new Client({ name: "raw-integration-check", version: "1" });
async function revoke() {
  const result = await fetch(new URL(credentialsUrl.pathname + "/" + credential.id, url), {
    method: "DELETE", headers: { ...headers, cookie },
  });
  assert.equal(result.status, 204);
}
try {
  writeFileSync(keyFile, token, { mode: 0o600 });
  await rawClient.connect(rawTransport);
  const { tools } = await rawClient.listTools();
  assert.equal(tools.length, 15);
  assert.equal(tools.find(tool => tool.name === "read_raw_rows").annotations.readOnlyHint, true);
  const listing = await rawClient.callTool({ name: "list_raw_datasets", arguments: {} });
  assert.ok(JSON.parse(listing.content[0].text).datasets.some(dataset => dataset.name === "raw_records"));
  const page = await rawClient.callTool({ name: "read_raw_rows", arguments: { dataset: "entry_types", limit: 1 } });
  const result = JSON.parse(page.content[0].text);
  assert.equal(result.rows.length, 1);
  assert.ok(result.nextCursor);
  const next = await rawClient.callTool({
    name: "read_raw_rows",
    arguments: { dataset: "entry_types", limit: 1, cursor: result.nextCursor },
  });
  assert.notDeepEqual(JSON.parse(next.content[0].text).rows[0].key, result.rows[0].key);
  await revoke();
  assert.equal((await rawClient.callTool({ name: "list_raw_datasets", arguments: {} })).isError, true);
  console.log("The raw MCP adapter uses a reusable file credential, paginates results and honors revocation.");
} finally {
  await rawClient.close();
  await revoke();
  unlinkSync(keyFile);
  rmdirSync(directory);
}
