CREATE TABLE garmin_account (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    secret text NOT NULL CHECK (secret <> '')
);

-- Each installation belongs to one owner. Prefer the most recently successful key.
INSERT INTO garmin_account(secret)
SELECT secret FROM sources WHERE kind IN ('garmin','garmin-extra') AND secret <> ''
ORDER BY last_success DESC NULLS LAST, (kind='garmin') DESC, id LIMIT 1;
UPDATE sources SET secret='' WHERE kind IN ('garmin','garmin-extra') AND secret <> '';
