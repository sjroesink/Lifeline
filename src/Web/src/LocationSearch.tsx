import { useEffect, useRef, useState, type FormEvent } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import type { Coordinate } from "./locationHistory";
import labels from "./locales/nl.json";

type SearchQuery = components["schemas"]["LocationSearchQuery"];
export type PlaceMatch = components["schemas"]["LocationSearchMatch"];
type SearchPage = components["schemas"]["LocationSearchPage"];

export function LocationSearch({
  open,
  pin,
}: {
  open: (match: PlaceMatch) => void;
  pin?: Coordinate;
}) {
  const [term, setTerm] = useState("");
  const [usePin, setUsePin] = useState(false);
  const near = usePin ? pin : undefined;
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [query, setQuery] = useState<SearchQuery>();
  const [report, setReport] = useState<SearchPage>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);

  async function search(criteria: SearchQuery) {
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
      const page = requireData(
        await ownerApi.POST("/api/v1/location-history/search", {
          params: { header: writeHeaders },
          body: { ...criteria, includePhoneNames: true },
          signal: request.signal,
        }),
      );
      if (!request.signal.aborted) {
        setReport((previous) => ({
          ...page,
          visits: criteria.cursor
            ? [...(previous?.visits ?? []), ...page.visits]
            : page.visits,
        }));
      }
    } catch {
      if (!request.signal.aborted) setError(labels.locationSearchFailed);
    } finally {
      if (!request.signal.aborted) setBusy(false);
    }
  }

  function submit(event: FormEvent) {
    event.preventDefault();
    if (!near && !term.trim()) return;
    if (from && to && from > to) {
      setError(labels.locationSearchDatesInvalid);
      return;
    }
    void search({
      term: near ? null : term.trim(),
      near: near ? { latitude: near[1], longitude: near[0] } : null,
      from: from || null,
      to: to || null,
    });
  }

  const clock =
    report &&
    new Intl.DateTimeFormat("nl-NL", {
      timeZone: report.zone,
      dateStyle: "medium",
      timeStyle: "short",
    });
  return (
    <details className="location-search">
      <summary>{labels.locationSearch}</summary>
      <form className="location-search-fields" onSubmit={submit}>
        {pin && (
          <label className="check location-reuse-option">
            <input
              type="checkbox"
              checked={!!near}
              onChange={(event) => setUsePin(event.target.checked)}
            />
            {labels.locationSearchNearPin}
          </label>
        )}
        {!near && (
          <label>
            {labels.locationSearchName}
            <input
              type="search"
              autoComplete="off"
              required
              maxLength={160}
              value={term}
              onChange={(event) => setTerm(event.target.value)}
            />
          </label>
        )}
        <label>
          {labels.locationSearchFrom}
          <input
            type="date"
            min="1970-01-01"
            max="9998-12-31"
            value={from}
            onChange={(event) => setFrom(event.target.value)}
          />
        </label>
        <label>
          {labels.locationSearchTo}
          <input
            type="date"
            min="1970-01-01"
            max="9998-12-31"
            value={to}
            onChange={(event) => setTo(event.target.value)}
          />
        </label>
        <button type="submit" disabled={(!near && !term.trim()) || busy}>
          {labels.locationSearchSubmit}
        </button>
      </form>
      <p>
        {near
          ? labels.locationSearchNearPinHint
          : labels.locationRecognizedVisitSearchHint}
      </p>
      {error && <p role="status">{error}</p>}
      {busy && <p role="status">{labels.locationSearchLoading}</p>}
      {report && !report.visits.length && (
        <p role="status">
          {report.nextCursor ? labels.locationSearchPartial : labels.locationSearchEmpty}
        </p>
      )}
      {report && report.visits.length > 0 && (
        <ol className="location-items">
          {report.visits.map((visit) => (
            <li className="location-item" key={visit.id}>
              <button
                className="location-item-body"
                type="button"
                onClick={() => open(visit)}
              >
                <strong>{visit.name ?? labels.googleUnknownPlace}</strong>
                <small>{clock?.format(Number(visit.startMs))}</small>
              </button>
            </li>
          ))}
        </ol>
      )}
      {query && report?.nextCursor && (
        <button
          type="button"
          disabled={busy}
          onClick={() => void search({ ...query, cursor: report.nextCursor })}
        >
          {report.visits.length ? labels.locationSearchMore : labels.locationSearchContinue}
        </button>
      )}
    </details>
  );
}
