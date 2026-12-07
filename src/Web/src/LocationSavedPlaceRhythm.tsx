import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Summary = components["schemas"]["SavedPlaceSummaryReport"];
type Pattern = components["schemas"]["SavedPlaceClockPattern"];
type Transition = components["schemas"]["SavedPlaceTransition"];
type OpenVisit = (match: { id: string; day: string }) => void;
const weekdays = new Intl.DateTimeFormat("nl-NL", { weekday: "long", timeZone: "UTC" });
const days = new Intl.DateTimeFormat("nl-NL", { dateStyle: "medium", timeZone: "UTC" });

function localMinute(value: string | number) {
  const minute = Number(value);
  return String(Math.floor(minute / 60)).padStart(2, "0") + ":" + String(minute % 60).padStart(2, "0");
}

function Times({ pattern }: { pattern: Pattern }) {
  if (!Number(pattern.days)) return <>{labels.locationRhythmNoTime}</>;
  const coverage = labels.locationRhythmCoverage.replace("{days}", String(pattern.days))
    .replace("{estimated}", String(pattern.estimatedDays));
  if (pattern.medianMinute == null || pattern.firstMinute == null || pattern.lastMinute == null) {
    return <><span>{pattern.dispersed ? labels.locationRhythmDispersed : labels.locationRhythmSparse}</span><br /><small>{coverage}</small></>;
  }
  const median = localMinute(pattern.medianMinute);
  const range = pattern.firstMinute === pattern.lastMinute ? "" : ` · ${localMinute(pattern.firstMinute)}–${localMinute(pattern.lastMinute)}`;
  return <><strong>{median}</strong>{range}<br /><small>{coverage}</small></>;
}

export function LocationSavedPlaceRhythm({ report, open }: { report: Summary; open: OpenVisit }) {
  const clock = new Intl.DateTimeFormat("nl-NL", {
    timeZone: report.zone, hour: "2-digit", minute: "2-digit", timeZoneName: "shortOffset",
  });
  function transition(value: Transition | null | undefined) {
    if (!value) return "—";
    const first = clock.format(Number(value.fromMs));
    const last = clock.format(Number(value.toMs));
    const time = first === last ? first : first + " – " + last;
    return <button type="button" className="subtle" onClick={() => open({ id: value.visitId, day: value.visitDay })}>
      {value.estimated ? labels.locationRhythmEstimate.replace("{time}", time) : time}
    </button>;
  }
  return (
    <>
      <p>{labels.locationRhythmMethod} · {report.zone}</p>
      <div className="location-place-table">
        <table className="analysis-table">
          <caption>{labels.locationRhythmWeekdays}</caption>
          <thead><tr>
            <th scope="col">{labels.locationPlaceSummaryDate}</th>
            <th scope="col">{labels.locationRhythmFirstDeparture}</th>
            <th scope="col">{labels.locationRhythmLastArrival}</th>
          </tr></thead>
          <tbody>{report.weekdays.map((group) => (
            <tr key={group.isoDay}>
              <th scope="row">{weekdays.format(Date.UTC(2024, 0, Number(group.isoDay)))}</th>
              <td><Times pattern={group.departure} /></td>
              <td><Times pattern={group.arrival} /></td>
            </tr>
          ))}</tbody>
        </table>
      </div>
      <div className="location-place-table">
        <table className="analysis-table">
          <caption>{labels.locationRhythmDaily}</caption>
          <thead><tr>
            <th scope="col">{labels.locationPlaceSummaryDate}</th>
            <th scope="col">{labels.locationRhythmFirstDeparture}</th>
            <th scope="col">{labels.locationRhythmLastArrival}</th>
            <th scope="col">{labels.locationPlaceSummaryEvidence}</th>
          </tr></thead>
          <tbody>{report.days.map((row) => {
            const evidence = [
              row.erased && labels.locationCalendarErased,
              row.truncated && labels.locationPlaceSummaryTruncated,
              !row.hasLocationData && !row.firstDeparture && !row.lastArrival && labels.locationCalendarEmpty,
            ].filter(Boolean).join(" · ");
            return <tr key={row.day}>
              <th scope="row">{days.format(Date.parse(row.day))}</th>
              <td>{transition(row.firstDeparture)}</td>
              <td>{transition(row.lastArrival)}</td>
              <td>{evidence || "—"}</td>
            </tr>;
          })}</tbody>
        </table>
      </div>
    </>
  );
}
