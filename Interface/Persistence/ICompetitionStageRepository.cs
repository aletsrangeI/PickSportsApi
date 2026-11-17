using Domain.Entities;

namespace Interface.Persistence;

/// <summary>
/// Repositorio para gestionar etapas de competición (<see cref="CompetitionStage"/>).
/// </summary>
public interface ICompetitionStageRepository : IGenericRepository<CompetitionStage>
{
    /// <summary>Obtiene todas las etapas de una temporada ordenadas.</summary>
    Task<IReadOnlyList<CompetitionStage>> GetBySeasonAsync(int seasonId);
}
