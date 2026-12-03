import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner extends an existing paused source after reviewing the additional days", async ({
  page,
}) => {
  const id = "00000000-0000-4000-8000-000000000002";
  let startDay = "2024-03-01";
  let intervalMinutes = 60;
  const requests: unknown[] = [];
  await page.route("**/api/v1/connections", (route) =>
    route.fulfill({
      json: [
        {
          id,
          kind: "garmin",
          label: "Fixture recovery",
          entity: "",
          paused: true,
          startDay,
          pending: 0,
          intervalMinutes,
          lastSuccess: null,
          lastError: null,
        },
      ],
    }),
  );
  await page.route("**/api/v1/connections/" + id + "/interval", (route) => {
    expect(route.request().method()).toBe("PUT");
    expect(route.request().postDataJSON()).toEqual({
      minutes: 5,
      expectedMinutes: 60,
    });
    intervalMinutes = 5;
    return route.fulfill({ status: 204 });
  });
  await page.route("**/api/v1/connections/" + id + "/sync", (route) => {
    const body = route.request().postDataJSON();
    requests.push(body);
    startDay = body.from;
    return route.fulfill({ json: { startDay, queued: 28 } });
  });
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  await page
    .getByText("Fixture recovery · " + labels.paused, { exact: true })
    .click();
  await page.getByText(labels.extendHistory, { exact: true }).click();
  const save = page.getByRole("button", { name: labels.saveInterval });
  const interval = page
    .locator("form")
    .filter({ has: save })
    .getByRole("spinbutton");
  await expect(save).toBeDisabled();
  await interval.fill("5");
  await save.click();
  await expect(save).toBeDisabled();
  await expect(interval).toHaveValue("5");
  await expect(
    page.getByText("Fixture recovery · " + labels.paused, { exact: true }),
  ).toBeVisible();
  const schedule = page.getByRole("button", { name: labels.scheduleHistory });
  await expect(schedule).toBeDisabled();
  await page.getByLabel(labels.earlierStartDate).fill("2024-02-01");
  await expect(
    page.getByText(labels.earlierHistoryDays.replace("{count}", "29")),
  ).toBeVisible();
  await expect(page.getByText(labels.earlierHistoryPaused)).toBeVisible();
  expect(requests).toHaveLength(0);
  await schedule.click();
  await expect(
    page.getByText(
      labels.extendedHistoryResult
        .replace("{date}", "2024-02-01")
        .replace("{count}", "28"),
    ),
  ).toBeVisible();
  expect(requests).toEqual([{ action: "extend-history", from: "2024-02-01" }]);
  await expect(page.getByLabel(labels.earlierStartDate)).toHaveAttribute(
    "max",
    "2024-01-31",
  );
});
