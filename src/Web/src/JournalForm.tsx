import labels from "./locales/nl.json";
import { useEffect, useRef, useState } from "react";
import {
  Entry,
  EntryType,
  Favorite,
  Ingredient,
  Values,
  localDate,
  isPeriod,
  repeatValues,
  summary,
  time,
} from "./data";
import { Ingredients } from "./Ingredients";
import { VoiceInput } from "./VoiceInput";
export type Edit = { type: string; values: Values; at: string; entry?: Entry };
export function Modal({
  title,
  onClose,
  children,
}: {
  title: string;
  onClose: () => void;
  children: React.ReactNode;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const d = ref.current!;
    d.showModal();
    return () => d.close();
  }, []);
  return (
    <dialog ref={ref} onCancel={onClose}>
      <header>
        <h2>{title}</h2>
        <button className="icon" aria-label={labels.close} onClick={onClose}>
          ×
        </button>
      </header>
      {children}
    </dialog>
  );
}
export function JournalForm({
  initial,
  types,
  onSave,
  onDelete,
  onFavorite,
  onClose,
}: {
  initial: Edit;
  types: EntryType[];
  onSave: (e: Entry) => Promise<void>;
  onDelete: (e: Entry) => Promise<void>;
  onFavorite: (f: Favorite) => void;
  onClose: () => void;
}) {
  const [key, setKey] = useState(initial.type),
    [values, setValues] = useState<Values>(initial.values);
  const [id] = useState(() => initial.entry?.id ?? crypto.randomUUID());
  const [recordedAt] = useState(
    () => initial.entry?.recordedAt ?? new Date().toISOString(),
  );
  const [when, setWhen] = useState(initial.at),
    [error, setError] = useState(""),
    [busy, setBusy] = useState(false);
  const [fav, setFav] = useState(""),
    [confirm, setConfirm] = useState(false);
  const latest = types.filter(
    (t, i) => types.findIndex((v) => v.key === t.key) === i,
  );
  const type = types.find(
    (t) =>
      t.key === key &&
      (!initial.entry || initial.entry.typeVersion === t.version),
  );
  const fieldValue = (k: string, v: Values[string]) =>
    setValues((old) => {
      const next = { ...old, [k]: v };
      if (v === "") delete next[k];
      return next;
    });
  async function submit(e: React.FormEvent) {
    e.preventDefault();
    if (!type || busy) return;
    const at = new Date(when);
    if (isNaN(at.getTime())) {
      setError(labels.chooseValidTime);
      return;
    }
    const entry: Entry = {
      id,
      type: key,
      typeVersion: type.version,
      observedAt:
        initial.entry && when === initial.at
          ? initial.entry.observedAt
          : at.toISOString(),
      recordedAt,
      zone:
        initial.entry?.zone ?? Intl.DateTimeFormat().resolvedOptions().timeZone,
      values,
      version: initial.entry?.version,
    };
    if (
      isPeriod(key) &&
      typeof values.last_day === "string" &&
      values.last_day < localDate(new Date(entry.observedAt), entry.zone)
    ) {
      setError(labels.periodEndBeforeStart);
      return;
    }
    setBusy(true);
    setError("");
    try {
      await onSave(entry);
      onClose();
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <Modal
      title={initial.entry ? labels.editEntry : labels.recordEntry}
      onClose={onClose}
    >
      <form onSubmit={submit}>
        <label>
          {labels.entryType}
          <select
            value={key}
            disabled={!!initial.entry}
            onChange={(e) => {
              setKey(e.target.value);
              setValues({});
            }}
          >
            {(initial.entry && type ? [type] : latest).map((t) => (
              <option key={t.key} value={t.key}>
                {t.label}
              </option>
            ))}
          </select>
        </label>
        <label>
          {labels.deviceTime}
          <input
            required
            type="datetime-local"
            value={when}
            onChange={(e) => setWhen(e.target.value)}
          />
        </label>
        {type && (
          <InputFields type={type} values={values} fieldValue={fieldValue} />
        )}
        {key === "note" && (
          <VoiceInput
            onTranscript={(transcript) =>
              setValues((old) => ({
                ...old,
                text: [old.text, transcript].filter(Boolean).join("\n"),
              }))
            }
          />
        )}
        <details>
          <summary>{labels.saveAsFavorite}</summary>
          <label>
            {labels.shortcutName}
            <input
              value={fav}
              onChange={(e) => setFav(e.target.value)}
              maxLength={50}
            />
          </label>
          <button
            type="button"
            disabled={!fav.trim()}
            onClick={() => {
              onFavorite({
                name: fav.trim(),
                type: key,
                values: repeatValues(key, values),
              });
              setFav("");
            }}
          >
            {labels.saveFavorite}
          </button>
        </details>
        {error && <p role="alert">{error}</p>}
        <footer>
          <button className="primary" disabled={!type || busy}>
            {busy ? labels.saving : labels.save}
          </button>
          {initial.entry && (
            <button
              type="button"
              disabled={busy}
              onClick={async () => {
                if (!confirm) {
                  setConfirm(true);
                  return;
                }
                try {
                  await onDelete(initial.entry!);
                  onClose();
                } catch (err) {
                  setError((err as Error).message);
                }
              }}
            >
              {confirm ? labels.deletePermanently : labels.remove}
            </button>
          )}
        </footer>
      </form>
    </Modal>
  );
}
export function formTime(date = new Date()) {
  return localDate(date) + "T" + time(date.toISOString());
}
export function EntryList({
  entries,
  types,
  pendingIds,
  onOpen,
  onRepeat,
  zone,
}: {
  entries: Entry[];
  types: EntryType[];
  pendingIds: Set<string>;
  onOpen: (e: Entry) => void;
  onRepeat: (e: Entry) => void;
  zone: string;
}) {
  if (!entries.length) return <p className="empty">{labels.noDailyEntries}</p>;
  return (
    <div className="rows">
      {entries.map((e) => (
        <article className="row" key={e.id}>
          <time>{time(e.observedAt, zone)}</time>
          <button className="record" onClick={() => onOpen(e)}>
            <b>
              {types.find(
                (t) => t.key === e.type && t.version === e.typeVersion,
              )?.label ?? e.type}
            </b>
            <span>
              {isPeriod(e.type)
                ? [
                    e.values.name,
                    localDate(new Date(e.observedAt), e.zone) +
                      " – " +
                      (e.values.last_day || labels.periodOpen),
                  ]
                    .filter(Boolean)
                    .join(" · ")
                : summary(e)}
            </span>
          </button>
          {pendingIds.has(e.id) && <small>{labels.onDevice}</small>}
          <button className="subtle" onClick={() => onRepeat(e)}>
            {labels.repeat}
          </button>
        </article>
      ))}
    </div>
  );
}

export function InputFields({
  type,
  values,
  fieldValue,
}: {
  type: EntryType;
  values: Values;
  fieldValue: (key: string, value: Values[string]) => void;
}) {
  return (
    <>
      {type.fields.map((f) =>
        f.kind === "ingredients" ? (
          <Ingredients
            key={f.key}
            rows={
              Array.isArray(values[f.key])
                ? (values[f.key] as Ingredient[])
                : []
            }
            update={(rows) => fieldValue(f.key, rows)}
          />
        ) : (
          <label key={f.key}>
            {f.label}
            {f.unit ? " (" + f.unit + ")" : ""}
            {f.required ? "" : " " + labels.optional}
            {f.kind === "choice" ? (
              <select
                required={f.required}
                value={String(values[f.key] ?? "")}
                onChange={(e) => fieldValue(f.key, e.target.value)}
              >
                <option value="">{labels.choose}</option>
                {f.options?.map((o) => (
                  <option key={o}>{o}</option>
                ))}
              </select>
            ) : f.kind === "bool" ? (
              <select
                required={f.required}
                value={String(values[f.key] ?? "")}
                onChange={(e) =>
                  fieldValue(
                    f.key,
                    e.target.value === "" ? "" : e.target.value === "true",
                  )
                }
              >
                <option value="">{labels.choose}</option>
                <option value="true">{labels.yes}</option>
                <option value="false">{labels.no}</option>
              </select>
            ) : f.kind === "text" ? (
              <textarea
                required={f.required}
                maxLength={8000}
                value={String(values[f.key] ?? "")}
                onChange={(e) => fieldValue(f.key, e.target.value)}
              />
            ) : (
              <input
                required={f.required}
                type={
                  f.kind === "date"
                    ? "date"
                    : f.kind === "time"
                      ? "datetime-local"
                      : "number"
                }
                step={
                  f.kind === "scale"
                    ? 1
                    : f.kind === "number"
                      ? "any"
                      : undefined
                }
                min={f.min ?? undefined}
                max={f.max ?? undefined}
                value={String(values[f.key] ?? "")}
                onChange={(e) =>
                  fieldValue(
                    f.key,
                    e.target.value === ""
                      ? ""
                      : ["scale", "number"].includes(f.kind)
                        ? Number(e.target.value)
                        : e.target.value,
                  )
                }
              />
            )}
          </label>
        ),
      )}
    </>
  );
}
