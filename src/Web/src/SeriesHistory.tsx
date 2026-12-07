import { useEffect, useState } from "react";
import { ownerApi, requireData, dayShift, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";

import type { components } from "./owner-api";
type Summary = components["schemas"]["SeriesDaySummary"];

const number = new Intl.NumberFormat("nl-NL", { maximumSignificantDigits: 5 });
const display = (value: number | null) =>
  value == null ? "—" : number.format(value);

function useDailySeries(
  series: SeriesDescriptor | undefined,
  from: string,
  end: string,
) {
  const { source, dataset, metric, unit } = series ?? {};
  const path = JSON.stringify([source, dataset, metric, unit, from, end]);
  const [report, setReport] = useState<{
    path: string;
    rows: Summary[];
    error?: string;
  }>();
  useEffect(() => {
    if (source == null || dataset == null || metric == null || unit == null)
      return;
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
  return report?.path === path ? report : undefined;
}

export function HistoryChart({
  rows,
  title,
  days,
  from,
  end,
  unit,
  showRolling,
  legend = labels.seriesHistoryLegend,
  coverage,
}: {
  rows: (Pick<Summary, "day" | "minimum" | "median" | "maximum"> &
    Partial<Pick<Summary, "records" | "rollingDays" | "rollingMean">>)[];
  title: string;
  days: number;
  from: string;
  end: string;
  unit: string;
  showRolling?: boolean;
  legend?: string;
  coverage?: { days: number; label: string };
}) {
  const measured = rows.filter((r) => r.minimum != null && r.maximum != null);
  const means = showRolling
    ? rows.flatMap((r) => (r.rollingMean == null ? [] : [r.rollingMean]))
    : [];
  const low = Math.min(...measured.map((r) => r.minimum!), ...means);
  const high = Math.max(...measured.map((r) => r.maximum!), ...means);
  const byDay = new Map(rows.map((r) => [r.day, r]));
  const step = days > 1 ? 434 / (days - 1) : 0;
  const y = (v: number) =>
    high === low ? 52 : 100 - 96 * ((v - low) / (high - low));
  return (
    <div>
      <h3>{title}</h3>
      <p>
        {from} – {end} · {coverage?.days ?? rows.filter((r) => (r.records ?? 0) > 0).length} / {days}{" "}
        {coverage?.label ?? labels.daysWithRecords}
      </p>
      {measured.length > 0 && (
        <figure className="series-history">
          <figcaption>
            {legend} · {display(low)} – {display(high)}{" "}
            {unit}
            {showRolling && <> · {labels.seriesRollingLegend}</>}
          </figcaption>
          <svg
            viewBox="0 -6 500 129"
            role="img"
            aria-label={[
              title,
              legend,
              ...(showRolling ? [labels.seriesRollingLegend] : []),
            ].join(" · ")}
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
              {end !== from && end}
            </text>
            {rows.map((r) => {
              if (r.median == null || r.minimum == null || r.maximum == null)
                return null;
              const x =
                62 + step * ((Date.parse(r.day) - Date.parse(from)) / 86400000);
              const previousMean = showRolling
                ? byDay.get(dayShift(r.day, -1))?.rollingMean
                : null;
              return (
                <g key={r.day}>
                  <title>
                    {r.day} · {display(r.minimum)} / {display(r.median)} /{" "}
                    {display(r.maximum)} {unit}
                  </title>
                  <line x1={x} x2={x} y1={y(r.minimum)} y2={y(r.maximum)} />
                  <circle cx={x} cy={y(r.median)} r={rows.length > 30 ? 1.1 : 2.8} />
                  {showRolling && r.rollingMean != null && (
                    <>
                      {previousMean != null && (
                        <path
                          className="weekly-trend"
                          d={`M ${x - step} ${y(previousMean)} L ${x} ${y(r.rollingMean)}`}
                        />
                      )}
                      <rect
                        className="weekly-trend"
                        x={x - 2}
                        y={y(r.rollingMean) - 2}
                        width="4"
                        height="4"
                      >
                        <title>
                          {r.day} · {labels.seriesRollingMean} ·{" "}
                          {display(r.rollingMean)} {unit} · {r.rollingDays}/7
                        </title>
                      </rect>
                    </>
                  )}
                </g>
              );
            })}
          </svg>
        </figure>
      )}
    </div>
  );
}

export function SeriesHistory({
  series,
  comparison,
  title,
  comparisonTitle,
  end,
  days,
}: {
  series: SeriesDescriptor;
  comparison?: SeriesDescriptor;
  title: string;
  comparisonTitle: string;
  end: string;
  days: number;
}) {
  const from = dayShift(end, 1 - days);
  const [showRolling, setShowRolling] = useState(true);
  const primary = useDailySeries(series, from, end);
  const secondary = useDailySeries(comparison, from, end);
  const rows = primary?.rows ?? [];
  const comparing = !!comparison && !!secondary && !secondary.error;
  const byDay = new Map(secondary?.rows.map((r) => [r.day, r]));
  const pairedDays = rows.filter(
    (r) => r.median != null && byDay.get(r.day)?.median != null,
  ).length;
  const groupHeaders = [
    labels.recordCount,
    labels.numericValues,
    labels.medianValue,
    ...(showRolling ? [labels.seriesRollingMean] : []),
  ];
  const headers = comparing
    ? [...groupHeaders, ...groupHeaders]
    : [
        labels.date,
        labels.recordCount,
        labels.numericValues,
        labels.minimum,
        labels.medianValue,
        labels.maximum,
        ...(showRolling ? [labels.seriesRollingMean] : []),
      ];
  return (
    <div>
      <label>
        <input
          type="checkbox"
          checked={showRolling}
          onChange={(event) => setShowRolling(event.target.checked)}
        />
        {labels.seriesRollingMean}
      </label>
      {showRolling && <p className="muted">{labels.seriesRollingMethod}</p>}
      {!primary && <p role="status">{labels.calculating}</p>}
      {primary?.error && <p role="alert">{primary.error}</p>}
      {primary && !primary.error && (
        <HistoryChart
          rows={rows}
          title={title}
          unit={series.unit}
          from={from}
          end={end}
          days={days}
          showRolling={showRolling}
        />
      )}
      {comparison && !secondary && <p role="status">{labels.calculating}</p>}
      {secondary?.error && <p role="alert">{secondary.error}</p>}
      {comparison && secondary && comparing && (
        <>
          <HistoryChart
            rows={secondary.rows}
            title={comparisonTitle}
            unit={comparison.unit}
            from={from}
            end={end}
            days={days}
            showRolling={showRolling}
          />
          {primary && !primary.error && (
            <p>
              {labels.pairedSeriesDays
                .replace("{paired}", String(pairedDays))
                .replace("{days}", String(days))}
            </p>
          )}
        </>
      )}
      <details
        hidden={!primary || !!primary.error || (!!comparison && !secondary)}
      >
        <summary>
          {comparing ? labels.compareSeriesTable : labels.seriesDailyTable}
        </summary>
        <div className="series-days">
          <table className="analysis-table">
            <thead>
              {comparing && (
                <tr>
                  <th rowSpan={2} scope="col">
                    {labels.date}
                  </th>
                  <th scope="colgroup" colSpan={groupHeaders.length}>
                    {title}
                  </th>
                  <th scope="colgroup" colSpan={groupHeaders.length}>
                    {comparisonTitle}
                  </th>
                </tr>
              )}
              <tr>
                {headers.map((heading, i) => (
                  <th key={i} scope="col">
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
                  {!comparing && <td>{display(r.minimum)}</td>}
                  <td>{display(r.median)}</td>
                  {!comparing && <td>{display(r.maximum)}</td>}
                  {showRolling && <RollingCell row={r} />}
                  {comparing && (
                    <>
                      <td>{byDay.get(r.day)?.records ?? "—"}</td>
                      <td>{byDay.get(r.day)?.numeric ?? "—"}</td>
                      <td>{display(byDay.get(r.day)?.median ?? null)}</td>
                      {showRolling && <RollingCell row={byDay.get(r.day)} />}
                    </>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </div>
  );
}

function RollingCell({ row }: { row?: Summary }) {
  return (
    <td>
      {display(row?.rollingMean ?? null)}
      {row?.rollingDays != null && (
        <small>
          {" "}
          · {row.rollingDays}/7 {labels.days}
        </small>
      )}
    </td>
  );
}
