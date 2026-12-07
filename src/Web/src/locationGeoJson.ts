import { locationItems, type Coordinate, type LocationDay, type LocationItem } from "./locationHistory";
import type { components } from "./owner-api";

type PointGeometry = { type: "Point"; coordinates: Coordinate } | { type: "MultiPoint"; coordinates: Coordinate[] };
type LineGeometry = { type: "LineString"; coordinates: Coordinate[] } | { type: "MultiLineString"; coordinates: Coordinate[][] };
type Geometry = PointGeometry | LineGeometry | { type: "GeometryCollection"; geometries: (PointGeometry | LineGeometry)[] };

function appendPoint(line: Coordinate[], point: Coordinate) {
  const last = line.at(-1);
  if (!last || last[0] !== point[0] || last[1] !== point[1]) line.push(point);
}

function splitAntimeridian(shape: Coordinate[]) {
  const parts: Coordinate[][] = [];
  if (!shape.length) return parts;
  let current = [shape[0]];
  parts.push(current);
  for (let index = 1; index < shape.length; index += 1) {
    const [lon, lat] = shape[index];
    const [previousLon, previousLat] = shape[index - 1];
    if (Math.abs(lon - previousLon) <= 180) {
      current.push(shape[index]);
      continue;
    }
    const edge = previousLon > 0 ? 180 : -180;
    const offset = lon + 2 * edge - previousLon;
    const edgeLat = offset === 0 ? previousLat : previousLat + (lat - previousLat) * (edge - previousLon) / offset;
    appendPoint(current, [edge, edgeLat]);
    current = [[-edge, edgeLat]];
    appendPoint(current, shape[index]);
    parts.push(current);
  }
  return parts;
}

function geometry(item: LocationItem): Geometry | null {
  const points: Coordinate[] = [];
  const lines: Coordinate[][] = [];
  for (const shape of item.shapes.flatMap(splitAntimeridian)) {
    if (shape.length === 1) points.push(shape[0]);
    else lines.push(shape);
  }
  const point: PointGeometry | null = points.length === 1 ? { type: "Point", coordinates: points[0] }
    : points.length ? { type: "MultiPoint", coordinates: points } : null;
  const line: LineGeometry | null = lines.length === 1 ? { type: "LineString", coordinates: lines[0] }
    : lines.length ? { type: "MultiLineString", coordinates: lines } : null;
  return line && point ? { type: "GeometryCollection", geometries: [line, point] } : line ?? point;
}

const originByKind: Record<LocationItem["kind"], string> = {
  "manual-visit": "manual",
  "manual-trip": "manual",
  visit: "google",
  "google-trip": "google",
  "google-path": "google",
  fix: "google",
  phone: "phone",
  simulation: "simulation",
  "phone-stop": "phone-estimate",
  "phone-trip": "phone-estimate",
  "phone-gap": "phone-estimate",
};

function timestamp(ms: number | undefined) {
  if (ms == null) return undefined;
  const date = new Date(ms);
  return Number.isFinite(date.valueOf()) ? date.toISOString() : undefined;
}

function feature(item: LocationItem) {
  return {
    type: "Feature" as const,
    geometry: geometry(item),
    properties: {
      kind: item.kind,
      origin: item.importedGpx ? "gpx" : originByKind[item.kind],
      name: item.title,
      start: timestamp(item.start),
      end: item.kind === "manual-visit" && item.start === item.end ? undefined : timestamp(item.end),
      recordedAt: item.manualVisit?.recordedAt ?? item.manualTrip?.recordedAt,
      arrivalAfter: timestamp(item.arrivalAfter),
      departureBefore: timestamp(item.departureBefore),
      sourceStart: timestamp(item.sourceStart),
      sourceEnd: timestamp(item.sourceEnd),
      sourceOffsetMinutes: item.sourceOffsets,
      distanceMeters: item.distance,
      travelMode: item.manualTrip?.mode ?? item.tripMode?.mode ?? item.sourceMode ?? undefined,
      sourceTravelMode: item.sourceMode ?? undefined,
      positionCorrected: item.visitName?.position != null || undefined,
      untimedRouteGeometry: item.untimed || undefined,
      observations: item.observations?.map(point => ({
        time: timestamp(point.at), coordinates: point.position, gapBefore: point.gap,
      })),
    },
  };
}

function exportItems(report: LocationDay) {
  const { items, fixes } = locationItems(report);
  return [...items, ...fixes].filter(item => item.kind !== "simulation");
}

function orderItems(a: LocationItem, b: LocationItem) {
  return a.start - b.start || a.id.localeCompare(b.id);
}

export function locationGeoJson(report: LocationDay) {
  return {
    type: "FeatureCollection" as const,
    day: report.day,
    timeZone: report.zone,
    truncated: report.truncated === true,
    features: exportItems(report).sort(orderItems).map(feature),
  };
}

export function locationPeriodGeoJson(report: components["schemas"]["LocationPeriodExport"]) {
  type Entry = { item: LocationItem; calendarDays: string[] };
  const entries: Entry[] = [];
  const seen = new Map<string, Entry>();
  const wholeRecords = new Set<LocationItem["kind"]>(["visit", "google-trip", "manual-visit", "manual-trip", "fix"]);
  for (const day of report.days) {
    for (const item of exportItems(day)) {
      // Raw tracks and inferred intervals can have different pieces on different days.
      if (wholeRecords.has(item.kind)) {
        const existing = seen.get(item.id);
        if (existing) {
          existing.calendarDays.push(day.day);
          continue;
        }
      }
      const entry = { item, calendarDays: [day.day] };
      entries.push(entry);
      if (wholeRecords.has(item.kind)) seen.set(item.id, entry);
    }
  }
  return {
    type: "FeatureCollection" as const,
    from: report.from,
    to: report.to,
    timeZone: report.zone,
    truncated: report.days.some(day => day.truncated === true),
    truncatedDays: report.days.filter(day => day.truncated === true).map(day => day.day),
    features: entries.sort((a, b) => orderItems(a.item, b.item) || a.calendarDays[0].localeCompare(b.calendarDays[0]))
      .map(({ item, calendarDays }) => {
        const exported = feature(item);
        return { ...exported, properties: { ...exported.properties, calendarDays } };
      }),
  };
}
