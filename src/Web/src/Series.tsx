import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import { api, seriesPath, time } from "./data";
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
type Point = {
  at: string;
  value: number | null;
  state: string | null;
  unit: string;
};
export function Series({ day, zone }: { day: string; zone: string }) {
  const [open, setOpen] = useState(false),
    [series, setSeries] = useState<Series[]>([]),
    [index, setIndex] = useState(0),
    [days, setDays] = useState(1),
    [points, setPoints] = useState<Point[]>([]),
    [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    if (open) {
      setError("");
      api<Series[]>("/metrics?byDataset=true")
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
  useEffect(() => {
    const s = series[index];
    let active = true;
    setPoints([]);
    if (s && open && days === 1) {
      setError("");
      api<Point[]>(seriesPath(s, day))
        .then((r) => {
          if (active) setPoints(r);
        })
        .catch((e) => {
          if (active) setError(e.message);
        });
    }
    return () => {
      active = false;
    };
  }, [series, index, day, open, days]);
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
        {series[index] && days === 1 && (
          <>
            <p>
              {points.length} {labels.pointsOn} {day}
            </p>
            <div className="measurements">
              {points.map((p, i) => (
                <div className="section-head" key={i}>
                  <time>{time(p.at, zone)}</time>
                  <span>
                    {p.value ?? p.state ?? labels.unknown} {p.unit}
                  </span>
                </div>
              ))}
            </div>
          </>
        )}
      </details>
    </section>
  );
}
