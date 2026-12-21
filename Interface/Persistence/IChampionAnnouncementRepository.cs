using Domain.Entities;

namespace Interface.Persistence;

public interface IChampionAnnouncementRepository : IGenericRepository<ChampionAnnouncement>
{
    Task<ChampionAnnouncement?> GetAsync(int quinielaId, int seasonId, string kind);
}
