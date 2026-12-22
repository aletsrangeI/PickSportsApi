using Domain.Common;
using Domain.Entities;
using Interface.Persistence;
using Microsoft.EntityFrameworkCore;
using Persistence.Context;

namespace Persistence.Repositories;

public class NotificationInboxRepository : GenericRepository<NotificationInboxItem>, INotificationInboxRepository
{
    public NotificationInboxRepository(ApplicationDbContext context) : base(context) { }

    /// <summary>
    /// Inserta y guarda. Si el guardado falla, la entidad se desvincula del rastreador antes de relanzar: de lo
    /// contrario el siguiente Save() del mismo contexto reintentaria la fila invalida y fallaria tambien.
    /// </summary>
    public override async Task<bool> InsertAsync(NotificationInboxItem entity)
    {
        try
        {
            return await base.InsertAsync(entity);
        }
        catch (DbUpdateException)
        {
            _context.Entry(entity).State = EntityState.Detached;
            throw;
        }
    }

    public async Task<IReadOnlyList<NotificationInboxItem>> GetByUserAsync(int userId, int take, DateTime? beforeUtc, CancellationToken ct = default)
    {
        var query = _dbSet.AsNoTracking()
            .Where(i => i.UserId == userId && i.Active);

        if (beforeUtc.HasValue)
        {
            query = query.Where(i => i.CreatedUtc < beforeUtc.Value);
        }

        // Desempate por Id: paginacion determinista ante items con la misma hora.
        return await query
            .OrderByDescending(i => i.CreatedUtc)
            .ThenByDescending(i => i.Id)
            .Take(take)
            .ToListAsync(ct);
    }

    public async Task<int> CountUnreadAsync(int userId, CancellationToken ct = default)
    {
        return await _dbSet
            .CountAsync(i => i.UserId == userId && i.Active && i.ReadUtc == null, ct);
    }

    public async Task<int> MarkAllReadAsync(int userId, DateTime nowUtc, CancellationToken ct = default)
    {
        // Solo toca los no leidos del usuario (aislamiento por UserId); guarda el resto del cambio al Save del UoW.
        var unread = await _dbSet
            .Where(i => i.UserId == userId && i.Active && i.ReadUtc == null)
            .ToListAsync(ct);

        foreach (var item in unread)
        {
            item.ReadUtc = nowUtc;
        }

        await _context.SaveChangesAsync(ct);
        return unread.Count;
    }

    public async Task<bool> MarkReadAsync(int userId, int itemId, DateTime nowUtc, CancellationToken ct = default)
    {
        // IDOR: filtra por UserId; un id ajeno es igual a un id inexistente.
        var item = await _dbSet
            .FirstOrDefaultAsync(i => i.Id == itemId && i.UserId == userId && i.Active, ct);

        if (item is null) return false;
        if (item.ReadUtc != null) return true;

        item.ReadUtc = nowUtc;
        await _context.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Rastreadas a proposito: quien las lee (FlushDigests) muta PushState/PushedUtc y guarda; devolverlas
    /// desconectadas obligaria a re-leer por id antes de UpdateAsync (UpdateAsync copia la fila completa).
    /// </summary>
    public async Task<IReadOnlyList<NotificationInboxItem>> GetPendingDigestAsync(int userId, CancellationToken ct = default)
    {
        return await _dbSet
            .Where(i => i.UserId == userId && i.Active && i.PushState == NotificationPushStates.PendingDigest)
            .OrderBy(i => i.CreatedUtc)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<int>> GetUserIdsWithPendingDigestAsync(CancellationToken ct = default)
    {
        return await _dbSet
            .Where(i => i.Active && i.PushState == NotificationPushStates.PendingDigest)
            .Select(i => i.UserId)
            .Distinct()
            .ToListAsync(ct);
    }

    public async Task<int> CountPushedTodayAsync(int userId, string dateLocal, CancellationToken ct = default)
    {
        // Tope diario (spec 3.6): cuentan los pushes no críticos de esa fecha local. Las filas SENT
        // cuentan una a una, pero UN push de resumen cuenta como 1 aunque marque N filas DIGEST_SENT:
        // todas las filas del mismo resumen comparten el instante PushedUtc, asi que se agrupan por
        // ese instante en vez de contarse por fila (sin cambios de esquema).
        // Una fila SENT solo es un push real si su razon es ALLOWED o CRITICAL: en Shadow se guarda SENT
        // aunque la politica la habria diferido, y esas filas no deben inflar el tope.
        var sentToday = await _dbSet
            .CountAsync(i =>
                i.UserId == userId &&
                i.Active &&
                i.DateLocal == dateLocal &&
                i.Category != NotificationCategories.Deadline &&
                i.PushState == NotificationPushStates.Sent &&
                (i.DecisionReason == NotificationDecisionReasons.Allowed ||
                 i.DecisionReason == NotificationDecisionReasons.Critical), ct);

        var digestPushesToday = await _dbSet
            .Where(i =>
                i.UserId == userId &&
                i.Active &&
                i.DateLocal == dateLocal &&
                i.Category != NotificationCategories.Deadline &&
                i.PushState == NotificationPushStates.DigestSent)
            .Select(i => i.PushedUtc)
            .Distinct()
            .CountAsync(ct);

        return sentToday + digestPushesToday;
    }

    public async Task<DateTime?> GetLastPushedUtcAsync(int userId, string category, CancellationToken ct = default)
    {
        // Max de una secuencia vacia (sin pushes) es null; no lanza.
        // Igual que CountPushedTodayAsync: un SENT solo cuenta si su razon es ALLOWED o CRITICAL.
        return await _dbSet.AsNoTracking()
            .Where(i => i.UserId == userId &&
                i.Active &&
                i.Category == category &&
                ((i.PushState == NotificationPushStates.Sent &&
                  (i.DecisionReason == NotificationDecisionReasons.Allowed ||
                   i.DecisionReason == NotificationDecisionReasons.Critical)) ||
                 i.PushState == NotificationPushStates.DigestSent))
            .MaxAsync(i => (DateTime?)i.PushedUtc, ct);
    }

    public async Task<bool> ExistsGroupAsync(int userId, string groupKey, CancellationToken ct = default)
    {
        return await _dbSet.AsNoTracking()
            .AnyAsync(i => i.UserId == userId && i.Active && i.GroupKey == groupKey, ct);
    }

    public async Task<int> DeleteOlderThanAsync(DateTime beforeUtc, CancellationToken ct = default)
    {
        // Retencion: purga fisica. Sin filtro Active a proposito: lo ya desactivado tambien debe desaparecer
        // (de lo contrario la bandeja "invisible" crece para siempre); PENDING_DIGEST siempre se conserva.
        var stale = await _dbSet
            .Where(i => i.CreatedUtc < beforeUtc && i.PushState != NotificationPushStates.PendingDigest)
            .ToListAsync(ct);

        _dbSet.RemoveRange(stale);
        await _context.SaveChangesAsync(ct);
        return stale.Count;
    }
}
