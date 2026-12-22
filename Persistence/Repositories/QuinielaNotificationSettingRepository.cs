using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class QuinielaNotificationSettingRepository : GenericRepository<QuinielaNotificationSetting>, IQuinielaNotificationSettingRepository
{
    public QuinielaNotificationSettingRepository(ApplicationDbContext context) : base(context) { }

    /// <summary>
    /// Rastreada a proposito: quien la lee (PUT de nivel por quiniela) muta y guarda; devolverla desconectada obligaria
    /// a re-leer por id antes de UpdateAsync (UpdateAsync copia la fila completa).
    /// </summary>
    public async Task<IReadOnlyList<QuinielaNotificationSetting>> GetByUserIdAsync(int userId, CancellationToken ct = default)
    {
        return await _dbSet
            .Where(s => s.UserId == userId && s.Active)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<QuinielaNotificationSetting>> GetByUserIdsAsync(IEnumerable<int> userIds, CancellationToken ct = default)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return Array.Empty<QuinielaNotificationSetting>();

        return await _dbSet.AsNoTracking()
            .Where(s => s.Active && ids.Contains(s.UserId))
            .ToListAsync(ct);
    }
}
