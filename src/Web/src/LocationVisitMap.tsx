import { lazy, Suspense, useEffect, useMemo, useRef, useState } from "react";
import { dayShift, ownerApi, requireData } from "./data";
import type { LocationItem } from "./locationHistory";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Report = components["schemas"]["VisitMapReport"];
type Visit = components["schemas"]["VisitMapEntry"];
type Pin = components["schemas"]["VisitMapPin"];
type Period = { from: string; to: string };
const minimumDay = "1970-01-01";
const maximumDay = "9998-12-31";
const LocationMap = lazy(() => import("./LocationMap"));
const sources: Record<string, string> = {
  google: labels.locationGoogle,
  phone: labels.locationPhoneEstimate,
  manual: labels.locationManualVisit,
  matched: labels.locationVisitMapMatched,
};

function pinName(pin: Pin) {
  return pin.visits.find(visit => visit.name)?.name ?? labels.locationVisitMapUnnamed;
}

export function LocationVisitMap({ day, revision, open }: { day: string; revision: number; open: (visit: Visit) => void }) {
  const details = useRef<HTMLDetailsElement>(null);
  const [expanded, setExpanded] = useState(false);
  return (
    <details className="location-search" ref={details} onToggle={(event) => setExpanded(event.currentTarget.open)}>
      <summary>{labels.locationVisitMap}</summary>
      {expanded && <VisitMapPeriod day={day} revision={revision} open={(visit) => {
        if (details.current) details.current.open = false;
        open(visit);
      }} />}
    </details>
  );
}

function VisitMapPeriod({ day, revision, open }: { day: string; revision: number; open: (visit: Visit) => void }) {
  const [period, setPeriod] = useState<Period>(() => {
    const start = dayShift(day, -6);
    return { from: start < minimumDay ? minimumDay : start, to: day };
  });
  const [query, setQuery] = useState(period);
  const [report, setReport] = useState<Report>();
  const [busy, setBusy] = useState(true);
  const [failed, setFailed] = useState(false);
  const valid = period.from >= minimumDay && period.to <= maximumDay && period.from <= period.to &&
    Date.parse(period.to) - Date.parse(period.from) <= 30 * 86_400_000;
  useEffect(() => {
    const request = new AbortController();
    setBusy(true);
    setFailed(false);
    setReport(undefined);
    ownerApi.GET("/api/v1/location-history/visit-map", { params: { query }, signal: request.signal })
      .then(requireData)
      .then((value) => { if (!request.signal.aborted) setReport(value); })
      .catch(() => { if (!request.signal.aborted) setFailed(true); })
      .finally(() => { if (!request.signal.aborted) setBusy(false); });
    return () => request.abort();
  }, [query, revision]);

  return (
    <>
      <form className="location-search-fields" aria-label={labels.locationVisitMap} onSubmit={(event) => {
        event.preventDefault();
        if (valid) setQuery({ ...period });
      }}>
        <label>{labels.locationSearchFrom}
          <input type="date" min={minimumDay} max={maximumDay} required value={period.from}
            onChange={(event) => setPeriod({ ...period, from: event.target.value })} />
        </label>
        <label>{labels.locationSearchTo}
          <input type="date" min={minimumDay} max={maximumDay} required value={period.to}
            onChange={(event) => setPeriod({ ...period, to: event.target.value })} />
        </label>
        <button disabled={!valid || busy}>{labels.locationPlaceSummaryShow}</button>
      </form>
      {!valid && <p role="status">{labels.locationPlaceSummaryDates}</p>}
      {busy && <p role="status">{labels.locationSearchLoading}</p>}
      {failed && <p role="status">{labels.locationPlaceSummaryFailed}</p>}
      {report && period.from === query.from && period.to === query.to && <VisitMapResult report={report} open={open} />}
    </>
  );
}

function VisitMapResult({ report, open }: { report: Report; open: (visit: Visit) => void }) {
  const [selected, setSelected] = useState<string | null>(null);
  const [focus, setFocus] = useState<{ id: string } | null>(null);
  const items = useMemo<LocationItem[]>(() => report.pins.map(pin => ({
    id: pin.id, kind: "visit", title: pinName(pin), source: labels.locationVisitMap,
    start: Number(pin.visits[0].startMs), end: Number(pin.visits[0].endMs ?? pin.visits[0].startMs),
    shapes: [[[Number(pin.longitude), Number(pin.latitude)]]],
  })), [report]);
  const time = new Intl.DateTimeFormat("nl-NL", {
    day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit",
    timeZoneName: "shortOffset", timeZone: report.zone,
  });
  const active = report.pins.find(pin => pin.id === selected);
  const visited = report.pins.reduce((count, pin) => count + pin.visits.length, report.unmapped.length);
  const caption = labels.locationVisitMapCoverage.replace("{visits}", String(visited))
    .replace("{days}", String(report.daysWithData)).replace("{erased}", String(report.erasedDays));
  const optionCount = (count: number) => count === 1 ? labels.locationVisitMapCountSingle
    : labels.locationVisitMapCount.replace("{count}", String(count));

  function visitList(visits: Visit[]) {
    return (
      <ol className="location-items">
        {visits.map(visit => (
          <li key={visit.id} className="location-item">
            <button type="button" className="location-item-body" onClick={() => open(visit)}>
              <strong>{visit.name ?? labels.locationVisitMapUnnamed}</strong>
              <small>{time.format(Number(visit.startMs))} · {sources[visit.source] ?? labels.locationVisitMap}</small>
            </button>
          </li>
        ))}
      </ol>
    );
  }
  return (
    <section aria-label={labels.locationVisitMap}>
      <p>{caption} · {report.zone}</p>
      {report.truncated && <p role="status">{labels.locationVisitMapTruncated}</p>}
      {visited === 0 && <p>{labels.locationVisitMapEmpty}</p>}
      {items.length > 0 && <>
        <Suspense fallback={<p role="status">{labels.locationMapLoading}</p>}>
          <LocationMap items={items} selected={selected} focus={focus} localBasemap={report.localBasemap}
            select={(id) => { setSelected(id); setFocus(null); }} />
        </Suspense>
        <label>{labels.locationVisitMapChoosePin}
          <select value={selected ?? ""} onChange={(event) => {
            const id = event.target.value;
            setSelected(id || null);
            setFocus(id ? { id } : null);
          }}>
            <option value="">{labels.choose}</option>
            {report.pins.map(pin => <option key={pin.id} value={pin.id}>
              {pinName(pin)} · {optionCount(pin.visits.length)} · {time.format(Number(pin.visits[0].startMs))}
            </option>)}
          </select>
        </label>
        {active && visitList(active.visits)}
      </>}
      {report.unmapped.length > 0 && <details>
        <summary>{labels.locationVisitMapUnmapped.replace("{count}", String(report.unmapped.length))}</summary>
        {visitList(report.unmapped)}
      </details>}
    </section>
  );
}
