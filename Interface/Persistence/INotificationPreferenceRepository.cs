using Domain.Entities;

namespace Interface.Persistence;

public interface INotificationPreferenceRepository : IGenericRepository<NotificationPreference>
{
    Task<NotificationPreference?> GetByUserIdAsync(int userId, CancellationToken ct = default);
    Task<IReadOnlyList<NotificationPreference>> GetByUserIdsAsync(IEnumerable<int> userIds, CancellationToken ct = default);
}
