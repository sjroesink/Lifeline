import { useEffect, useState } from "react";
import { api } from "./data";
import { HomeComparisonCheck } from "./HomeComparisonCheck";
import labels from "./locales/nl.json";

const kinds = {
  numeric: labels.numericReading,
  state: labels.sensorState,
  unavailable: labels.unavailableState,
  "environment.hour.mean": labels.hourMean,
  "environment.hour.min": labels.hourMinimum,
  "environment.hour.max": labels.hourMaximum,
  "environment.hour.sum": labels.hourSum,
};
type Receipt = { dataset: string; records: number; checked_at: string };
type HomeDay = {
  day: string;
  zone: string;
  excluded: boolean;
  retryFailed: boolean;
  history: Receipt | null;
  recorder: Receipt | null;
  readings: {
    kind: keyof typeof kinds;
    unit: string;
    observed_at: string;
    value: number | null;
    state: string | null;
    samples: number;
  }[];
};

function HomeDayCheck({
  source,
  day,
  nextRun,
}: {
  source: string;
  day: string;
  nextRun: string;
}) {
  const [report, setReport] = useState<HomeDay | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    api<HomeDay>(`/connections/${source}/coverage/home-assistant?day=${day}`)
      .then((result) => {
        if (active) {
          setReport(result);
          setError("");
        }
      })
      .catch((e: Error) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [source, day, nextRun]);
  if (error) return <p role="alert">{error}</p>;
  if (!report) return <p role="status">{labels.calculating}</p>;
  if (report.excluded) return <p>{labels.recoveryExcluded}</p>;
  const timestamp = (at: string) =>
    new Date(at).toLocaleString("nl-NL", {
      timeZone: report.zone,
      timeZoneName: "shortOffset",
    });
  const receipt = (r: Receipt | null) =>
    !r
      ? labels.noSourceCheck
      : (r.dataset === "hourly-unsupported"
          ? labels.recorderUnsupported
          : labels.importRecords + " · " + r.records) +
        " · " +
        timestamp(r.checked_at);
  return (
    <>
      {report.retryFailed && <p role="status">{labels.recoverySyncFailed}</p>}
      <dl>
        <div>
          <dt>{labels.lastHistoryCheck}</dt>
          <dd>{receipt(report.history)}</dd>
        </div>
        <div>
          <dt>{labels.lastRecorderCheck}</dt>
          <dd>{receipt(report.recorder)}</dd>
        </div>
      </dl>
      <p>{labels.homeRetentionHint}</p>
      {report.readings.length ? (
        <table className="analysis-table period-table">
          <caption>
            {labels.storedSensorReadings} · {report.zone}
          </caption>
          <thead>
            <tr>
              <th scope="col">{labels.metric}</th>
              <th scope="col">{labels.measurementsLower}</th>
              <th scope="col">{labels.lastSensorReading}</th>
            </tr>
          </thead>
          <tbody>
            {report.readings.map((r) => (
              <tr key={JSON.stringify([r.kind, r.unit])}>
                <th scope="row">{kinds[r.kind]}</th>
                <td>{r.samples}</td>
                <td>
                  {r.value === null
                    ? r.state || labels.unknown
                    : r.value.toLocaleString("nl-NL", {
                        maximumSignificantDigits: 15,
                      }) +
                      " " +
                      (r.unit || labels.noUnitSpecified)}
                  <small>{timestamp(r.observed_at)}</small>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : (
        <p>{labels.noStoredSensorReadings}</p>
      )}
      <HomeComparisonCheck key={source + day} source={source} day={day} />
    </>
  );
}

export function HomeCoverageCheck({
  source,
  from,
  to,
  nextRun,
}: {
  source: string;
  from: string;
  to: string;
  nextRun: string;
}) {
  const [day, setDay] = useState(to);
  return (
    <>
      <label>
        {labels.selectedDay}
        <input
          type="date"
          min={from}
          max={to}
          value={day}
          onChange={(event) => setDay(event.target.value)}
        />
      </label>
      {day >= from && day <= to ? (
        <HomeDayCheck key={day} source={source} day={day} nextRun={nextRun} />
      ) : (
        <p>{labels.chooseDayWithinPeriod}</p>
      )}
    </>
  );
}
