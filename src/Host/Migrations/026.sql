CREATE FUNCTION night_environment_segments(sleep_start timestamptz, sleep_end timestamptz,
    local_zone text, selected_source uuid DEFAULT NULL)
RETURNS TABLE(id uuid,label text,unit text,value double precision,state text,
    starts timestamptz,ends timestamptz)
LANGUAGE sql STABLE PARALLEL SAFE AS $$
    SELECT s.id,s.label,p.unit,p.value,p.state,greatest(p.observed_at,lo),least(p.next_at,hi)
    FROM sources s JOIN source_windows w ON w.source_id=s.id AND w.dataset='history'
    CROSS JOIN LATERAL (
        SELECT greatest(w.day::timestamp AT TIME ZONE local_zone,sleep_start) lo,
            least((w.day+1)::timestamp AT TIME ZONE local_zone,w.received_at,sleep_end) hi
    ) bounds CROSS JOIN LATERAL (
        SELECT value,unit,state,observed_at,lead(observed_at,1,hi) OVER(ORDER BY observed_at) next_at
        FROM points WHERE source_id=s.id AND dataset=w.dataset AND day=w.day AND metric='environment'
          AND observed_at<hi
    ) p WHERE s.kind='ha' AND (selected_source IS NULL OR s.id=selected_source) AND sleep_end>sleep_start
      AND w.day BETWEEN (sleep_start AT TIME ZONE local_zone)::date AND (sleep_end AT TIME ZONE local_zone)::date
      AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=s.id AND x.day=w.day)
      AND least(p.next_at,hi)>greatest(p.observed_at,lo)
$$;

CREATE OR REPLACE FUNCTION night_environment(sleep_start timestamptz, sleep_end timestamptz,
    local_zone text, selected_source uuid DEFAULT NULL)
RETURNS TABLE(id uuid,label text,unit text,weighted_sum double precision,covered_seconds double precision)
LANGUAGE sql STABLE PARALLEL SAFE AS $$
    SELECT id,label,unit,sum(value*extract(epoch FROM ends-starts))::float8,
        sum(extract(epoch FROM ends-starts))::float8
    FROM night_environment_segments(sleep_start,sleep_end,local_zone,selected_source)
    WHERE value>'-Infinity'::float8 AND value<'Infinity'::float8 GROUP BY id,label,unit
$$;
