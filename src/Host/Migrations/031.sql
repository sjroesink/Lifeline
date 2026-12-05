ALTER TABLE mobile_devices ADD COLUMN location_name_edit boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT mobile_location_name_requires_read CHECK (NOT location_name_edit OR location_history_access);

CREATE TABLE location_visit_names (
    id uuid PRIMARY KEY,
    google_id text UNIQUE REFERENCES google_timeline_records(id) ON DELETE CASCADE,
    device_id uuid,
    point_id uuid,
    start_ms bigint NOT NULL CHECK (start_ms >= 0),
    end_ms bigint NOT NULL CHECK (end_ms >= start_ms AND end_ms <= 253402300799999),
    name text CHECK (name IS NULL OR length(name) BETWEEN 1 AND 160),
    revision uuid NOT NULL,
    FOREIGN KEY (device_id,point_id) REFERENCES route_points(device_id,id) ON DELETE CASCADE,
    UNIQUE (device_id,point_id),
    CHECK ((google_id IS NOT NULL AND device_id IS NULL AND point_id IS NULL)
        OR (google_id IS NULL AND device_id IS NOT NULL AND point_id IS NOT NULL))
);
CREATE INDEX location_visit_name_period ON location_visit_names
    USING gist (int8range(start_ms, greatest(end_ms,start_ms+1),'[)'));
