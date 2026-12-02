import { execFileSync } from "node:child_process";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { expect, test } from "./owner";

test("the release host reproduces the owner client's TypeScript contract", async ({
  request,
}) => {
  const response = await request.get("/api/v1/openapi/v1.json");
  expect(response.ok()).toBe(true);
  const directory = await mkdtemp(join(tmpdir(), "lifeline-contract-"));
  try {
    const schema = join(directory, "owner.json");
    await writeFile(schema, await response.body());
    execFileSync(process.execPath, [
      "node_modules/openapi-typescript/bin/cli.js",
      "--alphabetize",
      "--default-non-nullable",
      "false",
      "--check",
      "-o",
      "src/owner-api.d.ts",
      schema,
    ]);
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
});
