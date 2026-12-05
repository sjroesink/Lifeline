import { useEffect, useRef, useState } from "react";
import { dayShift, ownerApi, requireData, seriesKey, seriesLabel, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";
import { PeriodFields, previousPeriods, validPeriods, type PeriodDates } from "./PeriodComparison";
import type { components } from "./owner-api";
import { ShareReport } from "./ReportApproval";

type Report = components["schemas"]["SeriesPatternReport"];
const weekday = new Intl.DateTimeFormat("nl-NL", { weekday: "short", timeZone: "UTC" });
const number = new Intl.NumberFormat("nl-NL", { maximumFractionDigits: 2 });
const bands = [[-1, labels.patternsFullDay], ...labels.patternsDayparts.map((label, index) => [index, label])] as const;

export function SeriesPatterns({ day }: { day: string }) {
  const [opened, setOpened] = useState(false);
  return <section className="panel">
    <h2>{labels.seriesPatterns}</h2>
    <details onToggle={event => { if (event.currentTarget.open) setOpened(true); }}>
      <summary>{labels.openPatterns}</summary>
      {opened && <PatternForm day={day} />}
    </details>
  </section>;
}

function PatternForm({ day }: { day: string }) {
  const [dates, setDates] = useState(() => {
    const lastWeek = previousPeriods(day, "week");
    return { ...lastWeek, from: dayShift(lastWeek.from, -77) };
  });
  const [catalog, setCatalog] = useState<SeriesDescriptor[]>();
  const [selected, setSelected] = useState("");
  const [result, setResult] = useState<Report>();
  const [band, setBand] = useState(-1);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const request = useRef<AbortController | null>(null);
  const current = catalog?.find(series => seriesKey(series) === selected);
  const cells = result?.cells.filter(cell => cell.band === band) ?? [];
  useEffect(() => {
    const controller = new AbortController();
    ownerApi.GET("/api/v1/series", { params: { query: { numericOnly: true } }, signal: controller.signal })
      .then(reply => { if (!controller.signal.aborted) setCatalog(requireData(reply)); })
      .catch(() => { if (!controller.signal.aborted) setError(labels.patternsLoadError); });
    return () => { controller.abort(); request.current?.abort(); };
  }, []);

  function changeDates(next: PeriodDates) {
    setDates(next); setResult(undefined); setError("");
  }

  async function calculate() {
    if (!current || !validPeriods(dates, false)) return;
    const controller = new AbortController();
    request.current = controller;
    setBusy(true); setError(""); setResult(undefined); setBand(-1);
    const { source, dataset, metric, unit } = current;
    const { from, to } = dates;
    try {
      const report = requireData(await ownerApi.GET("/api/v1/series/{source}/patterns", {
        params: { path: { source }, query: { dataset, metric, unit, from, to } }, signal: controller.signal,
      }));
      if (!controller.signal.aborted) setResult(report);
    } catch {
      if (!controller.signal.aborted) setError(labels.patternsLoadError);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  return <>
    {error && <p role="alert">{error}</p>}
    {!catalog && !error && <p role="status">{labels.calculating}</p>}
    {catalog?.length === 0 && <p>{labels.noQuestionSeries}</p>}
    {!!catalog?.length && <fieldset disabled={busy}>
      <legend>{labels.patternsSettings}</legend>
      <label>{labels.selectQuestionSeries}
        <select value={selected} onChange={event => {
          setSelected(event.target.value); setResult(undefined); setError("");
        }}>
          <option value="">{labels.selectQuestionSeries}</option>
          {catalog.map(series => <option key={seriesKey(series)} value={seriesKey(series)}>
            {seriesLabel(series)}{catalog.some(other => other !== series && seriesLabel(other) === seriesLabel(series)) ? ` · ${series.source}` : ""}
          </option>)}
        </select>
      </label>
      <PeriodFields dates={dates} change={changeDates} day={day} comparison={false} />
      <button type="button" disabled={!current || !validPeriods(dates, false)} onClick={calculate}>{labels.computePatterns}</button>
    </fieldset>}
    {busy && <p role="status">{labels.calculating}</p>}
    {result && current && <>
      {result.cells.some(cell => cell.band >= 0) && <label>{labels.patternsTimeBand}
        <select value={band} onChange={event => setBand(Number(event.target.value))}>
          {bands.map(([value, name]) => <option key={value} value={value}>{name}</option>)}
        </select>
      </label>}
      <table className="analysis-table period-table">
        <caption>{labels.seriesPatterns} · {result.zone}</caption>
        <thead><tr>
          <th scope="col">{labels.weekday}</th>
          <th scope="col">{labels.patternsMedian}{current.unit && ` (${current.unit})`}</th>
          <th scope="col">{labels.patternsCoverage}</th>
        </tr></thead>
        <tbody>{cells.map(cell => <tr key={cell.weekday}>
          <th scope="row">{weekday.format(Date.UTC(2024, 0, cell.weekday))}</th>
          <td>{cell.median == null ? "—" : number.format(cell.median)}
            {cell.lower != null && cell.upper != null && <small>{number.format(cell.lower)}–{number.format(cell.upper)}</small>}
          </td>
          <td>{cell.reported}/{cell.possible}{cell.excluded > 0 && <small>{cell.excluded} {labels.patternsExcluded}</small>}</td>
        </tr>)}</tbody>
      </table>
      <p>{labels.patternsMethod.replace("{minimum}", String(result.minimumDays))}</p>
      <ShareReport title={labels.shareSeriesPatterns} preview={{
        tool: "summarize_patterns", selection: "series-pattern", result: {
          method: result.method, zone: result.zone, minimumDays: result.minimumDays,
          source: current.label, dataset: current.dataset, metric: current.metric, unit: current.unit,
          from: dates.from, to: dates.to, band, cells,
        },
      }} />
    </>}
  </>;
}
