import labels from "./locales/nl.json";
import { ExperimentPanel } from "./ExperimentPanel";
import { CaffeineNights } from "./CaffeineNights";
import { PeriodComparison } from "./PeriodComparison";
import { RecoveryYearPanel } from "./RecoveryYearPanel";
import { JournalQuestions } from "./JournalQuestions";
import { ScreenSleep } from "./ScreenTime";
import { SeriesPatterns } from "./SeriesPatterns";
import { SeriesCalendar } from "./SeriesCalendar";
import { WorkoutOverview } from "./WorkoutOverview";
import { useEffect, useState } from "react";
import { Night, api, duration, type EntryType } from "./data";
type Comparison = {
  groups: { exposure: string; count: number; median: number }[];
  differenceMinutes: number | null;
};
export function Insights({
  types,
  onDay,
  day,
  zone,
}: {
  types: EntryType[];
  onDay: (d: string, night?: boolean) => void;
  day: string;
  zone: string;
}) {
  const [days, setDays] = useState(7),
    [rows, setRows] = useState<Night[]>([]),
    [comparison, setCompare] = useState<Comparison | null>(null),
    [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    setError("");
    setRows([]);
    setCompare(null);
    const q = "?end=" + day + "&days=" + days;
    Promise.all([
      api<Night[]>("/trends" + q),
      api<Comparison>("/analyses/compare" + q),
    ])
      .then(([r, c]) => {
        if (active) {
          setRows(r);
          setCompare(c);
        }
      })
      .catch((e) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [days, day]);
  const measured = rows.filter((r) => r.seconds != null);
  return (
    <>
      <header className="page-heading">
        <h1>{labels.insights}</h1>
        <div className="segments">
          {[7, 30, 365].map((n) => (
            <button
              key={n}
              aria-pressed={days === n}
              onClick={() => setDays(n)}
            >
              {n === 365 ? labels.year : n + (" " + labels.days)}
            </button>
          ))}
        </div>
      </header>
      {error && (
        <p role="alert" className="notice">
          {error}
        </p>
      )}
      <section className="panel">
        <div className="section-head">
          <h2>{labels.sleepDuration}</h2>
          <span>
            {measured.length} / {days} {labels.nights}
          </span>
        </div>
        {measured.length ? (
          <>
            <div className="chart" aria-label={labels.sleepPerNight}>
              {rows.map((r) => (
                <button
                  key={r.day}
                  aria-label={r.day + " · " + duration(r.seconds)}
                  title={r.day + " · " + duration(r.seconds)}
                  onClick={() => onDay(r.day, true)}
                  style={{
                    height:
                      r.seconds == null
                        ? "3px"
                        : Math.max(3, Math.min(100, r.seconds / 432)) + "%",
                    opacity: r.seconds == null ? 0.25 : 1,
                  }}
                />
              ))}
            </div>
            <div className="section-head">
              <small>{rows[0].day}</small>
              <small>{day}</small>
            </div>
            <p>
              {labels.rollingWeek} {duration(rows.at(-1)?.movingSeconds)}
            </p>
          </>
        ) : (
          <p className="empty">{labels.noSleepDuration}</p>
        )}
      </section>
      <section className="panel">
        <h2>{labels.caffeineAfterTwo}</h2>
        <p className="muted">{labels.followingNightDescription}</p>
        <div className="stats">
          {[
            ["late", labels.lateCaffeine],
            ["without", labels.withoutLateCaffeine],
            ["unknown", labels.unknown],
          ].map(([key, title]) => {
            const g = comparison?.groups.find((x) => x.exposure === key);
            return (
              <div key={key}>
                <small>{title}</small>
                <strong>{g?.count ?? 0}</strong>
                <small>{labels.nights}</small>
              </div>
            );
          })}
        </div>
        <p>
          {comparison?.differenceMinutes != null
            ? labels.differenceInMedian +
              " " +
              Math.round(comparison.differenceMinutes) +
              (" " + labels.minutes)
            : labels.needFiveNights}
        </p>
        {comparison && <CaffeineNights key={day + days} end={day} days={days} cutoff="14:00" outcome="duration" onDay={onDay} />}
      </section>
      <WorkoutOverview key={"workouts-" + day} day={day} />
      <PeriodComparison key={day} day={day} types={types} />
      <SeriesPatterns key={"patterns-" + day} day={day} />
      <SeriesCalendar key={"series-calendar-" + day} day={day} />
      <RecoveryYearPanel key={"calendar-" + day} day={day} zone={zone} />
      <ScreenSleep key={"screen-" + day + "-" + days} day={day} days={days} zone={zone} />
      <ExperimentPanel types={types} />
      <JournalQuestions key={day + days} types={types} day={day} days={days} zone={zone} onDay={onDay} />
    </>
  );
}
