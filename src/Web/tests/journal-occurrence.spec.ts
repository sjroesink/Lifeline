import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner reviews the inferred type and resolves competing literal filters before lookup", async ({
  page,
}) => {
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  const form = page
    .getByRole("heading", { name: labels.journalOccurrenceTitle })
    .locator("..");
  await finder.fill("Wanneer dronk ik voor het laatst koffie na 14:00?");
  await expect(form.getByRole("combobox", { name: labels.entryType, exact: true })).toHaveValue(
    "coffee",
  );
  await expect(form.getByLabel(labels.occurrenceOrder)).toHaveValue("last");
  await finder.fill("Wanneer noemde ik ‘thee’ en ‘koffie’ voor het eerst?");
  await expect(
    form.getByRole("button", { name: labels.findOccurrence }),
  ).toBeDisabled();
  await form
    .getByLabel(labels.journalSearchText)
    .fill("Synthetic absent term " + crypto.randomUUID());
  await form.getByRole("button", { name: labels.findOccurrence }).click();
  await expect(form.getByText(labels.noJournalOccurrence)).toBeVisible();
  await finder.fill("Wanneer dronk ik voor het laatst koffie na 27:00?");
  await expect(form.getByText(labels.seriesClockHelp)).toBeVisible();
  await expect(
    form.getByRole("button", { name: labels.findOccurrence }),
  ).toHaveCount(0);
});

test("first and last journal questions keep quoted dates literal and search by occurrence across years", async ({
  page,
}) => {
  const term = "Fixture gisteren %_ " + crypto.randomUUID();
  for (const observedAt of [
    "2004-10-29T12:01:00Z",
    "2013-10-29T13:00:00Z",
    "2015-10-29T13:06:00Z",
  ]) {
    const response = await page.request.post("/api/v1/entries", {
      headers: { "X-Life-Request": "1" },
      data: {
        id: crypto.randomUUID(),
        type: "note",
        typeVersion: 1,
        observedAt,
        recordedAt: new Date().toISOString(),
        zone: "America/Los_Angeles",
        values: { text: term },
      },
    });
    expect(response.ok()).toBe(true);
  }
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  const finder = page.getByRole("searchbox", { name: labels.findQuestion });
  const calls: unknown[] = [];
  page.on("request", (r) => {
    if (new URL(r.url()).pathname === "/api/v1/entries/occurrence")
      calls.push(r.postDataJSON());
  });
  await finder.fill(
    'Wanneer kwam "' + term + '" voor het eerst voor na 14:00?',
  );
  const form = page
    .getByRole("heading", { name: labels.journalOccurrenceTitle })
    .locator("..");
  await expect(form.getByLabel(labels.journalSearchText)).toHaveValue(term);
  await expect(form.getByLabel(labels.occurrenceOrder)).toHaveValue("first");
  await expect(form).toContainText(labels.journalHistoryThrough);
  expect(calls).toHaveLength(0);
  await form.getByRole("button", { name: labels.findOccurrence }).click();
  await expect(form.locator("time")).toHaveAttribute(
    "datetime",
    /^2004-10-29T12:01/,
  );
  expect(calls[0]).toEqual({
    direction: "first",
    from: null,
    to: expect.stringMatching(/^\d{4}-\d{2}-\d{2}$/),
    type: null,
    text: term,
    fromClock: "14:00",
    strictStart: true,
  });
  await finder.fill(
    'Wanneer kwam "' +
      term +
      '" voor het laatst voor na 14:00 van 2004-01-01 t/m 2014-12-31?',
  );
  await expect(form.locator("time")).toHaveCount(0);
  await form.getByRole("button", { name: labels.findOccurrence }).click();
  // The 2013 entry was at the exact cutoff and the 2015 entry is outside the period.
  await expect(form.locator("time")).toHaveAttribute(
    "datetime",
    /^2004-10-29T12:01/,
  );
  await finder.fill('Wanneer kwam "' + term + '" voor het laatst voor?');
  await form.getByRole("button", { name: labels.findOccurrence }).click();
  await expect(form.locator("time")).toHaveAttribute(
    "datetime",
    /^2015-10-29T13:06/,
  );
  await form.locator("time").click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue("2015-10-29");
  await expect(
    page.locator("button.record").filter({ hasText: term }),
  ).toBeVisible();
});
