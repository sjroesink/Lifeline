import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type MonthReport = components["schemas"]["LocationCalendarMonth"];
type DayReport = components["schemas"]["LocationCalendarDay"];

const firstMonth = "1970-01";
const lastMonth = "9998-12";
const monthFormat = new Intl.DateTimeFormat("nl-NL", {
  month: "long",
  year: "numeric",
  timeZone: "UTC",
});
const dayFormat = new Intl.DateTimeFormat("nl-NL", {
  dateStyle: "long",
  timeZone: "UTC",
});
const weekdayFormat = new Intl.DateTimeFormat("nl-NL", {
  weekday: "short",
  timeZone: "UTC",
});
const weekdays = Array.from({ length: 7 }, (_, index) =>
  weekdayFormat.format(new Date(Date.UTC(2020, 6, 6 + index))),
);
const sources = [
  { field: "google", name: labels.locationGoogle },
  { field: "phone", name: labels.locationCalendarPhone },
  { field: "manual", name: labels.locationManualLocation },
  { field: "erased", name: labels.locationCalendarErased },
] as const;

function monthOf(day: string) {
  const month = day.slice(0, 7);
  return month < firstMonth
    ? firstMonth
    : month > lastMonth
      ? lastMonth
      : month;
}

function monthShift(month: string, delta: number) {
  const [year, value] = month.split("-").map(Number);
  return new Date(Date.UTC(year, value - 1 + delta, 1))
    .toISOString()
    .slice(0, 7);
}

export function LocationCalendar({
  day,
  chooseDay,
  revision,
}: {
  day: string;
  chooseDay: (day: string) => void;
  revision: number;
}) {
  const [open, setOpen] = useState(false);
  const [month, setMonth] = useState(() => monthOf(day));
  const [report, setReport] = useState<MonthReport>();
  const [failed, setFailed] = useState(false);
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    if (!open) return;
    const request = new AbortController();
    ownerApi
      .GET("/api/v1/location-history/month", {
        params: { query: { month: `${month}-01` } },
        signal: request.signal,
      })
      .then((response) => {
        if (!request.signal.aborted) setReport(requireData(response));
      })
      .catch(() => {
        if (!request.signal.aborted) setFailed(true);
      });
    return () => request.abort();
  }, [open, month, retry, revision]);

  function showMonth(value: string) {
    if (
      !/^\d{4}-(0[1-9]|1[0-2])$/.test(value) ||
      value < firstMonth ||
      value > lastMonth
    )
      return;
    if (value !== month) {
      setFailed(false);
      setReport(undefined);
      setMonth(value);
    }
  }

  const first = new Date(`${month}-01T00:00:00Z`);
  const monthName = monthFormat.format(first);
  const leading = (first.getUTCDay() + 6) % 7;
  const [year, number] = month.split("-").map(Number);
  const days = new Date(Date.UTC(year, number, 0)).getUTCDate();
  const dayReports = new Map<number, DayReport>(
    report?.month === `${month}-01`
      ? report.days?.map((row) => [Number(row.day), row])
      : [],
  );

  return (
    <div className="location-calendar">
      <button
        type="button"
        aria-expanded={open}
        onClick={() => {
          if (!open) {
            setMonth(monthOf(day));
            setReport(undefined);
            setFailed(false);
          }
          setOpen(!open);
        }}
      >
        {labels.locationCalendar}
      </button>
      {open && (
        <section aria-label={labels.locationCalendar}>
          <div className="location-calendar-navigation">
            <button
              type="button"
              aria-label={labels.locationCalendarPrevious}
              disabled={month === firstMonth}
              onClick={() => showMonth(monthShift(month, -1))}
            >
              ←
            </button>
            <label>
              <span className="visually-hidden">
                {labels.locationCalendarMonth}
              </span>
              <input
                type="month"
                value={month}
                min={firstMonth}
                max={lastMonth}
                onChange={(event) => showMonth(event.target.value)}
              />
            </label>
            <button
              type="button"
              aria-label={labels.locationCalendarNext}
              disabled={month === lastMonth}
              onClick={() => showMonth(monthShift(month, 1))}
            >
              →
            </button>
          </div>
          <div
            className="location-calendar-days"
            role="group"
            aria-label={monthName}
          >
            {weekdays.map((weekday) => (
              <span key={weekday} aria-hidden="true">
                {weekday}
              </span>
            ))}
            {Array.from({ length: leading }, (_, index) => (
              <span key={`padding-${index}`} aria-hidden="true" />
            ))}
            {Array.from({ length: days }, (_, offset) => {
              const date = `${month}-${String(offset + 1).padStart(2, "0")}`;
              const entry = dayReports.get(offset + 1);
              const marks = sources.filter(({ field }) => entry?.[field]);
              const summary = marks.length
                ? marks.map(({ name }) => name).join(", ")
                : entry
                  ? labels.locationCalendarEmpty
                  : "";
              const name = dayFormat.format(new Date(`${date}T00:00:00Z`));
              return (
                <button
                  key={date}
                  type="button"
                  aria-pressed={day === date}
                  aria-label={summary ? `${name}, ${summary}` : name}
                  onClick={() => {
                    chooseDay(date);
                    setOpen(false);
                  }}
                >
                  {offset + 1}
                  <span
                    className="location-calendar-markers"
                    aria-hidden="true"
                  >
                    {marks.map(({ field }) => (
                      <i key={field} className={field} />
                    ))}
                  </span>
                </button>
              );
            })}
          </div>
          <ul className="location-calendar-legend">
            {sources.map(({ field, name }) => (
              <li key={field}>
                <i className={field} aria-hidden="true" /> {name}
              </li>
            ))}
          </ul>
          {!dayReports.size && !failed && (
            <p role="status">{labels.locationCalendarLoading}</p>
          )}
          {failed && (
            <p role="status">
              {labels.locationCalendarFailed}{" "}
              <button
                type="button"
                onClick={() => {
                  setFailed(false);
                  setRetry((value) => value + 1);
                }}
              >
                {labels.locationCalendarRetry}
              </button>
            </p>
          )}
        </section>
      )}
    </div>
  );
}
