using Dapper;
using Microsoft.Extensions.Configuration;
using PhysicianBooking.Domain;
using PhysicianBooking.Domain.Modal;
using PhysicianBooking.Services.Interface;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace PhysicianBooking.Services.Implementation
{
    public class GooglePlacesService : IGooglePlacesService
    {
        #region Variables
        private readonly HttpClient _httpClient;
        private readonly IConfiguration _config;
        private readonly IDbConnection _db;
        #endregion

        #region Ctor
        public GooglePlacesService(HttpClient httpClient,
            IDbConnection db,
                                   IConfiguration config)
        {
            _httpClient = httpClient;
            _config = config;
            _db = db;
        }
        #endregion

        #region Methods
        public async Task<string> SearchPlaces(string query)
        {
            var apiKey = _config["GoogleApi:ApiKey"];

            var url =
                $"https://maps.googleapis.com/maps/api/place/textsearch/json?query={query}&key={apiKey}";

            return await _httpClient.GetStringAsync(url);
        }

        //public async Task<GooglePlacesResponse> SearchAndSaveBusinesses(string category, string zipCode)
        //{
        //    var _apiKey = _config["GoogleApi:ApiKey"];
        //    var url = "https://places.googleapis.com/v1/places:searchText";

        //    var allBusinessResults = new List<Domain.Place>(); // Use your actual Place DTO class
        //    string currentPageToken = null;

        //    // 1. Set Required Headers (Done once outside the loop)
        //    _httpClient.DefaultRequestHeaders.Clear();
        //    _httpClient.DefaultRequestHeaders.Add("X-Goog-Api-Key", _apiKey);

        //    // CRITICAL: Include "nextPageToken" in the FieldMask to receive it in the response
        //    _httpClient.DefaultRequestHeaders.Add("X-Goog-FieldMask", "places.id,places.displayName,places.formattedAddress," +
        //        "places.reviews,places.nationalPhoneNumber,places.websiteUri,places.rating,places.userRatingCount,nextPageToken");

        //    do
        //    {
        //        // 2. Prepare Request Body
        //        var requestBody = new
        //        {
        //            textQuery = $"{category} in {zipCode}",
        //            includedType = "doctor",
        //            pageSize = 20, // Use pageSize (max 20) instead of maxResultCount
        //            pageToken = currentPageToken // This will be null on the first call
        //        };

        //        // 3. Make API Call
        //        var response = await _httpClient.PostAsJsonAsync(url, requestBody);

        //        if (!response.IsSuccessStatusCode)
        //        {
        //            // Handle error (logging, etc.)
        //            break;
        //        }

        //        // 4. Parse Response
        //        var data = await response.Content.ReadFromJsonAsync<GooglePlacesResponse>();

        //        if (data?.Places != null)
        //        {
        //            allBusinessResults.AddRange(data.Places);
        //        }

        //        // 5. Update the token for the next iteration
        //        currentPageToken = data?.NextPageToken;

        //        // Google enforces a small delay before the nextPageToken becomes active.
        //        // If you get errors, uncomment the line below:
        //        // if (!string.IsNullOrEmpty(currentPageToken)) await Task.Delay(1000);

        //    } while (!string.IsNullOrEmpty(currentPageToken));

        //    // 'allBusinessResults' now contains all records found (up to 60)

        //    var reuslt = new GooglePlacesResponse
        //    {
        //        Places = allBusinessResults,
        //        NextPageToken = currentPageToken
        //    };
        //    Int64 pincode = Convert.ToInt64(zipCode);
        //    this.SavePlaces(reuslt, category, pincode);
        //    return reuslt;
        //}

        public async Task<GooglePlacesResponse> SearchAndSaveBusinesses(string category, string zipCode)
        {


            var apiKey = _config["GoogleApi:ApiKey"];
            if (string.IsNullOrEmpty(apiKey))
                throw new InvalidOperationException("Google API Key is not configured.");
            var url = "https://places.googleapis.com/v1/places:searchText";
            var allBusinessResults = new List<Domain.Place>();
            string? currentPageToken = null;
            // Field mask explicitly scoped
            //var fieldMask = "places.id,places.displayName,places.formattedAddress," +
            //                "places.reviews,places.nationalPhoneNumber,places.websiteUri," +
            //                "places.rating,places.userRatingCount,nextPageToken";
            var fieldMask = "places.id,places.displayName,places.formattedAddress,places.addressComponents," +
            "places.reviews,places.nationalPhoneNumber,places.websiteUri," +
            "places.rating,places.userRatingCount,places.regularOpeningHours.weekdayDescriptions,nextPageToken";
            do
            {
                var requestBody = new
                {
                    textQuery = $"{category} near {zipCode}, USA", // "near" often performs better than "in"
                    pageSize = 20,
                    pageToken = currentPageToken
                    // REMOVED includedType unless your method ONLY handles doctors
                };

                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Add("X-Goog-Api-Key", apiKey);
                request.Headers.Add("X-Goog-FieldMask", fieldMask);
                request.Content = JsonContent.Create(requestBody);

                using var response = await _httpClient.SendAsync(request);

                if (!response.IsSuccessStatusCode)
                {
                    var errorBody = await response.Content.ReadAsStringAsync();
                    //_logger.LogError("Google Places API error: {StatusCode} - {Body}", response.StatusCode, errorBody);
                    break;
                }

                var data = await response.Content.ReadFromJsonAsync<GooglePlacesResponse>();

                if (data?.Places != null)
                {
                    // Filter results to only include the exact zip code
                    var filteredPlaces = data.Places.Where(p =>
                        p.AddressComponents != null &&
                        p.AddressComponents.Any(c =>
                             c.LongText == zipCode // or use .Contains if you want to match 48187-1234
                        )
                    ).ToList();
                    allBusinessResults.AddRange(filteredPlaces);
                }

                currentPageToken = data?.NextPageToken;

                // CRITICAL: Keep this uncommented. Google needs ~1.5–2s to index the next page token.
                if (!string.IsNullOrEmpty(currentPageToken))
                {
                    await Task.Delay(1500);
                }
            } while (!string.IsNullOrEmpty(currentPageToken));

            var finalResult = new GooglePlacesResponse
            {
                Places = allBusinessResults,
                NextPageToken = null // fully exhausted
            };

            // Safe parse for non-numeric postal codes (UK, CA, etc.)
            if (long.TryParse(zipCode, out long numericPincode))
            {
                // this.SavePlaces(finalResult, category, numericPincode);
                this.SavePlacesScheduler(finalResult, category, numericPincode);
            }
            else
            {
                //_logger.LogWarning("Postal code {ZipCode} is non-numeric; saving with 0 or handling separately.", zipCode);
                this.SavePlacesScheduler(finalResult, category, 0);
            }

            return finalResult;
        }

        public async Task<List<CategoryZipModal>> GetCategoryZips()
        {
            // Get all unique category & zip combinations stored in tbl_places
            string sql = @"
        SELECT c.name AS Category, CAST(z.code AS TEXT) AS Zip
FROM public.tbl_specialties c
CROSS JOIN public.tbl_zipcodes z;";

            var targets = (await _db.QueryAsync<CategoryZipModal>(sql)).ToList();
            return targets;
        }

        #endregion

        #region Scheduler Methods


        // One row per business per specialty: the same Google place can be listed
        // under several specialties. Requires the unique constraint
        // (place_id, specialty) from db/migrations/2026-12-11-places-unique-per-specialty.sql.
        internal const string UpsertPlaceSql = @"
        INSERT INTO public.tbl_places (
            place_id, name, location, latitude, longitude, rating, reviews, phone, 
            website, google_maps_url, business_status, created_at, specialty, 
            zip_code, bio, city, state, experience
        )
        VALUES (
            @place_id, @name, @location, @latitude, @longitude, @rating, @reviews, @phone, 
            @website, @google_maps_url, @business_status, @created_at, @specialty, 
            @zip_code, @bio, @city, @state, @experience
        )
        ON CONFLICT (place_id, specialty)
        DO UPDATE SET
            name = EXCLUDED.name,
            location = EXCLUDED.location,
            latitude = EXCLUDED.latitude,
            longitude = EXCLUDED.longitude,
            rating = EXCLUDED.rating,
            reviews = EXCLUDED.reviews,
            phone = EXCLUDED.phone,
            website = EXCLUDED.website,
            google_maps_url = EXCLUDED.google_maps_url,
            business_status = EXCLUDED.business_status,
            zip_code = EXCLUDED.zip_code,
            bio = EXCLUDED.bio,
            city = EXCLUDED.city,
            state = EXCLUDED.state
        RETURNING id;";

        private void SavePlacesScheduler(GooglePlacesResponse modal, string category, Int64 zipCode)
        {
            if (modal?.Places == null || modal.Places.Count == 0)
                return;

            if (_db.State != ConnectionState.Open)
                _db.Open();

            foreach (var place in modal.Places)
            {
                using var transaction = _db.BeginTransaction();
                try
                {
                    string city = "", state = "";
                    if (!string.IsNullOrEmpty(place.FormattedAddress))
                    {
                        var parts = place.FormattedAddress.Split(',');
                        if (parts.Length >= 3)
                        {
                            city = parts[1].Trim();
                            var stateParts = parts[2].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (stateParts.Length > 0)
                            {
                                state = stateParts[0];
                            }
                        }
                    }

                    // Insert new place OR update existing place and return its primary key id
                    var placeDbId = _db.ExecuteScalar<Int64>(UpsertPlaceSql, new
                    {
                        place_id = (string)place.Id,
                        name = (string?)place.DisplayName?.Text ?? "",
                        created_at = System.DateTime.Now,
                        location = (string?)place.FormattedAddress ?? "",
                        rating = (double?)place.Rating ?? 0,
                        latitude = (double?)place.Location?.Latitude ?? 0,
                        longitude = (double?)place.Location?.Longitude ?? 0,
                        reviews = (int?)place.UserRatingCount ?? 0,
                        phone = (string?)place.NationalPhoneNumber ?? "",
                        website = (string?)place.WebsiteUri ?? "",
                        google_maps_url = (string?)place.GoogleMapsUri ?? "",
                        business_status = "",
                        specialty = (string)category,
                        zip_code = (Int64)zipCode,
                        bio = (string?)place.EditorialSummary ?? "No description provided",
                        city = city,
                        state = state,
                        experience = (int?)null
                    }, transaction: transaction);

                    // Delete old reviews and insert updated reviews
                    this.SaveReviewsScheduler(place.Reviews, placeDbId, transaction);
                    //this.SaveWorkingHours(place.RegularOpeningHours, placeDbId);
                    this.SaveWorkingHours(place.RegularOpeningHours, placeDbId, transaction);

                    transaction.Commit();
                }
                catch (Exception ex)
                {
                    transaction.Rollback();
                    // Log error here (e.g., _logger.LogError(ex, "Error saving place {PlaceId}", place.Id);)
                }
            }
        }

        private void SaveReviewsScheduler(List<PhysicianBooking.Domain.Review> modal, Int64 place_id, IDbTransaction transaction)
        {
            string deleteSql = @"DELETE FROM public.tbl_reviews WHERE place_id = @place_id;";

            string insertSql = @"
        INSERT INTO public.tbl_reviews (place_id, author, rating, date, text)
        VALUES (@place_id, @author, @rating, @date, @text);";

            // 1. Remove old reviews for this place
            _db.Execute(deleteSql, new { place_id }, transaction: transaction);

            // 2. Insert updated reviews
            if (modal != null && modal.Count > 0)
            {
                var reviewList = modal.Select(review => new
                {
                    place_id = place_id,
                    author = (string?)review?.AuthorAttribution?.DisplayName ?? "",
                    rating = Convert.ToInt32(review?.Rating ?? 0),
                    date = review?.PublishTime ?? DateTime.Now,
                    text = (string?)review?.Text?.Text ?? ""
                }).ToList();

                _db.Execute(insertSql, reviewList, transaction: transaction);
            }
        }

        private void SaveWorkingHours(RegularOpeningHours? regularOpeningHours, Int64 place_id, IDbTransaction transaction)
        {
            // Replace 'public.tbl_working_hours' and column names with your actual table/columns
            string deleteSql = @"DELETE FROM public.tbl_working_hours WHERE place_id = @place_id;";

            string insertSql = @"
        INSERT INTO public.tbl_working_hours (place_id, details)
        VALUES (@place_id, @details);";

            // 1. Remove old working hours for this place
            _db.Execute(deleteSql, new { place_id }, transaction: transaction);

            // 2. Insert updated working hours
            if (regularOpeningHours?.WeekdayDescriptions != null && regularOpeningHours.WeekdayDescriptions.Count > 0)
            {
                var hoursList = regularOpeningHours.WeekdayDescriptions.Select(desc => new
                {
                    place_id = place_id,
                    details = desc
                }).ToList();

                _db.Execute(insertSql, hoursList, transaction: transaction);
            }
        }

        #endregion
    }
}
