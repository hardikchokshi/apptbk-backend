-- Migration: remember when each (specialty, zip code) was last searched on Google Places.
-- The nightly import job picks the oldest pairs first and counts the Google requests
-- it used, so it can enforce its daily request cap across restarts and replicas.
--
-- Run on the Neon `dev` branch first, then `production`. Safe to run more than once.

CREATE TABLE IF NOT EXISTS public.tbl_import_searches (
    specialty        text        NOT NULL,
    zip_code         text        NOT NULL,
    -- Last search that ran (fully or partly). NULL = never searched. Drives the queue order.
    last_searched_at timestamptz NULL,
    -- Last time any Google request was sent for this pair, even a rejected one.
    last_attempt_at  timestamptz NOT NULL,
    requests         int         NOT NULL DEFAULT 0,  -- Google requests in the last attempt
    found            int         NOT NULL DEFAULT 0,
    saved            int         NOT NULL DEFAULT 0,
    failed           int         NOT NULL DEFAULT 0,
    last_error       text        NULL,                -- NULL = last attempt finished normally
    PRIMARY KEY (specialty, zip_code)
);

CREATE INDEX IF NOT EXISTS ix_import_searches_last_attempt
    ON public.tbl_import_searches (last_attempt_at);

-- Check afterwards:
-- SELECT * FROM public.tbl_import_searches ORDER BY last_attempt_at DESC LIMIT 20;
