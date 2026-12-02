import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import { listSeries, type SeriesDescriptor, seriesPath } from "./data";
import { SeriesDay } from "./SeriesDay";
import { SeriesHistory } from "./SeriesHistory";
const metricLabels: Record<string, string> = {
  "sleep.respiration": labels.sleepRespiration,
  unmeasurableSleepSeconds: labels.unclassifiedSleep,
  spo2: labels.oxygenSample,
  "spo2.hourly": labels.oxygenHourly,
  "spo2.sleep": labels.oxygenSleep,
};
const seriesKey = (s: SeriesDescriptor) =>
  JSON.stringify([s.source, s.dataset, s.metric, s.unit]);
const seriesLabel = (s: SeriesDescriptor) =>
  [
    s.label,
    metricLabels[s.metric] ?? s.metric,
    s.unit || labels.noUnitSpecified,
    s.dataset,
  ].join(" · ");

export function Series({ day, zone }: { day: string; zone: string }) {
  const [open, setOpen] = useState(false),
    [series, setSeries] = useState<SeriesDescriptor[]>([]),
    [primaryKey, setPrimaryKey] = useState(""),
    [secondaryKey, setSecondaryKey] = useState(""),
    [days, setDays] = useState(1),
    [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    if (open) {
      setError("");
      listSeries()
        .then((rows) => {
          if (active) {
            setSeries(rows);
            setPrimaryKey((current) =>
              rows.some((s) => seriesKey(s) === current)
                ? current
                : rows[0]
                  ? seriesKey(rows[0])
                  : "",
            );
          }
        })
        .catch((e) => {
          if (active) setError(e.message);
        });
    }
    return () => {
      active = false;
    };
  }, [open, day]);
  const primary = series.find((s) => seriesKey(s) === primaryKey) ?? series[0];
  const secondary = series.find(
    (s) => seriesKey(s) === secondaryKey && s !== primary,
  );
  function option(s: SeriesDescriptor) {
    return (
      <option key={seriesKey(s)} value={seriesKey(s)}>
        {seriesLabel(s)} · {s.first} – {s.last}
      </option>
    );
  }

  return (
    <section className="panel">
      <details onToggle={(e) => setOpen(e.currentTarget.open)}>
        <summary>{labels.viewSeries}</summary>
        {error && <p role="alert">{error}</p>}
        {series.length ? (
          <label>
            {labels.series}
            <select
              value={primary && seriesKey(primary)}
              onChange={(e) => {
                setPrimaryKey(e.target.value);
                if (e.target.value === secondaryKey) setSecondaryKey("");
              }}
            >
              {series.map(option)}
            </select>
          </label>
        ) : (
          <p>{labels.noSeries}</p>
        )}
        {primary && (
          <label>
            {labels.period}
            <select
              value={days}
              onChange={(e) => setDays(Number(e.target.value))}
            >
              <option value={1}>{labels.selectedDay}</option>
              {[7, 30, 365].map((n) => (
                <option value={n} key={n}>
                  {n} {labels.days}
                </option>
              ))}
            </select>
          </label>
        )}
        {days > 1 && series.length > 1 && (
          <label>
            {labels.compareWithSeries}
            <select
              value={secondary ? seriesKey(secondary) : ""}
              onChange={(e) => setSecondaryKey(e.target.value)}
            >
              <option value="">{labels.singleSeries}</option>
              {series.filter((s) => s !== primary).map(option)}
            </select>
          </label>
        )}
        {open && primary && days > 1 && (
          <SeriesHistory
            series={primary}
            comparison={secondary}
            title={seriesLabel(primary)}
            comparisonTitle={secondary ? seriesLabel(secondary) : ""}
            end={day}
            days={days}
          />
        )}
        {open && primary && days === 1 && (
          <SeriesDay
            key={seriesPath(primary, day)}
            series={primary}
            day={day}
            zone={zone}
          />
        )}
      </details>
    </section>
  );
}
