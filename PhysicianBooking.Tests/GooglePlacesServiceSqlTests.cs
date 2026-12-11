using PhysicianBooking.Services.Implementation;

namespace PhysicianBooking.Tests;

public class GooglePlacesServiceSqlTests
{
    private static string Normalize(string sql) =>
        System.Text.RegularExpressions.Regex.Replace(sql, @"\s+", " ");

    [Fact]
    public void Upsert_matches_on_place_and_specialty()
    {
        Assert.Contains("ON CONFLICT (place_id, specialty)", Normalize(GooglePlacesService.UpsertPlaceSql));
    }

    [Fact]
    public void Upsert_never_overwrites_specialty_of_existing_row()
    {
        Assert.DoesNotContain("specialty = EXCLUDED.specialty", Normalize(GooglePlacesService.UpsertPlaceSql));
    }
}
