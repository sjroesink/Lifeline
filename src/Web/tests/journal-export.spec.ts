import { randomUUID } from "node:crypto";
import { readFile } from "node:fs/promises";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner downloads the chosen journal days and the complete journal separately", async ({ page }) => {
  const [selected, outside] = [randomUUID(), randomUUID()];
  const headers = { "X-Life-Request": "1" };
  for (const [id, observedAt] of [[selected, "2008-05-01T22:15:00Z"], [outside, "2008-05-02T22:15:00Z"]]) {
    const saved = await page.request.post("/api/v1/entries", { headers, data: {
      id, type: "note", typeVersion: 1, zone: "Europe/Amsterdam", observedAt,
      recordedAt: "2008-05-04T10:00:00Z", values: { text: "Fixture — café" },
    } });
    expect(saved.ok()).toBe(true);
  }
  await page.setViewportSize({ width: 390, height: 780 });
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  await page.getByText(labels.journalExport, { exact: true }).click();
  const panel = page.getByText(labels.journalExport, { exact: true }).locator("..");
  await panel.getByLabel(labels.periodStart).fill("2008-05-02");
  await panel.getByLabel(labels.periodEnd).fill("2008-05-01");
  const rangeButton = panel.getByRole("button", { name: labels.journalExportRange });
  await expect(rangeButton).toBeDisabled();
  await panel.getByLabel(labels.periodEnd).fill("2008-05-02");
  const ranged = page.waitForEvent("download");
  await rangeButton.click();
  const file = await ranged;
  expect(file.suggestedFilename()).toBe("lifeline-journal-2008-05-02-2008-05-02.json");
  const report = JSON.parse(await readFile(await file.path(), "utf8"));
  expect(report).toMatchObject({
    format: "lifeline-journal-1", reportingZone: "Europe/Amsterdam", from: "2008-05-02", to: "2008-05-02",
  });
  expect(report.types).toEqual(expect.arrayContaining([expect.objectContaining({ key: "note", version: 1 })]));
  expect(report.entries).toEqual(expect.arrayContaining([
    expect.objectContaining({ id: selected, type: "note", values: { text: "Fixture — café" }, hasPhoto: false }),
  ]));
  expect(report.entries.some((entry: { id: string }) => entry.id === outside)).toBe(false);
  expect(report).not.toHaveProperty("points");

  const full = page.waitForEvent("download");
  await panel.getByRole("link", { name: labels.journalExportAll }).click();
  const fullFile = await full;
  expect(fullFile.suggestedFilename()).toBe("lifeline-journal.json");
  const all = JSON.parse(await readFile(await fullFile.path(), "utf8"));
  expect(all.from).toBeNull();
  expect(all.entries).toEqual(expect.arrayContaining([
    expect.objectContaining({ id: selected }),
    expect.objectContaining({ id: outside }),
  ]));
});
