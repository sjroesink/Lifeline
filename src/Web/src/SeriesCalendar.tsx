import { useEffect, useRef, useState, type FormEvent } from "react";
import { dayShift, ownerApi, requireData, seriesKey, seriesLabel, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";
import type { components } from "./owner-api";
import { HistoryChart } from "./SeriesHistory";
import { calendarMaximumDays, type CalendarGroup } from "./questionCalendar";
import { measurementSearchTerms, rankQuestionChoices } from "./questionChoices";
import { ShareReport } from "./ReportApproval";

type Bucket = components["schemas"]["SeriesCalendarBucket"];
type Selection = { from: string; to: string; groupBy: CalendarGroup };
type Question = Selection & { search: string };
const groups = Object.entries(labels.seriesCalendarGroups) as [CalendarGroup, string][];
const shareMinimumDays = 5;
const formatNumber = new Intl.NumberFormat("nl-NL", { maximumSignificantDigits: 6 });
const display = (value: number | null) => value == null ? "—" : formatNumber.format(value);
const dayCount = (from: string, to: string) => 1 + (Date.parse(to) - Date.parse(from)) / 86400000;

export function SeriesCalendar({ day }: { day: string }) {
  const [open, setOpen] = useState(false);
  return <section className="panel">
    <h2>{labels.seriesCalendar}</h2>
    <details onToggle={event => { if (event.currentTarget.open) setOpen(true); }}>
      <summary>{labels.seriesCalendarOpen}</summary>
      {open && <SeriesCalendarReport day={day} />}
    </details>
  </section>;
}

export function SeriesCalendarReport({ day, question }: { day: string; question?: Question }) {
  const [series, setSeries] = useState<SeriesDescriptor[]>();
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    ownerApi.GET("/api/v1/series", { params: { query: { numericOnly: true } }, signal: controller.signal })
      .then(reply => { if (!controller.signal.aborted) setSeries(requireData(reply)); })
      .catch(() => { if (!controller.signal.aborted) setFailed(true); });
    return () => controller.abort();
  }, []);

  if (failed) return <p role="alert">{labels.seriesCalendarError}</p>;
  if (!series) return <p role="status">{labels.calculating}</p>;
  if (!series.length) return <p>{labels.noQuestionSeries}</p>;
  return <CalendarForm key={JSON.stringify([day, question])} day={day} series={series} question={question} />;
}

function CalendarForm({ day, series, question }: { day: string; series: SeriesDescriptor[]; question?: Question }) {
  const choices = rankQuestionChoices(series.map(item => ({
    series: item, key: seriesKey(item), label: seriesLabel(item), searchTerms: measurementSearchTerms(item),
  })), question?.search ?? "");
  const first = choices[0];
  const [selected, setSelected] = useState(first.score > 0 && first.score !== choices[1]?.score ? first.key : "");
  const [selection, setSelection] = useState<Selection>(question ?? { from: dayShift(day, -364), to: day, groupBy: "month" });
  const [buckets, setBuckets] = useState<Bucket[]>();
  const [error, setError] = useState(false);
  const [busy, setBusy] = useState(false);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);
  const current = choices.find(choice => choice.key === selected)?.series;
  const { from, to, groupBy } = selection;
  const days = dayCount(from, to);
  const valid = from >= "1990-01-01" && to <= "9998-12-31" && days >= 1 && days <= calendarMaximumDays;

  function changeDates(next: Partial<Selection>) {
    setSelection(previous => ({ ...previous, ...next }));
    setError(false);
    setBuckets(undefined);
  }

  async function calculate(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!current || !valid || busy) return;
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setError(false);
    setBuckets(undefined);
    const { source, metric, dataset, unit } = current;
    try {
      const result = requireData(await ownerApi.GET("/api/v1/series/{source}/calendar", {
        params: { path: { source }, query: { metric, dataset, unit, from, to, groupBy } },
        signal: controller.signal,
      }));
      if (!controller.signal.aborted) setBuckets(result);
    } catch {
      if (!controller.signal.aborted) setError(true);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  return <>
    <form onSubmit={calculate}>
      <fieldset disabled={busy}>
        <legend>{labels.seriesCalendar}</legend>
        <label>{labels.selectQuestionSeries}
          <select value={selected} onChange={event => {
            setSelected(event.target.value);
            setBuckets(undefined);
            setError(false);
          }}>
            <option value="">{labels.selectQuestionSeries}</option>
            {choices.map(choice => <option key={choice.key} value={choice.key}>
              {choice.label}{choices.some(other => other !== choice && other.label === choice.label) ? " · " + choice.series.source : ""}
            </option>)}
          </select>
        </label>
        <label>{labels.seriesCalendarGroup}
          <select value={groupBy} onChange={event => changeDates({ groupBy: event.target.value as CalendarGroup })}>
            {groups.map(([name, label]) => <option key={name} value={name}>{label}</option>)}
          </select>
        </label>
        <label>{labels.periodStart}
          <input type="date" min="1990-01-01" max="9998-12-31" required value={from}
            onChange={event => changeDates({ from: event.target.value })} />
        </label>
        <label>{labels.periodEnd}
          <input type="date" min="1990-01-01" max="9998-12-31" required value={to}
            onChange={event => changeDates({ to: event.target.value })} />
        </label>
        {current && <button type="button" onClick={() => {
          const end = current.last > "9998-12-31" ? "9998-12-31" : current.last;
          changeDates({
            from: [current.first, dayShift(end, 1 - calendarMaximumDays), "1990-01-01"].sort()[2],
            to: end,
          });
        }}>{labels.seriesCalendarAvailable}</button>}
        <button type="submit" disabled={!current || !valid}>{labels.seriesCalendarCompute}</button>
      </fieldset>
    </form>
    {!valid && <p role="status">{labels.seriesCalendarRangeHelp}</p>}
    {busy && <p role="status">{labels.calculating}</p>}
    {error && <p role="alert">{labels.seriesCalendarError}</p>}
    {current && buckets && <CalendarResult series={current} buckets={buckets} selection={selection} />}
  </>;
}

function CalendarResult({ series, buckets, selection }: { series: SeriesDescriptor; buckets: Bucket[]; selection: Selection }) {
  const { from, to, groupBy } = selection;
  const title = seriesLabel(series);
  const coverage = buckets.reduce((total, bucket) => total + bucket.reported, 0);
  return <div aria-live="polite">
    <p>{labels.seriesCalendarMethod}</p>
    {coverage === 0 && <p>{labels.seriesCalendarNoMeasurements}</p>}
    <HistoryChart rows={buckets.map(bucket => ({ ...bucket, day: bucket.from }))}
      title={title} unit={series.unit} from={from} end={to}
      days={dayCount(from, to)} legend={labels.seriesCalendarLegend}
      coverage={{ days: coverage, label: labels.seriesCalendarMeasuredDays }} />
    <div className="series-days">
      <table className="analysis-table period-table">
        <caption>{labels.seriesCalendarGroups[groupBy]} · {title}</caption>
        <thead><tr>
          <th scope="col">{labels.period}</th>
          <th scope="col">{labels.minimum}</th>
          <th scope="col">{labels.medianValue}</th>
          <th scope="col">{labels.maximum}</th>
          <th scope="col">{labels.patternsCoverage}</th>
        </tr></thead>
        <tbody>{buckets.map(bucket => {
          const missing = bucket.possible - bucket.reported - bucket.excluded;
          return <tr key={bucket.period}>
            <th scope="row">{bucket.from} – {bucket.to}
              {bucket.possible < bucket.calendarDays && <small>{labels.seriesCalendarPartial}</small>}
            </th>
            <td>{display(bucket.minimum)}</td>
            <td>{display(bucket.median)}</td>
            <td>{display(bucket.maximum)}</td>
            <td>{bucket.reported}/{bucket.possible}
              {missing > 0 && <small>{labels.seriesCalendarMissing.replace("{count}", String(missing))}</small>}
              {bucket.excluded > 0 && <small>{bucket.excluded} {labels.patternsExcluded}</small>}
            </td>
          </tr>;
        })}</tbody>
      </table>
    </div>
    <ShareReport title={labels.seriesCalendarShare} preview={{
      tool: "summarize_calendar", selection: "series-calendar",
      result: {
        method: "calendar-series-day-median-v1", source: series.label, dataset: series.dataset,
        metric: series.metric, unit: series.unit, from, to, groupBy, minimumDays: shareMinimumDays,
        buckets: buckets.map(({ from, to, possible, reported, excluded, median }) => ({
          from, to, possible, reported, excluded, median: reported < shareMinimumDays ? null : median,
        })),
      },
    }}>
      <p>{labels.seriesCalendarShareCoverage.replace("{minimum}", String(shareMinimumDays))}</p>
    </ShareReport>
  </div>;
}
