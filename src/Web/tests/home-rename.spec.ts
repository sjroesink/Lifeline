import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner remaps only the selected sensor at the second occurrence of a local time", async ({
  page,
}) => {
  const first = {
    id: "00000000-0000-4000-8000-000000000081",
    label: "Fixture hall",
    entity: "sensor.hall",
  };
  const second = {
    id: "00000000-0000-4000-8000-000000000082",
    label: "Fixture room",
    entity: "sensor.room",
  };
  const fields = {
    kind: "ha",
    paused: true,
    intervalMinutes: 5,
    pending: 0,
    startDay: "2012-01-01",
  };
  let latest = second.entity;
  const earlierEntities: { until: string; entity: string }[] = [];
  await page.route("**/api/v1/connections", (route) =>
    route.fulfill({
      json: [
        { ...fields, ...first, earlierEntities: [] },
        { ...fields, ...second, entity: latest, earlierEntities },
      ],
    }),
  );
  await page.route(
    "**/api/v1/connections/" + second.id + "/sync",
    async (route) => {
      const body = route.request().postDataJSON();
      expect(body).toEqual({
        action: "rename",
        entity: "sensor.renamed_room",
        expectedEntity: second.entity,
        effectiveAt: "2012-10-28T01:30:00Z",
      });
      earlierEntities.push({ until: body.effectiveAt, entity: latest });
      latest = body.entity;
      await route.fulfill({ json: {} });
    },
  );
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  for (const sensor of [first, second]) {
    const summary = page.getByText(sensor.label + " · " + labels.paused, {
      exact: true,
    });
    await summary.click();
    const panel = summary.locator("..");
    await panel.getByText(labels.renamedEntityId, { exact: true }).click();
    const input = panel.getByLabel(labels.newEntityId);
    await expect(input).toHaveValue("");
    if (sensor === first) {
      await input.fill("sensor.unsaved_draft");
      continue;
    }
    await input.fill("sensor.renamed_room");
    await panel.getByLabel(labels.entityHistoryLocation).selectOption("split");
    await panel
      .getByLabel(labels.entityChangedAt, { exact: false })
      .fill("2012-10-28T02:30");
    await expect(
      panel.getByRole("button", { name: labels.reconnect }),
    ).toBeDisabled();
    await panel.getByLabel(labels.repeatedClockTime).selectOption("+01:00");
    await panel.getByRole("button", { name: labels.reconnect }).click();
    await expect(
      page.getByText(labels.currentEntity + " sensor.renamed_room"),
    ).toBeAttached();
    await panel.getByText(labels.renamedEntityId, { exact: true }).click();
    await expect(
      panel.getByText("sensor.room · " + labels.untilChange, { exact: false }),
    ).toBeVisible();
  }
  await expect(
    page
      .getByText(first.label + " · " + labels.paused, { exact: true })
      .locator("..")
      .getByLabel(labels.newEntityId),
  ).toHaveValue("sensor.unsaved_draft");
});
