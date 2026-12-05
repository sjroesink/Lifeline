import { useEffect, useRef, useState } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import labels from "./locales/nl.json";
import type { components } from "./owner-api";

type Summary = components["schemas"]["HomeComparisonBatch"];
type Reading = components["schemas"]["HomeComparisonReading"];
type Report = components["schemas"]["HomeComparisonReport"];

const sourceStatuses: Record<string, string> = {
  available: labels.homeComparisonAvailable,
  empty: labels.homeComparisonEmpty,
  unsupported: labels.recorderUnsupported,
  partial: labels.homeComparisonPartial,
  authentication: labels.homeComparisonAuthentication,
  credentialUnavailable: labels.homeComparisonCredentialUnavailable,
  unavailable: labels.homeComparisonUnavailable,
};
const outcomes: Record<string, string> = {
  matching: labels.homeComparisonMatching,
  different: labels.homeComparisonDifferent,
  onlyRetained: labels.homeComparisonOnlyRetained,
  onlySource: labels.homeComparisonOnlySource,
  ambiguous: labels.homeComparisonAmbiguous,
};
const metrics: Record<string, string> = {
  environment: labels.homeComparisonHistory,
  "environment.hour.mean": labels.hourMean,
  "environment.hour.min": labels.hourMinimum,
  "environment.hour.max": labels.hourMaximum,
  "environment.hour.sum": labels.hourSum,
};

function reading(value: Reading | null | undefined) {
  if (!value) return "—";
  if (value.value == null) return value.state || labels.unknown;
  const number = value.value.toLocaleString("nl-NL", { maximumSignificantDigits: 15 });
  return value.unit ? number + " " + value.unit : number;
}

function HomeComparisonDataset({ title, summary, formatTime }: {
  title: string;
  summary: Summary;
  formatTime: (instant: string) => string;
}) {
  const rows = [
    [labels.homeComparisonRetained, summary.retained],
    [labels.homeComparisonSource, summary.fromSource],
    [outcomes.matching, summary.matching],
    [outcomes.different, summary.different],
    [outcomes.onlyRetained, summary.onlyRetained],
    [outcomes.onlySource, summary.onlySource],
    [outcomes.ambiguous, summary.ambiguous],
  ] as const;
  return (
    <section aria-label={title}>
      <h4>{title}</h4>
      <p>{sourceStatuses[summary.status] ?? labels.homeComparisonUnavailable}</p>
      <dl>
        {rows.filter(([, count]) => count != null).map(([label, count]) => (
          <div key={label}><dt>{label}</dt><dd>{count}</dd></div>
        ))}
      </dl>
      {summary.samples.length > 0 && (
        <table className="analysis-table period-table">
          <caption>{labels.homeComparisonSamples}</caption>
          <thead><tr>
            <th scope="col">{labels.homeComparisonTime}</th>
            <th scope="col">{labels.metric}</th>
            <th scope="col">{labels.homeComparisonRetained}</th>
            <th scope="col">{labels.homeComparisonSource}</th>
            <th scope="col">{labels.homeComparisonResult}</th>
          </tr></thead>
          <tbody>{summary.samples.map((sample) => (
            <tr key={sample.at + sample.metric}>
              <th scope="row">{formatTime(sample.at)}</th>
              <td>{metrics[sample.metric] ?? sample.metric}</td>
              <td>{reading(sample.retained)}</td>
              <td>{reading(sample.fromSource)}</td>
              <td>{outcomes[sample.status] ?? labels.unknown}</td>
            </tr>
          ))}</tbody>
        </table>
      )}
    </section>
  );
}

export function HomeComparisonCheck({ source, day }: { source: string; day: string }) {
  const [report, setReport] = useState<Report>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);

  async function compare() {
    if (busy) return;
    const request = new AbortController();
    active.current = request;
    setBusy(true);
    setProblem("");
    setReport(undefined);
    try {
      const result = await ownerApi.POST("/api/v1/connections/{id}/coverage/home-assistant/compare", {
        params: { path: { id: source }, header: writeHeaders },
        body: { day }, signal: request.signal,
      });
      if (request.signal.aborted) return;
      if (result.response.status === 409) setProblem(labels.homeComparisonChanged);
      else setReport(requireData(result));
    } catch {
      if (!request.signal.aborted) setProblem(labels.homeComparisonFailed);
    } finally {
      if (!request.signal.aborted) setBusy(false);
    }
  }

  const formatTime = (instant: string) => new Date(instant).toLocaleString("nl-NL", {
    timeZone: report?.zone, timeZoneName: "shortOffset",
  });
  return (
    <section aria-label={labels.homeComparisonTitle}>
      <button type="button" disabled={busy} onClick={() => void compare()}>{labels.homeComparisonTitle}</button>
      {busy && <p role="status">{labels.homeComparisonLoading}</p>}
      {problem && <p role="alert">{problem}</p>}
      {report?.excluded && <p>{labels.recoveryExcluded}</p>}
      {report && !report.excluded && (
        <>
          <p>{labels.homeComparisonChecked} {formatTime(report.checkedAt)}</p>
          {report.history && <HomeComparisonDataset title={labels.homeComparisonHistory} summary={report.history} formatTime={formatTime} />}
          {report.recorder && <HomeComparisonDataset title={labels.homeComparisonRecorder} summary={report.recorder} formatTime={formatTime} />}
        </>
      )}
    </section>
  );
}
