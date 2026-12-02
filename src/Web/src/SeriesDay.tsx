import { useEffect, useState } from "react";
import {
  readMeasurementPage,
  type MeasurementPage,
  type SeriesDescriptor,
} from "./data";
import labels from "./locales/nl.json";

export function SeriesDay({
  series,
  day,
  zone,
}: {
  series: SeriesDescriptor;
  day: string;
  zone: string;
}) {
  const [cursors, setCursors] = useState<(string | null)[]>([null]);
  const cursor = cursors[cursors.length - 1];
  const [reply, setReply] = useState<{
    cursor: string | null;
    page?: MeasurementPage;
    error?: string;
  }>();
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let active = true;
    readMeasurementPage(series, day, cursor)
      .then((page) => {
        if (active) setReply({ cursor, page });
      })
      .catch((error) => {
        if (active) setReply({ cursor, error: error.message });
      });
    return () => {
      active = false;
    };
  }, [series, day, cursor, attempt]);
  const page = reply?.cursor === cursor ? reply.page : undefined;
  const error = reply?.cursor === cursor ? reply.error : undefined;
  const clock = new Intl.DateTimeFormat("nl-NL", {
    timeZone: zone,
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    timeZoneName: "shortOffset",
  });
  return (
    <>
      {error ? (
        <p role="alert">
          {error}{" "}
          <button
            onClick={() => {
              setReply(undefined);
              setAttempt((n) => n + 1);
            }}
          >
            {labels.retryPointPage}
          </button>
        </p>
      ) : (
        !page && <p role="status">{labels.loadingMeasurements}</p>
      )}
      {page && (
        <>
          <p>
            {page.points.length} {labels.pointsOn} {day} ·{" "}
            {labels.measurementPage} {cursors.length}
          </p>
          <div className="measurements">
            {page.points.map((p) => (
              <div className="section-head" key={p.at + "/" + p.dataset}>
                <time dateTime={p.at} title={p.at}>
                  {clock.format(new Date(p.at))}
                </time>
                <span>
                  {p.value ?? p.state ?? labels.unknown} {p.unit}
                </span>
              </div>
            ))}
          </div>
        </>
      )}
      <div className="actions">
        {cursors.length > 1 && (
          <button onClick={() => setCursors((items) => items.slice(0, -1))}>
            {labels.previousMeasurements}
          </button>
        )}
        {page?.nextCursor && (
          <button onClick={() => setCursors([...cursors, page.nextCursor])}>
            {labels.nextMeasurements}
          </button>
        )}
      </div>
    </>
  );
}
