import { Temporal } from "@js-temporal/polyfill";
import { isPeriod, isTimedCheckIn, localDate, type Entry } from "./data";

export function occursOnDay(entry: Entry, day: string, zone: string) {
  const firstDay = localDate(new Date(entry.observedAt), zone);
  if (firstDay >= day) return firstDay === day;
  try {
    const midnight = Temporal.PlainDate.from(day).toZonedDateTime(zone).toInstant();
    if (isPeriod(entry.type)) {
      if (entry.values.last_day == null) return true;
      const end = Temporal.PlainDate.from(String(entry.values.last_day)).add({ days: 1 })
        .toZonedDateTime(entry.zone).toInstant();
      return Temporal.Instant.compare(end, midnight) > 0;
    }
    if (!isTimedCheckIn(entry.type) || typeof entry.values.end !== "string") return false;
    const raw = entry.values.end;
    const finish = /[T ].*(?:z|[+-]\d\d(?::?\d\d)?)$/i.test(raw)
      ? Temporal.Instant.from(raw)
      : Temporal.PlainDateTime.from(raw).toZonedDateTime(entry.zone, { disambiguation: "later" }).toInstant();
    return Temporal.Instant.compare(finish, midnight) > 0;
  } catch {
    // Keep an unresolvable legacy value on its reported start day.
    return false;
  }
}
