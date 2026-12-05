import { Temporal } from "@js-temporal/polyfill";
import { useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import { MomentField, momentAt } from "./EntryMoment";
import { correctionModes, type LocationItem } from "./locationHistory";
import labels from "./locales/nl.json";

type VisitTarget = { id: string; day: string };

export function LocationCorrectionEditor({
  day,
  zone,
  item,
  onSaved,
}: {
  day: string;
  zone: string;
  item: LocationItem;
  onSaved: (target?: VisitTarget) => void;
}) {
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [arrival, setArrival] = useState(() => startMoment(item.start));
  const [departure, setDeparture] = useState(() => startMoment(item.end));
  const [mode, setMode] = useState("");

  function startMoment(at: number) {
    return momentAt(new Date(at).toISOString(), zone);
  }
  function startEditing() {
    setArrival(startMoment(item.start));
    setDeparture(startMoment(item.end));
    const previous = item.tripMode?.mode ?? item.sourceMode;
    setMode(correctionModes.some(([key]) => key === previous) ? previous! : "");
    setError("");
    setEditing(true);
  }

  async function save(reset: boolean) {
    if (busy) return;
    setBusy(true);
    setError("");
    const revision =
      item.visitName?.revision ?? item.tripMode?.revision ?? null;
    try {
      if (item.visitId) {
        const arrivalMs = reset ? null : Date.parse(arrival.instant ?? "");
        const departureMs = reset ? null : Date.parse(departure.instant ?? "");
        const { response, data } = await ownerApi.POST(
          "/api/v1/location-history/visit-time",
          {
            params: { header: writeHeaders },
            body: {
              day,
              visitId: item.visitId,
              arrivalMs,
              departureMs,
              revision,
            },
          },
        );
        if (response.status === 404 || response.status === 409) {
          setError(labels.locationCorrectionStale);
          onSaved();
          return;
        }
        if (!response.ok || !data) throw new Error("Visit time update failed.");
        const first = Number(data.arrivalMs ?? item.sourceStart ?? item.start);
        const last = Number(data.departureMs ?? item.sourceEnd ?? item.end);
        const firstDay = Temporal.Instant.fromEpochMilliseconds(first)
          .toZonedDateTimeISO(zone)
          .toPlainDate()
          .toString();
        const lastDay = Temporal.Instant.fromEpochMilliseconds(
          Math.max(first, last - 1),
        )
          .toZonedDateTimeISO(zone)
          .toPlainDate()
          .toString();
        const nextDay = day >= firstDay && day <= lastDay ? day : firstDay;
        setEditing(false);
        onSaved({
          day: nextDay,
          id: item.kind === "visit" ? item.visitId : data.id,
        });
      } else if (item.tripId) {
        const { response } = await ownerApi.POST(
          "/api/v1/location-history/trip-mode",
          {
            params: { header: writeHeaders },
            body: {
              day,
              tripId: item.tripId,
              mode: reset ? null : mode,
              revision,
            },
          },
        );
        if (response.status === 404 || response.status === 409) {
          setError(labels.locationCorrectionStale);
          onSaved();
          return;
        }
        if (!response.ok) throw new Error("Travel mode update failed.");
        setEditing(false);
        onSaved();
      }
    } catch {
      setError(labels.locationCorrectionFailed);
    } finally {
      setBusy(false);
    }
  }

  if (!editing) {
    return (
      <button type="button" onClick={startEditing}>
        {item.visitId ? labels.locationEditTimes : labels.locationEditMode}
      </button>
    );
  }
  const valid = item.visitId
    ? !!arrival.instant &&
      !!departure.instant &&
      Date.parse(departure.instant) >= Date.parse(arrival.instant)
    : !!mode;
  return (
    <form
      className="location-search-fields"
      onSubmit={(event) => {
        event.preventDefault();
        if (valid) void save(false);
      }}
    >
      {item.visitId ? (
        <>
          <MomentField
            label={labels.locationArrivalTime}
            zone={zone}
            value={arrival}
            onChange={setArrival}
          />
          <MomentField
            label={labels.locationDepartureTime}
            zone={zone}
            value={departure}
            onChange={setDeparture}
          />
        </>
      ) : (
        <label>
          {labels.locationTravelMode}
          <select
            required
            value={mode}
            onChange={(event) => setMode(event.target.value)}
          >
            <option value="">{labels.locationChooseMode}</option>
            {correctionModes.map(([key, title]) => (
              <option key={key} value={key}>
                {title}
              </option>
            ))}
          </select>
        </label>
      )}
      <button disabled={busy || !valid}>{labels.locationCorrectionSave}</button>
      {(item.visitName?.arrivalMs != null || item.tripMode?.mode != null) && (
        <button type="button" disabled={busy} onClick={() => void save(true)}>
          {labels.locationCorrectionReset}
        </button>
      )}
      <button type="button" disabled={busy} onClick={() => setEditing(false)}>
        {labels.cancel}
      </button>
      {error && <span role="alert">{error}</span>}
    </form>
  );
}
