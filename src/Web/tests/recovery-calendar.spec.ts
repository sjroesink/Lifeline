import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner sees elapsed and overlapping days and can isolate a watch in the recovery calendar", async ({
  page,
}) => {
  const watch = "00000000-0000-4000-8000-000000000057";
  await page.route("**/api/v1/analyses/recovery-year?*", async (route) => {
    const query = new URL(route.request().url()).searchParams;
    if (query.get("year") !== "2012") return route.continue();
    const source = query.get("source");
    const months = Array.from({ length: 12 }, (_, i) => {
      const month = i + 1;
      const elapsed = new Date(Date.UTC(2012, month, 0)).getUTCDate();
      const available = month === 2 ? (source === watch ? 5 : 4) : 0;
      const overlapping = month === 2 && !source ? 1 : 0;
      return {
        month,
        coverage: {
          elapsed,
          available,
          overlapping,
          missing: elapsed - available - overlapping,
          median: available >= 5 ? 420 : null,
        },
      };
    });
    const feb = months[1].coverage;
    await route.fulfill({
      json: {
        year: 2012,
        metric: "sleep",
        source,
        sources: [{ id: watch, label: "Fixture watch" }],
        through: "2012-12-31",
        unit: "min",
        minimumDays: 5,
        months,
        total: {
          ...feb,
          elapsed: 366,
          missing: 366 - feb.available - feb.overlapping,
        },
      },
    });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  const panel = page
    .getByRole("heading", { name: labels.recoveryYear })
    .locator("..");
  await panel.getByText(labels.viewMonthlyRecovery).click();
  await expect(panel.getByRole("table")).toBeVisible();
  await panel
    .getByRole("combobox", { name: labels.year, exact: true })
    .selectOption("2012");
  const feb = panel.getByRole("rowheader", { name: "februari" }).locator("..");
  await expect(feb).toContainText("4 / 29");
  await expect(feb).toContainText("1 " + labels.daysWithSourceOverlap);
  await expect(feb).toContainText("—");
  await panel
    .getByRole("combobox", { name: labels.source, exact: true })
    .selectOption(watch);
  await expect(feb).toContainText("420 min");
  await expect(feb).toContainText("5 / 29");
  await expect(
    panel.getByRole("rowheader", { name: "2012" }).locator(".."),
  ).toContainText("5 / 366");
});
