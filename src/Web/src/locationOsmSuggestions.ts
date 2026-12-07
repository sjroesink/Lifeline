import MVT from "ol/format/MVT.js";
import { get as getProjection, fromLonLat, toLonLat } from "ol/proj.js";
import { getDistance } from "ol/sphere.js";
import { createXYZ } from "ol/tilegrid.js";
import { PMTiles, TileType } from "pmtiles";
import type { Coordinate } from "./locationHistory";

const radiusMeters = 150;
const maximumSuggestions = 5;
const basemapPath = "/api/v1/location-history/basemap.pmtiles";
const projection = getProjection("EPSG:3857")!;
const worldWidth = projection.getExtent()[2] - projection.getExtent()[0];

export type OsmPlaceSuggestion = {
  key: string;
  name: string;
  position: Coordinate;
  distanceMeters: number;
};

export async function suggestOsmPlaces(center: Coordinate, signal: AbortSignal): Promise<OsmPlaceSuggestion[]> {
  const [longitude, latitude] = center;
  if (!Number.isFinite(longitude) || Math.abs(longitude) > 180 ||
      !Number.isFinite(latitude) || Math.abs(latitude) > 85.051128) return [];

  const archive = new PMTiles(new URL(basemapPath, window.location.origin).href);
  const header = await archive.getHeader();
  signal.throwIfAborted();
  if (header.tileType !== TileType.Mvt) throw new Error("The local basemap is not a vector archive.");

  const [centerX, centerY] = fromLonLat(center);
  // Enclose the geodesic circle in Mercator coordinates. Pick a zoom where its
  // bounding box spans at most two tiles per axis, even at high latitudes.
  const mapRadius = radiusMeters * 1.01 / Math.cos((Math.abs(latitude) + 0.002) * Math.PI / 180);
  const zoom = Math.min(header.maxZoom, 16, Math.floor(Math.log2(worldWidth / (2 * mapRadius))));
  if (zoom < header.minZoom) return [];
  const grid = createXYZ({ maxZoom: zoom });
  const range = grid.getTileRangeForExtentAndZ([
    centerX - mapRadius, centerY - mapRadius, centerX + mapRadius, centerY + mapRadius,
  ], zoom);
  const tileCount = 2 ** zoom;
  const format = new MVT({ layers: ["pois"] });
  const reads: Promise<OsmPlaceSuggestion[]>[] = [];

  async function tilePlaces(rawX: number, y: number): Promise<OsmPlaceSuggestion[]> {
    const x = ((rawX % tileCount) + tileCount) % tileCount;
    const tile = await archive.getZxy(zoom, x, y, signal);
    if (!tile) return [];
    const features = format.readFeatures(tile.data, {
      extent: grid.getTileCoordExtent([zoom, x, y]),
      featureProjection: projection,
    });
    const places: OsmPlaceSuggestion[] = [];
    for (const feature of features) {
      if (feature.getType() !== "Point") continue;
      const localized = feature.get("name:nl");
      const native = feature.get("name");
      const name = (typeof localized === "string" && localized.trim() ? localized
        : typeof native === "string" ? native : "").trim();
      if (!name || name.length > 160 || /\p{Cc}/u.test(name)) continue;
      const [lon, lat] = toLonLat(feature.getFlatCoordinates());
      const position: Coordinate = [lon, lat];
      const distance = getDistance(center, position);
      if (!Number.isFinite(distance) || distance > radiusMeters) continue;
      const key = JSON.stringify([name.toLocaleLowerCase("nl"), lon.toFixed(5), lat.toFixed(5)]);
      places.push({ key, name, position, distanceMeters: distance });
    }
    return places;
  }

  for (let x = range.minX; x <= range.maxX; x++) {
    for (let y = Math.max(0, range.minY); y <= Math.min(range.maxY, tileCount - 1); y++) {
      reads.push(tilePlaces(x, y));
    }
  }
  const ranked = (await Promise.all(reads)).flat()
    .sort((a, b) => a.distanceMeters - b.distanceMeters || a.name.localeCompare(b.name, "nl") || a.key.localeCompare(b.key));
  signal.throwIfAborted();
  const seen = new Set<string>();
  const suggestions: OsmPlaceSuggestion[] = [];
  for (const place of ranked) {
    if (seen.has(place.key)) continue;
    seen.add(place.key);
    suggestions.push(place);
    if (suggestions.length === maximumSuggestions) break;
  }
  return suggestions;
}
