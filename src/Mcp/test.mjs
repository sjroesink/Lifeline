import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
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
const sample = { result: [], selection: "synthetic MCP check" };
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
  assert.equal(tools.length, 10);
  assert.match(tools.find(t => t.name === "compare_periods").description, /matched symptom and control windows/);
  assert.ok(tools.some((t) => t.name === "get_coverage"));
  assert.ok(tools.every((tool) => tool.annotations?.readOnlyHint));
  const read = await client.callTool({
    name: "list_metrics",
    arguments: { grant },
  });
  assert.deepEqual(JSON.parse(read.content[0].text), sample);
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
  const pairResponse = await fetch(new URL("/api/v1/analyses/series-correlation", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({
      x: { journal: { type: "water", version: 1, field: "ml", operation: "confirmed-sum" } },
      y: { recovery: "hrv" }, end: "2018-01-31", days: 30, lag: 1,
    }),
  });
  assert.equal(pairResponse.status, 200);
  const { summary: { x, y, ...statistics } } = await pairResponse.json();
  const pair = {
    tool: "compute_correlation", selection: "series-correlation",
    result: { x: "Fixture water (ml)", y: "Fixture HRV (ms)", ...statistics },
  };
  const pairApproval = await fetch(new URL("/api/v1/shares", url), {
    method: "POST",
    headers: { ...headers, cookie },
    body: JSON.stringify({ tool: pair.tool, result: pair }),
  });
  assert.equal(pairApproval.status, 200);
  const pairArgs = { grant: (await pairApproval.json()).grant };
  assert.equal((await client.callTool({ name: "get_series", arguments: pairArgs })).isError, true);
  const matchingPair = await client.callTool({ name: pair.tool, arguments: pairArgs });
  assert.deepEqual(JSON.parse(matchingPair.content[0].text), pair);
  assert.equal((await client.callTool({ name: pair.tool, arguments: pairArgs })).isError, true);
  assert.equal(
    (await client.callTool({ name: "list_metrics", arguments: { grant } }))
      .isError,
    true,
  );
  console.log(
    "Ten read-only tools discovered. Aggregate report grants are scoped, single-use and match the approved preview.",
  );
} finally {
  await client.close();
}
