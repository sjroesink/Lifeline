import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner imports Google Timeline and selects it alongside a synced phone track on a private map", async ({
  page,
}) => {
  const day = "2003-10-26";
  const locationName = "Fixture railway station";
  const headers = { "X-Life-Request": "1" };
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
                placeLocation: { latLng: "43.7672134°, 11.2543435°" },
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
  const origin = new URL(page.url()).origin;
  const outgoing: string[] = [];
  const mapRanges = new Set<string>();
  page.on("response", (response) => {
    if (
      response.status() === 206 &&
      new URL(response.url()).pathname ===
        "/api/v1/location-history/basemap.pmtiles"
    )
      mapRanges.add(response.request().headers().range ?? "");
  });
  page.on("request", (request) => {
    if (new URL(request.url()).origin !== origin) outgoing.push(request.url());
  });
  const pairing = await page.request.post("/api/v1/mobile-devices/pairing", {
    headers,
    data: { label: "Fixture route phone" },
  });
  expect(pairing.ok()).toBe(true);
  const { code } = await pairing.json();
  const phone = await page.request.post("/api/mobile/v1/pair", {
    headers,
    data: { code },
  });
  expect(phone.ok()).toBe(true);
  const { token } = await phone.json();
  const when = Date.parse(`${day}T08:30:00Z`);
  const sessionId = crypto.randomUUID();
  const uploaded = await page.request.post("/api/mobile/v1/routes/batch", {
    headers: { ...headers, Authorization: `Bearer ${token}` },
    data: {
      requestId: crypto.randomUUID(),
      installationKey: crypto.randomUUID().replaceAll("-", "").repeat(2),
      points: [0, 1].map((index) => ({
        id: crypto.randomUUID(),
        sessionId,
        observedAt: when + index * 30_000,
        receivedAt: when + index * 30_000,
        elapsedNanos: 100 + index * 30_000_000_000,
        latitude: 43.7672134,
        longitude: 11.2543435 + index * 0.00005,
        accuracyMeters: 3,
        profile: "MOVING",
        intervalSeconds: 30,
        provider: "fixture",
        precisePermission: true,
        gapBefore: index === 0,
        zone: "Europe/Amsterdam",
        mock: false,
      })),
    },
  });
  expect(uploaded.ok()).toBe(true);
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
  const report = page.getByRole("region", { name: labels.locationTimeline });
  const visit = report.getByRole("listitem").filter({ hasText: locationName });
  await expect(visit).toContainText("02:10 GMT+2");
  await expect(visit).toContainText("02:25 GMT+1");
  await expect(
    report
      .getByRole("listitem")
      .filter({ hasText: labels.googleTravelModes.IN_TRAIN }),
  ).toContainText("3 km");
  const map = report.getByRole("region", { name: labels.locationMap });
  await expect(map.locator("canvas").first()).toBeVisible();
  if (process.env.LIFE_TEST_BASEMAP === "1") {
    await expect(report.getByText(labels.locationLocalBasemap)).toBeVisible();
    await expect(
      map.getByRole("link", { name: "OpenStreetMap" }),
    ).toBeVisible();
    await expect.poll(() => mapRanges.size).toBeGreaterThan(1);
  }
  await map.click();
  await expect(visit.getByRole("button")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  const phoneRoute = report.getByRole("button", {
    name: new RegExp(labels.locationPhoneTrack),
  });
  await expect(phoneRoute).toContainText("09:30:00 GMT+1");
  await phoneRoute.click();
  await expect(phoneRoute).toHaveAttribute("aria-pressed", "true");
  await visit.getByRole("button").click();
  await expect(visit.getByRole("button")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await expect(phoneRoute).toHaveAttribute("aria-pressed", "false");
  expect(outgoing).toEqual([]);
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
  const report = page.getByRole("region", { name: labels.locationTimeline });
  const trip = report
    .getByRole("listitem")
    .filter({ hasText: labels.googleTravelModes.IN_BUS });
  await expect(trip).toContainText(labels.googleUntimedRoute);
  await expect(trip).toContainText("6,2 km");
  await expect(
    report.getByText(/losse locatiemetingen op de kaart/),
  ).toHaveCount(0);
});
