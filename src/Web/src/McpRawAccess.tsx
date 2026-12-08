import { useState, type FormEvent } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

type Credential = { id: string; label: string; expiresAt: string };
type Issued = { token: string; expiresAt: string };

export function McpRawAccess() {
  const [credentials, setCredentials] = useState<Credential[]>();
  const [label, setLabel] = useState("");
  const [days, setDays] = useState(30);
  const [issued, setIssued] = useState<Issued>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(false);

  async function load() {
    setCredentials(await api<Credential[]>("/mcp/raw-credentials"));
  }

  async function perform(action: () => Promise<void>) {
    setBusy(true);
    setError(false);
    try { await action(); }
    catch { setError(true); }
    finally { setBusy(false); }
  }

  function issue(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    void perform(async () => {
      setIssued(await api<Issued>("/mcp/raw-credentials", "POST", { label, days }));
      setLabel("");
      await load();
    });
  }

  function download(token: string) {
    const url = URL.createObjectURL(new Blob([token + "\n"], { type: "text/plain" }));
    const link = document.createElement("a");
    link.href = url;
    link.download = "lifeline-mcp.key";
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  return <section className="panel" aria-labelledby="raw-access-heading">
    <h2 id="raw-access-heading">{labels.rawAccess}</h2>
    <details onToggle={event => {
      if (event.currentTarget.open && !busy) void perform(load);
      else if (!event.currentTarget.open) setIssued(undefined);
    }}>
      <summary>{labels.rawManageKeys}</summary>
      <p>{labels.rawAccessDescription}</p>
      <form onSubmit={issue}>
        <fieldset disabled={busy}>
          <label>{labels.rawClientName}
            <input value={label} onChange={event => setLabel(event.target.value)} required maxLength={80} />
          </label>
          <label>{labels.rawLifetime}
            <input type="number" value={days || ""} onChange={event => setDays(Number(event.target.value))}
              required min={1} max={365} />
          </label>
          <button type="submit" disabled={!label.trim() || days < 1 || days > 365}>{labels.rawCreateKey}</button>
        </fieldset>
      </form>
      {issued && <>
        <p>{labels.rawSetup}</p>
        <label>{labels.rawNewKey}
          <input readOnly value={issued.token} onFocus={event => event.currentTarget.select()} />
        </label>
        <div className="actions">
          <button type="button" onClick={() => download(issued.token)}>{labels.rawDownloadKey}</button>
          <button type="button" onClick={() => setIssued(undefined)}>{labels.rawHideKey}</button>
        </div>
      </>}
      {credentials && <ul>
        {credentials.map(credential => <li key={credential.id}>
          <span>{credential.label} · {labels.rawExpires} {new Date(credential.expiresAt).toLocaleDateString("nl-NL")}</span>
          <button type="button" disabled={busy} onClick={() => void perform(async () => {
            await api("/mcp/raw-credentials/" + credential.id, "DELETE");
            setIssued(undefined);
            await load();
          })}>{labels.rawRevoke}</button>
        </li>)}
      </ul>}
      {error && <p role="alert">{labels.rawManageError}</p>}
    </details>
  </section>;
}
