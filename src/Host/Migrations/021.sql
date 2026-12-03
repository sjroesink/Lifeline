CREATE TABLE route_points (
    device_id uuid NOT NULL,
    id uuid NOT NULL,
    session_id uuid NOT NULL,
    observed_ms bigint NOT NULL,
    received_ms bigint NOT NULL,
    elapsed_nanos bigint NOT NULL,
    latitude double precision NOT NULL CHECK (latitude BETWEEN -90 AND 90),
    longitude double precision NOT NULL CHECK (longitude BETWEEN -180 AND 180),
    accuracy_meters real CHECK (accuracy_meters >= 0),
    provider text NOT NULL,
    precise_permission boolean NOT NULL,
    profile text NOT NULL,
    interval_seconds integer NOT NULL CHECK (interval_seconds BETWEEN 1 AND 7200),
    gap_before boolean NOT NULL,
    zone text NOT NULL,
    mock boolean NOT NULL,
    accepted_by uuid NOT NULL,
    ingested_at timestamptz NOT NULL,
    PRIMARY KEY (device_id, id)
);
CREATE INDEX route_points_time ON route_points(observed_ms);
CREATE TABLE erased_route_periods (
    id uuid PRIMARY KEY,
    start_ms bigint NOT NULL,
    end_ms bigint NOT NULL CHECK (end_ms > start_ms),
    UNIQUE(start_ms,end_ms)
);
