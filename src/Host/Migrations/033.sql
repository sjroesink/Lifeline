ALTER TABLE location_visit_names
    ADD COLUMN corrected_latitude double precision,
    ADD COLUMN corrected_longitude double precision,
    ADD CONSTRAINT location_visit_position_pair CHECK (
        (corrected_latitude IS NULL AND corrected_longitude IS NULL)
        OR (corrected_latitude IS NOT NULL AND corrected_longitude IS NOT NULL
            AND corrected_latitude BETWEEN -90 AND 90 AND corrected_longitude BETWEEN -180 AND 180));
