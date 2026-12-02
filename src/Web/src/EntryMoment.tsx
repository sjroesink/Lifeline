import { Temporal } from "@js-temporal/polyfill";
import { useMemo } from "react";
import labels from "./locales/nl.json";

export type EntryMoment = { wall: string; instant: string | null };
export const deviceZone = () =>
  Intl.DateTimeFormat().resolvedOptions().timeZone;

export function editableZone(stored: string) {
  try {
    new Intl.DateTimeFormat("en", { timeZone: stored });
    return stored;
  } catch {
    // Older imports may use a zone identifier that this browser cannot format.
    return deviceZone();
  }
}

export function momentAt(instant: string | null, zone: string): EntryMoment {
  if (!instant) return { wall: "", instant: null };
  const wall = Temporal.Instant.from(instant)
    .toZonedDateTimeISO(zone)
    .toPlainDateTime()
    .toString({ smallestUnit: "minute" });
  return { wall, instant };
}

function candidates(wall: string, zone: string) {
  if (!/^\d{4}-/.test(wall)) return [];
  const clock = Temporal.PlainDateTime.from(wall);
  const first = clock.toZonedDateTime(zone, { disambiguation: "earlier" });
  // A skipped clock minute does not round-trip to the wall time the owner entered.
  if (!first.toPlainDateTime().equals(clock)) return [];
  const last = clock.toZonedDateTime(zone, { disambiguation: "later" });
  return first.equals(last) ? [first] : [first, last];
}

export function momentFromWall(wall: string, zone: string): EntryMoment {
  const possible = candidates(wall, zone);
  return {
    wall,
    instant: possible.length === 1 ? possible[0].toInstant().toString() : null,
  };
}

export function MomentField({
  label,
  zone,
  value,
  onChange,
}: {
  label: string;
  zone: string;
  value: EntryMoment;
  onChange: (moment: EntryMoment) => void;
}) {
  const possible = useMemo(
    () => candidates(value.wall, zone),
    [value.wall, zone],
  );
  const offset =
    value.instant &&
    Temporal.Instant.from(value.instant).toZonedDateTimeISO(zone).offset;
  return (
    <>
      <label>
        {label} · {zone}
        <input
          type="datetime-local"
          required
          min="0001-01-01T00:00"
          max="9999-12-31T23:59"
          value={value.wall}
          onChange={(event) =>
            onChange(momentFromWall(event.target.value, zone))
          }
        />
      </label>
      {value.wall && possible.length === 0 && (
        <p role="alert">{labels.skippedClockTime}</p>
      )}
      {possible.length === 2 && (
        <label>
          {labels.repeatedClockTime}
          <select
            required
            value={offset || ""}
            onChange={(event) => {
              const selected = possible.find(
                (candidate) => candidate.offset === event.target.value,
              );
              onChange({
                wall: value.wall,
                instant: selected?.toInstant().toString() ?? null,
              });
            }}
          >
            <option value="">{labels.chooseOccurrence}</option>
            {possible.map((candidate, index) => (
              <option key={candidate.offset} value={candidate.offset}>
                {index === 0 ? labels.firstOccurrence : labels.secondOccurrence}{" "}
                · UTC{candidate.offset}
              </option>
            ))}
          </select>
        </label>
      )}
    </>
  );
}
