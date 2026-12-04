import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import { questionClock } from "./questionClock";
import { ShareReport } from "./ReportApproval";
import { CaffeineNights } from "./CaffeineNights";
import labels from "./locales/nl.json";

type Report = components["schemas"]["CaffeineReport"];
type Outcome = "duration" | "score" | "";
const exposures = {
  late: labels.lateCaffeine,
  without: labels.withoutLateCaffeine,
  unknown: labels.unknown,
};

export function CaffeineSleep({
  end,
  days,
  query,
  zone,
  onDay,
}: {
  end: string;
  days: number;
  query: string;
  zone: string;
  onDay: (day: string, night: boolean) => void;
}) {
  const window = questionClock(query);
  const [cutoff, setCutoff] = useState(
    !window.valid
      ? ""
      : !window.caption
        ? "14:00"
        : window.clock.strictStart
          ? (window.clock.fromClock ?? "")
          : "",
  );
  const [outcome, setOutcome] = useState<Outcome>(() => {
    const score = new RegExp(labels.caffeineScorePattern, "iu").test(query);
    const duration = new RegExp(labels.caffeineDurationPattern, "iu").test(
      query,
    );
    return score && duration ? "" : score ? "score" : "duration";
  });
  return (
    <section>
      <h3>{labels.caffeineQuestion}</h3>
      <label>
        {labels.trainingOutcome}
        <select
          value={outcome}
          onChange={(event) => setOutcome(event.target.value as Outcome)}
        >
          <option value="">{labels.choose}</option>
          <option value="duration">{labels.sleepDuration}</option>
          <option value="score">{labels.sleepScore}</option>
        </select>
      </label>
      <label>
        {labels.caffeineCutoff} · {zone}
        <input
          type="time"
          value={cutoff}
          onChange={(event) => setCutoff(event.target.value)}
        />
      </label>
      {!outcome && <p role="status">{labels.caffeineOutcomeHelp}</p>}
      {!cutoff && <p role="status">{labels.caffeineTimeHelp}</p>}
      {outcome && cutoff && (
        <Answer
          key={[end, days, cutoff, outcome].join("/")}
          end={end}
          days={days}
          cutoff={cutoff}
          outcome={outcome}
          onDay={onDay}
        />
      )}
    </section>
  );
}

function Answer({
  end,
  days,
  cutoff,
  outcome,
  onDay,
}: {
  end: string;
  days: number;
  cutoff: string;
  outcome: Outcome;
  onDay: (day: string, night: boolean) => void;
}) {
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    ownerApi
      .GET("/api/v1/analyses/compare", {
        params: {
          query: {
            end,
            days,
            cutoff: cutoff === "14:00" ? undefined : cutoff,
            outcome: outcome === "duration" ? undefined : outcome,
          },
        },
        signal: controller.signal,
      })
      .then((response) => {
        if (!controller.signal.aborted) setReport(requireData(response));
      })
      .catch((e: Error) => {
        if (!controller.signal.aborted) setError(e.message);
      });
    return () => controller.abort();
  }, [end, days, cutoff, outcome]);
  if (error) return <p role="alert">{error}</p>;
  if (!report) return <p role="status">{labels.calculating}</p>;
  const display = (value: string | number) => {
    const seconds = report.unit === "s";
    return (
      new Intl.NumberFormat("nl-NL", { maximumFractionDigits: 1 }).format(
        Number(value) / (seconds ? 60 : 1),
      ) +
      " " +
      (seconds ? "min" : labels.caffeinePoints)
    );
  };
  return (
    <div aria-live="polite">
      <table className="analysis-table">
        <caption>
          {outcome === "duration" ? labels.sleepDuration : labels.sleepScore} ·{" "}
          {report.cutoff} · {report.zone}
        </caption>
        <thead>
          <tr>
            {[labels.caffeineGroup, labels.nights, labels.medianValue].map(
              (label) => (
                <th key={label} scope="col">
                  {label}
                </th>
              ),
            )}
          </tr>
        </thead>
        <tbody>
          {Object.entries(exposures).map(([key, label]) => {
            const group = report.groups.find((g) => g.exposure === key);
            return (
              <tr key={key}>
                <th scope="row">{label}</th>
                <td>{group?.count ?? 0}</td>
                <td>{group ? display(group.median) : "—"}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
      <dl>
        <div>
          <dt>{labels.caffeineMedianDifference}</dt>
          <dd>
            {report.difference == null
              ? labels.needFiveNights
              : display(report.difference)}
          </dd>
        </div>
        <div>
          <dt>{labels.caffeineMissingOutcome}</dt>
          <dd>
            {report.daysWithoutOutcome} / {days}
          </dd>
        </div>
      </dl>
      <p>{labels.caffeineMethod}</p>
      <CaffeineNights {...{ end, days, cutoff, outcome, onDay }} />
      <ShareReport
        title={labels.shareCaffeineReport}
        preview={{
          tool: "compare_periods",
          selection: "caffeine-sleep",
          result: { end, days, ...report },
        }}
      />
    </div>
  );
}
