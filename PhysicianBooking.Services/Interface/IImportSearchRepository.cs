using PhysicianBooking.Domain.Modal;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PhysicianBooking.Services.Interface
{
    /// <summary>
    /// Bookkeeping for the nightly Google Places import (table tbl_import_searches).
    /// </summary>
    public interface IImportSearchRepository
    {
        /// <summary>Takes the run lock; false if another run holds it.</summary>
        Task<bool> TryLockAsync();
        Task UnlockAsync();

        /// <summary>Google requests recorded since the given time.</summary>
        Task<int> GetRequestsUsedSinceAsync(DateTime sinceUtc);

        /// <summary>Specialty/zip pairs not searched for minAgeDays, never-searched and oldest first.</summary>
        Task<List<CategoryZipModal>> GetDueTargetsAsync(int limit, int minAgeDays);

        /// <summary>
        /// Saves the outcome of one search. markSearched = false records the requests
        /// and error without moving the pair to the back of the queue.
        /// </summary>
        Task RecordSearchAsync(PlacesImportResult result, bool markSearched);
    }
}
