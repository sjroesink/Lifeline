CREATE TABLE night_corrections (
    source_id uuid NOT NULL,
    day date NOT NULL,
    revision integer NOT NULL CHECK (revision > 0),
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    original_seconds integer,
    original_score double precision,
    seconds integer CHECK (seconds >= 0),
    score double precision CHECK (score BETWEEN 0 AND 100),
    PRIMARY KEY (source_id, day, revision),
    FOREIGN KEY (source_id, day) REFERENCES nights ON DELETE CASCADE
);

CREATE VIEW effective_nights AS
SELECT n.source_id,n.day,n.start_at,n.end_at,coalesce(c.seconds,n.seconds) AS seconds,
    coalesce(c.score,n.score) AS score,coalesce(c.revision,0) AS revision,
    c.seconds IS NOT NULL AS duration_corrected,c.score IS NOT NULL AS score_corrected
FROM nights n
LEFT JOIN LATERAL (
    SELECT revision,seconds,score FROM night_corrections WHERE source_id=n.source_id AND day=n.day
    ORDER BY revision DESC LIMIT 1
) c ON true
WHERE NOT EXISTS (SELECT FROM excluded_days x WHERE x.source_id=n.source_id AND x.day=n.day);
