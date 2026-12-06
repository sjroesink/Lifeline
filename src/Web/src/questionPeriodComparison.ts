import { dayShift } from "./data";
import { previousPeriods, type PeriodDates } from "./PeriodComparison";
import { questionClock } from "./questionClock";
import { questionRange } from "./questionRange";
import labels from "./locales/nl.json";

type Comparison = { status: "ready"; dates: PeriodDates; search: string }
  | { status: "dates" | "filters" };

export function questionPeriodComparison(query: string, anchor: string, defaultDays: number): Comparison | undefined {
  const syntax = labels.periodQuestionSyntax;
  const intro = new RegExp(syntax.command, "iu");
  const difference = new RegExp(syntax.difference, "iu");
  const explicit = new RegExp(syntax.connector, "iu");
  const parse = explicit.test(query) ? explicit : intro.test(query) ? new RegExp(syntax.commandConnector, "iu")
    : difference.test(query) ? new RegExp(syntax.differenceConnector, "iu") : null;
  if (!parse) return undefined;
  const window = questionClock(query);
  if (!window.valid || window.caption) return { status: "filters" };
  // Only split a divider that leaves a calendar period on each side.
  let pair: { from: string; to: string; search: string }[] | undefined;
  for (const match of query.matchAll(new RegExp(parse.source, "giu"))) {
    const first = questionRange(query.slice(0, match.index).replace(intro, "").replace(difference, ""), anchor, defaultDays);
    if (!first.valid || !first.explicit) continue;
    const right = query.slice(match.index + match[0].length).trim();
    const preceding = new RegExp(syntax.preceding, "iu").exec(right);
    let second: { from: string; to: string; search: string };
    if (preceding) {
      const unit = Object.entries(syntax.precedingUnits).find(([, text]) => text === preceding[1].toLowerCase())?.[0];
      if (unit === "period") second = { from: dayShift(first.from, -first.days), to: dayShift(first.from, -1), search: "" };
      else if (unit === "week" || unit === "month" || unit === "year") second = { ...previousPeriods(first.from, unit), search: "" };
      else continue;
    } else {
      const period = questionRange(right, anchor, defaultDays);
      if (!period.valid || !period.explicit) continue;
      second = period;
    }
    if (pair) return { status: "dates" };
    pair = [first, second];
  }
  if (!pair) return { status: "dates" };
  const [earlier, later] = [...pair].sort((a, b) => a.from.localeCompare(b.from));
  if (earlier.from < "1990-01-01" || earlier.to >= later.from) return { status: "dates" };
  const search = pair.map(item => item.search).join(" ").trim();
  if (new RegExp(syntax.filters, "iu").test(search)) return { status: "filters" };
  return { status: "ready", search, dates: { from: later.from, to: later.to, referenceFrom: earlier.from, referenceTo: earlier.to } };
}
