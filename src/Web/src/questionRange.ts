import { dayShift } from "./data";
import { previousPeriods } from "./PeriodComparison";
import labels from "./locales/nl.json";

type Range = { from: string; to: string };
const syntax = labels.questionDateSyntax;
const validDate = (s: string) => {
  const date = new Date(s + "T00:00:00Z");
  return (
    Number.isFinite(date.valueOf()) && date.toISOString().slice(0, 10) === s
  );
};

export function questionRange(
  query: string,
  anchor: string,
  defaultDays: number,
  maxDays = 366,
) {
  const ranges: Range[] = [];
  let invalid = false;
  let search = query;
  function extract(
    pattern: string,
    resolve: (match: RegExpMatchArray) => Range | undefined,
  ) {
    const expression = new RegExp(pattern, "giu");
    for (const match of search.matchAll(expression)) {
      const range = resolve(match);
      if (range) ranges.push(range);
      else invalid = true;
    }
    search = search.replace(expression, " ");
  }
  extract(syntax.interval, (m) => ({ from: m[1], to: m[2] }));
  extract(syntax.since, (m) => ({ from: m[1], to: anchor }));
  const monthNames = syntax.months.join("|");
  extract(`\\b(${monthNames})\\s+(\\d{4})\\b`, (m) => {
    const month = syntax.months.indexOf(m[1].toLowerCase()) + 1;
    const year = Number(m[2]);
    if (!month || year < 1990 || year > 9998) return undefined;
    return {
      from: new Date(Date.UTC(year, month - 1, 1)).toISOString().slice(0, 10),
      to: new Date(Date.UTC(year, month, 0)).toISOString().slice(0, 10),
    };
  });
  const amounts = syntax.numbers.join("|");
  extract(
    `\\b(?:${syntax.rolling})\\s+(?:(\\d+|${amounts})\\s+)?(${syntax.dayUnit}|${syntax.weekUnit})\\b`,
    (m) => {
      const amount = m[1]?.toLowerCase();
      const count =
        amount == null
          ? 1
          : /^\d+$/.test(amount)
            ? Number(amount)
            : syntax.numbers.indexOf(amount) + 1;
      const n =
        count *
        (new RegExp(`^(?:${syntax.weekUnit})$`, "iu").test(m[2]) ? 7 : 1);
      const availableDays = 1 + (Date.parse(anchor) - Date.UTC(1990, 0, 1)) / 86400000;
      return n >= 1 && n <= Math.min(maxDays, availableDays)
        ? { from: dayShift(anchor, 1 - n), to: anchor }
        : undefined;
    },
  );
  for (const preset of ["week", "month", "year"] as const) {
    extract(syntax.previous[preset], () => previousPeriods(anchor, preset));
    extract(syntax.current[preset], () => ({
      from: dayShift(previousPeriods(anchor, preset).to, 1),
      to: anchor,
    }));
  }
  extract(syntax.yesterday, () => {
    const day = dayShift(anchor, -1);
    return { from: day, to: day };
  });
  extract(syntax.today, () => ({ from: anchor, to: anchor }));
  extract(syntax.date, (m) => ({ from: m[1], to: m[1] }));
  const { from, to } = ranges[0] ?? {
    from: dayShift(anchor, 1 - defaultDays),
    to: anchor,
  };
  const days = 1 + (Date.parse(to) - Date.parse(from)) / 86400000;
  return {
    from,
    to,
    days,
    search,
    explicit: ranges.length > 0,
    valid:
      !invalid &&
      ranges.length <= 1 &&
      !new RegExp(
        `(?:${syntax.unresolved})|\\b(?:${monthNames})\\b`,
        "iu",
      ).test(search) &&
      validDate(from) &&
      validDate(to) &&
      from >= "1990-01-01" &&
      to < "9999-12-31" &&
      days >= 1 &&
      days <= maxDays,
  };
}
