import { useEffect, useState } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

type Sensor = { id: string; label: string; entity: string; kind: string };
type Report = {
  missingNight: number;
  missingOutcome: number;
  insufficientCoverage: number;
  bins: {
    lowerC: number;
    nights: number;
    mean: number;
    q1: number;
    q3: number;
    meanCoverage: number;
  }[];
};
const number = (n: number) =>
  n.toLocaleString("nl-NL", { maximumFractionDigits: 1 });

export function BedroomTemperature({
  day,
  days,
}: {
  day: string;
  days: number;
}) {
  const [sources, setSources] = useState<Sensor[]>([]);
  const [loaded, setLoaded] = useState(false);
  const [source, setSource] = useState("");
  const [outcome, setOutcome] = useState("score");
  const [result, setResult] = useState<Report | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    api<Sensor[]>("/connections")
      .then((items) => {
        if (active) {
          setSources(items.filter((s) => s.kind === "ha"));
          setLoaded(true);
        }
      })
      .catch((e: Error) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, []);
  useEffect(() => {
    if (!source) return;
    let active = true;
    setResult(null);
    setError("");
    api<Report>(
      "/analyses/bedroom-temperature?" +
        new URLSearchParams({ source, outcome, end: day, days: String(days) }),
    )
      .then((value) => {
        if (active) setResult(value);
      })
      .catch((e: Error) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [source, outcome, day, days]);
  return (
    <section aria-live="polite">
      <h3>{labels.temperatureQuestion}</h3>
      {error && <p role="alert">{error}</p>}
      {loaded && !sources.length ? (
        <p>{labels.noBedroomSensor}</p>
      ) : (
        loaded && (
          <div className="pair">
            <label>
              {labels.bedroomSensor}
              <select
                value={source}
                onChange={(e) => {
                  setSource(e.target.value);
                  setResult(null);
                  setError("");
                }}
              >
                <option value="">{labels.selectTemperatureSensor}</option>
                {sources.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.label} · {s.entity}
                  </option>
                ))}
              </select>
            </label>
            <label>
              {labels.sleepMeasure}
              <select
                value={outcome}
                onChange={(e) => setOutcome(e.target.value)}
              >
                <option value="score">{labels.sleepScore}</option>
                <option value="minutes">{labels.sleepDuration}</option>
              </select>
            </label>
          </div>
        )
      )}
      {source && !result && !error && <p role="status">{labels.calculating}</p>}
      {result && (
        <>
          {result.bins.length ? (
            <table className="analysis-table">
              <caption>
                {labels.throughDay} {day} · {days} {labels.days}
              </caption>
              <thead>
                <tr>
                  {[
                    labels.roomTemperature,
                    labels.nights,
                    labels.meanAndSpread,
                    labels.coverage,
                  ].map((name) => (
                    <th key={name} scope="col">
                      {name}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {result.bins.map((bin) => (
                  <tr key={bin.lowerC}>
                    <th scope="row">
                      {number(bin.lowerC)}–&lt;{number(bin.lowerC + 1)} °C
                    </th>
                    <td>{bin.nights}</td>
                    <td>
                      {number(bin.mean)}
                      {outcome === "minutes" ? " min" : ""}
                      <br />
                      <small>
                        {number(bin.q1)}–{number(bin.q3)}
                      </small>
                    </td>
                    <td>{number(bin.meanCoverage * 100)}%</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : (
            <p>{labels.noSleepTemperaturePairs}</p>
          )}
          <dl>
            {[
              [labels.noSleepWindow, result.missingNight],
              [labels.missingSleepMeasure, result.missingOutcome],
              [labels.lowTemperatureCoverage, result.insufficientCoverage],
            ].map(([label, count]) => (
              <div key={label}>
                <dt>{label}</dt>
                <dd>{count}</dd>
              </div>
            ))}
          </dl>
          <p>{labels.temperatureMethod}</p>
        </>
      )}
    </section>
  );
}
