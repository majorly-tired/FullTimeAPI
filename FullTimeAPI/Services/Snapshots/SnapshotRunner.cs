using System.Diagnostics;
using FullTimeAPI.Models;
using FullTimeAPI.Services.Interfaces;

namespace FullTimeAPI.Services.Snapshots
{
    /// <summary>
    /// Runs one snapshot refresh at a time. Divisions are fetched one after another, never in
    /// parallel, with a pause between page loads. Every fetch goes through the app's singleton
    /// PlaywrightPageFetcher, so a run reuses its one shared browser session.
    /// </summary>
    public class SnapshotRunner
    {
        private readonly SnapshotOptions _options;
        private readonly SnapshotStore _store;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SnapshotRunner> _logger;
        private readonly CancellationToken _appStopping;
        private readonly SemaphoreSlim _runLock = new(1, 1);
        private SnapshotRunInfo? _currentRun;

        public SnapshotRunner(SnapshotOptions options, SnapshotStore store, IServiceScopeFactory scopeFactory,
            IHostApplicationLifetime lifetime, ILogger<SnapshotRunner> logger)
        {
            _appStopping = lifetime.ApplicationStopping;
            _options = options;
            _store = store;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public bool IsRunning => _runLock.CurrentCount == 0;
        public SnapshotRunInfo? CurrentRun => _currentRun;

        /// <summary>
        /// Starts a run in the background. Returns false, without starting one, when a run is
        /// already in progress.
        /// </summary>
        public bool TryStart(string trigger)
        {
            var stoppingToken = _appStopping;
            if (!_runLock.Wait(0))
                return false;

            _ = Task.Run(async () =>
            {
                try
                {
                    await RunLockedAsync(trigger, stoppingToken);
                }
                finally
                {
                    _runLock.Release();
                }
            });
            return true;
        }

        /// <summary>Runs now and waits for it. Returns false if a run was already in progress.</summary>
        public async Task<bool> RunAsync(string trigger, CancellationToken stoppingToken)
        {
            if (!await _runLock.WaitAsync(0, stoppingToken))
                return false;
            try
            {
                await RunLockedAsync(trigger, stoppingToken);
                return true;
            }
            finally
            {
                _runLock.Release();
            }
        }

        private async Task RunLockedAsync(string trigger, CancellationToken stoppingToken)
        {
            var run = new SnapshotRunInfo { Trigger = trigger, StartedAt = DateTimeOffset.UtcNow };
            _currentRun = run;
            var stopwatch = Stopwatch.StartNew();
            _logger.LogInformation("Snapshot run started ({Trigger}) for {Count} divisions", trigger, _options.Divisions.Count);

            try
            {
                var previous = _store.Current;
                var next = new Models.Snapshot();

                using var scope = _scopeFactory.CreateScope();
                var fixturesService = scope.ServiceProvider.GetRequiredService<IFixturesService>();
                var resultsService = scope.ServiceProvider.GetRequiredService<IResultsService>();
                var leagueService = scope.ServiceProvider.GetRequiredService<ILeagueService>();

                var first = true;
                foreach (var divisionId in _options.Divisions)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    if (!first)
                        await Task.Delay(_options.RequestDelay, stoppingToken);
                    first = false;

                    previous.Divisions.TryGetValue(divisionId, out var old);
                    try
                    {
                        next.Divisions[divisionId] = await RefreshDivisionAsync(
                            divisionId, old, fixturesService, resultsService, leagueService, stoppingToken);
                        run.DivisionsSucceeded++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                    {
                        // Keep what we had, flagged with the error, rather than blanking the division.
                        var message = $"{ex.GetType().Name}: {ex.Message}";
                        _logger.LogWarning(ex, "Snapshot refresh failed for division {DivisionId}; keeping previous data", divisionId);
                        next.Divisions[divisionId] = new DivisionSnapshot
                        {
                            Name = old?.Name ?? string.Empty,
                            Fixtures = old?.Fixtures ?? new(),
                            Results = old?.Results ?? new(),
                            RefreshedAt = old?.RefreshedAt,
                            Error = message,
                        };
                        run.Errors[divisionId] = message;
                        run.DivisionsFailed++;
                    }
                }

                next.Updated = DateTimeOffset.UtcNow;
                Finish(run, stopwatch);
                await _store.SaveAsync(next, run);
                _logger.LogInformation("Snapshot run finished in {Seconds:F1}s: {Ok} ok, {Failed} failed",
                    run.DurationSeconds, run.DivisionsSucceeded, run.DivisionsFailed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                _logger.LogInformation("Snapshot run cancelled by shutdown; the previous snapshot is kept");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Snapshot run failed");
            }
            finally
            {
                _currentRun = null;
            }
        }

        private async Task<DivisionSnapshot> RefreshDivisionAsync(
            string divisionId,
            DivisionSnapshot? old,
            IFixturesService fixturesService,
            IResultsService resultsService,
            ILeagueService leagueService,
            CancellationToken token)
        {
            // Same URLs as the Fixtures/Results endpoints, so Cup and County Cup rows and the
            // type field are included.
            var query = new FullTimeQuery { DivisionId = divisionId };

            var fixtures = await WithRetriesAsync(() => fixturesService.FetchFixtures(query), $"fixtures for {divisionId}", token);
            await Task.Delay(_options.RequestDelay, token);
            var results = await WithRetriesAsync(() => resultsService.FetchResults(query), $"results for {divisionId}", token);

            // An empty page where we had data before is far more likely a block or layout change
            // than a division that emptied overnight, so treat it as a failure.
            if (fixtures.Count == 0 && results.Count == 0 && (old?.Fixtures.Count > 0 || old?.Results.Count > 0))
                throw new InvalidOperationException("Full-Time returned no fixtures and no results; kept previous data");

            // The division name comes from the league table page. That's an extra page load, so it
            // is only fetched once and then carried forward; failing to get it isn't fatal.
            var name = old?.Name ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    await Task.Delay(_options.RequestDelay, token);
                    name = (await leagueService.GetLeagueStandings(divisionId))?.DivisionName ?? string.Empty;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not get the name of division {DivisionId}", divisionId);
                }
            }

            // Fallback: the most common competition among the division's league ("L") rows.
            if (string.IsNullOrWhiteSpace(name))
                name = results.Where(r => r.Type == "L").Select(r => r.Competition)
                    .Concat(fixtures.Where(f => f.Type == "L").Select(f => f.Competition))
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .GroupBy(c => c)
                    .OrderByDescending(g => g.Count())
                    .Select(g => g.Key)
                    .FirstOrDefault() ?? string.Empty;

            return new DivisionSnapshot
            {
                Name = name,
                Fixtures = fixtures,
                Results = results,
                RefreshedAt = DateTimeOffset.UtcNow,
            };
        }

        private async Task<T> WithRetriesAsync<T>(Func<Task<T>> fetch, string what, CancellationToken token)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await fetch();
                }
                catch (Exception ex) when (attempt < _options.Attempts && ex is not OperationCanceledException)
                {
                    var wait = TimeSpan.FromSeconds(Math.Max(5, _options.RequestDelay.TotalSeconds) * attempt);
                    _logger.LogWarning(ex, "Fetching {What} failed (attempt {Attempt}/{Attempts}); retrying in {Wait}s",
                        what, attempt, _options.Attempts, wait.TotalSeconds);
                    await Task.Delay(wait, token);
                }
            }
        }

        private static void Finish(SnapshotRunInfo run, Stopwatch stopwatch)
        {
            run.FinishedAt = DateTimeOffset.UtcNow;
            run.DurationSeconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
        }
    }
}
