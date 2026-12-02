-- Earlier Recorder imports stored arrays without unit provenance. Re-read only affected windows.
INSERT INTO sync_jobs(source_id, day)
SELECT w.source_id, w.day FROM source_windows w JOIN sources s ON s.id=w.source_id
WHERE s.kind='ha' AND w.dataset='hourly' AND w.record_count>0
    AND EXISTS (SELECT FROM raw_records r WHERE r.source_id=w.source_id AND r.day=w.day
        AND r.dataset='hourly' AND jsonb_typeof(r.payload)='array')
    AND EXISTS (SELECT FROM points p WHERE p.source_id=w.source_id AND p.day=w.day AND p.dataset='hourly' AND p.unit='')
    AND NOT EXISTS (SELECT FROM excluded_days x WHERE x.source_id=w.source_id AND x.day=w.day)
ON CONFLICT(source_id, day) DO UPDATE SET due_at=least(sync_jobs.due_at, now())
WHERE sync_jobs.last_error IS NULL;
