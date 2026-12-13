using FullTimeAPI.Models;
using FullTimeAPI.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace FullTimeAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class FixturesController : ControllerBase
    {
        private readonly IFixturesService _fixturesService;

        public FixturesController(IFixturesService fixturesService)
        {
            _fixturesService = fixturesService;
        }

        /// <summary>
        /// Retrieves fixtures for a given division or a specific team in that division.
        /// </summary>
        /// <param name="divisionId">The ID of the division to retrieve fixtures for.</param>
        /// <param name="teamName">Optional: The team name (or part of) to filter fixtures (default is an empty string).</param>
        /// <param name="leagueId">Optional: Full-Time league ID (the "league" URL parameter), e.g. 3326454.</param>
        /// <param name="season">Optional: Full-Time season ID (selectedSeason), e.g. 503728397.</param>
        /// <param name="fixtureGroupKey">Optional: Full-Time selectedFixtureGroupKey, e.g. 1_944844817.</param>
        /// <returns>A list of fixtures matching the division/team.</returns>
        /// <response code="200">Returns the list of fixtures</response>
        /// <response code="500">If an error occurs</response>
        [HttpGet("{divisionId}")]
        public async Task<IActionResult> GetFixtures(
            string divisionId,
            [FromQuery] string teamName = "",
            [FromQuery] string? leagueId = null,
            [FromQuery] string? season = null,
            [FromQuery] string? fixtureGroupKey = null)
        {
            var fixtures = await _fixturesService.GetFixtures(new FullTimeQuery
            {
                DivisionId = divisionId,
                LeagueId = leagueId,
                Season = season,
                FixtureGroupKey = fixtureGroupKey
            }, teamName);
            return Ok(fixtures);
        }

        /// <summary>
        /// Retrieves fixtures for a given division and season, optionally filtered by team.
        /// </summary>
        /// <param name="divisionId">The ID of the division to retrieve fixtures for.</param>
        /// <param name="season">The season to retrieve fixtures for.</param>
        /// <param name="teamName">Optional: The team name (or part of) to filter fixtures (default is an empty string).</param>
        /// <param name="leagueId">Optional: Full-Time league ID (the "league" URL parameter), e.g. 3326454.</param>
        /// <param name="fixtureGroupKey">Optional: Full-Time selectedFixtureGroupKey, e.g. 1_944844817.</param>
        /// <returns>A list of fixtures matching the division/season/team.</returns>
        /// <response code="200">Returns the list of fixtures</response>
        /// <response code="500">If an error occurs</response>
        [HttpGet("{divisionId}/season/{season}")]
        public async Task<IActionResult> GetFixturesBySeason(
            string divisionId,
            string season,
            [FromQuery] string teamName = "",
            [FromQuery] string? leagueId = null,
            [FromQuery] string? fixtureGroupKey = null)
        {
            var fixtures = await _fixturesService.GetFixtures(new FullTimeQuery
            {
                DivisionId = divisionId,
                LeagueId = leagueId,
                Season = season,
                FixtureGroupKey = fixtureGroupKey
            }, teamName);
            return Ok(fixtures);
        }
    }
}
