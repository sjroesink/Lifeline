import {
  lazy,
  Suspense,
  useEffect,
  useMemo,
  useRef,
  useState,
  type FormEvent,
} from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import type { Coordinate, LocationItem } from "./locationHistory";
import { LocationSavedPlaceSummary } from "./LocationSavedPlaceSummary";
import labels from "./locales/nl.json";

type SearchQuery = components["schemas"]["LocationSearchQuery"];
export type PlaceMatch = components["schemas"]["LocationSearchMatch"];
type SearchPage = components["schemas"]["LocationSearchPage"];
type SavedPlace = components["schemas"]["SavedLocationPlace"];
const LocationMap = lazy(() => import("./LocationMap"));

export type PlaceSearchMap = {
  items: LocationItem[];
  localBasemap: boolean;
  supportsRadius: boolean;
  pin?: Coordinate;
  selected?: string;
};

export function LocationSearch({
  open,
  day,
  map,
}: {
  open: (match: Pick<PlaceMatch, "id" | "day">) => void;
  day: string;
  map?: PlaceSearchMap;
}) {
  const [term, setTerm] = useState("");
  const [usePin, setUsePin] = useState(false);
  const [pickedPoint, setPickedPoint] = useState<Coordinate>();
  const [picking, setPicking] = useState(false);
  const [radius, setRadius] = useState(100);
  const [choosingPlace, setChoosingPlace] = useState(false);
  const [savedPlaces, setSavedPlaces] = useState<SavedPlace[]>();
  const [placeError, setPlaceError] = useState(false);
  const [savedPlace, setSavedPlace] = useState<SavedPlace>();
  const [showSummary, setShowSummary] = useState(false);
  const pin = map && (pickedPoint ?? map.pin);
  const near = usePin && !savedPlace ? pin : undefined;
  const selected = map?.selected;
  const mapFocus = useMemo(
    () => (!pickedPoint && selected ? { id: selected } : null),
    [pickedPoint, selected],
  );
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [query, setQuery] = useState<SearchQuery>();
  const [report, setReport] = useState<SearchPage>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);
  useEffect(() => {
    if (!choosingPlace) return;
    const request = new AbortController();
    setSavedPlaces(undefined);
    setPlaceError(false);
    ownerApi.GET("/api/v1/location-history/places", { signal: request.signal })
      .then(requireData)
      .then(({ places }) => { if (!request.signal.aborted) setSavedPlaces(places); })
      .catch(() => { if (!request.signal.aborted) setPlaceError(true); });
    return () => request.abort();
  }, [choosingPlace]);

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
    if (!savedPlace && !near && !term.trim()) return;
    if (from && to && from > to) {
      setError(labels.locationSearchDatesInvalid);
      return;
    }
    void search({
      term: near || savedPlace ? null : term.trim(),
      savedPlace: savedPlace?.id,
      near: near
        ? {
            latitude: near[1],
            longitude: near[0],
            radiusMeters: map?.supportsRadius ? radius : undefined,
          }
        : null,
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
      {picking && map ? (
        <section aria-label={labels.locationSearchPickOnMap}>
          <p>{labels.locationSearchPickInstruction}</p>
          <Suspense fallback={<p role="status">{labels.locationMapLoading}</p>}>
            <LocationMap
              items={map.items}
              localBasemap={map.localBasemap}
              selected={selected ?? null}
              focus={mapFocus}
              initialPosition={pickedPoint}
              select={() => {}}
              picker={{
                busy: false,
                label: labels.locationSearchUseMapPoint,
                save: (point) => {
                  setPickedPoint(point);
                  setUsePin(true);
                  setPicking(false);
                },
              }}
            />
          </Suspense>
          <button type="button" onClick={() => setPicking(false)}>
            {labels.cancel}
          </button>
        </section>
      ) : (
        <form className="location-search-fields" onSubmit={submit}>
          <button type="button" disabled={busy} aria-expanded={choosingPlace}
            onClick={() => setChoosingPlace((open) => !open)}>{labels.locationSavedPlaces}</button>
          {choosingPlace && (
            <section className="location-saved-places" aria-label={labels.locationSavedPlaces}>
              {placeError ? <p role="alert">{labels.locationSavedPlacesFailed}</p>
                : !savedPlaces ? <p role="status">{labels.locationSearchLoading}</p>
                : savedPlaces.length === 0 ? <p>{labels.locationSavedPlacesEmpty}</p>
                : <ol className="location-items">
                    {savedPlaces.map((place) => (
                      <li className="location-item" key={place.id}>
                        <button type="button" className="location-item-body" onClick={() => {
                          setSavedPlace(place);
                          setShowSummary(false);
                          setChoosingPlace(false);
                          setReport(undefined);
                        }}>
                          <strong>{place.name}</strong>
                          <small><time dateTime={place.day}>{place.day}</time></small>
                        </button>
                      </li>
                    ))}
                  </ol>}
            </section>
          )}
          {savedPlace && <div className="location-saved-selection">
            <p>{savedPlace.name}</p>
            {savedPlace.radiusMeters != null &&
              <p>{labels.locationSavedPlaceRadiusValue.replace("{meters}", String(savedPlace.radiusMeters))}</p>}
            <button type="button" disabled={busy} onClick={() => {
              setSavedPlace(undefined);
              setShowSummary(false);
              setReport(undefined);
            }}>{labels.locationSavedPlaceClear}</button>{" "}
            <button type="button" onClick={() => open({ id: savedPlace.visitId, day: savedPlace.day })}>{labels.locationSavedPlaceOrigin}</button>
            {" "}<button type="button" aria-expanded={showSummary} onClick={() => setShowSummary(!showSummary)}>
              {labels.locationPlaceSummary}
            </button>
          </div>}
          {!savedPlace && map && (
            <button
              type="button"
              disabled={busy}
              onClick={() => setPicking(true)}
            >
              {pickedPoint
                ? labels.locationSearchChangeMapPoint
                : labels.locationSearchPickOnMap}
            </button>
          )}
          {!savedPlace && pin && (
            <label className="check location-reuse-option">
              <input
                type="checkbox"
                checked={!!near}
                onChange={(event) => setUsePin(event.target.checked)}
              />
              {pickedPoint
                ? labels.locationSearchNearMapPoint
                : labels.locationSearchNearPin}
            </label>
          )}
          {near && map?.supportsRadius && (
            <label>
              {labels.locationSearchRadius}
              <select
                value={radius}
                onChange={(event) => setRadius(Number(event.target.value))}
              >
                <option value={100}>{labels.locationSearchRadius100}</option>
                <option value={500}>{labels.locationSearchRadius500}</option>
                <option value={1000}>{labels.locationSearchRadius1000}</option>
                <option value={5000}>{labels.locationSearchRadius5000}</option>
              </select>
            </label>
          )}
          {!savedPlace && !near && (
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
          <button type="submit" disabled={(!savedPlace && !near && !term.trim()) || busy}>
            {labels.locationSearchSubmit}
          </button>
        </form>
      )}
      {!picking && (
        <p>
          {savedPlace ? labels.locationSavedPlaceHint : near
            ? labels.locationSearchNearPinHint.replace(
                "{radius}",
                String(map?.supportsRadius ? radius : 100),
              )
            : labels.locationRecognizedVisitSearchHint}
        </p>
      )}
      {!picking && savedPlace && showSummary && (
        <LocationSavedPlaceSummary key={savedPlace.id} place={savedPlace} day={day} open={open} />
      )}
      {error && <p role="status">{error}</p>}
      {busy && <p role="status">{labels.locationSearchLoading}</p>}
      {report && !report.visits.length && (
        <p role="status">
          {report.nextCursor
            ? labels.locationSearchPartial
            : labels.locationSearchEmpty}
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
          {report.visits.length
            ? labels.locationSearchMore
            : labels.locationSearchContinue}
        </button>
      )}
    </details>
  );
}
