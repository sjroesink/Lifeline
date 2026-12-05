CREATE INDEX google_timeline_start ON google_timeline_records (start_ms);
CREATE INDEX google_timeline_end ON google_timeline_records ((greatest(end_ms,start_ms+1)));
