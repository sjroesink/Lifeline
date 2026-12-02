import { useEffect, useState } from "react";
import { ownerApi, requireData, dayShift } from "./data";
import labels from "./locales/nl.json";

import type { components } from "./owner-api";
type Summary = components["schemas"]["SeriesDaySummary"];

const number = new Intl.NumberFormat("nl-NL", { maximumSignificantDigits: 5 });
const display = (value: number | null) =>
  value == null ? "—" : number.format(value);

export function SeriesHistory({
  series,
  end,
  days,
}: {
  series: { source: string; dataset: string; metric: string; unit: string };
  end: string;
  days: number;
}) {
  const { source, dataset, metric, unit } = series;
  const from = dayShift(end, 1 - days);
  const path = JSON.stringify([source, dataset, metric, unit, from, end]);
  const [report, setReport] = useState<{
    path: string;
    rows: Summary[];
    error?: string;
  }>();
  useEffect(() => {
    let active = true;
    ownerApi
      .GET("/api/v1/series/{source}/daily", {
        params: {
          path: { source },
          query: { dataset, metric, unit, from, to: end },
        },
      })
      .then(requireData)
      .then((rows) => {
        if (active) setReport({ path, rows });
      })
      .catch((e) => {
        if (active) setReport({ path, rows: [], error: e.message });
      });
    return () => {
      active = false;
    };
  }, [path, source, dataset, metric, unit, from, end]);
  if (report?.path !== path) return <p role="status">{labels.calculating}</p>;
  if (report.error) return <p role="alert">{report.error}</p>;
  const rows = report.rows;
  const measured = rows.filter((r) => r.minimum != null && r.maximum != null);
  const low = Math.min(...measured.map((r) => r.minimum!));
  const high = Math.max(...measured.map((r) => r.maximum!));
  const y = (v: number) =>
    high === low ? 52 : 100 - 96 * ((v - low) / (high - low));
  return (
    <div>
      <p>
        {from} – {end} · {rows.filter((r) => r.records > 0).length} / {days}{" "}
        {labels.daysWithRecords}
      </p>
      {measured.length > 0 && (
        <figure className="series-history">
          <figcaption>
            {labels.seriesHistoryLegend} · {display(low)} – {display(high)}{" "}
            {unit}
          </figcaption>
          <svg
            viewBox="0 -6 500 129"
            role="img"
            aria-label={labels.seriesHistoryLegend}
          >
            <text x="0" y={y(high) + 4}>
              {display(high)}
            </text>
            {low !== high && (
              <text x="0" y={y(low) + 4}>
                {display(low)}
              </text>
            )}
            <text x="62" y="120">
              {from}
            </text>
            <text x="496" y="120" textAnchor="end">
              {end}
            </text>
            {rows.map((r, i) => {
              if (r.median == null || r.minimum == null || r.maximum == null)
                return null;
              const x = 62 + (434 * i) / (days - 1);
              return (
                <g key={r.day}>
                  <title>
                    {r.day} · {display(r.minimum)} / {display(r.median)} /{" "}
                    {display(r.maximum)} {unit}
                  </title>
                  <line x1={x} x2={x} y1={y(r.minimum)} y2={y(r.maximum)} />
                  <circle cx={x} cy={y(r.median)} r={days > 30 ? 1.1 : 2.8} />
                </g>
              );
            })}
          </svg>
        </figure>
      )}
      <details>
        <summary>{labels.seriesDailyTable}</summary>
        <div className="series-days">
          <table className="analysis-table">
            <thead>
              <tr>
                {[
                  labels.date,
                  labels.recordCount,
                  labels.numericValues,
                  labels.minimum,
                  labels.medianValue,
                  labels.maximum,
                ].map((heading) => (
                  <th key={heading} scope="col">
                    {heading}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.day}>
                  <th scope="row">{r.day}</th>
                  <td>{r.records}</td>
                  <td>{r.numeric}</td>
                  <td>{display(r.minimum)}</td>
                  <td>{display(r.median)}</td>
                  <td>{display(r.maximum)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </div>
  );
}
