import { useEffect, useState } from "react";
import { ownerApi, RequestError, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Props = { day: string; source: string; zone: string; onSaved: () => void };
type Detail = components["schemas"]["SleepCorrectionDetail"];
const endpoint = "/api/v1/days/{day}/sources/{source}/sleep-correction";

function elapsed(seconds: number | string | null | undefined) {
  if (seconds == null) return "";
  const total = Number(seconds);
  const minutes = String(Math.floor(total / 60) % 60).padStart(2, "0");
  const rest = total % 60;
  return Math.floor(total / 3600) + ":" + minutes + (rest ? ":" + String(rest).padStart(2, "0") : "");
}

function secondsFromClock(clock: string) {
  if (!clock.trim()) return null;
  const parts = /^(\d+):([0-5]\d)(?::([0-5]\d))?$/.exec(clock.trim());
  if (!parts) return NaN;
  const total = Number(parts[1]) * 3600 + Number(parts[2]) * 60 + Number(parts[3] ?? 0);
  return total <= 2147483647 ? total : NaN;
}

export function SleepCorrection(props: Props) {
  const [open, setOpen] = useState(false);
  return <details onToggle={(event) => setOpen(event.currentTarget.open)}>
    <summary>{labels.sleepCorrection}</summary>
    {open && <Editor {...props} />}
  </details>;
}

function Editor({ day, source, zone, onSaved }: Props) {
  const [detail, setDetail] = useState<Detail>();
  const [clock, setClock] = useState("");
  const [score, setScore] = useState("");
  const [message, setMessage] = useState("");
  const [conflict, setConflict] = useState(false);
  const [busy, setBusy] = useState(false);
  const [reload, setReload] = useState(0);
  useEffect(() => {
    const request = new AbortController();
    setDetail(undefined);
    ownerApi.GET(endpoint, { params: { path: { day, source } }, signal: request.signal })
      .then(requireData).then((value) => {
        if (request.signal.aborted) return;
        setDetail(value);
        setClock(elapsed(value.latest?.seconds));
        setScore(String(value.latest?.score ?? ""));
        setConflict(false);
      }).catch(() => { if (!request.signal.aborted) setMessage(labels.sleepCorrectionReadFailed); });
    return () => request.abort();
  }, [day, source, reload]);
  function refresh() { setMessage(""); setReload((value) => value + 1); }
  const seconds = secondsFromClock(clock);
  const correctedScore = score === "" ? null : Number(score);
  const changed = detail && (seconds !== (detail.latest?.seconds ?? null) || correctedScore !== (detail.latest?.score ?? null));
  const previous = detail?.latest;
  const sourceChanged = previous && detail && (previous.originalSeconds !== detail.original.seconds || previous.originalScore !== detail.original.score);
  async function save(event: React.FormEvent) {
    event.preventDefault();
    if (!detail || busy || conflict) return;
    if (Number.isNaN(seconds)) { setMessage(labels.sleepCorrectionInvalidTime); return; }
    setBusy(true);
    setMessage("");
    try {
      await ownerApi.PUT(endpoint, {
        params: { path: { day, source }, header: writeHeaders },
        body: { expectedRevision: detail.latest?.version ?? 0, originalSeconds: detail.original.seconds,
          originalScore: detail.original.score, seconds, score: correctedScore },
      });
      setMessage(labels.saved);
      setReload((value) => value + 1);
      onSaved();
    } catch (e) {
      const stale = e instanceof RequestError && e.status === 409;
      setConflict(stale);
      setMessage(stale ? labels.sleepCorrectionConflict : labels.sleepCorrectionSaveFailed);
    } finally { setBusy(false); }
  }
  return <>
    {detail && <form onSubmit={save}>
      <p>{labels.importedSleepValues} · {elapsed(detail.original.seconds) || "—"} · {labels.sleepScore} {detail.original.score ?? "—"}</p>
      {detail.latest && <p>{labels.sleepCorrectionLast} · {new Date(detail.latest.recordedAt).toLocaleString("nl-NL", { timeZone: zone })} · {zone}</p>}
      {sourceChanged && <p>{labels.sleepSourceAtCorrection} · {elapsed(previous.originalSeconds) || "—"} · {labels.sleepScore} {previous.originalScore ?? "—"}</p>}
      <p>{labels.sleepCorrectionHelp}</p>
      <label>{labels.correctedSleepDuration}
        <input type="text" value={clock} disabled={busy} placeholder="7:05" onChange={(event) => setClock(event.target.value)} />
      </label>
      <label>{labels.correctedSleepScore}
        <input type="number" min="0" max="100" step="any" value={score} disabled={busy} onChange={(event) => setScore(event.target.value)} />
      </label>
      <button disabled={busy || conflict || !changed}>{labels.save}</button>
    </form>}
    {message && <p role="status">{message}</p>}
    {!detail && !message && <p role="status">{labels.loadingMeasurements}</p>}
    {(conflict || (!detail && message === labels.sleepCorrectionReadFailed)) && <button onClick={refresh}>{labels.reloadSleepCorrection}</button>}
  </>;
}
