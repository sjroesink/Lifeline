import { useCallback, useEffect, useRef, useState } from "react";
import type { Coordinate } from "./locationHistory";
import { suggestOsmPlaces, type OsmPlaceSuggestion } from "./locationOsmSuggestions";
import labels from "./locales/nl.json";

type SearchState =
  | { kind: "idle" | "loading" | "error" }
  | { kind: "results"; places: OsmPlaceSuggestion[] };

export function useOsmPlaceSearch() {
  const [state, setState] = useState<SearchState>({ kind: "idle" });
  const lookup = useRef<AbortController | null>(null);

  useEffect(() => () => lookup.current?.abort(), []);

  const search = useCallback(async (center: Coordinate) => {
    lookup.current?.abort();
    const request = new AbortController();
    lookup.current = request;
    setState({ kind: "loading" });
    try {
      const places = await suggestOsmPlaces(center, request.signal);
      if (!request.signal.aborted) setState({ kind: "results", places });
    } catch {
      if (!request.signal.aborted) setState({ kind: "error" });
    }
  }, []);

  function clear() {
    lookup.current?.abort();
    setState({ kind: "idle" });
  }

  return { state, search, clear };
}

export function NearbyOsmPlace({ center, review }: {
  center: Coordinate;
  review: (place: OsmPlaceSuggestion) => void;
}) {
  const { state, search } = useOsmPlaceSearch();
  const [longitude, latitude] = center;
  useEffect(() => { void search([longitude, latitude]); }, [longitude, latitude, search]);
  const place = state.kind === "results" ? state.places[0] : undefined;
  return place && (
    <button type="button" className="subtle" onClick={() => review(place)}>
      {labels.locationOsmNearbyVisit.replace("{meters}", String(Math.round(place.distanceMeters)))
        .replace("{name}", place.name)}
    </button>
  );
}

export function OsmPlaceResults({ state, busy, manual = false, selected, choose }: {
  state: SearchState;
  busy: boolean;
  manual?: boolean;
  selected?: string;
  choose: (place: OsmPlaceSuggestion) => void;
}) {
  if (state.kind === "loading") return <p role="status">{labels.locationOsmLoading}</p>;
  if (state.kind === "error") return <p role="status">{labels.locationOsmFailed}</p>;
  if (state.kind !== "results") return null;
  if (state.places.length === 0) return <p role="status">{labels.locationOsmEmpty}</p>;

  return (
    <>
      {manual && <p>{labels.locationOsmManualGuide}</p>}
      <ol className="location-items" aria-label={manual ? labels.locationOsmManualResults : labels.locationOsmResults}>
        {state.places.map((place) => (
          <li className="location-item" key={place.key}>
            <button type="button" className="location-item-body" disabled={busy}
              aria-pressed={manual ? undefined : selected === place.key} onClick={() => choose(place)}>
              <strong>{place.name}</strong>
              <small>{(manual ? labels.locationOsmManualDistance : labels.locationOsmDistance)
                .replace("{meters}", String(Math.round(place.distanceMeters)))}</small>
            </button>
          </li>
        ))}
      </ol>
      <small>© <a href="https://www.openstreetmap.org/copyright">{labels.locationOsmAttribution}</a></small>
    </>
  );
}
