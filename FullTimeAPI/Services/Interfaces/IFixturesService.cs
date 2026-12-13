using FullTimeAPI.Models;

namespace FullTimeAPI.Services.Interfaces
{
    public interface IFixturesService
    {
        Task<List<Fixture>> GetFixturesByDivision(string divionId, string specificTeamName = "");
        Task<List<Fixture>> GetFixturesByDivision(string divionId, string selectedSeason, string specificTeamName = "");
        Task<List<Fixture>> GetFixtures(FullTimeQuery query, string specificTeamName = "");
        Task<List<Fixture>> FetchFixtures(FullTimeQuery query);
    }
}
