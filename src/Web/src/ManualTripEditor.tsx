import { Temporal } from "@js-temporal/polyfill";
import { type FormEvent, useEffect, useRef, useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import { editableZone, MomentField, momentAt } from "./EntryMoment";
import LocationMap from "./LocationMap";
import { correctionModes, type Coordinate, type LocationItem, type ManualTrip } from "./locationHistory";
import labels from "./locales/nl.json";

type Endpoint = "start" | "end";
const endpointLabels = {
  start: { choose: labels.locationManualTripChooseStart, use: labels.locationManualTripUseStart },
  end: { choose: labels.locationManualTripChooseEnd, use: labels.locationManualTripUseEnd },
};

export default function ManualTripEditor({
  day, zone, trip, items, localBasemap, close, saved, erased,
}: {
  day: string;
  zone: string;
  trip?: ManualTrip;
  items: LocationItem[];
  localBasemap: boolean;
  close: () => void;
  saved: (trip: ManualTrip, day: string) => void;
  erased: () => void;
}) {
  const timeZone = editableZone(zone);
  const [id] = useState(() => trip?.id ?? crypto.randomUUID());
  const [name, setName] = useState(trip?.name ?? "");
  const [mode, setMode] = useState(trip?.mode ?? "");
  const [start, setStart] = useState(() =>
    momentAt(trip ? new Date(Number(trip.startMs)).toISOString() : null, timeZone),
  );
  const [end, setEnd] = useState(() =>
    momentAt(trip ? new Date(Number(trip.endMs)).toISOString() : null, timeZone),
  );
  const [points, setPoints] = useState<Partial<Record<Endpoint, Coordinate>>>(() =>
    trip ? {
      start: [Number(trip.longitude), Number(trip.latitude)],
      end: [Number(trip.endLongitude), Number(trip.endLatitude)],
    } : {},
  );
  const [initialPosition] = useState(() => points.start);
  const [endpoint, setEndpoint] = useState<Endpoint>("start");
  const [busy, setBusy] = useState(false);
  const [confirmErase, setConfirmErase] = useState(false);
  const [error, setError] = useState("");
  const editor = useRef<HTMLFormElement>(null);
  useEffect(() => { editor.current?.focus({ preventScroll: true }); }, []);

  async function save(event: FormEvent) {
    event.preventDefault();
    if (busy || confirmErase) return;
    if (!points.start || !points.end) {
      setError(labels.locationManualTripPinsRequired);
      return;
    }
    const startMs = Date.parse(start.instant ?? "");
    const endMs = Date.parse(end.instant ?? "");
    if (!Number.isFinite(startMs) || !Number.isFinite(endMs) || endMs <= startMs) {
      setError(labels.locationManualTripTimeInvalid);
      return;
    }

    setBusy(true);
    setError("");
    try {
      const { data, response } = await ownerApi.POST("/api/v1/location-history/manual-trips", {
        params: { header: writeHeaders },
        body: {
          id, name: name.trim(), startMs, endMs,
          latitude: points.start[1], longitude: points.start[0],
          endLatitude: points.end[1], endLongitude: points.end[0],
          mode: mode || null, revision: trip?.revision ?? null,
        },
      });
      if (data) {
        const dateAt = (ms: number) => Temporal.Instant.fromEpochMilliseconds(ms)
          .toZonedDateTimeISO(timeZone).toPlainDate().toString();
        const first = dateAt(startMs);
        saved(data, first <= day && day <= dateAt(endMs - 1) ? day : first);
      } else {
        setError([404, 409, 410].includes(response.status)
          ? labels.locationManualTripConflict : labels.locationManualTripSaveFailed);
      }
    } catch {
      setError(labels.locationManualTripSaveFailed);
    } finally {
      setBusy(false);
    }
  }

  async function erase() {
    if (busy || !trip) return;
    setBusy(true);
    setError("");
    try {
      const { response } = await ownerApi.DELETE("/api/v1/location-history/manual-trips/{id}", {
        params: { path: { id }, header: { ...writeHeaders, "If-Match": '"' + trip.revision + '"' } },
      });
      if (!response.ok) throw new Error("Manual trip erasure failed.");
      erased();
    } catch {
      setError(labels.locationManualTripDeleteFailed);
    } finally {
      setBusy(false);
    }
  }

  return (
    <form ref={editor} tabIndex={-1} aria-label={trip ? labels.locationEditManualTrip : labels.locationAddManualTrip}
      onSubmit={(event) => void save(event)} className="manual-visit-editor">
      <label>
        {labels.locationManualTripName}
        <input required maxLength={160} value={name} onChange={(event) => setName(event.target.value)} />
      </label>
      <MomentField label={labels.locationManualTripStartTime} zone={timeZone} value={start}
        suggestedDay={trip ? undefined : day} onChange={setStart} />
      <MomentField label={labels.locationManualTripEndTime} zone={timeZone} value={end}
        suggestedDay={trip ? undefined : day} onChange={setEnd} />
      <label>
        {labels.locationManualTripMode}
        <select value={mode} onChange={(event) => setMode(event.target.value)}>
          <option value="">{labels.locationManualTripModeUnset}</option>
          {correctionModes.map(([value, name]) => <option key={value} value={value}>{name}</option>)}
        </select>
      </label>
      <p>{labels.locationMapCenterInstruction}</p>
      <div className="manual-visit-actions">
        {(["start", "end"] as const).map((side) => {
          const point = points[side];
          return (
            <div key={side}>
              <button type="button" aria-pressed={endpoint === side} disabled={busy} onClick={() => setEndpoint(side)}>
                {endpointLabels[side].choose}
              </button>
              {point && <output aria-label={endpointLabels[side].use}> {point[1].toFixed(5)}, {point[0].toFixed(5)}</output>}
            </div>
          );
        })}
      </div>
      <LocationMap items={items} localBasemap={localBasemap} selected={null} focus={null}
        initialPosition={initialPosition} select={() => {}}
        picker={{
          save: (point) => {
            setPoints({ ...points, [endpoint]: point });
            setError("");
            if (endpoint === "start" && !points.end) setEndpoint("end");
          },
          busy,
          label: endpointLabels[endpoint].use,
        }} />
      {error && <p role="alert">{error}</p>}
      <div className="manual-visit-actions">
        {!confirmErase && <button type="submit" disabled={busy}>{labels.save}</button>}
        <button type="button" disabled={busy} onClick={confirmErase ? () => setConfirmErase(false) : close}>
          {labels.cancel}
        </button>
        {trip && (
          <button type="button" disabled={busy} onClick={confirmErase ? () => void erase() : () => setConfirmErase(true)}>
            {labels.locationDeleteManualTrip}
          </button>
        )}
        {confirmErase && <p role="status">{labels.locationConfirmDeleteManualTrip}</p>}
      </div>
    </form>
  );
}
