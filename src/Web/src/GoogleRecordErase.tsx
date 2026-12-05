import { useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import labels from "./locales/nl.json";

export function GoogleRecordErase({
  id,
  revision,
  title,
  erased,
  refresh,
}: {
  id: string;
  revision: string;
  title: string;
  erased: () => void;
  refresh: () => void;
}) {
  const [confirm, setConfirm] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<"stale" | "failed">();
  async function erase() {
    setBusy(true);
    setError(undefined);
    try {
      const { response } = await ownerApi.DELETE(
        "/api/v1/location-history/google/records/{id}",
        {
          params: {
            path: { id },
            header: { ...writeHeaders, "If-Match": `"${revision}"` },
          },
        },
      );
      if (response.ok) erased();
      else setError(response.status === 412 || response.status === 404 ? "stale" : "failed");
    } catch {
      setError("failed");
    } finally {
      setBusy(false);
    }
  }

  if (!confirm)
    return (
      <button type="button" onClick={() => setConfirm(true)}>
        {labels.locationEraseGoogleRecord}
      </button>
    );
  return (
    <section aria-label={labels.locationEraseGoogleRecord}>
      <p>{labels.locationConfirmEraseGoogleRecord.replace("{title}", title)}</p>
      <p>{labels.locationEraseGoogleRecordEffect}</p>
      {error && <p role="alert">{error === "stale" ? labels.locationGoogleEraseStale : labels.locationGoogleEraseFailed}</p>}
      <div className="manual-visit-actions">
        {error === "stale" ? (
          <button type="button" onClick={() => { setConfirm(false); setError(undefined); refresh(); }}>
            {labels.locationCalendarRetry}
          </button>
        ) : (
          <button type="button" className="danger" disabled={busy} onClick={() => void erase()}>
            {labels.locationGoogleEraseConfirm}
          </button>
        )}
        <button type="button" disabled={busy} onClick={() => { setConfirm(false); setError(undefined); }}>
          {labels.cancel}
        </button>
      </div>
    </section>
  );
}
