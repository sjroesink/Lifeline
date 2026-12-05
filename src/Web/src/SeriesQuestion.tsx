import { useEffect, useRef, useState } from "react";
import { listSeries, ownerApi, requireData, seriesKey, seriesLabel, type SeriesDescriptor } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";
import type { ClockWindow } from "./questionClock";
import { ShareReport } from "./ReportApproval";

type Summary = components["schemas"]["SeriesPeriodSummary"];
type Operation = keyof typeof labels.seriesOperations;
const operations = Object.keys(labels.seriesOperations) as Operation[];
const words = (value: string) => value.normalize("NFKD").replace(/\p{M}/gu, "")
  .toLowerCase().match(/[\p{L}\p{N}]+/gu) ?? [];

export function seriesOperations(query: string) {
  const phrase = " " + words(query).join(" ") + " ";
  return operations.filter(op => labels.seriesOperationWords[op].some(word => phrase.includes(" " + word + " ")));
}

function rankedSeries(series: SeriesDescriptor[], query: string) {
  const terms = new Set(words(query).filter(w => !labels.questionStopWords.includes(w) && w.length > 1));
  const synonyms: Record<string, string> = labels.seriesMetricWords;
  const units: Record<string, string> = labels.seriesUnitWords;
  return series.map(s => {
    const names = new Set(words([seriesLabel(s), s.metric, synonyms[s.metric], units[s.unit]].join(" ")));
    const score = [...terms].filter(term => names.has(term)).length;
    return { s, key: seriesKey(s), label: seriesLabel(s), score };
  }).sort((a, b) => b.score - a.score || a.label.localeCompare(b.label, "nl") || a.key.localeCompare(b.key));
}

type Period = { from: string; to: string; days: number; zone: string; clock: ClockWindow; caption: string };
export function SeriesQuestion({ query, modelQuestion, inferred, ...period }: Period & {
  query: string; modelQuestion: string; inferred: Operation[];
}) {
  const [expanded, setExpanded] = useState(false);
  const [series, setSeries] = useState<SeriesDescriptor[]>();
  const [plannerAvailable, setPlannerAvailable] = useState(false);
  const [error, setError] = useState("");
  const open = expanded || inferred.length > 0;
  useEffect(() => {
    if (!open) return;
    let active = true;
    setError("");
    listSeries().then(rows => { if (active) setSeries(rows); })
      .catch((e: Error) => { if (active) setError(e.message); });
    ownerApi.GET("/api/v1/ai/question-plan").then(({ data }) => {
      if (active) setPlannerAvailable(data?.available === true);
    }).catch(() => { if (active) setPlannerAvailable(false); });
    return () => { active = false; };
  }, [open]);
  if (!open) return <button type="button" onClick={() => setExpanded(true)}>{labels.askSeries}</button>;
  return <section>
    <h3>{labels.askSeries}</h3>
    {error ? <p role="alert">{error}</p> : !series ? <p role="status">{labels.calculating}</p> :
      !series.length ? <p>{labels.noQuestionSeries}</p> :
      <QuestionForm key={JSON.stringify([modelQuestion, period.from, period.to, period.clock])} {...period}
        series={series} query={query} modelQuestion={modelQuestion} inferred={inferred} plannerAvailable={plannerAvailable} />}
  </section>;
}

function QuestionForm({ series, query, modelQuestion, inferred, plannerAvailable, from, to, days, zone, clock, caption }: Period & {
  series: SeriesDescriptor[]; query: string; modelQuestion: string; inferred: Operation[]; plannerAvailable: boolean;
}) {
  const choices = rankedSeries(series, query);
  const top = choices[0];
  const [selected, setSelected] = useState(top?.score > 0 && top.score !== choices[1]?.score ? top.key : "");
  const [op, setOp] = useState<Operation | "">(inferred.length === 1 ? inferred[0] : "");
  const [result, setResult] = useState<Summary>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [planning, setPlanning] = useState(false);
  const [planMessage, setPlanMessage] = useState("");
  const planRequest = useRef<AbortController | null>(null);
  useEffect(() => () => planRequest.current?.abort(), []);
  const current = choices.find(c => c.key === selected)?.s;
  const duplicates = new Set<string>();
  const seen = new Set<string>();
  for (const { label } of choices) {
    if (seen.has(label)) duplicates.add(label);
    seen.add(label);
  }
  async function propose() {
    const candidates = choices.slice(0, 24);
    const controller = new AbortController();
    planRequest.current = controller;
    setPlanning(true); setPlanMessage(""); setResult(undefined); setError("");
    try {
      const { choice, operation } = requireData(await ownerApi.POST("/api/v1/ai/question-plan", {
        params: { header: { "X-Life-Request": "1" } },
        body: { question: modelQuestion.trim(), candidates: candidates.map(c => c.label.slice(0, 140)) },
        signal: controller.signal,
      }));
      if (controller.signal.aborted) return;
      if (typeof choice === "number" && candidates[choice] && operations.includes(operation as Operation)) {
        setSelected(candidates[choice].key); setOp(operation as Operation); setPlanMessage(labels.seriesPlannerReview);
      } else {
        setPlanMessage(labels.seriesPlannerUnclear);
      }
    } catch {
      if (!controller.signal.aborted) setPlanMessage(labels.seriesPlannerError);
    } finally {
      if (!controller.signal.aborted) setPlanning(false);
    }
  }
  async function calculate() {
    if (!current || !op) return;
    const { source, dataset, metric, unit } = current;
    setBusy(true); setError(""); setResult(undefined);
    try {
      setResult(requireData(await ownerApi.GET("/api/v1/series/{source}/summary", {
        params: { path: { source }, query: { dataset, metric, unit, from, to, ...clock } },
      })));
    } catch (e) { setError((e as Error).message); }
    finally { setBusy(false); }
  }
  return <>
    {plannerAvailable && <>
      <p>{labels.seriesPlannerPrivacy}</p>
      <button type="button" disabled={planning || busy || modelQuestion.trim().length > 800}
        onClick={propose}>{labels.seriesPlannerAction}</button>
      {planning && <p role="status">{labels.seriesPlannerWorking}</p>}
      {planMessage && <p role="status">{planMessage}</p>}
    </>}
    <label>{labels.seriesOperation}
      <select value={op} disabled={busy || planning} onChange={e => { setOp(e.target.value as Operation | ""); setResult(undefined); setError(""); setPlanMessage(""); }}>
        <option value="">{labels.selectSeriesOperation}</option>
        {operations.map(k => <option key={k} value={k}>{labels.seriesOperations[k]}</option>)}
      </select>
    </label>
    <label>{labels.selectQuestionSeries}
      <select value={selected} disabled={busy || planning} onChange={e => { setSelected(e.target.value); setResult(undefined); setError(""); setPlanMessage(""); }}>
        <option value="">{labels.selectQuestionSeries}</option>
        {choices.map(c => <option key={c.key} value={c.key}>{c.label}{duplicates.has(c.label) ? " · " + c.s.source : ""}</option>)}
      </select>
    </label>
    <small>{labels.seriesSummaryScope}</small>
    {caption && <p>{labels.seriesClockLimit} · {caption} · {zone}</p>}
    <button type="button" disabled={!current || !op || busy || planning} onClick={calculate}>{labels.computeSeriesAnswer}</button>
    {error && <p role="alert">{error}</p>}
    {busy && <p role="status">{labels.calculating}</p>}
    {result && op && current && <Answer report={result} op={op} unit={current.unit} days={days} zone={zone} />}
    {result && op && op !== "latest" && current && <ShareAnswer summary={result} op={op} series={current}
      from={from} to={to} clock={clock} zone={zone} />}
  </>;
}

function ShareAnswer({ summary, op, series, from, to, clock, zone }: {
  summary: Summary; op: Exclude<Operation, "latest">; series: SeriesDescriptor;
  from: string; to: string; clock: ClockWindow; zone: string;
}) {
  // An aggregate grant contains the chosen statistic and its coverage, without individual observations.
  const preview = { tool: "summarize_period", selection: "series", result: {
    method: "observed-series-summary-v1", source: series.label, dataset: series.dataset,
    metric: series.metric, unit: series.unit, from, to, zone, ...clock, operation: op,
    value: op === "count" ? summary.records : summary[op], resultUnit: op === "count" ? "records" : series.unit,
    records: summary.records, numeric: summary.numeric, daysWithRecords: summary.daysWithRecords,
    daysWithNumbers: summary.daysWithNumbers,
  } };
  return <ShareReport title={labels.shareSeriesAnswer} preview={preview} />;
}

function Answer({ report, op, unit, days, zone }: { report: Summary; op: Operation; unit: string; days: number; zone: string }) {
  const number = new Intl.NumberFormat("nl-NL", { maximumSignificantDigits: 6 });
  const count = new Intl.NumberFormat("nl-NL");
  const numeric = op === "count" ? report.records : op === "latest" ? report.latestValue : report[op];
  const value = numeric == null ? (op === "latest" && report.latestState) || labels.unknown :
    op === "count" ? count.format(numeric) : [number.format(numeric), unit].filter(Boolean).join(" ");
  const instant = op === "minimum" ? report.minimumAt : op === "maximum" ? report.maximumAt :
    op === "latest" ? report.latestAt : null;
  return <div aria-live="polite">
    <dl>
      <div><dt>{labels.seriesOperations[op]}</dt><dd>{value}</dd></div>
      {instant && <div><dt>{op === "latest" ? labels.seriesActualLatest : labels.seriesFirstExtreme}</dt>
        <dd><time dateTime={instant}>{new Intl.DateTimeFormat("nl-NL", {
          timeZone: zone, year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit",
          minute: "2-digit", second: "2-digit", timeZoneName: "shortOffset",
        }).format(new Date(instant))}</time></dd></div>}
      <div><dt>{labels.observations}</dt><dd>{count.format(report.records)}</dd></div>
      <div><dt>{labels.seriesAnswerRecords}</dt><dd>{count.format(report.numeric)}</dd></div>
      <div><dt>{labels.daysWithRecords}</dt><dd>{report.daysWithRecords} / {days}</dd></div>
      <div><dt>{labels.seriesNumericCoverage}</dt><dd>{report.daysWithNumbers} / {days}</dd></div>
    </dl>
    {(op === "mean" || op === "median") && <small>{labels.seriesSampleMean}</small>}
  </div>;
}
