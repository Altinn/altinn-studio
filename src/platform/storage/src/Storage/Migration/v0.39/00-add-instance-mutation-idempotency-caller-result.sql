-- The caller's result of an idempotent mutation, returned on replay; null when the mutation carried none.
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_attribute
        WHERE attrelid = 'storage.instance_mutation_idempotency'::regclass
          AND attname = 'caller_result'
          AND attnum > 0 AND NOT attisdropped
    ) THEN
        ALTER TABLE storage.instance_mutation_idempotency
        ADD COLUMN IF NOT EXISTS caller_result TEXT NULL;
    END IF;
END $$;
