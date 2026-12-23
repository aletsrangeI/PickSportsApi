namespace Interface.Persistence;

public interface IUnitOfWork : IDisposable
{
    IUserRepository Users { get; }
    ISportRepository Sports { get; }
    ILeagueRepository Leagues { get; }
    ITeamRepository Teams { get; }
    ISeasonRepository Seasons { get; }
    IWeekRepository Weeks { get; }
    IMatchRepository Matches { get; }
    IQuinielaRepository Quinielas { get; }
    IQuinielaMemberRepository QuinielaMembers { get; }
    IPickRepository Picks { get; }
    IWeeklyAwardRepository WeeklyAwards { get; }
    IWeeklyBulletinRepository WeeklyBulletins { get; }
    IChallengeRepository Challenges { get; }
    IPickAuditLogRepository PickAuditLogs { get; }
    IPushSubscriptionRepository PushSubscriptions { get; }
    IUserSessionRepository UserSessions { get; }
    IPushNotificationLogRepository PushNotificationLogs { get; }
    IEspnHealthLogRepository EspnHealthLogs { get; }
    ILiguillaRepository Liguilla { get; }
    ISeasonWrappedSnapshotRepository SeasonWrappedSnapshots { get; }
    IAchievementRepository Achievements { get; }
    IDuelRepository Duels { get; }
    IChampionAnnouncementRepository ChampionAnnouncements { get; }
    IQuinielaChampionCupRepository ChampionCups { get; }
    ICompetitionStageRepository Stages { get; }
    IProviderSyncStateRepository ProviderSyncStates { get; }

    // SPEC-030: politica de notificaciones
    INotificationPreferenceRepository NotificationPreferences { get; }
    IQuinielaNotificationSettingRepository QuinielaNotificationSettings { get; }
    INotificationInboxRepository NotificationInbox { get; }

    // Dynamic Form Repositories
    ICatalogoRepository Catalogos { get; }
    IContenidoCatalogoRepository ContenidoCatalogos { get; }
    IFormFieldRepository FormFields { get; }
    IUserAvatarFileRepository UserAvatarFiles { get; }

    // SPEC-032: cartas coleccionables
    ICardRepository Cards { get; }
    ICardUseRepository CardUses { get; }

    // Custom Events
    ICustomEventRepository CustomEvents { get; }

    Task<int> Save(CancellationToken cancellationToken = default);
    Task BeginTransactionAsync(CancellationToken cancellationToken = default);
    Task CommitTransactionAsync(CancellationToken cancellationToken = default);
    Task RollbackTransactionAsync(CancellationToken cancellationToken = default);
}