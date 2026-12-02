-- Sum state durations inside both the sleep episode and an imported history window.
CREATE FUNCTION night_environment(sleep_start timestamptz, sleep_end timestamptz, local_zone text,
    selected_source uuid DEFAULT NULL)
RETURNS TABLE(id uuid,label text,unit text,weighted_sum double precision,covered_seconds double precision)
LANGUAGE sql STABLE PARALLEL SAFE AS $$
    SELECT s.id,s.label,p.unit,sum(p.value*duration)::float8,sum(duration)::float8
    FROM sources s JOIN source_windows w ON w.source_id=s.id AND w.dataset='history'
    CROSS JOIN LATERAL (
        SELECT greatest(w.day::timestamp AT TIME ZONE local_zone,sleep_start) lo,
            least((w.day+1)::timestamp AT TIME ZONE local_zone,w.received_at,sleep_end) hi
    ) bounds CROSS JOIN LATERAL (
        SELECT value,unit,extract(epoch FROM least(next_at,hi)-greatest(observed_at,lo)) duration
        FROM (SELECT value,unit,observed_at,lead(observed_at,1,hi) OVER(ORDER BY observed_at) next_at
            FROM points WHERE source_id=s.id AND dataset=w.dataset AND day=w.day AND metric='environment'
              AND observed_at<hi) series
    ) p WHERE s.kind='ha' AND (selected_source IS NULL OR s.id=selected_source) AND sleep_end>sleep_start
      AND w.day BETWEEN (sleep_start AT TIME ZONE local_zone)::date AND (sleep_end AT TIME ZONE local_zone)::date
      AND p.value IS NOT NULL AND duration>0
    GROUP BY s.id,s.label,p.unit
$$;
