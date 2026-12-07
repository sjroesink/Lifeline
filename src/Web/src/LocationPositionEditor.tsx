import { useEffect, useMemo, useRef, useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import LocationMap from "./LocationMap";
import type { Coordinate, LocationItem } from "./locationHistory";
import { suggestOsmPlaces, type OsmPlaceSuggestion } from "./locationOsmSuggestions";
import labels from "./locales/nl.json";

export default function LocationPositionEditor({
  day,
  item,
  items,
  localBasemap,
  canEditNames,
  close,
  refresh,
}: {
  day: string;
  item: LocationItem;
  items: LocationItem[];
  localBasemap: boolean;
  canEditNames: boolean;
  close: () => void;
  refresh: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [suggestions, setSuggestions] = useState<OsmPlaceSuggestion[]>();
  const [suggestionBusy, setSuggestionBusy] = useState(false);
  const [suggestionError, setSuggestionError] = useState(false);
  const [preview, setPreview] = useState<OsmPlaceSuggestion>();
  const [useName, setUseName] = useState(false);
  const focus = useMemo(() => preview ? null : { id: item.id }, [item.id, preview]);
  const editor = useRef<HTMLElement>(null);
  const lookup = useRef<AbortController | null>(null);
  const recordedPosition = item.sourcePosition ?? item.shapes[0]?.[0];

  useEffect(() => {
    editor.current?.scrollIntoView({ block: "start" });
    editor.current?.focus({ preventScroll: true });
    return () => lookup.current?.abort();
  }, []);

  async function findPlaces() {
    if (!recordedPosition || suggestionBusy || busy) return;
    lookup.current?.abort();
    const request = new AbortController();
    lookup.current = request;
    setSuggestionBusy(true);
    setSuggestionError(false);
    try {
      const places = await suggestOsmPlaces(recordedPosition, request.signal);
      if (!request.signal.aborted) setSuggestions(places);
    } catch {
      if (!request.signal.aborted) setSuggestionError(true);
    } finally {
      if (!request.signal.aborted) setSuggestionBusy(false);
    }
  }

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
          <button type="button" className="subtle" disabled={busy || suggestionBusy} onClick={() => void findPlaces()}>
            {labels.locationOsmSuggest}
          </button>
          {suggestionBusy && <p role="status">{labels.locationOsmLoading}</p>}
          {suggestionError && <p role="status">{labels.locationOsmFailed}</p>}
          {suggestions?.length === 0 && !suggestionBusy && !suggestionError && (
            <p role="status">{labels.locationOsmEmpty}</p>
          )}
          {!!suggestions?.length && (
            <ol className="location-items" aria-label={labels.locationOsmResults}>
              {suggestions.map((place) => (
                <li className="location-item" key={place.key}>
                  <button type="button" className="location-item-body" disabled={busy}
                    aria-pressed={preview?.key === place.key}
                    onClick={() => setPreview(place)}>
                    <strong>{place.name}</strong>
                    <small>{labels.locationOsmDistance.replace("{meters}", String(Math.round(place.distanceMeters)))}</small>
                  </button>
                </li>
              ))}
            </ol>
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
          {!!suggestions?.length && (
            <small>© <a href="https://www.openstreetmap.org/copyright">{labels.locationOsmAttribution}</a></small>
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
