import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import { ShareReport } from "./ReportApproval";
import labels from "./locales/nl.json";

type Report = components["schemas"]["AnomalyReport"];
const metrics = {
  rest: labels.restingHeartRate,
  hrv: labels.nightHrv,
  sleep: labels.sleepDuration,
  score: labels.sleepScore,
};
const classes = {
  high: labels.higherThanBaseline,
  low: labels.lowerThanBaseline,
  typical: labels.withinBaseline,
  missing: labels.noUniqueReading,
  insufficient: labels.insufficientBaseline,
  zeroMad: labels.zeroMad,
};
const display = (v: number | string, unit: string) =>
  Number(v).toLocaleString("nl-NL", { maximumFractionDigits: 2 }) + " " + unit;

export function AnomalyDays({
  end,
  days,
  onDay,
}: {
  end: string;
  days: number;
  onDay: (day: string) => void;
}) {
  const [metric, setMetric] = useState<keyof typeof metrics>("rest");
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState("");
  const [expanded, setExpanded] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    setReport(undefined);
    setError("");
    setExpanded("");
    ownerApi
      .GET("/api/v1/analyses/anomalies/days", {
        params: { query: { metric, end, days } },
        signal: controller.signal,
      })
      .then(requireData)
      .then((data) => {
        if (!controller.signal.aborted) setReport(data);
      })
      .catch((e) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [metric, end, days]);
  const summary = report?.summary;
  const unit =
    report?.unit === "score" ? labels.scoreUnit : (report?.unit ?? "");
  return (
    <section>
      <h3>{labels.anomalyReport}</h3>
      <label>
        {labels.metric}
        <select
          value={metric}
          onChange={(e) => setMetric(e.target.value as keyof typeof metrics)}
        >
          {Object.entries(metrics).map(([key, title]) => (
            <option key={key} value={key}>
              {title}
            </option>
          ))}
        </select>
      </label>
      {error && <p role="alert">{error}</p>}
      {!report && !error && <p role="status">{labels.calculating}</p>}
      {report && summary?.metric === metric && (
        <>
          <p>
            {summary.from} – {summary.end} · {summary.zone}
          </p>
          <dl>
            {(Object.keys(classes) as (keyof typeof classes)[]).map((key) => (
              <div key={key}>
                <dt>{classes[key]}</dt>
                <dd>{summary[key]}</dd>
              </div>
            ))}
          </dl>
          <p>{labels.anomalyMethod}</p>
          {report.flagged.length === 0 && <p>{labels.noFlaggedDays}</p>}
          {report.flagged
            .slice()
            .reverse()
            .map((row) => (
              <details
                key={row.day}
                open={expanded === row.day}
                onToggle={(e) => {
                  if (e.currentTarget.open) setExpanded(row.day);
                  else
                    setExpanded((current) =>
                      current === row.day ? "" : current,
                    );
                }}
              >
                <summary>
                  {row.day} ·{" "}
                  {row.high
                    ? labels.higherThanBaseline
                    : labels.lowerThanBaseline}{" "}
                  · {display(row.value, unit)}
                </summary>
                <p>
                  {row.label} · {labels.baselineMedian}{" "}
                  {display(row.median, unit)} · {labels.medianAbsoluteDeviation}{" "}
                  {display(row.mad, unit)}
                </p>
                <button type="button" onClick={() => onDay(row.day)}>
                  {labels.openAnomalyDay}
                </button>
                {expanded === row.day && (
                  <table className="analysis-table">
                    <caption>
                      {labels.referenceDays} ({row.references.length})
                    </caption>
                    <thead>
                      <tr>
                        <th scope="col">{labels.date}</th>
                        <th scope="col">
                          {metrics[metric]} ({unit})
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {row.references.map((r) => (
                        <tr key={r.day}>
                          <th scope="row">{r.day}</th>
                          <td>{display(r.value, unit)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                )}
              </details>
            ))}
          <ShareReport
            title={labels.shareAnomalyCounts}
            preview={{
              tool: "detect_anomalies",
              selection: metric,
              result: summary,
            }}
          />
        </>
      )}
    </section>
  );
}
