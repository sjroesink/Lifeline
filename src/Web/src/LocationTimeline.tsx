import { lazy, Suspense, useEffect, useMemo, useRef, useState } from "react";
import { ownerApi, requireData } from "./data";
import { LocationSearch, type PlaceSearchMap } from "./LocationSearch";
import { TripSearch } from "./TripSearch";
import { LocationTravelSummary } from "./LocationTravelSummary";
import { LocationVisitMap } from "./LocationVisitMap";
import { LocationCalendar } from "./LocationCalendar";
import { LocationCorrectionEditor } from "./LocationCorrectionEditor";
import { LocationVisitNameEditor } from "./LocationVisitNameEditor";
import { GoogleRecordErase } from "./GoogleRecordErase";
import { LocationDayExport } from "./LocationDayExport";
import { LocationHours } from "./LocationHours";
import type { OsmPlaceSuggestion } from "./locationOsmSuggestions";
import {
  estimatedModeLabel,
  locationGroups,
  locationItemDetails,
  locationItems,
  manualTripKey,
  manualVisitKey,
  type LocationDay,
  type LocationItem,
  type ManualTrip,
  type ManualVisit,
} from "./locationHistory";
import labels from "./locales/nl.json";

const LocationMap = lazy(() => import("./LocationMap"));
const LocationPositionEditor = lazy(() => import("./LocationPositionEditor"));
const NearbyOsmPlace = lazy(() => import("./OsmPlaceResults").then((module) => ({ default: module.NearbyOsmPlace })));
const ManualVisitEditor = lazy(() => import("./ManualVisitEditor"));
const ManualTripEditor = lazy(() => import("./ManualTripEditor"));
const navigationDate = new Intl.DateTimeFormat("nl-NL", {
  dateStyle: "medium",
  timeZone: "UTC",
});
type VisitTarget = { id: string; day: string };
type SearchMapContext = PlaceSearchMap & { day: string };

export function LocationTimeline({
  day,
  chooseDay,
}: {
  day: string;
  chooseDay: (day: string) => void;
}) {
  const [target, setTarget] = useState<VisitTarget>();
  const [searchMap, setSearchMap] = useState<SearchMapContext>();
  const [historyRevision, setHistoryRevision] = useState(0);
  function openVisit(match: VisitTarget) {
    setTarget({ ...match });
    chooseDay(match.day);
  }
  function openDay(date: string) {
    setTarget(undefined);
    chooseDay(date);
  }
  return (
    <section
      className="panel location-timeline"
      aria-label={labels.locationTimeline}
    >
      <h2>{labels.locationTimeline}</h2>
      <LocationCalendar day={day} revision={historyRevision} chooseDay={openDay} />
      <LocationSearch
        key={historyRevision}
        day={day}
        open={openVisit}
        map={searchMap?.day === day ? searchMap : undefined}
      />
      <TripSearch key={`trips-${historyRevision}`} open={openVisit} />
      <LocationTravelSummary day={day} revision={historyRevision} openDay={openDay} />
      <LocationVisitMap day={day} revision={historyRevision} open={openVisit} />
      <LocationDayContent
        key={day}
        day={day}
        target={target?.day === day ? target : undefined}
        openVisit={openVisit}
        chooseDay={openDay}
        setSearchMap={setSearchMap}
        historyChanged={(next) => {
          if (next) openVisit(next);
          else setTarget(undefined);
          setHistoryRevision((value) => value + 1);
        }}
      />
    </section>
  );
}

function LocationDayContent({
  day,
  target,
  openVisit,
  chooseDay,
  setSearchMap,
  historyChanged,
}: {
  day: string;
  target?: VisitTarget;
  openVisit: (target: VisitTarget) => void;
  chooseDay: (day: string) => void;
  setSearchMap: (map?: SearchMapContext) => void;
  historyChanged: (target?: VisitTarget) => void;
}) {
  const [report, setReport] = useState<LocationDay>();
  const [error, setError] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const [focus, setFocus] = useState<{ id: string } | null>(null);
  const [refresh, setRefresh] = useState(0);
  const [editingPosition, setEditingPosition] = useState<{ id: string; suggested?: OsmPlaceSuggestion }>();
  const [manualEditor, setManualEditor] = useState<
    { kind: "visit"; item?: ManualVisit } | { kind: "trip"; item?: ManualTrip }
  >();
  const markerSelection = useRef<HTMLDivElement>(null);
  const visit = target?.id;
  useEffect(() => {
    const request = new AbortController();
    ownerApi
      .GET("/api/v1/location-history/day", {
        params: { query: { day, visit } },
        signal: request.signal,
      })
      .then((result) => {
        if (!request.signal.aborted) {
          setReport(requireData(result));
          setError(false);
        }
      })
      .catch(() => {
        if (!request.signal.aborted && navigator.onLine) setError(true);
      });
    return () => request.abort();
  }, [day, visit, refresh]);

  const { items, fixes } = useMemo(
    () => (report ? locationItems(report) : { items: [], fixes: [] }),
    [report],
  );
  const groups = useMemo(() => locationGroups(items, report?.visitMatches, report?.tripMatches),
    [items, report?.visitMatches, report?.tripMatches]);
  const markers = useMemo(
    () => [...items.filter((item) => item.shapes.length), ...fixes],
    [items, fixes],
  );
  const requested =
    target &&
    items.find(
      (item) =>
        item.id === target.id ||
        item.visitId === target.id ||
        item.tripId === target.id ||
        item.tripMode?.id === target.id ||
        item.visitName?.id === target.id,
    );
  useEffect(() => {
    if (requested) {
      setSelected(requested.id);
      if (requested.shapes.length) setFocus({ id: requested.id });
      markerSelection.current?.scrollIntoView({ block: "nearest" });
    }
  }, [target, requested]);
  const chosen =
    items.find((item) => item.id === selected) ??
    fixes.find((item) => item.id === selected);
  const otherSource = groups.find(group => group.length === 2 && group.some(item => item.id === selected))
    ?.find(item => item.id !== selected);
  const pin =
    chosen?.shapes.length === 1 && chosen.shapes[0].length === 1
      ? chosen.shapes[0][0]
      : undefined;
  const allowMapSearch = !error && !manualEditor && !editingPosition && !!report?.hasNearbyVisitSearch;
  const localBasemap = !!report?.localBasemap;
  const supportsRadius = !!report?.hasNearbyVisitSearchRadius;
  useEffect(() => {
    setSearchMap(allowMapSearch ? { day, items: markers, pin, selected: chosen?.id, localBasemap, supportsRadius } : undefined);
  }, [allowMapSearch, day, markers, pin, chosen?.id, localBasemap, supportsRadius, setSearchMap]);
  if (error) return <p role="status">{labels.locationDayFailed}</p>;
  if (report?.day !== day) return null;
  if (manualEditor) {
    function saved(id: string, date: string) {
      setManualEditor(undefined);
      historyChanged({ id, day: date });
      if (date === day) setRefresh((value) => value + 1);
    }
    const commonProps = {
      day, zone: report.zone, items: markers, localBasemap,
      close: () => setManualEditor(undefined),
      erased: () => {
        setManualEditor(undefined);
        setSelected(null);
        setFocus(null);
        historyChanged();
        setRefresh((value) => value + 1);
      },
    };
    return (
      <Suspense fallback={<p role="status">{labels.locationMapLoading}</p>}>
        {manualEditor.kind === "visit"
          ? <ManualVisitEditor {...commonProps} visit={manualEditor.item}
              saved={(visit, date) => saved(manualVisitKey(visit.id), date)} />
          : <ManualTripEditor {...commonProps} trip={manualEditor.item}
              saved={(trip, date) => saved(manualTripKey(trip.id), date)} />}
      </Suspense>
    );
  }

  const date = new Intl.DateTimeFormat("nl-NL", {
    timeZone: report.zone,
    day: "numeric",
    month: "short",
  });
  const clockOptions = {
    timeZone: report.zone,
    hour: "2-digit",
    minute: "2-digit",
    timeZoneName: "shortOffset",
  } as const;
  const clock = new Intl.DateTimeFormat("nl-NL", clockOptions);
  const clockWithSeconds = new Intl.DateTimeFormat("nl-NL", {
    ...clockOptions,
    second: "2-digit",
  });
  const timelineClock = new Intl.DateTimeFormat("en", {
    timeZone: report.zone,
    timeZoneName: "longOffset",
    hour: "numeric",
  });
  const picking =
    !!chosen?.visitId &&
    report.canEditVisitPosition &&
    editingPosition?.id === chosen.id;
  const nearbyCenter = chosen && !chosen.placeName && !otherSource?.placeName
    ? chosen.sourcePosition ?? pin
    : undefined;
  const { previous, next } = report.navigation ?? {};
  function displayTime(start: number, end: number) {
    const first = date.format(start),
      last = date.format(end);
    if (start === end) return `${first}, ${clock.format(start)}`;
    const formatter =
      first === last && clock.format(start) === clock.format(end)
        ? clockWithSeconds
        : clock;
    const suffix = first === last ? "" : `${last}, `;
    return `${first}, ${formatter.format(start)} – ${suffix}${formatter.format(end)}`;
  }

  const renderItem = (item: LocationItem) => {
    const content = (
      <>
        <span className="location-item-head">
          <strong>{item.title}</strong>
          <small>{item.source}</small>
        </span>
        <span>{displayTime(item.start, item.end)}</span>
        {locationItemDetails(item, timelineClock).map((detail) => (
          <small key={detail}>{detail}</small>
        ))}
        {item.reusedName && <small>{labels.locationKnownPlace}</small>}
        {(item.visitName?.arrivalMs != null ||
          item.visitName?.position ||
          item.tripMode?.mode != null) && (
          <small>{labels.locationCorrected}</small>
        )}
        {item.visitName?.position && item.sourcePosition && (
          <small>
            {labels.locationOriginalPosition} ·{" "}
            {item.sourcePosition[1].toFixed(5)},{" "}
            {item.sourcePosition[0].toFixed(5)}
          </small>
        )}
        {item.visitName?.arrivalMs != null &&
          item.sourceStart != null &&
          item.sourceEnd != null && (
            <small>
              {labels.locationOriginalTimes.replace(
                "{window}",
                displayTime(item.sourceStart, item.sourceEnd),
              )}
            </small>
          )}
        {item.arrivalAfter != null && (
          <small>
            {labels.locationPhoneArrival.replace(
              "{window}",
              displayTime(item.arrivalAfter, item.start),
            )}
          </small>
        )}
        {item.departureBefore != null && (
          <small>
            {labels.locationPhoneDeparture.replace(
              "{window}",
              displayTime(item.end, item.departureBefore),
            )}
          </small>
        )}
        {item.distance != null && (
          <small>
            {(item.distance / 1000).toLocaleString("nl-NL", {
              maximumFractionDigits: 2,
            })}{" "}
            km
          </small>
        )}
        {item.untimed && <small>{labels.googleUntimedRoute}</small>}
      </>
    );
    return (
      <div
        key={item.id}
        className={`location-item location-${item.kind}`}
      >
        {item.shapes.length > 0 ||
        (report.canEditVisitNames && item.visitId) ||
        (report.canEditLocationCorrections &&
          (item.visitId || item.tripId)) ? (
          <button
            type="button"
            className="location-item-body"
            aria-pressed={selected === item.id}
            onClick={() => {
              setEditingPosition(undefined);
              setSelected(item.id);
              if (item.shapes.length) setFocus({ id: item.id });
            }}
          >
            {content}
          </button>
        ) : (
          <div
            className="location-item-body"
            aria-current={selected === item.id || undefined}
          >
            {content}
          </div>
        )}
      </div>
    );
  };

  return (
    <div ref={markerSelection}>
      {!picking && (previous || next) && (
        <nav
          className="location-day-navigation"
          aria-label={labels.locationRecordedDays}
        >
          {previous && (
            <button type="button" onClick={() => chooseDay(previous)}>
              {labels.locationPreviousRecordedDay.replace(
                "{date}",
                navigationDate.format(new Date(`${previous}T00:00:00Z`)),
              )}
            </button>
          )}
          {next && (
            <button type="button" onClick={() => chooseDay(next)}>
              {labels.locationNextRecordedDay.replace(
                "{date}",
                navigationDate.format(new Date(`${next}T00:00:00Z`)),
              )}
            </button>
          )}
        </nav>
      )}
      {!picking && (report.manualVisits || report.manualTrips) && (
        <div className="manual-visit-actions">
          {report.manualVisits && <button type="button" onClick={() => setManualEditor({ kind: "visit" })}>
            {labels.locationAddManualVisit}
          </button>}
          {report.manualTrips && <button type="button" onClick={() => setManualEditor({ kind: "trip" })}>
            {labels.locationAddManualTrip}
          </button>}
        </div>
      )}
      {!picking && <LocationDayExport key={day} day={day} hasLocations={fixes.length > 0 || items.some(item => item.kind !== "simulation")} />}
      {!picking && !!report.hours?.length && <LocationHours hours={report.hours} zone={report.zone} />}
      {target && !requested && (
        <p role="status">{labels.locationSearchMissing}</p>
      )}
      {!target && !items.length && !fixes.length && (
        <p role="status">{labels.locationDayEmpty}</p>
      )}
      {picking ? (
        <Suspense fallback={<p role="status">{labels.locationMapLoading}</p>}>
          <LocationPositionEditor
            key={chosen.id}
            day={day}
            item={chosen}
            items={markers}
            localBasemap={!!report.localBasemap}
            canEditNames={report.canSaveVisitNameWithPosition === true}
            initialSuggestion={editingPosition?.suggested}
            close={() => {
              setEditingPosition(undefined);
              setFocus({ id: chosen.id });
            }}
            refresh={() => setRefresh((value) => value + 1)}
          />
        </Suspense>
      ) : (
        markers.length > 0 && (
          <Suspense fallback={<p role="status">{labels.locationMapLoading}</p>}>
            <LocationMap
              items={markers}
              localBasemap={!!report.localBasemap}
              selected={selected}
              focus={focus}
              select={setSelected}
            />
          </Suspense>
        )
      )}
      <div className="location-selection" aria-live="polite">
        {chosen && (
          <p>
            <strong>{chosen.title}</strong> ·{" "}
            {displayTime(chosen.start, chosen.end)} · {chosen.source}
            {pin && (
              <small>
                {" "}
                · {pin[1].toFixed(5)}, {pin[0].toFixed(5)}
              </small>
            )}
            {locationItemDetails(chosen, timelineClock).map((detail) => (
              <span className="location-selection-detail" key={detail}>
                {detail}
              </span>
            ))}
          </p>
        )}
      </div>
      {!picking && otherSource && (
        <button type="button" onClick={() => {
          setSelected(otherSource.id);
          setFocus({ id: otherSource.id });
        }}>{labels.locationOtherSource}</button>
      )}
      {chosen?.manualVisit && (
        <button
          type="button"
          onClick={() => setManualEditor({ kind: "visit", item: chosen.manualVisit })}
        >
          {labels.locationEditManualVisit}
        </button>
      )}
      {chosen?.manualTrip && (
        <button type="button" onClick={() => setManualEditor({ kind: "trip", item: chosen.manualTrip })}>
          {labels.locationEditManualTrip}
        </button>
      )}
      {!picking && report.canEditVisitNames && chosen?.visitId && (
        <LocationVisitNameEditor
          key={`name-${chosen.id}`}
          day={day}
          visit={chosen}
          allowReuse={report.canReuseVisitNames}
          allowRadius={report.hasSavedPlaceRadius}
          onSaved={() => setRefresh((value) => value + 1)}
        />
      )}
      {!picking &&
        report.canEditLocationCorrections &&
        chosen &&
        (chosen.visitId || chosen.tripId) && (
          <LocationCorrectionEditor
            key={`correction-${chosen.id}`}
            day={day}
            zone={report.zone}
            item={chosen}
            onSaved={(next) => {
              if (next) openVisit(next);
              if (!next || next.day === day) setRefresh((value) => value + 1);
            }}
          />
        )}
      {!picking && report.canEditVisitPosition && chosen?.visitId && (
        <>
          {localBasemap && nearbyCenter && (
            <Suspense fallback={null}>
              <NearbyOsmPlace key={`${chosen.id}:${nearbyCenter.join(",")}`} center={nearbyCenter}
                review={(suggested) => setEditingPosition({ id: chosen.id, suggested })} />
            </Suspense>
          )}
          <button type="button" onClick={() => setEditingPosition({ id: chosen.id })}>
            {labels.locationEditPosition}
          </button>
        </>
      )}
      {!picking && report.canEraseGoogleRecords && chosen?.googleRecordId && (
        <GoogleRecordErase
          key={chosen.googleRecordId}
          id={chosen.googleRecordId}
          revision={chosen.visitName?.revision ?? chosen.tripMode?.revision ?? chosen.googleRecordId}
          title={chosen.title}
          erased={() => {
            setSelected(null);
            setFocus(null);
            historyChanged();
            setRefresh((value) => value + 1);
          }}
          refresh={() => setRefresh((value) => value + 1)}
        />
      )}
      {!picking && chosen?.travelEstimate && (
        <details className="location-search" key={`estimate-${chosen.id}`}>
          <summary>{labels.locationTravelEstimate}</summary>
          <ul>
            {chosen.travelEstimate.legs.map((leg) => (
              <li key={leg.startMs}>
                {displayTime(Number(leg.startMs), Number(leg.endMs))} ·{" "}
                {estimatedModeLabel(leg.mode)}
              </li>
            ))}
          </ul>
          {chosen.travelEstimate.truncated && (
            <p>{labels.locationTravelEstimateTruncated}</p>
          )}
        </details>
      )}
      {fixes.length > 0 && (
        <p className="location-fixes">
          {labels.locationFixCount.replace("{count}", String(fixes.length))}
        </p>
      )}
      {report.truncated && <p role="status">{labels.locationDayTruncated}</p>}
      {items.length > 0 && (
        <ol className="location-items">
          {groups.map(group => (
            <li key={group[0].id} className={group.length > 1 ? "location-source-group" : undefined}>
              {group.length > 1 && <p>{group[0].kind === "phone-trip" || group[0].kind === "google-trip"
                ? labels.locationMatchingTrips : labels.locationMatchingVisits}</p>}
              {group.map(renderItem)}
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}
