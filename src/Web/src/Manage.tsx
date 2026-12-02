import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import { EntryType, Field, api, localDate } from "./data";
import { ReportShare } from "./ReportShare";
import { GarminFileImport } from "./GarminFiles";
type Source = {
  id: string;
  kind: string;
  label: string;
  entity: string;
  paused: boolean;
  intervalMinutes: number;
  lastSuccess: string | null;
  lastError: string | null;
  oldest: string | null;
  pending: number;
  liveEnabled: boolean;
  liveStatus: string;
  liveReceivedAt: string | null;
};
export function Manage({
  types,
  refreshTypes,
  logout,
}: {
  types: EntryType[];
  refreshTypes: () => Promise<void>;
  logout: () => Promise<void>;
}) {
  const [sources, setSources] = useState<Source[]>([]),
    [message, setMessage] = useState(""),
    [kind, setKind] = useState("garmin"),
    [token, setToken] = useState(""),
    [label, setLabel] = useState("Garmin Connect"),
    [entity, setEntity] = useState(""),
    [entities, setEntities] = useState<{ id: string; unit: string }[]>([]),
    [start, setStart] = useState(
      localDate(new Date(Date.now() - 6 * 86400000)),
    ),
    [interval, setInterval] = useState(360);
  const [name, setName] = useState(""),
    [fields, setFields] = useState<Field[]>([
      {
        key: "value",
        kind: "scale",
        label: labels.score,
        min: 1,
        max: 5,
        required: true,
      },
    ]),
    [typeKey, setTypeKey] = useState("");
  const [range, setRange] = useState(localDate()),
    [rotation, setRotation] = useState(""),
    [mapping, setMapping] = useState(""),
    [coverage, setCoverage] = useState<
      { dataset: string; day: string; count: number }[]
    >([]);
  const weather = kind === "weather" || kind === "air";
  async function load() {
    setSources(await api<Source[]>("/connections"));
  }
  useEffect(() => {
    load().catch((e) => setMessage(e.message));
    const id = window.setInterval(() => load().catch(() => {}), 15000);
    return () => window.clearInterval(id);
  }, []);
  async function act(work: () => Promise<unknown>, msg = labels.saved) {
    try {
      await work();
      await load();
      setMessage(msg);
    } catch (e) {
      setMessage((e as Error).message);
    }
  }
  const custom = types.filter(
    (t, i) =>
      t.builtIn === false && types.findIndex((v) => v.key === t.key) === i,
  );
  return (
    <>
      <header className="page-heading">
        <h1>{labels.settings}</h1>
      </header>
      {message && (
        <p role="status" className="notice">
          {message}
        </p>
      )}
      <section className="panel">
        <h2>{labels.dataSources}</h2>
        {!sources.length && <p className="muted">{labels.connectionHint}</p>}
        {sources.map((s) => (
          <details key={s.id}>
            <summary>
              {s.label} ·{" "}
              {s.paused
                ? labels.paused
                : s.lastError
                  ? labels.needsAttention
                  : s.lastSuccess
                    ? labels.active
                    : labels.queued}
            </summary>
            <p>
              {s.lastError ??
                (s.lastSuccess
                  ? labels.lastSuccess +
                    " " +
                    new Date(s.lastSuccess).toLocaleString("nl-NL")
                  : labels.initialSyncScheduled)}{" "}
              · {s.pending} {labels.openPeriods}
            </p>
            <label>
              {labels.recoveryDay}
              <input
                type="date"
                value={range}
                onChange={(e) => setRange(e.target.value)}
              />
            </label>
            <div className="actions">
              {s.kind !== "garmin-file" &&
                [s.paused ? "resume" : "pause", "sync"].map((action) => (
                  <button
                    key={action}
                    onClick={() =>
                      act(() =>
                        api("/connections/" + s.id + "/sync", "POST", {
                          action,
                          day: range,
                        }),
                      )
                    }
                  >
                    {action === "sync"
                      ? labels.fetchDay
                      : s.paused
                        ? labels.resume
                        : labels.pause}
                  </button>
                ))}
              <button
                onClick={() =>
                  act(
                    async () =>
                      setCoverage(
                        await api("/connections/" + s.id + "/coverage"),
                      ),
                    labels.coverageReceived,
                  )
                }
              >
                {labels.showCoverage}
              </button>
            </div>
            <button
              onClick={() => {
                if (
                  window.confirm(
                    labels.allSourceDataOf +
                      " " +
                      s.label +
                      (" " + labels.forSource + " ") +
                      range +
                      (" " + labels.confirmExclusion),
                  )
                )
                  act(
                    () => api("/deletions", "POST", { id: s.id, day: range }),
                    labels.sourceDayRemoved,
                  );
              }}
            >
              {labels.removeSelectedDay}
            </button>
            {s.kind !== "garmin-file" && (
              <>
                <label>
                  {labels.replaceKey}
                  <input
                    type="password"
                    autoComplete="new-password"
                    value={rotation}
                    onChange={(e) => setRotation(e.target.value)}
                  />
                </label>
                <button
                  disabled={!rotation}
                  onClick={() =>
                    act(async () => {
                      await api("/connections/" + s.id + "/sync", "POST", {
                        action: "rotate",
                        token: rotation,
                      });
                      setRotation("");
                    })
                  }
                >
                  {labels.saveKey}
                </button>
              </>
            )}
            {s.kind === "ha" && (
              <>
                <label className="check">
                  <input
                    type="checkbox"
                    checked={s.liveEnabled}
                    onChange={(event) => {
                      const action = event.target.checked
                        ? "live-on"
                        : "live-off";
                      void act(() =>
                        api("/connections/" + s.id + "/sync", "POST", {
                          action,
                        }),
                      );
                    }}
                  />
                  {labels.liveUpdates}
                </label>
                {s.liveEnabled && (
                  <p>
                    {s.paused
                      ? labels.paused
                      : ((
                          {
                            connected: labels.liveConnected,
                            connecting: labels.liveConnecting,
                            retrying: labels.liveRetrying,
                            credentials: labels.liveCredentials,
                          } as Record<string, string>
                        )[s.liveStatus] ?? labels.liveConnecting)}
                    {s.liveReceivedAt &&
                      " · " +
                        new Date(s.liveReceivedAt).toLocaleString("nl-NL")}
                  </p>
                )}
                <label>
                  {labels.renamedEntityId}
                  <input
                    value={mapping}
                    placeholder={s.entity}
                    onChange={(e) => setMapping(e.target.value)}
                  />
                </label>
                <button
                  onClick={() =>
                    act(() =>
                      api("/connections/" + s.id + "/sync", "POST", {
                        action: "rename",
                        entity: mapping,
                      }),
                    )
                  }
                >
                  {labels.reconnect}
                </button>
              </>
            )}
          </details>
        ))}
        {coverage.length > 0 && (
          <details open>
            <summary>{labels.datasetCoverage}</summary>
            <ul>
              {coverage.slice(0, 30).map((row) => (
                <li key={row.day + row.dataset}>
                  {row.day} · {row.dataset} · {row.count}{" "}
                  {labels.measurementsLower}
                </li>
              ))}
            </ul>
          </details>
        )}
        <details
          open={location.hash === "#connect-garmin" || undefined}
          id="connect-garmin"
        >
          <summary>{labels.connectSource}</summary>
          {kind.startsWith("garmin") && (
            <p>
              <a
                href="https://connect.garmin.com/app/settings/personalApiToken"
                target="_blank"
                rel="noreferrer"
              >
                {labels.createGarminKey}
              </a>
            </p>
          )}
          <form
            onSubmit={(e) => {
              e.preventDefault();
              act(async () => {
                await api("/connections", "POST", {
                  kind,
                  token,
                  label,
                  entity,
                  startDay: start,
                  intervalMinutes: interval,
                });
                setToken("");
              }, labels.sourceScheduled);
            }}
          >
            <label>
              {labels.source}
              <select
                value={kind}
                onChange={(e) => {
                  const k = e.target.value;
                  setKind(k);
                  setToken("");
                  setEntity(k === "garmin-extra" ? "summary" : "");
                  setEntities([]);
                  setLabel(
                    (
                      {
                        ha: labels.roomSensor,
                        weather: labels.weather,
                        air: labels.airQuality,
                        "garmin-extra": labels.extraGarmin,
                      } as Record<string, string>
                    )[k] ?? "Garmin Connect",
                  );
                  setInterval(k === "ha" ? 5 : 360);
                }}
              >
                <option value="garmin">{labels.garminRecovery}</option>
                <option value="garmin-extra">{labels.garminAdditional}</option>
                <option value="ha">{labels.homeAssistant}</option>
                <option value="weather">{labels.historicalWeather}</option>
                <option value="air">{labels.pollenAndAir}</option>
              </select>
            </label>
            <label>
              {labels.name}
              <input
                value={label}
                required
                onChange={(e) => setLabel(e.target.value)}
              />
            </label>
            {!weather && (
              <label>
                {labels.apiKeyOrToken}
                <input
                  type="password"
                  autoComplete="new-password"
                  required
                  value={token}
                  onChange={(e) => setToken(e.target.value)}
                />
              </label>
            )}
            {weather && (
              <label>
                {labels.weatherLocation}
                <input
                  required
                  placeholder={labels.coordinates}
                  value={entity}
                  onChange={(e) => setEntity(e.target.value)}
                />
                <small>{labels.locationDisclosure}</small>
              </label>
            )}
            {kind === "garmin-extra" && (
              <label>
                {labels.dataset}
                <select
                  value={entity}
                  onChange={(e) => setEntity(e.target.value)}
                >
                  {Object.entries({
                    summary: labels.dailyStepsStress,
                    weight: labels.weight,
                    vo2: labels.vo2max,
                    activities: labels.activitiesAndLoad,
                    battery: labels.bodyBattery,
                    spo2: labels.spo2,
                  }).map(([v, n]) => (
                    <option key={v} value={v}>
                      {n}
                    </option>
                  ))}
                </select>
              </label>
            )}
            {kind === "ha" && (
              <>
                <button
                  type="button"
                  onClick={() =>
                    act(
                      async () =>
                        setEntities(
                          await api("/connections/discover", "POST", { token }),
                        ),
                      labels.selectEntity,
                    )
                  }
                >
                  {labels.discoverEntities}
                </button>
                <label>
                  {labels.entityId}
                  <input
                    list="entities"
                    value={entity}
                    required
                    onChange={(e) => setEntity(e.target.value)}
                  />
                  <datalist id="entities">
                    {entities.map((s) => (
                      <option key={s.id} value={s.id}>
                        {s.unit}
                      </option>
                    ))}
                  </datalist>
                </label>
              </>
            )}
            <div className="pair">
              <label>
                {labels.historyFrom}
                <input
                  type="date"
                  value={start}
                  required
                  max={localDate()}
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
            <button className="primary">{labels.connect}</button>
          </form>
        </details>
      </section>
      <section className="panel">
        <h2>{labels.customEntryTypes}</h2>
        <details>
          <summary>{labels.editType}</summary>
          <form
            onSubmit={(e) => {
              e.preventDefault();
              act(async () => {
                const current = custom.find((t) => t.key === typeKey);
                await api("/entry-types", "POST", {
                  key:
                    typeKey ||
                    "custom_" + crypto.randomUUID().replaceAll("-", ""),
                  label: name,
                  version: (current?.version ?? 0) + 1,
                  fields,
                });
                await refreshTypes();
                setTypeKey("");
                setName("");
              });
            }}
          >
            <label>
              {labels.typeLabel}
              <select
                value={typeKey}
                onChange={(e) => {
                  const t = custom.find((t) => t.key === e.target.value);
                  setTypeKey(e.target.value);
                  setName(t?.label ?? "");
                  if (t) setFields(t.fields);
                }}
              >
                <option value="">{labels.newType}</option>
                {custom.map((t) => (
                  <option key={t.key} value={t.key}>
                    {t.label}
                  </option>
                ))}
              </select>
            </label>
            <label>
              {labels.name}
              <input
                required
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder={labels.exampleWorkload}
              />
            </label>
            {fields.map((f, i) => {
              const change = (v: Partial<Field>) =>
                setFields((old) =>
                  old.map((x, j) => (i === j ? { ...x, ...v } : x)),
                );
              return (
                <fieldset key={f.key}>
                  <label>
                    {labels.fieldName}
                    <input
                      required
                      value={f.label}
                      onChange={(e) => change({ label: e.target.value })}
                    />
                  </label>
                  <label>
                    {labels.inputLabel}
                    <select
                      value={f.kind}
                      onChange={(e) =>
                        change({
                          kind: e.target.value,
                          min: undefined,
                          max: undefined,
                        })
                      }
                    >
                      {Object.entries({
                        number: labels.amount,
                        scale: labels.scale,
                        choice: labels.choice,
                        text: labels.text,
                        bool: labels.yesNo,
                        date: labels.date,
                        time: labels.time,
                      }).map(([v, n]) => (
                        <option key={v} value={v}>
                          {n}
                        </option>
                      ))}
                    </select>
                  </label>
                  {f.kind === "choice" && (
                    <label>
                      {labels.commaOptions}
                      <input
                        required
                        value={f.options?.join(",") ?? ""}
                        onChange={(e) =>
                          change({ options: e.target.value.split(",") })
                        }
                      />
                    </label>
                  )}
                  {["scale", "number"].includes(f.kind) && (
                    <div className="pair">
                      <label>
                        {labels.minimum}
                        <input
                          type="number"
                          value={f.min ?? ""}
                          onChange={(e) =>
                            change({
                              min:
                                e.target.value === ""
                                  ? undefined
                                  : +e.target.value,
                            })
                          }
                        />
                      </label>
                      <label>
                        {labels.maximum}
                        <input
                          type="number"
                          value={f.max ?? ""}
                          onChange={(e) =>
                            change({
                              max:
                                e.target.value === ""
                                  ? undefined
                                  : +e.target.value,
                            })
                          }
                        />
                      </label>
                    </div>
                  )}
                  <label className="check">
                    <input
                      type="checkbox"
                      checked={!!f.required}
                      onChange={(e) => change({ required: e.target.checked })}
                    />
                    {labels.requiredField}
                  </label>
                </fieldset>
              );
            })}
            <div className="actions">
              <button
                type="button"
                onClick={() =>
                  setFields([
                    ...fields,
                    {
                      key: "v" + crypto.randomUUID().slice(0, 8),
                      label: "",
                      kind: "text",
                    },
                  ])
                }
              >
                {labels.addField}
              </button>
              <button className="primary">{labels.saveType}</button>
            </div>
          </form>
        </details>
      </section>
      <section className="panel">
        <h2>{labels.myData}</h2>
        <div className="actions">
          <a className="button" href="/api/v1/archive" download>
            {labels.downloadCsv}
          </a>
          <a className="button" href="/api/v1/export" download>
            JSON
          </a>
          <button onClick={() => act(logout)}>{labels.signOut}</button>
        </div>
        <details>
          <summary>{labels.restoreIntoEmpty}</summary>
          <label>
            {labels.archiveFile}
            <input
              type="file"
              accept=".zip"
              onChange={(e) => {
                const file = e.target.files?.[0];
                if (!file) return;
                act(async () => {
                  const r = await fetch("/api/v1/archive/import", {
                    method: "POST",
                    headers: {
                      "X-Life-Request": "1",
                      "Content-Type": "application/zip",
                    },
                    body: file,
                  });
                  if (!r.ok) throw new Error((await r.json()).error);
                  await refreshTypes();
                }, labels.archiveRestored);
              }}
            />
          </label>
        </details>
      </section>
      <GarminFileImport onImport={load} />
      <ReportShare />
    </>
  );
}
