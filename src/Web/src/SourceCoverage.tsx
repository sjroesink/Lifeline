import { useEffect, useState } from "react";
import { api } from "./data";
import {
  PeriodFields,
  previousPeriods,
  validPeriods,
} from "./PeriodComparison";
import labels from "./locales/nl.json";
import { GarminHistory, GarminRecoveryCheck } from "./GarminRecoveryCheck";
import { HomeCoverageCheck } from "./HomeCoverageCheck";

export function coveragePath(source: string, from: string, to: string) {
  return (
    "/connections/" +
    source +
    "/coverage/summary?" +
    new URLSearchParams({ from, to })
  );
}
const states = {
  populated: labels.coveragePopulated,
  empty: labels.coverageEmpty,
  unsupported: labels.coverageUnsupported,
  unimported: labels.coverageUnimported,
  excluded: labels.coverageExcluded,
};
type State = keyof typeof states;
type Report = {
  counts: Record<State, number>;
  datasets: {
    dataset: string;
    populated: number;
    empty: number;
    unsupported: number;
    records: number;
  }[];
};
type Recent = { dataset: string; day: string; count: number };
function ImportPeriod({
  source,
  from,
  to,
}: {
  source: string;
  from: string;
  to: string;
}) {
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  async function schedule() {
    setBusy(true);
    setNotice("");
    setError("");
    try {
      const result = await api<{
        queued: number;
        deferred: number;
        excluded: number;
      }>("/connections/" + source + "/sync", "POST", {
        action: "sync-range",
        from,
        to,
      });
      setNotice(
        labels.periodImportResult
          .replace("{queued}", String(result.queued))
          .replace("{deferred}", String(result.deferred))
          .replace("{excluded}", String(result.excluded)),
      );
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <div>
      <button type="button" disabled={busy} onClick={schedule}>
        {labels.schedulePeriodImport}
      </button>
      {notice && <p role="status">{notice}</p>}
      {error && <p role="alert">{error}</p>}
    </div>
  );
}
export function SourceCoverage({
  source,
  kind,
  today,
  nextRun,
  initialDay,
}: {
  source: string;
  kind: string;
  today: string;
  nextRun: string;
  initialDay?: string;
}) {
  const [dates, setDates] = useState(() => {
    const defaults = previousPeriods(today, "month");
    return initialDay ? { ...defaults, from: initialDay, to: initialDay } : defaults;
  });
  const [checkOpen, setCheckOpen] = useState(Boolean(initialDay));
  const [report, setReport] = useState<Report | null>(null),
    [error, setError] = useState("");
  const [recent, setRecent] = useState<Recent[]>([]),
    [recentError, setRecentError] = useState("");
  const path = validPeriods(dates, false)
    ? coveragePath(source, dates.from, dates.to)
    : "";
  useEffect(() => {
    let active = true;
    setReport(null);
    setError("");
    if (path)
      api<Report>(path)
        .then((value) => {
          if (active) setReport(value);
        })
        .catch((e: Error) => {
          if (active) setError(e.message);
        });
    return () => {
      active = false;
    };
  }, [path, nextRun]);
  useEffect(() => {
    let active = true;
    setRecentError("");
    api<Recent[]>("/connections/" + source + "/coverage")
      .then((rows) => {
        if (active) setRecent(rows);
      })
      .catch((e: Error) => {
        if (active) setRecentError(e.message);
      });
    return () => {
      active = false;
    };
  }, [source, nextRun]);
  return (
    <section>
      <h3>{labels.datasetCoverage}</h3>
      {kind === "garmin" && (
        <GarminHistory
          source={source}
          nextRun={nextRun}
          onDay={(day) => {
            setDates((current) => ({ ...current, from: day, to: day }));
            setCheckOpen(true);
          }}
        />
      )}
      <PeriodFields
        day={today}
        dates={dates}
        comparison={false}
        change={setDates}
      />
      {error && <p role="alert">{error}</p>}
      {path && !report && !error && <p role="status">{labels.calculating}</p>}
      {report && (
        <>
          <dl>
            {(Object.keys(states) as State[]).map((k) => (
              <div key={k}>
                <dt>{states[k]}</dt>
                <dd>{report.counts[k]}</dd>
              </div>
            ))}
          </dl>
          {report.datasets.length > 0 && (
            <table className="analysis-table period-table">
              <caption>{labels.datasetCoverage}</caption>
              <thead>
                <tr>
                  {[
                    labels.datasetName,
                    labels.populatedWindows,
                    labels.emptyWindows,
                    labels.unsupportedWindows,
                    labels.importRecords,
                  ].map((t) => (
                    <th key={t} scope="col">
                      {t}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {report.datasets.map((d) => (
                  <tr key={d.dataset}>
                    <th scope="row">{d.dataset}</th>
                    <td>{d.populated}</td>
                    <td>{d.empty}</td>
                    <td>{d.unsupported}</td>
                    <td>{d.records}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          <p>{labels.coverageMethod}</p>
        </>
      )}
      {(kind === "garmin" || kind === "ha") && path && (
        <details
          open={checkOpen}
          onToggle={(event) => setCheckOpen(event.currentTarget.open)}
        >
          <summary>
            {kind === "garmin"
              ? labels.compareGarminConnect
              : labels.inspectHomeDay}
          </summary>
          {checkOpen &&
            (kind === "garmin" ? (
              <GarminRecoveryCheck
                key={path}
                source={source}
                from={dates.from}
                to={dates.to}
                nextRun={nextRun}
              />
            ) : (
              <HomeCoverageCheck
                key={path}
                source={source}
                from={dates.from}
                to={dates.to}
                nextRun={nextRun}
              />
            ))}
        </details>
      )}
      {kind !== "garmin-file" &&
        path &&
        dates.from >= "1990-01-01" &&
        dates.to <= today && (
          <ImportPeriod
            key={path}
            source={source}
            from={dates.from}
            to={dates.to}
          />
        )}
      <details>
        <summary>{labels.recentImportWindows}</summary>
        {recentError && <p role="alert">{recentError}</p>}
        {recent.length > 0 ? (
          <ul>
            {recent.map((r) => (
              <li key={r.day + r.dataset}>
                {r.day} · {r.dataset} · {r.count} {labels.measurementsLower}
              </li>
            ))}
          </ul>
        ) : (
          <p>{labels.noImportWindows}</p>
        )}
      </details>
    </section>
  );
}
