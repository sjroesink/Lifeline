import { useEffect, useId, useRef, useState } from "react";
import { api, dayShift, ownerApi, requireData, seriesKey, seriesLabel, type EntryType, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";
import { measurementSearchTerms, rankQuestionChoices } from "./questionChoices";
import type { components } from "./owner-api";
import { ShareReport } from "./ReportApproval";
import { journalAxisOptions, type AxisOption } from "./journalAxes";
import { ControlledCorrelationProposal } from "./ControlledCorrelationProposal";
import { maximumCorrelationLag, type ControlledCorrelation } from "./questionCorrelation";

const names = {
  sleep: labels.sleepDuration,
  hrv: labels.nightHrv,
  rest: labels.restingHeartRate,
  score: labels.sleepScore,
};
const units = { sleep: "min", hrv: "ms", rest: "bpm", score: labels.scoreUnit };
type Metric = keyof typeof names;
const lags = Array.from({ length: maximumCorrelationLag + 1 }, (_, index) => index);
const defaultAxes = Object.keys(names) as Metric[];
const maximumAxes = 6;
type Matrix = components["schemas"]["SeriesMatrixReport"];
type Point = { xDay: string; yDay: string; x: number; y: number };
type SymptomDayCoverage = components["schemas"]["SymptomDayCoverage"];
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
    headacheX?: SymptomDayCoverage | null;
    headacheY?: SymptomDayCoverage | null;
    symptomX?: SymptomDayCoverage | null;
    symptomY?: SymptomDayCoverage | null;
  };
  points: Point[];
  sensitivity?: components["schemas"]["CorrelationSensitivity"] | null;
  dailyChanges?: components["schemas"]["DailyChangeComparison"] | null;
  adjustment?: components["schemas"]["CorrelationAdjustment"] | null;
};
const format = (v: number) =>
  v.toLocaleString("nl-NL", { maximumFractionDigits: 2 });
const symptomKey = (name: string) => JSON.stringify(["symptom", name.toLocaleLowerCase("nl-NL")]);
function useReport<T>(path: string, body?: string, enabled = true) {
  const key = JSON.stringify([path, body]);
  const [response, setResponse] = useState<{
    path: string;
    value?: T;
    error?: string;
  }>();
  useEffect(() => {
    if (!enabled) return;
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
  }, [path, body, enabled, key]);
  return enabled && response?.path === key ? response : undefined;
}

export function CorrelationExplorer({
  day,
  days,
  modelQuestion,
  types,
  controlledQuestion,
  startWithHeadache = false,
  startWithSymptom = false,
}: {
  day: string;
  days: number;
  modelQuestion: string;
  types: EntryType[];
  controlledQuestion?: ControlledCorrelation;
  startWithHeadache?: boolean;
  startWithSymptom?: boolean;
}) {
  const [lag, setLag] = useState(0);
  const [[x, y], select] = useState<[string, string]>(["sleep", startWithHeadache ? "headache" : "hrv"]);
  const [matrixKeys, setMatrixKeys] = useState<string[]>(startWithHeadache ? [...defaultAxes, "headache"] : defaultAxes);
  const [namedSymptoms, setNamedSymptoms] = useState<string[]>([]);
  const [chooseSymptom, setChooseSymptom] = useState(startWithSymptom);
  const [includeJournalPeriods, setIncludeJournalPeriods] = useState(false);
  const [includeDailyChanges, setIncludeDailyChanges] = useState(false);
  const [chooseControl, setChooseControl] = useState(false);
  const [controlKey, setControlKey] = useState("");
  const [onOutcomeDay, setOnOutcomeDay] = useState(false);
  const [questionApplied, setQuestionApplied] = useState(false);
  const awaitingReview = !!controlledQuestion && !questionApplied;
  const matrixId = useId();
  const catalog = useReport<SeriesDescriptor[]>("/series");
  const numericCatalog = useReport<SeriesDescriptor[]>("/series?numericOnly=true", undefined,
    awaitingReview || chooseControl || !!controlKey);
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
    {
      key: "headache",
      label: labels.correlationHeadacheAxis,
      axis: labels.correlationHeadacheAxis,
      searchTerms: labels.questionKeywords.headacheCorrelation,
      request: { headache: true },
    },
    ...namedSymptoms.map((name) => ({
      key: symptomKey(name), label: `${labels.correlationNamedSymptom} · ${name}`, axis: name,
      searchTerms: name, request: { symptom: name },
    })),
  ];
  const first = options.find((option) => option.key === x) ?? options[0];
  const second = options.find((option) => option.key === y) ?? options[1];
  const hasHeadache = !!(first.request.headache || second.request.headache);
  const hasNamedSymptom = !!(first.request.symptom || second.request.symptom);
  const canCompareChanges = !hasHeadache && !hasNamedSymptom;
  const numericKeys = new Set(numericCatalog?.value?.map(seriesKey));
  const numericOptions = options.filter(option =>
    !option.request.headache && !option.request.symptom && (!option.request.source || numericKeys.has(option.key)));
  const controlOptions = numericOptions.filter(option => option.key !== first.key && option.key !== second.key);
  const control = first.key === second.key ? undefined : controlOptions.find(option => option.key === controlKey);
  const matrixAxes = matrixKeys.map((key) => options.find((option) => option.key === key));
  const shownAxes = matrixAxes.every((axis) => axis !== undefined) ? matrixAxes : options.slice(0, defaultAxes.length);
  const matrixInput: components["schemas"]["SeriesMatrixSelection"] = {
    end: day,
    days,
    lag,
    axes: shownAxes.map((axis) => axis.request),
  };
  const matrix = useReport<Matrix>("/analyses/series-correlation-matrix", JSON.stringify(matrixInput), !awaitingReview);
  const detailInput: components["schemas"]["CorrelationSelection"] = {
    end: day,
    days,
    lag,
    x: first.request,
    y: second.request,
    ...(includeJournalPeriods && { includeJournalPeriods: true }),
    ...(canCompareChanges && includeDailyChanges && { includeDailyChanges: true }),
    ...(control && { control: { axis: control.request, onOutcomeDay: lag > 0 && onOutcomeDay } }),
  };
  const detailKey = JSON.stringify(detailInput);
  const detail = useReport<Detail>("/analyses/series-correlation", detailKey, !awaitingReview);
  const report = detail?.value;
  function selectPair(firstKey: string, secondKey: string) {
    select([firstKey, secondKey]);
    if (controlKey === firstKey || controlKey === secondKey || firstKey === secondKey) setControlKey("");
  }
  function addSymptom(name: string) {
    const key = symptomKey(name);
    setNamedSymptoms(current => current.some(saved => symptomKey(saved) === key) ? current : [...current, name]);
    setMatrixKeys(current => current.length < maximumAxes && !current.includes(key) ? [...current, key] : current);
    selectPair(first.key, key);
  }
  if (controlledQuestion && awaitingReview) {
    if (!catalog || !numericCatalog) return <p role="status">{labels.correlationQuestionLoading}</p>;
    return <>
      {(catalog.error || numericCatalog.error) && <p role="status">{labels.correlationControlCatalogError}</p>}
      <ControlledCorrelationProposal question={controlledQuestion} options={options} controls={numericOptions}
        from={dayShift(day, 1 - days)} to={day}
        apply={draft => {
          selectPair(draft.first, draft.second);
          setControlKey(draft.control);
          setLag(draft.lag);
          setOnOutcomeDay(draft.onOutcomeDay);
          setChooseControl(true);
          setQuestionApplied(true);
        }} />
    </>;
  }
  return (
    <section>
      <h3>{labels.correlationMatrix}</h3>
      <p>{labels.correlationDirection}</p>
      {modelQuestion && catalog?.value && <CorrelationSuggestion question={modelQuestion}
        options={options.filter(option => !option.request.symptom)} day={day} days={days}
        apply={({ first, second, lag }) => { selectPair(first.key, second.key); setLag(lag); }} />}
      <label>
        {labels.lagDays}
        <select
          value={lag}
          onChange={event => setLag(Number(event.target.value))}
        >
          {lags.map(i => (
            <option key={i} value={i}>
              {i}
            </option>
          ))}
        </select>
      </label>
      <details open={chooseSymptom} onToggle={(event) => setChooseSymptom(event.currentTarget.open)}>
        <summary>{labels.correlationAddSymptom}</summary>
        {chooseSymptom && <NamedSymptom day={day} days={days} add={addSymptom} />}
      </details>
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
                          onClick={() => selectPair(row.key, column.key)}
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
      {(hasHeadache || shownAxes.some(axis => axis.request.headache)) && <p>{labels.correlationHeadacheMethod}</p>}
      {(hasNamedSymptom || shownAxes.some(axis => axis.request.symptom)) && <p>{labels.correlationSymptomMethod}</p>}
      <div className="correlation-selectors">
        {[labels.firstMetric, labels.secondMetric].map((label, index) => (
          <label key={label}>
            {label}
            <select
              value={index === 0 ? first.key : second.key}
              onChange={(event) => {
                if (index === 0) selectPair(event.target.value, second.key);
                else selectPair(first.key, event.target.value);
              }}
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
      <label className="check">
        <input type="checkbox" checked={includeJournalPeriods} onChange={(event) => setIncludeJournalPeriods(event.target.checked)} />
        {labels.correlationJournalSensitivity}
      </label>
      {canCompareChanges && <label className="check">
        <input type="checkbox" checked={includeDailyChanges} onChange={(event) => setIncludeDailyChanges(event.target.checked)} />
        {labels.correlationDailyChanges}
      </label>}
      {first.key !== second.key && <details open={chooseControl} onToggle={(event) => setChooseControl(event.currentTarget.open)}>
        <summary>{labels.correlationControlTitle}</summary>
        <label>
          {labels.correlationControlMetric}
          <select value={control?.key ?? ""} onChange={(event) => setControlKey(event.target.value)}>
            <option value="">{labels.correlationNoControl}</option>
            {controlOptions.map(option => <option key={option.key} value={option.key}>{option.label}</option>)}
          </select>
        </label>
        {numericCatalog?.error && <p role="status">{labels.correlationControlCatalogError}</p>}
        {control && lag > 0 && <label>
          {labels.correlationControlDay}
          <select value={onOutcomeDay ? "second" : "first"} onChange={(event) => setOnOutcomeDay(event.target.value === "second")}>
            <option value="first">{labels.correlationControlFirstDay}</option>
            <option value="second">{labels.correlationControlSecondDay}</option>
          </select>
        </label>}
      </details>}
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
            {!hasHeadache && !hasNamedSymptom && <div>
              <dt>{labels.blockInterval}</dt>
              <dd>
                {report.summary.interval
                  ? format(report.summary.interval.lower) +
                    " … " +
                    format(report.summary.interval.upper)
                  : labels.noBlockInterval}
              </dd>
            </div>}
            {([report.summary.headacheX, report.summary.headacheY] as const).map((counts, index) => counts && (
              <div key={index}>
                <dt>{index === 0 ? labels.correlationHeadacheFirst : labels.correlationHeadacheSecond}</dt>
                <dd>{labels.correlationHeadacheCounts.replace("{affected}", String(counts.affected))
                  .replace("{confirmedFree}", String(counts.confirmedFree))}</dd>
              </div>
            ))}
            {([report.summary.symptomX, report.summary.symptomY] as const).map((counts, index) => counts && (
              <div key={index}>
                <dt>{index === 0 ? labels.correlationSymptomFirst : labels.correlationSymptomSecond}</dt>
                <dd>{labels.correlationSymptomCounts.replace("{affected}", String(counts.affected))
                  .replace("{confirmedFree}", String(counts.confirmedFree))}</dd>
              </div>
            ))}
          </dl>
          {report.sensitivity && <>
            <p>{labels.correlationJournalSensitivityHelp}</p>
            <div className="series-days">
              <table className="analysis-table period-table">
                <caption>{labels.correlationJournalSensitivity}</caption>
                <thead><tr>
                  <th scope="col">{labels.correlationSensitivitySelection}</th>
                  <th scope="col">{labels.analyzedPairs}</th>
                  <th scope="col">{labels.correlationSensitivityExcluded}</th>
                  <th scope="col">Spearman ρ</th>
                </tr></thead>
                <tbody>
                  {([
                    [labels.correlationSensitivityAll, { n: report.summary.n, excluded: 0, rho: report.summary.rho }],
                    [labels.correlationSensitivityWithoutIllness, report.sensitivity.withoutIllness],
                    [labels.correlationSensitivityWithoutVacation, report.sensitivity.withoutVacation],
                    [labels.correlationSensitivityWithoutEither, report.sensitivity.withoutEither],
                  ] as const).map(([label, row]) => (
                    <tr key={label}>
                      <th scope="row">{label}</th>
                      <td>{row.n}</td><td>{row.excluded}</td>
                      <td>{row.rho == null ? "—" : format(Number(row.rho))}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>}
          {report.dailyChanges && <DailyChanges result={report.dailyChanges} x={first.axis} y={second.axis} />}
          {report.adjustment && control && <AdjustedCorrelation result={report.adjustment}
            x={first.axis} y={second.axis} control={control.label} />}
          {report.points.length > 0 && (
            <Scatter points={report.points} x={first.axis} y={second.axis} />
          )}
          <p>{hasHeadache || hasNamedSymptom ? labels.correlationHeadacheCaution : labels.correlationCaution}</p>
          <CorrelationApproval key={detailKey} report={report} first={first} second={second}
            control={control} onOutcomeDay={lag > 0 && onOutcomeDay} />
        </div>
      )}
    </section>
  );
}

function CorrelationApproval({ report, first, second, control, onOutcomeDay }: {
  report: Detail;
  first: AxisOption;
  second: AxisOption;
  control: AxisOption | undefined;
  onOutcomeDay: boolean;
}) {
  const [shareNames, setShareNames] = useState(false);
  const [shareAdjustment, setShareAdjustment] = useState(false);
  const summary = report.summary;
  const adjustment = report.adjustment;
  function shareLabel(option: AxisOption) {
    if (option.request.symptom && !shareNames) return labels.correlationNamedSymptom;
    return (option.request.recovery ? option.axis : option.label).slice(0, 500);
  }
  return <ShareReport title={labels.shareCorrelationPair} preview={{
    tool: "compute_correlation",
    selection: "series-correlation",
    result: {
      x: shareLabel(first), y: shareLabel(second),
      from: summary.from, end: summary.end, lag: summary.lag, zone: summary.zone,
      method: summary.method, n: summary.n, missing: summary.missing, rho: summary.rho,
      interval: summary.interval ? {
        lower: summary.interval.lower, upper: summary.interval.upper,
        blockDays: summary.interval.blockDays, replicates: summary.interval.replicates,
      } : null,
      ...(summary.headacheX && { headacheX: summary.headacheX }),
      ...(summary.headacheY && { headacheY: summary.headacheY }),
      ...(summary.symptomX && { symptomX: summary.symptomX }),
      ...(summary.symptomY && { symptomY: summary.symptomY }),
      ...(shareAdjustment && adjustment && control && { adjustment: {
        method: adjustment.method, control: shareLabel(control), onOutcomeDay,
        minimumPairs: adjustment.minimumPairs, n: adjustment.n, missingControl: adjustment.missingControl,
        unadjustedRho: adjustment.unadjustedRho == null ? null : Number(adjustment.unadjustedRho),
        adjustedRho: adjustment.adjustedRho == null ? null : Number(adjustment.adjustedRho),
      } }),
    },
  }}>
    {(first.request.symptom || second.request.symptom) && <label className="check">
      <input type="checkbox" checked={shareNames} onChange={event => setShareNames(event.target.checked)} />
      {labels.shareCorrelationSymptomNames}
    </label>}
    {adjustment && control && <label className="check">
      <input type="checkbox" checked={shareAdjustment} onChange={event => setShareAdjustment(event.target.checked)} />
      {labels.shareCorrelationAdjustment}
    </label>}
  </ShareReport>;
}

function AdjustedCorrelation({ result, x, y, control }: {
  result: NonNullable<Detail["adjustment"]>;
  x: string;
  y: string;
  control: string;
}) {
  return <section>
    <h5>{labels.correlationControlResult.replace("{metric}", () => control)}</h5>
    <p>{labels.correlationControlHelp}</p>
    <dl>
      <div><dt>{labels.correlationControlComplete}</dt><dd>{result.n}</dd></div>
      <div><dt>{labels.correlationControlMissing}</dt><dd>{result.missingControl}</dd></div>
      <div><dt>{labels.correlationUnadjusted}</dt><dd>{result.unadjustedRho == null ? "—" : format(Number(result.unadjustedRho))}</dd></div>
      <div><dt>{labels.correlationAdjusted}</dt><dd>{result.adjustedRho == null ? "—" : format(Number(result.adjustedRho))}</dd></div>
    </dl>
    {result.adjustedRho == null && <p>
      {labels.correlationControlInsufficient.replace("{minimum}", String(result.minimumPairs))}
    </p>}
    {result.points.length > 0 && <details>
      <summary>{labels.correlationControlPoints}</summary>
      <div className="series-days">
        <table className="analysis-table period-table">
          <thead><tr>{[x, y, control].map((label, index) => <th scope="col" key={index}>{label}</th>)}</tr></thead>
          <tbody>{result.points.map(point => <tr key={point.xDay}>
            <td><time>{point.xDay}</time> · {format(point.x)}</td>
            <td><time>{point.yDay}</time> · {format(point.y)}</td>
            <td><time>{point.controlDay}</time> · {format(point.control)}</td>
          </tr>)}</tbody>
        </table>
      </div>
    </details>}
  </section>;
}

function DailyChanges({ result, x, y }: { result: NonNullable<Detail["dailyChanges"]>; x: string; y: string }) {
  const coefficient = (value: number | string | null) => value == null ? "—" : format(Number(value));
  return <section>
    <h5>{labels.correlationDailyChanges}</h5>
    <p>{labels.correlationDailyChangesHelp}</p>
    <dl>
      <div><dt>{labels.correlationComparableChanges}</dt><dd>{result.n} / {result.n + result.missing}</dd></div>
      <div><dt>{labels.correlationMatchedLevels}</dt><dd>{coefficient(result.levelRho)}</dd></div>
      <div><dt>{labels.correlationChangeCoefficient}</dt><dd>{coefficient(result.changeRho)}</dd></div>
    </dl>
    {result.points.length > 0 && <details>
      <summary>{labels.correlationChangePoints}</summary>
      <Scatter points={result.points.map(point => ({ ...point, x: Number(point.x), y: Number(point.y) }))}
        x={labels.correlationChangeAxis.replace("{axis}", x)}
        y={labels.correlationChangeAxis.replace("{axis}", y)} />
    </details>}
  </section>;
}

function NamedSymptom({ day, days, add }: { day: string; days: number; add: (name: string) => void }) {
  const [name, setName] = useState("");
  const listId = useId();
  const names = useReport<string[]>("/analyses/food-symptom/names?" + new URLSearchParams({ end: day, days: String(days) }));
  return <form onSubmit={(event) => {
    event.preventDefault();
    const selected = name.trim();
    if (selected) { add(selected); setName(""); }
  }}>
    <label>{labels.foodSymptomName}
      <input type="text" list={listId} maxLength={8000} required value={name} onChange={(event) => setName(event.target.value)} />
    </label>
    <datalist id={listId}>{names?.value?.map(item => <option key={item} value={item} />)}</datalist>
    {names?.error && <p role="status">{labels.correlationSymptomNamesUnavailable}</p>}
    <button disabled={!name.trim()}>{labels.correlationUseSymptom}</button>
  </form>;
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
