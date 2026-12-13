using FullTimeAPI.Models;
using FullTimeAPI.Services.Interfaces;
using HtmlAgilityPack;
using Microsoft.Extensions.Caching.Memory;

namespace FullTimeAPI.Services
{
    public class ResultsService : IResultsService
    {
        private readonly IPageFetcher _pageFetcher;
        private readonly IMemoryCache _memoryCache;
        private readonly ILogger<ResultsService> _logger;
        private readonly TimeSpan _cacheDuration = TimeSpan.FromMinutes(30);
        private const string BaseUrl = "https://fulltime.thefa.com/results.html";
        private const int MaxItemsPerPage = 500;

        public ResultsService(IPageFetcher pageFetcher, IMemoryCache memoryCache, ILogger<ResultsService> logger)
        {
            _pageFetcher = pageFetcher ?? throw new ArgumentNullException(nameof(pageFetcher));
            _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task<List<Result>> GetResultsByLeague(string divisionId, string specificTeamName = "") =>
            GetResults(new FullTimeQuery { DivisionId = divisionId }, specificTeamName);

        public Task<List<Result>> GetResultsByLeague(string divisionId, string selectedSeason, string specificTeamName = "") =>
            GetResults(new FullTimeQuery { DivisionId = divisionId, Season = selectedSeason }, specificTeamName);

        public async Task<List<Result>> GetResults(FullTimeQuery query, string specificTeamName = "")
        {
            if (string.IsNullOrWhiteSpace(query?.DivisionId))
                throw new ArgumentException("League ID cannot be empty", nameof(query));

            specificTeamName ??= string.Empty;
            string cacheKey = query.CacheKey("Results", specificTeamName);

            if (_memoryCache.TryGetValue(cacheKey, out List<Result> cachedList) && cachedList?.Any() == true)
            {
                _logger.LogInformation("Retrieved results from cache for {Query}", query.Describe());
                return cachedList;
            }

            try
            {
                var results = await FetchAndParseResults(query);
                var filteredResults = FilterByTeam(results, specificTeamName);

                if (filteredResults.Any())
                    _memoryCache.Set(cacheKey, filteredResults, DateTimeOffset.Now.Add(_cacheDuration));

                return filteredResults;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching results for {Query}", query.Describe());
                throw;
            }
        }

        public async Task<List<FormResult>> GetTeamForm(string divisionId, string teamName)
        {
            if (string.IsNullOrWhiteSpace(divisionId))
                throw new ArgumentException("Division ID cannot be empty", nameof(divisionId));
            
            if (string.IsNullOrWhiteSpace(teamName))
                throw new ArgumentException("Team name cannot be empty", nameof(teamName));

            string cacheKey = $"TeamForm-{divisionId}-{teamName}";

            if (_memoryCache.TryGetValue(cacheKey, out List<FormResult> cachedForm) && cachedForm?.Any() == true)
            {
                _logger.LogInformation("Retrieved team form from cache for team {TeamName} in division {DivisionId}", teamName, divisionId);
                return cachedForm;
            }

            try
            {
                // Get all results for the team
                var matchResults = await GetResultsByLeague(divisionId, teamName);
                
                _logger.LogInformation("Found {ResultCount} total results for team {TeamName}", matchResults.Count, teamName);
                
                // Take last 5 results (most recent first) - will return fewer if less available
                matchResults = matchResults.Take(5).ToList();
                
                _logger.LogInformation("Processing {ResultCount} results for form guide", matchResults.Count);
                
                var formResult = new List<FormResult>();
                
                foreach (var result in matchResults)
                {
                    var scoreString = result.Score.Split("-");
                    var parsedHome = int.TryParse(scoreString[0].Trim(), out int homeScore);
                    var parsedAway = int.TryParse(scoreString.Length > 1 ? scoreString[1].Trim() : "0", out int awayScore);

                    if (parsedHome && parsedAway)
                    {
                        // Check if team is home or away
                        if (result.HomeTeam.Contains(teamName, StringComparison.OrdinalIgnoreCase))
                        {
                            // Team is playing at home
                            if (homeScore > awayScore)
                                formResult.Add(FormResult.W);
                            else if (homeScore == awayScore)
                                formResult.Add(FormResult.D);
                            else
                                formResult.Add(FormResult.L);
                        }
                        else if (result.AwayTeam.Contains(teamName, StringComparison.OrdinalIgnoreCase))
                        {
                            // Team is playing away
                            if (awayScore > homeScore)
                                formResult.Add(FormResult.W);
                            else if (homeScore == awayScore)
                                formResult.Add(FormResult.D);
                            else
                                formResult.Add(FormResult.L);
                        }
                    }
                    else
                    {
                        // Handle non-numeric scores (H, A, P)
                        if (result.HomeTeam.Contains(teamName, StringComparison.OrdinalIgnoreCase))
                        {
                            if (result.Score.StartsWith("H", StringComparison.OrdinalIgnoreCase))
                                formResult.Add(FormResult.W);
                            else if (result.Score.StartsWith("P", StringComparison.OrdinalIgnoreCase))
                                formResult.Add(FormResult.P);
                            else if (result.Score.StartsWith("A", StringComparison.OrdinalIgnoreCase))
                                formResult.Add(FormResult.L);
                        }
                        else if (result.AwayTeam.Contains(teamName, StringComparison.OrdinalIgnoreCase))
                        {
                            if (result.Score.StartsWith("A", StringComparison.OrdinalIgnoreCase))
                                formResult.Add(FormResult.W);
                            else if (result.Score.StartsWith("P", StringComparison.OrdinalIgnoreCase))
                                formResult.Add(FormResult.P);
                            else if (result.Score.StartsWith("H", StringComparison.OrdinalIgnoreCase))
                                formResult.Add(FormResult.L);
                        }
                    }
                }

                if (formResult.Any())
                    _memoryCache.Set(cacheKey, formResult, DateTimeOffset.Now.Add(_cacheDuration));

                return formResult;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching team form for team {TeamName} in division {DivisionId}", teamName, divisionId);
                throw;
            }
        }

        /// <summary>
        /// Fetches straight from Full-Time, skipping the response cache and the team filter.
        /// The snapshot service uses it so scheduled runs always get fresh data.
        /// </summary>
        public Task<List<Result>> FetchResults(FullTimeQuery query)
        {
            if (string.IsNullOrWhiteSpace(query?.DivisionId))
                throw new ArgumentException("Division ID cannot be empty", nameof(query));
            return FetchAndParseResults(query);
        }

        private async Task<List<Result>> FetchAndParseResults(FullTimeQuery query)
        {
            var url = query.BuildUrl(BaseUrl, MaxItemsPerPage);
            var context = $"results ({query.Describe()})";
            var result = await _pageFetcher.GetHtmlAsync(url);
            EnsureSuccessOrLog(result, context);

            var document = new HtmlDocument();
            document.LoadHtml(result.Content);

            var resultsNode = document.GetElementbyId("results-list");
            if (resultsNode == null)
            {
                LogMissingNode($"results-list ({context})", result);
                return new List<Result>();
            }

            // The old fixed path (div/div[3]/div/div[2]/div) is kept so league rows parse exactly
            // as before. As a safety net for rows laid out elsewhere in the list (whatever their
            // competition: L, Cup, CC, ...), each score cell is also walked up to the nearest
            // element that also holds the date cell. Where both find the same match, the outer
            // node wins, because the type and date cells sit in the outer row.
            var candidates = new List<HtmlNode>();
            void AddRows(IEnumerable<HtmlNode>? nodes)
            {
                if (nodes != null) candidates.AddRange(nodes.Where(n => n != null));
            }

            AddRows(resultsNode.SelectNodes("div/div[3]/div/div[2]/div"));
            AddRows(resultsNode.SelectNodes(".//div[contains(@class, 'score-col')]")?
                .Select(score => score.SelectSingleNode("ancestor::div[.//div[contains(@class, 'datetime-col')]][1]")));

            var distinct = candidates.Distinct().ToList();
            var rowNodes = distinct
                .Where(n => !n.Ancestors().Any(a => distinct.Contains(a)))
                .Where(n => n != resultsNode && n.SelectNodes(".//div[contains(@class, 'score-col')]")?.Count == 1)
                .OrderBy(n => n.StreamPosition)
                .ToList();

            if (rowNodes.Count == 0)
            {
                LogMissingNode($"results-list rows ({context})", result);
                return new List<Result>();
            }

            return rowNodes.Select(ParseResultRow).Where(r => r != null && (r.HomeTeam.Length > 0 || r.AwayTeam.Length > 0)).ToList();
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

        private Result ParseResultRow(HtmlNode item)
        {
            try
            {
                var fixtureDateTime = Helpers.NormalizeText(item.SelectSingleNode(".//div[@class='datetime-col']")?.InnerText ?? string.Empty);
                var homeTeam = Helpers.NormalizeText(item.SelectSingleNode(".//div[@class='home-team-col flex middle right']")?.InnerText ?? string.Empty);
                var awayTeam = Helpers.NormalizeText(item.SelectSingleNode(".//div[@class='road-team-col flex middle left']")?.InnerText ?? string.Empty);
                var rawScore = Helpers.NormalizeText(item.SelectSingleNode(".//div[@class='score-col']")?.InnerText ?? string.Empty);
                var division = Helpers.FullText(item.SelectSingleNode(".//div[contains(@class, 'fg-col')]"));
                var type = Helpers.RowType(item, "div");

                var scoreForSplitting = rawScore;
                var parenIndex = rawScore.IndexOf('(');
                if (parenIndex >= 0)
                {
                    scoreForSplitting = rawScore.Substring(0, parenIndex).Trim();
                }
                var scoreParts = scoreForSplitting.Split('-');
                string homeScore = scoreParts.Length > 0 ? scoreParts[0].Trim() : string.Empty;
                string awayScore = scoreParts.Length > 1 ? scoreParts[1].Trim() : string.Empty;

                return new Result
                {
                    FixtureDateTime = fixtureDateTime,
                    HomeTeam = homeTeam,
                    AwayTeam = awayTeam,
                    Score = rawScore,
                    HomeScore = homeScore,
                    AwayScore = awayScore,
                    Division = division,
                    Competition = division,
                    Type = type
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing match result row");
                return null;
            }
        }

        private List<Result> FilterByTeam(List<Result> results, string specificTeamName)
        {
            if (string.IsNullOrEmpty(specificTeamName))
                return results;

            return results
                .Where(f => f.AwayTeam.Contains(specificTeamName, StringComparison.OrdinalIgnoreCase) ||
                            f.HomeTeam.Contains(specificTeamName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

    }
}
