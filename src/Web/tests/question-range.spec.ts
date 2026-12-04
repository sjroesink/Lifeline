import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("local question dates reach the selected report and conflicting ranges require clarification", async ({
  page,
}) => {
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill("2024-03-31");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  const question = page.getByRole("button", { name: labels.caffeineQuestion });
  const apiCalls: URL[] = [];
  page.on("request", (r) => {
    const url = new URL(r.url());
    if (url.pathname === "/api/v1/analyses/compare") apiCalls.push(url);
  });
  // These are synthetic user queries in the interface language.
  for (const [query, start, end, days] of [
    ["Koffie vorige maand", "2024-02-01", "2024-02-29", "29"],
    ["Koffie afgelopen 14 dagen", "2024-03-18", "2024-03-31", "14"],
    ["Koffie afgelopen twee weken", "2024-03-18", "2024-03-31", "14"],
    ["Koffie 2024-03-24 t/m 2024-03-31", "2024-03-24", "2024-03-31", "8"],
    ["Espresso in februari 2024", "2024-02-01", "2024-02-29", "29"],
    ["Koffie gisteren", "2024-03-30", "2024-03-30", "1"],
    ["Koffie vorige week", "2024-03-18", "2024-03-24", "7"],
  ]) {
    const before = apiCalls.length;
    await finder.fill(query);
    await expect(finder.locator("..")).toContainText(start + " – " + end);
    expect(apiCalls.length).toBe(before);
    const reply = page.waitForResponse((r) =>
      r.url().includes("/api/v1/analyses/compare?"),
    );
    await question.click();
    expect((await reply).ok()).toBe(true);
    await expect(finder).toBeEnabled();
    expect(Object.fromEntries(apiCalls.at(-1)!.searchParams)).toEqual({
      end,
      days,
    });
  }
  for (const query of [
    "Koffie vorige maand en gisteren",
    "Koffie 2024-02-30",
    "Koffie laatste 500 dagen",
    "Koffie sinds februari",
  ]) {
    await finder.fill(query);
    await expect(page.getByText(labels.questionRangeHelp)).toBeVisible();
    await expect(question).toBeDisabled();
  }
  await finder.fill("Mijn slaapkwaliteit na koffie na 12.30 uur vorige maand");
  await question.click();
  const section = finder.locator("..");
  const cutoff = section.getByLabel(labels.caffeineCutoff, { exact: false });
  const metric = section.getByRole("combobox", { name: labels.trainingOutcome, exact: true });
  await expect(cutoff).toHaveValue("12:30");
  await expect(metric).toHaveValue("score");
  await expect(section.getByText(labels.caffeineMissingOutcome)).toBeVisible();
  expect(Object.fromEntries(apiCalls.at(-1)!.searchParams)).toEqual({
    end: "2024-02-29",
    days: "29",
    outcome: "score",
    cutoff: "12:30",
  });
  let detailCalls = 0;
  await page.route("**/api/v1/analyses/compare/nights?*", (route) => {
    const params = new URL(route.request().url()).searchParams;
    expect(Object.fromEntries(params)).toMatchObject({ end: "2024-02-29", days: "29", outcome: "score", cutoff: "12:30" });
    detailCalls++;
    return route.fulfill({ json: [
      { day: "2024-02-29", exposure: "unknown", reason: "incompleteDiary", value: 0 },
      { day: "2024-02-28", exposure: "without", reason: "without", value: null },
    ] });
  });
  await section.getByText(labels.caffeineViewNights, { exact: true }).click();
  const nightTable = section.getByRole("table", { name: labels.caffeineViewNights });
  await expect(nightTable.getByRole("row")).toHaveCount(3);
  await section.getByRole("combobox", { name: labels.caffeineGroup }).selectOption("unknown");
  await expect(nightTable.getByRole("row")).toHaveCount(2);
  await expect(nightTable.getByRole("cell", { name: "0", exact: true })).toBeVisible();
  await expect(nightTable.getByText(labels.caffeineIncompleteDiary)).toBeVisible();
  expect(detailCalls).toBe(1);
  await section.getByText(labels.shareCaffeineReport, { exact: true }).click();
  const preview = JSON.parse(
    await section.getByLabel(labels.reportPreview).innerText(),
  );
  expect(preview).toMatchObject({
    tool: "compare_periods",
    result: {
      end: "2024-02-29",
      days: 29,
      outcome: "score",
      unit: "points",
      cutoff: "12:30",
    },
  });
  expect(preview.result).not.toHaveProperty("nights");
  expect(JSON.stringify(preview)).not.toContain("incompleteDiary");
  await finder.fill("Slaapscore na cafeïne na 12:00 of na 15:00");
  await question.click();
  await expect(cutoff).toHaveValue("");
  await expect(section.getByText(labels.caffeineTimeHelp)).toBeVisible();
  const response = page.waitForResponse(
    (r) => new URL(r.url()).searchParams.get("cutoff") === "13:15",
  );
  await cutoff.fill("13:15");
  expect((await response).ok()).toBe(true);
  const previous = apiCalls.length;
  await finder.fill("Mijn slaapduur en slaapscore na koffie na 12 uur");
  await question.click();
  await expect(cutoff).toHaveValue("12:00");
  await expect(metric).toHaveValue("");
  await expect(section.getByText(labels.caffeineOutcomeHelp)).toBeVisible();
  expect(apiCalls).toHaveLength(previous);
});

test("the default caffeine groups open the underlying night from a small sample", async ({ page }) => {
  await page.route("**/api/v1/analyses/compare/nights?*", (route) => {
    const query = new URL(route.request().url()).searchParams;
    expect(query.get("cutoff")).toBe("14:00");
    const day = query.get("end")!;
    return route.fulfill({ json: [{ day, exposure: "late", reason: "late", value: 25200 }] });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.insights, exact: true }).click();
  await page.getByText(labels.caffeineViewNights, { exact: true }).click();
  const table = page.getByRole("table", { name: labels.caffeineViewNights });
  await expect(table.getByRole("cell", { name: "420 min" })).toBeVisible();
  const date = table.getByRole("button");
  const day = await date.innerText();
  await date.click();
  await expect(page.getByRole("dialog")).toContainText(day);
  await expect(page.getByRole("heading", { name: labels.nightDetails })).toBeVisible();
});
