import labels from "../src/locales/nl.json" with { type: "json" };
import { test, expect } from "@playwright/test";
test("an offline coffee entry survives reload and synchronizes exactly once", async ({
  page,
  context,
}) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password)
    throw new Error(
      "Set LIFE_TEST_PASSWORD for an isolated test installation.",
    );
  await page.goto("/");
  await page.getByLabel(labels.ownerPassword).fill(password);
  await page.getByRole("button", { name: labels.signIn, exact: true }).click();
  await expect(
    page.getByRole("heading", { name: labels.today, exact: true }),
  ).toBeVisible();
  await page.evaluate(async () => {
    await navigator.serviceWorker.ready;
  });
  await expect
    .poll(() => page.evaluate(() => !!navigator.serviceWorker.controller))
    .toBe(true);
  await expect
    .poll(() =>
      page.evaluate(
        () => JSON.parse(localStorage.getItem("daglicht.types") ?? "[]").length,
      ),
    )
    .toBeGreaterThan(0);
  const day = await page.evaluate(() =>
    new Intl.DateTimeFormat("sv-SE", { timeZone: "Europe/Amsterdam" }).format(
      new Date(),
    ),
  );
  const list = () =>
    page.evaluate(
      async (d) =>
        (await (await fetch("/api/v1/entries?day=" + d)).json()) as {
          id: string;
          type: string;
          version: number;
        }[],
      day,
    );
  const previous = new Set((await list()).map((r) => r.id));
  await context.setOffline(true);
  await page.getByRole("button", { name: labels.myCoffee }).click();
  await expect(
    page.getByRole("button", { name: labels.oneOnDevice }),
  ).toBeVisible();
  await page.reload();
  await expect(
    page.getByRole("button", { name: labels.oneOnDevice }),
  ).toBeVisible();
  await context.setOffline(false);
  await expect(
    page.getByRole("button", { name: labels.queue, exact: true }),
  ).toBeVisible();
  const added = (await list()).filter((e) => !previous.has(e.id));
  expect(added).toHaveLength(1);
  expect(added[0].type).toBe("coffee");
  await page.reload();
  await expect(
    page.getByRole("heading", { name: labels.today, exact: true }),
  ).toBeVisible();
  expect((await list()).filter((e) => !previous.has(e.id))).toHaveLength(1);
  expect(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= window.innerWidth,
    ),
  ).toBe(true);
  await page.request.delete("/api/v1/entries/" + added[0].id, {
    headers: {
      "X-Life-Request": "1",
      "If-Match": '"' + added[0].version + '"',
    },
  });
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page.getByRole("searchbox", { name: labels.findQuestion }).fill("HRV");
  await page.getByRole("button", { name: labels.correlationQuestion }).click();
  await expect(
    page.getByText(labels.analyzedPairs, { exact: true }),
  ).toBeVisible();
  await page.getByLabel(labels.lagDays).selectOption("1");
  await page
    .getByRole("button", {
      name: labels.nightHrv + " → " + labels.restingHeartRate,
      exact: true,
    })
    .click();
  await expect(
    page.getByRole("heading", {
      name: labels.nightHrv + " → " + labels.restingHeartRate,
      exact: true,
    }),
  ).toBeVisible();
  expect(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= innerWidth,
    ),
  ).toBe(true);
  await page
    .getByRole("searchbox", { name: labels.findQuestion })
    .fill("alcohol");
  await page.getByRole("button", { name: labels.alcoholHrvQuestion }).click();
  await expect(
    page.getByText(labels.hrvDifference, { exact: true }),
  ).toBeVisible();
  await page
    .getByRole("searchbox", { name: labels.findQuestion })
    .fill("energie");
  await page
    .getByRole("button", { name: labels.weekdayEnergyQuestion })
    .click();
  await page.getByLabel(labels.timeOfDay).selectOption("morning");
  await expect(page.getByRole("table").getByRole("row")).toHaveCount(8);
  await page
    .getByRole("searchbox", { name: labels.findQuestion })
    .fill("slaapkamertemperatuur");
  await page.getByRole("button", { name: labels.temperatureQuestion }).click();
  await expect(
    page
      .getByText(labels.noBedroomSensor, { exact: true })
      .or(page.getByLabel(labels.bedroomSensor)),
  ).toBeVisible();
  expect(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= innerWidth,
    ),
  ).toBe(true);
});
