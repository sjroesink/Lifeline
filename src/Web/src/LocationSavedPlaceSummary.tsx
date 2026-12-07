import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import { locationElapsed } from "./locationHistory";
import { LocationSavedPlaceRhythm } from "./LocationSavedPlaceRhythm";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Summary = components["schemas"]["SavedPlaceSummaryReport"];
type Place = components["schemas"]["SavedLocationPlace"];
type Period = { from: string; to: string };
const dayMs = 86_400_000;
const minimumDay = "1970-01-01";
const maximumDay = "9998-12-31";
const dateLabel = new Intl.DateTimeFormat("nl-NL", { weekday: "short", day: "numeric", month: "short", timeZone: "UTC" });

export function LocationSavedPlaceSummary({
  place, day, open,
}: {
  place: Place;
  day: string;
  open: (match: { id: string; day: string }) => void;
}) {
  const [period, setPeriod] = useState<Period>(() => ({
    from: new Date(Math.max(Date.parse(minimumDay), Date.parse(day) - 6 * dayMs)).toISOString().slice(0, 10),
    to: day,
  }));
  const [query, setQuery] = useState(period);
  const [report, setReport] = useState<Summary>();
  const [busy, setBusy] = useState(true);
  const [failed, setFailed] = useState(false);
  const [rhythm, setRhythm] = useState(false);
  const valid = period.from >= minimumDay && period.to <= maximumDay && period.from <= period.to &&
    Date.parse(period.to) - Date.parse(period.from) <= 30 * dayMs;
  useEffect(() => {
    const request = new AbortController();
    setBusy(true);
    setFailed(false);
    setReport(undefined);
    ownerApi.GET("/api/v1/location-history/place-summary", {
      params: { query: { place: place.id, ...query } },
      signal: request.signal,
    }).then(requireData)
      .then((response) => { if (!request.signal.aborted) setReport(response); })
      .catch(() => { if (!request.signal.aborted) setFailed(true); })
      .finally(() => { if (!request.signal.aborted) setBusy(false); });
    return () => request.abort();
  }, [place.id, query]);
  const clock = report && new Intl.DateTimeFormat("nl-NL", {
    timeZone: report.zone, hour: "2-digit", minute: "2-digit", timeZoneName: "shortOffset",
  });
  const include = report && period.from === query.from && period.to === query.to;
  const hasRhythm = !!report?.weekdays?.length;
  const showRhythm = rhythm && hasRhythm;
  return (
    <section aria-label={labels.locationPlaceSummary} className="location-hours">
      <h3>{place.name}</h3>
      <form className="location-search-fields" onSubmit={(event) => {
        event.preventDefault();
        if (valid) setQuery({ ...period });
      }}>
        <label>
          {labels.locationSearchFrom}
          <input type="date" min={minimumDay} max={maximumDay} required value={period.from}
            onChange={(event) => setPeriod({ ...period, from: event.target.value })} />
        </label>
        <label>
          {labels.locationSearchTo}
          <input type="date" min={minimumDay} max={maximumDay} required value={period.to}
            onChange={(event) => setPeriod({ ...period, to: event.target.value })} />
        </label>
        <button disabled={!valid || busy}>{labels.locationPlaceSummaryShow}</button>
      </form>
      {!valid && <p role="status">{labels.locationPlaceSummaryDates}</p>}
      {busy && <p role="status">{labels.locationSearchLoading}</p>}
      {failed && <p role="status">{labels.locationPlaceSummaryFailed}</p>}
      {include && hasRhythm && <div className="segments">
        <button type="button" aria-pressed={!rhythm} onClick={() => setRhythm(false)}>{labels.locationRhythmVisitsTab}</button>
        <button type="button" aria-pressed={rhythm} onClick={() => setRhythm(true)}>{labels.locationRhythmTab}</button>
      </div>}
      {include && showRhythm && <LocationSavedPlaceRhythm report={report} open={open} />}
      {include && !showRhythm && (
        <>
          <p>{labels.locationPlaceSummaryInfo}</p>
          <p>{labels.locationPlaceSummaryDays.replace("{count}", String(report.days.filter((entry) => Number(entry.visits) > 0).length))}</p>
          <div className="location-place-table">
            <table className="analysis-table">
              <thead>
                <tr>
                  <th scope="col">{labels.locationPlaceSummaryDate}</th>
                  <th scope="col">{labels.locationPlaceSummaryVisits}</th>
                  <th scope="col">{labels.locationPlaceSummaryArrival}</th>
                  <th scope="col">{labels.locationPlaceSummaryDeparture}</th>
                  <th scope="col">{labels.locationPlaceSummaryStay}</th>
                  <th scope="col">{labels.locationPlaceSummaryEvidence}</th>
                </tr>
              </thead>
              <tbody>
                {report.days.map((row) => {
                  const caption = dateLabel.format(Date.parse(row.day));
                  const visitId = row.visitId;
                  const evidence = [
                    row.hasLocationData ? labels.locationPlaceSummaryRecorded : labels.locationCalendarEmpty,
                    row.erased && labels.locationCalendarErased,
                    row.estimated && labels.locationPlaceSummaryEstimated,
                    row.unknownEnd && labels.locationPlaceSummaryMissingEnd,
                    row.truncated && labels.locationPlaceSummaryTruncated,
                  ].filter(Boolean).join(" · ");
                  return (
                    <tr key={row.day}>
                      <th scope="row">{visitId
                        ? <button className="subtle" type="button" onClick={() => open({ id: visitId, day: row.day })}>{caption}</button>
                        : caption}</th>
                      <td>{row.visits}</td>
                      <td>{row.arrivalMs == null ? "—" : clock?.format(Number(row.arrivalMs))}</td>
                      <td>{row.departureMs == null ? "—" : clock?.format(Number(row.departureMs))}</td>
                      <td>{row.stayMs == null ? "—" : locationElapsed(Number(row.stayMs))}</td>
                      <td>{evidence}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
}
