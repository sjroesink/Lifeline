CREATE TABLE screen_intervals (
    device_id uuid NOT NULL,
    id uuid NOT NULL,
    start_ms bigint NOT NULL CHECK (start_ms > 0),
    end_ms bigint NOT NULL CHECK (end_ms <= 253402300799999 AND end_ms > start_ms AND end_ms - start_ms <= 86400000),
    interactive boolean NOT NULL,
    accepted_by uuid NOT NULL,
    ingested_at timestamptz NOT NULL,
    PRIMARY KEY (device_id, id)
);
CREATE INDEX screen_intervals_device_time ON screen_intervals(device_id,start_ms);
CREATE TABLE erased_screen_periods (
    id uuid PRIMARY KEY,
    start_ms bigint NOT NULL,
    end_ms bigint NOT NULL CHECK (end_ms > start_ms),
    UNIQUE(start_ms,end_ms)
);
