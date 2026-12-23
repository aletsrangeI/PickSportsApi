using System.Reflection;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Persistence.Interceptors;

namespace Persistence.Context;

public class ApplicationDbContext : DbContext
{
    public readonly AuditableEntitySaveChangesInterceptor _auditableEntitySaveChangesInterceptor;

    static ApplicationDbContext()
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
    }

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options,
        AuditableEntitySaveChangesInterceptor auditableEntitySaveChangesInterceptor) : base(options)
    {
        _auditableEntitySaveChangesInterceptor = auditableEntitySaveChangesInterceptor;
    }

    // Core Domain DbSets
    public DbSet<Sport> Sports { get; set; }
    public DbSet<League> Leagues { get; set; }
    public DbSet<Team> Teams { get; set; }
    public DbSet<Season> Seasons { get; set; }
    public DbSet<Week> Weeks { get; set; }
    public DbSet<Match> Matches { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<Quiniela> Quinielas { get; set; }
    public DbSet<QuinielaMember> QuinielaMembers { get; set; }
    public DbSet<Pick> Picks { get; set; }
    public DbSet<WeeklyAward> WeeklyAwards { get; set; }
    public DbSet<WeeklyBulletin> WeeklyBulletins { get; set; }
    public DbSet<SeasonWrappedSnapshot> SeasonWrappedSnapshots { get; set; }
    public DbSet<UserAchievement> UserAchievements { get; set; }
    public DbSet<DuelFixture> DuelFixtures { get; set; }
    public DbSet<QuinielaDuelSeason> QuinielaDuelSeasons { get; set; }
    public DbSet<ChampionAnnouncement> ChampionAnnouncements { get; set; }
    public DbSet<QuinielaChampionCup> QuinielaChampionCups { get; set; }
    public DbSet<QuinielaChallenge> QuinielaChallenges { get; set; }
    public DbSet<QuinielaChallengeParticipant> QuinielaChallengeParticipants { get; set; }
    public DbSet<PickAuditLog> PickAuditLogs { get; set; }
    public DbSet<PushSubscription> PushSubscriptions { get; set; }
    public DbSet<UserSession> UserSessions { get; set; }
    public DbSet<PushNotificationLog> PushNotificationLogs { get; set; }
    public DbSet<EspnHealthLog> EspnHealthLogs { get; set; }
    public DbSet<LiguillaNode> LiguillaNodes { get; set; }
    public DbSet<LiguillaBracket> LiguillaBrackets { get; set; }
    public DbSet<LiguillaBracketPick> LiguillaBracketPicks { get; set; }
    public DbSet<CompetitionStage> CompetitionStages { get; set; }
    public DbSet<ProviderSyncState> ProviderSyncStates { get; set; }

    // SPEC-030: politica de notificaciones
    public DbSet<NotificationPreference> NotificationPreferences { get; set; }
    public DbSet<QuinielaNotificationSetting> QuinielaNotificationSettings { get; set; }
    public DbSet<NotificationInboxItem> NotificationInboxItems { get; set; }

    // Custom Events DbSets
    public DbSet<EventGroup> EventGroups { get; set; }
    public DbSet<EventRound> EventRounds { get; set; }
    public DbSet<EventQuestion> EventQuestions { get; set; }
    public DbSet<EventOption> EventOptions { get; set; }
    public DbSet<EventPick> EventPicks { get; set; }

    // Dynamic Form Catalog DbSets
    public DbSet<Catalogo> Catalogos { get; set; }
    public DbSet<ContenidoCatalogo> ContenidoCatalogos { get; set; }
    public DbSet<FormField> FormFields { get; set; }

    // System Settings & Versioning
    public DbSet<SystemConfig> SystemConfigs { get; set; }
    public DbSet<UserAvatarFile> UserAvatarFiles { get; set; }

    // SPEC-032: cartas coleccionables
    public DbSet<CardPack> CardPacks { get; set; }
    public DbSet<MemberCard> MemberCards { get; set; }
    public DbSet<CardUse> CardUses { get; set; }
    public DbSet<CardImage> CardImages { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        base.OnModelCreating(modelBuilder);
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // El registro de datos sensibles se decide en AddPersistenceServices (Logging:EnableSensitiveDataLogging).
        optionsBuilder.AddInterceptors(_auditableEntitySaveChangesInterceptor);
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return await base.SaveChangesAsync(cancellationToken);
    }
}