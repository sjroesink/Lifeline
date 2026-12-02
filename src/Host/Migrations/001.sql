CREATE TABLE entry_types (
  key text NOT NULL, version integer NOT NULL CHECK (version > 0),
  label text NOT NULL, fields jsonb NOT NULL,
  PRIMARY KEY (key, version)
);
CREATE TABLE entries (
  id uuid PRIMARY KEY, type text NOT NULL, type_version integer NOT NULL,
  observed_at timestamptz NOT NULL, recorded_at timestamptz NOT NULL, ingested_at timestamptz NOT NULL DEFAULT now(),
  zone text NOT NULL, values_json jsonb NOT NULL,
  version integer NOT NULL DEFAULT 1, original_hash text NOT NULL, deleted boolean NOT NULL DEFAULT false,
  FOREIGN KEY(type,type_version) REFERENCES entry_types(key,version)
);
CREATE INDEX entries_time ON entries(observed_at) WHERE NOT deleted;
CREATE TABLE entry_revisions (
  entry_id uuid REFERENCES entries ON DELETE CASCADE, version integer NOT NULL,
  observed_at timestamptz NOT NULL, values_json jsonb NOT NULL, replaced_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY(entry_id,version)
);
CREATE TABLE sources (
  id uuid PRIMARY KEY, kind text NOT NULL CHECK (kind IN ('garmin','ha')), label text NOT NULL,
  base_url text NOT NULL, secret text NOT NULL, entity text NOT NULL, interval_minutes integer NOT NULL,
  start_day date NOT NULL, paused boolean NOT NULL DEFAULT false, next_run timestamptz NOT NULL DEFAULT now(),
  backfill_day date NOT NULL, last_success timestamptz, last_error text, failures integer NOT NULL DEFAULT 0
);
CREATE TABLE source_windows (
  source_id uuid REFERENCES sources ON DELETE CASCADE, dataset text NOT NULL, day date NOT NULL,
  received_at timestamptz NOT NULL DEFAULT now(), record_count integer NOT NULL,
  PRIMARY KEY (source_id,dataset,day)
);
CREATE TABLE raw_records (
  source_id uuid REFERENCES sources ON DELETE CASCADE, dataset text NOT NULL, day date NOT NULL,
  hash text NOT NULL, received_at timestamptz NOT NULL DEFAULT now(), payload jsonb NOT NULL,
  PRIMARY KEY (source_id,dataset,day,hash)
);
CREATE TABLE points (
  source_id uuid REFERENCES sources ON DELETE CASCADE, dataset text NOT NULL, day date NOT NULL,
  metric text NOT NULL, observed_at timestamptz NOT NULL, value double precision, state text, unit text NOT NULL,
  PRIMARY KEY(source_id,dataset,day,metric,observed_at)
);
CREATE INDEX points_series_time ON points(source_id,metric,observed_at);
CREATE TABLE nights (
  source_id uuid REFERENCES sources ON DELETE CASCADE, day date NOT NULL,
  start_at timestamptz, end_at timestamptz, seconds integer, score double precision,
  PRIMARY KEY(source_id,day)
);
CREATE UNIQUE INDEX one_garmin ON sources(kind) WHERE kind='garmin';
CREATE TABLE analysis_experiments (
  id uuid PRIMARY KEY, name text NOT NULL, baseline_start date NOT NULL, change_start date NOT NULL, end_day date NOT NULL,
  CHECK(baseline_start < change_start AND change_start <= end_day)
);
