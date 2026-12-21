using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class ChampionAnnouncementRepository : GenericRepository<ChampionAnnouncement>, IChampionAnnouncementRepository
{
    public ChampionAnnouncementRepository(ApplicationDbContext context) : base(context) { }

    public async Task<ChampionAnnouncement?> GetAsync(int quinielaId, int seasonId, string kind)
    {
        return await _dbSet.FirstOrDefaultAsync(a =>
            a.QuinielaId == quinielaId && a.SeasonId == seasonId && a.Kind == kind && a.Active);
    }

    public override async Task<bool> InsertAsync(ChampionAnnouncement announcement)
    {
        // BaseAuditableEntity.Active vale false por defecto y las lecturas filtran Active.
        announcement.Active = true;
        return await base.InsertAsync(announcement);
    }
}
