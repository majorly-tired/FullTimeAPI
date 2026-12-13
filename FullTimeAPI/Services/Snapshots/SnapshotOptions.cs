using Cronos;

namespace FullTimeAPI.Services.Snapshots
{
    /// <summary>
    /// Snapshot settings. Each one is read from an environment variable (SNAPSHOT_DIVISIONS, ...)
    /// or from the "Snapshot" section of appsettings (Snapshot:Divisions, ...); the environment
    /// variable wins.
    /// </summary>
    public class SnapshotOptions
    {
        /// <summary>
        /// Daily at 07:00, and Sundays every 30 minutes from 11:00 to 18:30. Cron expressions,
        /// separated by ';', in UK time.
        /// </summary>
        public const string DefaultSchedule = "0 7 * * *; 0,30 11-18 * * 0";

        public List<string> Divisions { get; init; } = new();
        public List<string> ScheduleText { get; init; } = new();
        public List<CronExpression> Schedule { get; init; } = new();
        public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;
        public string FilePath { get; init; } = string.Empty;
        public string StatusFilePath => Path.ChangeExtension(FilePath, null) + "-status.json";
        public string? ApiKey { get; init; }
        public TimeSpan RequestDelay { get; init; } = TimeSpan.FromSeconds(3);
        public int Attempts { get; init; } = 3;
        public TimeSpan MaxAgeOnStartup { get; init; } = TimeSpan.FromHours(6);

        public static SnapshotOptions FromConfiguration(IConfiguration configuration, ILogger logger)
        {
            string? Get(string env, string key)
            {
                var value = configuration[env];
                if (string.IsNullOrWhiteSpace(value))
                    value = configuration[$"Snapshot:{key}"];
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }

            double GetNumber(string env, string key, double fallback, double min) =>
                double.TryParse(Get(env, key), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= min
                    ? number
                    : fallback;

            var divisions = (Get("SNAPSHOT_DIVISIONS", "Divisions") ?? string.Empty)
                .Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct()
                .ToList();

            var (scheduleText, schedule) = ParseSchedule(Get("SNAPSHOT_SCHEDULE", "Schedule"), logger);

            var filePath = Get("SNAPSHOT_FILE", "File") ?? Path.Combine("data", "snapshot.json");
            if (!Path.IsPathRooted(filePath))
                filePath = Path.Combine(AppContext.BaseDirectory, filePath);

            return new SnapshotOptions
            {
                Divisions = divisions,
                ScheduleText = scheduleText,
                Schedule = schedule,
                TimeZone = ResolveTimeZone(Get("SNAPSHOT_TIMEZONE", "TimeZone") ?? "Europe/London", logger),
                FilePath = Path.GetFullPath(filePath),
                ApiKey = Get("SNAPSHOT_KEY", "Key"),
                RequestDelay = TimeSpan.FromSeconds(GetNumber("SNAPSHOT_REQUEST_DELAY_SECONDS", "RequestDelaySeconds", 3, 0)),
                Attempts = (int)GetNumber("SNAPSHOT_ATTEMPTS", "Attempts", 3, 1),
                MaxAgeOnStartup = TimeSpan.FromHours(GetNumber("SNAPSHOT_MAX_AGE_HOURS", "MaxAgeHours", 6, 0)),
            };
        }

        // Expressions are separated by ';' or '|' (commas belong to cron itself). An invalid
        // expression is logged and skipped; if none are valid the default schedule is used.
        private static (List<string>, List<CronExpression>) ParseSchedule(string? text, ILogger logger)
        {
            List<string> parts(string s) => s
                .Split(new[] { ';', '|', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            var texts = new List<string>();
            var expressions = new List<CronExpression>();
            foreach (var part in parts(text ?? DefaultSchedule))
            {
                try
                {
                    expressions.Add(CronExpression.Parse(part));
                    texts.Add(part);
                }
                catch (CronFormatException ex)
                {
                    logger.LogError(ex, "Ignoring invalid SNAPSHOT_SCHEDULE entry {Expression}", part);
                }
            }

            if (expressions.Count == 0 && text != null)
            {
                logger.LogError("SNAPSHOT_SCHEDULE has no valid entries; using the default {Schedule}", DefaultSchedule);
                return ParseSchedule(null, logger);
            }

            return (texts, expressions);
        }

        // "Europe/London" covers GMT/BST. Windows hosts without ICU know it as "GMT Standard Time".
        private static TimeZoneInfo ResolveTimeZone(string id, ILogger logger)
        {
            foreach (var candidate in new[] { id, "Europe/London", "GMT Standard Time" })
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(candidate);
                }
                catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
                {
                    logger.LogWarning("Time zone {TimeZone} not found", candidate);
                }
            }
            logger.LogError("No UK time zone found; the snapshot schedule runs in UTC");
            return TimeZoneInfo.Utc;
        }

        public DateTimeOffset? NextOccurrence(DateTimeOffset after) =>
            Schedule
                .Select(expression => expression.GetNextOccurrence(after, TimeZone))
                .Where(next => next.HasValue)
                .OrderBy(next => next)
                .FirstOrDefault();
    }
}
