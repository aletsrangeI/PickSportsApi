namespace Domain.Common;

/// <summary>SPEC-030: categorias de notificacion (criticidad y modo se resuelven en la politica).</summary>
public static class NotificationCategories
{
    public const string Deadline = "DEADLINE";
    public const string WeekOpen = "WEEK_OPEN";
    public const string Standings = "STANDINGS";
    public const string Roundup = "ROUNDUP";
    public const string Result = "RESULT";
    public const string Social = "SOCIAL";

    public static readonly string[] All = { Deadline, WeekOpen, Standings, Roundup, Result, Social };
}

/// <summary>Modo de entrega por categoria.</summary>
public static class NotificationModes
{
    public const string Immediate = "IMMEDIATE";
    public const string Digest = "DIGEST";
    public const string InboxOnly = "INBOX_ONLY";

    public static readonly string[] All = { Immediate, Digest, InboxOnly };
}

public static class NotificationPresets
{
    public const string All = "ALL";
    public const string Balanced = "BALANCED";
    public const string Essential = "ESSENTIAL";
    public const string Silent = "SILENT";
    public const string Custom = "CUSTOM";

    public static readonly string[] AllValues = { All, Balanced, Essential, Silent, Custom };
}

public static class QuinielaNotificationLevels
{
    public const string All = "ALL";
    public const string Essential = "ESSENTIAL";
    public const string Muted = "MUTED";

    public static readonly string[] AllValues = { All, Essential, Muted };
}

/// <summary>Valores de NotificationInboxItem.PushState.</summary>
public static class NotificationPushStates
{
    public const string Sent = "SENT";
    public const string PendingDigest = "PENDING_DIGEST";
    public const string InboxOnly = "INBOX_ONLY";
    public const string DigestSent = "DIGEST_SENT";
}

/// <summary>Resultado del motor de politica.</summary>
public static class NotificationDecisions
{
    public const string SendNow = "SEND_NOW";
    public const string DeferToDigest = "DEFER_TO_DIGEST";
    public const string InboxOnly = "INBOX_ONLY";
}

public static class NotificationDecisionReasons
{
    public const string UserSilent = "USER_SILENT";
    public const string NoSubscription = "NO_SUBSCRIPTION";
    public const string QuinielaMuted = "QUINIELA_MUTED";
    public const string QuinielaEssentialOnly = "QUINIELA_ESSENTIAL_ONLY";
    public const string CategoryInboxOnly = "CATEGORY_INBOX_ONLY";
    public const string Critical = "CRITICAL";
    public const string CategoryDigest = "CATEGORY_DIGEST";
    public const string QuietHours = "QUIET_HOURS";
    public const string DailyCap = "DAILY_CAP";
    public const string Burst = "BURST";
    public const string Allowed = "ALLOWED";
}
