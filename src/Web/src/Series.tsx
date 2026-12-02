import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import { api, seriesPath, time } from "./data";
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
    [points, setPoints] = useState<Point[]>([]),
    [error, setError] = useState("");
  useEffect(() => {
    if (open)
      api<Series[]>("/metrics")
        .then(setSeries)
        .catch((e) => setError(e.message));
  }, [open, day]);
  useEffect(() => {
    const s = series[index];
    let active = true;
    setPoints([]);
    if (s && open)
      api<Point[]>(seriesPath(s, day))
        .then((r) => {
          if (active) setPoints(r);
        })
        .catch((e) => {
          if (active) setError(e.message);
        });
    return () => {
      active = false;
    };
  }, [series, index, day, open]);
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
                  {s.first} – {s.last}
                </option>
              ))}
            </select>
          </label>
        ) : (
          <p>{labels.noSeries}</p>
        )}
        {series.length > 0 && (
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
