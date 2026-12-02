CREATE TABLE meal_photos (
    id uuid PRIMARY KEY,
    entry_id uuid NOT NULL UNIQUE REFERENCES entries(id) ON DELETE CASCADE,
    image bytea NOT NULL CHECK(octet_length(image) BETWEEN 58 AND 54 + 768 * 768 * 3),
    checksum text GENERATED ALWAYS AS (encode(sha256(image),'hex')) STORED
);
CREATE TABLE erased_photos (id uuid PRIMARY KEY);
