using FullTimeAPI.Models;

namespace FullTimeAPI.Services.Interfaces
{
    public interface IResultsService
    {
        Task<List<Result>> GetResultsByLeague(string divisionId, string specificTeamName = "");
        Task<List<Result>> GetResultsByLeague(string divisionId, string selectedSeason, string specificTeamName = "");
        Task<List<Result>> GetResults(FullTimeQuery query, string specificTeamName = "");
        Task<List<FormResult>> GetTeamForm(string divisionId, string teamName);
        Task<List<Result>> FetchResults(FullTimeQuery query);
    }
}
