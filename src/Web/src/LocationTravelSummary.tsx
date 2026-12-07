import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import { correctionModes, locationElapsed } from "./locationHistory";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Summary = components["schemas"]["TravelSummaryReport"];
type Group = components["schemas"]["TravelSummaryGroup"];
type Period = { from: string; to: string };
const dayMs = 86_400_000;
const minimumDay = "1970-01-01";
const maximumDay = "9998-12-31";
const dateLabel = new Intl.DateTimeFormat("nl-NL", { weekday: "short", day: "numeric", month: "short", timeZone: "UTC" });
const modes = [...correctionModes, ["VEHICLE", labels.locationEstimatedModes.VEHICLE]];

export function LocationTravelSummary({ day, revision, openDay }: {
  day: string;
  revision: number;
  openDay: (day: string) => void;
}) {
  const [expanded, setExpanded] = useState(false);
  return (
    <details className="location-search" onToggle={(event) => setExpanded(event.currentTarget.open)}>
      <summary>{labels.locationTravelSummary}</summary>
      {expanded && <TravelSummaryForm day={day} revision={revision} openDay={openDay} />}
    </details>
  );
}

function TravelSummaryForm({ day, revision, openDay }: { day: string; revision: number; openDay: (day: string) => void }) {
  const [period, setPeriod] = useState<Period>();
  const [query, setQuery] = useState<Period>();
  const [mode, setMode] = useState("WALKING");
  const [report, setReport] = useState<Summary>();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const current = period ?? {
    from: new Date(Math.max(Date.parse(minimumDay), Date.parse(day) - 6 * dayMs)).toISOString().slice(0, 10),
    to: day,
  };
  const valid = current.from >= minimumDay && current.to <= maximumDay && current.from <= current.to &&
    Date.parse(current.to) - Date.parse(current.from) <= 30 * dayMs;
  useEffect(() => {
    if (!query) return;
    const request = new AbortController();
    setBusy(true);
    setFailed(false);
    setReport(undefined);
    ownerApi.GET("/api/v1/location-history/travel-summary", { params: { query }, signal: request.signal })
      .then(requireData)
      .then((response) => { if (!request.signal.aborted) setReport(response); })
      .catch(() => { if (!request.signal.aborted) setFailed(true); })
      .finally(() => { if (!request.signal.aborted) setBusy(false); });
    return () => request.abort();
  }, [query, revision]);

  function average(group: Group) {
    const days = Number(group.classifiedDays);
    if (!days) return labels.locationTravelSummaryNoComparison;
    const totals = group.durationByModeMs ?? {};
    const total = mode ? Number(totals[mode] ?? 0) : Object.values(totals).reduce<number>((sum, value) => sum + Number(value), 0);
    const format = days === 1 ? labels.locationTravelSummaryAverageSingle : labels.locationTravelSummaryAverage;
    return format.replace("{duration}", locationElapsed(total / days)).replace("{count}", String(days));
  }

  return (
    <>
      <form className="location-search-fields" aria-label={labels.locationTravelSummary} onSubmit={(event) => {
        event.preventDefault();
        if (valid) { setPeriod(current); setQuery({ ...current }); }
      }}>
        <label>{labels.locationSearchFrom}
          <input type="date" min={minimumDay} max={maximumDay} required value={current.from}
            onChange={(event) => setPeriod({ ...current, from: event.target.value })} />
        </label>
        <label>{labels.locationSearchTo}
          <input type="date" min={minimumDay} max={maximumDay} required value={current.to}
            onChange={(event) => setPeriod({ ...current, to: event.target.value })} />
        </label>
        <label>{labels.locationTripSearchMode}
          <select value={mode} onChange={(event) => setMode(event.target.value)}>
            <option value="">{labels.locationTripSearchAllModes}</option>
            {modes.map(([value, name]) => <option key={value} value={value}>{name}</option>)}
          </select>
        </label>
        <button disabled={!valid || busy}>{labels.locationPlaceSummaryShow}</button>
      </form>
      {!valid && <p role="status">{labels.locationPlaceSummaryDates}</p>}
      {busy && <p role="status">{labels.locationSearchLoading}</p>}
      {failed && <p role="status">{labels.locationPlaceSummaryFailed}</p>}
      {report && current.from === query?.from && current.to === query.to && (
        <section className="location-hours" aria-label={labels.locationTravelSummary}>
          <p>{labels.locationTravelSummaryInfo} · {report.zone}</p>
          {mode !== "UNKNOWN" && <>
            <p>{labels.locationTravelSummaryComparison}</p>
            <dl>
              <dt>{labels.locationTravelSummaryWeekdays}</dt><dd>{average(report.weekdays)}</dd>
              <dt>{labels.locationTravelSummaryWeekend}</dt><dd>{average(report.weekend)}</dd>
            </dl>
          </>}
          <div className="location-place-table">
            <table className="analysis-table">
              <thead><tr>
                <th scope="col">{labels.locationPlaceSummaryDate}</th>
                <th scope="col">{labels.locationTravelSummaryDuration}</th>
                {mode !== "UNKNOWN" && <th scope="col">{labels.locationTravelSummaryUnclassified}</th>}
                <th scope="col">{labels.locationPlaceSummaryEvidence}</th>
              </tr></thead>
              <tbody>{report.days.map((row) => {
                const entries = Object.values(row.modes ?? {});
                const selected = mode ? [row.modes?.[mode]].filter((entry) => entry != null) : entries;
                const duration = selected.reduce((sum, entry) => sum + Number(entry.durationMs), 0);
                const estimated = selected.reduce((sum, entry) => sum + Number(entry.phoneEstimateMs), 0);
                const unknown = Number(row.modes?.UNKNOWN?.durationMs ?? 0);
                const evidence = [
                  !row.hasLocationData ? labels.locationCalendarEmpty : !entries.length && labels.locationTravelSummaryNoTrip,
                  row.erased && labels.locationCalendarErased,
                  row.truncated && labels.locationPlaceSummaryTruncated,
                  estimated > 0 && labels.locationTravelSummaryEstimated.replace("{duration}", locationElapsed(estimated)),
                ].filter(Boolean).join(" · ");
                const caption = dateLabel.format(Date.parse(row.day));
                const known = entries.length && !(mode && mode !== "UNKNOWN" && !duration && unknown);
                return (
                  <tr key={row.day}>
                    <th scope="row">{row.hasLocationData || row.erased
                      ? <button className="subtle" type="button" onClick={() => openDay(row.day)}>{caption}</button>
                      : caption}</th>
                    <td>{known ? locationElapsed(duration) : "—"}</td>
                    {mode !== "UNKNOWN" && <td>{unknown ? locationElapsed(unknown) : "—"}</td>}
                    <td>{evidence || "—"}</td>
                  </tr>
                );
              })}</tbody>
            </table>
          </div>
        </section>
      )}
    </>
  );
}
