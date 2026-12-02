import { useEffect, useState } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

const measures = {
  sleep: labels.sleepDuration,
  score: labels.sleepScore,
  hrv: labels.nightHrv,
  rest: labels.restingHeartRate,
  energy: labels.energyMedian,
};
type Measure = keyof typeof measures;
type Night = {
  day: string;
  exposure: "trained" | "without";
  sessions: number;
  covered: boolean;
  minutes: number | null;
  load: number | null;
  hoursBeforeSleep: number | null;
  outcome: number | null;
};
type Report = {
  unit: string;
  trained: number;
  without: number;
  trainedMedian: number | null;
  withoutMedian: number | null;
  difference: number | null;
  missingNight: number;
  unknownExposure: number;
  conflicting: number;
  missingOutcome: number;
  nights: Night[];
};
const number = (value: number | null) =>
  value == null
    ? "—"
    : value.toLocaleString("nl-NL", { maximumFractionDigits: 1 });

export function TrainingRecovery({ day, days }: { day: string; days: number }) {
  const [metric, setMetric] = useState<Measure>("sleep");
  const [report, setReport] = useState<Report | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    setError("");
    setReport(null);
    api<Report>(
      "/analyses/training-recovery?" +
        new URLSearchParams({ end: day, days: String(days), metric }),
    )
      .then((data) => {
        if (active) setReport(data);
      })
      .catch((e: Error) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [day, days, metric]);
  const measurement = (v: number | null) =>
    v == null
      ? "—"
      : number(v) + (report?.unit === "score" ? "" : " " + report?.unit);
  return (
    <section aria-live="polite">
      <h3>{labels.trainingRecoveryQuestion}</h3>
      <label>
        {labels.trainingOutcome}
        <select
          value={metric}
          onChange={(e) => setMetric(e.target.value as Measure)}
        >
          {Object.entries(measures).map(([key, label]) => (
            <option value={key} key={key}>
              {label}
            </option>
          ))}
        </select>
      </label>
      {error ? (
        <p role="alert">{error}</p>
      ) : !report ? (
        <p role="status">{labels.calculating}</p>
      ) : (
        <>
          <dl>
            <div>
              <dt>{labels.afterTraining}</dt>
              <dd>
                {measurement(report.trainedMedian)} · n={report.trained}
              </dd>
            </div>
            <div>
              <dt>{labels.afterNoTraining}</dt>
              <dd>
                {measurement(report.withoutMedian)} · n={report.without}
              </dd>
            </div>
            <div>
              <dt>{labels.trainingDifference}</dt>
              <dd>
                {report.difference == null
                  ? labels.needFiveNights
                  : measurement(report.difference)}
              </dd>
            </div>
          </dl>
          <details>
            <summary>{labels.trainingCoverage}</summary>
            <dl>
              {(
                [
                  [labels.missingWakeWindow, report.missingNight],
                  [labels.unknownActivityList, report.unknownExposure],
                  [labels.conflictingActivities, report.conflicting],
                  [labels.missingTrainingOutcome, report.missingOutcome],
                ] as const
              ).map(([label, count]) => (
                <div key={label}>
                  <dt>{label}</dt>
                  <dd>{count}</dd>
                </div>
              ))}
            </dl>
          </details>
          {!!report.nights.length && (
            <details>
              <summary>{labels.trainingWindows}</summary>
              <dl>
                {report.nights.map((night) => (
                  <div key={night.day}>
                    <dt>{night.day}</dt>
                    <dd>
                      {measures[metric]} · {measurement(night.outcome)}
                      <br />
                      {night.exposure === "without" ? (
                        labels.noRecordedTraining
                      ) : (
                        <>
                          {labels.trainingSessions} · {night.sessions}
                          <br />
                          {labels.loggedTrainingMinutes} ·{" "}
                          {number(night.minutes)}
                          <br />
                          {labels.trainingLoad} · {number(night.load)}
                          <br />
                          {labels.lastStartBeforeSleep} ·{" "}
                          {number(night.hoursBeforeSleep)}
                          {!night.covered && (
                            <>
                              <br />
                              {labels.partialActivityList}
                            </>
                          )}
                        </>
                      )}
                    </dd>
                  </div>
                ))}
              </dl>
            </details>
          )}
          <p>{labels.trainingRecoveryMethod}</p>
        </>
      )}
    </section>
  );
}
