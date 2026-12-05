import { useEffect, useRef, useState } from "react";
import { ownerApi, requireData } from "./data";
import { locationGeoJson } from "./locationGeoJson";
import labels from "./locales/nl.json";

export function LocationDayExport({ day }: { day: string }) {
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const request = useRef<AbortController | null>(null);

  useEffect(() => () => request.current?.abort(), []);

  async function download() {
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setMessage("");
    try {
      const report = requireData(await ownerApi.GET("/api/v1/location-history/day", {
        params: { query: { day } }, signal: controller.signal,
      }));
      if (controller.signal.aborted) return;
      if (report.day !== day) throw new Error("Unexpected timeline date.");
      const data = locationGeoJson(report);
      if (!data.features.length) {
        setMessage(labels.locationDayEmpty);
        return;
      }
      const url = URL.createObjectURL(new Blob([JSON.stringify(data)], { type: "application/geo+json" }));
      try {
        const link = document.createElement("a");
        link.href = url;
        link.download = `lifeline-locations-${day}.geojson`;
        link.click();
        if (data.truncated) setMessage(labels.locationExportTruncated);
      } finally {
        window.setTimeout(() => URL.revokeObjectURL(url), 1000);
      }
    } catch {
      if (!controller.signal.aborted) setMessage(labels.locationExportFailed);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  return <>
    <button type="button" disabled={busy} onClick={download}>{labels.locationExportGeoJson}</button>
    {busy && <p role="status">{labels.locationExportLoading}</p>}
    {message && <p role="status">{message}</p>}
  </>;
}
