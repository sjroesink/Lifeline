ALTER TABLE mobile_devices ADD COLUMN google_timeline_import boolean NOT NULL DEFAULT false;
ALTER TABLE mobile_devices ADD CONSTRAINT mobile_google_import_requires_location_access
    CHECK (NOT google_timeline_import OR location_history_access);
