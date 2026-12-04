import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Props = {
  end: string;
  days: number;
  cutoff: string;
  outcome: string;
  onDay: (day: string, night: boolean) => void;
};

const reasons: Record<string, string> = {
  late: labels.lateCaffeine,
  without: labels.withoutLateCaffeine,
  uncertainCutoff: labels.ambiguousControlClock,
  incompleteDiary: labels.caffeineIncompleteDiary,
  unknownDrink: labels.caffeineUnknownDrink,
  missingStart: labels.caffeineMissingStart,
  overlappingSources: labels.caffeineOverlappingSources,
};

export function CaffeineNights(props: Props) {
  const [open, setOpen] = useState(false);
  return <details onToggle={(event) => setOpen(event.currentTarget.open)}>
    <summary>{labels.caffeineViewNights}</summary>
    {open && <NightList {...props} />}
  </details>;
}

function NightList({ end, days, cutoff, outcome, onDay }: Props) {
  const [rows, setRows] = useState<components["schemas"]["CaffeineNight"][]>();
  const [error, setError] = useState("");
  const [group, setGroup] = useState("all");
  useEffect(() => {
    const request = new AbortController();
    setRows(undefined);
    setError("");
    ownerApi.GET("/api/v1/analyses/compare/nights", {
      params: { query: { end, days, cutoff, outcome } }, signal: request.signal,
    }).then(requireData).then((result) => {
      if (!request.signal.aborted) setRows(result);
    }).catch((e: Error) => { if (!request.signal.aborted) setError(e.message); });
    return () => request.abort();
  }, [end, days, cutoff, outcome]);
  if (error) return <p role="alert">{error}</p>;
  if (!rows) return <p role="status">{labels.calculating}</p>;
  const filtered = rows.filter((n) => group === "all" || (n.value == null ? "missing" : n.exposure) === group);
  return <>
    <label>{labels.caffeineGroup}
      <select value={group} onChange={(event) => setGroup(event.target.value)}>
        <option value="all">{labels.caffeineAllNights}</option>
        <option value="late">{labels.lateCaffeine}</option>
        <option value="without">{labels.withoutLateCaffeine}</option>
        <option value="unknown">{labels.unknown}</option>
        <option value="missing">{labels.missingSleepMeasure}</option>
      </select>
    </label>
    {filtered.length ? <div className="series-days"><table aria-label={labels.caffeineViewNights}>
      <thead><tr><th>{labels.date}</th><th>{outcome === "duration" ? labels.sleepDuration : labels.sleepScore}</th>
        <th>{labels.caffeineGroup}</th></tr></thead>
      <tbody>{filtered.map((night) => (
        <tr key={night.day}><td><button onClick={() => onDay(night.day, true)}>{night.day}</button></td>
          <td>{night.value == null ? labels.missingSleepMeasure : outcome === "duration"
            ? (Number(night.value) / 60).toLocaleString("nl-NL", { maximumFractionDigits: 1 }) + " min"
            : Number(night.value).toLocaleString("nl-NL")}</td>
          <td>{reasons[night.reason] ?? labels.unknown}</td></tr>
      ))}</tbody>
    </table></div> : <p>{labels.caffeineEmptyGroup}</p>}
  </>;
}
