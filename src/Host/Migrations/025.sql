CREATE TABLE maintenance_status (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    installation_id uuid NOT NULL DEFAULT gen_random_uuid(),
    last_backup_at timestamptz,
    last_verified_restore_at timestamptz,
    verified_snapshot_at timestamptz
);
INSERT INTO maintenance_status DEFAULT VALUES;
