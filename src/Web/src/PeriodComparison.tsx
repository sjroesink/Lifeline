import { useRef, useState } from "react";
import { api } from "./data";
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
type Key = keyof typeof metrics;
type Metric = {
  key: Key;
  unit: string;
  n: number;
  missing: number;
  median: number | null;
  mean: number | null;
};
type Period = { days: number; metrics: Metric[] };
type Comparison = {
  selected: Period;
  reference: Period;
  differences: { key: Key; medianChange: number | null }[];
};
const number = (value: number | null) =>
  value === null
    ? "—"
    : value.toLocaleString("nl-NL", { maximumFractionDigits: 1 });

export function PeriodComparison({ day }: { day: string }) {
  const [dates, setDates] = useState(() => previousPeriods(day, "month"));
  const [result, setResult] = useState<Comparison | null>(null);
  const [loading, setLoading] = useState(false),
    [error, setError] = useState("");
  const revision = useRef(0);
  function change(next: PeriodDates) {
    revision.current++;
    setDates(next);
    setResult(null);
    setLoading(false);
    setError("");
  }
  async function compare() {
    const current = ++revision.current;
    setLoading(true);
    setError("");
    setResult(null);
    try {
      const response = await api<Comparison>(periodPath(dates, true));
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
    <section className="panel">
      <h2>{labels.comparePeriods}</h2>
      <details>
        <summary>{labels.selectPeriods}</summary>
        <PeriodFields day={day} dates={dates} comparison change={change} />
        <button
          disabled={loading || !validPeriods(dates, true)}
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
                      {metrics[metric.key]} (
                      {metric.unit === "score" ? labels.scoreUnit : metric.unit}
                      )
                    </th>
                    {cell(result.reference.metrics[i])}
                    {cell(metric)}
                    <td>{number(result.differences[i].medianChange)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p>{labels.periodMethod}</p>
          </div>
        )}
      </details>
    </section>
  );
}
