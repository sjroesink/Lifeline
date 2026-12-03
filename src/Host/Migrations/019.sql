CREATE TABLE mobile_devices (
    id uuid PRIMARY KEY,
    label text NOT NULL,
    token_hash bytea NOT NULL UNIQUE,
    paired_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE mobile_pairing (
    singleton boolean PRIMARY KEY CHECK (singleton),
    label text NOT NULL,
    code_hash bytea NOT NULL,
    expires_at timestamptz NOT NULL
);
