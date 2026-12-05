import { readFile } from "node:fs/promises";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import type { locationGeoJson } from "../src/locationGeoJson";

type DayExport = ReturnType<typeof locationGeoJson>;

test("the owner downloads one fresh geographic day with visit times, provenance and discontinuous tracks", async ({ page }) => {
  const day = "2003-10-25";
  const at = Date.parse(day + "T08:00:00Z");
  const minute = 60_000;
  const trip = (id: string, startMs: number) => ({ id, kind: "trip", startMs, endMs: startMs + 20 * minute,
    latitude: 52.1, longitude: 5.3, endLatitude: 52.2, endLongitude: 5.4, category: "IN_TRAIN" });
  const googleVisit = { id: "visit", kind: "visit", startMs: at, endMs: at + 10 * minute,
    placeName: "Edited fixture visit", latitude: 52.1, longitude: 5.1, startOffsetMinutes: 120, endOffsetMinutes: 120,
    visitName: { position: { latitude: 52.2, longitude: 5.2 }, arrivalMs: at + minute } };
  const phone = (id: string, observedAt: number, longitude: number, latitude: number, gapBefore: boolean, mock = false) =>
    ({ id, observedAt, longitude, latitude, gapBefore, mock, deviceId: "fixture-phone", sessionId: "fixture-session" });
  const manual = { id: "manual", name: "Fixture visit without departure", latitude: 52.3, longitude: 5.5,
    startMs: at + minute, endMs: at + minute, recordedAt: day + "T10:00:00Z" };
  const manualTrip = { ...manual, id: "manual-trip", name: "Fixture bus ride", mode: "IN_BUS",
    endMs: at + 15 * minute, endLatitude: 52.35, endLongitude: 5.65 };
  let downloadSnapshot = false;
  const queries: URL[] = [];
  await page.route("**/api/v1/location-history/day?**", route => {
    const url = new URL(route.request().url());
    if (url.searchParams.get("day") !== day) return route.continue();
    if (downloadSnapshot) queries.push(url);
    return route.fulfill({ json: {
      day, zone: "Europe/Amsterdam", localBasemap: false, truncated: downloadSnapshot,
      google: [googleVisit, trip("ends-only", at + 20 * minute), {
        ...trip("untimed-path", at + 60 * minute), routeEvidence: { waypoints: [
          { position: { latitude: 52.11, longitude: 5.31 } }, { position: { latitude: 52.12, longitude: 5.32 } },
        ] },
      }, ...(!downloadSnapshot ? [{ ...googleVisit, id: "stale", placeName: "Erased after the map opened", visitName: undefined }] : [])],
      manualVisits: [manual],
      manualTrips: [manualTrip],
      phone: [phone("a", at, 179, 50, true), phone("b", at + minute, -179, 52, false),
        phone("c", at + 10 * minute, -175, 53, true), phone("simulated", at + 11 * minute, 17, 18, false, true)],
      phoneActivity: [{ id: "gap", kind: "gap", startMs: at + minute, endMs: at + 10 * minute, path: [] }],
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const section = page.getByRole("region", { name: labels.locationTimeline });
  await expect(section.getByRole("button", { name: /Erased after the map opened/u })).toBeVisible();
  const exportButton = section.getByRole("button", { name: labels.locationExportGeoJson });
  await expect(exportButton).toBeEnabled();
  expect(queries).toHaveLength(0);
  downloadSnapshot = true;
  const finished = page.waitForEvent("download");
  await exportButton.click();
  const downloaded = await finished;
  expect(downloaded.suggestedFilename()).toBe(`lifeline-locations-${day}.geojson`);
  const text = await readFile((await downloaded.path())!, "utf8");
  const report: DayExport = JSON.parse(text);
  expect(report).toMatchObject({ type: "FeatureCollection", day, timeZone: "Europe/Amsterdam", truncated: true });
  expect(queries.map(url => [...url.searchParams])).toEqual([[ ["day", day] ]]);
  expect(text).not.toContain("Erased after the map opened");
  expect(text).not.toContain("fixture-phone");
  expect(text).not.toContain("simulation");
  const pick = (kind: string) => report.features.find((feature) => feature.properties.kind === kind)!;
  expect(pick("visit")).toMatchObject({
    geometry: { type: "Point", coordinates: [5.2, 52.2] },
    properties: { positionCorrected: true, start: day + "T08:01:00.000Z", sourceStart: day + "T08:00:00.000Z", sourceOffsetMinutes: [120, 120] },
  });
  expect(pick("manual-visit").properties).not.toHaveProperty("end");
  expect(pick("manual-visit").properties.recordedAt).toBe(manual.recordedAt);
  expect(pick("manual-trip")).toMatchObject({
    geometry: { type: "MultiPoint", coordinates: [[5.5, 52.3], [5.65, 52.35]] },
    properties: { origin: "manual", travelMode: "IN_BUS", recordedAt: manualTrip.recordedAt },
  });
  expect(pick("manual-trip").properties).not.toHaveProperty("observations");
  expect(pick("google-trip").geometry).toEqual({ type: "MultiPoint", coordinates: [[5.3, 52.1], [5.4, 52.2]] });
  const untimed = report.features.find(feature => feature.properties.untimedRouteGeometry);
  expect(untimed?.geometry?.type).toBe("GeometryCollection");
  expect(untimed?.properties).not.toHaveProperty("observations");
  expect(pick("phone-gap").geometry).toBeNull();
  expect(pick("phone").geometry).toEqual({ type: "GeometryCollection", geometries: [
    { type: "MultiLineString", coordinates: [[[179, 50], [180, 51]], [[-180, 51], [-179, 52]]] },
    { type: "Point", coordinates: [-175, 53] },
  ] });
  expect(pick("phone").properties.observations).toEqual([
    { time: day + "T08:00:00.000Z", coordinates: [179, 50], gapBefore: true },
    { time: day + "T08:01:00.000Z", coordinates: [-179, 52], gapBefore: false },
    { time: day + "T08:10:00.000Z", coordinates: [-175, 53], gapBefore: true },
  ]);
  await expect(section.getByText(labels.locationExportTruncated)).toBeVisible();
});

test("the GeoJSON uses retained data from an actual Google Timeline import", async ({ page }) => {
  const day = "2003-01-19";
  const name = "Fixture GeoJSON round trip";
  const headers = { "X-Life-Request": "1", "Content-Type": "application/json" };
  const base = "/api/v1/location-history/google/";
  const data = JSON.stringify({ semanticSegments: [{
    startTime: `${day}T08:30:00+01:00`, endTime: `${day}T09:30:00+01:00`,
    visit: { topCandidate: { name, placeLocation: { latLng: "51.9°, 5.2°" } } },
  }] });
  await page.goto("/");
  const preview = await page.request.post(base + "preview", { headers, data });
  expect(preview.ok()).toBe(true);
  const { digest } = await preview.json();
  expect((await page.request.post(base + "import", { headers: { ...headers, "If-Match": `"${digest}"` }, data })).ok()).toBe(true);
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const section = page.getByRole("region", { name: labels.locationTimeline });
  await expect(section.getByRole("button", { name: new RegExp(name, "u") })).toBeVisible();
  const downloaded = page.waitForEvent("download");
  await section.getByRole("button", { name: labels.locationExportGeoJson }).click();
  const report: DayExport = JSON.parse(await readFile((await (await downloaded).path())!, "utf8"));
  expect(report).toMatchObject({ day, truncated: false, features: [{
    type: "Feature", geometry: { type: "Point", coordinates: [5.2, 51.9] },
    properties: { kind: "visit", origin: "google", name, start: `${day}T07:30:00.000Z`, end: `${day}T08:30:00.000Z`, sourceOffsetMinutes: [60, 60] },
  }] });
});

test("the location day shows both repeated hours and the presence of retained imports", async ({ page }) => {
  const day = "2001-10-28";
  const headers = { "X-Life-Request": "1", "Content-Type": "application/json" };
  const base = "/api/v1/location-history/google/";
  const data = JSON.stringify({ semanticSegments: [{
    startTime: `${day}T02:25:00+02:00`, endTime: `${day}T03:00:00+01:00`,
    visit: { topCandidate: { name: "Fixture repeated-hour visit", placeLocation: { latLng: "51.9°, 5.2°" } } },
  }] });
  const preview = await page.request.post(base + "preview", { headers, data });
  expect(preview.ok()).toBe(true);
  const { digest } = await preview.json();
  const saved = await page.request.post(base + "import", { headers: { ...headers, "If-Match": `"${digest}"` }, data });
  expect(saved.ok()).toBe(true);

  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const section = page.getByRole("region", { name: labels.locationTimeline });
  await section.getByText(labels.locationHours, { exact: true }).click();
  const windows = section.getByRole("table").filter({ has: page.getByRole("columnheader", { name: labels.locationHoursWindow }) });
  const rows = windows.getByRole("row");
  await expect(rows).toHaveCount(26);
  await expect(rows.nth(3)).toContainText(/02:00 GMT\+2.*02:00 GMT\+1/);
  await expect(rows.nth(3)).toContainText(labels.locationGoogle);
  await expect(rows.nth(4)).toContainText(/02:00 GMT\+1.*03:00 GMT\+1/);
  await expect(rows.nth(4)).toContainText(labels.locationGoogle);
  await expect(rows.nth(5)).toContainText(labels.locationCalendarEmpty);
});
