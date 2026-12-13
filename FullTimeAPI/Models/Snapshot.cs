namespace FullTimeAPI.Models
{
    /// <summary>
    /// Fixtures and results for every configured division, refreshed on a schedule by the
    /// snapshot service and served as-is by GET /api/Snapshot.
    /// </summary>
    public class Snapshot
    {
        public DateTimeOffset? Updated { get; set; }
        public Dictionary<string, DivisionSnapshot> Divisions { get; set; } = new();
    }

    public class DivisionSnapshot
    {
        public string Name { get; set; } = string.Empty;
        public List<Fixture> Fixtures { get; set; } = new();
        public List<Result> Results { get; set; } = new();
        /// <summary>When this division's data was last fetched successfully.</summary>
        public DateTimeOffset? RefreshedAt { get; set; }
        /// <summary>Set when the latest run failed for this division; its data is then the previous run's.</summary>
        public string? Error { get; set; }
    }

    /// <summary>What happened on a snapshot run. Saved next to the snapshot file.</summary>
    public class SnapshotRunInfo
    {
        public string Trigger { get; set; } = string.Empty;
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public double? DurationSeconds { get; set; }
        public int DivisionsSucceeded { get; set; }
        public int DivisionsFailed { get; set; }
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public class SnapshotStatus
    {
        public bool Running { get; set; }
        public SnapshotRunInfo? CurrentRun { get; set; }
        public SnapshotRunInfo? LastRun { get; set; }
        public DateTimeOffset? SnapshotUpdated { get; set; }
        public DateTimeOffset? NextScheduledRun { get; set; }
        /// <summary>Scheduled runs skipped because another run was still in progress (since startup).</summary>
        public int SkippedScheduledRuns { get; set; }
        public DateTimeOffset? LastSkippedScheduledRun { get; set; }
        public List<string> Divisions { get; set; } = new();
        public List<string> Schedule { get; set; } = new();
        public string TimeZone { get; set; } = string.Empty;
        public bool RefreshKeyConfigured { get; set; }
    }
}
