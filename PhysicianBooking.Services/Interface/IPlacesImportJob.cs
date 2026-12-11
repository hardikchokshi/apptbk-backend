using PhysicianBooking.Domain.Modal;
using System.Threading;
using System.Threading.Tasks;

namespace PhysicianBooking.Services.Interface
{
    /// <summary>
    /// One run of the nightly Google Places import: a small batch of the oldest
    /// specialty/zip pairs, within a hard cap on Google requests per 24 hours.
    /// </summary>
    public interface IPlacesImportJob
    {
        /// <summary>Runs one batch now (manual runs on Dev).</summary>
        Task<ImportRunSummary> RunAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// The scheduled run: like RunAsync, but does nothing if a run already sent
        /// Google requests in the last 20 hours (several API replicas wake together).
        /// </summary>
        Task<ImportRunSummary> RunNightlyAsync(CancellationToken cancellationToken = default);
    }
}
