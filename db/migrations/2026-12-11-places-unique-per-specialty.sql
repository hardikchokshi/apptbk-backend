-- Migration: allow one tbl_places row per business PER SPECIALTY.
-- Before: unique on (place_id)            -> a clinic found under 2 specialties kept only the last one.
-- After:  unique on (place_id, specialty) -> one row per specialty; reviews/hours hang off each row's id.
--
-- Run on the Neon `dev` branch first, then `production`. Safe to run more than once.
-- Existing rows already have one specialty each, so no data changes are needed.

-- 1) Optional check before running: what unique rules exist today?
-- SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint
-- WHERE conrelid = 'public.tbl_places'::regclass AND contype IN ('u','p');
-- SELECT indexname, indexdef FROM pg_indexes WHERE schemaname='public' AND tablename='tbl_places';

BEGIN;

DO $$
DECLARE
    r record;
    place_col int2 := (SELECT attnum FROM pg_attribute
                       WHERE attrelid = 'public.tbl_places'::regclass AND attname = 'place_id');
BEGIN
    -- Drop unique CONSTRAINTS that cover place_id alone.
    FOR r IN
        SELECT conname FROM pg_constraint
        WHERE conrelid = 'public.tbl_places'::regclass
          AND contype = 'u'
          AND conkey = ARRAY[place_col]
    LOOP
        EXECUTE format('ALTER TABLE public.tbl_places DROP CONSTRAINT %I', r.conname);
    END LOOP;

    -- Drop standalone unique INDEXES on place_id alone (not tied to a constraint).
    FOR r IN
        SELECT i.indexrelid::regclass::text AS idx FROM pg_index i
        WHERE i.indrelid = 'public.tbl_places'::regclass
          AND i.indisunique AND NOT i.indisprimary
          AND i.indkey::int2[] = ARRAY[place_col]
          AND NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conindid = i.indexrelid)
    LOOP
        EXECUTE format('DROP INDEX %s', r.idx);
    END LOOP;

    -- Add the new rule if it isn't there yet.
    IF NOT EXISTS (SELECT 1 FROM pg_constraint
                   WHERE conrelid = 'public.tbl_places'::regclass
                     AND conname = 'uq_tbl_places_place_specialty') THEN
        ALTER TABLE public.tbl_places
            ADD CONSTRAINT uq_tbl_places_place_specialty UNIQUE (place_id, specialty);
    END IF;
END $$;

COMMIT;

-- Rollback (only works while no business has more than one specialty row):
-- BEGIN;
-- ALTER TABLE public.tbl_places DROP CONSTRAINT uq_tbl_places_place_specialty;
-- ALTER TABLE public.tbl_places ADD CONSTRAINT tbl_places_place_id_key UNIQUE (place_id);
-- COMMIT;
