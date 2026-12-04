import createClient from "openapi-fetch";
import type { components, paths } from "./owner-api";
import labels from "./locales/nl.json";
import type { Pixels } from "./MealPhoto";
export type Ingredient = {
  name: string;
  grams?: number;
  portionOrigin?: "measured" | "estimated" | "reported";
  portionReference?: {
    source: string;
    foodId: number;
    portionId: number;
    description: string;
    referenceAmount: number;
    referenceGrams: number;
    quantity: number;
  };
  nutritionOrigin?: "reference" | "estimated";
  reference?: string;
  kcal?: number;
  protein?: number;
  fat?: number;
  carbs?: number;
};
export type RecipeBatch = {
  entryId: string;
  name: string;
  batchServings: number;
  ingredients: Ingredient[];
};
export type RecipePortion = RecipeBatch & { servings: number };
export type Values = Record<
  string,
  string | number | boolean | Ingredient[] | RecipePortion
>;
export type Field = {
  key: string;
  label: string;
  kind: string;
  required?: boolean;
  min?: number;
  max?: number;
  options?: string[];
  unit?: string;
  defaultValue?: string | number | boolean;
};
export function fieldDefaults(fields: Field[]): Values {
  const values: Values = {};
  for (const field of fields) {
    if (field.defaultValue != null) values[field.key] = field.defaultValue;
  }
  return values;
}
export type EntryType = {
  key: string;
  label: string;
  version: number;
  fields: Field[];
  builtIn?: boolean;
  dayConfirmation?: boolean;
};
export function latestEntryTypes(types: EntryType[]) {
  // The catalog returns versions in descending order for each key.
  return types.filter(
    (type, index) => types.findIndex((t) => t.key === type.key) === index,
  );
}
export type Entry = {
  id: string;
  type: string;
  typeVersion: number;
  observedAt: string;
  recordedAt: string;
  zone: string;
  values: Values;
  version?: number;
  photo?: Pixels;
  removePhoto?: boolean;
  hasPhoto?: boolean;
};
export type Waiting = {
  entry: Entry;
  attempted: boolean;
  error?: string;
  revision?: number;
};
export type Favorite = { name: string; type: string; typeVersion?: number; values: Values };
export const isPeriod = (type: string) =>
  type === "journal.illness" || type === "journal.vacation";
export const isTimedCheckIn = (type: string) =>
  type === "headache" || type === "symptom" || type === "energy" || type === "mood";
export function repeatValues(type: string, values: Values) {
  const copy = { ...values };
  if (isPeriod(type)) delete copy.last_day;
  if (isTimedCheckIn(type)) delete copy.end;
  return copy;
}
export type Night = {
  hasNight?: boolean;
  durationCorrected?: boolean;
  scoreCorrected?: boolean;
  day: string;
  startAt: string | null;
  endAt: string | null;
  seconds: number | null;
  hrv: number | null;
  restingHeart: number | null;
  score: number | null;
  exposure: string;
  movingSeconds?: number | null;
};
export type Day = {
  night: Night & { sourceId: string | null };
  hrvSource?: Pick<SourceStatus, "id" | "kind" | "label" | "nextRun" | "paused" | "startDay"> | null;
  sources: { id: string; label: string }[];
  environment: {
    id: string;
    label: string;
    unit: string;
    mean: number;
    coverage: number;
  }[];
  beforeSleep: Pick<Entry, "id" | "type" | "values" | "observedAt">[];
  stages: Record<string, number>;
  sleepRespiration: number | null;
  coverage: { source: string; label: string; dataset: string; count: number }[];
};
export function seriesPath(
  series: { source: string; metric: string; unit: string; dataset?: string },
  day: string,
) {
  const query = new URLSearchParams({
    metric: series.metric,
    unit: series.unit,
    day,
  });
  if (series.dataset) query.set("dataset", series.dataset);
  return "/series/" + series.source + "/points?" + query;
}
export type MeasurementPage = components["schemas"]["MeasurementPage"];
export type SeriesDescriptor = components["schemas"]["SeriesDescriptor"];
const metricLabels: Record<string, string> = {
  "sleep.respiration": labels.sleepRespiration,
  unmeasurableSleepSeconds: labels.unclassifiedSleep,
  spo2: labels.oxygenSample,
  "spo2.hourly": labels.oxygenHourly,
  "spo2.sleep": labels.oxygenSleep,
};
export type SeriesIdentity = Pick<SeriesDescriptor, "source" | "dataset" | "metric" | "unit">;
export const seriesKey = (s: SeriesIdentity) => JSON.stringify([s.source, s.dataset, s.metric, s.unit]);
export const seriesLabel = (s: SeriesIdentity & { label: string }) =>
  [s.label, metricLabels[s.metric] ?? s.metric, s.unit || labels.noUnitSpecified, s.dataset].join(" · ");
export type SourceStatus = components["schemas"]["SourceStatus"];

export const ownerApi = createClient<paths>({
  baseUrl: location.origin,
  cache: "no-store",
  fetch: async (request) => {
    const response = await fetch(request);
    await checkResponse(response);
    return response;
  },
});
export const writeHeaders = { "X-Life-Request": "1" } as const;
export function entryRevision(id: string, version: number) {
  return {
    path: { id },
    header: { ...writeHeaders, "If-Match": '"' + version + '"' },
  };
}
export function correctEntry(entry: Entry, version: number) {
  return ownerApi.PATCH("/api/v1/entries/{id}", {
    params: entryRevision(entry.id, version),
    body: entry,
  });
}

export function requireData<T>(result: { data?: T }): T {
  if (result.data === undefined) throw new Error(labels.invalidApiResponse);
  return result.data;
}
export async function listSeries() {
  return requireData(await ownerApi.GET("/api/v1/series"));
}
export async function readSession() {
  return requireData(await ownerApi.GET("/api/v1/session"));
}
export async function readMeasurementPage(
  series: SeriesDescriptor,
  day: string,
  cursor: string | null,
) {
  const { source, dataset, metric, unit } = series;
  const page = requireData(
    await ownerApi.GET("/api/v1/series/{source}/points", {
      params: {
        path: { source },
        query: {
          dataset,
          metric,
          unit,
          day,
          pageSize: 100,
          cursor: cursor ?? undefined,
        },
      },
    }),
  );
  if (Array.isArray(page)) throw new Error(labels.invalidApiResponse);
  return page;
}
export class RequestError extends Error {
  constructor(
    public status: number,
    message: string,
  ) {
    super(message);
  }
}
export async function api<T>(
  url: string,
  method = "GET",
  data?: unknown,
): Promise<T> {
  const response = await fetch("/api/v1" + url, {
    method,
    headers: {
      "X-Life-Request": "1",
      ...(data !== undefined ? { "Content-Type": "application/json" } : {}),
    },
    body: data === undefined ? undefined : JSON.stringify(data),
    cache: "no-store",
  });
  await checkResponse(response);
  const text = await response.text();
  const result: unknown = text ? JSON.parse(text) : undefined;
  return result as T;
}
async function checkResponse(response: Response) {
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    const sourceErrors = new Map([
      ["homeTokenRejected", labels.homeTokenRejected],
      ["homeAccessForbidden", labels.homeAccessForbidden],
      ["homeResourceMissing", labels.homeResourceMissing],
      ["homeUpstreamFailure", labels.homeUpstreamFailure],
    ]);
    const message =
      sourceErrors.get(body.code) ??
      body.error ??
      (
        {
          401: labels.signInAgain,
          403: labels.accessDenied,
          409: labels.changedItem,
          410: labels.removedEntry,
          412: labels.changedElsewhere,
        } as Record<number, string>
      )[response.status] ??
      labels.requestFailed + response.status + ").";
    throw new RequestError(response.status, message);
  }
}
let connection: Promise<IDBDatabase> | undefined;
export class QueueStorageError extends Error {}
function storageError(cause: unknown) {
  return new QueueStorageError(
    cause instanceof DOMException && cause.name === "QuotaExceededError"
      ? labels.storageFull
      : labels.storageFailed,
  );
}
function database() {
  connection ??= new Promise<IDBDatabase>((resolve, reject) => {
    const req = indexedDB.open("daglicht-journal", 1);
    req.onupgradeneeded = () =>
      req.result.createObjectStore("outbox", { keyPath: "entry.id" });
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => {
      connection = undefined;
      reject(new QueueStorageError(labels.storageUnavailable));
    };
  });
  return connection;
}
async function transaction<T>(
  mode: IDBTransactionMode,
  run: (s: IDBObjectStore) => IDBRequest<T>,
): Promise<T> {
  const db = await database();
  return new Promise((resolve, reject) => {
    const tx = db.transaction("outbox", mode);
    let req: IDBRequest<T>;
    try {
      req = run(tx.objectStore("outbox"));
    } catch (error) {
      reject(storageError(error));
      return;
    }
    tx.oncomplete = () => resolve(req.result);
    tx.onabort = () => reject(storageError(tx.error));
  });
}
export const pending = () =>
  transaction<Waiting[]>("readonly", (s) => s.getAll());
export const pendingCount = () => transaction("readonly", (s) => s.count());
export const put = (item: Waiting) =>
  transaction("readwrite", (s) => s.add(item));
async function changePending(
  id: string,
  change: (current: Waiting) => Waiting | null,
): Promise<Waiting | null | undefined> {
  const db = await database();
  return new Promise((resolve, reject) => {
    const tx = db.transaction("outbox", "readwrite"),
      store = tx.objectStore("outbox");
    let result: Waiting | null | undefined, problem: unknown;
    const read = store.get(id);
    read.onsuccess = () => {
      if (!read.result) return;
      try {
        result = change(read.result);
        if (result) store.put(result);
        else store.delete(id);
      } catch (error) {
        problem = error;
        tx.abort();
      }
    };
    tx.oncomplete = () => resolve(result);
    tx.onabort = () =>
      reject(
        problem instanceof DOMException
          ? storageError(problem)
          : (problem ?? storageError(tx.error)),
      );
  });
}
export async function revisePending(
  id: string,
  revision: number,
  entry: Entry | null,
) {
  const result = await changePending(id, (current) => {
    if ((current.revision ?? 1) !== revision)
      throw new Error(labels.changedElsewhere);
    if (current.attempted && !current.error)
      throw new Error(labels.verifyReceipt);
    return entry ? { entry, attempted: false, revision: revision + 1 } : null;
  });
  return result !== undefined;
}
let sending: Promise<void> | undefined;
export function flush() {
  sending ??= (async () => {
    for (const item of await pending()) {
      if (item.error) continue;
      const claimed = await changePending(item.entry.id, (current) =>
        current.error ? current : { ...current, attempted: true },
      );
      if (!claimed || claimed.error) continue;
      try {
        await ownerApi.POST("/api/v1/entries", {
          params: { header: writeHeaders },
          body: claimed.entry,
        });
        await changePending(item.entry.id, (current) =>
          current.revision === claimed.revision ? null : current,
        );
      } catch (e) {
        if (
          e instanceof RequestError &&
          [400, 409, 410, 422].includes(e.status)
        ) {
          await changePending(item.entry.id, (current) =>
            current.revision === claimed.revision
              ? { ...current, error: e.message }
              : current,
          );
          continue;
        }
        throw e;
      }
    }
  })().finally(() => {
    sending = undefined;
  });
  return sending;
}
export function localDate(d = new Date(), zone?: string) {
  return new Intl.DateTimeFormat("sv-SE", {
    timeZone: zone,
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
  }).format(d);
}
export function time(iso: string, zone?: string) {
  return new Date(iso).toLocaleTimeString("nl-NL", {
    hour: "2-digit",
    minute: "2-digit",
    timeZone: zone,
  });
}
export function duration(seconds: number | null | undefined) {
  if (seconds == null) return "—";
  const m = Math.round(seconds / 60);
  return (
    Math.floor(m / 60) +
    (" " + labels.hourAbbreviation + " ") +
    String(m % 60).padStart(2, "0")
  );
}
export function dayShift(day: string, n: number) {
  const d = new Date(day + "T12:00:00Z");
  d.setUTCDate(d.getUTCDate() + n);
  return d.toISOString().slice(0, 10);
}
export function summary(entry: Pick<Entry, "type" | "values">) {
  const v = entry.values;
  switch (entry.type) {
    case "coffee":
    case "tea":
      return (
        v.cups +
        " " +
        (v.cups === 1 ? labels.cup : labels.cups) +
        " · " +
        v.kind
      );
    case "water":
      return v.ml + " ml";
    case "caffeine":
      return v.mg + " mg";
    case "meal":
      return String(v.name) + " · " + v.moment;
    case "journal.recipe":
      return String(v.name) + " · " + v.servings + " " + labels.servings;
    case "alcohol":
      return (
        v.glasses + " " + (v.glasses === 1 ? labels.glass : labels.glasses)
      );
    case "energy":
      return v.score + " / 5";
    case "headache":
      return String(v.severity);
    case "note":
      return String(v.text);
    case "complete":
      return String(v.day);
    default:
      return Object.values(v).join(" · ");
  }
}
export const initialFavorites: Favorite[] = [
  {
    name: labels.myCoffee,
    type: "coffee",
    values: { cups: 1, kind: labels.caffeinated },
  },
  { name: labels.alcohol, type: "alcohol", values: { glasses: 1 } },
  { name: labels.energy, type: "energy", values: {} },
  { name: labels.headache, type: "headache", values: {} },
];
