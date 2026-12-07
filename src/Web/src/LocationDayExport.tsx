import { useEffect, useRef, useState } from "react";
import { dayShift, ownerApi, requireData } from "./data";
import { locationGeoJson, locationPeriodGeoJson } from "./locationGeoJson";
import labels from "./locales/nl.json";

const earliest = "1970-01-01";
const latest = "9998-12-31";
const dayMs = 86_400_000;

export function LocationDayExport({ day, hasLocations }: { day: string; hasLocations: boolean }) {
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [expanded, setExpanded] = useState(false);
  const [from, setFrom] = useState(() => {
    const first = dayShift(day, -6);
    return first < earliest ? earliest : first;
  });
  const [to, setTo] = useState(day);
  const request = useRef<AbortController | null>(null);
  const dayCount = (Date.parse(to) - Date.parse(from)) / dayMs + 1;
  const valid = from >= earliest && to <= latest && dayCount >= 1 && dayCount <= 31;

  useEffect(() => () => request.current?.abort(), []);

  async function download(period: boolean) {
    if (request.current || (period && !valid)) return;
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setMessage("");
    try {
      const data = period ? await fetchPeriod() : await fetchDay();
      if (controller.signal.aborted) return;
      if (!data.features.length) {
        setMessage(period ? labels.locationExportPeriodEmpty : labels.locationDayEmpty);
        return;
      }
      const url = URL.createObjectURL(new Blob([JSON.stringify(data)], { type: "application/geo+json" }));
      try {
        const link = document.createElement("a");
        link.href = url;
        link.download = `lifeline-locations-${period ? `${from}--${to}` : day}.geojson`;
        link.click();
        if (data.truncated) setMessage(period ? labels.locationExportPeriodTruncated : labels.locationExportTruncated);
      } finally {
        window.setTimeout(() => URL.revokeObjectURL(url), 1000);
      }
    } catch {
      if (!controller.signal.aborted) setMessage(labels.locationExportFailed);
    } finally {
      if (request.current === controller) {
        request.current = null;
        if (!controller.signal.aborted) setBusy(false);
      }
    }

    async function fetchDay() {
      const report = requireData(await ownerApi.GET("/api/v1/location-history/day", {
        params: { query: { day } }, signal: controller.signal,
      }));
      controller.signal.throwIfAborted();
      if (report.day !== day) throw new Error("Unexpected timeline date.");
      return locationGeoJson(report);
    }

    async function fetchPeriod() {
      const report = requireData(await ownerApi.GET("/api/v1/location-history/export-period", {
        params: { query: { from, to } }, signal: controller.signal,
      }));
      controller.signal.throwIfAborted();
      if (report.from !== from || report.to !== to || report.days.length !== dayCount ||
        report.days.some((entry, index) => entry.day !== dayShift(from, index) || entry.zone !== report.zone))
        throw new Error("Unexpected timeline period.");
      return locationPeriodGeoJson(report);
    }
  }

  return <>
    {hasLocations && <button type="button" disabled={busy} onClick={() => void download(false)}>{labels.locationExportGeoJson}</button>}
    <details className="location-search" onToggle={(event) => setExpanded(event.currentTarget.open)}>
      <summary>{labels.locationExportPeriod}</summary>
      {expanded && <form className="location-search-fields" aria-label={labels.locationExportPeriod} onSubmit={(event) => {
        event.preventDefault();
        void download(true);
      }}>
        <label>{labels.locationSearchFrom}
          <input type="date" min={earliest} max={latest} required value={from} disabled={busy}
            onChange={(event) => setFrom(event.target.value)} />
        </label>
        <label>{labels.locationSearchTo}
          <input type="date" min={earliest} max={latest} required value={to} disabled={busy}
            onChange={(event) => setTo(event.target.value)} />
        </label>
        <button disabled={busy || !valid}>{labels.locationExportPeriodDownload}</button>
      </form>}
      {expanded && !valid && <p role="status">{labels.locationPlaceSummaryDates}</p>}
    </details>
    {busy && <p role="status">{labels.locationExportLoading}{" "}<button type="button" onClick={() => {
      request.current?.abort();
      request.current = null;
      setBusy(false);
    }}>{labels.cancel}</button></p>}
    {message && <p role="status">{message}</p>}
  </>;
}
