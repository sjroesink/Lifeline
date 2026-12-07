import { useState } from "react";
import { dayShift } from "./data";
import labels from "./locales/nl.json";

const endpoint = "/api/v1/export/journal";

export function JournalExport({ today, zone }: { today: string; zone: string }) {
  const [from, setFrom] = useState(() => dayShift(today, -29));
  const [to, setTo] = useState(today);
  return <details>
    <summary>{labels.journalExport}</summary>
    <p>{labels.journalExportHelp.replace("{zone}", zone)}</p>
    <a className="button" href={endpoint} download>{labels.journalExportAll}</a>
    <form method="get" action={endpoint}>
      <label>{labels.periodStart}
        <input type="date" name="from" max={to} value={from} required onChange={event => setFrom(event.target.value)} />
      </label>
      <label>{labels.periodEnd}
        <input type="date" name="to" min={from} value={to} required onChange={event => setTo(event.target.value)} />
      </label>
      <button type="submit" disabled={!from || !to || from > to}>{labels.journalExportRange}</button>
    </form>
  </details>;
}
