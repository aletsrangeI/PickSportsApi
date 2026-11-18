using Common;
using DTO.Notifications;

namespace Interface.UseCases;

/// <summary>SPEC-030: preferencias y bandeja del usuario autenticado. Todo se filtra por userId del token (IDOR).</summary>
public interface INotificationPreferencesApplication
{
    Task<Response<NotificationPreferencesDto>> GetPreferencesAsync(int userId, CancellationToken ct = default);
    Task<Response<NotificationPreferencesDto>> UpdatePreferencesAsync(int userId, UpdateNotificationPreferencesRequestDto request, CancellationToken ct = default);
    Task<Response<NotificationPreferencesDto>> SetQuinielaLevelAsync(int userId, int quinielaId, SetQuinielaNotificationLevelRequestDto request, CancellationToken ct = default);
    Task<Response<NotificationInboxDto>> GetInboxAsync(int userId, int take, DateTime? beforeUtc, CancellationToken ct = default);
    Task<Response<bool>> MarkAllReadAsync(int userId, CancellationToken ct = default);
    Task<Response<bool>> MarkReadAsync(int userId, int itemId, CancellationToken ct = default);
}
