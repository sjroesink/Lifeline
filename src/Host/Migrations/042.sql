CREATE TABLE manual_location_trips (
    id uuid PRIMARY KEY,
    name text NOT NULL CHECK (char_length(btrim(name)) BETWEEN 1 AND 160),
    start_ms bigint NOT NULL CHECK (start_ms >= 0),
    end_ms bigint NOT NULL CHECK (end_ms > start_ms AND end_ms < 253370764800000),
    latitude double precision NOT NULL CHECK (latitude BETWEEN -90 AND 90),
    longitude double precision NOT NULL CHECK (longitude BETWEEN -180 AND 180),
    end_latitude double precision NOT NULL CHECK (end_latitude BETWEEN -90 AND 90),
    end_longitude double precision NOT NULL CHECK (end_longitude BETWEEN -180 AND 180),
    mode text CHECK (mode IN ('WALKING','RUNNING','CYCLING','IN_PASSENGER_VEHICLE','IN_BUS','IN_TRAIN',
        'IN_SUBWAY','IN_TRAM','IN_FERRY','FLYING','UNKNOWN')),
    recorded_at timestamptz NOT NULL DEFAULT now(),
    revision uuid NOT NULL
);
CREATE INDEX manual_location_trip_period ON manual_location_trips USING gist (int8range(start_ms,end_ms,'[)'));
CREATE TABLE erased_manual_trips (id uuid PRIMARY KEY);
