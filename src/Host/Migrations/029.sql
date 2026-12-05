CREATE TABLE google_timeline_evidence (
    record_id text PRIMARY KEY REFERENCES google_timeline_records(id) ON DELETE CASCADE,
    route_evidence jsonb NOT NULL CHECK (
        jsonb_typeof(route_evidence) = 'object'
        AND route_evidence ? 'waypoints'
        AND jsonb_typeof(route_evidence->'waypoints') = 'array'
    )
);
