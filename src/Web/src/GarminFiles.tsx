import { useEffect, useState } from "react";
import labels from "./locales/nl.json";
import { api, time } from "./data";

type Inventory = {
  digest: string;
  recognized: number;
  unsupported: number;
  duplicates: number;
  invalid: number;
  eligibleDays: number;
  excludedDays: number;
};

export function GarminFileImport({
  onImport,
}: {
  onImport: () => Promise<void>;
}) {
  const [file, setFile] = useState<File | null>(null);
  const [report, setReport] = useState<Inventory | null>(null);
  const [message, setMessage] = useState(""),
    [busy, setBusy] = useState(false),
    [saved, setSaved] = useState(false);
  async function submit(apply: boolean) {
    if (!file || (apply && !report)) return;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch(
        "/api/v1/garmin-files/" + (apply ? "import" : "preview"),
        {
          method: "POST",
          headers: {
            "X-Life-Request": "1",
            "Content-Type": file.name.toLowerCase().endsWith(".zip")
              ? "application/zip"
              : "application/octet-stream",
            ...(apply ? { "If-Match": '"' + report!.digest + '"' } : {}),
          },
          body: file,
        },
      );
      if (!response.ok)
        throw new Error(
          (await response.json().catch(() => ({}))).error ??
            labels.requestFailed + response.status,
        );
      setReport(await response.json());
      if (apply) {
        setSaved(true);
        await onImport();
      }
    } catch (error) {
      setMessage((error as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <section className="panel">
      <h2>{labels.fitImport}</h2>
      <details>
        <summary>{labels.selectGarminFile}</summary>
        <p>{labels.fitPrivacy}</p>
        <label>
          {labels.fitFile}
          <input
            type="file"
            accept=".fit,.zip"
            disabled={busy}
            onChange={(event) => {
              setFile(event.target.files?.[0] ?? null);
              setReport(null);
              setSaved(false);
              setMessage("");
            }}
          />
        </label>
        <button disabled={!file || busy} onClick={() => submit(false)}>
          {labels.fitPreview}
        </button>
        {report && (
          <>
            <dl>
              {(
                [
                  ["recognized", labels.fitRecognized],
                  ["unsupported", labels.fitUnsupported],
                  ["duplicates", labels.fitDuplicates],
                  ["invalid", labels.fitInvalid],
                  ["eligibleDays", labels.fitEligible],
                  ["excludedDays", labels.fitExcluded],
                ] as const
              ).map(([field, label]) => (
                <div key={field}>
                  <dt>{label}</dt>
                  <dd>{report[field]}</dd>
                </div>
              ))}
            </dl>
            {saved ? (
              <p role="status">{labels.fitImported}</p>
            ) : (
              <button
                className="primary"
                disabled={busy || !report.eligibleDays}
                onClick={() => submit(true)}
              >
                {labels.fitConfirm}
              </button>
            )}
          </>
        )}
        {message && <p role="alert">{message}</p>}
      </details>
    </section>
  );
}

type Activity = {
  source: string;
  label: string;
  observedAt: string;
  sport: string | null;
  duration: number | null;
  distance: number | null;
  overlap: string;
};
export function DayActivities({ day, zone }: { day: string; zone: string }) {
  const [rows, setRows] = useState<Activity[]>([]),
    [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    setRows([]);
    setError("");
    api<Activity[]>("/activities?day=" + day)
      .then((value) => {
        if (active) setRows(value);
      })
      .catch((e) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [day]);
  if (!rows.length && !error) return null;
  return (
    <section className="panel">
      <h2>{labels.trainingSessions}</h2>
      {error && <p role="alert">{error}</p>}
      {rows.map((r) => (
        <article key={r.source + r.observedAt}>
          <b>
            {time(r.observedAt, zone)} · {r.sport || labels.trainingSession}
          </b>
          <p>
            {r.duration != null && Math.round(r.duration / 60) + " min · "}
            {r.distance != null && (r.distance / 1000).toFixed(2) + " km · "}
            {r.label}
          </p>
          {r.overlap !== "single" && (
            <small>
              {r.overlap === "matched" ? labels.fitMatched : labels.fitReview}
            </small>
          )}
        </article>
      ))}
    </section>
  );
}
