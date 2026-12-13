namespace FullTimeAPI.Models
{
    /// <summary>
    /// The Full-Time page parameters a fixtures/results request can pass through. Only DivisionId
    /// is required; the rest are optional and are left off the URL when empty.
    /// </summary>
    public class FullTimeQuery
    {
        public string DivisionId { get; set; } = string.Empty;
        public string? Season { get; set; }
        public string? LeagueId { get; set; }
        public string? FixtureGroupKey { get; set; }

        // Every part goes into the cache key, so two requests that build different URLs never
        // share a cached response.
        public string CacheKey(string prefix, string teamName) =>
            $"{prefix}-{DivisionId}-{Season}-{LeagueId}-{FixtureGroupKey}-{teamName}";

        public string Describe() =>
            $"division {DivisionId}, season {Season}, league {LeagueId}, fixtureGroupKey {FixtureGroupKey}";

        /// <summary>
        /// Builds the Full-Time URL for results.html or fixtures.html.
        /// </summary>
        /// <remarks>
        /// The scraper used to send selectedRelatedFixtureOption=1, which limits the page to the
        /// division's own league games and drops the cup rows (Type "Cup", "CC", ...). It is no
        /// longer sent, matching the Full-Time page that lists every row, and
        /// selectedCompetition=0 asks for all competitions.
        /// </remarks>
        public string BuildUrl(string baseUrl, int itemsPerPage)
        {
            var parameters = new List<KeyValuePair<string, string>>();
            void Add(string key, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    parameters.Add(new(key, value.Trim()));
            }

            Add("league", LeagueId);
            Add("selectedSeason", Season);
            Add("selectedDivision", DivisionId);
            Add("selectedCompetition", "0");
            Add("selectedFixtureGroupKey", FixtureGroupKey);
            Add("itemsPerPage", itemsPerPage.ToString());

            return baseUrl + "?" + string.Join("&",
                parameters.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        }
    }
}
