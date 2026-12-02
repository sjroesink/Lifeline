import { useEffect, useState } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

const names = {
  sleep: labels.sleepDuration,
  hrv: labels.nightHrv,
  rest: labels.restingHeartRate,
  score: labels.sleepScore,
};
const units = { sleep: "min", hrv: "ms", rest: "bpm", score: labels.scoreUnit };
type Metric = keyof typeof names;
type Cell = {
  x: Metric;
  y: Metric;
  n: number;
  missing: number;
  rho: number | null;
};
type Matrix = { metrics: Metric[]; cells: Cell[] };
type Point = { xDay: string; yDay: string; x: number; y: number };
type Detail = {
  summary: Cell & { interval: { lower: number; upper: number } | null };
  points: Point[];
};
const format = (v: number) =>
  v.toLocaleString("nl-NL", { maximumFractionDigits: 2 });
const axis = (key: Metric) => names[key] + " (" + units[key] + ")";

function useReport<T>(path: string) {
  const [response, setResponse] = useState<{
    path: string;
    value?: T;
    error?: string;
  }>();
  useEffect(() => {
    let active = true;
    api<T>(path)
      .then((value) => {
        if (active) setResponse({ path, value });
      })
      .catch((e: Error) => {
        if (active) setResponse({ path, error: e.message });
      });
    return () => {
      active = false;
    };
  }, [path]);
  return response?.path === path ? response : undefined;
}

export function CorrelationExplorer({
  day,
  days,
}: {
  day: string;
  days: number;
}) {
  const [lag, setLag] = useState(0);
  const [[x, y], select] = useState<[Metric, Metric]>(["sleep", "hrv"]);
  const query = new URLSearchParams({
    end: day,
    days: String(days),
    lag: String(lag),
  });
  const matrix = useReport<Matrix>("/analyses/correlation-matrix?" + query);
  const detail = useReport<Detail>(
    "/analyses/correlation?" + query + "&detail=true&x=" + x + "&y=" + y,
  );
  const report = detail?.value;
  return (
    <section>
      <h3>{labels.correlationMatrix}</h3>
      <p>{labels.correlationDirection}</p>
      <label>
        {labels.lagDays}
        <select
          value={lag}
          onChange={(event) => setLag(Number(event.target.value))}
        >
          {Array.from({ length: 8 }, (_, i) => (
            <option key={i} value={i}>
              {i}
            </option>
          ))}
        </select>
      </label>
      {(matrix?.error || detail?.error) && (
        <p role="alert">{matrix?.error || detail?.error}</p>
      )}
      {(!matrix || !detail) && <p role="status">{labels.calculating}</p>}
      {matrix?.value && (
        <div className="matrix-scroll">
          <table className="analysis-table matrix">
            <caption>{labels.matrixCaption}</caption>
            <thead>
              <tr>
                <th scope="col">{labels.firstMetric}</th>
                {matrix.value.metrics.map((metric) => (
                  <th key={metric} scope="col">
                    {names[metric]}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {matrix.value.metrics.map((row) => (
                <tr key={row}>
                  <th scope="row">{names[row]}</th>
                  {matrix
                    .value!.cells.filter((cell) => cell.x === row)
                    .map((cell) => (
                      <td key={cell.y}>
                        <button
                          type="button"
                          aria-label={names[row] + " → " + names[cell.y]}
                          aria-pressed={x === row && y === cell.y}
                          onClick={() => select([row, cell.y])}
                        >
                          {cell.rho === null ? "—" : format(cell.rho)}
                          <small>n={cell.n}</small>
                        </button>
                      </td>
                    ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {report && (
        <div aria-live="polite">
          <h4>
            {names[x]} → {names[y]}
          </h4>
          <dl>
            <div>
              <dt>{labels.analyzedPairs}</dt>
              <dd>{report.summary.n}</dd>
            </div>
            <div>
              <dt>{labels.missingPairs}</dt>
              <dd>{report.summary.missing}</dd>
            </div>
            <div>
              <dt>Spearman ρ</dt>
              <dd>
                {report.summary.rho === null
                  ? labels.insufficientEvidence
                  : format(report.summary.rho)}
              </dd>
            </div>
            <div>
              <dt>{labels.blockInterval}</dt>
              <dd>
                {report.summary.interval
                  ? format(report.summary.interval.lower) +
                    " … " +
                    format(report.summary.interval.upper)
                  : labels.noBlockInterval}
              </dd>
            </div>
          </dl>
          {report.points.length > 0 && (
            <Scatter points={report.points} x={x} y={y} />
          )}
          <p>{labels.correlationCaution}</p>
        </div>
      )}
    </section>
  );
}

function Scatter({ points, x, y }: { points: Point[]; x: Metric; y: Metric }) {
  const limits = (key: "x" | "y") =>
    [
      Math.min(...points.map((p) => p[key])),
      Math.max(...points.map((p) => p[key])),
    ] as const;
  const horizontal = limits("x"),
    vertical = limits("y");
  const position = (v: number, [lo, hi]: readonly [number, number]) =>
    hi === lo ? 0.5 : (v - lo) / (hi - lo);
  return (
    <>
      <figure className="correlation-plot">
        <figcaption>{labels.scatterPlot}</figcaption>
        <svg
          viewBox="0 0 400 225"
          role="img"
          aria-label={axis(x) + " → " + axis(y)}
        >
          <text x="54" y="16">
            {axis(y)}
          </text>
          <path d="M56 30 V178 H380" fill="none" stroke="currentColor" />
          <text
            x="49"
            y={vertical[0] === vertical[1] ? 108 : 37}
            textAnchor="end"
          >
            {format(vertical[1])}
          </text>
          {vertical[0] !== vertical[1] && (
            <text x="49" y="176" textAnchor="end">
              {format(vertical[0])}
            </text>
          )}
          <text
            x={horizontal[0] === horizontal[1] ? 218 : 60}
            y="195"
            textAnchor={horizontal[0] === horizontal[1] ? "middle" : "start"}
          >
            {format(horizontal[0])}
          </text>
          {horizontal[0] !== horizontal[1] && (
            <text x="377" y="195" textAnchor="end">
              {format(horizontal[1])}
            </text>
          )}
          <text x="218" y="217" textAnchor="middle">
            {axis(x)}
          </text>
          {points.map((p) => (
            <circle
              key={p.xDay}
              cx={60 + 317 * position(p.x, horizontal)}
              cy={174 - 140 * position(p.y, vertical)}
              r="3"
            >
              <title>
                {p.xDay} · {format(p.x)} → {p.yDay} · {format(p.y)}
              </title>
            </circle>
          ))}
        </svg>
      </figure>
      <details>
        <summary>{labels.pairedReadings}</summary>
        <table className="analysis-table">
          <thead>
            <tr>
              {[labels.firstDay, axis(x), labels.secondDay, axis(y)].map(
                (s, i) => (
                  <th key={i} scope="col">
                    {s}
                  </th>
                ),
              )}
            </tr>
          </thead>
          <tbody>
            {points.map((p) => (
              <tr key={p.xDay}>
                <td>{p.xDay}</td>
                <td>{format(p.x)}</td>
                <td>{p.yDay}</td>
                <td>{format(p.y)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </details>
    </>
  );
}
