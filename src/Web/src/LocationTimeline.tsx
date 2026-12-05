import { lazy, Suspense, useEffect, useMemo, useState } from "react";
import { ownerApi, requireData } from "./data";
import { locationItems, type LocationDay } from "./locationHistory";
import labels from "./locales/nl.json";

const LocationMap = lazy(() => import("./LocationMap"));

export function LocationTimeline({ day }: { day: string }) {
  const [report, setReport] = useState<LocationDay>();
  const [error, setError] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const [focus, setFocus] = useState<{ id: string } | null>(null);
  useEffect(() => {
    const request = new AbortController();
    ownerApi
      .GET("/api/v1/location-history/day", {
        params: { query: { day } },
        signal: request.signal,
      })
      .then((result) => {
        if (!request.signal.aborted) setReport(requireData(result));
      })
      .catch(() => {
        if (!request.signal.aborted && navigator.onLine) setError(true);
      });
    return () => request.abort();
  }, [day]);

  const { items, fixes } = useMemo(
    () => (report ? locationItems(report) : { items: [], fixes: [] }),
    [report],
  );
  const markers = useMemo(
    () => [...items.filter((item) => item.shapes.length), ...fixes],
    [items, fixes],
  );
  if (error) return <p role="status">{labels.locationDayFailed}</p>;
  if (report?.day !== day || (!items.length && !fixes.length)) return null;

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
  const chosen = markers.find((item) => item.id === selected);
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
    <section
      className="panel location-timeline"
      aria-label={labels.locationTimeline}
    >
      <h2>{labels.locationTimeline}</h2>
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
        </>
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
                {item.shapes.length > 0 ? (
                  <button
                    type="button"
                    className="location-item-body"
                    aria-pressed={selected === item.id}
                    onClick={() => {
                      setSelected(item.id);
                      setFocus({ id: item.id });
                    }}
                  >
                    {content}
                  </button>
                ) : (
                  <div className="location-item-body">{content}</div>
                )}
              </li>
            );
          })}
        </ol>
      )}
    </section>
  );
}
