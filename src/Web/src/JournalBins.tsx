import { Temporal } from "@js-temporal/polyfill";
import {
  isPeriod,
  seriesLabel,
  summary,
  type Entry,
  type EntryType,
  type SeriesDescriptor,
} from "./data";
import { checkInEnd } from "./journalDay";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

export type TimelineJournal = {
  entries: Entry[];
  types: EntryType[];
  pendingIds: Set<string>;
  loaded: boolean;
  onOpen: (entry: Entry) => void;
};
type Bin = components["schemas"]["SeriesTimeBin"];
type Mark = { entry: Entry; at: Temporal.Instant; kind: string };

export function JournalBins({
  journal,
  rows,
  series,
  day,
  zone,
  minutes,
  dateOnly,
}: {
  journal: TimelineJournal;
  rows: Bin[];
  series: SeriesDescriptor;
  day: string;
  zone: string;
  minutes: number;
  dateOnly: boolean;
}) {
  const date = Temporal.PlainDate.from(day);
  const start = date.toZonedDateTime(zone).toInstant();
  const end = date.add({ days: 1 }).toZonedDateTime(zone).toInstant();
  const step = minutes * 60_000;
  const bins = new Map<number, { reading?: Bin; marks: Mark[] }>();
  const dayEntries: Entry[] = [];
  const measuredStarts = dateOnly
    ? []
    : rows.map((reading) => {
        const instant = Temporal.Instant.from(reading.start);
        bins.set(instant.epochMilliseconds, { reading, marks: [] });
        return instant;
      });
  function mark(at: Temporal.Instant, entry: Entry, kind: string) {
    const index = Math.floor(
      (at.epochMilliseconds - start.epochMilliseconds) / step,
    );
    const key = start.epochMilliseconds + index * step;
    const bin = bins.get(key) ?? { marks: [] };
    bin.marks.push({ entry, at, kind });
    bins.set(key, bin);
  }
  const entryTypes = new Map(
    journal.types.map((t) => [t.key + "/" + t.version, t]),
  );
  const typeOf = (entry: Entry) =>
    entryTypes.get(entry.type + "/" + entry.typeVersion);
  for (const entry of journal.entries) {
    if (isPeriod(entry.type) || typeOf(entry)?.dayConfirmation) {
      dayEntries.push(entry);
      continue;
    }
    const from = Temporal.Instant.from(entry.observedAt);
    if (Temporal.Instant.compare(from, end) >= 0) continue;
    const carried = Temporal.Instant.compare(from, start) < 0;
    mark(
      carried ? start : from,
      entry,
      carried ? labels.ongoingAtMidnight : "",
    );
    const until = checkInEnd(entry);
    if (!until || Temporal.Instant.compare(until, from) <= 0) continue;
    if (
      Temporal.Instant.compare(until, start) > 0 &&
      Temporal.Instant.compare(until, end) < 0
    )
      mark(until, entry, labels.intervalEnd);
    // Only annotate intermediate bins that actually contain observations.
    for (const binStart of measuredStarts) {
      if (
        Temporal.Instant.compare(binStart, carried ? start : from) > 0 &&
        Temporal.Instant.compare(binStart.add({ minutes }), until) <= 0
      )
        mark(binStart, entry, labels.intervalActive);
    }
  }
  const clock = new Intl.DateTimeFormat("nl-NL", {
    timeZone: zone,
    hour: "2-digit",
    minute: "2-digit",
    timeZoneName: "shortOffset",
  });
  const numbers = new Intl.NumberFormat("nl-NL", {
    maximumSignificantDigits: 6,
  });
  function entryButton(entry: Entry) {
    return (
      <button className="subtle" onClick={() => journal.onOpen(entry)}>
        {typeOf(entry)?.label ?? entry.type} · {summary(entry)}
        {journal.pendingIds.has(entry.id) && " · " + labels.onDevice}
      </button>
    );
  }
  return (
    <>
      {dateOnly ? (
        <div>
          <strong>
            {labels.sourceDayValue} · {day}
          </strong>
          <p>
            {seriesLabel(series)} ·{" "}
            {rows
              .map((row) =>
                row.mean == null
                  ? labels.noNumericReadings
                  : numbers.format(row.mean),
              )
              .join(", ") || labels.noBinReadings}
          </p>
        </div>
      ) : (
        <p>{labels.journalBinMethod}</p>
      )}
      {(["hourly", "air-hourly", "weather-era5"].includes(series.dataset) ||
        series.metric === "spo2.hourly") && <p>{labels.hourlyJournalBins}</p>}
      {!journal.loaded && <p role="status">{labels.journalDayNotLoaded}</p>}
      {dayEntries.length > 0 && (
        <div>
          <strong>{labels.calendarEntries}</strong>
          {dayEntries.map((e) => (
            <div key={e.id}>{entryButton(e)}</div>
          ))}
        </div>
      )}
      {bins.size === 0 ? (
        journal.loaded && (
          <p>{dateOnly ? labels.noTimedEntries : labels.noJournalBins}</p>
        )
      ) : (
        <div className="measurements">
          <table className="analysis-table">
            <caption>
              {day} · {zone} · {minutes} {labels.minutes} ·{" "}
              {seriesLabel(series)}
            </caption>
            <thead>
              <tr>
                {[
                  labels.binStart,
                  ...(dateOnly ? [] : [labels.seriesOperations.mean]),
                  labels.entries,
                ].map((label) => (
                  <th key={label} scope="col">
                    {label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {Array.from(bins)
                .sort(([a], [b]) => a - b)
                .map(([at, { reading, marks }]) => (
                  <tr key={at}>
                    <th scope="row">
                      <time dateTime={new Date(at).toISOString()}>
                        {clock.format(at)}
                      </time>
                    </th>
                    {!dateOnly && (
                      <td>
                        {!reading
                          ? labels.noBinReadings
                          : reading.mean == null
                            ? labels.noNumericReadings
                            : numbers.format(reading.mean) + " " + series.unit}
                        {reading && (
                          <small>
                            {" "}
                            · {reading.numeric}/{reading.records}
                          </small>
                        )}
                      </td>
                    )}
                    <td>
                      {marks
                        .sort((a, b) => Temporal.Instant.compare(a.at, b.at))
                        .map(({ entry, at, kind }) => (
                          <div key={entry.id + "/" + kind}>
                            <time dateTime={at.toString()}>
                              {clock.format(at.epochMilliseconds)}
                            </time>
                            {kind && " · " + kind} {entryButton(entry)}
                          </div>
                        ))}
                    </td>
                  </tr>
                ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
