CREATE TABLE home_account (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    base_url text NOT NULL,
    secret text NOT NULL CHECK (secret <> '')
);
