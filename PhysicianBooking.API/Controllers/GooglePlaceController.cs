using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PhysicianBooking.Domain.Modal;
using PhysicianBooking.Services.Implementation;

namespace PhysicianBooking.API.Controllers
{
    /// <summary>
    /// Data-import endpoints that call the PAID Google Places API and save results to the database.
    /// Disabled unless "Features:GooglePlacesImport" is true. Keep it OFF in Production:
    /// the site reads from the database, so production never needs Google.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    public class GooglePlaceController : ControllerBase, IActionFilter
    {
        private readonly GooglePlacesService _service;
        private readonly bool _importEnabled;

        public GooglePlaceController(GooglePlacesService service, IConfiguration configuration)
        {
            _service = service;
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
        public async Task<IActionResult> Search()
        {
            var categoryZipList = await _service.GetCategoryZips();
            var results = new List<PlacesImportResult>();

            try
            {
                foreach (var categoryZip in categoryZipList)
                {
                    results.Add(await _service.SearchAndSaveBusinesses(categoryZip.Category, categoryZip.Zip));
                }
            }
            catch (GooglePlacesFatalException ex)
            {
                // Google rejected the request (key, billing, bad request): stop the whole run
                return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message, completed = results });
            }
            return Ok(results);
        }

    }
}
