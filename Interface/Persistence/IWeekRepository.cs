using Domain.Entities;

namespace Interface.Persistence;

public interface IWeekRepository : IGenericRepository<Week>
{
    Task<Week?> GetBySeasonAndNumberAsync(int seasonId, int weekNumber);
    Task<IEnumerable<Week>> GetBySeasonIdAsync(int seasonId);
    /// <summary>Obtiene las jornadas de una temporada ordenadas.</summary>
    Task<IReadOnlyList<Week>> GetBySeasonAsync(int seasonId);
    Task<Week?> GetCurrentWeekAsync(int seasonId);
}
