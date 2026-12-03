import { useState } from "react";
import { ownerApi, requireData, type EntryType } from "./data";
import type { components } from "./owner-api";
import type { questionClock } from "./questionClock";
import { ShareReport } from "./ReportApproval";
import labels from "./locales/nl.json";

type Total = components["schemas"]["JournalTotal"];
type Period = {
  from: string;
  to: string;
  days: number;
  zone: string;
  window: ReturnType<typeof questionClock>;
};
const normalize = (text: string) =>
  " " +
  (
    text
      .normalize("NFKD")
      .toLowerCase()
      .replace(/\p{M}/gu, "")
      .match(/[\p{L}\p{N}]+/gu) ?? []
  ).join(" ") +
  " ";
const identity = (type: EntryType) => type.key + "/" + type.version;

export function JournalTotalQuestion({
  types,
  query,
  suggested,
  ...period
}: Period & { types: EntryType[]; query: string; suggested: boolean }) {
  const [expanded, setExpanded] = useState(false);
  const text = normalize(query);
  const matches = types.filter((t) => text.includes(normalize(t.label)));
  const first = matches[0];
  const inferred =
    first && matches.every((t) => t.key === first.key) ? identity(first) : "";
  const [manualSelection, setSelection] = useState<string>();
  const selection = manualSelection ?? inferred;
  const current = types.find((t) => identity(t) === selection);
  if (!expanded && !(suggested && matches.length))
    return (
      <button type="button" onClick={() => setExpanded(true)}>
        {labels.journalTotalTitle}
      </button>
    );
  return (
    <section>
      <h3>{labels.journalTotalTitle}</h3>
      <label>
        {labels.entryType}
        <select
          value={selection}
          onChange={(event) => setSelection(event.target.value)}
        >
          <option value="">{labels.choose}</option>
          {types.map((t) => (
            <option key={identity(t)} value={identity(t)}>
              {t.label}
              {types.some(other => other.key !== t.key && other.label === t.label) && " · " + t.key}
              {types.some(other => other.key === t.key && other.version !== t.version) && " · v" + t.version}
            </option>
          ))}
        </select>
      </label>
      {current && (
        <TotalForm key={selection} type={current} query={query} {...period} />
      )}
    </section>
  );
}

function TotalForm({
  type,
  query,
  from,
  to,
  days,
  zone,
  window,
}: Period & { type: EntryType; query: string }) {
  const numbers = type.fields.filter((f) => f.kind === "number");
  const filters = type.fields.flatMap((f) =>
    f.kind === "choice"
      ? (f.options ?? []).map((value) => ({
          key: JSON.stringify([f.key, value]),
          field: f.key,
          label: f.label,
          value,
        }))
      : [],
  );
  const text = normalize(query);
  const mentionedFields = numbers.filter(
    (f) =>
      text.includes(normalize(f.label)) ||
      (f.unit && text.includes(normalize(f.unit))),
  );
  const [operation, setOperation] = useState(() => {
    if (
      !numbers.length ||
      new RegExp(labels.journalCountIntent, "iu").test(query)
    )
      return "count";
    if (mentionedFields.length === 1) return "sum/" + mentionedFields[0].key;
    return numbers.length === 1 ? "sum/" + numbers[0].key : "";
  });
  const [filterKey, setFilterKey] = useState(() => {
    const matches = filters.filter(
      (f) =>
        text.includes(normalize(f.value)) ||
        text.includes(normalize(f.value + "e")),
    );
    return matches.length === 1 ? matches[0].key : "";
  });
  const field = numbers.find((f) => "sum/" + f.key === operation);
  const choice = filters.find((f) => f.key === filterKey);
  const [result, setResult] = useState<Total>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const selection = {
    type: type.key,
    version: type.version,
    field: field?.key,
    choice: choice?.field,
    value: choice?.value,
    from,
    to,
    ...window.clock,
  };
  function reset() {
    setError("");
    setResult(undefined);
  }
  async function calculate() {
    reset();
    setBusy(true);
    try {
      setResult(
        requireData(
          await ownerApi.GET("/api/v1/entries/summary", {
            params: { query: selection },
          }),
        ),
      );
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <>
      <label>
        {labels.journalTotalCalculation}
        <select
          value={operation}
          disabled={busy}
          onChange={(e) => {
            reset();
            setOperation(e.target.value);
          }}
        >
          <option value="">{labels.choose}</option>
          <option value="count">{labels.journalTotalEntries}</option>
          {numbers.map((f) => (
            <option key={f.key} value={"sum/" + f.key}>
              {labels.journalTotalSum} · {f.label}
              {f.unit && " (" + f.unit + ")"}
            </option>
          ))}
        </select>
      </label>
      {filters.length > 0 && (
        <label>
          {labels.journalTotalFilter}
          <select
            value={filterKey}
            disabled={busy}
            onChange={(e) => {
              reset();
              setFilterKey(e.target.value);
            }}
          >
            <option value="">{labels.journalTotalAnyChoice}</option>
            {filters.map((f) => (
              <option key={f.key} value={f.key}>
                {f.label} · {f.value}
              </option>
            ))}
          </select>
        </label>
      )}
      <p>
        {from} – {to} · {zone}
        {window.caption && " · " + window.caption}
      </p>
      <button type="button" disabled={!operation || busy} onClick={calculate}>
        {labels.journalTotalCalculate}
      </button>
      {busy && <p role="status">{labels.calculating}</p>}
      {error && <p role="alert">{error}</p>}
      {result && (
        <div aria-live="polite">
          <dl>
            {field && (
              <div>
                <dt>
                  {labels.journalTotalSum} · {field.label}
                </dt>
                <dd>
                  {result.total == null
                    ? labels.unknown
                    : result.total.replace(".", ",") +
                      " " +
                      (field.unit || field.label)}
                </dd>
              </div>
            )}
            <div>
              <dt>{labels.journalTotalEntries}</dt>
              <dd>{result.entries}</dd>
            </div>
            {field && (
              <div>
                <dt>{labels.journalTotalAmounts}</dt>
                <dd>
                  {result.amounts} / {result.entries}
                </dd>
              </div>
            )}
            <div>
              <dt>{labels.journalTotalDays}</dt>
              <dd>
                {result.daysWithEntries} / {days}
              </dd>
            </div>
            {choice && (
              <div>
                <dt>{labels.journalTotalMissingChoice}</dt>
                <dd>{result.missingChoice}</dd>
              </div>
            )}
          </dl>
          <p>{labels.journalTotalMethod}</p>
          <ShareReport
            title={labels.journalTotalShare}
            preview={{
              tool: "summarize_period",
              selection: "journal-total",
              result: {
                method: "journal-total-v1",
                ...selection,
                zone,
                unit: field?.unit || field?.label,
                ...result,
              },
            }}
          />
        </div>
      )}
    </>
  );
}
