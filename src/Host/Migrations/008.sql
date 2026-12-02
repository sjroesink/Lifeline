ALTER TABLE sources DROP CONSTRAINT sources_kind_check;
ALTER TABLE sources ADD CHECK(kind IN ('garmin','ha','weather','air','garmin-extra','garmin-file'));
ALTER TABLE sources ADD CHECK(kind <> 'garmin-file' OR paused);

CREATE VIEW garmin_activity_records AS
SELECT p.source_id,s.kind,s.label,p.observed_at,
       max(p.state) FILTER (WHERE p.metric='activity') AS sport,
       max(p.value) FILTER (WHERE p.metric='activity.duration') AS duration,
       max(p.value) FILTER (WHERE p.metric='activity.distance') AS distance
FROM points p JOIN sources s ON s.id=p.source_id
WHERE p.dataset IN ('activities','fit-v1') AND p.metric IN ('activity','activity.duration','activity.distance')
GROUP BY p.source_id,s.kind,s.label,p.observed_at;

CREATE VIEW garmin_activities AS
SELECT r.*, CASE WHEN other.candidates=0 THEN 'single'
                 WHEN other.candidates=1 AND other.matches=1 THEN 'matched'
                 ELSE 'review' END AS overlap
FROM garmin_activity_records r CROSS JOIN LATERAL (
    SELECT count(*) AS candidates,
           count(*) FILTER (WHERE abs(q.duration-r.duration)<=1 AND abs(q.distance-r.distance)<=1) AS matches
    FROM garmin_activity_records q WHERE q.observed_at=r.observed_at AND q.kind<>r.kind
) other
WHERE NOT (r.kind='garmin-file' AND other.candidates=1 AND other.matches=1);
