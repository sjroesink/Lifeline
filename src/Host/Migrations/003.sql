CREATE TABLE erased_entries (id uuid PRIMARY KEY);
CREATE TABLE excluded_days (source_id uuid NOT NULL,day date NOT NULL, PRIMARY KEY(source_id,day));
CREATE INDEX points_metric_day ON points(metric,day) WHERE metric IN ('hrv.night','heart.rest');
CREATE INDEX entries_type_time ON entries(type,observed_at) WHERE NOT deleted;
CREATE INDEX complete_day ON entries((values_json->>'day')) WHERE type='complete' AND NOT deleted;
ALTER TABLE sync_jobs ADD COLUMN last_error text;
