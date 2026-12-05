import { expect, test, type BrowserContext } from "@playwright/test";
import { Temporal } from "@js-temporal/polyfill";
import labels from "../src/locales/nl.json" with { type: "json" };
import journal from "../../Host/Locales/nl.json" with { type: "json" };

test.use({ timezoneId: "America/Los_Angeles" });
const headers = { "X-Life-Request": "1" };

test("an overnight symptom carries through the repeated hour offline and a midnight correction removes the next day", async ({ page, context }) => {
  const first = "2017-10-28", second = "2017-10-29";
  const name = "Overnight fixture " + crypto.randomUUID();
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  const date = page.getByLabel(labels.timelineDate);
  await date.fill(first);
  await page.getByRole("button", { name: labels.addEntry }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel(labels.entryType).selectOption("symptom");
  await context.setOffline(true);
  await dialog.getByLabel(labels.eventTime + " · Europe/Amsterdam").fill(first + "T23:40");
  await dialog.getByRole("textbox", { name: journal.Symptom, exact: true }).fill(name);
  await dialog.getByRole("spinbutton").fill("3");
  const end = dialog.getByRole("group", { name: new RegExp(journal["End time"]) });
  await end.locator('input[type="datetime-local"]').fill(second + "T02:10");
  await end.getByLabel(labels.repeatedClockTime).selectOption("+01:00");
  const save = dialog.getByRole("button", { name: labels.save, exact: true });
  await save.click();
  await expect(dialog).toHaveCount(0);
  const row = page.getByRole("button", { name: new RegExp(name) });
  await expect(row).toBeVisible();
  await date.fill(second);
  await expect(row).toContainText(labels.entryStartedOn + " " + first);
  await expect(row.locator("..")).toContainText(labels.onDevice);
  await date.fill("2017-10-30");
  await expect(row).toHaveCount(0);
  await date.fill(second);
  await context.setOffline(false);
  await expect(page.locator("header.mast button")).toHaveText(labels.queue);
  await expect(row).toBeVisible();
  await row.click();
  await expect(end.getByLabel(labels.repeatedClockTime)).toHaveValue("+01:00");
  await end.locator('input[type="datetime-local"]').fill(second + "T00:00");
  await save.click();
  await expect(dialog).toHaveCount(0);
  await expect(row).toHaveCount(0);
  await date.fill(first);
  await expect(row).toBeVisible();
});
let cookies: Awaited<ReturnType<BrowserContext["cookies"]>>;
test.beforeAll(async ({ request }) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  expect(
    (await request.post("/api/v1/login", { headers, data: { password } })).ok(),
  ).toBe(true);
  cookies = (await request.storageState()).cookies;
});
test.beforeEach(async ({ context }) => {
  await context.addCookies(cookies);
});

test("a symptom end keeps its original wording until replaced and a repeated symptom starts open", async ({
  page,
}) => {
  const day = "2024-10-27";
  const id = crypto.randomUUID();
  const name = "Interval fixture " + id;
  const legacyEnd = day + "T02:40";
  const types = await (await page.request.get("/api/v1/entry-types")).json();
  const fields = types.find(
    (type: { key: string }) => type.key === "symptom",
  ).fields;
  const endLabel =
    fields.find((field: { key: string }) => field.key === "end").label +
    " " +
    labels.optional;
  expect(
    (
      await page.request.post("/api/v1/entries", {
        headers,
        data: {
          id,
          type: "symptom",
          typeVersion: 1,
          observedAt: day + "T00:00:00Z",
          recordedAt: day + "T02:00:00Z",
          zone: "Europe/Amsterdam",
          values: { name, severity: 2, end: legacyEnd },
        },
      })
    ).ok(),
  ).toBe(true);
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const row = page.getByRole("button", { name: new RegExp(name) });
  const dialog = page.getByRole("dialog");
  const save = dialog.getByRole("button", { name: labels.save, exact: true });
  const field = dialog.getByRole("group", { name: endLabel, exact: true });
  const clock = field.locator('input[type="datetime-local"]');
  const storedEnd = async () => {
    const records = await (
      await page.request.get("/api/v1/entries?day=" + day)
    ).json();
    return records.find((r: { id: string }) => r.id === id).values.end;
  };
  let holdTimelineRefresh = false;
  let releaseTimelineRefresh!: () => void;
  const timelineRefresh = new Promise<void>((resolve) => {
    releaseTimelineRefresh = resolve;
  });
  await page.route(
    (url) => url.pathname === "/api/v1/entries" &&
      url.searchParams.get("includeOngoing") === "true",
    async (route) => {
      if (holdTimelineRefresh) await timelineRefresh;
      await route.continue();
    },
  );
  await row.click();
  await expect(field).toContainText(legacyEnd);
  await dialog.getByRole("spinbutton").fill("3");
  holdTimelineRefresh = true;
  try {
    await save.click();
    await expect(dialog).toHaveCount(0);
    expect(await storedEnd()).toBe(legacyEnd);
    await row.click();
    await expect(dialog.getByRole("spinbutton")).toHaveValue("3");
    await field.getByRole("button", { name: labels.replaceStoredTime }).click();
    await expect(clock).toHaveValue(legacyEnd);
    await clock.fill("2024-03-31T02:40");
    await save.click();
    await expect(field.getByText(labels.skippedClockTime)).toBeVisible();
    expect(await storedEnd()).toBe(legacyEnd);
    await clock.fill(legacyEnd);
    await field.getByLabel(labels.repeatedClockTime).selectOption("+01:00");
    await save.click();
    await expect(dialog).toHaveCount(0);
  } finally {
    holdTimelineRefresh = false;
    releaseTimelineRefresh();
  }
  expect(await storedEnd()).toBe(day + "T01:40:00Z");
  await row.click();
  await expect(clock).toHaveValue(legacyEnd);
  await expect(field.getByLabel(labels.repeatedClockTime)).toHaveValue(
    "+01:00",
  );
  await dialog.getByRole("button", { name: labels.close }).click();
  await page
    .locator("article")
    .filter({ has: row })
    .getByRole("button", { name: labels.repeat })
    .click();
  await expect(clock).toHaveValue("");
});

test("a travelling owner can correct either repeated minute in the entry zone", async ({
  page,
}) => {
  const id = crypto.randomUUID();
  const text = "Travel fixture " + id;
  const day = "2023-10-29";
  const observedAt = day + "T01:30:45.123456Z";
  const recordedAt = "2023-10-31T12:15:12Z";
  expect(
    (
      await page.request.post("/api/v1/entries", {
        headers,
        data: {
          id,
          type: "note",
          typeVersion: 1,
          observedAt,
          recordedAt,
          zone: "Europe/Amsterdam",
          values: { text },
        },
      })
    ).ok(),
  ).toBe(true);
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const row = page.getByRole("button", { name: new RegExp(text) });
  const dialog = page.getByRole("dialog");
  const clock = dialog.getByLabel(labels.eventTime + " · Europe/Amsterdam");
  const occurrence = dialog.getByLabel(labels.repeatedClockTime);
  const save = dialog.getByRole("button", { name: labels.save, exact: true });
  const patch = () =>
    page.waitForRequest(
      (r) => r.method() === "PATCH" && r.url().endsWith("/entries/" + id),
    );
  await row.click();
  await expect(clock).toHaveValue(day + "T02:30");
  await expect(occurrence).toHaveValue("+01:00");
  const registered = await dialog.locator("time").getAttribute("datetime");
  expect(Date.parse(registered!)).toBe(Date.parse(recordedAt));
  await dialog
    .getByRole("textbox", { name: labels.text, exact: true })
    .fill(text + " edited");
  const unchanged = patch();
  await save.click();
  expect(
    Temporal.Instant.from(
      (await unchanged).postDataJSON().observedAt,
    ).toString(),
  ).toBe(observedAt);
  await expect(dialog).toHaveCount(0);

  await row.click();
  await clock.fill("2023-03-26T02:15");
  await expect(dialog.getByText(labels.skippedClockTime)).toBeVisible();
  await save.click();
  await expect(clock).toBeFocused();
  expect(
    await clock.evaluate(
      (input) => (input as HTMLInputElement).validity.customError,
    ),
  ).toBe(true);
  await clock.fill(day + "T02:15");
  await expect(occurrence).toHaveValue("");
  await occurrence.selectOption("+02:00");
  const corrected = patch();
  await save.click();
  expect((await corrected).postDataJSON()).toMatchObject({
    observedAt: day + "T00:15:00Z",
    zone: "Europe/Amsterdam",
  });
  await expect(dialog).toHaveCount(0);
  await row.click();
  await expect(occurrence).toHaveValue("+02:00");
  await occurrence.selectOption("+01:00");
  await save.click();
  await expect(dialog).toHaveCount(0);
  const entries = await (
    await page.request.get("/api/v1/entries?day=" + day)
  ).json();
  const result = entries.find((entry: { id: string }) => entry.id === id);
  expect(Date.parse(result.observedAt)).toBe(Date.parse(day + "T01:15:00Z"));
  expect(Date.parse(result.recordedAt)).toBe(Date.parse(recordedAt));
  expect(result.version).toBe(4);
});

test("an offline backdated note uses the selected timeline day and synchronizes its chosen occurrence", async ({
  page,
  context,
}) => {
  const day = "2019-10-27";
  const text = "Offline clock fixture " + crypto.randomUUID();
  await page.goto("/");
  await page.getByRole("button", { name: labels.addEntry }).click();
  const dialog = page.getByRole("dialog");
  await expect(
    dialog.getByLabel(labels.eventTime + " · America/Los_Angeles"),
  ).toBeVisible();
  await dialog.getByRole("button", { name: labels.close }).click();
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  await context.setOffline(true);
  await page.getByRole("button", { name: labels.addEntry }).click();
  const clock = dialog.getByLabel(labels.eventTime + " · Europe/Amsterdam");
  expect((await clock.inputValue()).slice(0, 10)).toBe(day);
  await clock.fill(day + "T02:25");
  await dialog.getByLabel(labels.repeatedClockTime).selectOption("+01:00");
  await dialog
    .getByRole("textbox", { name: labels.text, exact: true })
    .fill(text);
  await dialog.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(dialog).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: new RegExp(text) }),
  ).toBeVisible();
  await context.setOffline(false);
  await expect(page.locator("header.mast button")).toHaveText(labels.queue);
  const rows = await (
    await page.request.get("/api/v1/entries?day=" + day)
  ).json();
  const matches = rows.filter(
    (entry: { values: { text?: string } }) => entry.values.text === text,
  );
  expect(matches).toHaveLength(1);
  expect(matches[0].zone).toBe("Europe/Amsterdam");
  expect(Date.parse(matches[0].observedAt)).toBe(
    Date.parse(day + "T01:25:00Z"),
  );
});
