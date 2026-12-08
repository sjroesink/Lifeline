import { readFileSync } from "node:fs";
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
const tools = JSON.parse(readFileSync(new URL("./tools.json", import.meta.url), "utf8"));
const rawTools = JSON.parse(readFileSync(new URL("./raw-tools.json", import.meta.url), "utf8"));
const server = new McpServer({ name: "daglicht", version: "0.1.0" });
for (const [name, description] of Object.entries(tools)) {
  server.registerTool(
    name,
    {
      description:
        description +
        " The owner reviews the exact result in Lifeline and issues a single-use grant.",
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
const rawTokenFile = process.env.LIFE_RAW_TOKEN_FILE;
if (rawTokenFile) {
  for (const [name, definition] of Object.entries(rawTools)) {
    server.registerTool(
      name,
      {
        description: definition.description,
        inputSchema: z.fromJSONSchema(definition.inputSchema),
        annotations: { readOnlyHint: true, openWorldHint: false, destructiveHint: false },
      },
      async (arguments_) => {
        let token;
        try {
          token = readFileSync(rawTokenFile, "utf8").trim();
        } catch {
          return rawError("The Lifeline credential file could not be read.");
        }
        if (!/^[0-9A-Fa-f]{64}$/.test(token))
          return rawError("The Lifeline credential file does not contain a valid key.");
        const reply = await fetch(new URL("/api/v1/shares/redeem", base), {
          method: "POST",
          redirect: "error",
          headers: {
            "Authorization": "Bearer " + token,
            "Content-Type": "application/json",
            "X-Life-Request": "1",
          },
          body: JSON.stringify({ tool: name, arguments: arguments_ }),
          signal: AbortSignal.timeout(20000),
        });
        if (reply.status === 401)
          return rawError("The Lifeline credential is invalid, expired or revoked.");
        if (reply.status === 400)
          return rawError((await reply.json()).error ?? "The raw-data request was rejected.");
        if (!reply.ok) return rawError("The Lifeline raw-data request failed.");
        return { content: [{ type: "text", text: await reply.text() }] };
      },
    );
  }
}

function rawError(text) {
  return { isError: true, content: [{ type: "text", text }] };
}

await server.connect(new StdioServerTransport());
