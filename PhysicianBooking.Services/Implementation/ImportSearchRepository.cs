using Dapper;
using PhysicianBooking.Domain.Modal;
using PhysicianBooking.Services.Interface;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;

namespace PhysicianBooking.Services.Implementation
{
    public class ImportSearchRepository : IImportSearchRepository
    {
        // Arbitrary fixed key for pg_advisory_lock: "only one import run at a time".
        internal const long RunLockKey = 7_271_000_001;

        private readonly IDbConnection _db;

        public ImportSearchRepository(IDbConnection db)
        {
            _db = db;
        }

        // A session-level advisory lock belongs to the database session, so the
        // connection must stay open between lock and unlock (Dapper would otherwise
        // close it after each call and hand the session back to the pool).
        private void EnsureOpen()
        {
            if (_db.State != ConnectionState.Open)
                _db.Open();
        }

        public async Task<bool> TryLockAsync()
        {
            EnsureOpen();
            return await _db.ExecuteScalarAsync<bool>("SELECT pg_try_advisory_lock(@key);", new { key = RunLockKey });
        }

        public async Task UnlockAsync()
        {
            EnsureOpen();
            await _db.ExecuteScalarAsync<bool>("SELECT pg_advisory_unlock(@key);", new { key = RunLockKey });
        }

        public async Task<int> GetRequestsUsedSinceAsync(DateTime sinceUtc)
        {
            EnsureOpen();
            return await _db.ExecuteScalarAsync<int>(
                "SELECT COALESCE(SUM(requests), 0)::int FROM public.tbl_import_searches WHERE last_attempt_at >= @since;",
                new { since = DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc) });
        }

        internal const string DueTargetsSql = @"
            SELECT s.name AS Category, CAST(z.code AS TEXT) AS Zip
            FROM public.tbl_specialties s
            CROSS JOIN public.tbl_zipcodes z
            LEFT JOIN public.tbl_import_searches i
                   ON i.specialty = s.name AND i.zip_code = CAST(z.code AS TEXT)
            WHERE i.last_searched_at IS NULL
               OR i.last_searched_at < now() - make_interval(days => @minAgeDays)
            ORDER BY i.last_searched_at NULLS FIRST, s.name, z.code
            LIMIT @limit;";

        public async Task<List<CategoryZipModal>> GetDueTargetsAsync(int limit, int minAgeDays)
        {
            EnsureOpen();
            return (await _db.QueryAsync<CategoryZipModal>(DueTargetsSql, new { limit, minAgeDays })).ToList();
        }

        internal const string RecordSearchSql = @"
            INSERT INTO public.tbl_import_searches
                (specialty, zip_code, last_searched_at, last_attempt_at, requests, found, saved, failed, last_error)
            VALUES
                (@specialty, @zip_code, CASE WHEN @markSearched THEN now() END, now(),
                 @requests, @found, @saved, @failed, @error)
            ON CONFLICT (specialty, zip_code) DO UPDATE SET
                last_searched_at = CASE WHEN @markSearched THEN now()
                                        ELSE public.tbl_import_searches.last_searched_at END,
                last_attempt_at  = now(),
                requests         = EXCLUDED.requests,
                found            = EXCLUDED.found,
                saved            = EXCLUDED.saved,
                failed           = EXCLUDED.failed,
                last_error       = EXCLUDED.last_error;";

        public async Task RecordSearchAsync(PlacesImportResult result, bool markSearched)
        {
            EnsureOpen();
            await _db.ExecuteAsync(RecordSearchSql, new
            {
                specialty = result.Category,
                zip_code = result.ZipCode,
                markSearched,
                requests = result.Requests,
                found = result.Found,
                saved = result.Saved,
                failed = result.Failed,
                error = result.Error
            });
        }
    }
}
