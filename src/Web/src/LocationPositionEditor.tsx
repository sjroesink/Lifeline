import { useEffect, useMemo, useRef, useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import LocationMap from "./LocationMap";
import type { Coordinate, LocationItem } from "./locationHistory";
import labels from "./locales/nl.json";

export default function LocationPositionEditor({
  day,
  item,
  items,
  localBasemap,
  close,
  refresh,
}: {
  day: string;
  item: LocationItem;
  items: LocationItem[];
  localBasemap: boolean;
  close: () => void;
  refresh: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const focus = useMemo(() => ({ id: item.id }), [item.id]);
  const editor = useRef<HTMLElement>(null);

  useEffect(() => {
    editor.current?.scrollIntoView({ block: "start" });
    editor.current?.focus({ preventScroll: true });
  }, []);

  async function save(position: Coordinate | null) {
    if (busy || !item.visitId) return;
    setBusy(true);
    setError("");
    try {
      const { response } = await ownerApi.POST(
        "/api/v1/location-history/visit-position",
        {
          params: { header: writeHeaders },
          body: {
            day,
            visitId: item.visitId,
            latitude: position?.[1] ?? null,
            longitude: position?.[0] ?? null,
            revision: item.visitName?.revision ?? null,
          },
        },
      );
      if (response.status === 404 || response.status === 409) {
        setError(labels.locationCorrectionStale);
        refresh();
        return;
      }
      if (!response.ok) throw new Error("Visit position update failed.");
      close();
      refresh();
    } catch {
      setError(labels.locationCorrectionFailed);
    } finally {
      setBusy(false);
    }
  }

  return (
    <section ref={editor} tabIndex={-1} aria-label={labels.locationEditPosition}>
      <p>{labels.locationMapCenterInstruction}</p>
      <LocationMap
        items={items}
        localBasemap={localBasemap}
        selected={item.id}
        focus={focus}
        select={() => {}}
        picker={{ save: (point) => void save(point), busy }}
      />
      {item.visitName?.position && (
        <button type="button" disabled={busy} onClick={() => void save(null)}>
          {labels.locationRestorePosition}
        </button>
      )}
      <button type="button" disabled={busy} onClick={close}>
        {labels.cancel}
      </button>
      {error && <p role="alert">{error}</p>}
    </section>
  );
}
