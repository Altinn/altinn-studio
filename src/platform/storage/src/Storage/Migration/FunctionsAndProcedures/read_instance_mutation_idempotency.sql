CREATE OR REPLACE FUNCTION storage.read_instance_mutation_idempotency(_idempotencykey UUID)
    RETURNS TABLE (
        instanceguid UUID,
        previousinstanceversion INT,
        producedinstanceversion INT,
        createddataelementids TEXT[],
        callerresult TEXT
    )
    LANGUAGE 'plpgsql'
AS $BODY$
BEGIN
    RETURN QUERY
        SELECT
            i.instance,
            i.previous_instance_version,
            i.produced_instance_version,
            i.created_data_element_ids,
            i.caller_result
        FROM storage.instance_mutation_idempotency i
        WHERE i.idempotency_key = _idempotencykey;
END;
$BODY$;
