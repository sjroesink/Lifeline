CREATE TABLE home_attributes (
    source_id uuid PRIMARY KEY REFERENCES sources(id) ON DELETE CASCADE,
    attribute_name text NOT NULL CHECK (attribute_name ~ '^[A-Za-z0-9_]{1,128}$'),
    unit_attribute text CHECK (unit_attribute ~ '^[A-Za-z0-9_]{1,128}$'),
    fixed_unit text NOT NULL CHECK (length(fixed_unit) <= 32)
);
