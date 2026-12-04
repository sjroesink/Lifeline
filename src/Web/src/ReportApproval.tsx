import { useEffect, useState, type ReactNode } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

type Preview = { tool: string; selection: string; result: unknown };

export function ReportApproval({ preview, client }: { preview: Preview; client: string }) {
  const [grant, setGrant] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function approve() {
    setBusy(true);
    setError("");
    try {
      const issued = await api<{ grant: string }>("/shares", "POST", {
        tool: preview.tool, result: preview, client: client || null,
      });
      setGrant(issued.grant);
    } catch (e) { setError((e as Error).message); }
    finally { setBusy(false); }
  }
  return <>
    <pre className="report-preview" tabIndex={0} aria-label={labels.reportPreview}>
      {JSON.stringify(preview, null, 2)}
    </pre>
    <button type="button" disabled={busy || !!grant} onClick={approve}>{labels.grantOnce}</button>
    {grant && <label>{labels.mcpCode}
      <input readOnly value={grant} onFocus={e => e.target.select()} />
    </label>}
    {error && <p role="alert">{error}</p>}
  </>;
}

export function ShareReport({ title, preview, children }: { title: string; preview: Preview; children?: ReactNode }) {
  const [open, setOpen] = useState(false);
  const [clients, setClients] = useState<string[]>();
  const [client, setClient] = useState("");
  const [error, setError] = useState("");
  useEffect(() => {
    if (!open) return;
    let active = true;
    setError("");
    setClients(undefined);
    setClient("");
    api<string[]>("/mcp/clients").then(ids => { if (active) setClients(ids); })
      .catch((e: Error) => { if (active) setError(e.message); });
    return () => { active = false; };
  }, [open]);
  return <details onToggle={e => setOpen(e.currentTarget.open)}>
    <summary>{title}</summary>
    {open && clients && <>
      {children}
      <label>{labels.reportRecipient}
        <select value={client} onChange={e => setClient(e.target.value)}>
          <option value="">{labels.localStdioClient}</option>
          {clients.map(id => <option key={id} value={id}>{id}</option>)}
        </select>
      </label>
      <ReportApproval key={JSON.stringify([client, preview])} preview={preview} client={client} />
    </>}
    {error && <p role="alert">{error}</p>}
  </details>;
}
