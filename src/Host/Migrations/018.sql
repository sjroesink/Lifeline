-- Earlier sleep imports retained unclassified time and nighttime respiration only in the raw response.
INSERT INTO sync_jobs(source_id,day)
SELECT DISTINCT r.source_id,r.day FROM raw_records r JOIN sources s ON s.id=r.source_id
CROSS JOIN LATERAL (SELECT coalesce(r.payload->'dailySleepDTO',r.payload) AS dto) report
WHERE s.kind='garmin' AND r.dataset='sleep'
    AND (dto @? '$.unmeasurableSleepSeconds ? (@.type() == "number" && @ >= 0)'
        OR dto @? '$.averageRespirationValue ? (@.type() == "number" && @ > 0)')
    AND NOT EXISTS (SELECT FROM excluded_days x WHERE x.source_id=r.source_id AND x.day=r.day)
ON CONFLICT(source_id,day) DO UPDATE SET due_at=least(sync_jobs.due_at,now())
WHERE sync_jobs.last_error IS NULL;
