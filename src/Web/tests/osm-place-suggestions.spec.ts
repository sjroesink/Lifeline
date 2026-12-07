import { gzipSync } from "node:zlib";
import { fromLonLat } from "ol/proj.js";
import { createXYZ } from "ol/tilegrid.js";
import { Compression, TileType, zxyToTileId } from "pmtiles";
import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };
import type { ManualVisit } from "../src/locationHistory";

function varints(...values: number[]): Buffer {
  const bytes: number[] = [];
  for (let value of values) {
    while (value >= 128) {
      bytes.push((value % 128) + 128);
      value = Math.floor(value / 128);
    }
    bytes.push(value);
  }
  return Buffer.from(bytes);
}

function field(number: number, bytes: Buffer | string): Buffer {
  const data = typeof bytes === "string" ? Buffer.from(bytes) : bytes;
  return Buffer.concat([varints(number * 8 + 2, data.length), data]);
}

function testArchive(latitude: number, y: number, zoom: number): Buffer {
  const grid = createXYZ({ maxZoom: zoom });
  const extent = 4096;
  function layer(name: string, x: number, places: [name: string, longitude: number][]) {
    const [west, south, east, north] = grid.getTileCoordExtent([zoom, x, y]);
    const zigzag = (n: number) => n < 0 ? -2 * n - 1 : 2 * n;
    const features = places.map(([, longitude], index) => {
      const [mercatorX, mercatorY] = fromLonLat([longitude, latitude]);
      const px = zigzag(Math.round(extent * (mercatorX - west) / (east - west)));
      const py = zigzag(Math.round(extent * (north - mercatorY) / (north - south)));
      return field(2, Buffer.concat([field(2, varints(0, index)), varints(24, 1), field(4, varints(9, px, py))]));
    });
    return field(3, Buffer.concat([field(1, name), ...features, field(3, "name"),
      ...places.map(([name]) => field(4, field(1, name))), varints(40, extent, 120, 2)]));
  }
  const east = 2 ** (zoom - 1);
  // The library appears in both tiles, as can happen with buffered point features.
  const library: [string, number] = ["Fixture library", -0.0003];
  const tiles = [
    { id: zxyToTileId(zoom, east - 1, y), data: gzipSync(layer("pois", east - 1, [library])) },
    { id: zxyToTileId(zoom, east, y), data: gzipSync(Buffer.concat([
      layer("pois", east, [library, ["Fixture cafe", 0.0012], ["Fixture shop outside radius", 0.006]]),
      layer("places", east, [["Fixture district", 0.00005]]),
    ])) },
  ].sort((a, b) => a.id - b.id);
  const root = gzipSync(varints(tiles.length, tiles[0].id, tiles[1].id - tiles[0].id,
    1, 1, tiles[0].data.length, tiles[1].data.length, 1, 0));
  const metadata = gzipSync(Buffer.from("{}"));
  const header = Buffer.alloc(127);
  header.write("PMTiles");
  header[7] = 3;
  [
    [8, header.length], [16, root.length], [24, header.length + root.length], [32, metadata.length],
    [40, header.length + root.length + metadata.length], [56, header.length + root.length + metadata.length],
    [64, tiles[0].data.length + tiles[1].data.length], [72, 2], [80, 2], [88, 2],
  ].forEach(([offset, value]) => header.writeBigUInt64LE(BigInt(value), offset));
  header.set([1, Compression.Gzip, Compression.Gzip, TileType.Mvt, zoom, zoom], 96);
  header.writeInt32LE(-20_000_000, 102);
  header.writeInt32LE(500_000_000, 106);
  header.writeInt32LE(20_000_000, 110);
  header.writeInt32LE(530_000_000, 114);
  return Buffer.concat([header, root, metadata, ...tiles.map((tile) => tile.data)]);
}

test("the owner uses local OSM points to correct an existing visit and add a missed visit", async ({ page }) => {
  const day = "2001-03-04";
  const start = Date.parse(day + "T11:00:00Z");
  const id = "D".repeat(64);
  const latitude = 51.49;
  const longitude = 0.00005;
  const zoom = 14;
  const [, , tileY] = createXYZ({ maxZoom: zoom }).getTileCoordForCoordAndZ(fromLonLat([longitude, latitude]), zoom);
  const bytes = testArchive(latitude, tileY, zoom);
  let saved: { longitude: number; latitude: number; visitId: string; revision: string | null; name?: string } | undefined;
  let manual: ManualVisit | undefined;
  let mapRequests = 0;
  await page.route("**/api/v1/location-history/day?*", (route) => {
    if (new URL(route.request().url()).searchParams.get("day") !== day) return route.continue();
    return route.fulfill({ json: {
      day, zone: "Europe/Amsterdam", canEditVisitPosition: true, canEditVisitNames: true,
      canSaveVisitNameWithPosition: true, localBasemap: true, manualVisits: manual ? [manual] : [],
      google: [{ id, kind: "visit", placeName: saved?.name, latitude, longitude, startMs: start,
        endMs: start + 600_000, visitName: saved ? {
          id: "named-fixture", name: saved.name ?? null, revision: "5dd0dd3e-be33-42fd-9e09-edfa1207c06b",
          position: { latitude: saved.latitude, longitude: saved.longitude },
        } : null }],
    } });
  });
  await page.route("**/api/v1/location-history/basemap.pmtiles", (route) => {
    const range = /^bytes=(\d+)-(\d+)$/.exec(route.request().headers().range);
    if (!range) return route.abort();
    mapRequests++;
    const first = Number(range[1]);
    const last = Math.min(bytes.length - 1, Number(range[2]));
    return route.fulfill({ status: 206, headers: {
      "Content-Range": `bytes ${first}-${last}/${bytes.length}`,
      "Content-Type": "application/octet-stream",
    }, body: bytes.subarray(first, last + 1) });
  });
  await page.route("**/api/v1/location-history/visit-position", (route) => {
    saved = route.request().postDataJSON();
    return route.fulfill({ status: 200, json: {} });
  });
  await page.route("**/api/v1/location-history/manual-visits", (route) => {
    manual = { ...route.request().postDataJSON(), recordedAt: new Date().toISOString(), revision: crypto.randomUUID() };
    return route.fulfill({ json: manual });
  });

  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const timeline = page.getByRole("region", { name: labels.locationTimeline });
  await timeline.getByRole("button", { name: new RegExp(labels.googleUnknownPlace) }).click();
  const nearby = timeline.getByRole("button", {
    name: new RegExp(labels.locationOsmNearbyVisit.replace("{name}", "Fixture library").replace("{meters}", "\\d+")),
  });
  await expect(nearby).toBeVisible();
  expect(saved).toBeUndefined();
  await timeline.getByRole("button", { name: labels.locationEditPosition, exact: true }).click();
  const editor = timeline.getByRole("region", { name: labels.locationEditPosition });
  const results = editor.getByRole("list", { name: labels.locationOsmResults }).getByRole("button");
  await expect(results).toHaveCount(2);
  await expect(results.first()).toContainText("Fixture library");
  await expect(results.last()).toContainText("Fixture cafe");
  await expect(results.first()).toHaveAttribute("aria-pressed", "false");
  expect(saved).toBeUndefined();
  await editor.getByRole("button", { name: labels.cancel, exact: true }).click();
  await nearby.click();
  await expect(editor.getByRole("status").filter({ hasText: "Fixture library" })).toBeVisible();
  await expect(results.first()).toHaveAttribute("aria-pressed", "true");
  const useName = editor.getByRole("checkbox", { name: labels.locationOsmUseName });
  await expect(useName).not.toBeChecked();
  await useName.check();
  expect(saved).toBeUndefined();
  expect(mapRequests).toBeGreaterThan(0);
  await editor.getByRole("button", { name: labels.locationSaveMapCenter }).click();
  await expect(editor).toHaveCount(0);
  expect(saved).toMatchObject({ visitId: id, revision: null, name: "Fixture library" });
  expect(saved?.longitude).toBeCloseTo(-0.0003, 5);
  expect(saved?.latitude).toBeCloseTo(latitude, 5);
  await expect(timeline.getByText(/51\.49000, 0\.00005/)).toBeVisible();
  await expect(timeline.getByRole("button", { name: /Fixture library/ })).toBeVisible();
  await expect(nearby).toHaveCount(0);

  await timeline.getByRole("button", { name: labels.locationAddManualVisit }).click();
  const form = timeline.getByRole("form", { name: labels.locationAddManualVisit });
  await form.getByLabel(new RegExp(labels.locationArrivalTime)).fill("14:00");
  await form.getByRole("button", { name: labels.locationOsmSuggest }).click();
  await form.getByRole("list", { name: labels.locationOsmManualResults }).getByRole("button", { name: /Fixture cafe/ }).click();
  const name = form.getByLabel(labels.locationSearchName);
  await expect(name).toHaveValue("Fixture cafe");
  await expect(form.locator("output")).toHaveText(/51\.49000, 0\.00120/);
  expect(manual).toBeUndefined();
  await name.fill("Fixture cafe lunch");
  await form.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(timeline.getByRole("button", { name: /Fixture cafe lunch/ })).toBeVisible();
  expect(manual).toMatchObject({ name: "Fixture cafe lunch", startMs: Date.parse(day + "T13:00:00Z") });
  expect(Number(manual!.longitude)).toBeCloseTo(0.0012, 5);
  expect(Number(manual!.latitude)).toBeCloseTo(latitude, 5);
});
