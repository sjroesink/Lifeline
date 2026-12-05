ALTER TABLE mobile_devices ADD COLUMN location_manual_edit boolean NOT NULL DEFAULT false;
ALTER TABLE mobile_devices ADD CONSTRAINT mobile_manual_visit_requires_location_access
    CHECK (NOT location_manual_edit OR location_history_access);
