import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("a daily baseline allows resolving overlapping watches and displays sleep in minutes", async ({
  page,
}) => {
  const day = "2011-03-29";
  const first = "00000000-0000-4000-8000-000000000001";
  const second = "00000000-0000-4000-8000-000000000002";
  const references = Array.from({ length: 14 }, (_, i) => ({
    day: "2011-03-" + String(i + 1).padStart(2, "0"),
    value: 24000,
  }));
  await page.route("**/api/v1/analyses/baseline?*", (route) => {
    const params = new URL(route.request().url()).searchParams;
    expect(params.get("day")).toBe(day);
    expect(params.get("metric")).toBe("sleep");
    const selected = params.get("source");
    expect([null, first]).toContain(selected);
    return route.fulfill({
      json: {
        day,
        metric: "sleep",
        unit: "s",
        method: "prior-28d-source-mad-v3",
        sources: [
          { id: first, label: "Fixture watch A" },
          { id: second, label: "Fixture watch B" },
        ],
        source: selected,
        references: selected ? references : [],
        count: selected ? 14 : 0,
        median: selected ? 24000 : null,
        value: selected ? 25200 : null,
        mad: selected ? 0 : null,
        robustZ: null,
      },
    });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.insights, exact: true })
    .click();
  await page
    .getByRole("searchbox", { name: labels.findQuestion })
    .fill("slaapduur " + day);
  await page.getByRole("button", { name: labels.heartQuestion }).click();
  const report = page
    .getByRole("heading", { name: labels.personalBaseline })
    .locator("..");
  await expect(
    report.getByRole("combobox", { name: labels.metric }),
  ).toHaveValue("sleep");
  await expect(
    report.getByText(labels.noUniqueReading, { exact: false }),
  ).toBeVisible();
  await report
    .getByRole("combobox", { name: labels.source, exact: true })
    .selectOption(first);
  await expect(report.getByText("420 min", { exact: true })).toBeVisible();
  await expect(report.getByText("14 / 28", { exact: true })).toBeVisible();
  await report.getByText(labels.viewReferenceDays).click();
  await expect(report.getByRole("table").getByRole("row")).toHaveCount(15);
  await expect(report.getByRole("table").getByRole("row").last()).toContainText(
    "400 min",
  );
});
