CREATE TABLE home_entity_periods (
    source_id uuid NOT NULL REFERENCES sources(id) ON DELETE CASCADE,
    until_at timestamptz NOT NULL,
    entity text NOT NULL CHECK (entity ~ '^[a-z0-9_]+[.][a-z0-9_]+$'),
    PRIMARY KEY (source_id, until_at)
);
