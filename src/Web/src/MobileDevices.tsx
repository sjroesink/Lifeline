import { useEffect, useState } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

export function MobileDevices() {
  const [devices, setDevices] = useState<components["schemas"]["PairedDevice"][]>([]);
  const [label, setLabel] = useState("");
  const [pairing, setPairing] = useState<components["schemas"]["PairingCode"]>();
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
    {pairing && <p role="status">{labels.phoneCode} <strong>{pairing.code}</strong>{" "}
      {labels.phoneCodeUntil} {new Date(pairing.expiresAt).toLocaleTimeString()}</p>}
    <button disabled={busy} onClick={() => void act(load)}>{labels.refreshPhones}</button>
    {devices.map(device => <p key={device.id}>{device.label}{" "}
      <button disabled={busy} onClick={() => void act(async () => {
        const result = await ownerApi.DELETE("/api/v1/mobile-devices/{id}", {
          params: { path: { id: device.id }, header: writeHeaders },
        });
        if (!result.response.ok) throw new Error("Device revocation failed.");
        await load();
      })}>{labels.revokePhone}</button></p>)}
    {failed && <p role="alert">{labels.phoneManagementFailed}</p>}
  </section>;
}
