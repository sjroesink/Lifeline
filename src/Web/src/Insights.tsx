import labels from "./locales/nl.json";
import { JournalQuestions } from "./JournalQuestions";
import { useEffect, useState } from "react";
import { Night, api, dayShift, duration, localDate } from "./data";
type Comparison = {
  groups: { exposure: string; count: number; median: number }[];
  differenceMinutes: number | null;
};
type Experiment = {
  id: string;
  name: string;
  baseline_start: string;
  change_start: string;
  end_day: string;
  baseline_n: number;
  change_n: number;
  baseline_minutes: number | null;
  change_minutes: number | null;
};
export function Insights({
  onDay,
  day,
}: {
  onDay: (d: string) => void;
  day: string;
}) {
  const [days, setDays] = useState(7),
    [rows, setRows] = useState<Night[]>([]),
    [comparison, setCompare] = useState<Comparison | null>(null),
    [error, setError] = useState(""),
    [experiments, setExperiments] = useState<Experiment[]>([]);
  const [name, setName] = useState(""),
    [first, setFirst] = useState(localDate()),
    [change, setChange] = useState(dayShift(localDate(), 7)),
    [end, setEnd] = useState(dayShift(localDate(), 13));
  useEffect(() => {
    let active = true;
    setError("");
    setRows([]);
    setCompare(null);
    const q = "?end=" + day + "&days=" + days;
    Promise.all([
      api<Night[]>("/trends" + q),
      api<Comparison>("/analyses/compare" + q),
      api<Experiment[]>("/experiments"),
    ])
      .then(([r, c, x]) => {
        if (active) {
          setRows(r);
          setCompare(c);
          setExperiments(x);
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
                  onClick={() => onDay(r.day)}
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
      </section>
      <section className="panel">
        <h2>{labels.personalExperiments}</h2>
        {experiments.map((x) => (
          <article key={x.id}>
            <b>{x.name}</b>
            <p>
              {x.baseline_start} – {x.end_day} {labels.phaseAverages}{" "}
              {duration(
                x.baseline_minutes == null ? null : x.baseline_minutes * 60,
              )}{" "}
              /{" "}
              {duration(
                x.change_minutes == null ? null : x.change_minutes * 60,
              )}{" "}
              ({x.baseline_n} / {x.change_n} {labels.nightsSuffix}
            </p>
          </article>
        ))}
        <details>
          <summary>{labels.planSleepExperiment}</summary>
          <form
            onSubmit={async (e) => {
              e.preventDefault();
              try {
                await api("/experiments", "POST", {
                  name,
                  baselineStart: first,
                  changeStart: change,
                  endDay: end,
                });
                setExperiments(await api("/experiments"));
                setName("");
              } catch (err) {
                setError((err as Error).message);
              }
            }}
          >
            <label>
              {labels.hypothesis}
              <input
                required
                value={name}
                onChange={(e) => setName(e.target.value)}
              />
            </label>
            <label>
              {labels.baselineStart}
              <input
                required
                type="date"
                value={first}
                onChange={(e) => setFirst(e.target.value)}
              />
            </label>
            <div className="pair">
              <label>
                {labels.interventionStart}
                <input
                  required
                  type="date"
                  min={dayShift(first || day, 1)}
                  value={change}
                  onChange={(e) => setChange(e.target.value)}
                />
              </label>
              <label>
                {labels.through}
                <input
                  required
                  type="date"
                  min={change}
                  value={end}
                  onChange={(e) => setEnd(e.target.value)}
                />
              </label>
            </div>
            <button className="primary">{labels.saveExperiment}</button>
          </form>
        </details>
      </section>
      <JournalQuestions key={day + days} day={day} days={days} />
    </>
  );
}
