import { useEffect, useId, useRef, useState, type FormEvent } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import { correctionModes } from "./locationHistory";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Query = components["schemas"]["TripSearchQuery"];
type Page = components["schemas"]["TripSearchPage"];
type Match = components["schemas"]["TripSearchMatch"];

const sources = new Map([
  ["google", labels.locationGoogle],
  ["manual", labels.locationManualTrip],
  ["phone", labels.locationPhoneEstimate],
]);
const modes = new Map([
  ...correctionModes,
  ["VEHICLE", labels.locationEstimatedModes.VEHICLE],
  ["MIXED", labels.locationTripSearchMixed],
]);

export function TripSearch({ open }: { open: (match: Match) => void }) {
  const labelId = useId();
  const [term, setTerm] = useState("");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [mode, setMode] = useState("");
  const [source, setSource] = useState("");
  const [query, setQuery] = useState<Query>();
  const [report, setReport] = useState<Page>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);

  async function search(criteria: Query) {
    active.current?.abort();
    const request = new AbortController();
    active.current = request;
    setBusy(true);
    setError(undefined);
    if (!criteria.cursor) {
      setQuery(criteria);
      setReport(undefined);
    }
    try {
      const page = requireData(await ownerApi.POST("/api/v1/location-history/trips/search", {
        params: { header: writeHeaders }, body: criteria, signal: request.signal,
      }));
      if (!request.signal.aborted) {
        setReport((previous) => criteria.cursor && previous ? {
          ...page,
          trips: [...previous.trips, ...page.trips.filter((trip) => !previous.trips.some((match) => match.id === trip.id))],
          truncated: previous.truncated || page.truncated,
        } : page);
      }
    } catch {
      if (!request.signal.aborted) setError(labels.locationSearchFailed);
    } finally {
      if (!request.signal.aborted) setBusy(false);
    }
  }

  const canSearchName = !source || source === "manual";
  function submit(event: FormEvent) {
    event.preventDefault();
    if (from && to && from > to) {
      setError(labels.locationSearchDatesInvalid);
      return;
    }
    void search({ term: canSearchName ? term.trim() : null, from: from || null, to: to || null,
      mode: mode || null, source: source || null });
  }

  const clock = report && new Intl.DateTimeFormat("nl-NL", {
    timeZone: report.zone, day: "numeric", month: "short", year: "numeric",
    hour: "2-digit", minute: "2-digit", timeZoneName: "shortOffset",
  });
  return (
    <details className="location-search">
      <summary>{labels.locationTripSearch}</summary>
      <form className="location-search-fields" aria-label={labels.locationTripSearch} onSubmit={submit}>
        {canSearchName && <label>
          {labels.locationTripSearchName}
          <input type="search" autoComplete="off" maxLength={160} value={term}
            onChange={(event) => setTerm(event.target.value)} />
        </label>}
        <label>
          {labels.locationTripSearchFrom}
          <input type="date" min="1970-01-01" max="9998-12-31" value={from}
            onChange={(event) => setFrom(event.target.value)} />
        </label>
        <label>
          {labels.locationTripSearchTo}
          <input type="date" min="1970-01-01" max="9998-12-31" value={to}
            onChange={(event) => setTo(event.target.value)} />
        </label>
        <label>
          <span id={labelId + "-mode"}>{labels.locationTripSearchMode}</span>
          <select aria-labelledby={labelId + "-mode"} value={mode} onChange={(event) => setMode(event.target.value)}>
            <option value="">{labels.locationTripSearchAllModes}</option>
            {Array.from(modes, ([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
        </label>
        <label>
          <span id={labelId + "-source"}>{labels.locationTripSearchSource}</span>
          <select aria-labelledby={labelId + "-source"} value={source} onChange={(event) => setSource(event.target.value)}>
            <option value="">{labels.locationTripSearchAllSources}</option>
            {Array.from(sources, ([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
        </label>
        <button type="submit" disabled={busy}>{labels.locationSearchSubmit}</button>
      </form>
      {error && <p role="status">{error}</p>}
      {busy && <p role="status">{labels.locationTripSearchLoading}</p>}
      {report?.truncated && <p role="status">{labels.locationTripSearchTruncated}</p>}
      {report && !report.trips.length && <p role="status">
        {report.nextCursor ? labels.locationTripSearchPartial : labels.locationTripSearchEmpty}
      </p>}
      {!!report?.trips.length && <ol className="location-items">
        {report.trips.map((trip) => {
          const modeName = modes.get(trip.mode) ?? labels.locationEstimatedModeUnknown;
          const departure = clock?.format(Number(trip.startMs));
          const arrival = clock?.format(Number(trip.endMs));
          return (
            <li className="location-item" key={trip.id}>
              <button className="location-item-body" type="button" onClick={() => open(trip)}>
                <strong>{trip.name ?? modeName}</strong>
                <small>{departure === arrival ? departure : `${departure} – ${arrival}`}</small>
                <small>
                  {sources.get(trip.source)}
                  {trip.name && ` · ${modeName}`}
                  {trip.modeCorrected && ` · ${labels.locationCorrected}`}
                </small>
              </button>
            </li>
          );
        })}
      </ol>}
      {query && report?.nextCursor && <button type="button" disabled={busy}
        onClick={() => void search({ ...query, cursor: report.nextCursor })}>
        {report.trips.length ? labels.locationTripSearchMore : labels.locationSearchContinue}
      </button>}
    </details>
  );
}
