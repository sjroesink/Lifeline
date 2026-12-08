import labels from "./locales/nl.json";
import { useEffect, useState } from "react";
import {
  EntryType,
  Field,
  fieldDefaults,
  api,
  ownerApi,
  writeHeaders,
  requireData,
  type SourceStatus,
  type Values,
  dayShift,
  localDate,
} from "./data";
import { ReportShare } from "./ReportShare";
import { McpRawAccess } from "./McpRawAccess";
import { BackupStatusPanel } from "./BackupStatusPanel";
import { JournalExport } from "./JournalExport";
import { MeasurementExport } from "./MeasurementExport";
import { SourceCoverage } from "./SourceCoverage";
import { GarminAccount } from "./GarminAccount";
import { GarminFileImport } from "./GarminFiles";
import { GoogleTimelineImport } from "./GoogleTimeline";
import { MobileDevices } from "./MobileDevices";
import { HomeFieldSelector, homeFields, mainState } from "./HomeFieldSelector";
import { HomeAccount } from "./HomeAccount";
import { HomeEntityMapping } from "./HomeEntityMapping";
import { RouteManager } from "./RouteManager";
import { ScreenErasure } from "./ScreenTime";
import { InputFields, Modal } from "./JournalForm";
const initialCustomFields: Field[] = [
  { key: "value", kind: "scale", label: labels.score, min: 1, max: 5, required: true },
];
type Source = SourceStatus;
function RefreshInterval({
  source,
  act,
}: {
  source: Source;
  act: (work: () => Promise<unknown>) => Promise<void>;
}) {
  const [minutes, setMinutes] = useState(String(source.intervalMinutes));
  const [busy, setBusy] = useState(false);
  return (
    <form
      onSubmit={async (event) => {
        event.preventDefault();
        setBusy(true);
        try {
          await act(() =>
            ownerApi.PUT("/api/v1/connections/{id}/interval", {
              params: { path: { id: source.id }, header: writeHeaders },
              body: {
                minutes: Number(minutes),
                expectedMinutes: source.intervalMinutes,
              },
            }),
          );
        } finally {
          setBusy(false);
        }
      }}
    >
      <label>
        {labels.intervalMinutes}
        <input
          type="number"
          min={1}
          max={10080}
          step={1}
          required
          value={minutes}
          disabled={busy}
          onChange={(event) => setMinutes(event.target.value)}
        />
      </label>
      {source.kind === "ha" && <p>{labels.homeIntervalMethod}</p>}
      <button
        disabled={
          busy || !minutes || Number(minutes) === source.intervalMinutes
        }
      >
        {labels.saveInterval}
      </button>
    </form>
  );
}

function EarlierHistory({
  source,
  reload,
}: {
  source: Source;
  reload: () => Promise<void>;
}) {
  const [from, setFrom] = useState("");
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const days = (Date.parse(source.startDay) - Date.parse(from)) / 86400000;
  return (
    <details>
      <summary>{labels.extendHistory}</summary>
      <p>
        {labels.currentHistoryStart} <time>{source.startDay}</time>
      </p>
      <form
        onSubmit={async (event) => {
          event.preventDefault();
          if (!(days > 0) || busy) return;
          setBusy(true);
          setError("");
          setNotice("");
          try {
            const result = await api<{ startDay: string; queued: number }>(
              "/connections/" + source.id + "/sync",
              "POST",
              { action: "extend-history", from },
            );
            setNotice(
              labels.extendedHistoryResult
                .replace("{date}", result.startDay)
                .replace("{count}", String(result.queued)),
            );
            setFrom("");
            await reload();
          } catch (reason) {
            setError((reason as Error).message);
          } finally {
            setBusy(false);
          }
        }}
      >
        <label>
          {labels.earlierStartDate}
          <input
            type="date"
            min="1990-01-01"
            max={dayShift(source.startDay, -1)}
            required
            value={from}
            disabled={busy}
            onChange={(event) => {
              setFrom(event.target.value);
              setNotice("");
              setError("");
            }}
          />
        </label>
        {days > 0 && (
          <p>{labels.earlierHistoryDays.replace("{count}", String(days))}</p>
        )}
        {source.paused && <p>{labels.earlierHistoryPaused}</p>}
        <button disabled={busy || !(days > 0)}>{labels.scheduleHistory}</button>
      </form>
      {notice && <p role="status">{notice}</p>}
      {error && <p role="alert">{error}</p>}
    </details>
  );
}
export function Manage({
  zone,
  types,
  refreshTypes,
  logout,
  openDay,
}: {
  zone: string;
  types: EntryType[];
  refreshTypes: () => Promise<void>;
  logout: () => Promise<void>;
  openDay: (day: string) => void;
}) {
  const today = localDate(new Date(), zone);
  const [sources, setSources] = useState<Source[]>([]),
    [message, setMessage] = useState(""),
    [kind, setKind] = useState("ha"),
    [token, setToken] = useState(""),
    [label, setLabel] = useState<string>(labels.roomSensor),
    [entity, setEntity] = useState(""),
    [homeSelection, setHomeSelection] = useState(mainState),
    [entities, setEntities] = useState<{ id: string; unit: string | null }[]>([]),
    [start, setStart] = useState(() => dayShift(today, -6)),
    [interval, setInterval] = useState(5);
  const [name, setName] = useState(""),
    [fields, setFields] = useState<Field[]>(initialCustomFields),
    [typeKey, setTypeKey] = useState(""),
    [typeVersion, setTypeVersion] = useState(0),
    [preview, setPreview] = useState<Values | null>(null);
  const [range, setRange] = useState(today),
    [rotation, setRotation] = useState(""),
    [coverageSource, setCoverageSource] = useState("");
  const [homeConfigured, setHomeConfigured] = useState(false);
  const weather = kind === "weather" || kind === "air";
  async function load() {
    setSources(requireData(await ownerApi.GET("/api/v1/connections")));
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
      <MobileDevices />
      <RouteManager today={today} openDay={openDay} />
      <ScreenErasure today={today} zone={zone} />
      {message && (
        <p role="status" className="notice">
          {message}
        </p>
      )}
      <section className="panel">
        <h2>{labels.dataSources}</h2>
        <GarminAccount sources={sources} reload={load} today={today} />
        <HomeAccount configured={homeConfigured} change={setHomeConfigured} />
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
                    : s.waitingForArchive > 0 && s.pending === 0
                      ? labels.weatherArchivePending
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
            {s.kind === "weather" && (
              <p className="muted">
                {labels.weatherArchiveLag}{" "}
                {s.waitingForArchive > 0 && labels.weatherArchiveWaitingDays.replace("{days}", String(s.waitingForArchive))}
              </p>
            )}
            {s.kind === "air" && (
              <p className="muted">
                {labels.airHistoryAvailability}{" "}
                <a href="https://open-meteo.com/en/docs/air-quality-api#citation">{labels.airDataAttribution}</a>
              </p>
            )}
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
                aria-expanded={coverageSource === s.id}
                onClick={() =>
                  setCoverageSource(coverageSource === s.id ? "" : s.id)
                }
              >
                {labels.showCoverage}
              </button>
            </div>
            {coverageSource === s.id && (
              <SourceCoverage
                key={s.id}
                source={s.id}
                kind={s.kind}
                today={today}
                nextRun={s.nextRun}
              />
            )}
            {s.kind !== "garmin-file" && (
              <>
                <RefreshInterval key={s.intervalMinutes} source={s} act={act} />
                <EarlierHistory source={s} reload={load} />
              </>
            )}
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
                  act(async () => {
                    await api("/deletions", "POST", { id: s.id, day: range });
                    setCoverageSource((current) =>
                      current === s.id ? "" : current,
                    );
                  }, labels.sourceDayRemoved);
              }}
            >
              {labels.removeSelectedDay}
            </button>
            {s.kind === "ha" && (
              <>
                <p>{s.entity} · {s.attribute ?? labels.homeMainState}
                  {s.unitAttribute && ` · ${s.unitAttribute}`}{s.fixedUnit && ` · ${s.fixedUnit}`}
                </p>
                {s.sharedHomeCredential && homeConfigured ? <p>{labels.homeSourceUsesSharedToken}</p> : <>
                  <label>
                    {labels.replaceKey}
                    <input type="password" autoComplete="new-password" value={rotation}
                      onChange={(e) => setRotation(e.target.value)} />
                  </label>
                  <button disabled={!rotation} onClick={() => act(async () => {
                    await api("/connections/" + s.id + "/sync", "POST", { action: "rotate", token: rotation });
                    setRotation("");
                  })}>{labels.saveKey}</button>
                  {homeConfigured && <button type="button" onClick={() => void act(() =>
                    api("/connections/" + s.id + "/sync", "POST", { action: "use-home-account" }))}>
                    {labels.homeSourceUseSharedToken}
                  </button>}
                </>}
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
                <HomeEntityMapping key={s.entity} source={s} zone={zone} reload={load} />
              </>
            )}
          </details>
        ))}
        <details>
          <summary>{labels.connectOtherSource}</summary>
          <form
            onSubmit={(e) => {
              e.preventDefault();
              act(async () => {
                await api("/connections", "POST", {
                  kind,
                  token: kind === "ha" && homeConfigured ? undefined : token,
                  label,
                  entity,
                  ...(kind === "ha" ? homeFields(homeSelection) : {}),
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
                  setEntity("");
                  setHomeSelection(mainState);
                  setEntities([]);
                  setLabel(
                    (
                      {
                        ha: labels.roomSensor,
                        weather: labels.weather,
                        air: labels.airQuality,
                      } as Record<string, string>
                    )[k] ?? labels.roomSensor,
                  );
                  setInterval(k === "ha" ? 5 : 360);
                }}
              >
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
            {!weather && !homeConfigured && (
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
            {kind === "ha" && (
              <>
                {homeConfigured && <p>{labels.homeSourceUsesSharedToken}</p>}
                <button
                  type="button"
                  disabled={!homeConfigured && !token.trim()}
                  onClick={() =>
                    act(
                      async () =>
                        setEntities(
                          requireData(await ownerApi.POST("/api/v1/connections/discover", {
                            params: { header: writeHeaders }, body: { token: homeConfigured ? null : token },
                          })),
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
                    onChange={(e) => { setEntity(e.target.value); setHomeSelection(mainState); }}
                  />
                  <datalist id="entities">
                    {entities.map((s) => (
                      <option key={s.id} value={s.id}>
                        {s.unit}
                      </option>
                    ))}
                  </datalist>
                </label>
                <HomeFieldSelector entity={entity} token={homeConfigured ? null : token} selection={homeSelection} change={setHomeSelection} />
              </>
            )}
            <div className="pair">
              <label>
                {labels.historyFrom}
                <input
                  type="date"
                  value={start}
                  required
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
                await api("/entry-types", "POST", {
                  key:
                    typeKey ||
                    "custom_" + crypto.randomUUID().replaceAll("-", ""),
                  label: name,
                  version: typeVersion + 1,
                  fields,
                });
                await refreshTypes();
                setTypeKey("");
                setName("");
                setFields(initialCustomFields);
                setTypeVersion(0);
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
                  setFields(t?.fields ?? initialCustomFields);
                  setTypeVersion(t?.version ?? 0);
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
                maxLength={100}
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
                <fieldset key={typeKey + "." + typeVersion + "." + f.key}>
                  <label>
                    {labels.fieldName}
                    <input
                      required
                      value={f.label}
                      maxLength={100}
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
                          options: undefined,
                          unit: undefined,
                          defaultValue: undefined,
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
                        onChange={(e) => {
                          const options = e.target.value.split(",");
                          change({ options, defaultValue: options.includes(String(f.defaultValue)) ? f.defaultValue : undefined });
                        }}
                      />
                    </label>
                  )}
                  {["scale", "number"].includes(f.kind) && (
                    <>
                    <label>{labels.fieldUnit}
                      <input value={f.unit ?? ""} onChange={(e) => change({ unit: e.target.value || undefined, defaultValue: undefined })} />
                    </label>
                    <div className="pair">
                      <label>
                        {labels.minimum}
                        <input
                          type="number"
                          value={f.min ?? ""}
                          max={f.max ?? undefined}
                          step={f.kind === "scale" ? 1 : "any"}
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
                          min={f.min ?? undefined}
                          step={f.kind === "scale" ? 1 : "any"}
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
                    </>
                  )}
                  <label className="check">
                    <input
                      type="checkbox"
                      checked={!!f.required}
                      onChange={(e) => change({ required: e.target.checked })}
                    />
                    {labels.requiredField}
                  </label>
                  <InputFields
                    type={{ key: typeKey, fields: [{ ...f, label: labels.fieldDefault, required: false }] }}
                    zone={zone}
                    values={fieldDefaults([f])}
                    fieldValue={(_, value) => {
                      if (typeof value !== "object") change({ defaultValue: value === "" ? undefined : value });
                    }}
                  />
                  {fields.length > 1 && <button type="button" onClick={() => setFields(fields.filter((_, n) => n !== i))}>
                    {labels.removeTypeField}
                  </button>}
                </fieldset>
              );
            })}
            <div className="actions">
              <button
                type="button"
                disabled={fields.length >= 24}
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
              <button type="button" onClick={(event) => {
                if (event.currentTarget.form?.reportValidity()) setPreview(fieldDefaults(fields));
              }}>{labels.previewEntryType}</button>
              <button className="primary">{labels.saveType}</button>
            </div>
          </form>
        </details>
        {preview && <Modal title={labels.previewEntryType} onClose={() => setPreview(null)}>
          <h3>{name}</h3>
          <InputFields type={{ key: typeKey || "preview", fields }}
            zone={zone} values={preview} fieldValue={(key, value) => setPreview({ ...preview, [key]: value })} />
          <button onClick={() => setPreview(null)}>{labels.backToTypeEditor}</button>
        </Modal>}
      </section>
      <section className="panel">
        <h2>{labels.myData}</h2>
        <BackupStatusPanel zone={zone} />
        <div className="actions">
          <a className="button" href="/api/v1/archive" download>
            {labels.downloadCsv}
          </a>
          <a className="button" href="/api/v1/export" download>
            {labels.normalizedExport}
          </a>
          <button onClick={() => act(logout)}>{labels.signOut}</button>
        </div>
        <JournalExport today={today} zone={zone} />
        <MeasurementExport zone={zone} />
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
      <GoogleTimelineImport openDay={openDay} />
      <ReportShare sources={sources} types={types} today={today} />
      <McpRawAccess />
    </>
  );
}
