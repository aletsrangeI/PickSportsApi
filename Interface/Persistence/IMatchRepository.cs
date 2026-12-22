using Domain.Entities;

namespace Interface.Persistence;

public interface IMatchRepository : IGenericRepository<Match>
{
    Task<Match?> GetByEspnGameIdAsync(string espnGameId);
    /// <summary>Obtiene los partidos cuyos identificadores de juego coinciden con la colección proporcionada.</summary>
    Task<IReadOnlyList<Match>> GetByEspnGameIdsAsync(IEnumerable<string> espnGameIds);
    Task<Match?> GetByIdWithTeamsAsync(int id);
    Task<IEnumerable<Match>> GetByWeekIdAsync(int weekId);
    Task<IEnumerable<Match>> GetBySeasonIdAsync(int seasonId);
    Task<IEnumerable<Match>> GetLiveMatchesAsync();
}
