import { useEffect, useState } from "react";
import { api, localDate } from "./data";
import {
  PeriodFields,
  previousPeriods,
  validPeriods,
} from "./PeriodComparison";
import labels from "./locales/nl.json";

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
export function SourceCoverage({ source }: { source: string }) {
  const [dates, setDates] = useState(() =>
    previousPeriods(localDate(), "month"),
  );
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
  }, [path]);
  useEffect(() => {
    let active = true;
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
  }, [source]);
  return (
    <section>
      <h3>{labels.datasetCoverage}</h3>
      <PeriodFields
        day={localDate()}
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
