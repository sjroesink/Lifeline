import labels from "./locales/nl.json";
import React, { useCallback, useEffect, useRef, useState } from "react";
import { Temporal } from "@js-temporal/polyfill";
import { createRoot } from "react-dom/client";
import "@fontsource-variable/dm-sans/wght.css";
import "@fontsource/andika/latin-400.css";
import {
  Day,
  Entry,
  EntryType,
  Favorite,
  RecipeBatch,
  Waiting,
  RequestError,
  QueueStorageError,
  api,
  ownerApi,
  writeHeaders,
  readSession,
  correctEntry,
  entryRevision,
  requireData,
  dayShift,
  duration,
  flush,
  initialFavorites,
  localDate,
  pending,
  pendingCount,
  put,
  revisePending,
  summary,
  time,
} from "./data";
import { Edit, EntryList, JournalForm, Modal } from "./JournalForm";
import { occursOnDay } from "./journalDay";
import {
  deviceZone,
  editableZone,
  momentAt,
  momentFromWall,
} from "./EntryMoment";
import { Manage } from "./Manage";
import { Insights } from "./Insights";
import { Series } from "./Series";
import { JournalFinder } from "./JournalFinder";
import { RecipeServing } from "./RecipeServing";
import { RecipeLibrary } from "./RecipeLibrary";
import { DayActivities } from "./GarminFiles";
import { LocationTimeline } from "./LocationTimeline";
import { NightSensorHistory, nightTime } from "./NightSensorHistory";
import { MissingNightHrv } from "./MissingNightHrv";
import { SleepCorrection } from "./SleepCorrection";
import { prepareRepeat } from "./repeatedEntry";
import { AssistantInput } from "./AssistantInput";
import "./style.css";

type Page = "today" | "timeline" | "insights" | "settings";
const nav: Page[] = ["today", "timeline", "insights", "settings"];
function saved<T>(key: string, fallback: T): T {
  try {
    return (
      JSON.parse(localStorage.getItem("daglicht." + key) ?? "null") ?? fallback
    );
  } catch {
    return fallback;
  }
}
function remember(key: string, value: unknown) {
  localStorage.setItem("daglicht." + key, JSON.stringify(value));
}
function Brand() {
  return (
    <div className="brand">
      <i aria-hidden="true">◒</i> {labels.brand}
    </div>
  );
}
function App() {
  const [auth, setAuth] = useState<"wait" | "login" | "owner">("wait"),
    [page, setPage] = useState<Page>(() =>
      location.hash === "#connect-garmin" ? "settings" : "today",
    ),
    [zone, setZone] = useState(saved("zone", "Europe/Amsterdam"));
  const [day, setDay] = useState(localDate(new Date(), zone)),
    [nightSource, setNightSource] = useState(""),
    [data, setData] = useState<Day | null>(null),
    [entries, setEntries] = useState<Entry[]>([]),
    [types, setTypes] = useState<EntryType[]>(saved("types", []));
  const [outbox, setOutbox] = useState<Waiting[]>([]),
    [favorites, setFavorites] = useState<Favorite[]>(
      saved("favorites", initialFavorites),
    ),
    [editing, setEditing] = useState<Edit | null>(null),
    [night, setNight] = useState(false);
  const [message, setMessage] = useState(""),
    [sourceError, setSourceError] = useState(""),
    [online, setOnline] = useState(navigator.onLine),
    [password, setPassword] = useState(""),
    [busy, setBusy] = useState(false);
  const [last, setLast] = useState<Entry | null>(null),
    [queueOpen, setQueueOpen] = useState(false);
  const [serving, setServing] = useState<RecipeBatch | null>(null);
  const [recipeLibrary, setRecipeLibrary] = useState(false);
  const [loginQueueCount, setLoginQueueCount] = useState(0);
  const counter = useRef(0),
    quickBusy = useRef(false);
  const refreshTypes = useCallback(async () => {
    const t = await api<EntryType[]>("/entry-types");
    setTypes(t);
    remember("types", t);
  }, []);
  const load = useCallback(async () => {
    const request = ++counter.current;
    setOutbox(await pending());
    if (!navigator.onLine) return;
    try {
      await flush();
      const [d, j] = await Promise.all([
        api<Day>(
          "/days/" +
            day +
            (nightSource ? "?source=" + encodeURIComponent(nightSource) : ""),
        ),
        api<Entry[]>("/entries?includeOngoing=true&day=" + day),
      ]);
      if (request === counter.current) {
        setData(d);
        if (
          nightSource &&
          !d.sources?.some((source) => source.id === nightSource)
        ) {
          setNightSource("");
          setMessage(labels.nightSourceUnavailable);
        }
        setEntries(j);
        setSourceError("");
        setOnline(true);
      }
    } catch (e) {
      if (request === counter.current) {
        if (e instanceof RequestError && e.status === 401)
          setSourceError(labels.loginToSync);
        else
          setSourceError(
            e instanceof RequestError ? e.message : labels.serverUnreachable,
          );
      }
    } finally {
      if (request === counter.current) setOutbox(await pending());
    }
  }, [day, nightSource]);
  useEffect(() => {
    readSession()
      .then((s) => {
        setZone(s.zone);
        remember("zone", s.zone);
        setAuth("owner");
      })
      .catch((e) => {
        setAuth(
          !(e instanceof RequestError) && saved("trusted", false)
            ? "owner"
            : "login",
        );
      });
  }, []);
  useEffect(() => {
    if (auth !== "login") return;
    let active = true;
    pendingCount()
      .then((count) => {
        if (active) setLoginQueueCount(count);
      })
      .catch(() => {
        if (active) setLoginQueueCount(0);
      });
    return () => {
      active = false;
    };
  }, [auth]);
  useEffect(() => {
    if (auth !== "owner") return;
    if (navigator.onLine) refreshTypes().catch((e) => setMessage(e.message));
    function updated() {
      setOnline(navigator.onLine);
      load().catch((e) => setMessage(e.message));
    }
    updated();
    window.addEventListener("online", updated);
    window.addEventListener("offline", updated);
    window.addEventListener("focus", updated);
    const id = window.setInterval(updated, 45000);
    return () => {
      counter.current++;
      window.removeEventListener("online", updated);
      window.removeEventListener("offline", updated);
      window.removeEventListener("focus", updated);
      clearInterval(id);
    };
  }, [auth, load, refreshTypes]);
  function pickDay(d: string) {
    if (!d || d === day) return;
    setDay(d);
    setNightSource("");
    setData(null);
    setEntries([]);
  }
  async function receipt(original: Entry) {
    if (!navigator.onLine) throw new Error(labels.verifyReceipt);
    const result = requireData(
      await ownerApi.POST("/api/v1/entries/{id}/receipt", {
        params: { path: { id: original.id }, header: writeHeaders },
        body: original,
      }),
    );
    return result.version;
  }
  function refreshJournal() {
    void load().catch((e) => setSourceError(e.message));
  }
  async function save(entry: Entry) {
    const original = editing?.entry;
    let correctedVersion: number | undefined;
    if (entry.version) {
      await correctEntry(entry, entry.version);
      correctedVersion = entry.version;
    } else if (original?.id === entry.id) {
      if (
        !(await revisePending(entry.id, editing?.queueRevision ?? 1, entry))
      ) {
        const version = await receipt(original);
        const update = {
          ...entry,
          photo: original.photo === entry.photo ? undefined : entry.photo,
          removePhoto: original.photo && !entry.photo ? true : undefined,
        };
        await correctEntry(update, version);
        correctedVersion = version;
      }
    } else {
      await put({ entry, attempted: false });
    }
    if (correctedVersion !== undefined) {
      // The server advances a successful correction's revision by one.
      const version = correctedVersion + 1;
      const saved: Entry = {
        ...entry,
        version,
        hasPhoto: !!entry.photo || (!!original?.hasPhoto && !entry.removePhoto),
        photo: undefined,
        removePhoto: undefined,
      };
      setEntries((previous) => {
        const current = previous.find((item) => item.id === saved.id);
        if ((current?.version ?? 0) >= version) return previous;
        const remaining = previous.filter((item) => item.id !== saved.id);
        return occursOnDay(saved, day, zone) ? [...remaining, saved] : remaining;
      });
    }
    setLast(original?.id === entry.id ? null : entry);
    setMessage(
      original?.id === entry.id ? labels.entryUpdated : labels.entrySaved,
    );
    refreshJournal();
  }
  async function drop(entry: Entry, revision = 1) {
    if (entry.version || !(await revisePending(entry.id, revision, null)))
      await ownerApi.DELETE("/api/v1/entries/{id}", {
        params: entryRevision(
          entry.id,
          entry.version ?? (await receipt(entry)),
        ),
      });
    setLast(null);
    setMessage(labels.entryDeleted);
    refreshJournal();
  }
  async function quick(fav: Favorite) {
    if (quickBusy.current) return;
    const prepared = prepareRepeat(types, fav);
    if (!prepared) {
      setMessage(labels.openOnceOnline);
      return;
    }
    const { type, values, review, incomplete } = prepared;
    if (review || incomplete) {
      setEditing({
        type: type.key,
        values,
        favoriteName: fav.name,
        reviewType: review,
        ...currentMoment(),
      });
      return;
    }
    quickBusy.current = true;
    const now = new Date();
    const entry: Entry = {
      id: crypto.randomUUID(),
      recordedAt: now.toISOString(),
      observedAt: now.toISOString(),
      zone: deviceZone(),
      type: fav.type,
      typeVersion: type.version,
      values,
    };
    try {
      await save(entry);
    } catch (e) {
      setLast(null);
      if (e instanceof QueueStorageError) {
        setMessage("");
        setEditing({
          type: type.key,
          values: entry.values,
          unsaved: entry,
          zone: entry.zone,
          moment: momentAt(entry.observedAt, entry.zone),
          saveError: e.message,
        });
      } else setMessage((e as Error).message);
    } finally {
      quickBusy.current = false;
    }
  }
  function openEntry(e: Entry) {
    const waiting = outbox.find((q) => q.entry.id === e.id);
    if (waiting?.attempted && !waiting.error) {
      setQueueOpen(true);
      return;
    }
    const editZone = editableZone(e.zone);
    setEditing({
      type: e.type,
      values: { ...e.values },
      zone: editZone,
      moment: momentAt(e.observedAt, editZone),
      entry: e,
      queueRevision: waiting?.revision ?? 1,
    });
  }
  async function logout() {
    if ((await pending()).length) throw new Error(labels.syncBeforeLogout);
    await ownerApi.POST("/api/v1/logout", { params: { header: writeHeaders } });
    for (const k of ["types", "trusted", "zone", "favorites"])
      localStorage.removeItem("daglicht." + k);
    setEntries([]);
    setData(null);
    setNightSource("");
    setTypes([]);
    setFavorites(initialFavorites);
    setLast(null);
    setPage("today");
    setAuth("login");
    setMessage("");
  }
  const waiting = new Set(outbox.map((x) => x.entry.id));
  const shown = [
    ...entries.filter(entry => !waiting.has(entry.id)),
    ...outbox.map(item => item.entry).filter(entry => occursOnDay(entry, day, zone)),
  ].sort((a, b) => Temporal.Instant.compare(b.observedAt, a.observedAt));
  function currentMoment(clockZone = deviceZone()) {
    return {
      zone: clockZone,
      moment: momentAt(new Date().toISOString(), clockZone),
    };
  }
  function newEntry() {
    const clock = currentMoment(page === "timeline" ? zone : deviceZone());
    if (page === "timeline" && clock.moment.wall.slice(0, 10) !== day)
      clock.moment = momentFromWall(
        day + clock.moment.wall.slice(10),
        clock.zone,
      );
    setEditing({
      type: "note",
      values: {},
      ...clock,
    });
  }
  const list = (
    <EntryList
      day={day}
      entries={shown}
      types={types}
      pendingIds={waiting}
      zone={zone}
      onOpen={openEntry}
      onServe={(entry) => {
        if (Array.isArray(entry.values.ingredients))
          setServing({
            entryId: entry.id,
            name: String(entry.values.name),
            batchServings: Number(entry.values.servings),
            ingredients: entry.values.ingredients,
          });
      }}
      onRepeat={(e) => {
        const prepared = prepareRepeat(types, e);
        if (!prepared) { setMessage(labels.openOnceOnline); return; }
        setEditing({
          type: e.type,
          values: prepared.values,
          reviewType: prepared.review,
          ...currentMoment(),
        });
      }}
    />
  );
  if (auth === "wait")
    return (
      <main>
        <Brand />
        <p>{labels.openingJournal}</p>
      </main>
    );
  if (auth === "login")
    return (
      <main className="login">
        <div className="login-art" aria-hidden="true">
          <div className="orb" />
          <div className="ridge" />
        </div>
        <section>
          <Brand />
          <h1>{labels.openJournal}</h1>
          {loginQueueCount > 0 && (
            <p role="status">
              {labels.pendingAtLogin} {loginQueueCount}
            </p>
          )}
          <form
            onSubmit={async (e) => {
              e.preventDefault();
              setBusy(true);
              try {
                await ownerApi.POST("/api/v1/login", {
                  params: { header: writeHeaders },
                  body: { password },
                });
                const s = await readSession();
                setZone(s.zone);
                remember("zone", s.zone);
                remember("trusted", true);
                setPassword("");
                setMessage("");
                setAuth("owner");
              } catch (err) {
                setMessage(
                  err instanceof RequestError && err.status === 401
                    ? labels.unknownPassword
                    : (err as Error).message,
                );
              } finally {
                setBusy(false);
              }
            }}
          >
            <label>
              {labels.ownerPassword}
              <input
                type="password"
                autoComplete="current-password"
                required
                value={password}
                onChange={(e) => setPassword(e.target.value)}
              />
            </label>
            <p className="muted">{labels.trustedDeviceHint}</p>
            <button disabled={busy} className="primary">
              {labels.signIn}
            </button>
          </form>
          {message && <p role="alert">{message}</p>}
        </section>
      </main>
    );
  const n = data?.night;
  const recoverySources = data?.sources ?? [];
  const recoverySource = recoverySources.find(
    (source) => source.id === n?.sourceId,
  );
  return (
    <div className="app">
      <aside>
        <Brand />
        <nav aria-label={labels.mainNavigation}>
          {nav.map((p, i) => (
            <button
              key={p}
              aria-current={page === p ? "page" : undefined}
              onClick={() => {
                setPage(p);
                if (p === "today") pickDay(localDate(new Date(), zone));
              }}
            >
              <span aria-hidden="true">{["◉", "≡", "▥", "⚙"][i]}</span>
              {labels[p]}
            </button>
          ))}
        </nav>
        <div className="connection">
          <i className={online ? "dot" : "dot off"} />
          {online ? labels.onDevice : labels.offline}
        </div>
      </aside>
      <main className="workspace">
        <header className="mast">
          <span>{labels.personalJournal}</span>
          <button className="subtle" onClick={() => setQueueOpen(true)}>
            {outbox.length
              ? outbox.length + (" " + labels.deviceCount)
              : labels.queue}
          </button>
        </header>
        {sourceError && (
          <div className="notice" role="status">
            {sourceError}{" "}
            {sourceError.startsWith(labels.loginPrefix) && (
              <button onClick={() => setAuth("login")}>{labels.signIn}</button>
            )}
          </div>
        )}
        {message && (
          <div role="status" className="notice">
            {message}{" "}
            {last && (
              <button
                onClick={() => drop(last).catch((e) => setMessage(e.message))}
              >
                {labels.undo}
              </button>
            )}
            <button
              aria-label={labels.dismiss}
              onClick={() => {
                setMessage("");
                setLast(null);
              }}
            >
              ×
            </button>
          </div>
        )}
        {page === "today" && (
          <>
            <header className="page-heading">
              <div>
                <p className="dateline">
                  {new Date(day + "T12:00:00").toLocaleDateString("nl-NL", {
                    weekday: "long",
                    day: "numeric",
                    month: "long",
                    year: "numeric",
                  })}
                </p>
                <h1>{labels.today}</h1>
              </div>
              <button className="primary" onClick={newEntry}>
                {labels.addEntry}
              </button>
            </header>
            <section className="night">
              <div className="night-art" aria-hidden="true">
                <div className="orb" />
                <div className="ridge" />
              </div>
              <div className="night-body">
                <p className="dateline">{labels.sleepAndRecovery}</p>
                <h2>{labels.lastNight}</h2>
                {recoverySources.length > 1 && (
                  <label>
                    {labels.nightSource}
                    <select
                      value={n?.sourceId ?? ""}
                      onChange={(event) => setNightSource(event.target.value)}
                    >
                      <option value="">{labels.chooseNightSource}</option>
                      {recoverySources.map((s) => (
                        <option key={s.id} value={s.id}>
                          {s.label}
                        </option>
                      ))}
                    </select>
                  </label>
                )}
                <p>
                  {n?.startAt && n.endAt
                    ? time(n.startAt, zone) + " – " + time(n.endAt, zone)
                    : labels.unknownSleepWindow}
                </p>
                <div className="night-stats">
                  <div>
                    <small>{labels.sleepDuration}</small>
                    <strong>{duration(n?.seconds)}</strong>
                    {n?.durationCorrected && <small>{labels.ownerCorrected}</small>}
                  </div>
                  <div>
                    <small>{labels.nightHrv}</small>
                    {n && n.hrv == null && data?.hrvSource ? (
                      <MissingNightHrv key={n.day + data.hrvSource.id} source={data.hrvSource} day={n.day} zone={zone} />
                    ) : <strong>{n?.hrv ?? "—"} {n?.hrv != null && <em>ms</em>}</strong>}
                  </div>
                  <div>
                    <small>{labels.restingHeartRate}</small>
                    <strong>
                      {n?.restingHeart ?? "—"} <em>bpm</em>
                    </strong>
                  </div>
                </div>
                <button onClick={() => setNight(true)}>
                  {labels.viewNight} <span>↗</span>
                </button>
                {data?.hrvSource === null && !n?.sourceId && !recoverySources.length && (
                  <button onClick={() => {
                    location.hash = "connect-garmin";
                    setPage("settings");
                  }}>{labels.connectGarminRecovery}</button>
                )}
              </div>
            </section>
            <section>
              <div className="section-head">
                <h2>{labels.quickAdd}</h2>
                <button className="subtle" onClick={newEntry}>
                  {labels.allTypes}
                </button>
              </div>
              <div className="favorites">
                {favorites.map((f, i) => (
                  <button key={i} onClick={() => quick(f)}>
                    <span className={"glyph g" + (i % 4)} aria-hidden="true">
                      {(
                        {
                          coffee: "☕",
                          alcohol: "◔",
                          energy: "ϟ",
                          headache: "≈",
                        } as Record<string, string>
                      )[f.type] ?? "＋"}
                    </span>
                    <b>{f.name}</b>
                    <span className="plus">＋</span>
                  </button>
                ))}
              </div>
              <button onClick={() => setRecipeLibrary(true)}>
                {labels.myRecipes}
              </button>
            </section>
            <section className="panel">
              <div className="section-head">
                <h2>{labels.todaysEntries}</h2>
                <button className="subtle" onClick={() => setPage("timeline")}>
                  {labels.openTimeline}
                </button>
              </div>
              {list}
            </section>
          </>
        )}
        {page === "timeline" && (
          <>
            <header className="page-heading">
              <h1>{labels.timeline}</h1>
              <button className="primary" onClick={newEntry}>
                {labels.addEntry}
              </button>
            </header>
            <div className="date-nav">
              <button
                aria-label={labels.previousDay}
                onClick={() => pickDay(dayShift(day, -1))}
              >
                ←
              </button>
              <input
                aria-label={labels.timelineDate}
                type="date"
                value={day}
                onChange={(e) => pickDay(e.target.value)}
              />
              <button
                aria-label={labels.nextDay}
                onClick={() => pickDay(dayShift(day, 1))}
              >
                →
              </button>
            </div>
            <LocationTimeline day={day} chooseDay={pickDay} />
            <section className="panel">
              <div className="section-head">
                <h2>{labels.nightAndEnvironment}</h2>
                <button onClick={() => setNight(true)}>{labels.details}</button>
              </div>
              <p>
                {labels.sleepDuration} {duration(n?.seconds)} · HRV{" "}
                {n?.hrv ?? "—"} ms
                {n?.durationCorrected && " · " + labels.correctedSleepDuration}
              </p>
              {data?.environment.map((x) => (
                <p key={x.id + x.unit}>
                  {x.label} · {x.mean} {x.unit}
                </p>
              ))}
            </section>
            <section className="panel">
              <h2>{labels.entries}</h2>
              {list}
              {[
                ["complete", labels.drinksComplete],
                ["journal.food_complete", labels.confirmFoodDay],
                ["journal.symptom_free", labels.confirmSymptomFreeDay],
              ].map(([type, label]) => (
                <button key={type} onClick={() => setEditing({
                  type, values: { day }, zone,
                  moment: momentFromWall(day + "T23:59", zone),
                })}>{label}</button>
              ))}
            </section>
          </>
        )}
        {page === "today" && (
          <AssistantInput
            types={types}
            zone={zone}
            onComplete={() => {
              setMessage(labels.confirmedEntriesSaved);
              void load();
            }}
          />
        )}
        {page === "timeline" && (
          <>
            <DayActivities day={day} zone={zone} />
            <JournalFinder
              day={day}
              types={types}
              onDay={(date) => {
                pickDay(date);
                document
                  .querySelector<HTMLElement>(".page-heading")
                  ?.scrollIntoView();
              }}
            />
            <Series day={day} zone={zone} journal={{ entries: shown, types, loaded: data !== null, pendingIds: waiting, onOpen: openEntry }} />
          </>
        )}
        {page === "insights" && (
          <Insights
            types={types}
            day={day}
            zone={zone}
            onDay={(d, night = false) => {
              pickDay(d);
              if (night && nightSource) {
                setData(null);
                setNightSource("");
              }
              setPage("timeline");
              setNight(night);
            }}
          />
        )}
        {page === "settings" && (
          <Manage
            zone={zone}
            types={types}
            refreshTypes={refreshTypes}
            logout={logout}
            openDay={(selectedDay) => {
              pickDay(selectedDay);
              setPage("timeline");
            }}
          />
        )}
      </main>
      {recipeLibrary && (
        <Modal title={labels.myRecipes} onClose={() => setRecipeLibrary(false)}>
          <RecipeLibrary
            zone={zone}
            prepare={() => {
              setRecipeLibrary(false);
              setEditing({
                type: "journal.recipe",
                values: {},
                ...currentMoment(),
              });
            }}
            choose={(batch) => {
              setRecipeLibrary(false);
              setServing(batch);
            }}
          />
        </Modal>
      )}
      {serving && (
        <Modal title={labels.serveRecipe} onClose={() => setServing(null)}>
          <RecipeServing
            batch={serving}
            apply={(recipe, ingredients) => {
              setServing(null);
              setEditing({
                type: "meal",
                ...currentMoment(),
                values: { name: recipe.name, recipe, ingredients },
              });
            }}
          />
        </Modal>
      )}
      {editing && (
        <JournalForm
          initial={editing}
          types={types}
          onClose={() => setEditing(null)}
          onSave={save}
          onDelete={(entry) => drop(entry, editing.queueRevision)}
          onFavorite={(f) => {
            const next = [...favorites.filter((x) => x.name !== f.name), f];
            remember("favorites", next);
            setFavorites(next);
            setMessage(labels.favoriteSaved);
          }}
        />
      )}
      {night && (
        <Modal title={labels.nightDetails} onClose={() => setNight(false)}>
          <p>
            {day} · {zone}
            {recoverySource && " · " + recoverySource.label}
          </p>
          <div className="stats">
            <div>
              <small>{labels.slept}</small>
              <strong>{duration(n?.seconds)}</strong>
              {n?.durationCorrected && <small>{labels.ownerCorrected}</small>}
            </div>
            <div>
              <small>{labels.sleepScore}</small>
              <strong>{n?.score ?? "—"}</strong>
              {n?.scoreCorrected && <small>{labels.ownerCorrected}</small>}
            </div>
          </div>
          {n?.hasNight && n.sourceId && <SleepCorrection key={n.day + n.sourceId}
            day={n.day} source={n.sourceId} zone={zone} onSaved={() => { void load(); }} />}
          <h3>{labels.sleepStages}</h3>
          {Object.keys(data?.stages ?? {}).length ? (
            Object.entries(data!.stages).map(([k, v]) => (
              <p key={k}>
                {
                  (
                    {
                      deepSleepSeconds: labels.deep,
                      lightSleepSeconds: labels.light,
                      remSleepSeconds: labels.rem,
                      awakeSleepSeconds: labels.awake,
                      unmeasurableSleepSeconds: labels.unclassifiedSleep,
                    } as Record<string, string>
                  )[k]
                }{" "}
                · {duration(v)}
              </p>
            ))
          ) : (
            <p>{labels.noSleepStages}</p>
          )}
          {data?.sleepRespiration != null && (
            <p>
              {labels.sleepRespiration} ·{" "}
              {data.sleepRespiration.toLocaleString("nl-NL")}{" "}
              {labels.breathsPerMinute}
            </p>
          )}
          <h3>{labels.roomSensors}</h3>
          {n?.startAt && n.endAt && <p>{nightTime(n.startAt, zone)} – {nightTime(n.endAt, zone)}</p>}
          {data?.environment.length ? (
            data.environment.map((x) => (
              <p key={x.id + x.unit}>
                {x.label} · {x.mean} {x.unit} · {Math.round(x.coverage * 100)}
                {labels.coveragePercent}
              </p>
            ))
          ) : null}
          {n?.startAt && n.endAt && n.sourceId ? (
            <NightSensorHistory key={n.day + n.sourceId} day={n.day} nightSource={n.sourceId} zone={zone} />
          ) : <p>{labels.sensorHistoryMissingWindow}</p>}
          <h3>{labels.beforeBed}</h3>
          {data?.beforeSleep.length ? (
            data.beforeSleep.map((e) => (
              <p key={e.id}>
                {nightTime(e.observedAt, zone)} · {summary(e)}
              </p>
            ))
          ) : (
            <p>{labels.noEarlierEntries}</p>
          )}
          <h3>{labels.sourceStatus}</h3>
          <p>
            {data?.coverage.length
              ? data.coverage
                  .map((c) =>
                    [c.label, c.dataset + " (" + c.count + ")"]
                      .filter(Boolean)
                      .join(" · "),
                  )
                  .join(" · ")
              : labels.dayNotFetched}
          </p>
          <button
            onClick={() => {
              setNight(false);
              setPage("settings");
            }}
          >
            {labels.openSources}
          </button>
        </Modal>
      )}
      {queueOpen && (
        <Modal title={labels.onDevice} onClose={() => setQueueOpen(false)}>
          {outbox.length ? (
            outbox.map((x) => (
              <div key={x.entry.id}>
                <p>
                  {summary(x.entry)} · {x.error ?? labels.waitingForSync}
                </p>
                {(!x.attempted || x.error) && (
                  <button
                    onClick={() => {
                      setQueueOpen(false);
                      openEntry(x.entry);
                    }}
                  >
                    {labels.reviewQueuedEntry}
                  </button>
                )}
              </div>
            ))
          ) : (
            <p>{labels.allProcessed}</p>
          )}
          <button onClick={() => load().catch((e) => setMessage(e.message))}>
            {labels.retrySync}
          </button>
        </Modal>
      )}
    </div>
  );
}
createRoot(document.getElementById("root")!).render(<App />);
if ("serviceWorker" in navigator)
  window.addEventListener("load", () =>
    navigator.serviceWorker.register("/sw.js").catch(() => {}),
  );
