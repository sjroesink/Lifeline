import labels from "./locales/nl.json";

const bands = {
  all: labels.allHours,
  night: labels.nightHours,
  morning: labels.morningHours,
  afternoon: labels.afternoonHours,
  evening: labels.eveningHours,
};

export function EnergyTimeBand({ value, change }: { value: string; change: (value: string) => void }) {
  return (
    <label>
      {labels.timeOfDay}
      <select value={value} onChange={(event) => change(event.target.value)}>
        {Object.entries(bands).map(([key, name]) => <option key={key} value={key}>{name}</option>)}
      </select>
    </label>
  );
}
