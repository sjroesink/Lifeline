import { useState } from "react";
import { writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Inventory = components["schemas"]["GoogleTimelineInventory"];
const importFormats = new Map(Object.entries(labels.googleImportFormats));
type Variant = components["schemas"]["GoogleTimelineVariant"];
const modes = new Map(Object.entries(labels.googleTravelModes));

function pin(latitude: Variant["latitude"], longitude: Variant["longitude"]) {
  return latitude == null || longitude == null
    ? undefined
    : `${Number(latitude).toFixed(5)}, ${Number(longitude).toFixed(5)}`;
}

function ConflictVariant({
  variant,
  visit,
  label,
}: {
  variant: Variant;
  visit: boolean;
  label: string;
}) {
  const start = pin(variant.latitude, variant.longitude);
  const end = pin(variant.endLatitude, variant.endLongitude);
  const title = visit
    ? (variant.placeName ?? labels.googleUnknownPlace)
    : (modes.get(variant.category ?? "") ?? labels.googleUnknownMode);
  return (
    <li>
      <small>{label}</small>
      <strong>{title}</strong>
      {(start || end) && (
        <span>{[start, end].filter(Boolean).join(" → ")}</span>
      )}
      {variant.distanceMeters != null && (
        <span>
          {(Number(variant.distanceMeters) / 1000).toLocaleString("nl-NL", {
            maximumFractionDigits: 2,
          })}{" "}
          km
        </span>
      )}
      {variant.routePoints != null && (
        <span>
          {labels.googleConflictRoutePoints.replace(
            "{count}",
            String(variant.routePoints),
          )}
        </span>
      )}
    </li>
  );
}

function ImportConflicts({ inventory }: { inventory: Inventory }) {
  const samples = inventory.conflictSamples ?? [];
  const date = new Intl.DateTimeFormat("nl-NL", {
    dateStyle: "medium",
    timeStyle: "short",
    timeZone: inventory.zone ?? undefined,
  });
  if (!samples.length) return null;
  return (
    <details>
      <summary>{labels.googleReviewConflicts}</summary>
      <p>{labels.googleConflictExplanation}</p>
      <ol className="google-conflicts">
        {samples.map((sample, index) => {
          if (
            !sample.incoming ||
            sample.startMs == null ||
            sample.endMs == null
          )
            return null;
          const visit = sample.kind === "visit";
          return (
            <li key={index}>
              <p>
                {visit ? labels.googleConflictVisit : labels.googleConflictTrip}{" "}
                ·{" "}
                {dateSpan(
                  date.format(Number(sample.startMs)),
                  date.format(Number(sample.endMs)),
                )}
              </p>
              <ul>
                <ConflictVariant
                  variant={sample.incoming}
                  visit={visit}
                  label={labels.googleConflictIncoming}
                />
                {sample.alternatives?.map((variant, alternative) => (
                  <ConflictVariant
                    key={alternative}
                    variant={variant}
                    visit={visit}
                    label={
                      variant.stored
                        ? labels.googleConflictStored
                        : labels.googleConflictAlsoInFile
                    }
                  />
                ))}
              </ul>
              {sample.moreAlternatives && (
                <small>{labels.googleConflictMoreVariants}</small>
              )}
            </li>
          );
        })}
      </ol>
      {samples.length < Number(inventory.conflicts) && (
        <p>
          {labels.googleConflictExampleLimit.replace(
            "{count}",
            String(samples.length),
          )}
        </p>
      )}
    </details>
  );
}

function dateSpan(from: string, to: string) {
  return from === to ? from : `${from} – ${to}`;
}

function ImportCoverage({
  coverage,
}: {
  coverage: NonNullable<Inventory["coverage"]>;
}) {
  const years = coverage.years ?? [];
  const gaps = coverage.gaps ?? [];
  return (
    <details>
      <summary>
        {labels.googleCoverageSummary
          .replace("{recorded}", String(coverage.recordedDays))
          .replace("{total}", String(coverage.totalDays))}
      </summary>
      <p>{labels.googleCoverageExplanation}</p>
      {years.length > 0 && (
        <div
          className="google-coverage-table"
          role="region"
          aria-label={labels.googleCoverageByYear}
          tabIndex={0}
        >
          <table>
            <caption>{labels.googleCoverageByYear}</caption>
            <thead>
              <tr>
                <th scope="col">{labels.googleCoverageYear}</th>
                <th scope="col">{labels.googleCoverageRecorded}</th>
                <th scope="col">{labels.googleCoverageImportable}</th>
                <th scope="col">{labels.googleCoverageAlready}</th>
                <th scope="col">{labels.googleCoverageExcluded}</th>
              </tr>
            </thead>
            <tbody>
              {years.map((year) => (
                <tr key={year.year}>
                  <th scope="row">{year.year}</th>
                  <td>{year.recordedDays}</td>
                  <td>{year.importableDays}</td>
                  <td>{year.duplicateDays}</td>
                  <td>{year.excludedDays}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {years.length < Number(coverage.yearCount) && (
        <p>
          {labels.googleCoverageLatestYears.replace(
            "{count}",
            String(years.length),
          )}
        </p>
      )}
      {gaps.length > 0 && (
        <>
          <p>
            {labels.googleCoverageGapCount.replace(
              "{count}",
              String(coverage.gapCount),
            )}
          </p>
          <ul aria-label={labels.googleCoverageGaps}>
            {gaps.map((gap) => (
              <li key={gap.from}>{dateSpan(gap.from, gap.to)}</li>
            ))}
          </ul>
          {gaps.length < Number(coverage.gapCount) && (
            <p>
              {labels.googleCoverageLargestGaps.replace(
                "{count}",
                String(gaps.length),
              )}
            </p>
          )}
        </>
      )}
    </details>
  );
}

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
  const [includeConflicts, setIncludeConflicts] = useState(false);
  const canReviewConflicts = Array.isArray(inventory?.conflictSamples);
  const skipConflicts = canReviewConflicts && !includeConflicts;
  const importable =
    Number(inventory?.importable ?? 0) -
    (!saved && skipConflicts ? Number(inventory?.conflicts ?? 0) : 0);
  const firstImportedDay =
    saved && inventory && Number(inventory.importable) > 0
      ? (inventory.firstImportedDay ?? inventory.from)
      : undefined;

  async function submit(confirm: boolean) {
    if (!file || (confirm && (!inventory?.digest || importable <= 0))) return;
    setBusy(true);
    setError("");
    try {
      const response = await fetch(
        `/api/v1/location-history/google/${confirm ? (skipConflicts ? "import?conflicts=skip" : "import") : "preview"}`,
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
              setIncludeConflicts(false);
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
              <p>{dateSpan(inventory.from, inventory.to)}</p>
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
                    importable,
                  ],
                  [
                    labels.googleConflictsSkipped,
                    saved && Number(inventory.skippedConflicts) > 0
                      ? inventory.skippedConflicts
                      : undefined,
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
            {!saved &&
              canReviewConflicts &&
              Number(inventory.conflicts) > 0 && (
                <>
                  <ImportConflicts inventory={inventory} />
                  <label className="check">
                    <input
                      type="checkbox"
                      checked={includeConflicts}
                      disabled={busy}
                      onChange={(event) =>
                        setIncludeConflicts(event.target.checked)
                      }
                    />
                    {labels.googleIncludeConflicts}
                  </label>
                </>
              )}
            {!saved && inventory.coverage && (
              <ImportCoverage coverage={inventory.coverage} />
            )}
            {saved && <p role="status">{labels.googleImportSaved}</p>}
            <div className="actions">
              {!saved && (
                <button
                  className="primary"
                  disabled={busy || importable <= 0}
                  onClick={() => void submit(true)}
                >
                  {labels.googleConfirm}
                </button>
              )}
              {firstImportedDay && (
                <button onClick={() => openDay(firstImportedDay)}>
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
