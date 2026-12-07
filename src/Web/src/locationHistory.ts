import type { components } from "./owner-api";
import labels from "./locales/nl.json";

export type LocationDay = components["schemas"]["LocationTimelineDay"];
export type ManualVisit = components["schemas"]["ManualLocationVisit"];
export type ManualTrip = components["schemas"]["ManualLocationTrip"];
export const manualVisitKey = (id: string) =>
  "manual-" + id.replaceAll("-", "");
export const manualTripKey = (id: string) =>
  "manual-trip-" + id.replaceAll("-", "");
export type Coordinate = [longitude: number, latitude: number];
export type LocationKind =
  | "visit"
  | "manual-visit"
  | "manual-trip"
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
  manualTrip?: ManualTrip;
  placeName?: string;
  visitName?: components["schemas"]["VisitName"] | null;
  tripId?: string;
  googleRecordId?: string;
  tripMode?: components["schemas"]["TripMode"] | null;
  sourceMode?: string | null;
  travelEstimate?: components["schemas"]["LocationTravelEstimate"];
  sourceStart?: number;
  sourceEnd?: number;
  sourceOffsets?: [start: number, end: number];
  sourcePosition?: Coordinate;
  reusedName?: string;
  canReuseName?: boolean;
  observations?: { at: number; position: Coordinate; gap: boolean }[];
  importedGpx?: boolean;
};

export function locationGroups(items: LocationItem[], visitMatches: LocationDay["visitMatches"], tripMatches: LocationDay["tripMatches"]) {
  const byId = new Map(items.map(item => [item.id, item]));
  const peers = new Map<string, LocationItem>();
  function pair(googleId: string, phoneId: string, googleKind: LocationKind, phoneKind: LocationKind) {
    const google = byId.get("google-" + googleId);
    const phone = byId.get(phoneId);
    if (google?.kind !== googleKind || phone?.kind !== phoneKind) return;
    peers.set(google.id, phone);
    peers.set(phone.id, google);
  }
  for (const match of visitMatches ?? []) pair(match.googleVisitId, match.phoneStopId, "visit", "phone-stop");
  for (const match of tripMatches ?? []) pair(match.googleTripId, match.phoneTripId, "google-trip", "phone-trip");
  const included = new Set<string>();
  const groups: LocationItem[][] = [];
  for (const item of items) {
    if (included.has(item.id)) continue;
    included.add(item.id);
    const peer = peers.get(item.id);
    if (peer && !included.has(peer.id)) {
      included.add(peer.id);
      groups.push([item, peer]);
    } else groups.push([item]);
  }
  return groups;
}

const modes = new Map(Object.entries(labels.googleTravelModes));
export const correctionModes = Object.entries(labels.locationModeOptions);
const correctedModes = new Map(correctionModes);
const estimatedModes = new Map(Object.entries(labels.locationEstimatedModes));

export function estimatedModeLabel(mode: string | null | undefined) {
  return estimatedModes.get(mode ?? "") ?? labels.locationEstimatedModeUnknown;
}

function offsets(
  start: number | string | null | undefined,
  end: typeof start,
): [number, number] | undefined {
  if (start == null || end == null) return;
  const first = Number(start);
  const last = Number(end);
  if (
    [first, last].every(
      (value) => Number.isInteger(value) && Math.abs(value) <= 840,
    )
  )
    return [first, last];
}

const sourceDate = new Intl.DateTimeFormat("nl-NL", {
  timeZone: "UTC",
  day: "numeric",
  month: "short",
  year: "numeric",
});
const sourceClock = new Intl.DateTimeFormat("nl-NL", {
  timeZone: "UTC",
  hour: "2-digit",
  minute: "2-digit",
});
const sourceSeconds = new Intl.DateTimeFormat("nl-NL", {
  timeZone: "UTC",
  hour: "2-digit",
  minute: "2-digit",
  second: "2-digit",
});

function offsetSuffix(offset: number) {
  const absolute = Math.abs(offset);
  const hours = String(Math.floor(absolute / 60)).padStart(2, "0");
  const minutes = String(absolute % 60).padStart(2, "0");
  return offset === 0 ? "" : `${offset < 0 ? "-" : "+"}${hours}:${minutes}`;
}

function sourceTime(ms: number, offset: number, seconds = false) {
  const wallTime = ms + offset * 60_000;
  const clock = seconds ? sourceSeconds : sourceClock;
  return `${sourceDate.format(wallTime)}, ${clock.format(wallTime)} UTC${offsetSuffix(offset)}`;
}

export function locationElapsed(ms: number) {
  const seconds = Math.floor(ms / 1000);
  if (ms > 0 && seconds === 0) return labels.locationDurationSubsecond;
  if (seconds < 60)
    return labels.locationDurationSeconds.replace("{value}", String(seconds));
  const minutes = Math.floor(seconds / 60);
  const hours = Math.floor(minutes / 60);
  const minuteLabel = labels.locationDurationMinutes.replace(
    "{value}",
    String(minutes % 60),
  );
  if (hours === 0) return minuteLabel;
  const hourLabel = labels.locationDurationHours.replace(
    "{value}",
    String(hours),
  );
  return minutes % 60 === 0 ? hourLabel : `${hourLabel} ${minuteLabel}`;
}

const durationLabels: Partial<Record<LocationKind, string>> = {
  visit: labels.locationStayDuration,
  "manual-visit": labels.locationStayDuration,
  "manual-trip": labels.locationTripDuration,
  "phone-stop": labels.locationStayDuration,
  "google-trip": labels.locationTripDuration,
  "phone-trip": labels.locationTrackDuration,
};

export function locationItemDetails(
  item: LocationItem,
  timelineClock: Intl.DateTimeFormat,
) {
  const details: string[] = [];
  const durationLabel =
    item.kind === "phone-stop" && item.visitName?.arrivalMs == null
      ? labels.locationPhoneObservedWindow
      : durationLabels[item.kind];
  if (item.kind === "manual-visit" && item.start === item.end)
    details.push(labels.locationDepartureUnknown);
  else if (durationLabel && item.end >= item.start)
    details.push(
      durationLabel.replace("{duration}", locationElapsed(item.end - item.start)),
    );
  if (item.manualTrip) {
    const mode = correctedModes.get(item.manualTrip.mode ?? "");
    if (mode) details.push(mode);
    details.push(labels.locationManualTripEndpoints);
  }

  if (
    item.sourceOffsets &&
    item.sourceStart != null &&
    item.sourceEnd != null
  ) {
    const [first, last] = item.sourceOffsets;
    const reportOffset = (ms: number) =>
      timelineClock
        .formatToParts(ms)
        .find((part) => part.type === "timeZoneName")?.value;
    if (
      `GMT${offsetSuffix(first)}` !== reportOffset(item.sourceStart) ||
      `GMT${offsetSuffix(last)}` !== reportOffset(item.sourceEnd)
    ) {
      const start = sourceTime(item.sourceStart, first);
      const end = sourceTime(item.sourceEnd, last);
      const window =
        item.sourceStart === item.sourceEnd && first === last
          ? start
          : start === end
            ? `${sourceTime(item.sourceStart, first, true)} – ${sourceTime(item.sourceEnd, last, true)}`
            : `${start} – ${end}`;
      const label =
        item.kind === "visit" || item.kind === "google-trip"
          ? labels.locationGoogleSourceTimes
          : labels.locationPhoneSourceTimes;
      details.push(label.replace("{window}", window));
    }
  }
  return details;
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
  type TrackPoint = { at: number; position: Coordinate; gap: boolean; importedGpx?: boolean };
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
  for (const trip of report.manualTrips ?? []) {
    const startPoint = coordinate(trip.latitude, trip.longitude);
    const endPoint = coordinate(trip.endLatitude, trip.endLongitude);
    if (!startPoint || !endPoint) continue;
    items.push({
      id: manualTripKey(trip.id),
      kind: "manual-trip",
      title: trip.name,
      source: labels.locationManualTrip,
      start: Number(trip.startMs),
      end: Number(trip.endMs),
      shapes: [[startPoint], [endPoint]],
      manualTrip: trip,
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
        googleRecordId: row.id,
        tripMode: row.tripMode,
        sourceMode: row.category,
        sourceStart: at,
        sourceEnd: Number(row.endMs),
        sourceOffsets: offsets(row.startOffsetMinutes, row.endOffsetMinutes),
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
      { at: Number(point.observedAt), position, gap: !!point.gapBefore, importedGpx: point.importedGpx },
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
      sourceOffsets: offsets(
        activity.startOffsetMinutes,
        activity.endOffsetMinutes,
      ),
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
    const importedGpx = points[0].importedGpx;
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
      source: importedGpx ? labels.locationGpx : local ? labels.locationPhone : labels.locationGoogle,
      title:
        kind === "phone"
          ? (importedGpx ? labels.locationGpxTrack : labels.locationPhoneTrack)
          : kind === "simulation"
            ? labels.locationSimulation
            : labels.locationGooglePath,
      shapes: splitPath(
        points,
        (point) => point.position,
        (point) => point.gap,
      ),
      observations: points,
      importedGpx,
    });
  }

  items.sort((a, b) => a.start - b.start || a.id.localeCompare(b.id));
  return { items, fixes };
}
