import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { z } from "zod";

const base = new URL(process.env.LIFE_BASE_URL || "http://127.0.0.1:5080");
if (
  base.protocol !== "https:" &&
  !(
    base.protocol === "http:" &&
    ["localhost", "127.0.0.1", "[::1]"].includes(base.hostname)
  )
)
  throw new Error("Use a private HTTPS endpoint or loopback HTTP.");
const tools = {
  list_metrics: "Available metrics, units and date ranges.",
  get_coverage:
    "Import coverage counts for one approved source and date range, including empty, unsupported and missing days.",
  get_series: "Measured values for one series on a selected day.",
  search_events: "One reviewed page of journal events from the selected period and filters, with field values when approved.",
  compare_periods:
    "Compare sleep and recovery across two calendar periods, or compare the owner's selected caffeine exposure groups.",
  compute_correlation: "Lagged Spearman rank correlation with coverage.",
  detect_anomalies:
    "Counts of unusually high, low and typical days against the preceding 28 days from the same source, with coverage counts.",
  analyze_experiment: "Compare baseline and intervention phases for the selected personal experiment outcome.",
  summarize_period:
    "An approved period summary of sleep and recovery, or a selected measurement-series statistic with units, time filters and coverage counts.",
};
const server = new McpServer({ name: "daglicht", version: "0.1.0" });
for (const [name, description] of Object.entries(tools)) {
  server.registerTool(
    name,
    {
      description:
        description +
        " The owner must review and release the exact result for each request in Settings.",
      inputSchema: { grant: z.string().min(30).max(100) },
      annotations: { readOnlyHint: true, openWorldHint: false },
    },
    async ({ grant }) => {
      const reply = await fetch(new URL("/api/v1/shares/redeem", base), {
        method: "POST",
        redirect: "error",
        headers: { "Content-Type": "application/json", "X-Life-Request": "1" },
        body: JSON.stringify({ tool: name, grant }),
        signal: AbortSignal.timeout(10000),
      });
      if (!reply.ok)
        return {
          isError: true,
          content: [
            {
              type: "text",
              text: "This grant has expired, has been revoked, or belongs to another tool.",
            },
          ],
        };
      return { content: [{ type: "text", text: await reply.text() }] };
    },
  );
}
await server.connect(new StdioServerTransport());
