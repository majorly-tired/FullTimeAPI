using System.Security.Cryptography;
using System.Text;
using FullTimeAPI.Models;
using FullTimeAPI.Services.Snapshots;
using Microsoft.AspNetCore.Mvc;

namespace FullTimeAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class SnapshotController : ControllerBase
    {
        private const string ApiKeyHeader = "X-Api-Key";

        private readonly SnapshotOptions _options;
        private readonly SnapshotStore _store;
        private readonly SnapshotRunner _runner;
        private readonly SnapshotScheduler _scheduler;

        public SnapshotController(SnapshotOptions options, SnapshotStore store, SnapshotRunner runner, SnapshotScheduler scheduler)
        {
            _options = options;
            _store = store;
            _runner = runner;
            _scheduler = scheduler;
        }

        /// <summary>
        /// Returns the latest snapshot: fixtures and results (Cup and County Cup rows included)
        /// for every division in SNAPSHOT_DIVISIONS. Served from memory; never calls Full-Time.
        /// </summary>
        /// <response code="200">The latest snapshot ({ updated, divisions: { id: { name, fixtures, results, refreshedAt, error? } } })</response>
        [HttpGet]
        [Produces("application/json")]
        [ProducesResponseType(typeof(Snapshot), StatusCodes.Status200OK)]
        public ContentResult GetSnapshot() =>
            Content(_store.CurrentJson, "application/json", Encoding.UTF8);

        /// <summary>
        /// Returns the snapshot service's status: the last run's time, duration and per-division
        /// errors, whether a run is in progress, and when the next scheduled run is.
        /// </summary>
        [HttpGet("status")]
        [ProducesResponseType(typeof(SnapshotStatus), StatusCodes.Status200OK)]
        public ActionResult<SnapshotStatus> GetStatus() => Ok(BuildStatus());

        /// <summary>
        /// Starts a snapshot run now. Needs the SNAPSHOT_KEY value in the X-Api-Key header
        /// (or as "Authorization: Bearer KEY"). Returns straight away; poll /api/Snapshot/status.
        /// </summary>
        /// <response code="202">The run started</response>
        /// <response code="400">SNAPSHOT_DIVISIONS is empty</response>
        /// <response code="401">Missing or wrong API key</response>
        /// <response code="409">A run is already in progress</response>
        /// <response code="503">SNAPSHOT_KEY isn't set, so refresh is disabled</response>
        [HttpPost("refresh")]
        public IActionResult Refresh()
        {
            if (string.IsNullOrEmpty(_options.ApiKey))
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "Refresh is disabled: SNAPSHOT_KEY is not set." });

            if (!KeyMatches(ProvidedKey(), _options.ApiKey))
                return Unauthorized(new { error = $"Missing or invalid API key. Send it in the {ApiKeyHeader} header." });

            if (_options.Divisions.Count == 0)
                return BadRequest(new { error = "SNAPSHOT_DIVISIONS is empty; there is nothing to refresh." });

            if (!_runner.TryStart("manual"))
                return Conflict(new { error = "A snapshot run is already in progress.", status = BuildStatus() });

            return Accepted(new { started = true, status = BuildStatus() });
        }

        private string? ProvidedKey()
        {
            if (Request.Headers.TryGetValue(ApiKeyHeader, out var key) && !string.IsNullOrEmpty(key))
                return key.ToString();

            var authorization = Request.Headers.Authorization.ToString();
            const string bearer = "Bearer ";
            return authorization.StartsWith(bearer, StringComparison.OrdinalIgnoreCase)
                ? authorization.Substring(bearer.Length).Trim()
                : null;
        }

        // Constant-time comparison, so response timing doesn't leak how much of the key matched.
        private static bool KeyMatches(string? provided, string expected) =>
            provided != null &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected));

        private SnapshotStatus BuildStatus() => new()
        {
            Running = _runner.IsRunning,
            CurrentRun = _runner.CurrentRun,
            LastRun = _store.LastRun,
            SnapshotUpdated = _store.Current.Updated,
            NextScheduledRun = _options.Divisions.Count > 0 ? _scheduler.NextRun ?? _options.NextOccurrence(DateTimeOffset.UtcNow) : null,
            SkippedScheduledRuns = _runner.SkippedScheduledRuns,
            LastSkippedScheduledRun = _runner.LastSkippedScheduledRun,
            Divisions = _options.Divisions,
            Schedule = _options.ScheduleText,
            TimeZone = _options.TimeZone.Id,
            RefreshKeyConfigured = !string.IsNullOrEmpty(_options.ApiKey),
        };
    }
}
