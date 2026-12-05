import { useEffect, useState } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";
import { buildPairingUri, normalizeHttpsOrigin, PairingQr } from "./PairingQr";

const storedOriginKey = "lifeline.pairingOrigin";

function initialQrOrigin(): string {
  if (typeof window === "undefined") return "";
  if (window.location.protocol === "https:") return window.location.origin;
  try {
    return window.localStorage.getItem(storedOriginKey) ?? "";
  } catch {
    return "";
  }
}

export function MobileDevices() {
  const [devices, setDevices] = useState<components["schemas"]["PairedDevice"][]>([]);
  const [label, setLabel] = useState("");
  const [pairing, setPairing] = useState<components["schemas"]["PairingCode"]>();
  const [qrOriginInput, setQrOriginInput] = useState(initialQrOrigin);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);

  async function load() {
    setDevices(requireData(await ownerApi.GET("/api/v1/mobile-devices")));
  }
  useEffect(() => { load().catch(() => setFailed(true)); }, []);

  async function act(work: () => Promise<void>) {
    setBusy(true);
    setFailed(false);
    try { await work(); } catch { setFailed(true); } finally { setBusy(false); }
  }

  const isHttpsPage = typeof window !== "undefined" && window.location.protocol === "https:";
  const effectiveOrigin = normalizeHttpsOrigin(isHttpsPage ? window.location.origin : qrOriginInput);
  const qrPayload = pairing && effectiveOrigin ? buildPairingUri(effectiveOrigin, pairing.code) : null;

  return <section className="panel">
    <h2>{labels.pairedPhones}</h2>
    <form onSubmit={event => {
      event.preventDefault();
      void act(async () => {
        setPairing(requireData(await ownerApi.POST("/api/v1/mobile-devices/pairing", {
          params: { header: writeHeaders }, body: { label: label.trim() },
        })));
      });
    }}>
      <label>{labels.phoneName}<input required maxLength={80} value={label}
        onChange={event => setLabel(event.target.value)} /></label>
      <button disabled={busy || !label.trim()}>{labels.createPhoneCode}</button>
    </form>
    {pairing && <div className="pairing-box">
      <p role="status">{labels.phoneCode} <strong>{pairing.code}</strong>{" "}
        {labels.phoneCodeUntil} {new Date(pairing.expiresAt).toLocaleTimeString()}</p>
      {!isHttpsPage && (
        <label className="pairing-origin-input">
          {labels.phoneQrOrigin}
          <input
            type="url"
            placeholder="https://lifeline.voorbeeld.ts.net"
            value={qrOriginInput}
            onChange={event => {
              const next = event.target.value;
              setQrOriginInput(next);
              try { window.localStorage.setItem(storedOriginKey, next); } catch { /* ignore storage errors */ }
            }}
          />
        </label>
      )}
      {qrPayload && effectiveOrigin ? (
        <div className="pairing-qr">
          <PairingQr value={qrPayload} label={labels.phoneQrLabel} />
          <div className="pairing-qr-copy">
            <strong>{labels.phoneQrTitle}</strong>
            <p>{labels.phoneQrHint}</p>
            <p className="pairing-qr-meta">{labels.phoneQrServer}: <code>{effectiveOrigin}</code></p>
          </div>
        </div>
      ) : (
        <p className="pairing-qr-meta">{labels.phoneQrHttpsNeeded}</p>
      )}
    </div>}
    <button disabled={busy} onClick={() => void act(load)}>{labels.refreshPhones}</button>
    {devices.length > 0 && <p>{labels.phoneLocationAccessHelp}</p>}
    {devices.map(device => <p key={device.id}>{device.label}{" "}
      <button disabled={busy} onClick={() => void act(async () => {
        const result = await ownerApi.DELETE("/api/v1/mobile-devices/{id}", {
          params: { path: { id: device.id }, header: writeHeaders },
        });
        if (!result.response.ok) throw new Error("Device revocation failed.");
        await load();
      })}>{labels.revokePhone}</button>
      <label className="check">
        <input type="checkbox" checked={!!device.locationHistoryAccess} disabled={busy}
          onChange={event => {
            const enabled = event.target.checked;
            void act(async () => {
              const result = await ownerApi.PUT("/api/v1/mobile-devices/{id}/location-history", {
                params: { path: { id: device.id }, header: writeHeaders }, body: { enabled },
              });
              if (!result.response.ok) throw new Error("Device location access update failed.");
              await load();
            });
          }} />{labels.phoneLocationAccess}
      </label>
      {device.locationHistoryAccess && <label className="check">
        <input type="checkbox" checked={!!device.locationNameEdit} disabled={busy}
          onChange={event => {
            const enabled = event.target.checked;
            void act(async () => {
              const result = await ownerApi.PUT("/api/v1/mobile-devices/{id}/location-name-edit", {
                params: { path: { id: device.id }, header: writeHeaders }, body: { enabled },
              });
              if (!result.response.ok) throw new Error("Device location name permission update failed.");
              await load();
            });
          }} />{labels.phoneLocationNameEdit}
      </label>}
      {device.locationHistoryAccess && <label className="check">
        <input type="checkbox" checked={!!device.locationCorrectionEdit} disabled={busy}
          onChange={event => {
            const enabled = event.target.checked;
            void act(async () => {
              const result = await ownerApi.PUT("/api/v1/mobile-devices/{id}/location-correction-edit", {
                params: { path: { id: device.id }, header: writeHeaders }, body: { enabled },
              });
              if (!result.response.ok) throw new Error("Device location correction permission update failed.");
              await load();
            });
          }} />{labels.phoneLocationCorrectionEdit}
      </label>}
      {device.locationHistoryAccess && <label className="check">
        <input type="checkbox" checked={!!device.locationManualEdit} disabled={busy}
          onChange={event => {
            const enabled = event.target.checked;
            void act(async () => {
              const result = await ownerApi.PUT("/api/v1/mobile-devices/{id}/location-manual-edit", {
                params: { path: { id: device.id }, header: writeHeaders }, body: { enabled },
              });
              if (!result.response.ok) throw new Error("Device manual visit permission update failed.");
              await load();
            });
          }} />{labels.phoneLocationManualEdit}
      </label>}
      {device.locationHistoryAccess && <label className="check">
        <input type="checkbox" checked={!!device.locationManualTripEdit} disabled={busy}
          onChange={event => {
            const enabled = event.target.checked;
            void act(async () => {
              const result = await ownerApi.PUT("/api/v1/mobile-devices/{id}/location-manual-trip-edit", {
                params: { path: { id: device.id }, header: writeHeaders }, body: { enabled },
              });
              if (!result.response.ok) throw new Error("Device manual trip permission update failed.");
              await load();
            });
          }} />{labels.phoneLocationManualTripEdit}
      </label>}
      {device.locationHistoryAccess && <label className="check">
        <input type="checkbox" checked={!!device.googleTimelineImport} disabled={busy}
          onChange={event => {
            const enabled = event.target.checked;
            void act(async () => {
              const result = await ownerApi.PUT("/api/v1/mobile-devices/{id}/google-timeline-import", {
                params: { path: { id: device.id }, header: writeHeaders }, body: { enabled },
              });
              if (!result.response.ok) throw new Error("Device Google Timeline import permission update failed.");
              await load();
            });
          }} />{labels.phoneGoogleTimelineImport}
      </label>}
      {device.locationHistoryAccess && <label className="check">
        <input type="checkbox" checked={!!device.googleTimelineErase} disabled={busy}
          onChange={event => {
            const enabled = event.target.checked;
            void act(async () => {
              const result = await ownerApi.PUT("/api/v1/mobile-devices/{id}/google-timeline-erase", {
                params: { path: { id: device.id }, header: writeHeaders }, body: { enabled },
              });
              if (!result.response.ok) throw new Error("Device Google record erasure permission update failed.");
              await load();
            });
          }} />{labels.phoneGoogleTimelineErase}
      </label>}
    </p>)}
    {failed && <p role="alert">{labels.phoneManagementFailed}</p>}
  </section>;
}
