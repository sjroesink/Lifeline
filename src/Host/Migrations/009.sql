ALTER TABLE sources ADD live_enabled boolean NOT NULL DEFAULT false,
                    ADD live_status text NOT NULL DEFAULT 'off',
                    ADD live_received_at timestamptz;
