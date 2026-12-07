import { useEffect, useRef, useState } from "react";
import { ownerApi, requireData, seriesKey, seriesLabel, writeHeaders, type EntryType, type SeriesDescriptor } from "./data";
import { measurementSearchTerms, questionWords, rankQuestionChoices } from "./questionChoices";
import { mentionedThresholdUnits, thresholdNumber, type questionThreshold, type ThresholdDirection } from "./questionThreshold";
import type { ClockWindow } from "./questionClock";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Plan = NonNullable<ReturnType<typeof questionThreshold>>;
type Request = components["schemas"]["ThresholdRequest"];
type Result = components["schemas"]["ThresholdResult"];
type Aggregation = keyof typeof labels.thresholdAggregations;
type Choice = {
  key: string;
  label: string;
  searchTerms: string;
  unit: string;
  series?: SeriesDescriptor;
  journal?: NonNullable<Request["journal"]>;
  canSum?: boolean;
};
type Period = { from: string; to: string; zone: string; clock: ClockWindow; caption: string };
const directions = Object.keys(labels.thresholdDirections) as ThresholdDirection[];
const aggregates = Object.keys(labels.thresholdAggregations) as Aggregation[];
const dayLabel = new Intl.DateTimeFormat("nl-NL", { dateStyle: "medium", timeZone: "UTC" });
const displayValue = (value: string) => value.replace(".", ",");

export function ThresholdQuestion({ plan, types, onDay, ...period }: Period & {
  plan: Plan;
  types: EntryType[];
  onDay: (day: string) => void;
}) {
  const [series, setSeries] = useState<SeriesDescriptor[]>();
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const request = new AbortController();
    ownerApi.GET("/api/v1/series", { params: { query: { numericOnly: true } }, signal: request.signal })
      .then(requireData)
      .then((response) => { if (!request.signal.aborted) setSeries(response); })
      .catch(() => { if (!request.signal.aborted) { setFailed(true); setSeries([]); } });
    return () => request.abort();
  }, []);
  const choices: Choice[] = (series ?? []).map(item => ({
    key: seriesKey(item), label: seriesLabel(item), searchTerms: measurementSearchTerms(item), unit: item.unit, series: item,
  }));
  const seen = new Set<string>();
  for (const type of [...types].sort((a, b) => b.version - a.version)) {
    for (const field of type.fields) {
      if (field.kind !== "number" && field.kind !== "scale") continue;
      const signature = JSON.stringify([type.key, field.key, field.kind, field.label, field.unit ?? "",
        field.kind === "scale" ? field.min : null, field.kind === "scale" ? field.max : null]);
      if (seen.has(signature)) continue;
      seen.add(signature);
      const unit = field.unit || (field.kind === "scale" ? "score" : "");
      const label = [type.label, field.label, unit === "score" ? labels.scoreUnit : unit].filter(Boolean).join(" · ");
      choices.push({ key: JSON.stringify([type.key, type.version, field.key]), label, unit,
        searchTerms: [type.key, field.key, label].join(" "), journal: { type: type.key, version: type.version, field: field.key },
        canSum: field.kind === "number" });
    }
  }
  return (
    <section aria-label={labels.thresholdQuestion}>
      <h3>{labels.thresholdQuestion}</h3>
      <p>{labels.questionPeriod} · <time>{period.from}</time> – <time>{period.to}</time> · {period.zone}</p>
      {period.caption && <p>{labels.seriesClockLimit} · {period.caption}</p>}
      {failed && <p role="status">{labels.thresholdSeriesUnavailable}</p>}
      {!series ? <p role="status">{labels.calculating}</p> : !choices.length ? <p>{labels.thresholdNoChoices}</p>
        : <ThresholdForm plan={plan} choices={choices} onDay={onDay} {...period} />}
    </section>
  );
}

function ThresholdForm({ plan, choices, onDay, from, to, clock }: Period & {
  plan: Plan;
  choices: Choice[];
  onDay: (day: string) => void;
}) {
  const phrase = plan.ambiguous ? undefined : plan.phrase;
  const expectedUnits = mentionedThresholdUnits(phrase?.after ?? "", choices.map(choice => choice.unit));
  const compatible = (choice: Choice) => expectedUnits.size === 0 || expectedUnits.has(choice.unit);
  const ranked = rankQuestionChoices(choices, plan.subject);
  const candidates = ranked.filter(compatible);
  const top = candidates[0];
  const [selected, setSelected] = useState(top?.score > 0 && top.score !== candidates[1]?.score ? top.key : "");
  const [direction, setDirection] = useState<ThresholdDirection | "">(phrase?.direction ?? "");
  const [limit, setLimit] = useState(phrase ? displayValue(phrase.limit) : "");
  const [aggregation, setAggregation] = useState<Aggregation | "">(() => {
    const words = new Set(questionWords(plan.subject));
    const signatures = labels.thresholdAggregationWords;
    const matches = aggregates.filter(key => signatures[key].some(word => words.has(word)));
    return matches.length === 0 ? "any" : matches.length === 1 ? matches[0] : "";
  });
  const [busy, setBusy] = useState(false);
  const [report, setReport] = useState<Result>();
  const [error, setError] = useState(false);
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);
  const chosen = ranked.find(choice => choice.key === selected);
  const number = thresholdNumber(limit);
  const allowed = chosen && compatible(chosen) && (aggregation !== "sum" || chosen.canSum);

  function reset() { setError(false); setReport(undefined); }
  async function calculate() {
    if (!allowed || !chosen || !number || !direction || !aggregation || busy) return;
    reset();
    const request = new AbortController();
    active.current = request;
    setBusy(true);
    try {
      const series = chosen.series;
      const result = requireData(await ownerApi.POST("/api/v1/analyses/threshold", {
        params: { header: writeHeaders },
        signal: request.signal,
        body: { from, to, direction, limit: number, aggregation, ...clock, journal: chosen.journal,
          series: series && { source: series.source, dataset: series.dataset, metric: series.metric, unit: series.unit } },
      }));
      if (!request.signal.aborted) setReport(result);
    } catch { if (!request.signal.aborted) setError(true); }
    finally { if (!request.signal.aborted) setBusy(false); }
  }

  return (
    <>
      {plan.ambiguous && <p>{plan.problem === "number" ? labels.thresholdNumberHelp : labels.thresholdMultiple}</p>}
      <form className="location-search-fields" onSubmit={(event) => { event.preventDefault(); void calculate(); }}>
        <label>{labels.thresholdReading}
          <select value={selected} disabled={busy} onChange={(event) => { reset(); setSelected(event.target.value); }}>
            <option value="">{labels.choose}</option>
            <optgroup label={labels.thresholdSeriesGroup}>
              {ranked.filter(choice => choice.series).map(choice =>
                <option key={choice.key} value={choice.key} disabled={!compatible(choice)}>{choice.label}</option>)}
            </optgroup>
            <optgroup label={labels.correlationJournal}>
              {ranked.filter(choice => choice.journal).map(choice =>
                <option key={choice.key} value={choice.key} disabled={!compatible(choice)}>{choice.label}</option>)}
            </optgroup>
          </select>
        </label>
        <label>{labels.thresholdCalculation}
          <select value={aggregation} disabled={busy} onChange={(event) => { reset(); setAggregation(event.target.value as Aggregation | ""); }}>
            <option value="">{labels.choose}</option>
            {aggregates.map(key => <option key={key} value={key} disabled={key === "sum" && chosen != null && !chosen.canSum}>
              {labels.thresholdAggregations[key]}
            </option>)}
          </select>
        </label>
        <label>{labels.thresholdDirection}
          <select value={direction} disabled={busy} onChange={(event) => { reset(); setDirection(event.target.value as ThresholdDirection | ""); }}>
            <option value="">{labels.choose}</option>
            {directions.map(key => <option key={key} value={key}>{labels.thresholdDirections[key]}</option>)}
          </select>
        </label>
        <label>{labels.thresholdLimit}{chosen?.unit && " · " + (chosen.unit === "score" ? labels.scoreUnit : chosen.unit)}
          <input value={limit} inputMode="decimal" maxLength={70} disabled={busy}
            onChange={(event) => { reset(); setLimit(event.target.value); }} />
        </label>
        <button disabled={busy || !allowed || !direction || !number || !aggregation}>{labels.thresholdRun}</button>
      </form>
      {expectedUnits.size > 0 && !candidates.length && <p role="status">{labels.thresholdUnitUnavailable}</p>}
      {aggregation === "sum" && chosen && !chosen.canSum && <p role="status">{labels.thresholdSumChoice}</p>}
      {limit && !number && <p role="status">{labels.thresholdNumberHelp}</p>}
      {busy && <p role="status">{labels.calculating}</p>}
      {error && <p role="alert">{labels.thresholdError}</p>}
      {report && <ThresholdAnswer result={report} onDay={onDay} />}
    </>
  );
}

function ThresholdAnswer({ result, onDay }: { result: Result; onDay: (day: string) => void }) {
  const counts = [
    [labels.thresholdMatch, result.matchingDays], [labels.thresholdOther, result.otherDays],
    [labels.thresholdMissing, result.missingDays], [labels.thresholdExcluded, result.excludedDays],
  ] as const;
  const statuses: Record<string, string> = labels.thresholdStatuses;
  return (
    <div aria-live="polite">
      <dl>{counts.map(([label, count]) => <div key={label}><dt>{label}</dt><dd>{count}</dd></div>)}</dl>
      <p>{labels.thresholdCoverage}</p>
      <div className="series-days">
        <table className="analysis-table">
          <caption>{labels.thresholdDays}</caption>
          <thead><tr>
            <th scope="col">{labels.weekday}</th>
            <th scope="col">{labels.thresholdComparedValue}</th>
            <th scope="col">{labels.thresholdNumbers}</th>
            <th scope="col">{labels.thresholdDayResult}</th>
          </tr></thead>
          <tbody>{result.days.map(row => (
            <tr key={row.day}>
              <th scope="row">{Number(row.records) > 0
                ? <button className="subtle" type="button" onClick={() => onDay(row.day)}>{dayLabel.format(Date.parse(row.day))}</button>
                : dayLabel.format(Date.parse(row.day))}</th>
              <td>{row.value == null ? "—" : displayValue(row.value)}</td>
              <td>{row.numeric} / {row.records}</td>
              <td>{statuses[row.status] ?? labels.unknown}</td>
            </tr>
          ))}</tbody>
        </table>
      </div>
    </div>
  );
}
