import { useState } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";
import { GpxRouteUpload } from "./GpxRouteUpload";

export function RouteManager({ today, openDay }: { today: string; openDay: (day: string) => void }) {
  const [from, setFrom] = useState(today), [to, setTo] = useState(today);
  const [totals, setTotals] = useState<components["schemas"]["RouteTotals"]>();
  const [confirm, setConfirm] = useState(false), [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState("");
  function reset() { setTotals(undefined); setConfirm(false); setNotice(""); }
  async function review() {
    setBusy(true);
    reset();
    try { setTotals(requireData(await ownerApi.GET("/api/v1/routes/summary", { params: { query: { from, to } } }))); }
    catch { setNotice(labels.routeFailed); }
    finally { setBusy(false); }
  }
  async function erase() {
    setBusy(true);
    try {
      const result = await ownerApi.POST("/api/v1/routes/erase", { params: { header: writeHeaders }, body: { from, to } });
      if (!result.response.ok) throw new Error("Route erasure failed.");
      reset();
      setNotice(labels.routeErased);
    } catch { setNotice(labels.routeFailed); }
    finally { setBusy(false); }
  }
  return <section className="panel">
    <h2>{labels.phoneRoutes}</h2>
    <form onSubmit={e => { e.preventDefault(); void review(); }}>
      <label>{labels.periodStart}<input disabled={busy} type="date" required value={from}
        onChange={e => { setFrom(e.target.value); reset(); }} /></label>
      <label>{labels.periodEnd}<input disabled={busy} type="date" required min={from} value={to}
        onChange={e => { setTo(e.target.value); reset(); }} /></label>
      <button disabled={busy}>{labels.reviewRoutes}</button>
    </form>
    {totals && <>
      <p>{labels.routeTotals.replace("{points}", String(totals.points)).replace("{sessions}", String(totals.sessions)).replace("{zone}", totals.zone)}</p>
      {Number(totals.points) > 0 && <a className="button" download href={"/api/v1/routes/gpx?" + new URLSearchParams({ from, to })}>{labels.routeGpx}</a>}
      {confirm ? <div>
        <p>{labels.routeEraseWarning.replace("{from}", from).replace("{to}", to).replace("{zone}", totals.zone)}</p>
        <button disabled={busy} onClick={() => void erase()}>{labels.routeEraseConfirm}</button>
        <button disabled={busy} onClick={() => setConfirm(false)}>{labels.cancel}</button>
      </div> : <button disabled={busy} onClick={() => setConfirm(true)}>{labels.routeErase}</button>}
    </>}
    {notice && <p role="status">{notice}</p>}
    <GpxRouteUpload openDay={openDay} onImported={reset} />
  </section>;
}
