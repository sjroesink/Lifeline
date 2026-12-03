import labels from "./locales/nl.json";

export type ClockWindow = { fromClock?: string; untilClock?: string; strictStart?: boolean };

export function questionClock(query: string) {
  const clock: ClockWindow = {};
  const syntax = labels.seriesClockSyntax;
  const time = "(\\d{1,2}:\\d{2})(?![:\\d])";
  let caption = "";
  let valid = true;
  let search = query;
  for (const [mode, prefix] of Object.entries(syntax)) {
    const pattern = mode === "between" ? prefix.replace("{start}", time).replace("{end}", time) : prefix + time;
    search = search.replace(new RegExp(pattern, "giu"), (match, a: string, b?: string) => {
      if (caption) valid = false;
      caption = match;
      const start = a.padStart(5, "0");
      if (mode === "before") clock.untilClock = start;
      else clock.fromClock = start;
      if (mode === "after") clock.strictStart = true;
      if (mode === "between") clock.untilClock = b!.padStart(5, "0");
      return " ";
    });
  }
  const clocks = [clock.fromClock, clock.untilClock].filter(t => t != null);
  valid &&= !/\d:\d/u.test(search) && clocks.every(t => /^(?:[01]\d|2[0-3]):[0-5]\d$/.test(t))
    && (!clock.fromClock || clock.fromClock !== clock.untilClock);
  return { clock, caption, valid, search };
}
