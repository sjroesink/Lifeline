CREATE INDEX google_timeline_places ON google_timeline_records USING spgist (point(longitude,latitude))
    WHERE kind='visit' AND latitude IS NOT NULL;
CREATE INDEX manual_location_places ON manual_location_visits USING spgist (point(longitude,latitude));
