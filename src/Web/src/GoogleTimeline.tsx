import { useState } from "react";
import { writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Inventory = components["schemas"]["GoogleTimelineInventory"];
const importFormats = new Map(Object.entries(labels.googleImportFormats));

export function GoogleTimelineImport({
  openDay,
}: {
  openDay: (day: string) => void;
}) {
  const [file, setFile] = useState<File>();
  const [inventory, setInventory] = useState<Inventory>();
  const [busy, setBusy] = useState(false);
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState("");

  async function submit(confirm: boolean) {
    if (!file || (confirm && !inventory?.digest)) return;
    setBusy(true);
    setError("");
    try {
      const response = await fetch(
        `/api/v1/location-history/google/${confirm ? "import" : "preview"}`,
        {
          method: "POST",
          headers: {
            ...writeHeaders,
            "Content-Type": file.name.toLowerCase().endsWith(".zip")
              ? "application/zip"
              : "application/json",
            ...(confirm ? { "If-Match": `"${inventory?.digest}"` } : {}),
          },
          body: file,
        },
      );
      if (!response.ok) {
        setError(
          response.status === 412
            ? labels.googleFileChanged
            : response.status === 400
              ? labels.googleFileInvalid
              : response.status === 413
                ? labels.googleFileTooLarge
                : labels.googleImportFailed,
        );
        return;
      }
      setInventory((await response.json()) as Inventory);
      setSaved(confirm);
    } catch {
      setError(labels.googleImportFailed);
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="panel" aria-label={labels.googleTimelineImport}>
      <h2>{labels.googleTimelineImport}</h2>
      <details>
        <summary>{labels.googleExportAndImport}</summary>
        <p>{labels.googleExportInstructions}</p>
        <p>
          <a
            href="https://support.google.com/maps/answer/6258979?co=GENIE.Platform%3DAndroid&amp;hl=nl"
            target="_blank"
            rel="noreferrer"
          >
            {labels.googleExportHelp}
          </a>
        </p>
        <p>{labels.googleTakeoutInstructions}</p>
        <p>
          <a
            href="https://support.google.com/accounts/answer/3024190?hl=nl"
            target="_blank"
            rel="noreferrer"
          >
            {labels.googleTakeoutHelp}
          </a>
        </p>
        <p>{labels.googleImportPrivacy}</p>
        <label>
          {labels.googleExportFile}
          <input
            type="file"
            accept=".json,.zip,application/json,application/zip"
            disabled={busy}
            onChange={(event) => {
              setFile(event.target.files?.[0]);
              setInventory(undefined);
              setSaved(false);
              setError("");
            }}
          />
        </label>
        <button disabled={!file || busy} onClick={() => void submit(false)}>
          {labels.googlePreview}
        </button>
        {busy && <p role="status">{labels.googleReadingFile}</p>}
        {inventory && (
          <>
            {!!inventory.formats?.length && (
              <p>
                {inventory.formats
                  .map((format) => importFormats.get(format))
                  .filter(Boolean)
                  .join(" · ")}
              </p>
            )}
            {inventory.from && inventory.to && (
              <p>
                {inventory.from} – {inventory.to}
              </p>
            )}
            <dl>
              {(
                [
                  [labels.googleVisits, inventory.visits],
                  [labels.googleTrips, inventory.trips],
                  [labels.googlePathPoints, inventory.pathPoints],
                  [labels.googleUntimedRoutes, inventory.routeGeometries],
                  [labels.googlePositions, inventory.positions],
                  [labels.googleSkipped, inventory.skipped],
                  [labels.googleIgnoredFiles, inventory.ignoredFiles],
                  [labels.googleDuplicates, inventory.duplicates],
                  [labels.googleConflicts, inventory.conflicts],
                  [labels.googleExcluded, inventory.excluded],
                  [
                    saved ? labels.googleSavedCount : labels.googleNewCount,
                    inventory.importable,
                  ],
                ] as const
              )
                .filter(
                  ([label, count]) =>
                    count != null &&
                    (count !== 0 ||
                      ![
                        labels.googleIgnoredFiles,
                        labels.googleUntimedRoutes,
                      ].some((optional) => optional === label)),
                )
                .map(([label, count]) => (
                  <div key={label}>
                    <dt>{label}</dt>
                    <dd>{count}</dd>
                  </div>
                ))}
            </dl>
            {saved && <p role="status">{labels.googleImportSaved}</p>}
            <div className="actions">
              {!saved && (
                <button
                  className="primary"
                  disabled={busy || !inventory.importable}
                  onClick={() => void submit(true)}
                >
                  {labels.googleConfirm}
                </button>
              )}
              {saved && inventory.from && (
                <button onClick={() => openDay(inventory.from!)}>
                  {labels.googleOpenFirstDay}
                </button>
              )}
            </div>
          </>
        )}
        {error && <p role="alert">{error}</p>}
      </details>
    </section>
  );
}
