CREATE TABLE sync_jobs (
  source_id uuid REFERENCES sources ON DELETE CASCADE, day date NOT NULL,
  due_at timestamptz NOT NULL DEFAULT now(), PRIMARY KEY(source_id,day)
);
CREATE INDEX sync_jobs_due ON sync_jobs(due_at);
