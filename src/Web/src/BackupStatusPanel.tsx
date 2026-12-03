import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type Status = components["schemas"]["BackupStatus"];

export function BackupStatusPanel({ zone }: { zone: string }) {
  const [status, setStatus] = useState<Status>();
  const [error, setError] = useState(false);
  const [open, setOpen] = useState(false);
  useEffect(() => {
    if (!open) return;
    const controller = new AbortController();
    setError(false);
    setStatus(undefined);
    ownerApi
      .GET("/api/v1/maintenance/backup-status", { signal: controller.signal })
      .then(requireData)
      .then((data) => {
        if (!controller.signal.aborted) setStatus(data);
      })
      .catch(() => {
        if (!controller.signal.aborted) setError(true);
      });
    return () => controller.abort();
  }, [open]);
  function timestamp(value: string) {
    return (
      <time dateTime={value}>
        {new Date(value).toLocaleString("nl-NL", {
          timeZone: zone,
          dateStyle: "long",
          timeStyle: "short",
        })}
      </time>
    );
  }
  function age(value: string, checked: string) {
    const hours = Math.max(
      0,
      Math.floor((Date.parse(checked) - Date.parse(value)) / 3600000),
    );
    if (hours < 1) return labels.backupLessThanHour;
    return new Intl.RelativeTimeFormat("nl-NL").format(
      hours < 48 ? -hours : -Math.floor(hours / 24),
      hours < 48 ? "hour" : "day",
    );
  }
  return (
    <details onToggle={(event) => setOpen(event.currentTarget.open)}>
      <summary>{labels.backupAndRecovery}</summary>
      {error ? (
        <p role="alert">{labels.backupStatusError}</p>
      ) : status ? (
        <dl>
          <dt>{labels.latestBackup}</dt>
          <dd>
            {status.lastBackupAt ? (
              <>
                {timestamp(status.lastBackupAt)} ·{" "}
                {age(status.lastBackupAt, status.checkedAt)}
              </>
            ) : (
              labels.backupNotReported
            )}
          </dd>
          <dt>{labels.lastRestoreDrill}</dt>
          <dd>
            {status.lastVerifiedRestoreAt
              ? timestamp(status.lastVerifiedRestoreAt)
              : labels.restoreNotReported}
          </dd>
          {status.verifiedSnapshotAt && (
            <>
              <dt>{labels.testedBackup}</dt>
              <dd>{timestamp(status.verifiedSnapshotAt)}</dd>
            </>
          )}
        </dl>
      ) : (
        open && <p role="status">{labels.loadingBackupStatus}</p>
      )}
    </details>
  );
}
