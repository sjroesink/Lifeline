import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner sees backup age and the date of the independently tested snapshot", async ({
  page,
}) => {
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  const toggle = page.getByText(labels.backupAndRecovery, { exact: true });
  await toggle.click();
  const panel = toggle.locator("..");
  await expect(panel.getByText(labels.backupNotReported)).toBeVisible();
  await expect(panel.getByText(labels.restoreNotReported)).toBeVisible();
  await toggle.click();
  const lastBackupAt = "2024-06-11T08:00:00Z";
  const lastVerifiedRestoreAt = "2024-06-09T08:00:00Z";
  const verifiedSnapshotAt = "2024-06-07T08:00:00Z";
  await page.route("**/api/v1/maintenance/backup-status", (route) =>
    route.fulfill({
      json: {
        checkedAt: "2024-06-11T11:00:00Z",
        lastBackupAt,
        lastVerifiedRestoreAt,
        verifiedSnapshotAt,
      },
    }),
  );
  await toggle.click();
  await expect(
    panel.getByText("3 uur geleden", { exact: false }),
  ).toBeVisible();
  await expect(panel.locator("time")).toHaveCount(3);
  for (const [label, value] of [
    [labels.latestBackup, lastBackupAt],
    [labels.lastRestoreDrill, lastVerifiedRestoreAt],
    [labels.testedBackup, verifiedSnapshotAt],
  ]) {
    await expect(
      panel.getByText(label, { exact: true }).locator("+ dd time"),
    ).toHaveAttribute("datetime", value);
  }
});
