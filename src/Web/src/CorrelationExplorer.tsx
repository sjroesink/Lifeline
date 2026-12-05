import { useEffect, useId, useRef, useState } from "react";
import { api, dayShift, ownerApi, requireData, seriesKey, seriesLabel, type EntryType, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";
import { measurementSearchTerms, rankQuestionChoices } from "./questionChoices";
import type { components } from "./owner-api";
import { ShareReport } from "./ReportApproval";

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
const defaultAxes = Object.keys(names) as Metric[];
const maximumAxes = 6;
const beverageFields: Readonly<Record<string, string>> = {
  coffee: "cups", tea: "cups", water: "ml", caffeine: "mg", alcohol: "glasses",
};
type Matrix = components["schemas"]["SeriesMatrixReport"];
type Point = { xDay: string; yDay: string; x: number; y: number };
type Detail = {
  summary: {
    from: string;
    end: string;
    lag: number;
    zone: string;
    method: string;
    n: number;
    missing: number;
    rho: number | null;
    interval: { lower: number; upper: number; blockDays: number; replicates: number } | null;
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

function journalAxisOptions(types: EntryType[]): AxisOption[] {
  const seen = new Set<string>();
  const choices: AxisOption[] = [];
  for (const type of [...types].sort((a, b) => a.key.localeCompare(b.key) || b.version - a.version)) {
    for (const field of type.fields) {
      if (field.kind !== "number" && field.kind !== "scale") continue;
      const signature = JSON.stringify([type.key, field.key, field.kind, field.label, field.unit ?? "",
        field.kind === "scale" ? [field.min, field.max] : null]);
      if (seen.has(signature)) continue;
      seen.add(signature);
      const title = type.label === field.label ? type.label : type.label + " · " + field.label;
      const unit = field.unit || (field.kind === "scale" ? labels.scoreUnit : "");
      const makeChoice = (operation: "median" | "sum" | "confirmed-sum", operationLabel: string): AxisOption => {
        const label = [title, unit, operationLabel, "v" + type.version].filter(Boolean).join(" · ");
        return {
          key: JSON.stringify(["journal", type.key, type.version, field.key, operation]),
          label: labels.correlationJournal + " · " + label,
          axis: [title, unit, operationLabel].filter(Boolean).join(" · "),
          searchTerms: label,
          request: { journal: { type: type.key, version: type.version, field: field.key, operation } },
        };
      };
      choices.push(makeChoice("median", labels.correlationJournalMedian));
      if (field.kind === "number") choices.push(makeChoice("sum", labels.correlationJournalSum));
      if (beverageFields[type.key] === field.key) choices.push(makeChoice("confirmed-sum", labels.correlationJournalConfirmed));
    }
  }
  return choices;
}

export function CorrelationExplorer({
  day,
  days,
  modelQuestion,
  types,
}: {
  day: string;
  days: number;
  modelQuestion: string;
  types: EntryType[];
}) {
  const [lag, setLag] = useState(0);
  const [[x, y], select] = useState<[string, string]>(["sleep", "hrv"]);
  const [matrixKeys, setMatrixKeys] = useState<string[]>(defaultAxes);
  const matrixId = useId();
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
    ...journalAxisOptions(types),
  ];
  const first = options.find((option) => option.key === x) ?? options[0];
  const second = options.find((option) => option.key === y) ?? options[1];
  const matrixAxes = matrixKeys.map((key) => options.find((option) => option.key === key));
  const shownAxes = matrixAxes.every((axis) => axis !== undefined) ? matrixAxes : options.slice(0, defaultAxes.length);
  const matrixInput: components["schemas"]["SeriesMatrixSelection"] = {
    end: day,
    days,
    lag,
    axes: shownAxes.map((axis) => axis.request),
  };
  const matrix = useReport<Matrix>("/analyses/series-correlation-matrix", JSON.stringify(matrixInput));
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
  const summary = report?.summary;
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
      <MatrixAxes options={options} applied={shownAxes.map((axis) => axis.key)} apply={setMatrixKeys} />
      {(matrix?.error || detail?.error || catalog?.error) && (
        <p role="alert">{matrix?.error || detail?.error || catalog?.error}</p>
      )}
      {(!matrix || !detail) && <p role="status">{labels.calculating}</p>}
      {matrix?.value && (
        <div className="matrix-scroll" aria-label={labels.correlationMatrix} role="region" tabIndex={0}>
          <table className="analysis-table matrix">
            <caption>{labels.matrixCaption}</caption>
            <thead>
              <tr>
                <th scope="col">{labels.firstMetric}</th>
                {shownAxes.map((axis) => (
                  <th key={axis.key} scope="col">
                    {axis.label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {shownAxes.map((row, rowIndex) => (
                <tr key={row.key}>
                  <th scope="row">{row.label}</th>
                  {matrix
                    .value!.cells.filter((cell) => cell.row === rowIndex)
                    .map((cell) => {
                      const column = shownAxes[cell.column];
                      return <td key={column.key}>
                        <button
                          type="button"
                          aria-label={row.label + " → " + column.label}
                          aria-describedby={`${matrixId}-${cell.row}-${cell.column}`}
                          aria-pressed={first.key === row.key && second.key === column.key}
                          onClick={() => select([row.key, column.key])}
                        >
                          <span id={`${matrixId}-${cell.row}-${cell.column}`}>
                            {cell.rho == null ? "—" : format(Number(cell.rho))}
                            <small>n={cell.n}</small>
                          </span>
                        </button>
                      </td>;
                    })}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <p>{labels.correlationExploratory}</p>
      <p>{labels.seriesCorrelationDays}</p>
      {(shownAxes.some((axis) => axis.request.journal) || first.request.journal || second.request.journal) &&
        <p>{labels.correlationJournalMethod}</p>}
      <div className="correlation-selectors">
        {[labels.firstMetric, labels.secondMetric].map((label, index) => (
          <label key={label}>
            {label}
            <select
              value={index === 0 ? first.key : second.key}
              onChange={(event) =>
                select(
                  index === 0
                    ? [event.target.value, second.key]
                    : [first.key, event.target.value],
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
          {summary && <ShareReport title={labels.shareCorrelationPair} preview={{
            tool: "compute_correlation",
            selection: "series-correlation",
            result: {
              x: (first.request.recovery ? first.axis : first.label).slice(0, 500),
              y: (second.request.recovery ? second.axis : second.label).slice(0, 500),
              from: summary.from, end: summary.end, lag: summary.lag, zone: summary.zone,
              method: summary.method, n: summary.n, missing: summary.missing, rho: summary.rho,
              interval: summary.interval ? {
                lower: summary.interval.lower, upper: summary.interval.upper,
                blockDays: summary.interval.blockDays, replicates: summary.interval.replicates,
              } : null,
            },
          }} />}
        </div>
      )}
    </section>
  );
}

function MatrixAxes({ options, applied, apply }: {
  options: AxisOption[];
  applied: string[];
  apply: (keys: string[]) => void;
}) {
  const [draft, setDraft] = useState<string[]>();
  const selected = draft?.every((key) => options.some((option) => option.key === key)) ? draft : applied;
  const available = options.find((option) => !selected.includes(option.key));

  return (
    <details className="matrix-options">
      <summary>{labels.matrixChooseAxes}</summary>
      <form onSubmit={(event) => {
        event.preventDefault();
        apply(selected);
      }}>
        <div className="correlation-selectors">
          {selected.map((key, index) => {
            const title = labels.matrixAxisNumber.replace("{number}", String(index + 1));
            return (
              <div key={index}>
                <label>
                  {title}
                  <select value={key} onChange={(event) =>
                    setDraft(selected.map((picked, slot) => slot === index ? event.target.value : picked))
                  }>
                    {options.filter((option) => option.key === key || !selected.includes(option.key)).map((option) =>
                      <option key={option.key} value={option.key}>{option.label}</option>
                    )}
                  </select>
                </label>
                {selected.length > 2 && <button type="button"
                  aria-label={labels.matrixRemoveAxisNumber.replace("{number}", String(index + 1))}
                  onClick={() => setDraft(selected.filter((_, slot) => slot !== index))}
                >{labels.matrixRemoveAxis}</button>}
              </div>
            );
          })}
        </div>
        <div className="actions">
          {available && selected.length < maximumAxes && <button type="button"
            onClick={() => setDraft([...selected, available.key])}
          >{labels.matrixAddAxis}</button>}
          <button type="submit" disabled={selected.length === applied.length && selected.every((key, index) => key === applied[index])}>
            {labels.matrixApplyAxes}
          </button>
        </div>
      </form>
    </details>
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
