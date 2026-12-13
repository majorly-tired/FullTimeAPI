namespace FullTimeAPI.Services.Snapshots
{
    /// <summary>
    /// Loads the saved snapshot at startup, refreshes it if it's stale, then runs refreshes on
    /// the SNAPSHOT_SCHEDULE cron schedule (UK time by default).
    /// </summary>
    public class SnapshotScheduler : BackgroundService
    {
        private readonly SnapshotOptions _options;
        private readonly SnapshotStore _store;
        private readonly SnapshotRunner _runner;
        private readonly ILogger<SnapshotScheduler> _logger;

        public SnapshotScheduler(SnapshotOptions options, SnapshotStore store, SnapshotRunner runner, ILogger<SnapshotScheduler> logger)
        {
            _options = options;
            _store = store;
            _runner = runner;
            _logger = logger;
        }

        public DateTimeOffset? NextRun { get; private set; }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            // Load before the app starts taking requests, so GET /api/Snapshot serves the saved
            // snapshot from the first request.
            _store.Load();
            return base.StartAsync(cancellationToken);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();

            if (_options.Divisions.Count == 0)
            {
                _logger.LogInformation("SNAPSHOT_DIVISIONS is empty; scheduled snapshots are off");
                return;
            }

            _logger.LogInformation("Snapshot schedule ({TimeZone}): {Schedule} for divisions {Divisions}",
                _options.TimeZone.Id, string.Join("; ", _options.ScheduleText), string.Join(", ", _options.Divisions));

            try
            {
                if (NeedsStartupRefresh(out var reason))
                {
                    _logger.LogInformation("Refreshing the snapshot at startup: {Reason}", reason);
                    await _runner.RunAsync("startup", stoppingToken);
                }

                while (!stoppingToken.IsCancellationRequested)
                {
                    NextRun = _options.NextOccurrence(DateTimeOffset.UtcNow);
                    if (NextRun == null)
                    {
                        _logger.LogWarning("The snapshot schedule has no future runs");
                        return;
                    }

                    // Sleep in chunks of at most an hour so a clock change or a long sleep never
                    // drifts far from the schedule.
                    var wait = NextRun.Value - DateTimeOffset.UtcNow;
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait < TimeSpan.FromHours(1) ? wait : TimeSpan.FromHours(1), stoppingToken);
                        if (DateTimeOffset.UtcNow < NextRun.Value)
                            continue;
                    }

                    // Never overlap runs: if one is still going (a manual refresh, or a slow run),
                    // this occurrence is skipped rather than queued. RunAsync's lock enforces the
                    // same thing if a run starts between this check and the call.
                    if (_runner.IsRunning || !await _runner.RunAsync("schedule", stoppingToken))
                    {
                        var current = _runner.CurrentRun;
                        _runner.RecordSkipped(NextRun.Value);
                        _logger.LogInformation(
                            "Skipped the scheduled snapshot run due at {Due}: a {Trigger} run started at {Started} is still in progress",
                            NextRun.Value, current?.Trigger ?? "previous", current?.StartedAt);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }

        private bool NeedsStartupRefresh(out string reason)
        {
            var snapshot = _store.Current;
            if (snapshot.Updated == null)
            {
                reason = "no saved snapshot";
                return true;
            }

            var age = DateTimeOffset.UtcNow - snapshot.Updated.Value;
            if (age > _options.MaxAgeOnStartup)
            {
                reason = $"saved snapshot is {age.TotalHours:F1} hours old";
                return true;
            }

            var missing = _options.Divisions.Where(id => !snapshot.Divisions.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                reason = $"divisions not in the saved snapshot: {string.Join(", ", missing)}";
                return true;
            }

            reason = string.Empty;
            return false;
        }
    }
}
