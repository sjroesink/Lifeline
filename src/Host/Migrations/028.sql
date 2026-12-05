CREATE TABLE google_timeline_records (
    id text PRIMARY KEY CHECK (length(id) = 64),
    kind text NOT NULL CHECK (kind IN ('visit', 'trip', 'path', 'position')),
    start_ms bigint NOT NULL CHECK (start_ms >= 0),
    end_ms bigint NOT NULL CHECK (end_ms >= start_ms AND end_ms <= 253370764799999),
    start_offset_minutes smallint NOT NULL CHECK (start_offset_minutes BETWEEN -840 AND 840),
    end_offset_minutes smallint NOT NULL CHECK (end_offset_minutes BETWEEN -840 AND 840),
    latitude double precision CHECK (latitude BETWEEN -90 AND 90),
    longitude double precision CHECK (longitude BETWEEN -180 AND 180),
    end_latitude double precision CHECK (end_latitude BETWEEN -90 AND 90),
    end_longitude double precision CHECK (end_longitude BETWEEN -180 AND 180),
    place_id text,
    place_name text,
    category text,
    probability double precision CHECK (probability BETWEEN 0 AND 1),
    distance_meters double precision CHECK (distance_meters >= 0 AND distance_meters < 'Infinity'::double precision),
    accuracy_meters double precision CHECK (accuracy_meters >= 0 AND accuracy_meters < 'Infinity'::double precision),
    altitude_meters double precision CHECK (abs(altitude_meters) < 'Infinity'::double precision),
    speed_meters_per_second double precision CHECK (speed_meters_per_second >= 0 AND speed_meters_per_second < 'Infinity'::double precision),
    track_id text CHECK (length(track_id) = 64),
    gap_before boolean NOT NULL,
    ingested_at timestamptz NOT NULL DEFAULT now(),
    CHECK ((latitude IS NULL) = (longitude IS NULL)),
    CHECK ((end_latitude IS NULL) = (end_longitude IS NULL)),
    CHECK (kind NOT IN ('path', 'position') OR (start_ms = end_ms AND latitude IS NOT NULL)),
    CHECK ((kind = 'path') = (track_id IS NOT NULL))
);

CREATE INDEX google_timeline_coverage ON google_timeline_records
    USING gist (int8range(start_ms, greatest(end_ms, start_ms + 1), '[)'));
CREATE INDEX google_timeline_interval ON google_timeline_records(kind, start_ms, end_ms)
    WHERE kind IN ('visit', 'trip');
