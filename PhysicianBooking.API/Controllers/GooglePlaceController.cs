using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PhysicianBooking.Services.Interface;

namespace PhysicianBooking.API.Controllers
{
    /// <summary>
    /// Runs one batch of the Google Places import by hand (for testing on Dev).
    /// Calls the PAID Google Places API, within the job's daily request cap.
    /// Disabled unless "Features:GooglePlacesImport" is true. Keep it OFF in Production.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    public class GooglePlaceController : ControllerBase, IActionFilter
    {
        private readonly IPlacesImportJob _job;
        private readonly bool _importEnabled;

        public GooglePlaceController(IPlacesImportJob job, IConfiguration configuration)
        {
            _job = job;
            _importEnabled = configuration.GetValue<bool>("Features:GooglePlacesImport");
        }

        [NonAction]
        public void OnActionExecuting(ActionExecutingContext context)
        {
            if (!_importEnabled)
            {
                context.Result = NotFound();
            }
        }

        [NonAction]
        public void OnActionExecuted(ActionExecutedContext context) { }

        [HttpGet("Job")]
        public async Task<IActionResult> Search(CancellationToken cancellationToken)
        {
            var summary = await _job.RunAsync(cancellationToken);
            return Ok(summary);
        }
    }
}
