import { useState } from "react";
import {
  latestEntryTypes,
  localDate,
  ownerApi,
  requireData,
  writeHeaders,
  type EntryType,
} from "./data";
import { questionClock } from "./questionClock";
import { questionRange } from "./questionRange";
import labels from "./locales/nl.json";
import type { components } from "./owner-api";

const words = (value: string) =>
  " " +
  (
    value
      .normalize("NFKD")
      .toLowerCase()
      .replace(/\p{M}/gu, "")
      .match(/[\p{L}\p{N}]+/gu) ?? []
  ).join(" ") +
  " ";

export function occurrenceIntent(query: string) {
  const terms: string[] = [];
  const unquoted = query.replace(
    /"[^"]*"|“[^”]*”|‘.*?’(?![\p{L}\p{N}])|(?<![\p{L}\p{N}])'(?!s\b)[^\s'].*?'(?![\p{L}\p{N}])/gu,
    (literal) => {
      terms.push(literal.slice(1, -1));
      return " ";
    },
  );
  const first = new RegExp(labels.firstJournalIntent, "giu");
  const last = new RegExp(labels.lastJournalIntent, "giu");
  const asksFirst = first.test(unquoted);
  const asksLast = last.test(unquoted);
  if (!asksFirst && !asksLast) return null;
  return {
    direction: asksFirst && asksLast ? "" : asksFirst ? "first" : "last",
    search: unquoted.replace(first, " ").replace(last, " "),
    terms,
    invalidQuotes: /["“”‘]|(?<![\p{L}\p{N}])['’](?=\S)/u.test(
      unquoted.replace(/(?<!\p{L})['’]s\b/gu, " "),
    ),
  };
}

export function OccurrenceQuestion({
  intent,
  anchor,
  days,
  types,
  onDay,
}: {
  intent: NonNullable<ReturnType<typeof occurrenceIntent>>;
  anchor: string;
  days: number;
  types: EntryType[];
  onDay: (day: string) => void;
}) {
  const clock = questionClock(intent.search);
  const range = questionRange(clock.search, anchor, days, Infinity);
  const query = words(range.search);
  const matches = types.filter((t) => query.includes(words(t.label)));
  const keys = new Set(matches.map((t) => t.key));
  const [chosenType, setType] = useState<string>();
  const type = chosenType ?? (keys.size === 1 ? matches[0].key : "");
  const choices = new Set(
    matches
      .flatMap((t) => t.fields.flatMap((f) => f.options ?? []))
      .filter(
        (option) =>
          query.includes(words(option)) || query.includes(words(option + "e")),
      ),
  );
  const [editedText, setText] = useState<string>();
  const text =
    editedText ??
    (intent.terms.length === 1
      ? intent.terms[0]
      : intent.terms.length === 0 && choices.size === 1
        ? [...choices][0]
        : "");
  const [direction, setDirection] = useState(intent.direction);
  const [result, setResult] =
    useState<components["schemas"]["OccurrenceResult"]>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const validText =
    text.trim().length <= 200 && (intent.terms.length <= 1 || !!text.trim());
  function reset() {
    setError("");
    setResult(undefined);
  }
  async function find() {
    reset();
    setBusy(true);
    try {
      setResult(
        requireData(
          await ownerApi.POST("/api/v1/entries/occurrence", {
            params: { header: writeHeaders },
            body: {
              direction,
              from: range.explicit ? range.from : null,
              to: range.to,
              type: type || null,
              text: text.trim() || null,
              ...clock.clock,
            },
          }),
        ),
      );
    } catch (reason) {
      setError((reason as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <section>
      <h3>{labels.journalOccurrenceTitle}</h3>
      {!range.valid ? (
        <p role="status">{labels.occurrenceRangeHelp}</p>
      ) : !clock.valid ? (
        <p role="status">{labels.seriesClockHelp}</p>
      ) : intent.invalidQuotes ? (
        <p role="status">{labels.occurrenceQuotes}</p>
      ) : (
        <>
          <p>
            {range.explicit
              ? range.from + " – " + range.to
              : labels.journalHistoryThrough + " " + range.to}
            {clock.caption && " · " + clock.caption}
          </p>
          <fieldset disabled={busy}>
            <label>
              {labels.occurrenceOrder}
              <select
                value={direction}
                onChange={(e) => {
                  reset();
                  setDirection(e.target.value);
                }}
              >
                <option value="">{labels.choose}</option>
                <option value="first">{labels.firstOccurrence}</option>
                <option value="last">{labels.lastJournalOccurrence}</option>
              </select>
            </label>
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
                {latestEntryTypes(types).map((t) => (
                  <option value={t.key} key={t.key}>
                    {t.label}
                    {types.some(
                      (other) => other.key !== t.key && other.label === t.label,
                    ) && " · " + t.key}
                  </option>
                ))}
              </select>
            </label>
            <label>
              {labels.journalSearchText}
              <input
                maxLength={200}
                value={text}
                onChange={(e) => {
                  reset();
                  setText(e.target.value);
                }}
              />
            </label>
            {intent.terms.length > 1 && (
              <small>{labels.oneOccurrenceTerm}</small>
            )}
            <button
              disabled={!direction || !(type || text.trim()) || !validText}
              onClick={find}
            >
              {labels.findOccurrence}
            </button>
          </fieldset>
          {error && <p role="alert">{error}</p>}
          {result &&
            (result.entry ? (
              <p>
                <button
                  onClick={() =>
                    onDay(
                      localDate(
                        new Date(result.entry!.observedAt),
                        result.zone,
                      ),
                    )
                  }
                >
                  {result.entry.label} ·{" "}
                  <time dateTime={result.entry.observedAt}>
                    {new Date(result.entry.observedAt).toLocaleString("nl-NL", {
                      timeZone: result.zone,
                      timeZoneName: "shortOffset",
                    })}
                  </time>
                </button>
              </p>
            ) : (
              <p role="status">{labels.noJournalOccurrence}</p>
            ))}
        </>
      )}
    </section>
  );
}
