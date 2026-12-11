using System;
using System.Net;

namespace PhysicianBooking.Services.Implementation
{
    /// <summary>
    /// Google rejected the request itself (bad key, API disabled, billing off, bad request).
    /// Every later search would fail the same way, so the whole import run must stop.
    /// </summary>
    public class GooglePlacesFatalException : Exception
    {
        public HttpStatusCode StatusCode { get; }

        /// <summary>Google requests the failed search sent, the rejected one included.</summary>
        public int RequestsSent { get; }

        public GooglePlacesFatalException(HttpStatusCode statusCode, string message, int requestsSent = 1)
            : base(message)
        {
            StatusCode = statusCode;
            RequestsSent = requestsSent;
        }
    }
}
