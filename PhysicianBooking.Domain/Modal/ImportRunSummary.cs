using System.Collections.Generic;

namespace PhysicianBooking.Domain.Modal
{
    /// <summary>
    /// Outcome of one run of the nightly Google Places import job.
    /// </summary>
    public class ImportRunSummary
    {
        /// <summary>Google requests this run sent (retries included).</summary>
        public int Requests { get; set; }
        public int Found { get; set; }
        public int Saved { get; set; }
        public int Failed { get; set; }

        /// <summary>One entry per specialty/zip searched in this run.</summary>
        public List<PlacesImportResult> Searches { get; set; } = new();

        /// <summary>Why the run ended before finishing its batch, or null.</summary>
        public string? StoppedReason { get; set; }
    }
}
