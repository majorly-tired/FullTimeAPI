using FullTimeAPI.Models;
using FullTimeAPI.Services.Interfaces;
using HtmlAgilityPack;
using Microsoft.Extensions.Caching.Memory;

namespace FullTimeAPI.Services
{
    public class FixturesService : IFixturesService
    {
        private readonly IPageFetcher _pageFetcher;
        private readonly IMemoryCache _memoryCache;
        private readonly ILogger<FixturesService> _logger;
        private readonly TimeSpan _cacheDuration = TimeSpan.FromMinutes(30);
        private const string BaseUrl = "https://fulltime.thefa.com/fixtures.html";
        private const int MaxItemsPerPage = 500;

        public FixturesService(IPageFetcher pageFetcher, IMemoryCache memoryCache, ILogger<FixturesService> logger)
        {
            _pageFetcher = pageFetcher ?? throw new ArgumentNullException(nameof(pageFetcher));
            _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task<List<Fixture>> GetFixturesByDivision(string divisionId, string specificTeamName = "") =>
            GetFixtures(new FullTimeQuery { DivisionId = divisionId }, specificTeamName);

        public Task<List<Fixture>> GetFixturesByDivision(string divisionId, string selectedSeason, string specificTeamName = "") =>
            GetFixtures(new FullTimeQuery { DivisionId = divisionId, Season = selectedSeason }, specificTeamName);

        public async Task<List<Fixture>> GetFixtures(FullTimeQuery query, string specificTeamName = "")
        {
            if (string.IsNullOrWhiteSpace(query?.DivisionId))
                throw new ArgumentException("division ID cannot be empty", nameof(query));

            specificTeamName ??= string.Empty;
            string cacheKey = query.CacheKey("Fixtures", specificTeamName);

            if (_memoryCache.TryGetValue(cacheKey, out List<Fixture> cachedList) && cachedList?.Any() == true)
            {
                _logger.LogInformation("Retrieved fixtures from cache for {Query}", query.Describe());
                return cachedList;
            }

            try
            {
                var fixtures = await FetchAndParseFixtures(query);
                var filteredFixtures = FilterByTeam(fixtures, specificTeamName);

                if (filteredFixtures.Any())
                    _memoryCache.Set(cacheKey, filteredFixtures, DateTimeOffset.Now.Add(_cacheDuration));

                return filteredFixtures;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching fixtures for {Query}", query.Describe());
                throw;
            }
        }

        /// <summary>
        /// Fetches straight from Full-Time, skipping the response cache and the team filter.
        /// The snapshot service uses it so scheduled runs always get fresh data.
        /// </summary>
        public Task<List<Fixture>> FetchFixtures(FullTimeQuery query)
        {
            if (string.IsNullOrWhiteSpace(query?.DivisionId))
                throw new ArgumentException("Division ID cannot be empty", nameof(query));
            return FetchAndParseFixtures(query);
        }

        private async Task<List<Fixture>> FetchAndParseFixtures(FullTimeQuery query)
        {
            var url = query.BuildUrl(BaseUrl, MaxItemsPerPage);
            var context = $"fixtures ({query.Describe()})";
            var result = await _pageFetcher.GetHtmlAsync(url);
            EnsureSuccessOrLog(result, context);

            var document = new HtmlDocument();
            document.LoadHtml(result.Content);

            // contains() rather than an exact class match, so an extra class on the table wrapper
            // doesn't silently empty the list.
            var rows = document.DocumentNode.SelectNodes(
                "//div[contains(@class, 'fixtures-table')]/table/tbody/tr");
            if (rows == null)
            {
                LogMissingNode($"fixtures rows ({context})", result);
                return new List<Fixture>();
            }

            return rows.Select(ParseFixtureRow).Where(fixture => fixture != null).ToList();
        }

        // After the fetcher's retry policy has given up, a non-success response (403, 5xx, a
        // bounce to an unexpected page) would otherwise throw a bare exception that the
        // middleware turns into an opaque 503. Log what FullTime actually returned first - status,
        // final URL and a body snippet - so the failure is diagnosable, then throw as before.
        private void EnsureSuccessOrLog(PageFetchResult result, string context)
        {
            if (result.IsSuccess)
                return;

            var body = result.Content ?? string.Empty;
            var snippet = body.Length > 500 ? body.Substring(0, 500) : body;

            _logger.LogWarning(
                "Upstream non-success for {Context}. status={Status} finalUrl={FinalUrl} bodyLength={Length} snippet={Snippet}",
                context, result.StatusCode, result.FinalUrl, body.Length, snippet);

            throw new HttpRequestException($"FullTime request failed with status {result.StatusCode} for {context}");
        }

        // When an expected node is missing we can't tell a genuinely empty division from a
        // redirect/block page (both yield blank). Log enough about the actual response to tell
        // them apart from production logs: final URL surfaces redirects, the snippet surfaces
        // block/consent pages.
        private void LogMissingNode(string nodeName, PageFetchResult result)
        {
            var content = result.Content ?? string.Empty;
            var snippet = content.Length > 500 ? content.Substring(0, 500) : content;
            _logger.LogWarning(
                "Missing {NodeName}. status={Status} finalUrl={FinalUrl} contentLength={Length} snippet={Snippet}",
                nodeName, result.StatusCode, result.FinalUrl, content.Length, snippet);
        }

        private Fixture ParseFixtureRow(HtmlNode item)
        {
            try
            {
                // Extract home team
                var homeTeamNode = item.SelectSingleNode(".//td[contains(@class, 'home-team')]");
                var homeTeam = homeTeamNode != null
                    ? Helpers.NormalizeText(homeTeamNode.InnerText)
                    : string.Empty;

                // Extract away team
                var awayTeamNode = item.SelectSingleNode(".//td[contains(@class, 'road-team')]");
                var awayTeam = awayTeamNode != null
                    ? Helpers.NormalizeText(awayTeamNode.InnerText)
                    : string.Empty;

                // Extract location 
                var locationNode = item.SelectSingleNode(".//td[contains(@class, 'left cell-divider') and not(.//span) and not(contains(@class, 'home-team')) and not(contains(@class, 'road-team'))]/a");
                var location = locationNode != null
                    ? Helpers.NormalizeText(locationNode.InnerText)
                    : string.Empty;

                // Extract competition
                string competition = string.Empty;
                if (locationNode?.ParentNode != null)
                {
                    var nextTdNode = locationNode.ParentNode.SelectSingleNode("following-sibling::td");
                    competition = Helpers.FullText(nextTdNode);
                }
                if (string.IsNullOrEmpty(competition))
                    competition = Helpers.FullText(item.SelectSingleNode(".//td[contains(@class, 'fg-col')]"));

                // Extract date and time
                // Prefer the cell whose first span looks like a date, so a Type cell ("Cup", "CC")
                // that also uses a span is never mistaken for the date; fall back to the old match.
                var dateTimeNode = item.SelectSingleNode(".//td[contains(@class, 'left cell-divider') and .//span[1][contains(., '/')]]")
                    ?? item.SelectSingleNode(".//td[contains(@class, 'left cell-divider') and .//span]");
                string date = string.Empty;
                string time = string.Empty;
                if (dateTimeNode != null)
                {
                    var dateNode = dateTimeNode.SelectSingleNode(".//span[1]");
                    var timeNode = dateTimeNode.SelectSingleNode(".//span[2]");
                    date = dateNode != null
                        ? Helpers.NormalizeText(dateNode.InnerText)
                        : string.Empty;
                    time = timeNode != null
                        ? Helpers.NormalizeText(timeNode.InnerText)
                        : string.Empty;
                }
                var fixtureDateTime = $"{date} {time}".Trim();

                return new Fixture
                {
                    HomeTeam = homeTeam,
                    AwayTeam = awayTeam,
                    Location = location,
                    FixtureDateTime = fixtureDateTime,
                    Competition = competition,
                    Type = Helpers.RowType(item, "td")
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing fixture row");
                return null;
            }
        }
        
        private List<Fixture> FilterByTeam(List<Fixture> fixtures, string specificTeamName)
        {
            if (string.IsNullOrEmpty(specificTeamName))
                return fixtures;

            return fixtures
                .Where(f => f.AwayTeam.Contains(specificTeamName, StringComparison.OrdinalIgnoreCase) ||
                           f.HomeTeam.Contains(specificTeamName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }
}