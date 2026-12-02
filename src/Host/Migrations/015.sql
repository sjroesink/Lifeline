-- Earlier activity imports also marked incomplete pages as finished. Recheck those days at the normal worker pace.
INSERT INTO sync_jobs(source_id, day)
SELECT w.source_id, w.day FROM source_windows w JOIN sources s ON s.id=w.source_id
WHERE w.dataset='activities' AND s.kind='garmin-extra' AND s.entity='activities'
    AND NOT EXISTS (SELECT FROM excluded_days x WHERE x.source_id=w.source_id AND x.day=w.day)
ON CONFLICT(source_id, day) DO UPDATE SET due_at=least(sync_jobs.due_at, now())
WHERE sync_jobs.last_error IS NULL;
