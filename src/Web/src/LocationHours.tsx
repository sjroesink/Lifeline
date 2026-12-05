import labels from "./locales/nl.json";
import type { LocationDay } from "./locationHistory";

const sources = [
  { field: "google", name: labels.locationGoogle },
  { field: "phone", name: labels.locationHoursPhone },
  { field: "manual", name: labels.locationManualLocation },
  { field: "erased", name: labels.locationCalendarErased },
] as const;

export function LocationHours({ hours, zone }: { hours: NonNullable<LocationDay["hours"]>; zone: string }) {
  const clock = new Intl.DateTimeFormat("nl-NL", {
    timeZone: zone, hour: "2-digit", minute: "2-digit", timeZoneName: "shortOffset",
  });
  return (
    <details className="location-hours">
      <summary>{labels.locationHours}</summary>
      <p>{labels.locationHoursDetail}</p>
      <table className="analysis-table">
        <thead>
          <tr>
            <th scope="col">{labels.locationHoursWindow}</th>
            <th scope="col">{labels.locationHoursAvailable}</th>
          </tr>
        </thead>
        <tbody>
          {hours.map((hour) => {
            const names = sources.filter(({ field }) => hour[field]).map(({ name }) => name);
            return (
              <tr key={hour.startMs}>
                <th scope="row">{clock.format(Number(hour.startMs))} – {clock.format(Number(hour.endMs))}</th>
                <td>{names.length ? names.join(" · ") : labels.locationCalendarEmpty}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </details>
  );
}
