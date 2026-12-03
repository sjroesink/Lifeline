import { useState } from "react";
import { api, type SourceStatus } from "./data";
import { MomentField, momentAt } from "./EntryMoment";
import labels from "./locales/nl.json";

export function HomeEntityMapping({
  source,
  zone,
  reload,
}: {
  source: SourceStatus;
  zone: string;
  reload: () => Promise<void>;
}) {
  const [entity, setEntity] = useState("");
  const [split, setSplit] = useState(false);
  const [change, setChange] = useState(() => momentAt(null, zone));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  return (
    <details>
      <summary>{labels.renamedEntityId}</summary>
      <p>
        {labels.currentEntity} <code>{source.entity}</code>
      </p>
      {source.earlierEntities?.map((period) => (
        <p key={period.until}>
          <code>{period.entity}</code> · {labels.untilChange}{" "}
          {new Date(period.until).toLocaleString("nl-NL", {
            timeZone: zone,
            timeZoneName: "shortOffset",
          })}
        </p>
      ))}
      <form
        onSubmit={async (event) => {
          event.preventDefault();
          if (busy || (split && !change.instant)) return;
          setBusy(true);
          setError("");
          try {
            await api("/connections/" + source.id + "/sync", "POST", {
              action: "rename",
              entity: entity.trim(),
              expectedEntity: source.entity,
              effectiveAt: split ? change.instant : null,
            });
            await reload();
          } catch (reason) {
            setError((reason as Error).message);
          } finally {
            setBusy(false);
          }
        }}
      >
        <label>
          {labels.newEntityId}
          <input
            required
            value={entity}
            placeholder={source.entity}
            onChange={(event) => setEntity(event.target.value)}
          />
        </label>
        <label>
          {labels.entityHistoryLocation}
          <select
            value={split ? "split" : "moved"}
            onChange={(event) => setSplit(event.target.value === "split")}
          >
            <option value="moved">{labels.historyMovedWithEntity}</option>
            <option value="split">{labels.historyAtPreviousEntity}</option>
          </select>
        </label>
        {split && (
          <MomentField
            label={labels.entityChangedAt}
            zone={zone}
            value={change}
            onChange={setChange}
          />
        )}
        <p>{labels.entityHistoryHint}</p>
        <button
          disabled={
            busy ||
            !entity.trim() ||
            entity.trim() === source.entity ||
            (split && !change.instant)
          }
        >
          {labels.reconnect}
        </button>
        {error && <p role="alert">{error}</p>}
      </form>
    </details>
  );
}
