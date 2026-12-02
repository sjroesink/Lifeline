import { expect, test as base, type APIRequestContext } from "@playwright/test";

type OwnerState = Awaited<ReturnType<APIRequestContext["storageState"]>>;

export const test = base.extend<{}, { ownerState: OwnerState }>({
  ownerState: [async ({ playwright }, use, worker) => {
    const password = process.env.LIFE_TEST_PASSWORD;
    if (!password) throw new Error("Provide the isolated installation password.");
    const request = await playwright.request.newContext({ baseURL: worker.project.use.baseURL });
    try {
      expect((await request.post("/api/v1/login", {
        headers: { "X-Life-Request": "1" }, data: { password },
      })).ok()).toBe(true);
      await use(await request.storageState());
    } finally {
      await request.dispose();
    }
  }, { scope: "worker" }],
  storageState: async ({ ownerState }, use) => { await use(ownerState); },
});
export { expect };
