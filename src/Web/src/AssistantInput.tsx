import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import { EntryType, Values, api } from "./data";
import { Modal, InputFields, formTime } from "./JournalForm";
import { VoiceInput } from "./VoiceInput";
import { readMealPhoto, type MealPhoto } from "./MealPhoto";
type Draft = {
  id: string;
  type: string;
  typeVersion: number;
  observedAt: string | null;
  values: Values;
  fragment: string;
};
type Preview = {
  approval: string;
  payload: string;
  provider: string;
  model: string;
};
export function AssistantInput({
  types,
  onComplete,
}: {
  types: EntryType[];
  onComplete: () => void;
}) {
  const [providers, setProviders] = useState({
    local: false,
    external: false,
    localVision: false,
    externalVision: false,
  });
  const [mode, setMode] = useState<"photo" | "text" | null>(null);
  useEffect(() => {
    api<typeof providers>("/ai/providers")
      .then(setProviders)
      .catch(() => {});
  }, []);
  return (
    <>
      {(providers.local || providers.external) && (
        <button onClick={() => setMode("text")}>
          {labels.captureFromText}
        </button>
      )}
      {(providers.localVision || providers.externalVision) && (
        <button onClick={() => setMode("photo")}>
          {labels.captureMealPhoto}
        </button>
      )}
      {mode && (
        <DraftDialog
          photoMode={mode === "photo"}
          types={types}
          providers={{
            local: mode === "photo" ? providers.localVision : providers.local,
            external:
              mode === "photo" ? providers.externalVision : providers.external,
          }}
          onClose={() => setMode(null)}
          onComplete={onComplete}
        />
      )}
    </>
  );
}

function DraftDialog({
  photoMode,
  types,
  providers,
  onClose,
  onComplete,
}: {
  photoMode: boolean;
  types: EntryType[];
  providers: { local: boolean; external: boolean };
  onClose: () => void;
  onComplete: () => void;
}) {
  const [provider, setProvider] = useState(
    providers.local ? "local" : "external",
  );
  const [photo, setPhoto] = useState<MealPhoto | null>(null);
  const [keepPhoto, setKeepPhoto] = useState(false);
  const [text, setText] = useState(""),
    [reference, setReference] = useState(""),
    [preview, setPreview] = useState<Preview | null>(null),
    [drafts, setDrafts] = useState<Draft[]>([]),
    [error, setError] = useState(""),
    [busy, setBusy] = useState(false);
  const run = async (action: () => Promise<void>) => {
    setBusy(true);
    setError("");
    try {
      await action();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };
  return (
    <Modal
      title={photoMode ? labels.captureMealPhoto : labels.captureFromText}
      onClose={onClose}
    >
      {photo && (
        <img
          className="meal-preview"
          src={photo.preview}
          alt={labels.selectedMealImage}
        />
      )}
      {!drafts.length ? (
        <>
          {photoMode && (
            <label>
              {labels.chooseMealPhoto}
              <input
                type="file"
                accept="image/jpeg,image/png,image/webp"
                disabled={busy}
                onChange={(e) => {
                  const file = e.target.files?.[0];
                  e.target.value = "";
                  if (!file) return;
                  setPreview(null);
                  setPhoto(null);
                  void run(async () => setPhoto(await readMealPhoto(file)));
                }}
              />
            </label>
          )}
          <label>
            {photoMode ? labels.mealPhotoNote : labels.journalText}
            <textarea
              disabled={busy}
              value={text}
              onChange={(e) => {
                setText(e.target.value);
                setPreview(null);
              }}
              maxLength={8000}
            />
          </label>
          {!busy && !photoMode && (
            <VoiceInput
              onTranscript={(transcript) => {
                setText((current) =>
                  [current, transcript].filter(Boolean).join("\n"),
                );
                setPreview(null);
              }}
            />
          )}
          <label>
            {labels.processing}
            <select
              disabled={busy}
              value={provider}
              onChange={(e) => {
                setProvider(e.target.value);
                setPreview(null);
              }}
            >
              {providers.local && (
                <option value="local">{labels.ownModelServer}</option>
              )}
              {providers.external && (
                <option value="external">{labels.externalGemini}</option>
              )}
            </select>
          </label>
          {preview ? (
            <>
              <p>
                {preview.provider === "external"
                  ? labels.toGemini
                  : labels.toLocalModel}{" "}
                · {preview.model}
              </p>
              {photoMode && <p>{labels.photoApprovalHint}</p>}
              <details open={provider === "external" && !photoMode}>
                <summary>{labels.reviewExactRequest}</summary>
                <pre className="report-preview">{preview.payload}</pre>
              </details>
              <button
                className="primary"
                disabled={busy}
                onClick={() =>
                  run(async () => {
                    const result = await api<Draft[]>("/ai/drafts", "POST", {
                      provider,
                      text,
                      reference,
                      photo: photo?.pixels,
                      approval: preview.approval,
                    });
                    setDrafts(result);
                    if (!result.length) setError(labels.noDrafts);
                  })
                }
              >
                {busy ? labels.processingDrafts : labels.sendRequest}
              </button>
            </>
          ) : (
            <button
              className="primary"
              disabled={busy || (photoMode ? !photo : !text.trim())}
              onClick={() =>
                run(async () => {
                  const stamp = new Date().toISOString();
                  setReference(stamp);
                  setPreview(
                    await api("/ai/drafts/preview", "POST", {
                      provider,
                      text,
                      reference: stamp,
                      photo: photo?.pixels,
                    }),
                  );
                })
              }
            >
              {labels.reviewRequest}
            </button>
          )}
        </>
      ) : (
        <form
          onSubmit={(e) => {
            e.preventDefault();
            run(async () => {
              const items = drafts.map((d) => ({
                ...d,
                photo: photoMode && keepPhoto ? photo?.pixels : undefined,
                zone: Intl.DateTimeFormat().resolvedOptions().timeZone,
                recordedAt: reference,
                observedAt: new Date(d.observedAt!).toISOString(),
              }));
              await api(
                photoMode
                  ? "/ai/drafts/confirm?source=photo"
                  : "/ai/drafts/confirm",
                "POST",
                items,
              );
              setDrafts([]);
              setText("");
              setPreview(null);
              onClose();
              onComplete();
            });
          }}
        >
          {drafts.map((d, i) => {
            const t = types.find(
              (t) => t.key === d.type && t.version === d.typeVersion,
            );
            if (!t) return null;
            const update = (change: Partial<Draft>) =>
              setDrafts((old) =>
                old.map((v, j) => (j === i ? { ...v, ...change } : v)),
              );
            const at = d.observedAt ? new Date(d.observedAt) : null;
            return (
              <fieldset key={d.id}>
                <legend>{t.label}</legend>
                <p>{d.fragment}</p>
                <label>
                  {labels.confirmTime}
                  <input
                    type="datetime-local"
                    required
                    value={at && !isNaN(at.getTime()) ? formTime(at) : ""}
                    onChange={(e) => update({ observedAt: e.target.value })}
                  />
                </label>
                <InputFields
                  type={t}
                  values={d.values}
                  fieldValue={(key, value) => {
                    const values = { ...d.values, [key]: value };
                    if (value === "") delete values[key];
                    update({ values });
                  }}
                />
                <button
                  type="button"
                  onClick={() =>
                    setDrafts((old) => old.filter((_, j) => j !== i))
                  }
                >
                  {labels.skipDraft}
                </button>
              </fieldset>
            );
          })}
          {photoMode && (
            <label className="check">
              <input
                type="checkbox"
                checked={keepPhoto}
                onChange={(e) => setKeepPhoto(e.target.checked)}
              />
              {labels.keepMealImage}
            </label>
          )}
          <button className="primary" disabled={busy}>
            {labels.confirm} {drafts.length} {labels.entriesLower}
          </button>
        </form>
      )}
      {error && <p role="alert">{error}</p>}
    </Modal>
  );
}
