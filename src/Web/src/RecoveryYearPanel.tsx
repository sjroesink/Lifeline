import { useEffect, useState } from "react";
import { localDate, ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Report = components["schemas"]["RecoveryYear"];
type Coverage = Report["total"];
const metrics = {
  sleep: labels.sleepDuration,
  score: labels.sleepScore,
  hrv: labels.nightHrv,
  rest: labels.restingHeartRate,
};
const monthFormat = new Intl.DateTimeFormat("nl-NL", {
  month: "long",
  timeZone: "UTC",
});
const numberFormat = new Intl.NumberFormat("nl-NL", {
  maximumFractionDigits: 1,
});

function CalendarTable({ report }: { report: Report }) {
  const unit = report.unit === "score" ? labels.scoreUnit : report.unit;
  function cells(coverage: Coverage) {
    if (!coverage.elapsed) return <td colSpan={2}>{labels.upcomingMonth}</td>;
    return (
      <>
        <td>
          {coverage.median == null
            ? "—"
            : numberFormat.format(Number(coverage.median)) + " " + unit}
        </td>
        <td>
          {coverage.available} / {coverage.elapsed}
          <meter
            className="calendar-coverage"
            aria-hidden="true"
            min={0}
            max={coverage.elapsed}
            value={coverage.available}
          />
          {coverage.overlapping > 0 && (
            <small>
              {coverage.overlapping} {labels.daysWithSourceOverlap}
            </small>
          )}
          {coverage.missing > 0 && (
            <small>
              {coverage.missing} {labels.daysWithoutReading}
            </small>
          )}
        </td>
      </>
    );
  }
  return (
    <>
      <table className="analysis-table period-table">
        <caption>
          {labels.calendarThrough.replace("{date}", report.through)}
        </caption>
        <thead>
          <tr>
            <th scope="col">{labels.calendarMonth}</th>
            <th scope="col">{labels.calendarMedian}</th>
            <th scope="col">{labels.calendarCoverage}</th>
          </tr>
        </thead>
        <tbody>
          {report.months.map(({ month, coverage }) => (
            <tr key={month}>
              <th scope="row">
                {monthFormat.format(
                  new Date(Date.UTC(report.year, month - 1, 1)),
                )}
              </th>
              {cells(coverage)}
            </tr>
          ))}
        </tbody>
        <tfoot>
          <tr>
            <th scope="row">{report.year}</th>
            {cells(report.total)}
          </tr>
        </tfoot>
      </table>
      <p>
        {labels.calendarMethod.replace("{count}", String(report.minimumDays))}
      </p>
    </>
  );
}

export function RecoveryYearPanel({
  day,
  zone,
}: {
  day: string;
  zone: string;
}) {
  const currentYear = Number(localDate(new Date(), zone).slice(0, 4));
  const [year, setYear] = useState(
    Math.min(currentYear, Math.max(1990, Number(day.slice(0, 4)))),
  );
  const [metric, setMetric] = useState<keyof typeof metrics>("sleep");
  const [source, setSource] = useState("");
  const [open, setOpen] = useState(false);
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState("");
  useEffect(() => {
    if (!open) return;
    const controller = new AbortController();
    setError("");
    ownerApi
      .GET("/api/v1/analyses/recovery-year", {
        params: { query: { year, metric, source: source || undefined } },
        signal: controller.signal,
      })
      .then(requireData)
      .then((data) => {
        if (!controller.signal.aborted) setReport(data);
      })
      .catch((e) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [open, year, metric, source]);
  const samePeriod =
    report?.year === year && report.metric === metric ? report : undefined;
  const selected =
    samePeriod && (samePeriod.source ?? "") === source ? samePeriod : undefined;
  return (
    <section className="panel">
      <h2>{labels.recoveryYear}</h2>
      <details onToggle={(event) => setOpen(event.currentTarget.open)}>
        <summary>{labels.viewMonthlyRecovery}</summary>
        <div className="pair">
          <label>
            {labels.year}
            <select
              value={year}
              onChange={(event) => {
                setYear(Number(event.target.value));
                setSource("");
              }}
            >
              {Array.from({ length: currentYear - 1989 }, (_, i) => (
                <option key={i}>{currentYear - i}</option>
              ))}
            </select>
          </label>
          <label>
            {labels.metric}
            <select
              value={metric}
              onChange={(event) => {
                setMetric(event.target.value as keyof typeof metrics);
                setSource("");
              }}
            >
              {Object.entries(metrics).map(([key, title]) => (
                <option value={key} key={key}>
                  {title}
                </option>
              ))}
            </select>
          </label>
        </div>
        {samePeriod && (
          <label>
            {labels.source}
            <select
              value={source}
              onChange={(event) => setSource(event.target.value)}
            >
              <option value="">{labels.uniqueDailyReadings}</option>
              {samePeriod.sources.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.label}
                </option>
              ))}
            </select>
          </label>
        )}
        {error ? (
          <p role="alert">{error}</p>
        ) : selected ? (
          <CalendarTable report={selected} />
        ) : (
          <p role="status">{labels.calculating}</p>
        )}
      </details>
    </section>
  );
}
