CREATE OR REPLACE FUNCTION storage.applyinstancemutation_v2(
    _instanceguid UUID,
    _instanceinternalid BIGINT,
    _expectedinstanceversion INT,
    _expectedprocessstateversion INT,
    _idempotencykey UUID,
    _callerresult TEXT,
    _lastchanged TIMESTAMPTZ,
    _lastchangedby TEXT,
    _createelements JSONB,
    _updateelements JSONB,
    _deleteelements JSONB,
    _instanceupdate JSONB,
    _events JSONB,
    _outbox JSONB
)
    RETURNS TABLE (
        replayed BOOLEAN,
        createddataelementids TEXT[],
        callerresult TEXT,
        id BIGINT,
        instance JSONB,
        instanceversion INT,
        processstateversion INT,
        element JSONB,
        currentblobversion UUID
    )
    LANGUAGE plpgsql
AS $BODY$
DECLARE
    _currentinstanceversion INT;
    _currentprocessstateversion INT;
    _currentprocessstatus TEXT;
    _replaycreateddataelementids TEXT[];
    _replaycallerresult TEXT;
    _committedcreateddataelementids TEXT[];
    _updatedids UUID[];
    _deletedids UUID[];
    -- Predicted post-mutation versions, computed upfront. The idempotency record stores
    -- the instance version; the final instance UPDATE assigns both. AM001 errors use the
    -- locked current versions instead, since the exception rolls back the mutation.
    _newinstanceversion INT;
    _newprocessstateversion INT;
    _composedinstance JSONB;
BEGIN
    -- Refusals are ordered, and the first one that matches ends the mutation through
    -- storage.raiseinstancemutationerror:
    --   instance_not_found              the instance row is gone
    --   idempotent replay               a mutation already committed under this key returns its original result instead of applying again
    --   instance_version_mismatch       caller-supplied fences, checked before any other
    --   process_state_version_mismatch  state the instance is in
    --   process_status_conflict         unfenced callers only: a non-idle process takes no writes
    -- Data element refusals (not found, blob version, locked) come last: the
    -- create, update and delete statements carry their own conditions, and the diagnose*
    -- procedures identify the offending element when a statement matches fewer rows than
    -- the payload listed.
    SELECT
        i.instance,
        i.instance_version,
        i.process_state_version
    INTO _composedinstance, _currentinstanceversion, _currentprocessstateversion
    FROM storage.instances i
    WHERE i.id = _instanceinternalid
    FOR UPDATE;

    IF NOT FOUND
    THEN
        CALL storage.raiseinstancemutationerror(
            'instance_not_found',
            NULL::INT,
            NULL::INT);
    END IF;

    _currentprocessstatus := COALESCE(_composedinstance -> 'Process' ->> 'Status', 'idle');

    _createelements := COALESCE(_createelements, '[]'::JSONB);
    _updateelements := COALESCE(_updateelements, '[]'::JSONB);
    _deleteelements := COALESCE(_deleteelements, '[]'::JSONB);
    _events := COALESCE(_events, '[]'::JSONB);
    _committedcreateddataelementids := ARRAY[]::TEXT[];

    _newinstanceversion := CASE
        WHEN jsonb_array_length(_createelements) + jsonb_array_length(_updateelements) + jsonb_array_length(_deleteelements) > 0
            OR _instanceupdate IS NOT NULL
            THEN _currentinstanceversion + 1
        ELSE _currentinstanceversion
    END;

    _newprocessstateversion := CASE
        WHEN NULLIF(_instanceupdate -> 'process', 'null'::JSONB) IS NOT NULL
            THEN _currentprocessstateversion + 1
        ELSE _currentprocessstateversion
    END;

    SELECT COALESCE(array_agg(createelement.value ->> 'elementId' ORDER BY createelement.ordinality), ARRAY[]::TEXT[])
    INTO _committedcreateddataelementids
    FROM jsonb_array_elements(_createelements) WITH ORDINALITY createelement(value, ordinality);


    IF _idempotencykey IS NOT NULL AND _expectedinstanceversion IS NOT NULL
    THEN
        INSERT INTO storage.instance_mutation_idempotency
            (instance, previous_instance_version, idempotency_key, produced_instance_version, created_data_element_ids, caller_result)
        VALUES
            (_instanceguid, _expectedinstanceversion, _idempotencykey, _newinstanceversion, _committedcreateddataelementids, _callerresult)
        ON CONFLICT (idempotency_key) DO NOTHING;

        IF NOT FOUND
        THEN
            SELECT replay.createddataelementids, replay.callerresult
            INTO _replaycreateddataelementids, _replaycallerresult
            FROM storage.tryreplayinstancemutation_v2(
                _idempotencykey,
                _instanceguid,
                _expectedinstanceversion,
                _currentinstanceversion,
                _currentprocessstateversion) replay;

            RETURN QUERY
                SELECT true, _replaycreateddataelementids, _replaycallerresult, r.id, r.instance, r.instanceversion, r.processstateversion, r.element, r.currentblobversion
                FROM storage.readinstance_v2(_instanceguid) r;
            RETURN;
        END IF;
    END IF;

    IF _expectedinstanceversion IS NOT NULL
        AND _currentinstanceversion <> _expectedinstanceversion
    THEN
        CALL storage.raiseinstancemutationerror(
            'instance_version_mismatch',
            _currentinstanceversion,
            _currentprocessstateversion);
    END IF;

    IF _expectedprocessstateversion IS NOT NULL
        AND _currentprocessstateversion <> _expectedprocessstateversion
    THEN
        CALL storage.raiseinstancemutationerror(
            'process_state_version_mismatch',
            _currentinstanceversion,
            _currentprocessstateversion);
    END IF;

    IF _currentprocessstatus <> 'idle'
        AND _expectedinstanceversion IS NULL
        AND _expectedprocessstateversion IS NULL
    THEN
        CALL storage.raiseinstancemutationerror(
            'process_status_conflict',
            _currentinstanceversion,
            _currentprocessstateversion,
            NULL::UUID,
            _currentprocessstatus);
    END IF;

    IF jsonb_array_length(_createelements) > 0
    THEN
        INSERT INTO storage.dataelements(instanceinternalid, instanceguid, alternateid, element, currentblobversion)
        SELECT
            _instanceinternalid,
            _instanceguid,
            createelement.dataelementid,
            jsonb_strip_nulls(
                createelement.element
                    || jsonb_build_object(
                        'LastChanged',
                        storage.timestamptz_to_jsonb_utc(_lastchanged),
                        'LastChangedBy',
                        _lastchangedby
                    )
            ),
            createelement.blobversion
        FROM (
            SELECT
                createelement.ordinality,
                (createelement.value ->> 'elementId')::UUID AS dataelementid,
                createelement.value -> 'element' AS element,
                (createelement.value ->> 'blobVersion')::UUID AS blobversion
            FROM jsonb_array_elements(_createelements) WITH ORDINALITY createelement(value, ordinality)
        ) createelement
        ORDER BY createelement.ordinality;

        UPDATE storage.dataelementblobversions dataelementblobversion
        SET detachedat = NULL,
            datatype = createelement.datatype
        FROM (
            SELECT
                (createelement.value ->> 'elementId')::UUID AS dataelementid,
                createelement.value -> 'element' ->> 'DataType' AS datatype,
                (createelement.value ->> 'blobVersion')::UUID AS blobversion
            FROM jsonb_array_elements(_createelements) createelement(value)
            WHERE createelement.value ->> 'blobVersion' IS NOT NULL
        ) createelement
        WHERE dataelementblobversion.id = createelement.blobversion
            AND dataelementblobversion.instanceguid = _instanceguid
            AND dataelementblobversion.dataelementid = createelement.dataelementid
            AND dataelementblobversion.detachedat IS NOT NULL;
    END IF;

    IF jsonb_array_length(_updateelements) > 0
    THEN
        -- Under READ COMMITTED, UPDATE re-evaluates this WHERE on the latest row
        -- version after taking the row lock (EvalPlanQual), so each row's
        -- check-and-write is atomic without a separate lock/validate statement.
        WITH updateelements AS (
            SELECT
                updateelement.ordinality,
                (updateelement.value ->> 'elementId')::UUID AS dataelementid,
                (updateelement.value ->> 'expectedBlobVersion')::UUID AS expectedblobversion,
                (updateelement.value ->> 'newBlobVersion')::UUID AS newblobversion,
                COALESCE((updateelement.value ->> 'ignoreLock')::BOOL, false) AS ignorelock,
                COALESCE(NULLIF(updateelement.value -> 'elementChanges', 'null'::JSONB), '{}'::JSONB) AS elementchanges
            FROM jsonb_array_elements(_updateelements) WITH ORDINALITY updateelement(value, ordinality)
        ),
        updated AS (
            UPDATE storage.dataelements dataelement
            SET element = dataelement.element
                    || updateelements.elementchanges
                    || CASE
                        WHEN updateelements.newblobversion IS NULL
                            AND NOT COALESCE((updateelements.elementchanges -> 'DeleteStatus' ->> 'IsHardDeleted')::BOOLEAN, FALSE)
                        THEN '{}'::JSONB
                        ELSE jsonb_build_object(
                            'LastChanged',
                            storage.timestamptz_to_jsonb_utc(_lastchanged),
                            'LastChangedBy',
                            COALESCE(to_jsonb(_lastchangedby), 'null'::JSONB)
                        )
                    END,
                currentblobversion = COALESCE(updateelements.newblobversion, dataelement.currentblobversion)
            FROM updateelements
            WHERE dataelement.instanceguid = _instanceguid
                AND dataelement.alternateid = updateelements.dataelementid
                AND (
                    updateelements.expectedblobversion IS NULL
                    OR dataelement.currentblobversion IS NOT DISTINCT FROM updateelements.expectedblobversion
                )
                AND (
                    updateelements.ignorelock
                    OR NOT COALESCE((dataelement.element ->> 'Locked')::BOOLEAN, FALSE)
                )
            RETURNING dataelement.alternateid
        )
        SELECT COALESCE(array_agg(updated.alternateid), ARRAY[]::UUID[])
        INTO _updatedids
        FROM updated;

        IF cardinality(_updatedids) < jsonb_array_length(_updateelements)
        THEN
            CALL storage.diagnoseinstancemutationupdatefailure(
                _updateelements,
                _instanceguid,
                _currentinstanceversion,
                _currentprocessstateversion,
                _updatedids);
        END IF;

        -- Only one version per data element may be attached, and the partial unique index
        -- enforcing that is checked per statement, so the predecessors are detached first.
        UPDATE storage.dataelementblobversions superseded
        SET detachedat = NOW()
        FROM (
            SELECT (updateelement.value ->> 'elementId')::UUID AS dataelementid
            FROM jsonb_array_elements(_updateelements) updateelement(value)
            WHERE updateelement.value ->> 'newBlobVersion' IS NOT NULL
        ) updateelement
        WHERE superseded.instanceguid = _instanceguid
            AND superseded.dataelementid = updateelement.dataelementid
            AND superseded.detachedat IS NULL;

        UPDATE storage.dataelementblobversions dataelementblobversion
        SET detachedat = NULL,
            datatype = dataelement.element ->> 'DataType'
        FROM (
            SELECT
                (updateelement.value ->> 'elementId')::UUID AS dataelementid,
                (updateelement.value ->> 'newBlobVersion')::UUID AS newblobversion
            FROM jsonb_array_elements(_updateelements) updateelement(value)
            WHERE updateelement.value ->> 'newBlobVersion' IS NOT NULL
        ) updateelement
        JOIN storage.dataelements dataelement
            ON dataelement.instanceguid = _instanceguid
            AND dataelement.alternateid = updateelement.dataelementid
        WHERE dataelementblobversion.id = updateelement.newblobversion
            AND dataelementblobversion.instanceguid = _instanceguid
            AND dataelementblobversion.dataelementid = updateelement.dataelementid
            AND dataelementblobversion.detachedat IS NOT NULL;
    END IF;

    IF jsonb_array_length(_deleteelements) > 0
    THEN
        WITH deleteelements AS (
            SELECT
                (deleteelement.value ->> 'elementId')::UUID AS dataelementid,
                COALESCE((deleteelement.value ->> 'ignoreLock')::BOOL, false) AS ignorelock
            FROM jsonb_array_elements(_deleteelements) deleteelement(value)
        ),
        deleted AS (
            DELETE FROM storage.dataelements dataelement
            USING deleteelements deleteelement
            WHERE dataelement.instanceguid = _instanceguid
                AND dataelement.alternateid = deleteelement.dataelementid
                AND (
                    deleteelement.ignorelock
                    OR NOT COALESCE((dataelement.element ->> 'Locked')::BOOLEAN, FALSE)
                )
            RETURNING dataelement.alternateid
        )
        SELECT COALESCE(array_agg(deleted.alternateid), ARRAY[]::UUID[])
        INTO _deletedids
        FROM deleted;

        IF cardinality(_deletedids) < jsonb_array_length(_deleteelements)
        THEN
            CALL storage.diagnoseinstancemutationdeletefailure(
                _deleteelements,
                _instanceguid,
                _currentinstanceversion,
                _currentprocessstateversion,
                _deletedids);
        END IF;

        UPDATE storage.dataelementblobversions dataelementblobversion
        SET detachedat = NOW()
        WHERE dataelementblobversion.instanceguid = _instanceguid
            AND dataelementblobversion.dataelementid = ANY(_deletedids)
            AND dataelementblobversion.detachedat IS NULL;
    END IF;

    -- The predicted version tells whether the instance row changes; a caller result alone leaves it.
    IF _newinstanceversion <> _currentinstanceversion
    THEN
        IF _composedinstance -> 'Status' ->> 'ReadStatus' = '1'
        THEN
            IF EXISTS (
                SELECT 1
                FROM jsonb_array_elements(_createelements) createelement(value)
                WHERE createelement.value -> 'element' ->> 'IsRead' = 'false'
            )
            THEN
                _composedinstance := jsonb_set(_composedinstance, '{Status, ReadStatus}', '2');
            ELSIF (
                    jsonb_array_length(_deleteelements) > 0
                    OR EXISTS (
                        SELECT 1
                        FROM jsonb_array_elements(_updateelements) updateelement(value)
                        WHERE updateelement.value -> 'elementChanges' ->> 'IsRead' = 'false'
                    )
                )
                AND NOT EXISTS (
                    SELECT 1
                    FROM storage.dataelements dataelement
                    WHERE dataelement.instanceguid = _instanceguid
                        AND dataelement.element -> 'IsRead' = 'true'
                )
            THEN
                _composedinstance := jsonb_set(_composedinstance, '{Status, ReadStatus}', '0');
            END IF;
        END IF;

        IF _instanceupdate IS NOT NULL
        THEN
            _composedinstance := storage.mergeinstanceupdate(_composedinstance, _instanceupdate);
        END IF;

        _composedinstance := _composedinstance
            || jsonb_set('{"LastChanged":""}', '{LastChanged}', storage.timestamptz_to_jsonb_utc(_lastchanged))
            || jsonb_set('{"LastChangedBy":""}', '{LastChangedBy}', COALESCE(to_jsonb(_lastchangedby), 'null'::JSONB));

        UPDATE storage.instances i
        SET instance = _composedinstance,
            lastchanged = _lastchanged,
            instance_version = _newinstanceversion,
            process_state_version = _newprocessstateversion,
            confirmed = COALESCE((_instanceupdate ->> 'confirmed')::BOOLEAN, i.confirmed),
            taskid = CASE
                WHEN NULLIF(_instanceupdate -> 'process', 'null'::JSONB) IS NOT NULL THEN _instanceupdate ->> 'taskid'
                ELSE i.taskid
            END
        WHERE i.id = _instanceinternalid;
    END IF;

    IF jsonb_array_length(_events) > 0
    THEN
        CALL storage.insertinstanceevents(_instanceguid, _events);
    END IF;

    IF _outbox IS NOT NULL
    THEN
        INSERT INTO storage.outbox
            (instanceid, appid, partyid, validfrom, instancecreated, ismigration, instanceeventtype)
        VALUES
            (
                _instanceguid,
                _outbox ->> 'appid',
                (_outbox ->> 'partyid')::BIGINT,
                clock_timestamp() + make_interval(secs => COALESCE((_outbox ->> 'delaySeconds')::DOUBLE PRECISION, 0)),
                (_outbox ->> 'instancecreated')::TIMESTAMPTZ,
                (_outbox ->> 'ismigration')::BOOLEAN,
                (_outbox ->> 'instanceeventtype')::SMALLINT
            )
        ON CONFLICT (instanceid) DO UPDATE SET
            validfrom = excluded.validfrom
        WHERE excluded.validfrom < storage.outbox.validfrom;
    END IF;

    RETURN QUERY
        SELECT false, _committedcreateddataelementids, _callerresult, r.id, r.instance, r.instanceversion, r.processstateversion, r.element, r.currentblobversion
        FROM storage.readinstance_v2(_instanceguid) r;
END;
$BODY$;
