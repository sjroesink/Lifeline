import { expect, test, type BrowserContext, type Page } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

test.use({ actionTimeout: 8000 });
const headers = { "X-Life-Request": "1" };
let cookies: Awaited<ReturnType<BrowserContext["cookies"]>>;

test.beforeAll(async ({ request }) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  expect(
    (await request.post("/api/v1/login", { headers, data: { password } })).ok(),
  ).toBe(true);
  cookies = (await request.storageState()).cookies;
});

async function openJournal(page: Page) {
  await page.goto("/");
  await expect(
    page.getByRole("heading", { name: labels.today, exact: true }),
  ).toBeVisible();
  await expect
    .poll(() => page.evaluate(() => !!localStorage.getItem("daglicht.types")))
    .toBe(true);
}
test.beforeEach(async ({ context, page }) => {
  await context.addCookies(cookies);
  await openJournal(page);
});
const dialog = (page: Page) => page.getByRole("dialog");
const save = (page: Page) =>
  dialog(page).getByRole("button", { name: labels.save, exact: true }).click();
const noteText = (page: Page) =>
  dialog(page).getByRole("textbox", { name: labels.text, exact: true });
const queue = (page: Page) => page.locator("header.mast button");
async function createNote(page: Page, text: string) {
  await page.getByRole("button", { name: labels.addEntry }).click();
  await noteText(page).fill(text);
  await save(page);
  await expect(dialog(page)).toHaveCount(0);
}

test("an open offline edit follows its matching receipt and protects changes from another tab", async ({
  page,
  context,
}) => {
  const other = await context.newPage();
  await openJournal(other);
  await context.setOffline(true);
  const name = "Queued note " + crypto.randomUUID();
  await createNote(page, name);
  await other.evaluate(() => window.dispatchEvent(new Event("focus")));
  const original = (p: Page) =>
    p.getByRole("button", { name: new RegExp(name) });
  await original(page).click();
  await original(other).click();
  await noteText(other).fill(name + " revision");
  await save(other);
  await expect(dialog(other)).toHaveCount(0);
  await noteText(page).fill(name + " stale");
  await save(page);
  await expect(dialog(page).getByRole("alert")).toHaveText(
    labels.changedElsewhere,
  );
  // Open the current local revision before reconnecting.
  await other
    .getByRole("button", { name: new RegExp(name + " revision") })
    .click();
  await noteText(other).fill(name + " corrected");
  await context.setOffline(false);
  await expect(queue(other)).toHaveText(labels.queue);
  await save(page);
  await expect(dialog(page).getByRole("alert")).toHaveText(
    labels.changedElsewhere,
  );
  const patch = other.waitForResponse((r) => r.request().method() === "PATCH");
  await save(other);
  const response = await patch;
  expect(response.ok()).toBe(true);
  expect(await response.request().headerValue("If-Match")).toBe('"1"');
  await expect(dialog(other)).toHaveCount(0);
  await expect(
    other.getByRole("button", { name: new RegExp(name + " corrected") }),
  ).toBeVisible();
  await dialog(page)
    .getByRole("button", { name: labels.remove, exact: true })
    .click();
  const staleReceipt = page.waitForResponse((r) =>
    r.url().endsWith("/receipt"),
  );
  await dialog(page)
    .getByRole("button", { name: labels.deletePermanently })
    .click();
  expect((await staleReceipt).status()).toBe(412);
  await expect(noteText(page)).toHaveValue(name + " stale");
  await other.reload();
  await expect(
    other.getByRole("button", { name: new RegExp(name + " corrected") }),
  ).toBeVisible();
});

test("a full local store preserves a favorite in an editable form for retry", async ({
  page,
  context,
}) => {
  await context.setOffline(true);
  await page.evaluate(() => {
    const add = IDBObjectStore.prototype.add;
    IDBObjectStore.prototype.add = function (...args) {
      if (this.name === "outbox") {
        const { id, observedAt, recordedAt, zone } = args[0].entry;
        sessionStorage.setItem(
          "fixture-attempt",
          JSON.stringify({ id, observedAt, recordedAt, zone }),
        );
        IDBObjectStore.prototype.add = add;
        throw new DOMException(
          "Synthetic quota exhaustion",
          "QuotaExceededError",
        );
      }
      return add.apply(this, args);
    };
  });
  await page.getByRole("button", { name: labels.myCoffee }).click();
  await expect(dialog(page).getByRole("alert")).toHaveText(labels.storageFull);
  await expect(dialog(page).getByRole("spinbutton")).toHaveValue("1");
  await expect(queue(page)).toHaveText(labels.queue);
  await dialog(page).getByRole("spinbutton").fill("2");
  await save(page);
  await expect(dialog(page)).toHaveCount(0);
  await expect(queue(page)).toHaveText(labels.oneOnDevice);
  const reply = page.waitForResponse(
    (r) =>
      r.request().method() === "POST" && r.url().endsWith("/api/v1/entries"),
  );
  await context.setOffline(false);
  const stored = await reply;
  expect(stored.ok()).toBe(true);
  const attempted = await page.evaluate(() =>
    JSON.parse(sessionStorage.getItem("fixture-attempt")!),
  );
  expect(stored.request().postDataJSON()).toMatchObject({
    ...attempted,
    values: { cups: 2 },
  });
  await expect(queue(page)).toHaveText(labels.queue);
});

test("lost acknowledgement survives session expiry and replays the original entry once", async ({
  page,
  context,
}) => {
  const text = "Lost acknowledgement " + crypto.randomUUID();
  await context.setOffline(true);
  await createNote(page, text);
  await expect(queue(page)).toHaveText(labels.oneOnDevice);
  const post = /\/api\/v1\/entries$/;
  let committed = false;
  await page.route(
    post,
    async (route) => {
      const reply = await route.fetch();
      expect(reply.ok()).toBe(true);
      committed = true;
      await route.abort("failed");
    },
    { times: 1 },
  );
  await context.setOffline(false);
  await expect.poll(() => committed).toBe(true);
  await expect(page.getByText(labels.serverUnreachable)).toBeVisible();
  await expect(queue(page)).toHaveText(labels.oneOnDevice);
  await context.clearCookies();
  await page.reload();
  await expect(page.getByText(labels.pendingAtLogin + " 1")).toBeVisible();
  const replay = page.waitForResponse(
    (r) => post.test(r.url()) && r.request().method() === "POST",
  );
  await page
    .getByLabel(labels.ownerPassword)
    .fill(process.env.LIFE_TEST_PASSWORD!);
  await page.getByRole("button", { name: labels.signIn, exact: true }).click();
  const reply = await replay;
  expect(reply.ok()).toBe(true);
  const sent = reply.request().postDataJSON();
  await expect(queue(page)).toHaveText(labels.queue);
  const day = new Intl.DateTimeFormat("sv-SE", {
    timeZone: "Europe/Amsterdam",
  }).format(new Date(sent.observedAt));
  const entries = await (
    await page.request.get("/api/v1/entries?day=" + day)
  ).json();
  const matching = entries.filter(
    (e: { values: { text?: string } }) => e.values.text === text,
  );
  expect(matching).toHaveLength(1);
  expect(matching[0]).toMatchObject({ id: sent.id, version: 1 });
  expect(Date.parse(matching[0].observedAt)).toBe(Date.parse(sent.observedAt));
});
