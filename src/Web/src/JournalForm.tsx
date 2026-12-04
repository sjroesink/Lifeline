import labels from "./locales/nl.json";
import { useEffect, useRef, useState } from "react";
import {
  Entry,
  EntryType,
  Favorite,
  Ingredient,
  Values,
  fieldDefaults,
  latestEntryTypes,
  localDate,
  isPeriod,
  repeatValues,
  summary,
  time,
} from "./data";
import { Ingredients } from "./Ingredients";
import { RecipeServing } from "./RecipeServing";
import { readMealPhoto, previewPixels, type MealPhoto } from "./MealPhoto";
import { VoiceInput } from "./VoiceInput";
import { MomentField, TimeValueField, type EntryMoment } from "./EntryMoment";
export type Edit = {
  type: string;
  values: Values;
  moment: EntryMoment;
  zone: string;
  entry?: Entry;
  unsaved?: Entry;
  queueRevision?: number;
  saveError?: string;
  favoriteName?: string;
  reviewType?: boolean;
};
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
  const original = initial.entry ?? initial.unsaved;
  const [selectedVersion, setSelectedVersion] = useState(() =>
    original?.typeVersion ?? types.find((type) => type.key === initial.type)?.version);
  const [id] = useState(() => original?.id ?? crypto.randomUUID());
  const [photo, setPhoto] = useState<MealPhoto | null>(() =>
    initial.entry?.photo
      ? {
          pixels: initial.entry.photo,
          preview: previewPixels(initial.entry.photo),
        }
      : null,
  );
  const [removePhoto, setRemovePhoto] = useState(false);
  const photoUrl =
    photo?.preview ||
    (!removePhoto && initial.entry?.hasPhoto
      ? "/api/v1/entries/" + id + "/photo?v=" + initial.entry.version
      : "");
  const [recordedAt] = useState(
    () => original?.recordedAt ?? new Date().toISOString(),
  );
  const [when, setWhen] = useState(initial.moment),
    [error, setError] = useState(initial.saveError ?? ""),
    [busy, setBusy] = useState(false);
  const [fav, setFav] = useState(initial.favoriteName ?? ""),
    [confirm, setConfirm] = useState(false);
  const latest = latestEntryTypes(types);
  const type = types.find(
    (t) =>
      t.key === key &&
      (selectedVersion == null || selectedVersion === t.version),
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
    if (
      type.fields.some(
        (f) =>
          f.kind === "ingredients" &&
          f.required &&
          (!Array.isArray(values[f.key]) ||
            !(values[f.key] as Ingredient[]).length),
      )
    ) {
      setError(labels.recipeNeedsIngredients);
      return;
    }
    if (!when.instant) {
      setError(labels.chooseValidTime);
      return;
    }
    const entry: Entry = {
      id,
      type: key,
      typeVersion: type.version,
      observedAt: when.instant,
      recordedAt,
      zone:
        original?.observedAt === when.instant ? original.zone : initial.zone,
      values,
      version: initial.entry?.version,
      photo: key === "meal" ? photo?.pixels : undefined,
      removePhoto:
        (key === "meal" && removePhoto && initial.entry?.hasPhoto) || undefined,
    };
    if (
      isPeriod(key) &&
      typeof values.last_day === "string" &&
      values.last_day < localDate(new Date(entry.observedAt), initial.zone)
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
        {initial.reviewType && <p role="status">{labels.reviewRepeatedType}</p>}
        <label>
          {labels.entryType}
          <select
            value={key}
            disabled={!!initial.entry}
            onChange={(e) => {
              const next = latest.find((type) => type.key === e.target.value);
              if (!next) return;
              setKey(next.key);
              setSelectedVersion(next.version);
              setValues(fieldDefaults(next.fields));
              setPhoto(null);
              setRemovePhoto(false);
            }}
          >
            {(initial.entry && type ? [type] : latest).map((t) => (
              <option key={t.key} value={t.key}>
                {t.label}
              </option>
            ))}
          </select>
        </label>
        <MomentField
          label={labels.eventTime}
          zone={initial.zone}
          value={when}
          onChange={(moment) => {
            setWhen(moment);
            if (error === labels.chooseValidTime) setError("");
          }}
        />
        {original && (
          <p className="muted">
            {labels.recordedTime}{" "}
            <time dateTime={original.recordedAt}>
              {new Date(original.recordedAt).toLocaleString("nl-NL", {
                timeZone: initial.zone,
                timeZoneName: "shortOffset",
              })}
            </time>
          </p>
        )}
        {key === "meal" &&
          values.recipe &&
          typeof values.recipe === "object" &&
          !Array.isArray(values.recipe) && (
            <details>
              <summary>
                {labels.recipePortion} ·{" "}
                {values.recipe.servings.toLocaleString("nl-NL")} /{" "}
                {values.recipe.batchServings.toLocaleString("nl-NL")}
              </summary>
              <RecipeServing
                batch={values.recipe}
                initial={values.recipe.servings}
                apply={(recipe, ingredients) =>
                  setValues((old) => ({ ...old, recipe, ingredients }))
                }
              />
            </details>
          )}
        {type && (
          <InputFields
            type={type}
            zone={initial.zone}
            values={values}
            fieldValue={fieldValue}
          />
        )}
        {key === "meal" && (
          <fieldset>
            <legend>{labels.mealAttachment}</legend>
            {photoUrl && (
              <img
                className="meal-preview"
                src={photoUrl}
                alt={labels.savedMealImage}
              />
            )}
            <label>
              {labels.chooseMealPhoto}
              <input
                type="file"
                accept="image/jpeg,image/png,image/webp"
                disabled={busy}
                onChange={async (event) => {
                  const file = event.target.files?.[0];
                  event.target.value = "";
                  if (!file) return;
                  setBusy(true);
                  setError("");
                  try {
                    setPhoto(await readMealPhoto(file));
                    setRemovePhoto(false);
                  } catch (e) {
                    setError((e as Error).message);
                  } finally {
                    setBusy(false);
                  }
                }}
              />
            </label>
            {photoUrl && (
              <button
                type="button"
                disabled={busy}
                onClick={() => {
                  setPhoto(null);
                  setRemovePhoto(true);
                }}
              >
                {labels.removeMealImage}
              </button>
            )}
          </fieldset>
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
            disabled={!fav.trim() || !type}
            onClick={() => {
              if (!type) return;
              try {
                onFavorite({
                  name: fav.trim(),
                  type: key,
                  typeVersion: type.version,
                  values: repeatValues(key, values),
                });
                setError("");
                setFav("");
              } catch {
                setError(labels.favoriteStorageFailed);
              }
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
                setBusy(true);
                setError("");
                try {
                  await onDelete(initial.entry!);
                  onClose();
                } catch (err) {
                  setError((err as Error).message);
                } finally {
                  setBusy(false);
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
export function EntryList({
  day,
  entries,
  types,
  pendingIds,
  onOpen,
  onRepeat,
  onServe,
  zone,
}: {
  day: string;
  entries: Entry[];
  types: EntryType[];
  pendingIds: Set<string>;
  onOpen: (e: Entry) => void;
  onRepeat: (e: Entry) => void;
  onServe: (e: Entry) => void;
  zone: string;
}) {
  if (!entries.length) return <p className="empty">{labels.noDailyEntries}</p>;
  return (
    <div className="rows">
      {entries.map((e) => (
        <article className="row" key={e.id}>
          <time dateTime={e.observedAt}>{time(e.observedAt, zone)}</time>
          <button className="record" onClick={() => onOpen(e)}>
            <b>
              {types.find(
                (t) => t.key === e.type && t.version === e.typeVersion,
              )?.label ?? e.type}
            </b>
            {localDate(new Date(e.observedAt), zone) < day && (
              <small>{labels.entryStartedOn} {localDate(new Date(e.observedAt), zone)}</small>
            )}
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
          {(e.hasPhoto || e.photo) && <small>{labels.mealAttachment}</small>}
          {e.type === "journal.recipe" && (
            <button onClick={() => onServe(e)}>{labels.serveRecipe}</button>
          )}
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
  zone,
  values,
  fieldValue,
}: {
  type: Pick<EntryType, "key" | "fields">;
  zone: string;
  values: Values;
  fieldValue: (key: string, value: Values[string]) => void;
}) {
  return (
    <>
      {type.fields.map((f) =>
        f.kind === "recipe" ? null : f.kind === "ingredients" ? (
          <Ingredients
            key={f.key}
            rows={
              Array.isArray(values[f.key])
                ? (values[f.key] as Ingredient[])
                : []
            }
            update={(rows) => fieldValue(f.key, rows)}
          />
        ) : f.kind === "time" ? (
          <TimeValueField
            key={type.key + "." + f.key}
            label={
              f.label +
              (f.unit ? " (" + f.unit + ")" : "") +
              (f.required ? "" : " " + labels.optional)
            }
            zone={zone}
            required={!!f.required}
            value={String(values[f.key] ?? "")}
            onChange={(value) => fieldValue(f.key, value)}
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
                type={f.kind === "date" ? "date" : "number"}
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
