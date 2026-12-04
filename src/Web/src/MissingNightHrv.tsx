import { useState } from "react";
import { createPortal } from "react-dom";
import { localDate, type Day } from "./data";
import { useGarminRecoveryCheck } from "./GarminRecoveryCheck";
import { Modal } from "./JournalForm";
import { SourceCoverage } from "./SourceCoverage";
import labels from "./locales/nl.json";

type Source = NonNullable<Day["hrvSource"]>;

function GarminHrvStatus({ source, day }: { source: Source; day: string }) {
  const { report, error } = useGarminRecoveryCheck(source.id, day, day, source.nextRun);
  const result = report?.days[0];
  if (error || !result) return <>{labels.hrvSourceStatus}</>;
  const measurement = result.metrics.hrv;
  switch (measurement.status) {
    case "available":
    case "retained": return <>{measurement.value} ms</>;
    case "excluded": return <>{labels.recoveryExcluded}</>;
    case "ambiguous": return <>{labels.recoveryAmbiguous}</>;
    case "missing": return <>{labels.hrvCheckedMissing}</>;
    case "unimported":
      if (result.retryFailed) return <>{labels.recoverySyncFailed}</>;
      if (source.paused) return <>{labels.hrvSourcePaused}</>;
      return <>{day < source.startDay ? labels.hrvOutsideHistory : labels.recoveryUnimported}</>;
  }
}

export function MissingNightHrv({ source, day, zone }: { source: Source; day: string; zone: string }) {
  const [open, setOpen] = useState(false);
  return <>
    <button className="subtle" onClick={() => setOpen(true)}>
      {source.kind === "garmin" ? <GarminHrvStatus source={source} day={day} /> : labels.hrvSourceStatus}
    </button>
    {open && createPortal(<Modal title={labels.hrvSourceStatus} onClose={() => setOpen(false)}>
      <p>{source.label} · {day}</p>
      <SourceCoverage source={source.id} kind={source.kind} today={localDate(new Date(), zone)}
        initialDay={day} nextRun={source.nextRun} />
    </Modal>, document.body)}
  </>;
}
