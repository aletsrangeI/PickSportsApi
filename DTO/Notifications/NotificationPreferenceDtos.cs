namespace DTO.Notifications;

public record QuinielaNotificationSettingDto(int QuinielaId, string QuinielaName, string Level);

public record NotificationPreferencesDto(
    string Preset,
    string ModeDeadline,
    string ModeWeekOpen,
    string ModeStandings,
    string ModeRoundup,
    string ModeResult,
    string ModeSocial,
    bool QuietHoursEnabled,
    int QuietStartMinute,
    int QuietEndMinute,
    int DailyCap,
    int DigestHourMinute,
    IReadOnlyList<QuinielaNotificationSettingDto> Quinielas,
    // SPEC-030: true solo si Notifications:Policy:Mode es On. Solo de salida (no se acepta en la peticion).
    bool PolicyActive = false);

public record UpdateNotificationPreferencesRequestDto(
    string Preset,
    string? ModeDeadline,
    string? ModeWeekOpen,
    string? ModeStandings,
    string? ModeRoundup,
    string? ModeResult,
    string? ModeSocial,
    bool QuietHoursEnabled,
    int QuietStartMinute,
    int QuietEndMinute,
    int DailyCap,
    int DigestHourMinute);

public record SetQuinielaNotificationLevelRequestDto(string Level);

public record NotificationInboxItemDto(
    int Id,
    string Category,
    string Title,
    string Message,
    string? Url,
    int? QuinielaId,
    DateTime CreatedUtc,
    bool IsRead,
    string PushState);

public record NotificationInboxDto(
    IReadOnlyList<NotificationInboxItemDto> Items,
    int UnreadCount,
    DateTime? NextBeforeUtc);
