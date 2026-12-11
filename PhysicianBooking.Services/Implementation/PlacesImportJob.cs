using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PhysicianBooking.Domain.Modal;
using PhysicianBooking.Services.Interface;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PhysicianBooking.Services.Implementation
{
    /// <summary>
    /// One run of the nightly Google Places import. Searches a small batch of the
    /// specialty/zip pairs that were searched longest ago, and never sends more than
    /// HardRequestCap Google requests in any 24 hours (counted in tbl_import_searches,
    /// so restarts, several API replicas or manual runs cannot go over it).
    /// </summary>
    public class PlacesImportJob : IPlacesImportJob
    {
        // Ceiling no configuration can raise: keeps the import inside Google's free tier.
        internal const int HardRequestCap = 30;
        internal const int DefaultMaxSearchesPerRun = 7;
        // A pair is searched again only after this many days (~monthly refresh).
        internal const int DefaultMinAgeDays = 25;
        // Most requests one search can send: every page retried to the limit.
        internal const int WorstCaseRequestsPerSearch =
            GooglePlacesService.MaxPages * (GooglePlacesService.MaxRetries + 1);

        private readonly IGooglePlacesService _google;
        private readonly IImportSearchRepository _repo;
        private readonly ILogger<PlacesImportJob> _logger;
        private readonly int _maxSearches;
        private readonly int _requestCap;
        private readonly int _minAgeDays;

        // Tests replace the clock.
        internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        public PlacesImportJob(IGooglePlacesService google, IImportSearchRepository repo,
            IConfiguration config, ILogger<PlacesImportJob> logger)
        {
            _google = google;
            _repo = repo;
            _logger = logger;
            _maxSearches = Math.Max(0, ReadInt(config, "PlacesImport:MaxSearchesPerRun", DefaultMaxSearchesPerRun));
            _requestCap = Math.Clamp(ReadInt(config, "PlacesImport:MaxRequestsPer24h", HardRequestCap), 0, HardRequestCap);
            _minAgeDays = Math.Max(1, ReadInt(config, "PlacesImport:MinAgeDays", DefaultMinAgeDays));
        }

        private static int ReadInt(IConfiguration config, string key, int fallback) =>
            int.TryParse(config[key], out var value) ? value : fallback;

        // A nightly run is skipped if any run sent requests within this many hours:
        // every API replica wakes at the same time, and only one should run a batch.
        internal const int NightlyQuietHours = 20;

        public Task<ImportRunSummary> RunAsync(CancellationToken cancellationToken = default) =>
            RunCoreAsync(nightly: false, cancellationToken);

        public Task<ImportRunSummary> RunNightlyAsync(CancellationToken cancellationToken = default) =>
            RunCoreAsync(nightly: true, cancellationToken);

        /// <summary>Next time the nightly run is due: today at hourUtc, or tomorrow if that has passed.</summary>
        public static DateTime NextRunUtc(DateTime nowUtc, int hourUtc)
        {
            var today = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, hourUtc, 0, 0, DateTimeKind.Utc);
            return today > nowUtc ? today : today.AddDays(1);
        }

        private async Task<ImportRunSummary> RunCoreAsync(bool nightly, CancellationToken cancellationToken)
        {
            var summary = new ImportRunSummary();

            if (!await _repo.TryLockAsync())
            {
                summary.StoppedReason = "Another import run is in progress.";
                _logger.LogWarning("Places import skipped: another run is in progress.");
                return summary;
            }

            try
            {
                // Checked while holding the lock, so a replica that waits for another
                // replica's run to finish sees that run's requests and skips.
                if (nightly && await _repo.GetRequestsUsedSinceAsync(UtcNow().AddHours(-NightlyQuietHours)) > 0)
                {
                    summary.StoppedReason = $"Already ran in the last {NightlyQuietHours} hours.";
                    _logger.LogInformation("Places nightly import skipped: it already ran in the last {Hours} hours.", NightlyQuietHours);
                    return summary;
                }

                var used = await _repo.GetRequestsUsedSinceAsync(UtcNow().AddHours(-24));
                var budget = _requestCap - used;

                if (budget < WorstCaseRequestsPerSearch)
                {
                    summary.StoppedReason = $"Request budget used: {used} of {_requestCap} in the last 24 hours.";
                    _logger.LogInformation("Places import skipped: {Used} of {Cap} Google requests used in the last 24 hours.", used, _requestCap);
                    return summary;
                }

                var targets = await _repo.GetDueTargetsAsync(_maxSearches, _minAgeDays);
                _logger.LogInformation("Places import starting: {Count} searches due, budget {Budget} requests.", targets.Count, budget);

                foreach (var target in targets)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        summary.StoppedReason = "Cancelled.";
                        break;
                    }

                    // Start a search only if even its worst case fits in the budget.
                    if (budget < WorstCaseRequestsPerSearch)
                    {
                        summary.StoppedReason = $"Request budget reached ({_requestCap - budget} of {_requestCap}).";
                        break;
                    }

                    PlacesImportResult result;
                    try
                    {
                        result = await _google.SearchAndSaveBusinesses(target.Category, target.Zip);
                    }
                    catch (GooglePlacesFatalException ex)
                    {
                        // Google rejected the request itself; every other search would fail too.
                        // Record the requests (they count against the cap) but keep the pair's
                        // place in the queue: it was not the pair's fault.
                        var rejected = new PlacesImportResult
                        {
                            Category = target.Category,
                            ZipCode = target.Zip,
                            Requests = ex.RequestsSent,
                            Error = ex.Message
                        };
                        AddToSummary(summary, rejected);
                        await _repo.RecordSearchAsync(rejected, markSearched: false);
                        summary.StoppedReason = "Google rejected the request: " + ex.Message;
                        _logger.LogError(ex, "Places import stopped: Google rejected the request.");
                        break;
                    }
                    catch (Exception ex)
                    {
                        // Most likely the database. Nothing is recorded (the database may be down),
                        // so the next run may repeat this pair; stop rather than fail 7 times.
                        summary.StoppedReason = $"Unexpected error on {target.Category} {target.Zip}: {ex.Message}";
                        _logger.LogError(ex, "Places import stopped by an unexpected error on {Category} {ZipCode}.", target.Category, target.Zip);
                        break;
                    }

                    budget -= result.Requests;
                    AddToSummary(summary, result);
                    // Partial results (result.Error set) still count as searched: the pages
                    // fetched are saved, and retrying a failing pair every night would waste
                    // the budget. The error stays visible in tbl_import_searches.last_error.
                    await _repo.RecordSearchAsync(result, markSearched: true);
                }

                _logger.LogInformation(
                    "Places import finished: {Searches} searches, {Requests} requests, {Found} found, {Saved} saved, {Failed} failed. {Stopped}",
                    summary.Searches.Count, summary.Requests, summary.Found, summary.Saved, summary.Failed, summary.StoppedReason);
                return summary;
            }
            finally
            {
                try { await _repo.UnlockAsync(); }
                catch (Exception ex) { _logger.LogError(ex, "Could not release the import run lock."); }
            }
        }

        private static void AddToSummary(ImportRunSummary summary, PlacesImportResult result)
        {
            summary.Searches.Add(result);
            summary.Requests += result.Requests;
            summary.Found += result.Found;
            summary.Saved += result.Saved;
            summary.Failed += result.Failed;
        }
    }
}
