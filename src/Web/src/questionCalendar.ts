import { questionRange } from "./questionRange";
import labels from "./locales/nl.json";

export const calendarMaximumDays = 3660;
const groups = ["week", "month", "year"] as const;
export type CalendarGroup = (typeof groups)[number];
const syntax = labels.seriesCalendarQuestion;

export function questionCalendar(query: string, anchor: string) {
  const mentioned = groups.filter(group => new RegExp(syntax[group], "iu").test(query));
  if (!mentioned.length) return undefined;
  const groupBy = mentioned[0];
  const metricQuery = query.replace(new RegExp(syntax[groupBy], "giu"), " ");
  const days = Math.min(1 + (Date.parse(anchor) - Date.parse("1990-01-01")) / 86400000,
    { week: 84, month: 365, year: 1826 }[groupBy]);
  const normalized = metricQuery
    .replace(new RegExp(syntax.sinceYear, "giu"), "$1 $2-01-01")
    .replace(new RegExp(syntax.inYear, "giu"), (_, year: string) => {
      const end = anchor.slice(0, 4) === year ? anchor : year + "-12-31";
      return syntax.interval.replace("{from}", year + "-01-01").replace("{to}", end);
    });
  const range = questionRange(normalized, anchor, days, calendarMaximumDays);
  return { ...range, groupBy, valid: mentioned.length === 1 && range.valid };
}
