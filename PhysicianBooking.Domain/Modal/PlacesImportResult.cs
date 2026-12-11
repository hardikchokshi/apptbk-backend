namespace PhysicianBooking.Domain.Modal
{
    /// <summary>
    /// Outcome of one Google Places search (one specialty in one zip code).
    /// </summary>
    public class PlacesImportResult
    {
        public string Category { get; set; } = "";
        public string ZipCode { get; set; } = "";

        /// <summary>HTTP requests sent to Google, retries included (each one can be billed).</summary>
        public int Requests { get; set; }

        /// <summary>Places returned by Google that are in this zip code.</summary>
        public int Found { get; set; }

        public int Saved { get; set; }
        public int Failed { get; set; }

        /// <summary>Why the search stopped early, or null if it finished normally.</summary>
        public string? Error { get; set; }
    }
}
