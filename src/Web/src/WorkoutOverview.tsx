import { useEffect, useRef, useState, type FormEvent } from "react";
import { dayShift, duration, ownerApi, requireData } from "./data";
import labels from "./locales/nl.json";
import type { components } from "./owner-api";
import { ShareReport } from "./ReportApproval";

type Report = components["schemas"]["WorkoutReport"];
type Sport = keyof typeof labels.workoutSports;
const number = new Intl.NumberFormat("nl-NL", { maximumFractionDigits: 2 });
const displayDistance = (meters?: number | null) =>
  meters == null ? "—" : number.format(meters / 1000) + " km";
const displaySport = (sport: string | undefined) =>
  labels.workoutSports[sport as Sport] ?? labels.unknown;

export function WorkoutOverview({ day }: { day: string }) {
  const [sport, setSport] = useState<Sport>("running");
  const [from, setFrom] = useState(() => dayShift(day, -55));
  const [to, setTo] = useState(day);
  const [report, setReport] = useState<Report>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(false);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);

  const span = (Date.parse(to) - Date.parse(from)) / 86400000 + 1;
  const valid = span >= 1 && span <= 366 && from >= "0001-01-03" && to <= "9999-12-29";
  function reset() {
    setReport(undefined);
    setError(false);
  }
  async function load(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!valid || busy) return;
    reset();
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    try {
      const next = requireData(await ownerApi.GET("/api/v1/analyses/workouts", {
        params: { query: { from, to, sport } },
        signal: controller.signal,
      }));
      if (!controller.signal.aborted) setReport(next);
    } catch {
      if (!controller.signal.aborted) setError(true);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  return <section className="panel" aria-labelledby="workouts-heading">
    <h2 id="workouts-heading">{labels.workoutOverview}</h2>
    <form onSubmit={load}>
      <fieldset disabled={busy}>
        <legend>{labels.workoutSelection}</legend>
        <button type="button" onClick={() => { reset(); setFrom(dayShift(day, -55)); setTo(day); }}>
          {labels.workoutEightWeeks}
        </button>
        <label>{labels.workoutSport}
          <select value={sport} onChange={event => { reset(); setSport(event.target.value as Sport); }}>
            {Object.entries(labels.workoutSports).map(([key, title]) =>
              <option key={key} value={key}>{title}</option>)}
          </select>
        </label>
        <label>{labels.periodStart}
          <input type="date" value={from} required onChange={event => { reset(); setFrom(event.target.value); }} />
        </label>
        <label>{labels.periodEnd}
          <input type="date" value={to} required onChange={event => { reset(); setTo(event.target.value); }} />
        </label>
        <button type="submit" disabled={!valid}>{labels.workoutLoad}</button>
      </fieldset>
    </form>
    {busy && <p role="status">{labels.calculating}</p>}
    {error && <p role="alert">{labels.workoutLoadError}</p>}
    {report && <WorkoutResult report={report} days={span} />}
  </section>;
}

function WorkoutResult({ report, days }: { report: Report; days: number }) {
  const sessions = report.sessions;
  const totals = report.totals;
  const coverage = labels.workoutCoverage.replace("{checked}", String(report.verifiedDays)).replace("{days}", String(days));
  return <>
    <p>{coverage} · {report.zone}</p>
    {report.unknownSport > 0 && <p>{labels.workoutUnknownSport.replace("{count}", String(report.unknownSport))}</p>}
    {report.conflicts > 0 && <p>{labels.workoutConflicts.replace("{count}", String(report.conflicts))}</p>}
    {sessions.length === 0 ? <p>{labels.workoutEmpty}</p> : <>
      <div className="stats">
        <div><small>{labels.workoutSessions}</small><strong>{totals.count}</strong></div>
        <div><small>{labels.workoutRecordedDistance}</small><strong>{displayDistance(totals.distanceMeters)}</strong></div>
        <div><small>{labels.workoutLongest}</small><strong>{displayDistance(totals.longestMeters)}</strong></div>
      </div>
      {(totals.withDistance < sessions.length || totals.withDuration < sessions.length) &&
        <p>{labels.workoutMissingValues}</p>}
      <details>
        <summary>{labels.workoutWeeks}</summary>
        <div className="matrix-scroll">
          <table className="analysis-table">
            <thead><tr>
              <th scope="col">{labels.workoutWeek}</th><th scope="col">{labels.workoutSessions}</th>
              <th scope="col">{labels.workoutRecordedDistance}</th><th scope="col">{labels.workoutCoveredDays}</th>
            </tr></thead>
            <tbody>{report.weeks.map(week => <tr key={week.from}>
              <td>{week.from} – {week.to}</td><td>{week.totals.count}</td>
              <td>{displayDistance(week.totals.distanceMeters)}</td><td>{week.verifiedDays}</td>
            </tr>)}</tbody>
          </table>
        </div>
      </details>
      <div className="matrix-scroll">
        <table className="analysis-table" aria-label={labels.workoutSessions}>
          <thead><tr>
            <th scope="col">{labels.workoutDate}</th><th scope="col">{labels.workoutSport}</th>
            <th scope="col">{labels.workoutDistance}</th><th scope="col">{labels.workoutDuration}</th>
          </tr></thead>
          <tbody>{sessions.map((row, index) => <tr key={index}>
            <td>{row.day}</td><td>{displaySport(row.sport)}</td>
            <td>{displayDistance(row.distanceMeters)}</td><td>{duration(row.durationSeconds)}</td>
          </tr>)}</tbody>
        </table>
      </div>
      <a download href={"/api/v1/analyses/workouts.csv?" + new URLSearchParams({
        from: report.from, to: report.to, sport: report.sport,
      })}>{labels.workoutCsv}</a>
      <ShareReport title={labels.workoutShare} preview={{ tool: "get_workouts", selection: "workouts", result: report }}>
        <p>{labels.workoutShareDetails}</p>
      </ShareReport>
    </>}
  </>;
}
