import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import { EntryType, Values, api } from "./data";
import { Modal, InputFields, formTime } from "./JournalForm";
import { VoiceInput } from "./VoiceInput";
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
  const [providers, setProviders] = useState({ local: false, external: false }),
    [open, setOpen] = useState(false),
    [provider, setProvider] = useState("local");
  const [text, setText] = useState(""),
    [reference, setReference] = useState(""),
    [preview, setPreview] = useState<Preview | null>(null),
    [drafts, setDrafts] = useState<Draft[]>([]),
    [error, setError] = useState(""),
    [busy, setBusy] = useState(false);
  useEffect(() => {
    api<typeof providers>("/ai/providers")
      .then((p) => {
        setProviders(p);
        setProvider(p.local ? "local" : "external");
      })
      .catch(() => {});
  }, []);
  if (!providers.local && !providers.external) return null;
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
    <>
      <button onClick={() => setOpen(true)}>{labels.captureFromText}</button>
      {open && (
        <Modal title={labels.captureFromText} onClose={() => setOpen(false)}>
          {!drafts.length ? (
            <>
              <label>
                {labels.journalText}
                <textarea
                  value={text}
                  onChange={(e) => {
                    setText(e.target.value);
                    setPreview(null);
                  }}
                  maxLength={8000}
                />
              </label>
              {!busy && (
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
                  <details open={provider === "external"}>
                    <summary>{labels.reviewExactRequest}</summary>
                    <pre>{preview.payload}</pre>
                  </details>
                  <button
                    className="primary"
                    disabled={busy}
                    onClick={() =>
                      run(async () => {
                        const result = await api<Draft[]>(
                          "/ai/drafts",
                          "POST",
                          {
                            provider,
                            text,
                            reference,
                            approval: preview.approval,
                          },
                        );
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
                  disabled={busy || !text.trim()}
                  onClick={() =>
                    run(async () => {
                      const stamp = new Date().toISOString();
                      setReference(stamp);
                      setPreview(
                        await api("/ai/drafts/preview", "POST", {
                          provider,
                          text,
                          reference: stamp,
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
                    zone: Intl.DateTimeFormat().resolvedOptions().timeZone,
                    recordedAt: reference,
                    observedAt: new Date(d.observedAt!).toISOString(),
                  }));
                  await api("/ai/drafts/confirm", "POST", items);
                  setDrafts([]);
                  setText("");
                  setPreview(null);
                  setOpen(false);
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
              <button className="primary" disabled={busy}>
                {labels.confirm} {drafts.length} {labels.entriesLower}
              </button>
            </form>
          )}
          {error && <p role="alert">{error}</p>}
        </Modal>
      )}
    </>
  );
}
