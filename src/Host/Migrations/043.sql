ALTER TABLE mobile_devices ADD COLUMN location_manual_trip_edit boolean NOT NULL DEFAULT false;
ALTER TABLE mobile_devices ADD CONSTRAINT mobile_manual_trip_edit_requires_history
    CHECK (NOT location_manual_trip_edit OR location_history_access);
