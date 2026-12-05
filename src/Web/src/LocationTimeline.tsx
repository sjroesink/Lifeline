import { lazy, Suspense, useEffect, useMemo, useRef, useState } from "react";
import { ownerApi, requireData } from "./data";
import { LocationSearch, type PlaceMatch } from "./LocationSearch";
import { LocationVisitNameEditor } from "./LocationVisitNameEditor";
import { locationItems, type LocationDay } from "./locationHistory";
import labels from "./locales/nl.json";

const LocationMap = lazy(() => import("./LocationMap"));

export function LocationTimeline({
  day,
  chooseDay,
}: {
  day: string;
  chooseDay: (day: string) => void;
}) {
  const [target, setTarget] = useState<PlaceMatch>();
  return (
    <section
      className="panel location-timeline"
      aria-label={labels.locationTimeline}
    >
      <h2>{labels.locationTimeline}</h2>
      <LocationSearch
        open={(match) => {
          setTarget({ ...match });
          chooseDay(match.day);
        }}
      />
      <LocationDayContent
        key={day}
        day={day}
        target={target?.day === day ? target : undefined}
      />
    </section>
  );
}

function LocationDayContent({
  day,
  target,
}: {
  day: string;
  target?: PlaceMatch;
}) {
  const [report, setReport] = useState<LocationDay>();
  const [error, setError] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const [focus, setFocus] = useState<{ id: string } | null>(null);
  const [refresh, setRefresh] = useState(0);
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
  const markers = useMemo(
    () => [...items.filter((item) => item.shapes.length), ...fixes],
    [items, fixes],
  );
  const requested =
    target &&
    items.find(
      (item) => item.visitId === target.id || item.visitName?.id === target.id,
    );
  useEffect(() => {
    if (requested) {
      setSelected(requested.id);
      if (requested.shapes.length) setFocus({ id: requested.id });
      markerSelection.current?.scrollIntoView({ block: "nearest" });
    }
  }, [target, requested]);
  if (error) return <p role="status">{labels.locationDayFailed}</p>;
  if (report?.day !== day) return null;
  if (!items.length && !fixes.length)
    return (
      <p role="status">
        {target ? labels.locationSearchMissing : labels.locationDayEmpty}
      </p>
    );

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
  const chosen = [...items, ...fixes].find((item) => item.id === selected);
  const pin =
    chosen?.shapes.length === 1 && chosen.shapes[0].length === 1
      ? chosen.shapes[0][0]
      : null;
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

  return (
    <div ref={markerSelection}>
      {target && !requested && (
        <p role="status">{labels.locationSearchMissing}</p>
      )}
      {markers.length > 0 && (
        <>
          <Suspense fallback={<p role="status">{labels.locationMapLoading}</p>}>
            <LocationMap
              items={markers}
              localBasemap={!!report.localBasemap}
              selected={selected}
              focus={focus}
              select={setSelected}
            />
          </Suspense>
        </>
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
          </p>
        )}
      </div>
      {report.canEditVisitNames && chosen?.visitId && (
        <LocationVisitNameEditor
          key={chosen.id}
          day={day}
          visit={chosen}
          onSaved={() => setRefresh((value) => value + 1)}
        />
      )}
      {fixes.length > 0 && (
        <p className="location-fixes">
          {labels.locationFixCount.replace("{count}", String(fixes.length))}
        </p>
      )}
      {report.truncated && <p role="status">{labels.locationDayTruncated}</p>}
      {items.length > 0 && (
        <ol className="location-items">
          {items.map((item) => {
            const content = (
              <>
                <span className="location-item-head">
                  <strong>{item.title}</strong>
                  <small>{item.source}</small>
                </span>
                <span>{displayTime(item.start, item.end)}</span>
                {item.kind === "phone-stop" && (
                  <small>
                    {labels.locationPhoneObservedWindow.replace(
                      "{minutes}",
                      String(Math.floor((item.end - item.start) / 60000)),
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
              <li
                key={item.id}
                className={`location-item location-${item.kind}`}
              >
                {item.shapes.length > 0 ||
                (report.canEditVisitNames && item.visitId) ? (
                  <button
                    type="button"
                    className="location-item-body"
                    aria-pressed={selected === item.id}
                    onClick={() => {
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
              </li>
            );
          })}
        </ol>
      )}
    </div>
  );
}
