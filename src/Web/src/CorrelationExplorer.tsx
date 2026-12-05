import { useEffect, useRef, useState } from "react";
import { api, dayShift, ownerApi, requireData, seriesKey, seriesLabel, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";
import { measurementSearchTerms, rankQuestionChoices } from "./questionChoices";
import type { components } from "./owner-api";

const names = {
  sleep: labels.sleepDuration,
  hrv: labels.nightHrv,
  rest: labels.restingHeartRate,
  score: labels.sleepScore,
};
const units = { sleep: "min", hrv: "ms", rest: "bpm", score: labels.scoreUnit };
type Metric = keyof typeof names;
type AxisOption = { key: string; label: string; axis: string; searchTerms: string; request: components["schemas"]["CorrelationAxis"] };
const lags = Array.from({ length: 8 }, (_, index) => index);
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
  summary: Pick<Cell, "n" | "missing" | "rho"> & {
    interval: { lower: number; upper: number } | null;
  };
  points: Point[];
};
const format = (v: number) =>
  v.toLocaleString("nl-NL", { maximumFractionDigits: 2 });
function useReport<T>(path: string, body?: string) {
  const key = JSON.stringify([path, body]);
  const [response, setResponse] = useState<{
    path: string;
    value?: T;
    error?: string;
  }>();
  useEffect(() => {
    let active = true;
    api<T>(path, body ? "POST" : "GET", body ? JSON.parse(body) : undefined)
      .then((value) => {
        if (active) setResponse({ path: key, value });
      })
      .catch((e: Error) => {
        if (active) setResponse({ path: key, error: e.message });
      });
    return () => {
      active = false;
    };
  }, [path, body, key]);
  return response?.path === key ? response : undefined;
}

export function CorrelationExplorer({
  day,
  days,
  modelQuestion,
}: {
  day: string;
  days: number;
  modelQuestion: string;
}) {
  const [lag, setLag] = useState(0);
  const [[x, y], select] = useState<[string, string]>(["sleep", "hrv"]);
  const catalog = useReport<SeriesDescriptor[]>("/series");
  const options: AxisOption[] = [
    ...(Object.keys(names) as Metric[]).map((metric) => ({
      key: metric,
      label: names[metric],
      axis: names[metric] + " (" + units[metric] + ")",
      searchTerms: [names[metric], ...labels.baselineMetricTerms[metric]].join(" "),
      request: { recovery: metric },
    })),
    ...(catalog?.value ?? []).map((s) => ({
      key: seriesKey(s),
      label: seriesLabel(s),
      axis: s.metric + (s.unit ? " (" + s.unit + ")" : ""),
      searchTerms: measurementSearchTerms(s),
      request: {
        source: s.source,
        dataset: s.dataset,
        metric: s.metric,
        unit: s.unit,
      },
    })),
  ];
  const first = options.find((option) => option.key === x)!;
  const second = options.find((option) => option.key === y)!;
  const query = new URLSearchParams({
    end: day,
    days: String(days),
    lag: String(lag),
  });
  const matrix = useReport<Matrix>("/analyses/correlation-matrix?" + query);
  const detail = useReport<Detail>(
    "/analyses/series-correlation",
    JSON.stringify({
      end: day,
      days,
      lag,
      x: first.request,
      y: second.request,
    }),
  );
  const report = detail?.value;
  return (
    <section>
      <h3>{labels.correlationMatrix}</h3>
      <p>{labels.correlationDirection}</p>
      {modelQuestion && catalog?.value && <CorrelationSuggestion question={modelQuestion} options={options} day={day} days={days}
        apply={({ first, second, lag }) => { select([first.key, second.key]); setLag(lag); }} />}
      <label>
        {labels.lagDays}
        <select
          value={lag}
          onChange={(event) => setLag(Number(event.target.value))}
        >
          {lags.map(i => (
            <option key={i} value={i}>
              {i}
            </option>
          ))}
        </select>
      </label>
      {(matrix?.error || detail?.error || catalog?.error) && (
        <p role="alert">{matrix?.error || detail?.error || catalog?.error}</p>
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
      <p>{labels.seriesCorrelationDays}</p>
      <div className="correlation-selectors">
        {[labels.firstMetric, labels.secondMetric].map((label, index) => (
          <label key={label}>
            {label}
            <select
              value={index === 0 ? x : y}
              onChange={(event) =>
                select(
                  index === 0
                    ? [event.target.value, y]
                    : [x, event.target.value],
                )
              }
            >
              {options.map((option) => (
                <option key={option.key} value={option.key}>
                  {option.label}
                </option>
              ))}
            </select>
          </label>
        ))}
      </div>
      {report && (
        <div aria-live="polite">
          <h4>
            {first.label} → {second.label}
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
            <Scatter points={report.points} x={first.axis} y={second.axis} />
          )}
          <p>{labels.correlationCaution}</p>
        </div>
      )}
    </section>
  );
}

type SuggestedCorrelation = { first: AxisOption; second: AxisOption; lag: number };

function CorrelationSuggestion({ question, options, day, days, apply }: {
  question: string; options: AxisOption[]; day: string; days: number; apply: (plan: SuggestedCorrelation) => void;
}) {
  const [available, setAvailable] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [proposal, setProposal] = useState<SuggestedCorrelation>();
  const request = useRef<AbortController | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    ownerApi.GET("/api/v1/ai/question-plan", { signal: controller.signal }).then(({ data }) => {
      if (!controller.signal.aborted) setAvailable(data?.available === true);
    }).catch(() => { if (!controller.signal.aborted) setAvailable(false); });
    return () => { controller.abort(); request.current?.abort(); };
  }, []);
  if (!available) return null;

  async function propose() {
    const candidates = rankQuestionChoices(options, question).slice(0, 24);
    const controller = new AbortController();
    request.current = controller;
    setBusy(true); setMessage(""); setProposal(undefined);
    try {
      const { first, second, lag } = requireData(await ownerApi.POST("/api/v1/ai/correlation-plan", {
        params: { header: { "X-Life-Request": "1" } },
        body: { question, candidates: candidates.map(choice => choice.label.slice(0, 140)) },
        signal: controller.signal,
      }));
      if (controller.signal.aborted) return;
      if (typeof first === "number" && typeof second === "number" && typeof lag === "number"
        && first !== second && candidates[first] && candidates[second] && lags.includes(lag)) {
        setProposal({ first: candidates[first], second: candidates[second], lag });
      } else {
        setMessage(labels.correlationPlannerUnclear);
      }
    } catch {
      if (!controller.signal.aborted) setMessage(labels.seriesPlannerError);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  return <div>
    <p>{labels.seriesPlannerPrivacy}</p>
    <button type="button" disabled={busy || question.length > 800} onClick={propose}>{labels.correlationPlannerAction}</button>
    {busy && <p role="status">{labels.correlationPlannerWorking}</p>}
    {message && <p role="status">{message}</p>}
    {proposal && <div aria-live="polite">
      <h4>{labels.correlationPlannerReview}</h4>
      <dl>
        <div><dt>{labels.firstMetric}</dt><dd>{proposal.first.label}</dd></div>
        <div><dt>{labels.secondMetric}</dt><dd>{proposal.second.label}</dd></div>
        <div><dt>{labels.lagDays}</dt><dd>{proposal.lag}</dd></div>
        <div><dt>{labels.questionPeriod}</dt><dd>{dayShift(day, 1 - days)} – {day}</dd></div>
      </dl>
      <button type="button" onClick={() => { apply(proposal); setProposal(undefined); }}>{labels.correlationPlannerApply}</button>
    </div>}
  </div>;
}

function Scatter({ points, x, y }: { points: Point[]; x: string; y: string }) {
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
        <svg viewBox="0 0 400 225" role="img" aria-label={x + " → " + y}>
          <text x="54" y="16">
            {y}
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
            {x}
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
              {[labels.firstDay, x, labels.secondDay, y].map((s, i) => (
                <th key={i} scope="col">
                  {s}
                </th>
              ))}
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
