using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class CompetitionStageRepository : GenericRepository<CompetitionStage>, ICompetitionStageRepository
{
    public CompetitionStageRepository(ApplicationDbContext context) : base(context) { }

    public async Task<IReadOnlyList<CompetitionStage>> GetBySeasonAsync(int seasonId)
    {
        return await _dbSet.AsNoTracking()
            .Where(s => s.SeasonId == seasonId && s.Active)
            .OrderBy(s => s.Order)
            .ToListAsync();
    }
}
