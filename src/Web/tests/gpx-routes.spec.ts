import { readFile } from "node:fs/promises";
import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner previews a GPX file, confirms it once, and opens and exports its map track", async ({ page }) => {
  const day = "2007-10-28";
  const route = `<gpx xmlns="http://www.topografix.com/GPX/1/1" version="1.1" creator="Fixture">
    <trk><trkseg>
      <trkpt lat="52.1" lon="5.1"><time>${day}T02:05:00+02:00</time></trkpt>
      <trkpt lat="52.2" lon="5.2"><time>${day}T02:05:00+01:00</time></trkpt>
      <trkpt lat="52.3" lon="5.3" />
      <trkpt lat="52.4" lon="5.4"><time>${day}T02:10:00+01:00</time></trkpt>
    </trkseg></trk></gpx>`;
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  await page.getByText(labels.gpxImport, { exact: true }).click();
  const file = page.getByLabel(labels.gpxFile);
  await file.setInputFiles({ name: "fixture.gpx", mimeType: "application/gpx+xml", buffer: Buffer.from(route) });
  const previewReply = page.waitForResponse(response => response.url().endsWith("/routes/gpx/preview"));
  await page.getByRole("button", { name: labels.gpxPreview }).click();
  const preview = await previewReply;
  expect(preview.ok()).toBe(true);
  const inventory = await preview.json();
  expect(inventory).toMatchObject({ from: day, to: day, tracks: 1, points: 3, skipped: 1, importable: 3, imported: 0 });
  const empty = await page.request.get("/api/v1/location-history/day?day=" + day);
  expect((await empty.json()).phone).toHaveLength(0);
  const confirmationReply = page.waitForResponse(response => response.url().endsWith("/routes/gpx/import"));
  await page.getByRole("button", { name: labels.gpxConfirm }).click();
  const confirmation = await confirmationReply;
  expect(confirmation.request().headers()["if-match"]).toBe(`"${inventory.digest}"`);
  expect(await confirmation.json()).toMatchObject({ firstImportedDay: day, imported: 3 });
  await page.getByRole("button", { name: labels.gpxOpenDay }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  const timeline = page.getByRole("region", { name: labels.locationTimeline });
  await expect(timeline.getByRole("button", { name: new RegExp(labels.locationGpxTrack) })).toBeVisible();
  const downloaded = page.waitForEvent("download");
  await timeline.getByRole("button", { name: labels.locationExportGeoJson }).click();
  const filePath = await (await downloaded).path();
  const exported = JSON.parse(await readFile(filePath!, "utf8"));
  expect(exported.features).toEqual([expect.objectContaining({
    geometry: { type: "GeometryCollection", geometries: [
      { type: "LineString", coordinates: [[5.1, 52.1], [5.2, 52.2]] },
      { type: "Point", coordinates: [5.4, 52.4] },
    ] },
    properties: expect.objectContaining({ origin: "gpx", observations: [
      { time: day + "T00:05:00.000Z", coordinates: [5.1, 52.1], gapBefore: true },
      { time: day + "T01:05:00.000Z", coordinates: [5.2, 52.2], gapBefore: false },
      { time: day + "T01:10:00.000Z", coordinates: [5.4, 52.4], gapBefore: true },
    ] }),
  })]);
});
