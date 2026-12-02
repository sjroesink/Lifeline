import { useEffect, useRef, useState } from "react";
import {
  localDate,
  ownerApi,
  requireData,
  writeHeaders,
  type EntryType,
} from "./data";
import {
  PeriodFields,
  previousPeriods,
  validPeriods,
} from "./PeriodComparison";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type EventPage = components["schemas"]["EventPage"];
type Preview = {
  tool: "search_events";
  selection: string;
  page: number;
  result: Omit<EventPage, "nextCursor"> & {
    from: string;
    to: string;
    type: string | null;
    textFiltered: boolean;
    includeValues: boolean;
  };
};
type Destination =
  | { onDay: (day: string) => void; onPreview?: never }
  | { onPreview: (result: Preview | null) => void; onDay?: never };

export function JournalFinder({
  day,
  types,
  onDay,
  onPreview,
}: {
  day: string;
  types: EntryType[];
} & Destination) {
  const [dates, setDates] = useState(() => ({
    ...previousPeriods(day, "month"),
    from: day,
    to: day,
  }));
  const [type, setType] = useState("");
  const [text, setText] = useState("");
  const [includeValues, setIncludeValues] = useState(false);
  const [page, setPage] = useState<{
    data: EventPage;
    cursors: (string | null)[];
  }>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const revision = useRef(0);
  useEffect(
    () => () => {
      revision.current++;
    },
    [],
  );
  function reset() {
    revision.current++;
    setPage(undefined);
    setError("");
    setBusy(false);
    onPreview?.(null);
  }
  async function search(cursors: (string | null)[] = [null]) {
    const current = ++revision.current;
    onPreview?.(null);
    setBusy(true);
    setError("");
    try {
      const { from, to } = dates;
      const data = requireData(
        await ownerApi.POST("/api/v1/entries/search", {
          params: { header: writeHeaders },
          body: {
            from,
            to,
            type: type || null,
            text: text.trim() || null,
            includeValues,
            cursor: cursors.at(-1),
          },
        }),
      );
      if (current !== revision.current) return;
      setPage({ data, cursors });
      onPreview?.({
        tool: "search_events",
        selection: "/entries/search",
        page: cursors.length,
        result: {
          from,
          to,
          zone: data.zone,
          type: type || null,
          textFiltered: !!text.trim(),
          includeValues,
          events: data.events,
        },
      });
    } catch (reason) {
      if (current === revision.current) setError((reason as Error).message);
    } finally {
      if (current === revision.current) setBusy(false);
    }
  }
  const form = (
    <>
      <p>{labels.journalSearchHelp}</p>
      <PeriodFields
        day={day}
        dates={dates}
        comparison={false}
        change={(next) => {
          reset();
          setDates(next);
        }}
      />
      <label>
        {labels.entryType}
        <select
          value={type}
          onChange={(e) => {
            reset();
            setType(e.target.value);
          }}
        >
          <option value="">{labels.everyEntryType}</option>
          {types
            .filter(
              (t, i) => types.findIndex((other) => other.key === t.key) === i,
            )
            .map((t) => (
              <option value={t.key} key={t.key}>
                {t.label}
              </option>
            ))}
        </select>
      </label>
      <label>
        {labels.journalSearchText}
        <input
          type="search"
          maxLength={200}
          value={text}
          onChange={(e) => {
            reset();
            setText(e.target.value);
          }}
        />
      </label>
      <label>
        <input
          type="checkbox"
          checked={includeValues}
          onChange={(e) => {
            reset();
            setIncludeValues(e.target.checked);
          }}
        />
        {labels.includeEventValues}
      </label>
      <button
        disabled={busy || !validPeriods(dates, false)}
        onClick={() => void search()}
      >
        {onPreview ? labels.calculatePreview : labels.findEvents}
      </button>
      {busy && <p role="status">{labels.calculating}</p>}
      {error && <p role="alert">{error}</p>}
      {page && !busy && (
        <>
          <p role="status">
            {page.data.events.length === 0
              ? labels.noEventMatches
              : labels.eventSearchPage
                  .replace("{page}", String(page.cursors.length))
                  .replace("{count}", String(page.data.events.length))}
          </p>
          {page.data.events.some((e) => e.valuesTooLarge) && (
            <p>{labels.eventValuesTooLarge}</p>
          )}
          {onDay &&
            page.data.events.map((event) => (
              <div key={event.id}>
                <button
                  onClick={() =>
                    onDay(localDate(new Date(event.observedAt), page.data.zone))
                  }
                >
                  {event.label} ·{" "}
                  <time dateTime={event.observedAt}>
                    {new Date(event.observedAt).toLocaleString("nl-NL", {
                      timeZone: page.data.zone,
                      timeZoneName: "shortOffset",
                    })}
                  </time>
                </button>
                {includeValues && event.values != null && (
                  <pre className="report-preview">
                    {JSON.stringify(event.values, null, 2)}
                  </pre>
                )}
              </div>
            ))}
          <div className="actions">
            {page.cursors.length > 1 && (
              <button onClick={() => void search(page.cursors.slice(0, -1))}>
                {labels.previousEvents}
              </button>
            )}
            {page.data.nextCursor && (
              <button
                onClick={() =>
                  void search([...page.cursors, page.data.nextCursor])
                }
              >
                {labels.nextEvents}
              </button>
            )}
          </div>
        </>
      )}
    </>
  );
  return onPreview ? (
    form
  ) : (
    <section className="panel">
      <details>
        <summary>{labels.searchJournal}</summary>
        {form}
      </details>
    </section>
  );
}
