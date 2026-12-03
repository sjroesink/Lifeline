import { useState } from "react";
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
