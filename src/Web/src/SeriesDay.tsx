import { useEffect, useState } from "react";
import {
  readMeasurementPage,
  ownerApi,
  requireData,
  type MeasurementPage,
  type SeriesDescriptor,
} from "./data";
import labels from "./locales/nl.json";
import type { components } from "./owner-api";
import { JournalBins, type TimelineJournal } from "./JournalBins";

type DayProps = {
  series: SeriesDescriptor;
  day: string;
  zone: string;
};

export function SeriesDay({
  journal,
  ...props
}: DayProps & { journal: TimelineJournal }) {
  const [minutes, setMinutes] = useState(0);
  const [combined, setCombined] = useState(false);
  return (
    <>
      <label>
        {labels.dayResolution}
        <select
          value={minutes}
          onChange={(event) => setMinutes(Number(event.target.value))}
        >
          <option value={0}>{labels.individualReadings}</option>
          {[5, 15].map((value) => (
            <option key={value} value={value}>
              {value} {labels.minutes}
            </option>
          ))}
        </select>
      </label>
      {minutes ? (
        <>
          <label>
            <input
              type="checkbox"
              checked={combined}
              onChange={(e) => setCombined(e.target.checked)}
            />
            {labels.combineWithJournal}
          </label>
          <BinnedDay
            key={minutes + "/" + combined}
            {...props}
            minutes={minutes}
            journal={combined ? journal : undefined}
          />
        </>
      ) : (
        <RecordedDay {...props} />
      )}
    </>
  );
}

function BinnedDay({
  series,
  day,
  zone,
  minutes,
  journal,
}: DayProps & { minutes: number; journal?: TimelineJournal }) {
  const [rows, setRows] = useState<components["schemas"]["SeriesTimeBin"][]>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const { source, metric, dataset, unit } = series;
  // These Garmin series have a reporting date and no individual observation time.
  const dateOnly =
    ["daily-summary", "sleep", "vo2"].includes(dataset) ||
    (dataset === "hrv" && metric === "hrv.night") ||
    (dataset === "heart" && metric === "heart.rest") ||
    (dataset === "spo2" && metric === "spo2.sleep");
  const calendarDay = journal && !dateOnly ? true : undefined;
  useEffect(() => {
    const controller = new AbortController();
    ownerApi
      .GET("/api/v1/series/{source}/bins", {
        params: {
          path: { source },
          query: { metric, dataset, unit, day, minutes, calendarDay },
        },
        signal: controller.signal,
      })
      .then(requireData)
      .then((data) => {
        if (!controller.signal.aborted) setRows(data);
      })
      .catch((e: Error) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [source, metric, dataset, unit, day, minutes, calendarDay, attempt]);
  if (error)
    return (
      <p role="alert">
        {error}{" "}
        <button
          onClick={() => {
            setError("");
            setAttempt((n) => n + 1);
          }}
        >
          {labels.retryPointPage}
        </button>
      </p>
    );
  if (!rows) return <p role="status">{labels.loadingMeasurements}</p>;
  if (journal)
    return (
      <JournalBins
        {...{ journal, rows, series, day, zone, minutes, dateOnly }}
      />
    );
  if (!rows.length) return <p>{labels.noReadingsForDay}</p>;
  const time = new Intl.DateTimeFormat("nl-NL", {
    timeZone: zone,
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    timeZoneName: "shortOffset",
  });
  const number = new Intl.NumberFormat("nl-NL", {
    maximumSignificantDigits: 6,
  });
  return (
    <>
      <p>{labels.binMethod}</p>
      <div className="measurements">
        <table className="analysis-table">
          <caption>
            {day} · {minutes} {labels.minutes} · {zone}
            {unit && " · " + unit}
          </caption>
          <thead>
            <tr>
              {[
                labels.binStart,
                labels.seriesOperations.mean,
                labels.minimum,
                labels.maximum,
                labels.binCounts,
              ].map((label) => (
                <th key={label} scope="col">
                  {label}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.start}>
                <th scope="row">
                  <time dateTime={row.start}>
                    {time.format(new Date(row.start))}
                  </time>
                </th>
                {[row.mean, row.minimum, row.maximum].map((v, i) => (
                  <td key={i}>{v == null ? "—" : number.format(v)}</td>
                ))}
                <td>
                  {row.numeric} / {row.records}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}

function RecordedDay({ series, day, zone }: DayProps) {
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
