import { useEffect, useState } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import labels from "./locales/nl.json";

export function HomeAccount({ configured, change }: {
  configured: boolean;
  change: (value: boolean) => void;
}) {
  const [available, setAvailable] = useState<boolean>();
  const [replace, setReplace] = useState(false);
  const [token, setToken] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    const request = new AbortController();
    ownerApi.GET("/api/v1/home-assistant/account", { signal: request.signal }).then(requireData).then((status) => {
      if (!request.signal.aborted) {
        setAvailable(status.available);
        change(status.configured);
      }
    }).catch((reason: Error) => { if (!request.signal.aborted) setError(reason.message); });
    return () => request.abort();
  }, [change]);

  async function save() {
    setBusy(true);
    setError("");
    try {
      await ownerApi.PUT("/api/v1/home-assistant/account", { params: { header: writeHeaders }, body: { token } });
      change(true);
      setReplace(false);
      setToken("");
    } catch (reason) {
      setError((reason as Error).message);
    } finally {
      setBusy(false);
    }
  }

  return <details>
    <summary>{labels.homeAccount}</summary>
    {error && <p role="alert">{error}</p>}
    {available === false && <p>{labels.homeAccountAddressRequired}</p>}
    {configured && !replace && <>
      <p role="status">{labels.homeAccountStored}</p>
      <button type="button" onClick={() => setReplace(true)}>{labels.homeReplaceToken}</button>
    </>}
    {available && (!configured || replace) && <form onSubmit={(event) => { event.preventDefault(); void save(); }}>
      <label>{labels.homeAccountToken}
        <input type="password" autoComplete="new-password" required maxLength={8192} value={token} disabled={busy}
          onChange={(event) => setToken(event.target.value)} />
      </label>
      <button disabled={busy || !token.trim()}>{labels.homeSaveToken}</button>
      {replace && <button type="button" disabled={busy} onClick={() => { setReplace(false); setToken(""); setError(""); }}>
        {labels.cancel}
      </button>}
    </form>}
  </details>;
}
