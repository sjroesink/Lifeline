import { expect, test } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

test("local question dates reach the selected report and conflicting ranges require clarification", async ({
  page,
}) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  expect(
    (
      await page.request.post("/api/v1/login", {
        headers: { "X-Life-Request": "1" },
        data: { password },
      })
    ).ok(),
  ).toBe(true);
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
});
