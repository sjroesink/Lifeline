CREATE INDEX entries_period_start ON entries(observed_at)
    WHERE NOT deleted AND type IN ('journal.illness', 'journal.vacation');
