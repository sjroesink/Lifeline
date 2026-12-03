import { randomUUID } from "node:crypto";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("a local journal question sums cups, filters a choice and shares only the reviewed aggregate", async ({
  page,
}) => {
  const headers = { "X-Life-Request": "1" };
  const variants = await (await page.request.get("/api/v1/entry-types")).json();
  const coffee = variants.find((t: { key: string }) => t.key === "coffee");
  const kinds = coffee.fields.find((f: { key: string }) => f.key === "kind")
    .options as string[];
  const ids = [];
  for (const [time, cups, kind] of [
    ["14:00", 4, kinds[1]],
    ["14:01", 2, kinds[1]],
    ["16:10", 1.5, kinds[1]],
    ["17:00", 2, kinds[0]],
  ] as const) {
    const id = randomUUID();
    ids.push(id);
    const entry = {
      id,
      type: "coffee",
      typeVersion: coffee.version,
      observedAt: "2007-11-07T" + time + ":00+01:00",
      recordedAt: new Date().toISOString(),
      zone: "Europe/Amsterdam",
      values: { cups, kind },
    };
    expect(
      (
        await page.request.post("/api/v1/entries", { headers, data: entry })
      ).ok(),
    ).toBe(true);
  }
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  const query =
    "Hoeveel koppen cafeïnevrije koffie na 14 uur in november 2007?";
  const calls: URL[] = [];
  page.on("request", (r) => {
    const url = new URL(r.url());
    if (url.pathname === "/api/v1/entries/summary") calls.push(url);
  });
  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  await finder.fill(query);
  const form = page
    .getByRole("heading", { name: labels.journalTotalTitle })
    .locator("..");
  await expect(
    form.getByRole("combobox", { name: labels.journalTotalCalculation }),
  ).toHaveValue("sum/cups");
  await expect(
    form.getByRole("combobox", { name: labels.journalTotalFilter }),
  ).toHaveValue(JSON.stringify(["kind", kinds[1]]));
  expect(calls).toHaveLength(0);
  await form
    .getByRole("button", { name: labels.journalTotalCalculate })
    .click();
  await expect(form.locator("dd").first()).toHaveText(
    "3,5 " + coffee.fields[0].label,
  );
  expect(Object.fromEntries(calls[0].searchParams)).toEqual({
    type: "coffee",
    version: String(coffee.version),
    from: "2007-11-01",
    to: "2007-11-30",
    fromClock: "14:00",
    strictStart: "true",
    field: "cups",
    choice: "kind",
    value: kinds[1],
  });
  await form.getByText(labels.journalTotalShare, { exact: true }).click();
  const preview = await form.getByLabel(labels.reportPreview).innerText();
  expect(JSON.parse(preview)).toMatchObject({
    tool: "summarize_period",
    result: { total: "3.5", entries: 2, daysWithEntries: 1 },
  });
  expect(preview).not.toContain(query);
  for (const id of ids) expect(preview).not.toContain(id);
  await form
    .getByRole("combobox", { name: labels.journalTotalCalculation })
    .selectOption("count");
  await expect(form.locator("dl")).toHaveCount(0);
  await form
    .getByRole("button", { name: labels.journalTotalCalculate })
    .click();
  await expect(form.locator("dd").first()).toHaveText("2");
});
