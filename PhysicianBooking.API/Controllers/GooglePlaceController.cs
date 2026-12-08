using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PhysicianBooking.Services.Implementation;

namespace PhysicianBooking.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class GooglePlaceController : ControllerBase
    {
        private readonly GooglePlacesService _service;
        public GooglePlaceController(GooglePlacesService service) => _service = service;

        [HttpGet("Job")]
        public async Task<IActionResult> Search()
        {
            var categoryZipList = await _service.GetCategoryZips();

            foreach (var categoryZip in categoryZipList)
            {
                await _service.SearchAndSaveBusinesses(categoryZip.Category, categoryZip.Zip);
            }
            //await _service.SearchAndSaveBusinesses("Physical Therapy", "48187");
            return Ok();
        }

    }
}
