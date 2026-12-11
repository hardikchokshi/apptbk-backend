using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PhysicianBooking.Domain.Modal;
using PhysicianBooking.Services.Implementation;
using PhysicianBooking.Services.Interface;

namespace PhysicianBooking.Tests;

public class PlacesImportJobTests
{
    private readonly Mock<IGooglePlacesService> _google = new();
    private readonly Mock<IImportSearchRepository> _repo = new();
    private readonly Mock<IConfiguration> _config = new();
    private readonly List<(PlacesImportResult Result, bool MarkSearched)> _recorded = new();

    public PlacesImportJobTests()
    {
        _repo.Setup(r => r.TryLockAsync()).ReturnsAsync(true);
        _repo.Setup(r => r.GetRequestsUsedSinceAsync(It.IsAny<DateTime>())).ReturnsAsync(0);
        _repo.Setup(r => r.RecordSearchAsync(It.IsAny<PlacesImportResult>(), It.IsAny<bool>()))
             .Callback<PlacesImportResult, bool>((r, m) => _recorded.Add((r, m)))
             .Returns(Task.CompletedTask);
    }

    private void Due(int count) =>
        _repo.Setup(r => r.GetDueTargetsAsync(It.IsAny<int>(), It.IsAny<int>()))
             .ReturnsAsync((int limit, int _) => Enumerable.Range(1, Math.Min(count, limit))
                 .Select(i => new CategoryZipModal { Category = "Dentist", Zip = $"4818{i}" }).ToList());

    private void GoogleUses(int requests) =>
        _google.Setup(g => g.SearchAndSaveBusinesses(It.IsAny<string>(), It.IsAny<string>()))
               .ReturnsAsync((string c, string z) => new PlacesImportResult
               { Category = c, ZipCode = z, Requests = requests, Found = 2, Saved = 2 });

    private PlacesImportJob CreateJob() =>
        new(_google.Object, _repo.Object, _config.Object, NullLogger<PlacesImportJob>.Instance);

    [Fact]
    public async Task Runs_a_batch_of_seven_by_default_and_records_each()
    {
        Due(50);
        GoogleUses(1);

        var summary = await CreateJob().RunAsync();

        Assert.Equal(7, summary.Searches.Count);
        Assert.Equal(7, summary.Requests);
        Assert.Equal(14, summary.Saved);
        Assert.Equal(7, _recorded.Count);
        Assert.All(_recorded, r => Assert.True(r.MarkSearched));
        _repo.Verify(r => r.GetDueTargetsAsync(7, PlacesImportJob.DefaultMinAgeDays));
        _repo.Verify(r => r.UnlockAsync(), Times.Once);
    }

    [Fact]
    public async Task Never_starts_a_search_whose_worst_case_would_pass_the_cap()
    {
        Due(50);
        GoogleUses(3); // 3 pages each
        _config.Setup(c => c["PlacesImport:MaxSearchesPerRun"]).Returns("50");

        var summary = await CreateJob().RunAsync();

        // Budget 30, worst case 9: searches run while 9 still fit (30,27,24,21,18,15,12,9 -> 8 searches)
        Assert.Equal(8, summary.Searches.Count);
        Assert.Equal(24, summary.Requests);
        Assert.Contains("budget", summary.StoppedReason);
    }

    [Fact]
    public async Task Requests_from_the_last_24_hours_count_against_the_cap()
    {
        Due(50);
        GoogleUses(1);
        _repo.Setup(r => r.GetRequestsUsedSinceAsync(It.IsAny<DateTime>())).ReturnsAsync(22);

        var summary = await CreateJob().RunAsync();

        Assert.Empty(summary.Searches);
        _google.Verify(g => g.SearchAndSaveBusinesses(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Configuration_cannot_raise_the_hard_cap()
    {
        Due(50);
        GoogleUses(3);
        _config.Setup(c => c["PlacesImport:MaxSearchesPerRun"]).Returns("50");
        _config.Setup(c => c["PlacesImport:MaxRequestsPer24h"]).Returns("1000");

        var summary = await CreateJob().RunAsync();

        Assert.True(summary.Requests <= PlacesImportJob.HardRequestCap);
    }

    [Fact]
    public async Task Skips_when_another_run_holds_the_lock()
    {
        _repo.Setup(r => r.TryLockAsync()).ReturnsAsync(false);

        var summary = await CreateJob().RunAsync();

        Assert.Contains("in progress", summary.StoppedReason);
        _google.Verify(g => g.SearchAndSaveBusinesses(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.UnlockAsync(), Times.Never);
    }

    [Fact]
    public async Task Fatal_google_error_stops_the_run_and_keeps_the_pair_in_the_queue()
    {
        Due(5);
        _google.Setup(g => g.SearchAndSaveBusinesses(It.IsAny<string>(), It.IsAny<string>()))
               .ThrowsAsync(new GooglePlacesFatalException(HttpStatusCode.Forbidden, "bad key", 1));

        var summary = await CreateJob().RunAsync();

        Assert.Single(summary.Searches);
        Assert.Equal(1, summary.Requests);
        Assert.Contains("rejected", summary.StoppedReason);
        var record = Assert.Single(_recorded);
        Assert.False(record.MarkSearched);
        Assert.Equal(1, record.Result.Requests);
        _repo.Verify(r => r.UnlockAsync(), Times.Once);
    }

    [Fact]
    public async Task Unexpected_error_stops_the_run_and_releases_the_lock()
    {
        Due(5);
        _google.Setup(g => g.SearchAndSaveBusinesses(It.IsAny<string>(), It.IsAny<string>()))
               .ThrowsAsync(new InvalidOperationException("database down"));

        var summary = await CreateJob().RunAsync();

        Assert.Empty(summary.Searches);
        Assert.Contains("database down", summary.StoppedReason);
        Assert.Empty(_recorded);
        _repo.Verify(r => r.UnlockAsync(), Times.Once);
    }

    [Fact]
    public async Task Partial_search_is_recorded_as_searched_with_its_error()
    {
        Due(1);
        _google.Setup(g => g.SearchAndSaveBusinesses(It.IsAny<string>(), It.IsAny<string>()))
               .ReturnsAsync(new PlacesImportResult
               { Category = "Dentist", ZipCode = "48181", Requests = 4, Found = 2, Error = "Page 2: HTTP 500 after 3 attempts." });

        await CreateJob().RunAsync();

        var record = Assert.Single(_recorded);
        Assert.True(record.MarkSearched);
        Assert.NotNull(record.Result.Error);
    }

    [Fact]
    public async Task Nightly_run_skips_if_a_run_sent_requests_in_the_last_20_hours()
    {
        Due(5);
        GoogleUses(1);
        var now = new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
        _repo.Setup(r => r.GetRequestsUsedSinceAsync(now.AddHours(-PlacesImportJob.NightlyQuietHours))).ReturnsAsync(7);
        var job = CreateJob();
        job.UtcNow = () => now;

        var summary = await job.RunNightlyAsync();

        Assert.Empty(summary.Searches);
        Assert.Contains("Already ran", summary.StoppedReason);
        _repo.Verify(r => r.UnlockAsync(), Times.Once);
    }

    [Fact]
    public async Task Nightly_run_proceeds_when_quiet()
    {
        Due(5);
        GoogleUses(1);

        var summary = await CreateJob().RunNightlyAsync();

        Assert.Equal(5, summary.Searches.Count);
    }

    [Theory]
    [InlineData("2026-12-12T07:59:00Z", "2026-12-12T08:00:00Z")]
    [InlineData("2026-12-12T08:00:00Z", "2026-12-13T08:00:00Z")]
    [InlineData("2026-12-31T23:30:00Z", "2027-01-01T08:00:00Z")]
    public void Next_run_is_the_coming_run_hour(string now, string expected)
    {
        var next = PlacesImportJob.NextRunUtc(DateTime.Parse(now).ToUniversalTime(), 8);
        Assert.Equal(DateTime.Parse(expected).ToUniversalTime(), next);
    }

    [Fact]
    public async Task Cancellation_stops_before_the_next_search()
    {
        Due(5);
        GoogleUses(1);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var summary = await CreateJob().RunAsync(cts.Token);

        Assert.Empty(summary.Searches);
        Assert.Equal("Cancelled.", summary.StoppedReason);
    }
}
