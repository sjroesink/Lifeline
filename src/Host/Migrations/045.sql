ALTER TABLE location_visit_names ADD COLUMN reuse_radius_meters integer NOT NULL DEFAULT 100
    CHECK (reuse_radius_meters BETWEEN 25 AND 5000);
