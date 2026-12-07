import { useState } from "react";
import { ownerApi, writeHeaders } from "./data";
import type { LocationItem } from "./locationHistory";
import labels from "./locales/nl.json";

export function LocationVisitNameEditor({
  day,
  visit,
  allowReuse,
  allowRadius,
  onSaved,
}: {
  day: string;
  visit: LocationItem;
  allowReuse?: boolean;
  allowRadius?: boolean;
  onSaved: () => void;
}) {
  const [editing, setEditing] = useState(false);
  const [name, setName] = useState("");
  const [reuseName, setReuseName] = useState(false);
  const [radius, setRadius] = useState("100");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const showRadius = !!allowRadius && !!allowReuse && reuseName && visit.shapes.some((shape) => shape.length > 0);
  const meters = Number(radius);
  const validRadius = Number.isInteger(meters) && meters >= 25 && meters <= 5000;

  async function save(nextName: string | null) {
    if (!visit.visitId || busy || (nextName != null && showRadius && !validRadius)) return;
    setBusy(true);
    setError("");
    try {
      const { response } = await ownerApi.POST(
        "/api/v1/location-history/visit-name",
        {
          params: { header: writeHeaders },
          body: {
            day,
            visitId: visit.visitId,
            name: nextName,
            revision: visit.visitName?.revision ?? null,
            reuseName: allowReuse ? nextName != null && reuseName : undefined,
            radiusMeters: nextName != null && showRadius ? meters : undefined,
          },
        },
      );
      if (response.status === 409 || response.status === 404) {
        setError(labels.locationVisitNameStale);
        onSaved();
        return;
      }
      if (!response.ok) throw new Error("Visit name update failed.");
      setEditing(false);
      onSaved();
    } catch {
      setError(labels.locationVisitNameFailed);
    } finally {
      setBusy(false);
    }
  }

  if (!editing) {
    return (
      <button
        type="button"
        onClick={() => {
          setName(visit.placeName ?? "");
          setReuseName(!!visit.visitName?.reuseName);
          setRadius(String(visit.visitName?.radiusMeters ?? 100));
          setEditing(true);
          setError("");
        }}
      >
        {labels.locationNameVisit}
      </button>
    );
  }
  return (
    <form
      className="location-search-fields"
      onSubmit={(event) => {
        event.preventDefault();
        if (name.trim()) void save(name.trim());
      }}
    >
      <label>
        {labels.locationSearchName}
        <input
          value={name}
          onChange={(event) => setName(event.target.value)}
          maxLength={160}
          required
          autoComplete="off"
        />
      </label>
      {allowReuse && visit.canReuseName && (
        <label className="location-reuse-option">
          <input
            type="checkbox"
            checked={reuseName}
            onChange={(event) => setReuseName(event.target.checked)}
            disabled={busy}
          />
          {labels.locationReuseVisitName}
        </label>
      )}
      {showRadius && (
        <label>
          {labels.locationSavedPlaceRadiusInput}
          <input type="number" inputMode="numeric" min={25} max={5000} step={1} required
            value={radius} disabled={busy} onChange={(event) => setRadius(event.target.value)} />
        </label>
      )}
      <button disabled={busy || !name.trim() || (showRadius && !validRadius)}>
        {labels.locationVisitNameSave}
      </button>
      {visit.visitName?.name && (
        <button type="button" disabled={busy} onClick={() => void save(null)}>
          {labels.locationVisitNameReset}
        </button>
      )}
      <button type="button" disabled={busy} onClick={() => setEditing(false)}>
        {labels.cancel}
      </button>
      {error && <span role="alert">{error}</span>}
    </form>
  );
}
