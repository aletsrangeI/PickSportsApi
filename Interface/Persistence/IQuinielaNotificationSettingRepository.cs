using Domain.Entities;

namespace Interface.Persistence;

public interface IQuinielaNotificationSettingRepository : IGenericRepository<QuinielaNotificationSetting>
{
    Task<IReadOnlyList<QuinielaNotificationSetting>> GetByUserIdAsync(int userId, CancellationToken ct = default);
    Task<IReadOnlyList<QuinielaNotificationSetting>> GetByUserIdsAsync(IEnumerable<int> userIds, CancellationToken ct = default);
}
