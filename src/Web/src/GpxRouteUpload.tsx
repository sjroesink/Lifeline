import { useState } from "react";
import { writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Inventory = components["schemas"]["GpxRouteInventory"];

export function GpxRouteUpload({ openDay, onImported }: { openDay: (day: string) => void; onImported: () => void }) {
  const [file, setFile] = useState<File>();
  const [inventory, setInventory] = useState<Inventory>();
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const firstImportedDay = saved ? inventory?.firstImportedDay : null;

  async function send(apply: boolean) {
    if (!file || (apply && !inventory?.digest)) return;
    setBusy(true);
    setError("");
    try {
      const request = await fetch(`/api/v1/routes/gpx/${apply ? "import" : "preview"}`, {
        method: "POST",
        headers: {
          ...writeHeaders,
          "Content-Type": "application/gpx+xml",
          ...(apply && inventory ? { "If-Match": `"${inventory.digest}"` } : {}),
        },
        body: file,
        cache: "no-store",
      });
      if (!request.ok) {
        if (request.status === 412) setInventory(undefined);
        setError(request.status === 412 ? labels.gpxChanged : request.status === 400 ? labels.gpxInvalid
          : request.status === 413 ? labels.gpxTooLarge : labels.routeFailed);
        return;
      }
      setInventory((await request.json()) as Inventory);
      setSaved(apply);
      if (apply) onImported();
    } catch { setError(labels.routeFailed); }
    finally { setBusy(false); }
  }

  return <details>
    <summary>{labels.gpxImport}</summary>
    <p>{labels.gpxImportHelp}</p>
    <form onSubmit={event => { event.preventDefault(); void send(false); }}>
      <label>{labels.gpxFile}
        <input type="file" accept=".gpx,application/gpx+xml" required disabled={busy}
          onChange={event => {
            setFile(event.target.files?.[0]);
            setInventory(undefined);
            setSaved(false);
            setError("");
          }} />
      </label>
      <button disabled={!file || busy}>{labels.gpxPreview}</button>
    </form>
    {busy && <p role="status">{labels.gpxReading}</p>}
    {error && <p role="alert">{error}</p>}
    {inventory && <div aria-live="polite">
      {inventory.from && <p><time>{inventory.from}</time> – <time>{inventory.to}</time> · {inventory.zone}</p>}
      <dl>
        <div><dt>{labels.gpxTracks}</dt><dd>{inventory.tracks}</dd></div>
        <div><dt>{labels.gpxPoints}</dt><dd>{inventory.points}</dd></div>
        <div><dt>{labels.gpxDuplicates}</dt><dd>{inventory.duplicates}</dd></div>
        <div><dt>{labels.gpxExcluded}</dt><dd>{inventory.excluded}</dd></div>
        <div><dt>{labels.gpxSkipped}</dt><dd>{inventory.skipped}</dd></div>
        <div><dt>{saved ? labels.gpxImported : labels.gpxNew}</dt><dd>{saved ? inventory.imported : inventory.importable}</dd></div>
      </dl>
      {!saved && Number(inventory.importable) > 0 && <button type="button" className="primary"
        disabled={busy} onClick={() => void send(true)}>{labels.gpxConfirm}</button>}
      {firstImportedDay && <button type="button" disabled={busy}
        onClick={() => openDay(firstImportedDay)}>{labels.gpxOpenDay}</button>}
    </div>}
  </details>;
}
