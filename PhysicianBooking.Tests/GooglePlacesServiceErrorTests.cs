using System.Data;
using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PhysicianBooking.Services.Implementation;

namespace PhysicianBooking.Tests;

public class GooglePlacesServiceErrorTests
{
    private const string Zip = "48187";

    /// <summary>Plays back canned responses (or exceptions) in order and counts calls.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _steps;
        public int Calls { get; private set; }

        public FakeHandler(params Func<HttpResponseMessage>[] steps) => _steps = new(steps);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (_steps.Count == 0) throw new InvalidOperationException("Unexpected extra request");
            return Task.FromResult(_steps.Dequeue()());
        }
    }

    private static Func<HttpResponseMessage> Status(HttpStatusCode code) =>
        () => new HttpResponseMessage(code) { Content = new StringContent("{\"error\":\"x\"}") };

    private static Func<HttpResponseMessage> Throws(Exception ex) => () => throw ex;

    private static Func<HttpResponseMessage> Page(int places, string? nextToken = null, string zip = Zip)
    {
        var items = string.Join(",", Enumerable.Range(1, places).Select(i =>
            $"{{\"id\":\"p{i}\",\"addressComponents\":[{{\"longText\":\"{zip}\"}}]}}"));
        var token = nextToken == null ? "" : $",\"nextPageToken\":\"{nextToken}\"";
        var json = $"{{\"places\":[{items}]{token}}}";
        return () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    // The mocked connection hands Dapper no command, so every save fails:
    // that lets these tests count failed saves without a real database.
    private static GooglePlacesService CreateService(FakeHandler handler)
    {
        var db = new Mock<IDbConnection>();
        db.Setup(d => d.State).Returns(ConnectionState.Open);
        db.Setup(d => d.BeginTransaction()).Returns(new Mock<IDbTransaction>().Object);

        var config = new Mock<IConfiguration>();
        config.Setup(c => c["GoogleApi:ApiKey"]).Returns("test-key");

        return new GooglePlacesService(new HttpClient(handler), db.Object, config.Object,
            NullLogger<GooglePlacesService>.Instance)
        {
            PageDelay = TimeSpan.Zero,
            RetryBaseDelay = TimeSpan.Zero
        };
    }

    [Fact]
    public async Task Server_error_is_retried_then_succeeds()
    {
        var handler = new FakeHandler(Status(HttpStatusCode.ServiceUnavailable), Page(0));
        var result = await CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip);

        Assert.Equal(2, result.Requests);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task Network_error_is_retried_then_succeeds()
    {
        var handler = new FakeHandler(Throws(new HttpRequestException("reset")), Page(0));
        var result = await CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip);

        Assert.Equal(2, result.Requests);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task Rate_limit_gives_up_after_max_retries_without_throwing()
    {
        var handler = new FakeHandler(
            Status(HttpStatusCode.TooManyRequests),
            Status(HttpStatusCode.TooManyRequests),
            Status(HttpStatusCode.TooManyRequests));
        var result = await CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip);

        Assert.Equal(GooglePlacesService.MaxRetries + 1, result.Requests);
        Assert.Contains("429", result.Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Rejected_request_is_fatal_and_not_retried(HttpStatusCode code)
    {
        var handler = new FakeHandler(Status(code));

        var ex = await Assert.ThrowsAsync<GooglePlacesFatalException>(
            () => CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip));
        Assert.Equal(code, ex.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Pages_are_capped()
    {
        var handler = new FakeHandler(Page(0, "t1"), Page(0, "t2"), Page(0, "t3"), Page(0, "t4"));
        var result = await CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip);

        Assert.Equal(GooglePlacesService.MaxPages, result.Requests);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task Failed_page_keeps_earlier_pages()
    {
        var handler = new FakeHandler(
            Page(2, "t1"),
            Status(HttpStatusCode.InternalServerError),
            Status(HttpStatusCode.InternalServerError),
            Status(HttpStatusCode.InternalServerError));
        var result = await CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip);

        Assert.Equal(4, result.Requests);
        Assert.Equal(2, result.Found);
        Assert.StartsWith("Page 2", result.Error);
    }

    [Fact]
    public async Task Failed_saves_are_counted_not_thrown()
    {
        var handler = new FakeHandler(Page(3));
        var result = await CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip);

        Assert.Equal(3, result.Found);
        Assert.Equal(0, result.Saved);
        Assert.Equal(3, result.Failed);
    }

    [Fact]
    public async Task Places_outside_the_zip_are_not_counted()
    {
        var handler = new FakeHandler(Page(2, zip: "99999"));
        var result = await CreateService(handler).SearchAndSaveBusinesses("Dentist", Zip);

        Assert.Equal(0, result.Found);
        Assert.Equal(0, result.Failed);
    }
}
