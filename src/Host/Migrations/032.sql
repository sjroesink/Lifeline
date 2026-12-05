ALTER TABLE mobile_devices ADD COLUMN location_correction_edit boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT mobile_location_correction_requires_read CHECK (NOT location_correction_edit OR location_history_access);

ALTER TABLE location_visit_names ADD COLUMN arrival_ms bigint, ADD COLUMN departure_ms bigint,
    ADD CONSTRAINT location_visit_time_pair CHECK ((arrival_ms IS NULL AND departure_ms IS NULL) OR
        (arrival_ms IS NOT NULL AND departure_ms IS NOT NULL AND arrival_ms >= 0
         AND departure_ms >= arrival_ms AND departure_ms < 253370764800000));
CREATE INDEX location_visit_corrected_period ON location_visit_names
    USING gist (int8range(arrival_ms,greatest(departure_ms,arrival_ms+1),'[)')) WHERE arrival_ms IS NOT NULL;

CREATE TABLE location_trip_modes (
    id uuid PRIMARY KEY,
    google_id text UNIQUE REFERENCES google_timeline_records(id) ON DELETE CASCADE,
    device_id uuid,
    point_id uuid,
    end_point_id uuid,
    start_ms bigint NOT NULL CHECK (start_ms >= 0),
    end_ms bigint NOT NULL CHECK (end_ms >= start_ms AND end_ms <= 253402300799999),
    mode text CHECK (mode IN ('WALKING','RUNNING','CYCLING','IN_PASSENGER_VEHICLE','IN_BUS','IN_TRAIN',
        'IN_SUBWAY','IN_TRAM','IN_FERRY','FLYING','UNKNOWN')),
    revision uuid NOT NULL,
    FOREIGN KEY (device_id,point_id) REFERENCES route_points(device_id,id) ON DELETE CASCADE,
    FOREIGN KEY (device_id,end_point_id) REFERENCES route_points(device_id,id) ON DELETE CASCADE,
    UNIQUE (device_id,point_id,end_point_id),
    CHECK ((google_id IS NOT NULL AND device_id IS NULL AND point_id IS NULL AND end_point_id IS NULL)
        OR (google_id IS NULL AND device_id IS NOT NULL AND point_id IS NOT NULL AND end_point_id IS NOT NULL
            AND point_id <> end_point_id))
);
CREATE INDEX location_trip_mode_period ON location_trip_modes
    USING gist (int8range(start_ms,greatest(end_ms,start_ms+1),'[)'));
