import { useEffect, useState } from "react";
import { ownerApi, requireData, type SourceStatus } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type NightWindow = {
  day: string;
  zone: string;
  nightSource: string;
};

export function nightTime(value: string, zone: string) {
  return new Date(value).toLocaleString("nl-NL", {
    timeZone: zone, day: "numeric", month: "short", hour: "2-digit",
    minute: "2-digit", second: "2-digit", timeZoneName: "shortOffset",
  });
}

const kinds: Record<string, string> = {
  numeric: labels.sensorHistoryDetail,
  state: labels.sensorState,
  unavailable: labels.sensorHistoryUnavailable,
  gap: labels.sensorHistoryGap,
  hourly: labels.sensorHistoryHourly,
};

function SensorPage({ day, zone, nightSource, sensor }: NightWindow & { sensor: string }) {
  const [offsets, setOffsets] = useState([0]);
  const offset = offsets[offsets.length - 1];
  const [page, setPage] = useState<components["schemas"]["NightSensorPage"]>();
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const request = new AbortController();
    setPage(undefined);
    setFailed(false);
    ownerApi.GET("/api/v1/days/{day}/environment", {
      params: { path: { day }, query: { nightSource, sensor, offset } },
      signal: request.signal,
    }).then(requireData).then((result) => {
      if (!request.signal.aborted) setPage(result);
    }).catch(() => { if (!request.signal.aborted) setFailed(true); });
    return () => request.abort();
  }, [day, nightSource, sensor, offset]);
  if (failed) return <p role="alert">{labels.sensorHistoryError}</p>;
  if (!page) return <p role="status">{labels.loadingMeasurements}</p>;
  return <>
    <p>{labels.sensorHistoryResolution}</p>
    <div className="series-days"><table aria-label={labels.sensorHistory}>
      <thead><tr><th>{labels.sensorHistoryStart}</th><th>{labels.sensorHistoryEnd}</th>
        <th>{labels.sensorHistoryKind}</th><th>{labels.value}</th></tr></thead>
      <tbody>{page.intervals.map((row) => (
        <tr key={JSON.stringify([row.starts, row.ends, row.kind, row.unit])}>
          <td>{nightTime(row.starts, zone)}</td><td>{nightTime(row.ends, zone)}</td>
          <td>{kinds[row.kind] ?? row.kind}</td>
          <td>{row.value != null
            ? [row.value.toLocaleString("nl-NL", { maximumSignificantDigits: 12 }), row.unit].filter(Boolean).join(" ")
            : row.state || "—"}</td>
        </tr>
      ))}</tbody>
    </table></div>
    <div className="actions">
      {offsets.length > 1 && <button onClick={() => setOffsets(offsets.slice(0, -1))}>{labels.previousMeasurements}</button>}
      {page.nextOffset != null && <button onClick={() => setOffsets([...offsets, Number(page.nextOffset)])}>{labels.nextMeasurements}</button>}
    </div>
  </>;
}

function SensorPicker(props: NightWindow) {
  const [sources, setSources] = useState<SourceStatus[]>();
  const [sensor, setSensor] = useState("");
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const request = new AbortController();
    ownerApi.GET("/api/v1/connections", { signal: request.signal }).then(requireData).then((all) => {
      if (request.signal.aborted) return;
      const sensors = all.filter((source) => source.kind === "ha");
      setSources(sensors);
      if (sensors.length === 1) setSensor(sensors[0].id);
    }).catch(() => { if (!request.signal.aborted) setFailed(true); });
    return () => request.abort();
  }, []);
  if (failed) return <p role="alert">{labels.sensorHistoryError}</p>;
  if (!sources) return <p role="status">{labels.loadingMeasurements}</p>;
  if (!sources.length) return <p>{labels.sensorHistoryNoSource}</p>;
  return <>
    <label>{labels.roomSensor}
      <select value={sensor} onChange={(event) => setSensor(event.target.value)}>
        <option value="">{labels.sensorHistoryChoose}</option>
        {sources.map((s) => <option key={s.id} value={s.id}>{s.label} · {s.entity}{s.attribute && " · " + s.attribute}</option>)}
      </select>
    </label>
    {sensor && <SensorPage key={sensor} {...props} sensor={sensor} />}
  </>;
}

export function NightSensorHistory(props: NightWindow) {
  const [open, setOpen] = useState(false);
  return <details onToggle={(event) => setOpen(event.currentTarget.open)}>
    <summary>{labels.sensorHistory}</summary>
    {open && <SensorPicker {...props} />}
  </details>;
}
