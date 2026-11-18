namespace Interface.UseCases;

/// <summary>SPEC-030: contenido de una notificacion. GroupKey consolida y colapsa (tag del push).</summary>
public record NotificationContent(string Category, string GroupKey, string Title, string Message, string? Url, object? Data);

/// <summary>Notificacion personal (a un usuario, en el contexto de una quiniela).</summary>
public record NotificationRequest(int UserId, int QuinielaId, NotificationContent Content);

/// <summary>
/// Notificacion de nivel jornada para varias quinielas: un push por usuario. Si ConsolidateNames,
/// el token "{quinielas}" del Message se reemplaza por "A", "A y B" o "A, B y N mas".
/// </summary>
public record NotificationBroadcast(IReadOnlyList<int> QuinielaIds, NotificationContent Content, bool ConsolidateNames = true);

public record DispatchSummary(int UsersTargeted, int SentNow, int Deferred, int InboxOnly, int PushesDelivered);

public interface INotificationDispatcher
{
    Task<DispatchSummary> DispatchToUserAsync(NotificationRequest request, CancellationToken ct = default);
    Task<DispatchSummary> DispatchBroadcastAsync(NotificationBroadcast broadcast, CancellationToken ct = default);
    /// <summary>Envia los resumenes que corresponden. Devuelve cuantos usuarios recibieron resumen.</summary>
    Task<int> FlushDigestsAsync(DateTime nowUtc, CancellationToken ct = default);
}
