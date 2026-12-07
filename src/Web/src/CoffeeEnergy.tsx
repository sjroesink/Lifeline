import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import { EnergyTimeBand } from "./EnergyTimeBand";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Report = components["schemas"]["CoffeeEnergyReport"];
type Props = { end: string; days: number; onDay: (day: string) => void };
const number = new Intl.NumberFormat("nl-NL", { maximumFractionDigits: 2 });
const date = new Intl.DateTimeFormat("nl-NL", { dateStyle: "medium", timeZone: "UTC" });
const formatMinutes = (value: string | number) => labels.locationDurationMinutes.replace("{value}", number.format(Number(value)));

export function CoffeeEnergy({ end, days, onDay }: Props) {
  const [band, setBand] = useState("all");
  return (
    <section aria-label={labels.coffeeEnergyQuestion}>
      <h3>{labels.coffeeEnergyQuestion}</h3>
      <EnergyTimeBand value={band} change={setBand} />
      <Answer key={[end, days, band].join("/")} end={end} days={days} band={band} onDay={onDay} />
    </section>
  );
}

function Answer({ end, days, band, onDay }: Props & { band: string }) {
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState(false);
  const [showDays, setShowDays] = useState(false);
  useEffect(() => {
    const request = new AbortController();
    ownerApi.GET("/api/v1/analyses/coffee-energy", { params: { query: { end, days, band } }, signal: request.signal })
      .then(requireData)
      .then((response) => { if (!request.signal.aborted) setReport(response); })
      .catch(() => { if (!request.signal.aborted) setError(true); });
    return () => request.abort();
  }, [end, days, band]);

  if (error) return <p role="alert">{labels.coffeeEnergyUnavailable}</p>;
  if (!report) return <p role="status">{labels.calculating}</p>;
  const coverage = labels.coffeeEnergyCoverage.replace("{reported}", String(report.days.length))
    .replace("{days}", String(report.calendarDays)).replace("{checkIns}", String(report.checkIns));
  const formatRange = (from: number, to: number) => {
    const template = from === 0 ? labels.coffeeEnergyFirstBand
      : to === Number(report.maxLagMinutes) ? labels.coffeeEnergyLastBand : labels.coffeeEnergyMiddleBand;
    return template.replace("{from}", String(from)).replace("{to}", String(to));
  };
  return (
    <div aria-live="polite">
      <p>{coverage} · {report.zone}</p>
      {!Number(report.checkIns) && <p>{labels.coffeeEnergyNoCheckIns}</p>}
      {!!Number(report.checkIns) && (
        <>
          <dl>
            <dt>{labels.coffeeEnergyMatched}</dt><dd>{report.matched}</dd>
            <dt>{labels.coffeeEnergyNoCoffee}</dt><dd>{report.noRecordedCoffee}</dd>
            <dt>{labels.coffeeEnergySameTime}</dt><dd>{report.sameTime}</dd>
            {report.medianDailyDelayMinutes != null && <>
              <dt>{labels.coffeeEnergyTypicalDailyDelay}</dt><dd>{formatMinutes(report.medianDailyDelayMinutes)}</dd>
            </>}
          </dl>
          {Number(report.matched) > 0 ? <div className="series-days">
            <table className="analysis-table">
              <thead><tr>
                <th scope="col">{labels.coffeeEnergyDelay}</th>
                <th scope="col">{labels.reportedDays}</th>
                <th scope="col">{labels.observations}</th>
                <th scope="col">{labels.energyMedian}</th>
              </tr></thead>
              <tbody>
                {report.groups.map((group) => (
                  <tr key={group.fromMinutes}>
                    <th scope="row">{formatRange(Number(group.fromMinutes), Number(group.toMinutes))}</th>
                    <td>{group.days}</td>
                    <td>{group.checkIns}</td>
                    <td>{group.medianScore == null ? "—" : number.format(Number(group.medianScore))}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div> : <p>{labels.coffeeEnergyNoPairs}</p>}
          <p>{labels.coffeeEnergyMethod}</p>
          <details onToggle={(event) => setShowDays(event.currentTarget.open)}>
            <summary>{labels.coffeeEnergyViewDays}</summary>
            {showDays && <div className="series-days">
              <table className="analysis-table" aria-label={labels.coffeeEnergyViewDays}>
                <thead><tr>
                  <th scope="col">{labels.weekday}</th>
                  <th scope="col">{labels.coffeeEnergyMatched}</th>
                  <th scope="col">{labels.coffeeEnergyNoCoffee}</th>
                  <th scope="col">{labels.coffeeEnergySameTime}</th>
                  <th scope="col">{labels.coffeeEnergyTypicalDelay}</th>
                </tr></thead>
                <tbody>
                  {report.days.map((row) => (
                    <tr key={row.day}>
                      <th scope="row">
                        <button className="subtle" type="button" onClick={() => onDay(row.day)}>
                          <time dateTime={row.day}>{date.format(Date.parse(row.day))}</time>
                        </button>
                      </th>
                      <td>{row.matched}</td>
                      <td>{row.noRecordedCoffee}</td>
                      <td>{row.sameTime}</td>
                      <td>{row.medianDelayMinutes == null ? "—" : formatMinutes(row.medianDelayMinutes)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>}
          </details>
        </>
      )}
    </div>
  );
}
