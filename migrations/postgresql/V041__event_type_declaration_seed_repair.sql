-- V041: event-type declaration repair for the UNTOUCHED V018 local-development seed connector.
--
-- DATA ONLY. No table, column, default, constraint, index, grant or policy changes.
--
-- WHY THIS EXISTS
--   V018 (frozen, never edited) seeds connector a1b2c3d4-e5f6-7890-abcd-ef1234567890 in organization
--   00000000-0000-0000-0000-000000000001 with event_type_definitions = '[]'. An empty array is not a
--   valid event-type contract, so every database built through the migration chain would otherwise
--   reach head holding a LEGACY_EMPTY row. The seed is unconfigured (credential_ref = '') and has no
--   discovery snapshot, so the Odoo sync's no-snapshot fallback extracts sale.order only; its truthful
--   declaration is therefore exactly the three sale.order event types.
--
-- WHAT IT OWNS — EXACTLY ONE ROW IN EXACTLY ONE STATE
--   The V018 seed connector while it is still untouched: the seed id, the seed organization,
--   source_system 'odoo', credential_ref '' and event_type_definitions '[]'. Nothing else. It never
--   scans for other empty declarations.
--
-- BEHAVIOUR
--   * seed absent                               -> no-op (V018 itself is ON CONFLICT DO NOTHING, and
--                                                  V031 set the precedent of returning when its target
--                                                  is absent).
--   * seed declares anything other than '[]'    -> no-op: already repaired, not owned here.
--   * seed still '[]' but no longer untouched   -> RAISE. A configured (or re-homed) connector's
--     (configured, re-homed, re-sourced)            truthful declaration depends on its own discovery
--                                                  state; this migration never guesses it. Repair such a
--                                                  row with tools/OrqentraEventTypeDeclarationRepair
--                                                  first, then re-run the migration.
--   * seed untouched                            -> write the three sale.order definitions; exactly one
--                                                  row must change, and the seed must not be left '[]'.
--
-- The three definitions carry the production catalog metadata (OdooEventTypes.SaleOrder*); a
-- permanent test pins them against that catalog so this file cannot silently drift from it.

DO $$
DECLARE
    seed_organization CONSTANT uuid  := '00000000-0000-0000-0000-000000000001';
    seed_connector    CONSTANT uuid  := 'a1b2c3d4-e5f6-7890-abcd-ef1234567890';
    seed_declaration  CONSTANT jsonb := '[
        {"event_type": "sale_order_cancelled", "default_category": "commercial", "default_subcategory": "sales", "default_severity": "info", "default_ai_tags": []},
        {"event_type": "sale_order_confirmed", "default_category": "commercial", "default_subcategory": "sales", "default_severity": "info", "default_ai_tags": []},
        {"event_type": "sale_order_created",   "default_category": "commercial", "default_subcategory": "sales", "default_severity": "info", "default_ai_tags": []}
    ]'::jsonb;
    seed     record;
    repaired integer;
BEGIN
    SELECT organization_id, source_system, credential_ref, event_type_definitions
      INTO seed
      FROM connectors
     WHERE id = seed_connector;

    IF NOT FOUND THEN
        RAISE NOTICE 'V041: the V018 seed connector % is absent; nothing to repair.', seed_connector;
        RETURN;
    END IF;

    IF seed.event_type_definitions IS DISTINCT FROM '[]'::jsonb THEN
        RAISE NOTICE 'V041: the V018 seed connector % already declares event types; not owned here.', seed_connector;
        RETURN;
    END IF;

    IF seed.organization_id IS DISTINCT FROM seed_organization
       OR seed.source_system IS DISTINCT FROM 'odoo'
       OR seed.credential_ref IS DISTINCT FROM '' THEN
        RAISE EXCEPTION 'V041 refuses to repair connector %: its event_type_definitions is still empty but it is no longer in the untouched V018 seed state (configured, re-homed or re-sourced). Its truthful declaration depends on its own discovery state; repair it with tools/OrqentraEventTypeDeclarationRepair, then re-run this migration.', seed_connector
            USING ERRCODE = 'raise_exception';
    END IF;

    UPDATE connectors
       SET event_type_definitions = seed_declaration
     WHERE id = seed_connector
       AND organization_id = seed_organization
       AND source_system = 'odoo'
       AND credential_ref = ''
       AND event_type_definitions = '[]'::jsonb;

    GET DIAGNOSTICS repaired = ROW_COUNT;
    IF repaired <> 1 THEN
        RAISE EXCEPTION 'V041: expected to repair exactly one seed row, repaired %.', repaired
            USING ERRCODE = 'raise_exception';
    END IF;

    IF EXISTS (SELECT 1 FROM connectors
                WHERE id = seed_connector AND event_type_definitions = '[]'::jsonb) THEN
        RAISE EXCEPTION 'V041: the V018 seed connector % still declares no event types after the repair.', seed_connector
            USING ERRCODE = 'raise_exception';
    END IF;
END
$$;
