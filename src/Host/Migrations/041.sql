CREATE TABLE erased_google_timeline_records (id text PRIMARY KEY CHECK (id ~ '^[0-9A-F]{64}$'));
ALTER TABLE mobile_devices ADD COLUMN google_timeline_erase boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT google_timeline_erase_requires_read CHECK (NOT google_timeline_erase OR location_history_access);
