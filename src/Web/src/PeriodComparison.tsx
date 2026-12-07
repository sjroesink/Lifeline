import { useEffect, useRef, useState } from "react";
import {
  api,
  ownerApi,
  requireData,
  seriesKey,
  seriesLabel,
  type EntryType,
  type SeriesDescriptor,
} from "./data";
import { ShareReport } from "./ReportApproval";
import { journalAxisOptions } from "./journalAxes";
import { measurementSearchTerms, rankQuestionChoices } from "./questionChoices";
import labels from "./locales/nl.json";

type Preset = "week" | "month" | "year";
export type PeriodDates = {
  from: string;
  to: string;
  referenceFrom: string;
  referenceTo: string;
};
const stamp = (date: Date) => date.toISOString().slice(0, 10);
export function previousPeriods(day: string, preset: Preset): PeriodDates {
  const anchor = new Date(day + "T00:00:00Z");
  function boundary(back: number) {
    const date = new Date(anchor);
    if (preset === "week")
      date.setUTCDate(
        date.getUTCDate() - ((date.getUTCDay() + 6) % 7) - 7 * back,
      );
    else if (preset === "month") date.setUTCMonth(date.getUTCMonth() - back, 1);
    else date.setUTCFullYear(date.getUTCFullYear() - back, 0, 1);
    return date;
  }
  function preceding(boundary: Date) {
    boundary.setUTCDate(boundary.getUTCDate() - 1);
    return stamp(boundary);
  }
  return {
    from: stamp(boundary(1)),
    to: preceding(boundary(0)),
    referenceFrom: stamp(boundary(2)),
    referenceTo: preceding(boundary(1)),
  };
}

export function periodPath(dates: PeriodDates, comparison: boolean) {
  const { from, to, referenceFrom, referenceTo } = dates;
  return (
    "/analyses/periods?" +
    new URLSearchParams(
      comparison ? { from, to, referenceFrom, referenceTo } : { from, to },
    )
  );
}
export function validPeriods(dates: PeriodDates, comparison: boolean) {
  const valid = (from: string, to: string) => {
    const span = (Date.parse(to) - Date.parse(from)) / 86400000;
    return span >= 0 && span < 366;
  };
  return (
    valid(dates.from, dates.to) &&
    (!comparison ||
      (valid(dates.referenceFrom, dates.referenceTo) &&
        dates.referenceTo < dates.from))
  );
}
export function PeriodFields({
  dates,
  change,
  day,
  comparison,
}: {
  dates: PeriodDates;
  change: (dates: PeriodDates) => void;
  day: string;
  comparison: boolean;
}) {
  return (
    <>
      <div className="actions">
        {(["week", "month", "year"] as const).map((preset) => (
          <button
            type="button"
            key={preset}
            onClick={() => change(previousPeriods(day, preset))}
          >
            {
              {
                week: labels.previousWeek,
                month: labels.previousMonth,
                year: labels.previousYear,
              }[preset]
            }
          </button>
        ))}
      </div>
      {(
        [
          ["from", "to", labels.selectedPeriod],
          ...(comparison
            ? [
                [
                  "referenceFrom",
                  "referenceTo",
                  labels.referencePeriod,
                ] as const,
              ]
            : []),
        ] as const
      ).map(([start, end, legend]) => (
        <fieldset key={start}>
          <legend>{legend}</legend>
          <div className="pair">
            <label>
              {labels.periodStart}
              <input
                type="date"
                value={dates[start]}
                onChange={(e) => change({ ...dates, [start]: e.target.value })}
              />
            </label>
            <label>
              {labels.periodEnd}
              <input
                type="date"
                value={dates[end]}
                onChange={(e) => change({ ...dates, [end]: e.target.value })}
              />
            </label>
          </div>
        </fieldset>
      ))}
      {!validPeriods(dates, comparison) && (
        <p role="status">
          {comparison
            ? labels.invalidComparisonDates
            : labels.invalidPeriodDates}
        </p>
      )}
    </>
  );
}
const metrics = {
  sleep: labels.sleepDuration,
  hrv: labels.nightHrv,
  rest: labels.restingHeartRate,
  score: labels.sleepScore,
};
type Metric = {
  key: string;
  unit: string;
  n: number;
  missing: number;
  median: number | null;
  mean: number | null;
};
type Period = { from: string; to: string; days: number; metrics: Metric[] };
type Comparison = {
  selected: Period;
  reference: Period;
  differences: { key: string; medianChange: number | null }[];
  method: string;
  zone: string;
  minimumDays: number;
};
type Mode = "recovery" | "series" | "journal";
const recoveryChoices = Object.entries(metrics).map(([key, label]) => ({ key, label,
  searchTerms: labels.periodRecoveryTerms[key as keyof typeof metrics].join(" ") }));

function uniqueChoice<T extends { key: string; label: string; searchTerms: string }>(options: T[], question: string) {
  const [first, second] = rankQuestionChoices(options, question);
  return first?.score > 0 && first.score !== second?.score ? first : undefined;
}

function journalPeriod({ from, to, days, metrics: [{ n, missing, median, mean }] }: Period) {
  return { from, to, days, n, missing, median, mean };
}

export function PeriodComparison({ day, types, initialDates, question }: {
  day: string; types: EntryType[]; initialDates?: PeriodDates; question?: string;
}) {
  const journalOptions = journalAxisOptions(types);
  const inferred = question == null ? undefined : uniqueChoice([
    ...recoveryChoices,
    ...journalOptions.filter(option => option.request.journal?.operation === "median"),
  ], question);
  const [dates, setDates] = useState(() => initialDates ?? previousPeriods(day, "month"));
  const [result, setResult] = useState<Comparison | null>(null);
  const [mode, setMode] = useState<Mode>(() => question == null || recoveryChoices.some(choice => choice.key === inferred?.key)
    ? "recovery" : inferred ? "journal" : "series");
  const [journalKey, setJournalKey] = useState(inferred?.key ?? "");
  const [recoveryKey, setRecoveryKey] = useState(inferred?.key ?? "");
  const selectedJournal = mode === "journal" ? journalOptions.find(option => option.key === journalKey) : undefined;
  const journal = selectedJournal?.request.journal;
  const [catalog, setCatalog] = useState<SeriesDescriptor[]>();
  const [catalogError, setCatalogError] = useState("");
  const [seriesKeyOverride, setSeriesKey] = useState<string>();
  const seriesOptions = (catalog ?? []).map(series => ({ series, key: seriesKey(series),
    label: seriesLabel(series), searchTerms: measurementSearchTerms(series) }));
  const selection = seriesKeyOverride ?? uniqueChoice(seriesOptions, question ?? "")?.key ?? "";
  const selectedSeries = mode === "series"
    ? seriesOptions.find(option => option.key === selection)?.series
    : undefined;
  const labelCounts = new Map<string, number>();
  for (const series of catalog ?? []) {
    const name = seriesLabel(series);
    labelCounts.set(name, (labelCounts.get(name) ?? 0) + 1);
  }
  const format = new Intl.NumberFormat(
    "nl-NL",
    selectedSeries || selectedJournal
      ? { maximumSignificantDigits: 6 }
      : { maximumFractionDigits: 1 },
  );
  const number = (value: number | null) =>
    value == null ? "—" : format.format(value);
  useEffect(() => {
    if (mode !== "series") return;
    const controller = new AbortController();
    setCatalogError("");
    ownerApi
      .GET("/api/v1/series", {
        params: { query: { numericOnly: true } },
        signal: controller.signal,
      })
      .then(requireData)
      .then((rows) => {
        if (!controller.signal.aborted) setCatalog(rows);
      })
      .catch((e: Error) => {
        if (!controller.signal.aborted) setCatalogError(e.message);
      });
    return () => controller.abort();
  }, [mode]);
  const [loading, setLoading] = useState(false),
    [error, setError] = useState("");
  const revision = useRef(0);
  function resetResult() {
    revision.current++;
    setResult(null);
    setLoading(false);
    setError("");
  }
  function change(next: PeriodDates) {
    setDates(next);
    resetResult();
  }
  async function compare() {
    const current = ++revision.current;
    setLoading(true);
    setError("");
    setResult(null);
    try {
      let path = periodPath(dates, true);
      if (selectedSeries) {
        const { source, dataset, metric, unit } = selectedSeries;
        path += "&" + new URLSearchParams({ source, dataset, metric, unit });
      }
      if (journal) {
        path += "&" + new URLSearchParams({ journalType: journal.type, journalVersion: String(journal.version),
          journalField: journal.field, journalOperation: journal.operation });
      }
      if (mode === "recovery" && recoveryChoices.some(choice => choice.key === recoveryKey)) {
        path += "&" + new URLSearchParams({ recoveryMetric: recoveryKey });
      }
      const response = await api<Comparison>(path);
      if (current === revision.current) setResult(response);
    } catch (e) {
      if (current === revision.current) setError((e as Error).message);
    } finally {
      if (current === revision.current) setLoading(false);
    }
  }
  function cell(metric: Metric) {
    return (
      <td>
        {number(metric.median)}
        <small>
          {labels.periodMean} {number(metric.mean)}
        </small>
        <small>
          {metric.n}/{metric.n + metric.missing} {labels.days}
        </small>
      </td>
    );
  }
  return (
    <section className={question == null ? "panel" : undefined} aria-label={question == null ? undefined : labels.periodQuestionTitle}>
      {question == null && <h2>{labels.comparePeriods}</h2>}
      <details open={question == null ? undefined : true}>
        <summary>{question == null ? labels.selectPeriods : labels.periodQuestionTitle}</summary>
        {question != null && <p>{labels.periodQuestionReview} {labels.questionAnchor} <time dateTime={day}>{day}</time></p>}
        <PeriodFields day={day} dates={dates} comparison change={change} />
        <label>
          <input
            type="checkbox"
            checked={mode === "series"}
            onChange={(event) => {
              setMode(event.target.checked ? "series" : "recovery");
              resetResult();
            }}
          />
          {labels.compareImportedPeriods}
        </label>
        <label>
          <input type="checkbox" checked={mode === "journal"} onChange={(event) => {
            setMode(event.target.checked ? "journal" : "recovery");
            resetResult();
          }} />
          {labels.compareJournalPeriods}
        </label>
        {mode === "recovery" && question != null && <label>{labels.metric}
          <select value={recoveryChoices.some(choice => choice.key === recoveryKey) ? recoveryKey : ""}
            onChange={(event) => { setRecoveryKey(event.target.value); resetResult(); }}>
            <option value="">{labels.periodSummary}</option>
            {recoveryChoices.map(({ key, label }) => <option key={key} value={key}>{label}</option>)}
          </select>
        </label>}
        {mode === "journal" && <label>{labels.periodJournalField}
          <select value={selectedJournal?.key ?? ""} onChange={(event) => { setJournalKey(event.target.value); resetResult(); }}>
            <option value="">{labels.choose}</option>
            {journalOptions.map(option => <option key={option.key} value={option.key}>{option.label}</option>)}
          </select>
        </label>}
        {mode === "series" && (
          <>
            <label>
              {labels.selectQuestionSeries}
              <select
                value={selection}
                onChange={(event) => {
                  setSeriesKey(event.target.value);
                  resetResult();
                }}
              >
                <option value="">{labels.selectQuestionSeries}</option>
                {catalog?.map((s) => (
                  <option key={seriesKey(s)} value={seriesKey(s)}>
                    {seriesLabel(s)}
                    {(labelCounts.get(seriesLabel(s)) ?? 0) > 1
                      ? " · " + s.source
                      : ""}
                  </option>
                ))}
              </select>
            </label>
            {catalogError ? (
              <p role="alert">{catalogError}</p>
            ) : !catalog ? (
              <p role="status">{labels.calculating}</p>
            ) : (
              !catalog.length && <p>{labels.noSeries}</p>
            )}
          </>
        )}
        <button
          disabled={
            loading ||
            !validPeriods(dates, true) ||
            (mode === "series" && !selectedSeries) ||
            (mode === "journal" && !selectedJournal)
          }
          onClick={compare}
        >
          {loading ? labels.calculating : labels.comparePeriods}
        </button>
        {error && <p role="alert">{error}</p>}
        {result && (
          <div aria-live="polite">
            <table className="analysis-table period-table">
              <caption>{labels.periodResults}</caption>
              <thead>
                <tr>
                  {[
                    labels.metric,
                    labels.referencePeriod,
                    labels.selectedPeriod,
                    labels.medianChange,
                  ].map((s) => (
                    <th key={s} scope="col">
                      {s}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {result.selected.metrics.map((metric, i) => (
                  <tr key={metric.key}>
                    <th scope="row">
                      {selectedSeries
                        ? seriesLabel(selectedSeries)
                        : selectedJournal?.axis ?? metrics[metric.key as keyof typeof metrics] +
                          " (" +
                          (metric.unit === "score"
                            ? labels.scoreUnit
                            : metric.unit) +
                          ")"}
                    </th>
                    {cell(result.reference.metrics[i])}
                    {cell(metric)}
                    <td>{number(result.differences[i].medianChange)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p>
              {selectedSeries ? labels.seriesPeriodMethod : selectedJournal ? labels.periodJournalMethod : labels.periodMethod}
            </p>
            {selectedSeries && (
              <ShareReport
                title={labels.shareSeriesComparison}
                preview={{
                  tool: "compare_periods",
                  selection: "series",
                  result: {
                    method: result.method,
                    zone: result.zone,
                    minimumDays: result.minimumDays,
                    source: selectedSeries.label,
                    metric: selectedSeries.metric,
                    dataset: selectedSeries.dataset,
                    unit: selectedSeries.unit,
                    selected: result.selected,
                    reference: result.reference,
                    differences: result.differences,
                  },
                }}
              />
            )}
            {journal && selectedJournal && (
              <ShareReport title={labels.shareJournalComparison} preview={{
                tool: "compare_periods", selection: "journal-periods", result: {
                  method: result.method, zone: result.zone, minimumDays: result.minimumDays,
                  label: selectedJournal.axis, aggregation: journal.operation, unit: result.selected.metrics[0].unit,
                  selected: journalPeriod(result.selected), reference: journalPeriod(result.reference),
                  medianChange: result.differences[0].medianChange,
                },
              }} />
            )}
            {mode === "recovery" && (
              <ShareReport title={labels.shareSeriesComparison} preview={{
                tool: "compare_periods", selection: "recovery", result: { ...result, series: null },
              }} />
            )}
          </div>
        )}
      </details>
    </section>
  );
}
