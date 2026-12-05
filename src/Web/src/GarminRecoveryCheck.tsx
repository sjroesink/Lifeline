import { useEffect, useRef, useState } from "react";
import { api, ownerApi, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

const measures = {
  sleep: { label: labels.sleepDuration, rawUnit: "s", displayUnit: "min" },
  score: { label: labels.sleepScore, rawUnit: "score", displayUnit: "score" },
  hrv: { label: labels.nightHrv, rawUnit: "ms", displayUnit: "ms" },
  rest: { label: labels.restingHeartRate, rawUnit: "bpm", displayUnit: "bpm" },
} as const;
type Metric = keyof typeof measures;
const metrics = Object.keys(measures) as Metric[];
const statusNames = {
  available: labels.recoveryAvailable,
  retained: labels.recoveryRetained,
  missing: labels.recoveryMissing,
  ambiguous: labels.recoveryAmbiguous,
  unimported: labels.recoveryUnimported,
  excluded: labels.recoveryExcluded,
};
type Reading = {
  value: number | null;
  status: keyof typeof statusNames;
  checkedAt: string | null;
};
type Report = {
  method: string;
  zone: string;
  from: string;
  to: string;
  source: string;
  availableDays: Record<Metric, number>;
  days: {
    day: string;
    retryFailed: boolean;
    metrics: Record<Metric, Reading>;
  }[];
};
type References = Record<string, Partial<Record<Metric, string>>>;

const comparisonNames: Record<string, string> = {
  matching: labels.garminApiMatching,
  different: labels.garminApiDifferent,
  onlyStored: labels.garminApiOnlyStored,
  onlyApi: labels.garminApiOnlyApi,
  bothMissing: labels.garminApiBothMissing,
  ambiguousStored: labels.recoveryAmbiguous,
  unverified: labels.garminApiUnverified,
};
const apiProblems: Record<string, string> = {
  unavailable: labels.garminApiUnavailable,
  authentication: labels.garminApiAuthentication,
  credentialUnavailable: labels.garminApiCredentialUnavailable,
  rateLimited: labels.garminApiRateLimited,
};

function GarminApiComparison({ source, day }: { source: string; day: string }) {
  const [report, setReport] = useState<components["schemas"]["GarminRecoveryComparisonReport"]>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);

  async function compare() {
    const request = new AbortController();
    active.current = request;
    setBusy(true);
    setReport(undefined);
    setError("");
    try {
      const result = await ownerApi.POST("/api/v1/connections/{id}/coverage/garmin-recovery/compare", {
        params: { path: { id: source }, header: writeHeaders }, body: { day }, signal: request.signal,
      });
      if (request.signal.aborted) return;
      if (result.response.status === 409) setError(labels.garminApiChanged);
      else setReport(requireData(result));
    } catch {
      if (!request.signal.aborted) setError(labels.garminApiFailed);
    } finally {
      if (!request.signal.aborted) setBusy(false);
    }
  }

  function value(metric: Metric, reading: number | null) {
    return reading === null ? "—" : `${reading.toLocaleString("nl-NL", { maximumFractionDigits: 12 })} ${measures[metric].rawUnit}`;
  }

  return (
    <section aria-label={labels.garminApiCompare}>
      <button type="button" disabled={busy} onClick={() => void compare()}>{labels.garminApiCompare}</button>
      {busy && <p role="status">{labels.garminApiLoading}</p>}
      {error && <p role="alert">{error}</p>}
      {report?.excluded && <p>{labels.recoveryExcluded}</p>}
      {report && !report.excluded && (
        <>
          <p>{labels.garminApiChecked} {new Date(report.checkedAt).toLocaleString("nl-NL", { timeZone: report.zone })}</p>
          <div className="series-days">
            <table className="analysis-table">
              <caption>{labels.garminApiCompare}</caption>
              <thead>
                <tr>
                  {[labels.metric, labels.garminApiStored, labels.garminApiSource, labels.garminApiResult].map((label) => (
                    <th key={label} scope="col">{label}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {metrics.map((metric) => {
                  const row = report.metrics.find((item) => item.metric === metric);
                  if (!row) return null;
                  return (
                    <tr key={metric}>
                      <th scope="row">{measures[metric].label}</th>
                      <td>{value(metric, row.stored)}</td>
                      <td>{apiProblems[row.apiStatus] ?? value(metric, row.fromApi)}</td>
                      <td>{comparisonNames[row.status] ?? labels.garminApiUnverified}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
}

export function GarminHistory({
  source,
  nextRun,
  onDay,
}: {
  source: string;
  nextRun: string;
  onDay: (day: string) => void;
}) {
  const [open, setOpen] = useState(false);
  const [rows, setRows] = useState<components["schemas"]["MetricHistory"][]>();
  const [error, setError] = useState("");
  useEffect(() => {
    if (!open) return;
    const controller = new AbortController();
    setRows(undefined);
    setError("");
    ownerApi
      .GET("/api/v1/connections/{id}/coverage/garmin-recovery/history", {
        params: { path: { id: source } },
        signal: controller.signal,
      })
      .then(requireData)
      .then((data) => {
        if (!controller.signal.aborted) setRows(data);
      })
      .catch((e: Error) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [open, source, nextRun]);
  function dateButton(day: string | null, label: string) {
    return day ? (
      <button
        type="button"
        onClick={() => onDay(day)}
        aria-label={label + " · " + day}
      >
        <time dateTime={day}>{day}</time>
      </button>
    ) : (
      "—"
    );
  }
  return (
    <details onToggle={(event) => setOpen(event.currentTarget.open)}>
      <summary>{labels.garminHistory}</summary>
      <p>{labels.garminHistoryMethod}</p>
      {error ? (
        <p role="alert">{error}</p>
      ) : !rows ? (
        <p role="status">{labels.calculating}</p>
      ) : (
        <div className="series-days">
          <table className="analysis-table">
            <caption>{labels.garminHistory}</caption>
            <thead>
              <tr>
                {[
                  labels.metric,
                  labels.firstMeasuredDay,
                  labels.lastMeasuredDay,
                  labels.totalMeasuredDays,
                ].map((label) => (
                  <th key={label} scope="col">
                    {label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {metrics.map((metric) => {
                const row = rows.find((item) => item.metric === metric);
                if (!row) return null;
                const name = measures[metric].label;
                return (
                  <tr key={metric}>
                    <th scope="row">{name}</th>
                    <td>
                      {dateButton(
                        row.firstDay,
                        labels.firstMeasuredDay + " · " + name,
                      )}
                    </td>
                    <td>
                      {dateButton(
                        row.lastDay,
                        labels.lastMeasuredDay + " · " + name,
                      )}
                    </td>
                    <td>{row.measuredDays}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </details>
  );
}

function displayValue(metric: Metric, value: number | null) {
  return metric === "sleep" && value !== null ? Math.round(value / 60) : value;
}
function referenceValue(text?: string) {
  if (!text?.trim()) return null;
  const value = Number(text);
  return Number.isFinite(value) && value >= 0 ? value : null;
}
function download(report: Report, references: References) {
  const lines = [
    "method,source,day,zone,metric,stored_value,stored_unit,status,window_checked_at,latest_sync_failed,display_value,comparison_unit,connect_value,lifeline_minus_connect",
  ];
  for (const row of report.days) {
    for (const key of metrics) {
      const reading = row.metrics[key];
      const display = displayValue(key, reading.value);
      const reference =
        reading.status === "excluded"
          ? null
          : referenceValue(references[row.day]?.[key]);
      lines.push(
        [
          report.method,
          report.source,
          row.day,
          '"' + report.zone.replaceAll('"', '""') + '"',
          key,
          reading.value,
          measures[key].rawUnit,
          reading.status,
          reading.checkedAt,
          row.retryFailed,
          display,
          measures[key].displayUnit,
          reference,
          display !== null && reference !== null
            ? Number((display - reference).toFixed(6))
            : null,
        ].join(","),
      );
    }
  }
  const url = URL.createObjectURL(
    new Blob([lines.join("\r\n") + "\r\n"], { type: "text/csv;charset=utf-8" }),
  );
  const link = document.createElement("a");
  link.href = url;
  link.download = `lifeline-garmin-${report.from}-${report.to}.csv`;
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export function useGarminRecoveryCheck(source: string, from: string, to: string, nextRun: string) {
  const [report, setReport] = useState<Report | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    api<Report>(
      "/connections/" +
        source +
        "/coverage/garmin-recovery?" +
        new URLSearchParams({ from, to }),
    )
      .then((data) => {
        if (active) {
          setReport(data);
          setError("");
        }
      })
      .catch((e: Error) => {
        if (active) {
          setReport(null);
          setError(e.message);
        }
      });
    return () => {
      active = false;
    };
  }, [source, from, to, nextRun]);
  return { report, error };
}

export function GarminRecoveryCheck({ source, from, to, nextRun }: {
  source: string; from: string; to: string; nextRun: string;
}) {
  const { report, error } = useGarminRecoveryCheck(source, from, to, nextRun);
  const [date, setDate] = useState(to);
  const [references, setReferences] = useState<References>({});
  if (error) return <p role="alert">{error}</p>;
  if (!report) return <p role="status">{labels.calculating}</p>;
  const selected = report.days.find((row) => row.day === date);
  return (
    <>
      <label>
        {labels.selectedDay}
        <input
          type="date"
          min={from}
          max={to}
          value={date}
          onChange={(event) => setDate(event.target.value)}
        />
      </label>
      <small>{report.zone}</small>
      {selected && (
        <>
          {selected.retryFailed && (
            <p role="status">{labels.recoverySyncFailed}</p>
          )}
          <table className="analysis-table period-table">
            <caption>{labels.recoveryByDay}</caption>
            <thead>
              <tr>
                <th scope="col">{labels.metric}</th>
                <th scope="col">{labels.value}</th>
                <th scope="col">{labels.daysWithValues}</th>
              </tr>
            </thead>
            <tbody>
              {metrics.map((key) => {
                const reading = selected.metrics[key];
                const value = displayValue(key, reading.value);
                return (
                  <tr key={key}>
                    <th scope="row">{measures[key].label}</th>
                    <td>
                      {value !== null && (
                        <span>
                          {value.toLocaleString("nl-NL")}{" "}
                          {measures[key].displayUnit}
                        </span>
                      )}
                      <small>{statusNames[reading.status]}</small>
                    </td>
                    <td>
                      {report.availableDays[key]} / {report.days.length}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          {selected.metrics.sleep.status !== "excluded" && report.source === source && (
            <GarminApiComparison key={source + "/" + selected.day} source={source} day={selected.day} />
          )}
          {selected.metrics.sleep.status !== "excluded" && (
            <details>
              <summary>{labels.enterConnectValues}</summary>
              <p>{labels.connectComparisonHint}</p>
              {metrics.map((key) => {
                const reference = referenceValue(references[date]?.[key]);
                const value = displayValue(key, selected.metrics[key].value);
                return (
                  <div key={key}>
                    <label>
                      {measures[key].label} ({measures[key].displayUnit})
                      <input
                        type="number"
                        step="any"
                        min="0"
                        value={references[date]?.[key] ?? ""}
                        onChange={(event) => {
                          const text = event.target.value;
                          setReferences((current) => ({
                            ...current,
                            [date]: { ...current[date], [key]: text },
                          }));
                        }}
                      />
                    </label>
                    {reference !== null && value !== null && (
                      <small>
                        {labels.connectDifference}{" "}
                        {(value - reference).toLocaleString("nl-NL", {
                          signDisplay: "exceptZero",
                          maximumFractionDigits: 6,
                        })}{" "}
                        {measures[key].displayUnit}
                      </small>
                    )}
                  </div>
                );
              })}
            </details>
          )}
        </>
      )}
      {!selected && <p role="status">{labels.chooseDayWithinPeriod}</p>}
      <button type="button" onClick={() => download(report, references)}>
        {labels.downloadRecoveryCheck}
      </button>
    </>
  );
}
