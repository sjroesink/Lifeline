ALTER TABLE location_visit_names
    ADD COLUMN reuse_name boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT reuse_requires_visit_name CHECK (NOT reuse_name OR name IS NOT NULL);
CREATE INDEX reusable_visit_names ON location_visit_names ((coalesce(departure_ms,end_ms)),id) WHERE reuse_name;
