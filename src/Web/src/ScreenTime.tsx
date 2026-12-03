import { useEffect, useState } from "react";
import { ownerApi, requireData, time, writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Report = components["schemas"]["ScreenReport"];
const minutes = new Intl.NumberFormat("nl-NL", { maximumFractionDigits: 1 });

export function ScreenSleep({
  day,
  days,
  zone,
}: {
  day: string;
  days: number;
  zone: string;
}) {
  const [device, setDevice] = useState("");
  const [source, setSource] = useState("");
  const [report, setReport] = useState<Report>();
  const [failed, setFailed] = useState(false);
  const [limit, setLimit] = useState(7);
  useEffect(() => {
    const controller = new AbortController();
    setFailed(false);
    setReport(undefined);
    setLimit(7);
    ownerApi
      .GET("/api/v1/analyses/screen-before-sleep", {
        params: {
          query: {
            end: day,
            days,
            device: device || undefined,
            source: source || undefined,
          },
        },
        signal: controller.signal,
      })
      .then(requireData)
      .then((data) => {
        if (!controller.signal.aborted) setReport(data);
      })
      .catch(() => {
        if (!controller.signal.aborted) setFailed(true);
      });
    return () => controller.abort();
  }, [day, days, device, source]);
  return (
    <section className="panel">
      <h2>{labels.screenSleep}</h2>
      <p>{labels.screenSleepMethod}</p>
      {failed && <p role="alert">{labels.screenFailed}</p>}
      {report && (
        <>
          {report.devices.length > 1 && (
            <label>
              {labels.screenPhone}
              <select
                value={device}
                onChange={(event) => setDevice(event.target.value)}
              >
                <option value="">{labels.choose}</option>
                {report.devices.map((d) => (
                  <option key={d.id} value={d.id}>
                    {d.label || labels.screenPhone} · {d.id.slice(0, 8)}
                  </option>
                ))}
              </select>
            </label>
          )}
          {report.sources.length > 1 && (
            <label>
              {labels.screenSleepSource}
              <select
                value={source}
                onChange={(event) => setSource(event.target.value)}
              >
                <option value="">{labels.screenCombinedSources}</option>
                {report.sources.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.label} · {s.id.slice(0, 8)}
                  </option>
                ))}
              </select>
            </label>
          )}
          {report.devices.length === 0 ? (
            <p>{labels.screenNoPhone}</p>
          ) : (
            report.device && (
              <>
                <p>
                  {labels.screenUsable
                    .replace("{count}", String(report.usableNights))
                    .replace("{days}", String(days))}
                </p>
                <div style={{ overflowX: "auto" }}>
                  <table>
                    <thead>
                      <tr>
                        {[
                          labels.date,
                          labels.screenSleepStart,
                          labels.screenActiveMinutes,
                          labels.coverage,
                          labels.sleepScore,
                        ].map((label) => (
                          <th key={label} scope="col">
                            {label}
                          </th>
                        ))}
                      </tr>
                    </thead>
                    <tbody>
                      {report.nights.slice(0, limit).map((n) => (
                        <tr key={n.day}>
                          <th scope="row">{n.day}</th>
                          <td>
                            {n.ambiguous
                              ? labels.screenConflictingSleep
                              : n.sleepStart
                                ? time(n.sleepStart, zone)
                                : labels.unknown}
                          </td>
                          <td>
                            {n.interactiveMs == null
                              ? labels.unknown
                              : minutes.format(Number(n.interactiveMs) / 60000)}
                          </td>
                          <td>
                            {n.coveredMs == null
                              ? labels.unknown
                              : Math.floor(Number(n.coveredMs) / 36000) + "%"}
                          </td>
                          <td>{n.score ?? labels.unknown}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                {limit < report.nights.length && (
                  <button onClick={() => setLimit(limit + 30)}>
                    {labels.screenMoreNights}
                  </button>
                )}
              </>
            )
          )}
        </>
      )}
    </section>
  );
}

export function ScreenErasure({
  today,
  zone,
}: {
  today: string;
  zone: string;
}) {
  const [from, setFrom] = useState(today),
    [to, setTo] = useState(today);
  const [confirm, setConfirm] = useState(false),
    [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState("");
  async function erase() {
    setBusy(true);
    try {
      const reply = await ownerApi.POST("/api/v1/screen/erase", {
        params: { header: writeHeaders },
        body: { from, to },
      });
      setNotice(reply.response.ok ? labels.screenErased : labels.screenFailed);
    } catch {
      setNotice(labels.screenFailed);
    } finally {
      setBusy(false);
      setConfirm(false);
    }
  }
  return (
    <section className="panel">
      <h2>{labels.screenStorage}</h2>
      <details>
        <summary>{labels.screenErase}</summary>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            setNotice("");
            setConfirm(true);
          }}
        >
          <label>
            {labels.periodStart}
            <input
              disabled={busy}
              type="date"
              required
              value={from}
              onChange={(e) => {
                setFrom(e.target.value);
                setConfirm(false);
                setNotice("");
              }}
            />
          </label>
          <label>
            {labels.periodEnd}
            <input
              disabled={busy}
              type="date"
              required
              min={from}
              value={to}
              onChange={(e) => {
                setTo(e.target.value);
                setConfirm(false);
                setNotice("");
              }}
            />
          </label>
          {!confirm && (
            <button disabled={busy}>{labels.screenReviewErasure}</button>
          )}
        </form>
        {confirm && (
          <>
            <p>
              {labels.screenEraseWarning
                .replace("{from}", from)
                .replace("{to}", to)
                .replace("{zone}", zone)}
            </p>
            <button disabled={busy} onClick={() => void erase()}>
              {labels.screenEraseConfirm}
            </button>
            <button disabled={busy} onClick={() => setConfirm(false)}>
              {labels.cancel}
            </button>
          </>
        )}
        {notice && <p role="status">{notice}</p>}
      </details>
    </section>
  );
}
