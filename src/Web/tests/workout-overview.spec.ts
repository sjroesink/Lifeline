import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner sees only the selected sport and shares its exact workout preview with a chosen client", async ({ page }) => {
  const from = "2024-04-01", to = "2024-04-07";
  const totals = { count: 1, withDistance: 1, withDuration: 1, distanceMeters: 10000, durationSeconds: 3600, longestMeters: 10000 };
  const selection = { from, to, verifiedDays: 6 };
  const fixture = {
    method: "recorded-workouts-v1", ...selection, sport: "running", zone: "Europe/Amsterdam",
    unknownSport: 0, conflicts: 0, totals, weeks: [{ ...selection, totals }],
    sessions: [{ day: "2024-04-02", sport: "running", distanceMeters: 10000, durationSeconds: 3600 }],
  };
  await page.route(url => url.pathname === "/api/v1/analyses/workouts", async route => {
    const params = new URL(route.request().url()).searchParams;
    expect(Object.fromEntries(params)).toEqual({ from, to, sport: "running" });
    await route.fulfill({ json: fixture });
  });
  await page.route(url => url.pathname === "/api/v1/mcp/clients", route => route.fulfill({ json: ["fixture-client"] }));
  const approved: unknown[] = [];
  await page.route(url => url.pathname === "/api/v1/shares", async route => {
    approved.push(route.request().postDataJSON());
    await route.fulfill({ json: { grant: "fixture-grant" } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  const section = page.getByRole("region", { name: labels.workoutOverview });
  await expect(section.getByLabel(labels.workoutSport)).toHaveValue("running");
  await section.getByLabel(labels.periodStart).fill(from);
  await section.getByLabel(labels.periodEnd).fill(to);
  await section.getByRole("button", { name: labels.workoutLoad }).click();
  await expect(section.getByRole("row", { name: /2024-04-02 Hardlopen 10 km/ })).toBeVisible();
  await expect(section.getByText(/6 van 7 dagen/)).toBeVisible();
  await expect(section.getByRole("link", { name: labels.workoutCsv })).toHaveAttribute("href",
    "/api/v1/analyses/workouts.csv?from=2024-04-01&to=2024-04-07&sport=running");
  await section.getByText(labels.workoutShare, { exact: true }).click();
  const preview = { tool: "get_workouts", selection: "workouts", result: fixture };
  expect(JSON.parse(await section.getByLabel(labels.reportPreview).innerText())).toEqual(preview);
  expect(approved).toHaveLength(0);
  await section.getByLabel(labels.reportRecipient).selectOption("fixture-client");
  await section.getByRole("button", { name: labels.grantOnce }).click();
  await expect(section.getByLabel(labels.mcpCode)).toHaveValue("fixture-grant");
  expect(approved).toEqual([{ tool: "get_workouts", result: preview, client: "fixture-client" }]);
  await section.getByLabel(labels.workoutSport).selectOption("cycling");
  await expect(section.getByLabel(labels.reportPreview)).toHaveCount(0);
  await expect(section.getByRole("link", { name: labels.workoutCsv })).toHaveCount(0);
});
