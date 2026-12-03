import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Report = components["schemas"]["BaselineReport"];
const metrics = {
  rest: labels.restingHeartRate,
  hrv: labels.nightHrv,
  sleep: labels.sleepDuration,
  score: labels.sleepScore,
};
type Metric = keyof typeof metrics;
function initialMetric(query: string): Metric {
  const words = query.toLocaleLowerCase("nl-NL").split(/[^\p{L}]+/u);
  return (
    (Object.keys(metrics) as Metric[]).find((key) =>
      labels.baselineMetricTerms[key].some((term) => words.includes(term)),
    ) ?? "rest"
  );
}

export function BaselineDay({ day, query }: { day: string; query: string }) {
  const [metric, setMetric] = useState<Metric>(() => initialMetric(query));
  const [source, setSource] = useState("");

  const [response, setResponse] = useState<{
    report: Report;
    selected: string;
  }>();
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    setError("");
    ownerApi
      .GET("/api/v1/analyses/baseline", {
        signal: controller.signal,
        params: { query: { day, metric, source: source || undefined } },
      })
      .then(requireData)
      .then((data) => {
        if (!controller.signal.aborted)
          setResponse({ report: data, selected: source });
      })
      .catch((e) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [day, metric, source]);
  const report = response?.report;
  const current =
    report?.day === day && report.metric === metric ? report : undefined;

  const unit =
    metric === "sleep"
      ? "min"
      : metric === "score"
        ? labels.scoreUnit
        : current?.unit;
  const format = (value: string | number | null) =>
    value == null
      ? labels.unknown
      : (Number(value) / (metric === "sleep" ? 60 : 1)).toLocaleString(
          "nl-NL",
          { maximumFractionDigits: 2 },
        ) +
        " " +
        unit;
  return (
    <section>
      <h3>{labels.personalBaseline}</h3>
      <label>
        {labels.metric}
        <select
          value={metric}
          onChange={(e) => {
            setMetric(e.target.value as Metric);
            setSource("");
          }}
        >
          {Object.entries(metrics).map(([key, title]) => (
            <option key={key} value={key}>
              {title}
            </option>
          ))}
        </select>
      </label>
      {current && (
        <label>
          {labels.source}
          <select value={source} onChange={(e) => setSource(e.target.value)}>
            <option value="">{labels.uniqueDailyReadings}</option>
            {current.sources.map((s) => (
              <option key={s.id} value={s.id}>
                {s.label}
              </option>
            ))}
          </select>
        </label>
      )}
      {error && <p role="alert">{error}</p>}
      {!error && (!current || response?.selected !== source) && (
        <p role="status">{labels.calculating}</p>
      )}
      {!error && current && response?.selected === source && (
        <>
          <p>
            {day} ·{" "}
            {current.sources.find((s) => s.id === current.source)?.label ??
              labels.noUniqueReading}
          </p>
          <dl>
            <div>
              <dt>{labels.selectedDay}</dt>
              <dd>{format(current.value)}</dd>
            </div>
            <div>
              <dt>{labels.referenceDays}</dt>
              <dd>{current.count} / 28</dd>
            </div>
            <div>
              <dt>{labels.baselineMedian}</dt>
              <dd>{format(current.median)}</dd>
            </div>
            <div>
              <dt>{labels.medianAbsoluteDeviation}</dt>
              <dd>{format(current.mad)}</dd>
            </div>
          </dl>
          <p>{labels.baselineBySource}</p>
          {!!current.references.length && (
            <details>
              <summary>{labels.viewReferenceDays}</summary>
              <table className="analysis-table">
                <thead>
                  <tr>
                    <th scope="col">{labels.date}</th>
                    <th scope="col">{metrics[metric]}</th>
                  </tr>
                </thead>
                <tbody>
                  {current.references.map((row) => (
                    <tr key={row.day}>
                      <th scope="row">{row.day}</th>
                      <td>{format(row.value)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </details>
          )}
        </>
      )}
    </section>
  );
}
