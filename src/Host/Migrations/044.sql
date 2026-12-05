CREATE INDEX google_visit_place_id ON google_timeline_records(place_id) WHERE kind='visit' AND place_id IS NOT NULL;
