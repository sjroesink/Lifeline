import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Report = components["schemas"]["AlcoholHrvReport"];
const groups: Record<string, string> = {
  with: labels.alcoholWith,
  without: labels.alcoholWithout,
  unknown: labels.alcoholUnknown,
  unaligned: labels.noSleepWindow,
};
const display = (value: number | string | null | undefined, unit = "") =>
  value == null ? labels.unknown : Number(value).toLocaleString("nl-NL", { maximumFractionDigits: 2 }) + unit;

export function AlcoholHrv({ end, days, onDay }: {
  end: string;
  days: number;
  onDay: (day: string, night: boolean) => void;
}) {
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState("");
  const [filter, setFilter] = useState("all");
  useEffect(() => {
    const request = new AbortController();
    ownerApi.GET("/api/v1/analyses/alcohol-hrv", {
      params: { query: { end, days } }, signal: request.signal,
    }).then(requireData).then((result) => {
      if (!request.signal.aborted) setReport(result);
    }).catch((e: Error) => { if (!request.signal.aborted) setError(e.message); });
    return () => request.abort();
  }, [end, days]);

  if (error) return <p role="alert">{error}</p>;
  if (!report) return <p role="status">{labels.calculating}</p>;
  const withoutIllness = report.withoutRecordedIllness;
  const rows = [
    [labels.exposedNights, report.exposed, withoutIllness.exposed],
    [labels.hrvAfterAlcohol, display(report.exposedMedian, " ms"), display(withoutIllness.exposedMedian, " ms")],
    [labels.unexposedNights, report.unexposed, withoutIllness.unexposed],
    [labels.hrvWithoutAlcohol, display(report.unexposedMedian, " ms"), display(withoutIllness.unexposedMedian, " ms")],
    [labels.hrvDifference, display(report.differenceMs, " ms"), display(withoutIllness.differenceMs, " ms")],
  ];
  const excluded = Number(report.exposed) + Number(report.unexposed) - Number(withoutIllness.exposed) - Number(withoutIllness.unexposed);
  const nights = report.nights.filter((night) => filter === "all" || (filter === "illness" ? night.recordedIllness
    : filter === "missing" ? night.hrv == null : night.exposure === filter));

  return <section aria-label={labels.alcoholHrvQuestion}>
    <h3>{labels.alcoholHrvQuestion}</h3>
    <div className="series-days">
      <table className="analysis-table" aria-label={labels.alcoholComparison}>
        <caption>{report.from} – {report.end} · {report.zone}</caption>
        <thead><tr><th scope="col">{labels.alcoholStatistic}</th><th scope="col">{labels.alcoholAllEligible}</th>
          <th scope="col">{labels.alcoholExcludeIllness}</th></tr></thead>
        <tbody>{rows.map(([label, all, filtered]) => <tr key={label}>
          <th scope="row">{label}</th><td>{all}</td><td>{filtered}</td>
        </tr>)}</tbody>
      </table>
    </div>
    {(report.differenceMs == null || withoutIllness.differenceMs == null) && <p>{labels.needFiveNights}</p>}
    <p>{labels.alcoholIllnessCoverage.replace("{count}", String(excluded))}</p>
    <dl>
      <div><dt>{labels.loggedGlasses}</dt><dd>{display(report.medianLoggedGlasses)}</dd></div>
      <div><dt>{labels.unknownDrinks}</dt><dd>{report.unknownExposure}</dd></div>
      <div><dt>{labels.noHrv}</dt><dd>{report.missingHrv}</dd></div>
      <div><dt>{labels.noSleepWindow}</dt><dd>{report.missingNight}</dd></div>
    </dl>
    <p>{labels.alcoholHrvMethod}</p>
    <details>
      <summary>{labels.alcoholNights}</summary>
      <label>{labels.alcoholNightFilter} <select value={filter} onChange={(event) => setFilter(event.target.value)}>
        <option value="all">{labels.caffeineAllNights}</option>
        <option value="with">{labels.alcoholWith}</option>
        <option value="without">{labels.alcoholWithout}</option>
        <option value="unknown">{labels.alcoholUnknown}</option>
        <option value="missing">{labels.alcoholMissingHrv}</option>
        <option value="illness">{labels.anomalyIllnessRecorded}</option>
      </select></label>
      {nights.length ? <div className="series-days"><table aria-label={labels.alcoholNights}>
        <thead><tr><th scope="col">{labels.date}</th><th scope="col">{labels.alcoholGroup}</th>
          <th scope="col">{labels.alcoholGlasses}</th><th scope="col">{labels.nightHrv}</th>
          <th scope="col">{labels.alcoholContext}</th></tr></thead>
        <tbody>{nights.map((night) => <tr key={night.day}>
          <td><button type="button" onClick={() => onDay(night.day, true)}>{night.day}</button></td>
          <td>{groups[night.exposure] ?? labels.unknown}</td><td>{night.glasses == null ? "—" : display(night.glasses)}</td>
          <td>{night.hrv == null ? labels.alcoholMissingHrv : display(night.hrv, " ms")}</td>
          <td>{night.recordedIllness ? labels.anomalyIllnessRecorded : "—"}</td>
        </tr>)}</tbody>
      </table></div> : <p>{labels.caffeineEmptyGroup}</p>}
    </details>
  </section>;
}
