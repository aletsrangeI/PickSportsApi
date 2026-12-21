using Domain.Entities;

namespace Interface.Persistence;

// CONTRACT_MISMATCH: el plan §2 solo nombra IChampionAnnouncementRepository, pero la tabla
// QuinielaChampionCups necesita su propio repositorio para persistir la copa y el castigo.
public interface IQuinielaChampionCupRepository : IGenericRepository<QuinielaChampionCup>
{
    Task<QuinielaChampionCup?> GetAsync(int quinielaId, int seasonId);
}
