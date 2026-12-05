import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner imports an Android Timeline file and opens a historical day", async ({
  page,
}) => {
  const day = "2003-10-26";
  const locationName = "Fixture railway station";
  const exportFile = {
    name: "Timeline.json",
    mimeType: "application/json",
    buffer: Buffer.from(
      JSON.stringify({
        semanticSegments: [
          {
            startTime: `${day}T02:10:00+02:00`,
            endTime: `${day}T02:25:00+01:00`,
            visit: {
              topCandidate: {
                name: locationName,
                placeLocation: { latLng: "51.51°, 0.13°" },
              },
            },
          },
          {
            startTime: `${day}T02:25:00+01:00`,
            endTime: `${day}T03:00:00+01:00`,
            activity: {
              distanceMeters: 3000,
              topCandidate: { type: "IN_TRAIN" },
            },
          },
        ],
      }),
    ),
  };
  await page.goto("/");
  const openImport = async () => {
    await page
      .getByRole("button", { name: labels.settings, exact: true })
      .click();
    const panel = page.getByRole("region", {
      name: labels.googleTimelineImport,
    });
    await panel.getByText(labels.googleExportAndImport).click();
    await expect(
      panel.getByText(labels.googleExportInstructions),
    ).toBeVisible();
    await panel.getByLabel(labels.googleExportFile).setInputFiles(exportFile);
    await panel.getByRole("button", { name: labels.googlePreview }).click();
    return panel;
  };
  let panel = await openImport();
  const confirmation = panel.getByRole("button", {
    name: labels.googleConfirm,
  });
  await expect(confirmation).toBeEnabled();
  const records = async () => {
    const response = await page.request.get(
      `/api/v1/location-history/google/day?day=${day}`,
    );
    expect(response.ok()).toBe(true);
    return (await response.json()).records;
  };
  await expect(await records()).toHaveLength(0);
  await confirmation.click();
  await expect(panel.getByRole("status")).toHaveText(labels.googleImportSaved);
  await panel.getByRole("button", { name: labels.googleOpenFirstDay }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  const report = page.getByRole("region", { name: labels.googleLocationDay });
  const visit = report.getByRole("listitem").filter({ hasText: locationName });
  await expect(visit).toContainText("02:10 GMT+2");
  await expect(visit).toContainText("02:25 GMT+1");
  await expect(
    report
      .getByRole("listitem")
      .filter({ hasText: labels.googleTravelModes.IN_TRAIN }),
  ).toContainText("3 km");
  panel = await openImport();
  await expect(
    panel.getByText(labels.googleDuplicates).locator("..").locator("dd"),
  ).toHaveText("2");
  await expect(
    panel.getByRole("button", { name: labels.googleConfirm }),
  ).toBeDisabled();
  await expect(await records()).toHaveLength(2);
});

test("the owner previews a Takeout month and reads its route evidence by day", async ({
  page,
}) => {
  const day = "2003-10-25";
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  const panel = page.getByRole("region", { name: labels.googleTimelineImport });
  await panel.getByText(labels.googleExportAndImport).click();
  await expect(panel.getByText(labels.googleTakeoutInstructions)).toBeVisible();
  await panel.getByLabel(labels.googleExportFile).setInputFiles({
    name: "2003_OCTOBER.json",
    mimeType: "application/json",
    buffer: Buffer.from(
      JSON.stringify({
        timelineObjects: [
          {
            activitySegment: {
              duration: {
                startTimestamp: `${day}T08:30:00Z`,
                endTimestamp: `${day}T09:30:00Z`,
              },
              distance: 6200,
              activityType: "IN_BUS",
              waypointPath: {
                source: "INFERRED",
                waypoints: [
                  { latE7: 512000001, lngE7: 50000000 },
                  { latE7: 512010001, lngE7: 50010000 },
                ],
              },
            },
          },
        ],
      }),
    ),
  });
  await panel.getByRole("button", { name: labels.googlePreview }).click();
  await expect(
    panel.getByText(labels.googleImportFormats["takeout-semantic"]),
  ).toBeVisible();
  await expect(
    panel.getByText(labels.googleUntimedRoutes).locator("..").locator("dd"),
  ).toHaveText("1");
  await panel.getByRole("button", { name: labels.googleConfirm }).click();
  await panel.getByRole("button", { name: labels.googleOpenFirstDay }).click();
  const report = page.getByRole("region", { name: labels.googleLocationDay });
  const trip = report
    .getByRole("listitem")
    .filter({ hasText: labels.googleTravelModes.IN_BUS });
  await expect(trip).toContainText(labels.googleUntimedRoute);
  await expect(trip).toContainText("6,2 km");
  await expect(
    report.getByText(/geïmporteerde routepunten en locatiemetingen/),
  ).toHaveCount(0);
});
