using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class QuinielaChampionCupRepository : GenericRepository<QuinielaChampionCup>, IQuinielaChampionCupRepository
{
    public QuinielaChampionCupRepository(ApplicationDbContext context) : base(context) { }

    public async Task<QuinielaChampionCup?> GetAsync(int quinielaId, int seasonId)
    {
        return await _dbSet.FirstOrDefaultAsync(c =>
            c.QuinielaId == quinielaId && c.SeasonId == seasonId && c.Active);
    }

    public override async Task<bool> InsertAsync(QuinielaChampionCup cup)
    {
        // BaseAuditableEntity.Active vale false por defecto y las lecturas filtran Active.
        cup.Active = true;
        return await base.InsertAsync(cup);
    }
}
