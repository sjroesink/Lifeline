import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import { api, seriesPath } from "./data";
import { SeriesDay } from "./SeriesDay";
import { SeriesHistory } from "./SeriesHistory";
const metricLabels: Record<string, string> = {
  "sleep.respiration": labels.sleepRespiration,
  unmeasurableSleepSeconds: labels.unclassifiedSleep,
  spo2: labels.oxygenSample,
  "spo2.hourly": labels.oxygenHourly,
  "spo2.sleep": labels.oxygenSleep,
};
type Series = {
  source: string;
  label: string;
  dataset: string;
  metric: string;
  unit: string;
  first: string;
  last: string;
};
export function Series({ day, zone }: { day: string; zone: string }) {
  const [open, setOpen] = useState(false),
    [series, setSeries] = useState<Series[]>([]),
    [index, setIndex] = useState(0),
    [days, setDays] = useState(1),
    [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    if (open) {
      setError("");
      api<Series[]>("/series")
        .then((rows) => {
          if (active) setSeries(rows);
        })
        .catch((e) => {
          if (active) setError(e.message);
        });
    }
    return () => {
      active = false;
    };
  }, [open, day]);
  return (
    <section className="panel">
      <details onToggle={(e) => setOpen(e.currentTarget.open)}>
        <summary>{labels.viewSeries}</summary>
        {error && <p role="alert">{error}</p>}
        {series.length ? (
          <label>
            {labels.series}
            <select value={index} onChange={(e) => setIndex(+e.target.value)}>
              {series.map((s, i) => (
                <option key={i} value={i}>
                  {s.label} · {metricLabels[s.metric] ?? s.metric}{" "}
                  {s.unit || labels.noUnitSpecified} ·{" "}
                  {series.some(
                    (other) =>
                      other.source === s.source &&
                      other.metric === s.metric &&
                      other.unit === s.unit &&
                      other.dataset !== s.dataset,
                  ) && s.dataset + " · "}
                  {s.first} – {s.last}
                </option>
              ))}
            </select>
          </label>
        ) : (
          <p>{labels.noSeries}</p>
        )}
        {series[index] && (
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
        {open && series[index] && days > 1 && (
          <SeriesHistory series={series[index]} end={day} days={days} />
        )}
        {open && series[index] && days === 1 && (
          <SeriesDay
            key={seriesPath(series[index], day)}
            path={seriesPath(series[index], day)}
            day={day}
            zone={zone}
          />
        )}
      </details>
    </section>
  );
}
