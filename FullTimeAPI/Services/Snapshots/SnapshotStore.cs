using System.Text.Json;
using System.Text.Json.Serialization;
using FullTimeAPI.Models;

namespace FullTimeAPI.Services.Snapshots
{
    /// <summary>
    /// Holds the latest snapshot in memory, already serialized so GET /api/Snapshot can return
    /// it without any work, and mirrors it to a JSON file so it survives restarts.
    /// </summary>
    public class SnapshotStore
    {
        public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private readonly SnapshotOptions _options;
        private readonly ILogger<SnapshotStore> _logger;
        private readonly object _gate = new();
        private Models.Snapshot _snapshot = new();
        private string _json;
        private SnapshotRunInfo? _lastRun;

        public SnapshotStore(SnapshotOptions options, ILogger<SnapshotStore> logger)
        {
            _options = options;
            _logger = logger;
            _json = JsonSerializer.Serialize(_snapshot, JsonOptions);
        }

        // Treat the returned snapshot as read-only: runs build a new one and swap it in.
        public Models.Snapshot Current { get { lock (_gate) return _snapshot; } }
        public string CurrentJson { get { lock (_gate) return _json; } }
        public SnapshotRunInfo? LastRun { get { lock (_gate) return _lastRun; } }

        public void Load()
        {
            try
            {
                if (File.Exists(_options.FilePath))
                {
                    var json = File.ReadAllText(_options.FilePath);
                    var snapshot = JsonSerializer.Deserialize<Models.Snapshot>(json, JsonOptions);
                    if (snapshot != null)
                    {
                        lock (_gate)
                        {
                            _snapshot = snapshot;
                            _json = JsonSerializer.Serialize(snapshot, JsonOptions);
                        }
                        _logger.LogInformation("Loaded snapshot from {Path} (updated {Updated}, {Count} divisions)",
                            _options.FilePath, snapshot.Updated, snapshot.Divisions.Count);
                    }
                }
                else
                {
                    _logger.LogInformation("No snapshot file at {Path} yet", _options.FilePath);
                }

                if (File.Exists(_options.StatusFilePath))
                {
                    var lastRun = JsonSerializer.Deserialize<SnapshotRunInfo>(File.ReadAllText(_options.StatusFilePath), JsonOptions);
                    lock (_gate) _lastRun = lastRun;
                }
            }
            catch (Exception ex)
            {
                // A corrupt or unreadable file shouldn't stop the API: start empty and let the
                // startup refresh rebuild it.
                _logger.LogError(ex, "Could not load the snapshot from {Path}; starting empty", _options.FilePath);
            }
        }

        public async Task SaveAsync(Models.Snapshot snapshot, SnapshotRunInfo run)
        {
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            lock (_gate)
            {
                _snapshot = snapshot;
                _json = json;
                _lastRun = run;
            }

            try
            {
                await WriteAtomicallyAsync(_options.FilePath, json);
                await WriteAtomicallyAsync(_options.StatusFilePath, JsonSerializer.Serialize(run, JsonOptions));
            }
            catch (Exception ex)
            {
                // The in-memory copy is still served; only persistence across restarts is lost.
                _logger.LogError(ex, "Could not write the snapshot to {Path}", _options.FilePath);
            }
        }

        // Write to a temp file and move it into place, so a crash mid-write never leaves a
        // half-written snapshot for the next startup to choke on.
        private static async Task WriteAtomicallyAsync(string path, string content)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, content);
            File.Move(temp, path, overwrite: true);
        }
    }
}
