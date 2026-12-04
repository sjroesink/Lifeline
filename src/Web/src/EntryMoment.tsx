import { Temporal } from "@js-temporal/polyfill";
import { useMemo, useState } from "react";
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
  suggestedDay,
  required = true,
  onChange,
}: {
  label: string;
  zone: string;
  value: EntryMoment;
  suggestedDay?: string;
  required?: boolean;
  onChange: (moment: EntryMoment) => void;
}) {
  const [editDate, setEditDate] = useState(false);
  const day = !editDate ? suggestedDay : undefined;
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
        {label}{day && " · " + day} · {zone}
        <input
          type={day ? "time" : "datetime-local"}
          required={required}
          ref={(input) => {
            input?.setCustomValidity(
              value.wall && !possible.length ? labels.skippedClockTime : "",
            );
          }}
          min={day ? undefined : "0001-01-01T00:00"}
          max={day ? undefined : "9999-12-31T23:59"}
          value={day ? value.wall.slice(11) : value.wall}
          onChange={(event) => {
            const input = event.target.value;
            onChange(momentFromWall(day && input ? day + "T" + input : input, zone));
          }}
        />
      </label>
      {day && <button type="button" className="subtle" onClick={() => setEditDate(true)}>
        {labels.changeDraftDate}
      </button>}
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

export function TimeValueField({
  label,
  zone,
  value,
  required,
  onChange,
}: {
  label: string;
  zone: string;
  value: string;
  required: boolean;
  onChange: (instant: string) => void;
}) {
  const [moment, setMoment] = useState<EntryMoment | null>(() => {
    try {
      return momentAt(value || null, zone);
    } catch {
      return null;
    }
  });
  function change(next: EntryMoment) {
    setMoment(next);
    onChange(next.instant ?? "");
  }
  function replaceLegacy() {
    // Keep an old unqualified value verbatim until the owner chooses to replace it.
    let wall = "";
    try {
      wall = Temporal.PlainDateTime.from(value).toString({
        smallestUnit: "minute",
      });
    } catch {
      /* Older free-form timestamps can be replaced using the empty picker. */
    }
    change(momentFromWall(wall, zone));
  }
  return (
    <div role="group" aria-label={label}>
      {moment ? (
        <MomentField
          label={label}
          zone={zone}
          value={moment}
          required={required}
          onChange={change}
        />
      ) : (
        <>
          <p>
            {label} · {value}
          </p>
          <button type="button" onClick={replaceLegacy}>
            {labels.replaceStoredTime}
          </button>
        </>
      )}
    </div>
  );
}
