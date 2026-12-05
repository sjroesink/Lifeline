CREATE TABLE manual_location_visits (
    id uuid PRIMARY KEY,
    name text NOT NULL CHECK (char_length(btrim(name)) BETWEEN 1 AND 160),
    start_ms bigint NOT NULL CHECK (start_ms >= 0),
    end_ms bigint NOT NULL CHECK (end_ms >= start_ms AND end_ms < 253370764800000),
    latitude double precision NOT NULL CHECK (latitude BETWEEN -90 AND 90),
    longitude double precision NOT NULL CHECK (longitude BETWEEN -180 AND 180),
    recorded_at timestamptz NOT NULL DEFAULT now(),
    revision uuid NOT NULL
);
CREATE INDEX manual_location_visit_period ON manual_location_visits USING gist
    (int8range(start_ms,greatest(end_ms,start_ms+1),'[)'));
CREATE TABLE erased_manual_visits (id uuid PRIMARY KEY);
