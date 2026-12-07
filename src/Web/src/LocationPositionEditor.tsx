import { useEffect, useMemo, useRef, useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import LocationMap from "./LocationMap";
import type { Coordinate, LocationItem } from "./locationHistory";
import { OsmPlaceResults, useOsmPlaceSearch } from "./OsmPlaceResults";
import type { OsmPlaceSuggestion } from "./locationOsmSuggestions";
import labels from "./locales/nl.json";

export default function LocationPositionEditor({
  day,
  item,
  items,
  localBasemap,
  canEditNames,
  initialSuggestion,
  close,
  refresh,
}: {
  day: string;
  item: LocationItem;
  items: LocationItem[];
  localBasemap: boolean;
  canEditNames: boolean;
  initialSuggestion?: OsmPlaceSuggestion;
  close: () => void;
  refresh: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const { state: suggestions, search } = useOsmPlaceSearch();
  const [preview, setPreview] = useState(initialSuggestion);
  const [useName, setUseName] = useState(false);
  const focus = useMemo(() => preview ? null : { id: item.id }, [item.id, preview]);
  const editor = useRef<HTMLElement>(null);
  const recordedPosition = item.sourcePosition ?? item.shapes[0]?.[0];
  const [longitude, latitude] = recordedPosition ?? [];

  useEffect(() => {
    if (localBasemap && longitude !== undefined && latitude !== undefined) {
      void search([longitude, latitude]);
    }
  }, [localBasemap, longitude, latitude, search]);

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
            name: position && useName && canEditNames && !item.visitName?.reuseName ? preview?.name : undefined,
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
      {localBasemap && recordedPosition && (
        <div className="location-search">
          <OsmPlaceResults state={suggestions} busy={busy} selected={preview?.key} choose={setPreview} />
          {suggestions.kind === "error" && (
            <button type="button" className="subtle" disabled={busy} onClick={() => void search(recordedPosition)}>
              {labels.locationOsmSuggest}
            </button>
          )}
          {preview && (
            <>
              <p role="status">{labels.locationOsmPreview.replace("{name}", preview.name)}</p>
              {canEditNames && !item.visitName?.reuseName && (
                <label className="check location-reuse-option">
                  <input type="checkbox" checked={useName} disabled={busy}
                    onChange={(event) => setUseName(event.target.checked)} />
                  {labels.locationOsmUseName}
                </label>
              )}
            </>
          )}
        </div>
      )}
      <LocationMap
        items={items}
        localBasemap={localBasemap}
        selected={item.id}
        focus={focus}
        initialPosition={preview?.position}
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
