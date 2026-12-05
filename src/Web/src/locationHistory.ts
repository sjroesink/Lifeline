import type { components } from "./owner-api";
import labels from "./locales/nl.json";

export type LocationDay = components["schemas"]["LocationTimelineDay"];
export type ManualVisit = components["schemas"]["ManualLocationVisit"];
export const manualVisitKey = (id: string) =>
  "manual-" + id.replaceAll("-", "");
export type Coordinate = [longitude: number, latitude: number];
export type LocationKind =
  | "visit"
  | "manual-visit"
  | "google-trip"
  | "google-path"
  | "fix"
  | "phone"
  | "simulation"
  | "phone-stop"
  | "phone-trip"
  | "phone-gap";
export type LocationItem = {
  id: string;
  kind: LocationKind;
  title: string;
  source: string;
  start: number;
  end: number;
  shapes: Coordinate[][];
  distance?: number;
  untimed?: boolean;
  arrivalAfter?: number;
  departureBefore?: number;
  visitId?: string;
  manualVisit?: ManualVisit;
  placeName?: string;
  visitName?: components["schemas"]["VisitName"] | null;
  tripId?: string;
  tripMode?: components["schemas"]["TripMode"] | null;
  sourceMode?: string | null;
  travelEstimate?: components["schemas"]["LocationTravelEstimate"];
  sourceStart?: number;
  sourceEnd?: number;
  sourcePosition?: Coordinate;
  reusedName?: string;
  canReuseName?: boolean;
};

const modes = new Map(Object.entries(labels.googleTravelModes));
export const correctionModes = Object.entries(labels.locationModeOptions);
const correctedModes = new Map(correctionModes);
const estimatedModes = new Map(Object.entries(labels.locationEstimatedModes));

export function estimatedModeLabel(mode: string | null | undefined) {
  return estimatedModes.get(mode ?? "") ?? labels.locationEstimatedModeUnknown;
}

function coordinate(
  latitude: string | number | null | undefined,
  longitude: string | number | null | undefined,
): Coordinate | undefined {
  if (latitude == null || longitude == null) return;
  const lat = Number(latitude),
    lon = Number(longitude);
  if (
    Number.isFinite(lat) &&
    Number.isFinite(lon) &&
    Math.abs(lat) <= 90 &&
    Math.abs(lon) <= 180
  )
    return [lon, lat];
}

function splitPath<T>(
  points: readonly T[],
  getPoint: (point: T) => Coordinate | undefined,
  isGap: (point: T) => boolean,
): Coordinate[][] {
  const lines: Coordinate[][] = [];
  let line: Coordinate[] | undefined;
  for (const point of points) {
    const position = getPoint(point);
    if (!position) {
      line = undefined;
      continue;
    }
    if (!line || isGap(point)) {
      line = [];
      lines.push(line);
    }
    line.push(position);
  }
  return lines;
}

export function locationItems(report: LocationDay) {
  const items: LocationItem[] = [];
  const fixes: LocationItem[] = [];
  type TrackPoint = { at: number; position: Coordinate; gap: boolean };
  const tracks = new Map<
    string,
    { kind: "google-path" | "phone" | "simulation"; points: TrackPoint[] }
  >();
  const activeTrack = new Map<string, string>();

  function addPoint(
    id: string,
    kind: "google-path" | "phone" | "simulation",
    point: TrackPoint,
  ) {
    let key = activeTrack.get(id) ?? id;
    const previous = tracks.get(key);
    if (previous && previous.kind !== kind) key = `${id}-${tracks.size}`;
    const track = tracks.get(key) ?? { kind, points: [] };
    track.points.push(point);
    tracks.set(key, track);
    activeTrack.set(id, key);
  }

  for (const visit of report.manualVisits ?? []) {
    const position = coordinate(visit.latitude, visit.longitude);
    if (!position) continue;
    items.push({
      id: manualVisitKey(visit.id),
      kind: "manual-visit",
      title: visit.name,
      source: labels.locationManualVisit,
      start: Number(visit.startMs),
      end: Number(visit.endMs),
      shapes: [[position]],
      manualVisit: visit,
    });
  }
  for (const row of report.google ?? []) {
    if (!row.id || row.startMs == null || row.endMs == null) continue;
    const position = coordinate(row.latitude, row.longitude);
    const at = Number(row.startMs);
    const id = "google-" + row.id;
    if (row.kind === "path" && row.trackId && position) {
      addPoint("path-" + row.trackId, "google-path", {
        at,
        position,
        gap: !!row.gapBefore,
      });
    } else if (row.kind === "position" && position) {
      fixes.push({
        id,
        kind: "fix",
        title: labels.locationFix,
        source: labels.locationGoogle,
        start: at,
        end: at,
        shapes: [[position]],
      });
    } else if (row.kind === "visit" || row.kind === "trip") {
      const visit = row.kind === "visit";
      const tripGeometry = row.routeEvidence?.waypoints;
      const part = splitPath(
        tripGeometry ?? [],
        (point) =>
          coordinate(point.position?.latitude, point.position?.longitude),
        (point) => !!point.gapBefore,
      );
      const destination = coordinate(row.endLatitude, row.endLongitude);
      const corrected = coordinate(
        row.visitName?.position?.latitude,
        row.visitName?.position?.longitude,
      );
      // Trip endpoints mark places. Only a source path or ordered route geometry can draw a line.
      const endpoints = [corrected ?? position, destination].flatMap((point) =>
        point ? [[point]] : [],
      );
      items.push({
        id,
        kind: visit ? "visit" : "google-trip",
        title: visit
          ? row.reusedName || row.placeName || labels.googleUnknownPlace
          : (correctedModes.get(row.tripMode?.mode ?? "") ??
            modes.get(row.category ?? "") ??
            labels.googleUnknownMode),
        start: Number(row.visitName?.arrivalMs ?? row.startMs),
        end: Number(row.visitName?.departureMs ?? row.endMs),
        source: labels.locationGoogle,
        shapes: [...part, ...endpoints],
        distance:
          row.distanceMeters == null ? undefined : Number(row.distanceMeters),
        untimed: part.length > 0,
        visitId: visit ? row.id : undefined,
        visitName: visit ? row.visitName : undefined,
        placeName: visit
          ? (row.reusedName ?? row.placeName ?? undefined)
          : undefined,
        reusedName: row.reusedName ?? undefined,
        canReuseName: visit && (!!(corrected ?? position) || !!row.placeId),
        tripId: visit ? undefined : row.id,
        tripMode: row.tripMode,
        sourceMode: row.category,
        sourceStart: at,
        sourceEnd: Number(row.endMs),
        sourcePosition: visit ? position : undefined,
      });
    }
  }

  for (const point of report.phone ?? []) {
    const position = coordinate(point.latitude, point.longitude);
    if (
      !position ||
      point.observedAt == null ||
      !point.deviceId ||
      !point.sessionId
    )
      continue;
    addPoint(
      `phone-${point.deviceId}-${point.sessionId}`,
      point.mock ? "simulation" : "phone",
      { at: Number(point.observedAt), position, gap: !!point.gapBefore },
    );
  }

  for (const activity of report.phoneActivity ?? []) {
    if (!activity.id || activity.startMs == null || activity.endMs == null)
      continue;
    const path = (activity.path ?? []).flatMap((point) => {
      const position = coordinate(point.latitude, point.longitude);
      return position ? [position] : [];
    });
    const display = {
      stop: { kind: "phone-stop", title: labels.locationPhoneStop },
      trip: { kind: "phone-trip", title: labels.locationPhoneTrip },
      gap: { kind: "phone-gap", title: labels.locationPhoneGap },
    } as const;
    const kind = activity.kind;
    if (kind !== "stop" && kind !== "trip" && kind !== "gap") continue;
    const travelEstimate = activity.travelEstimate ?? undefined;
    const estimatedTitle = travelEstimate?.mode
      ? estimatedModeLabel(travelEstimate.mode)
      : travelEstimate?.mixed
        ? labels.locationEstimatedModesMixed
        : undefined;
    const corrected = coordinate(
      activity.visitName?.position?.latitude,
      activity.visitName?.position?.longitude,
    );
    items.push({
      ...display[kind],
      title:
        activity.visitName?.name ??
        activity.reusedName ??
        correctedModes.get(activity.tripMode?.mode ?? "") ??
        estimatedTitle ??
        display[kind].title,
      id: activity.id,
      visitId: kind === "stop" ? activity.id : undefined,
      visitName: activity.visitName,
      placeName: activity.visitName?.name ?? activity.reusedName ?? undefined,
      reusedName: activity.reusedName ?? undefined,
      canReuseName: kind === "stop" && (corrected != null || path.length > 0),
      source:
        kind === "gap" ? labels.locationPhone : labels.locationPhoneEstimate,
      start: Number(activity.visitName?.arrivalMs ?? activity.startMs),
      end: Number(activity.visitName?.departureMs ?? activity.endMs),
      tripId: kind === "trip" ? activity.id : undefined,
      tripMode: activity.tripMode,
      sourceMode: travelEstimate?.mode,
      travelEstimate,
      sourceStart: Number(activity.startMs),
      sourceEnd: Number(activity.endMs),
      shapes: corrected ? [[corrected]] : path.length ? [path] : [],
      sourcePosition: kind === "stop" ? path[0] : undefined,
      arrivalAfter:
        activity.arrivalAfterMs == null || activity.visitName?.arrivalMs != null
          ? undefined
          : Number(activity.arrivalAfterMs),
      departureBefore:
        activity.departureBeforeMs == null ||
        activity.visitName?.departureMs != null
          ? undefined
          : Number(activity.departureBeforeMs),
      distance:
        activity.distanceMeters == null
          ? undefined
          : Number(activity.distanceMeters),
    });
  }

  for (const [id, track] of tracks) {
    const { points, kind } = track;
    const local = kind !== "google-path";
    let start = points[0].at,
      end = start;
    for (const point of points) {
      start = Math.min(start, point.at);
      end = Math.max(end, point.at);
    }
    items.push({
      id,
      kind,
      start,
      end,
      source: local ? labels.locationPhone : labels.locationGoogle,
      title:
        kind === "phone"
          ? labels.locationPhoneTrack
          : kind === "simulation"
            ? labels.locationSimulation
            : labels.locationGooglePath,
      shapes: splitPath(
        points,
        (point) => point.position,
        (point) => point.gap,
      ),
    });
  }

  items.sort((a, b) => a.start - b.start || a.id.localeCompare(b.id));
  return { items, fixes };
}
