-- Refetch days for which a previous importer received individual or hourly oxygen readings.
INSERT INTO sync_jobs(source_id,day)
SELECT DISTINCT r.source_id,r.day FROM raw_records r JOIN sources s ON s.id=r.source_id
WHERE s.kind='garmin-extra' AND s.entity='spo2' AND r.dataset='spo2'
    AND (r.payload @? '$.spO2SingleValues ? (@.type() == "array" && @.size() > 0)'
        OR r.payload @? '$.spO2HourlyAverages ? (@.type() == "array" && @.size() > 0)')
    AND NOT EXISTS (SELECT FROM excluded_days x WHERE x.source_id=r.source_id AND x.day=r.day)
ON CONFLICT(source_id,day) DO UPDATE SET due_at=least(sync_jobs.due_at,now())
WHERE sync_jobs.last_error IS NULL;
