import { useEffect, useState } from "react";
import {
  api,
  ownerApi,
  requireData,
  writeHeaders,
  type SourceStatus,
  dayShift,
} from "./data";
import labels from "./locales/nl.json";

const datasets = {
  recovery: labels.garminRecovery,
  summary: labels.dailyStepsStress,
  weight: labels.weight,
  vo2: labels.vo2max,
  activities: labels.activitiesAndLoad,
  battery: labels.bodyBattery,
  spo2: labels.spo2,
};

type Source = Pick<SourceStatus, "id" | "kind" | "entity" | "label" | "paused">;

export function GarminAccount({
  sources,
  today,
  reload,
}: {
  sources: Source[];
  today: string;
  reload: () => Promise<void>;
}) {
  const [configured, setConfigured] = useState<boolean | null>(null);
  const [token, setToken] = useState("");
  const [replace, setReplace] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [start, setStart] = useState(() => dayShift(today, -6));
  const [interval, setInterval] = useState(360);

  async function loadAccount() {
    const account = requireData(await ownerApi.GET("/api/v1/garmin/account"));
    setConfigured(account.configured);
  }
  useEffect(() => {
    loadAccount().catch((e) => setMessage(e.message));
  }, []);

  async function save(work: () => Promise<void>) {
    setBusy(true);
    setMessage("");
    try {
      await work();
      await reload();
    } catch (e) {
      setMessage((e as Error).message);
    } finally {
      setBusy(false);
    }
  }

  function select(dataset: keyof typeof datasets, source?: Source) {
    return save(async () => {
      if (source) {
        await api("/connections/" + source.id + "/sync", "POST", {
          action: source.paused ? "resume" : "pause",
        });
      } else {
        await api("/connections", "POST", {
          kind: dataset === "recovery" ? "garmin" : "garmin-extra",
          entity: dataset === "recovery" ? "" : dataset,
          label: datasets[dataset],
          startDay: start,
          intervalMinutes: interval,
        });
      }
    });
  }

  return (
    <details
      id="connect-garmin"
      open={location.hash === "#connect-garmin" || undefined}
    >
      <summary>{labels.garminAccount}</summary>
      {message && <p role="status">{message}</p>}
      {configured === null && (
        <button onClick={() => void save(loadAccount)}>
          {labels.reloadGarminAccount}
        </button>
      )}
      {configured && !replace && (
        <>
          <p>{labels.garminKeyStored}</p>
          <button onClick={() => setReplace(true)}>{labels.replaceKey}</button>
        </>
      )}
      {(configured === false || replace) && (
        <form
          onSubmit={(e) => {
            e.preventDefault();
            void save(async () => {
              await ownerApi.PUT("/api/v1/garmin/account", {
                params: { header: writeHeaders },
                body: { token },
              });
              setToken("");
              setConfigured(true);
              setReplace(false);
            });
          }}
        >
          <a
            href="https://connect.garmin.com/app/settings/personalApiToken"
            target="_blank"
            rel="noreferrer"
          >
            {labels.createGarminKey}
          </a>
          <label>
            {labels.garminApiKey}
            <input
              type="password"
              autoComplete="new-password"
              value={token}
              required
              onChange={(e) => setToken(e.target.value)}
            />
          </label>
          <div className="actions">
            <button disabled={busy || !token.trim()}>{labels.saveKey}</button>
            {replace && (
              <button
                type="button"
                onClick={() => {
                  setToken("");
                  setReplace(false);
                }}
              >
                {labels.cancel}
              </button>
            )}
          </div>
        </form>
      )}
      {configured && (
        <fieldset disabled={busy}>
          <legend>{labels.garminDatasets}</legend>
          <details>
            <summary>{labels.newDatasetSettings}</summary>
            <div className="pair">
              <label>
                {labels.historyFrom}
                <input
                  type="date"
                  value={start}
                  min="1990-01-01"
                  max={today}
                  onChange={(e) => setStart(e.target.value)}
                />
              </label>
              <label>
                {labels.intervalMinutes}
                <input
                  type="number"
                  min="1"
                  max="10080"
                  value={interval}
                  onChange={(e) => setInterval(+e.target.value)}
                />
              </label>
            </div>
          </details>
          {(Object.keys(datasets) as (keyof typeof datasets)[]).map(
            (dataset) => {
              const existing = sources.filter((s) =>
                dataset === "recovery"
                  ? s.kind === "garmin"
                  : s.kind === "garmin-extra" && s.entity === dataset,
              );
              const rows: (Source | undefined)[] = existing.length
                ? existing
                : [undefined];
              return rows.map((source) => (
                <label className="check" key={source?.id ?? dataset}>
                  <input
                    type="checkbox"
                    checked={!!source && !source.paused}
                    onChange={() => void select(dataset, source)}
                  />
                  {datasets[dataset]}
                  {existing.length > 1 && " · " + source?.label}
                </label>
              ));
            },
          )}
          <small>{labels.garminPauseHint}</small>
        </fieldset>
      )}
    </details>
  );
}
