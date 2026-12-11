using PhysicianBooking.Services.Implementation;
using PhysicianBooking.Services.Interface;

namespace PhysicianBooking.API.Jobs
{
    /// <summary>
    /// Runs the Google Places import once a night inside the API.
    /// Off unless "PlacesImport:ScheduleEnabled" is true (it needs "GoogleApi:ApiKey").
    /// Time: "PlacesImport:RunAtUtcHour" (default 8 = 3 AM Eastern standard time).
    /// Every API replica runs this timer; the job's lock and 20-hour check make
    /// sure only one of them actually runs a batch.
    /// </summary>
    public class PlacesImportHostedService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<PlacesImportHostedService> _logger;
        private readonly bool _enabled;
        private readonly int _runAtUtcHour;

        public PlacesImportHostedService(IServiceScopeFactory scopeFactory, IConfiguration config,
            ILogger<PlacesImportHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _enabled = config.GetValue<bool>("PlacesImport:ScheduleEnabled");
            _runAtUtcHour = Math.Clamp(config.GetValue("PlacesImport:RunAtUtcHour", 8), 0, 23);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_enabled)
            {
                _logger.LogInformation("Places nightly import schedule is off (PlacesImport:ScheduleEnabled).");
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var next = PlacesImportJob.NextRunUtc(DateTime.UtcNow, _runAtUtcHour);
                _logger.LogInformation("Places nightly import next run at {NextRunUtc:u}.", next);

                try
                {
                    await Task.Delay(next - DateTime.UtcNow, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return; // app shutting down
                }

                try
                {
                    // New scope per run: fresh DB connection, disposed (and lock released) afterwards.
                    using var scope = _scopeFactory.CreateScope();
                    var job = scope.ServiceProvider.GetRequiredService<IPlacesImportJob>();
                    await job.RunNightlyAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Never let one bad night stop the timer (or the API).
                    _logger.LogError(ex, "Places nightly import failed.");
                }
            }
        }
    }
}
