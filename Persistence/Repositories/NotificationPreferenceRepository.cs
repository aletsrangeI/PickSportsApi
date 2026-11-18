using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class NotificationPreferenceRepository : GenericRepository<NotificationPreference>, INotificationPreferenceRepository
{
    public NotificationPreferenceRepository(ApplicationDbContext context) : base(context) { }

    /// <summary>
    /// Rastreada a proposito: quien la lee (PUT de preferencias) muta y guarda; devolverla desconectada obligaria
    /// a re-leer por id antes de UpdateAsync (UpdateAsync copia la fila completa).
    /// </summary>
    public async Task<NotificationPreference?> GetByUserIdAsync(int userId, CancellationToken ct = default)
    {
        return await _dbSet
            .FirstOrDefaultAsync(p => p.UserId == userId && p.Active, ct);
    }

    public async Task<IReadOnlyList<NotificationPreference>> GetByUserIdsAsync(IEnumerable<int> userIds, CancellationToken ct = default)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return Array.Empty<NotificationPreference>();

        return await _dbSet.AsNoTracking()
            .Where(p => p.Active && ids.Contains(p.UserId))
            .ToListAsync(ct);
    }
}
