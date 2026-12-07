import { useEffect, useState } from "react";
import { dayShift, listSeries, seriesKey, seriesLabel, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";

export function MeasurementExport({ zone }: { zone: string }) {
  const [open, setOpen] = useState(false);
  return <details onToggle={event => { if (event.currentTarget.open) setOpen(true); }}>
    <summary>{labels.measurementExport}</summary>
    {open && <MeasurementExportForm zone={zone} />}
  </details>;
}

function MeasurementExportForm({ zone }: { zone: string }) {
  const [catalog, setCatalog] = useState<SeriesDescriptor[]>();
  const [failed, setFailed] = useState(false);
  const [chosen, setChosen] = useState("");
  const [{ from, to }, setDates] = useState({ from: "", to: "" });
  useEffect(() => {
    let active = true;
    listSeries().then(rows => { if (active) setCatalog(rows); })
      .catch(() => { if (active) setFailed(true); });
    return () => { active = false; };
  }, []);

  if (failed) return <p role="alert">{labels.measurementExportLoadError}</p>;
  if (!catalog) return <p role="status">{labels.calculating}</p>;
  if (!catalog.length) return <p>{labels.noSeries}</p>;
  const selected = catalog.find(series => seriesKey(series) === chosen);

  return <>
    <p>{labels.measurementExportHelp.replace("{zone}", zone)}</p>
    <label>{labels.selectQuestionSeries}
      <select value={chosen} onChange={event => {
        const key = event.target.value;
        const series = catalog.find(item => seriesKey(item) === key);
        setChosen(key);
        if (series) {
          const recent = dayShift(series.last, -29);
          setDates({ from: recent < series.first ? series.first : recent, to: series.last });
        }
      }}>
        <option value="">{labels.selectQuestionSeries}</option>
        {catalog.map(series => <option key={seriesKey(series)} value={seriesKey(series)}>
          {seriesLabel(series)} · {series.first} – {series.last}
          {catalog.some(other => other !== series && seriesLabel(other) === seriesLabel(series)) ? " · " + series.source : ""}
        </option>)}
      </select>
    </label>
    {selected && <form method="get" action={`/api/v1/series/${selected.source}/export`}>
      <input type="hidden" name="dataset" value={selected.dataset} />
      <input type="hidden" name="metric" value={selected.metric} />
      <input type="hidden" name="unit" value={selected.unit} />
      <label>{labels.periodStart}
        <input type="date" name="from" max={to} value={from} required onChange={event => setDates({ from: event.target.value, to })} />
      </label>
      <label>{labels.periodEnd}
        <input type="date" name="to" min={from} value={to} required onChange={event => setDates({ from, to: event.target.value })} />
      </label>
      <div className="actions">
        <button type="button" onClick={() => setDates({ from: selected.first, to: selected.last })}>{labels.seriesCalendarAvailable}</button>
        <button type="submit" disabled={!from || !to || from > to}>{labels.measurementExportDownload}</button>
      </div>
    </form>}
  </>;
}
