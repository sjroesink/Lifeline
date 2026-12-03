import { expect, test as base, type BrowserContext } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

type OwnerState = Awaited<ReturnType<BrowserContext["storageState"]>>;

export const test = base.extend<{}, { ownerState: OwnerState }>({
  ownerState: [async ({ browser }, use, worker) => {
    const password = process.env.LIFE_TEST_PASSWORD;
    if (!password) throw new Error("Provide the isolated installation password.");
    const context = await browser.newContext({ baseURL: worker.project.use.baseURL });
    let state: OwnerState;
    try {
      const page = await context.newPage();
      await page.goto("/");
      await page.getByLabel(labels.ownerPassword).fill(password);
      await page.getByRole("button", { name: labels.signIn, exact: true }).click();
      await expect(page.getByRole("heading", { name: labels.today, exact: true })).toBeVisible();
      state = await context.storageState();
    } finally {
      await context.close();
    }
    await use(state);
  }, { scope: "worker" }],
  storageState: async ({ ownerState }, use) => { await use(ownerState); },
});
export { expect };
