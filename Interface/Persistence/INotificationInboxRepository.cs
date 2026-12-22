using Domain.Entities;

namespace Interface.Persistence;

public interface INotificationInboxRepository : IGenericRepository<NotificationInboxItem>
{
    /// <summary>Items del usuario, mas recientes primero; beforeUtc pagina (CreatedUtc &lt; beforeUtc).</summary>
    Task<IReadOnlyList<NotificationInboxItem>> GetByUserAsync(int userId, int take, DateTime? beforeUtc, CancellationToken ct = default);
    Task<int> CountUnreadAsync(int userId, CancellationToken ct = default);
    Task<int> MarkAllReadAsync(int userId, DateTime nowUtc, CancellationToken ct = default);
    /// <summary>False si el item no existe o no pertenece al usuario.</summary>
    Task<bool> MarkReadAsync(int userId, int itemId, DateTime nowUtc, CancellationToken ct = default);
    Task<IReadOnlyList<NotificationInboxItem>> GetPendingDigestAsync(int userId, CancellationToken ct = default);
    Task<IReadOnlyList<int>> GetUserIdsWithPendingDigestAsync(CancellationToken ct = default);
    /// <summary>Items con PushState SENT o DIGEST_SENT de categoria distinta de DEADLINE en esa fecha local.</summary>
    Task<int> CountPushedTodayAsync(int userId, string dateLocal, CancellationToken ct = default);
    Task<DateTime?> GetLastPushedUtcAsync(int userId, string category, CancellationToken ct = default);
    Task<bool> ExistsGroupAsync(int userId, string groupKey, CancellationToken ct = default);
    /// <summary>Retencion: borra items con CreatedUtc anterior al limite (excepto PENDING_DIGEST). Devuelve cuantos.</summary>
    Task<int> DeleteOlderThanAsync(DateTime beforeUtc, CancellationToken ct = default);
}
