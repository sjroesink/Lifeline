import { useEffect, useState } from "react";
import { ownerApi, requireData, seriesKey, seriesLabel, type SeriesDescriptor } from "./data";
import type { components } from "./owner-api";
import { ShareReport } from "./ReportApproval";
import labels from "./locales/nl.json";

type Report = components["schemas"]["AnomalyReport"] | components["schemas"]["SeriesAnomalyReport"];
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
  [Number(v).toLocaleString("nl-NL", { maximumFractionDigits: 2 }), unit].filter(Boolean).join(" ");

export function AnomalyDays({
  end,
  days,
  onDay,
}: {
  end: string;
  days: number;
  onDay: (day: string) => void;
}) {
  const [selection, setSelection] = useState("rest");
  const [series, setSeries] = useState<SeriesDescriptor[]>([]);
  const [seriesFailed, setSeriesFailed] = useState(false);
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState("");
  const [expanded, setExpanded] = useState("");
  const selectedSeries = series.find((item) => seriesKey(item) === selection);
  const metricLabel = selectedSeries ? seriesLabel(selectedSeries) : metrics[selection as keyof typeof metrics];

  useEffect(() => {
    const request = new AbortController();
    ownerApi.GET("/api/v1/series", { params: { query: { numericOnly: true } }, signal: request.signal })
      .then(requireData)
      .then((catalog) => { if (!request.signal.aborted) setSeries(catalog); })
      .catch(() => { if (!request.signal.aborted) setSeriesFailed(true); });
    return () => request.abort();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    setReport(undefined);
    setError("");
    setExpanded("");
    async function read() {
      try {
        const data = selectedSeries
          ? requireData(await ownerApi.GET("/api/v1/series/{source}/anomalies", {
            params: { path: { source: selectedSeries.source }, query: {
              dataset: selectedSeries.dataset, metric: selectedSeries.metric, unit: selectedSeries.unit, end, days,
            } },
            signal: controller.signal,
          }))
          : requireData(await ownerApi.GET("/api/v1/analyses/anomalies/days", {
            params: { query: { metric: selection, end, days } }, signal: controller.signal,
          }));
        if (!controller.signal.aborted) setReport(data);
      } catch {
        if (!controller.signal.aborted) setError(labels.anomalyError);
      }
    }
    void read();
    return () => controller.abort();
  }, [selection, selectedSeries, end, days]);
  const summary = report?.summary;
  const seriesSummary = summary && "source" in summary ? summary : undefined;
  const current = summary && summary.end === end && Number(summary.days) === days &&
    (seriesSummary ? seriesKey(seriesSummary) === selection : summary.metric === selection);
  const unit =
    report?.unit === "score" ? labels.scoreUnit : (report?.unit ?? "");
  return (
    <section>
      <h3>{labels.anomalyReport}</h3>
      <label>
        {labels.metric}
        <select
          value={selection}
          onChange={(e) => setSelection(e.target.value)}
        >
          <optgroup label={labels.anomalyRecoveryGroup}>
            {Object.entries(metrics).map(([key, title]) => <option key={key} value={key}>{title}</option>)}
          </optgroup>
          {series.length > 0 && <optgroup label={labels.thresholdSeriesGroup}>
            {series.map((item) => <option key={seriesKey(item)} value={seriesKey(item)}>{seriesLabel(item)}</option>)}
          </optgroup>}
        </select>
      </label>
      {seriesFailed && <p role="status">{labels.thresholdSeriesUnavailable}</p>}
      {error && <p role="alert">{error}</p>}
      {!report && !error && <p role="status">{labels.calculating}</p>}
      {report && summary && current && (
        <>
          <p>
            {summary.from} – {summary.end} · {summary.zone}
          </p>
          <dl>
            {(Object.keys(classes) as (keyof typeof classes)[]).map((key) => (
              <div key={key}>
                <dt>{key === "missing" && seriesSummary ? labels.anomalyMissingSeries : classes[key]}</dt>
                <dd>{summary[key]}</dd>
              </div>
            ))}
            {seriesSummary && <div><dt>{labels.anomalyExcludedDays}</dt><dd>{seriesSummary.excluded}</dd></div>}
          </dl>
          <p>{seriesSummary ? labels.anomalySeriesMethod : labels.anomalyMethod}</p>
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
                  <AnomalyReferences row={row} zone={summary.zone} unit={unit}
                    heading={seriesSummary || !unit ? metricLabel : `${metricLabel} (${unit})`} />
                )}
              </details>
            ))}
          <ShareReport
            title={labels.shareAnomalyCounts}
            preview={{
              tool: "detect_anomalies",
              selection: seriesSummary ? "series" : selection,
              result: summary,
            }}
          />
        </>
      )}
    </section>
  );
}

function AnomalyReferences({ row, zone, heading, unit }: {
  row: components["schemas"]["FlaggedDay"];
  zone: string;
  heading: string;
  unit: string;
}) {
  const context = row.context;
  const mapping = context?.mappingChange;
  const change = context?.sourceChange;
  const illnessReferences = new Set(context?.illnessReferenceDays);
  return (
    <>
      {context && (
        <ul aria-label={labels.anomalyDayContext}>
          {context.illnessOnDay && <li>{labels.anomalyDayIllness}</li>}
          {illnessReferences.size > 0 && (
            <li>{labels.anomalyReferenceIllnessDays.replace("{count}", String(illnessReferences.size))}</li>
          )}
          {change && (
            <li>{labels.anomalySourceChange} · {change.previousDay} {change.previousLabel} → {change.nextDay} {change.nextLabel}</li>
          )}
          {mapping && (
            <li>
              {labels.anomalySensorMappingChange} · <time dateTime={mapping.effectiveAt}>
                {new Date(mapping.effectiveAt).toLocaleString("nl-NL", {
                  timeZone: zone, year: "numeric", month: "short", day: "numeric",
                  hour: "2-digit", minute: "2-digit", timeZoneName: "shortOffset",
                })}
              </time> · {mapping.previousEntity} → {mapping.nextEntity}
            </li>
          )}
        </ul>
      )}
      <table className="analysis-table">
        <caption>{labels.referenceDays} ({row.references.length})</caption>
        <thead>
          <tr>
            <th scope="col">{labels.date}</th>
            <th scope="col">{heading}</th>
            {illnessReferences.size > 0 && <th scope="col">{labels.anomalyDiaryContext}</th>}
          </tr>
        </thead>
        <tbody>
          {row.references.map((reference) => (
            <tr key={reference.day}>
              <th scope="row">{reference.day}</th>
              <td>{display(reference.value, unit)}</td>
              {illnessReferences.size > 0 && (
                <td>{illnessReferences.has(reference.day) ? labels.anomalyIllnessRecorded : ""}</td>
              )}
            </tr>
          ))}
        </tbody>
      </table>
    </>
  );
}
