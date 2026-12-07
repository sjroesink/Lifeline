import { Temporal } from "@js-temporal/polyfill";
import { type FormEvent, useEffect, useRef, useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import { editableZone, MomentField, momentAt } from "./EntryMoment";
import {
  manualVisitKey,
  type Coordinate,
  type LocationItem,
  type ManualVisit,
} from "./locationHistory";
import LocationMap from "./LocationMap";
import { OsmPlaceResults, useOsmPlaceSearch } from "./OsmPlaceResults";
import labels from "./locales/nl.json";

export default function ManualVisitEditor({
  day,
  zone,
  visit,
  items,
  localBasemap,
  close,
  saved,
  erased,
}: {
  day: string;
  zone: string;
  visit?: ManualVisit;
  items: LocationItem[];
  localBasemap: boolean;
  close: () => void;
  saved: (visit: ManualVisit, day: string) => void;
  erased: () => void;
}) {
  const timeZone = editableZone(zone);
  const [id] = useState(() => visit?.id ?? crypto.randomUUID());
  const [name, setName] = useState(visit?.name ?? "");
  const [arrival, setArrival] = useState(() =>
    momentAt(
      visit ? new Date(Number(visit.startMs)).toISOString() : null,
      timeZone,
    ),
  );
  const [departure, setDeparture] = useState(() =>
    momentAt(
      visit && Number(visit.endMs) > Number(visit.startMs)
        ? new Date(Number(visit.endMs)).toISOString()
        : null,
      timeZone,
    ),
  );
  const [pin, setPin] = useState<Coordinate | null>(() =>
    visit ? [Number(visit.longitude), Number(visit.latitude)] : null,
  );
  const [suggestedPin, setSuggestedPin] = useState<Coordinate>();
  const { state: suggestions, search, clear } = useOsmPlaceSearch();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [confirmErase, setConfirmErase] = useState(false);
  const editor = useRef<HTMLFormElement>(null);
  const [focus] = useState(() =>
    visit ? { id: manualVisitKey(visit.id) } : null,
  );

  useEffect(() => {
    editor.current?.scrollIntoView({ block: "start" });
    editor.current?.focus({ preventScroll: true });
  }, []);

  async function save(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    if (!pin) {
      setError(labels.locationManualPinRequired);
      return;
    }
    const startMs = Date.parse(arrival.instant ?? "");
    const endMs = departure.wall
      ? Date.parse(departure.instant ?? "")
      : startMs;
    if (
      !Number.isFinite(startMs) ||
      !Number.isFinite(endMs) ||
      endMs < startMs
    ) {
      setError(labels.locationManualVisitTimeInvalid);
      return;
    }
    setBusy(true);
    setError("");
    try {
      const { data, response } = await ownerApi.POST(
        "/api/v1/location-history/manual-visits",
        {
          params: { header: writeHeaders },
          body: {
            id,
            name: name.trim(),
            startMs,
            endMs,
            latitude: pin[1],
            longitude: pin[0],
            revision: visit?.revision ?? null,
          },
        },
      );
      if (data) {
        const dateAt = (ms: number) =>
          Temporal.Instant.fromEpochMilliseconds(ms)
            .toZonedDateTimeISO(timeZone)
            .toPlainDate()
            .toString();
        const first = dateAt(startMs);
        const last = dateAt(Math.max(startMs, endMs - 1));
        saved(data, first <= day && day <= last ? day : first);
      } else {
        setError(
          [404, 409, 410].includes(response.status)
            ? labels.locationManualVisitConflict
            : labels.locationManualVisitSaveFailed,
        );
      }
    } catch {
      setError(labels.locationManualVisitSaveFailed);
    } finally {
      setBusy(false);
    }
  }

  async function erase() {
    if (busy || !visit) return;
    setBusy(true);
    setError("");
    try {
      const { response } = await ownerApi.DELETE(
        "/api/v1/location-history/manual-visits/{id}",
        {
          params: {
            path: { id },
            header: { ...writeHeaders, "If-Match": '"' + visit.revision + '"' },
          },
        },
      );
      if (!response.ok) throw new Error("Manual visit erasure failed.");
      erased();
    } catch {
      setError(labels.locationManualVisitDeleteFailed);
    } finally {
      setBusy(false);
    }
  }

  return (
    <form
      ref={editor}
      tabIndex={-1}
      aria-label={
        visit ? labels.locationEditManualVisit : labels.locationAddManualVisit
      }
      onSubmit={(event) => void save(event)}
      className="manual-visit-editor"
    >
      <label>
        {labels.locationSearchName}
        <input
          required
          maxLength={160}
          value={name}
          onChange={(event) => setName(event.target.value)}
        />
      </label>
      <MomentField
        label={labels.locationArrivalTime}
        zone={timeZone}
        value={arrival}
        suggestedDay={visit ? undefined : day}
        onChange={setArrival}
      />
      <MomentField
        label={labels.locationDepartureTime}
        zone={timeZone}
        value={departure}
        suggestedDay={visit ? undefined : day}
        required={false}
        onChange={setDeparture}
      />
      <p>{labels.locationMapCenterInstruction}</p>
      <LocationMap
        items={items}
        localBasemap={localBasemap}
        selected={focus?.id ?? null}
        focus={suggestedPin ? null : focus}
        initialPosition={suggestedPin}
        select={() => {}}
        picker={{
          save: (point) => {
            setPin(point);
            setError("");
            clear();
          },
          busy,
          label: labels.locationSelectManualPin,
          search: localBasemap ? {
            run: (center) => void search(center),
            busy: suggestions.kind === "loading",
            label: labels.locationOsmSuggest,
          } : undefined,
        }}
      />
      {localBasemap && (
        <OsmPlaceResults state={suggestions} busy={busy} manual choose={(place) => {
          setName(place.name);
          setPin(place.position);
          setSuggestedPin(place.position);
          setError("");
          clear();
        }} />
      )}
      {pin && (
        <output aria-label={labels.locationSelectManualPin}>
          {pin[1].toFixed(5)}, {pin[0].toFixed(5)}
        </output>
      )}
      {error && <p role="alert">{error}</p>}
      <div className="manual-visit-actions">
        <button type="submit" disabled={busy || confirmErase}>
          {labels.save}
        </button>
        <button type="button" disabled={busy} onClick={close}>
          {labels.cancel}
        </button>
        {visit && !confirmErase && (
          <button
            type="button"
            disabled={busy}
            onClick={() => setConfirmErase(true)}
          >
            {labels.locationDeleteManualVisit}
          </button>
        )}
        {confirmErase && (
          <>
            <p>{labels.locationConfirmDeleteManualVisit}</p>
            <button type="button" disabled={busy} onClick={() => void erase()}>
              {labels.locationDeleteManualVisit}
            </button>
          </>
        )}
      </div>
    </form>
  );
}
