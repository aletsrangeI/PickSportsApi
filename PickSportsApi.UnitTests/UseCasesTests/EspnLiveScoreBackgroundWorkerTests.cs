using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Bulletin;
using DTO.Notifications;
using DTO.Scoring;
using Interface.Persistence;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UseCases.Liguilla;
using UseCases.Liguilla.Strategies;
using UseCases.Notifications;
using WebApi.BackgroundServices;
using Xunit;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

public class EspnLiveScoreBackgroundWorkerTests
{
    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IEspnSyncService> _mockEspnSync = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();
    private readonly Mock<IScoringApplication> _mockScoringApp = new();
    private readonly Mock<IAppLogger<EspnLiveScoreBackgroundWorker>> _mockLogger = new();
    private readonly Mock<IServiceScopeFactory> _mockScopeFactory = new();

    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();
    private readonly Mock<IQuinielaMemberRepository> _mockMembers = new();
    private readonly Mock<IPickRepository> _mockPicks = new();
    private readonly Mock<ILeagueRepository> _mockLeagues = new();
    private readonly Mock<IPushNotificationLogRepository> _mockPushNotificationLogs = new();

    public EspnLiveScoreBackgroundWorkerTests()
    {
        _mockUow.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUow.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUow.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
        _mockUow.Setup(u => u.QuinielaMembers).Returns(_mockMembers.Object);
        _mockUow.Setup(u => u.Picks).Returns(_mockPicks.Object);
        _mockUow.Setup(u => u.Leagues).Returns(_mockLeagues.Object);
        _mockUow.Setup(u => u.PushNotificationLogs).Returns(_mockPushNotificationLogs.Object);

        // SPEC-030: los envíos pasan por el dispatcher; por defecto devuelve un resumen con 1 entrega.
        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        _mockDispatcher
            .Setup(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
    }

    [Fact]
    public async Task ProcessAutomationCycle_WhenFirstGameStarted_ShouldLockWeekAndAutofill()
    {
        // Arrange
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week
        {
            Id = 100,
            SeasonId = 1,
            WeekNumber = 5,
            Status = "PUBLISHED",
            FirstGameUtc = DateTime.UtcNow.AddMinutes(-5),
            Active = true
        };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, Active = true, Name = "Quiniela Amigos" };
        var match = new DbMatch
        {
            Id = 1001,
            WeekId = 100,
            StatusState = "in",
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" },
            Active = true
        };
        var member = new QuinielaMember { Id = 200, QuinielaId = 50, UserId = 99, Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockMembers.Setup(m => m.GetMembersAsync(50)).ReturnsAsync(new List<QuinielaMember> { member });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(50, 100)).ReturnsAsync(new List<Pick>()); // Sin picks -> autofill

        // Act
        var hasActive = await worker.ProcessAutomationCycleAsync(
            _mockUow.Object,
            _mockEspnSync.Object,
            _mockDispatcher.Object,
            _mockScoringApp.Object,
            default);

        // Assert
        Assert.Equal("LOCKED", week.Status);
        Assert.NotNull(week.LockedAt);
        _mockPicks.Verify(p => p.InsertAsync(It.Is<Pick>(pick =>
            pick.QuinielaId == 50 &&
            pick.MemberId == 200 &&
            pick.MatchId == 1001 &&
            pick.IsAutoFilled)), Times.Once);

        // SPEC-030: el bloqueo de jornada es un broadcast de categoría Deadline con GroupKey por jornada.
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 50 }) &&
                b.Content.Category == NotificationCategories.Deadline &&
                b.Content.GroupKey == "DEADLINE_LOCKED:w100:q50" &&
                b.Content.Title.Contains("bloqueada")),
            default), Times.Once);

        Assert.True(hasActive);
    }

    [Fact]
    public async Task ProcessAutomationCycle_WhenMatchFinished_ShouldSendHitAndMissNotifications()
    {
        // Arrange
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, Active = true };

        var preMatch = new DbMatch
        {
            Id = 1001,
            WeekId = 100,
            StatusState = "in",
            HomeScore = 1,
            AwayScore = 1,
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" },
            Active = true
        };

        var postMatch = new DbMatch
        {
            Id = 1001,
            WeekId = 100,
            StatusState = "post",
            HomeScore = 2,
            AwayScore = 1,
            WinnerAbbr = "AME",
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" },
            DateUtc = DateTime.UtcNow,
            Active = true
        };

        var ongoingMatch = new DbMatch
        {
            Id = 1002,
            WeekId = 100,
            StatusState = "in",
            HomeTeam = new Team { Abbreviation = "CRU" },
            AwayTeam = new Team { Abbreviation = "PUM" },
            DateUtc = DateTime.UtcNow,
            Active = true
        };

        var member1 = new QuinielaMember { Id = 201, QuinielaId = 50, UserId = 11, Active = true };
        var member2 = new QuinielaMember { Id = 202, QuinielaId = 50, UserId = 22, Active = true };

        var hitPick = new Pick { Id = 1, MemberId = 201, MatchId = 1001, PickAbbr = "AME" };
        var missPick = new Pick { Id = 2, MemberId = 202, MatchId = 1001, PickAbbr = "CHI" };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });

        // Antes del sync: "in"
        // Después del sync: "post" (y match2 sigue en "in")
        var matchCallCount = 0;
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100))
            .ReturnsAsync(() =>
            {
                matchCallCount++;
                return matchCallCount == 1 
                    ? new List<DbMatch> { preMatch, ongoingMatch } 
                    : new List<DbMatch> { postMatch, ongoingMatch };
            });

        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockMembers.Setup(m => m.GetMembersAsync(50)).ReturnsAsync(new List<QuinielaMember> { member1, member2 });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(50, 100)).ReturnsAsync(new List<Pick> { hitPick, missPick });
        _mockPushNotificationLogs.Setup(l => l.HasMatchFinishedBeenSentAsync(1001, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        await worker.ProcessAutomationCycleAsync(
            _mockUow.Object,
            _mockEspnSync.Object,
            _mockDispatcher.Object,
            _mockScoringApp.Object,
            default);

        // Assert - Member1 acertó -> Notificación positiva (SPEC-030: Result por usuario, nunca broadcast)
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                r.UserId == 11 &&
                r.QuinielaId == 50 &&
                r.Content.Category == NotificationCategories.Result &&
                r.Content.GroupKey == "RESULT:m1001:q50" &&
                r.Content.Title.Contains("Acertaste") &&
                r.Content.Message.Contains("AME 2 - 1 CHI")),
            default), Times.Once);

        // Assert - Member2 falló -> Notificación negativa
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                r.UserId == 22 &&
                r.QuinielaId == 50 &&
                r.Content.Category == NotificationCategories.Result &&
                r.Content.GroupKey == "RESULT:m1001:q50" &&
                r.Content.Title.Contains("Fallaste") &&
                r.Content.Message.Contains("AME 2 - 1 CHI")),
            default), Times.Once);

        // Assert - El resultado de partido jamás va como broadcast
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);

        // Assert - Registro persistente en PushNotificationLogs
        _mockPushNotificationLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "MATCH_FINISHED_1001" &&
            log.QuinielaId == 50 &&
            log.WeekId == 100)), Times.Once);
    }

    [Fact]
    public async Task ProcessAutomationCycle_WhenMatchAlreadyNotified_ShouldNotSendAgain()
    {
        // Arrange
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, Active = true };

        var postMatch = new DbMatch
        {
            Id = 1001,
            WeekId = 100,
            StatusState = "post",
            HomeScore = 2,
            AwayScore = 1,
            WinnerAbbr = "AME",
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" },
            DateUtc = DateTime.UtcNow,
            Active = true
        };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { postMatch });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Simular que el log ya existe (idempotencia)
        _mockPushNotificationLogs.Setup(l => l.HasMatchFinishedBeenSentAsync(1001, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await worker.ProcessAutomationCycleAsync(
            _mockUow.Object,
            _mockEspnSync.Object,
            _mockDispatcher.Object,
            _mockScoringApp.Object,
            default);

        // Assert - Ninguna notificación enviada
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), default), Times.Never);
    }

    [Fact]
    public async Task ProcessAutomationCycle_WhenAllMatchesFinished_ShouldScoreWeek()
    {
        // Arrange
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, OwnerId = 999, Active = true, Name = "Liga Master" };

        var match1 = new DbMatch { Id = 1, WeekId = 100, StatusState = "post", Active = true };
        var match2 = new DbMatch { Id = 2, WeekId = 100, StatusState = "post", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match1, match2 });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });

        _mockScoringApp.Setup(s => s.ScoreWeekAsync(50, 100, 999))
            .ReturnsAsync(new Response<ScoreWeekResultDto> { isSuccess = true });

        // Act
        await worker.ProcessAutomationCycleAsync(
            _mockUow.Object,
            _mockEspnSync.Object,
            _mockDispatcher.Object,
            _mockScoringApp.Object,
            default);

        // Assert
        Assert.Equal("SCORED", week.Status);
        Assert.NotNull(week.ScoredAt);
        _mockScoringApp.Verify(s => s.ScoreWeekAsync(50, 100, 999), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 50 }) &&
                b.Content.Category == NotificationCategories.Standings &&
                b.Content.GroupKey == "STANDINGS:w100:q50" &&
                b.Content.Title.Contains("finalizada")),
            default), Times.Once);
    }

    [Fact]
    public async Task ProcessAutomationCycle_WhenWeekScored_PushIncludesTop3Podium()
    {
        // Arrange
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, OwnerId = 999, Active = true, Name = "Liga Master" };
        var match = new DbMatch { Id = 1, WeekId = 100, StatusState = "post", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockScoringApp.Setup(s => s.ScoreWeekAsync(50, 100, 999))
            .ReturnsAsync(new Response<ScoreWeekResultDto> { isSuccess = true });

        var bulletinApp = new Mock<IBulletinApplication>();
        bulletinApp.Setup(b => b.GetBulletinAsync(50, 100)).ReturnsAsync(new Response<WeeklyBulletinDto>
        {
            isSuccess = true,
            Data = new WeeklyBulletinDto
            {
                Podium = new List<PodiumMemberDto>
                {
                    new() { Position = 1, Alias = "Ana", Hits = 7 },
                    new() { Position = 2, Alias = "ana2", DisplayName = "Beto", Hits = 6 },
                    new() { Position = 3, Alias = "Cris", Hits = 5 },
                    new() { Position = 4, Alias = "Dora", Hits = 4 }
                }
            }
        });

        // Act
        await worker.ProcessAutomationCycleAsync(
            _mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default, bulletinApp.Object);

        // Assert: el push de jornada finalizada sale por el dispatcher (categoria Standings) y deja registro con podio
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.Contains(50) &&
                b.Content.Category == NotificationCategories.Standings &&
                b.Content.GroupKey == "STANDINGS:w100:q50" &&
                b.Content.Title.Contains("finalizada") &&
                b.Content.Message.Contains("🥇 Ana (7)") && b.Content.Message.Contains("🥈 Beto (6)") &&
                b.Content.Message.Contains("🥉 Cris (5)") && !b.Content.Message.Contains("Dora")),
            default), Times.Once);
        _mockPushNotificationLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(x =>
            x.NotificationType == "WEEK_PODIUM" && x.WeekId == 100 && x.QuinielaId == 50 &&
            x.Title.Contains("finalizada") && x.Message.Contains("🥇 Ana (7)") && x.DeliveredCount == 1)), Times.Once);
    }

    private Mock<IBulletinApplication> ArrangePodiumSweep(DateTime scoredAtUtc, bool alreadySent)
    {
        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 17, Status = "SCORED", ScoredAt = scoredAtUtc, Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, OwnerId = 999, Active = true, Name = "Liga Master" };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockPushNotificationLogs.Setup(l => l.HasWeekPodiumBeenSentAsync(100, 50, It.IsAny<CancellationToken>())).ReturnsAsync(alreadySent);

        var bulletinApp = new Mock<IBulletinApplication>();
        bulletinApp.Setup(b => b.GetBulletinAsync(50, 100)).ReturnsAsync(new Response<WeeklyBulletinDto>
        {
            isSuccess = true,
            Data = new WeeklyBulletinDto
            {
                Podium = new List<PodiumMemberDto>
                {
                    new() { Position = 1, Alias = "Ana", Hits = 7 },
                    new() { Position = 2, Alias = "Beto", Hits = 6 },
                    new() { Position = 3, Alias = "Cris", Hits = 5 }
                }
            }
        });
        return bulletinApp;
    }

    [Fact]
    public async Task AnnounceMissingPodiums_RecentScoredWeekWithoutLog_SendsPodiumOnceAndLogsIt()
    {
        // Arrange
        var now = new DateTime(2026, 11, 24, 17, 0, 0, DateTimeKind.Utc);
        var bulletinApp = ArrangePodiumSweep(now.AddHours(-38), alreadySent: false);
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        var sent = await worker.AnnounceMissingPodiumsAsync(_mockUow.Object, _mockDispatcher.Object, bulletinApp.Object, now, default);

        // Assert
        Assert.Equal(1, sent);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.Contains(50) &&
                b.Content.Category == NotificationCategories.Standings &&
                b.Content.GroupKey == "PODIUM:w100:q50" &&
                b.Content.Title.Contains("Jornada 17") &&
                b.Content.Message.Contains("🥇 Ana (7)") && b.Content.Message.Contains("🥉 Cris (5)")),
            default), Times.Once);
        _mockPushNotificationLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(x =>
            x.NotificationType == "WEEK_PODIUM" && x.WeekId == 100 && x.QuinielaId == 50)), Times.Once);
    }

    private Mock<IScoringApplication> ArrangeFinalRegularWeekSweep(DateTime now, bool seasonAlreadySent)
    {
        // Jornada 17 de 17: la última de la fase regular
        ArrangePodiumSweep(now.AddHours(-38), alreadySent: false);
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week>
        {
            new() { Id = 100, SeasonId = 1, WeekNumber = 17, Status = "SCORED", ScoredAt = now.AddHours(-38), Active = true }
        });
        _mockPushNotificationLogs.Setup(l => l.HasSeasonPodiumBeenSentAsync(100, 50, It.IsAny<CancellationToken>())).ReturnsAsync(seasonAlreadySent);

        var scoring = new Mock<IScoringApplication>();
        scoring.Setup(s => s.GetStandingsAsync(50, 100)).ReturnsAsync(new Response<QuinielaStandingsResponseDto>
        {
            isSuccess = true,
            Data = new QuinielaStandingsResponseDto
            {
                // La tabla semanal NO debe usarse: aquí el semanal lo lidera otro miembro
                WeeklyStandings = new List<MemberStandingDto> { new() { Rank = 1, Alias = "Tanis", Hits = 4 } },
                GeneralStandings = new List<MemberStandingDto>
                {
                    new() { Rank = 1, Alias = "Oso", Hits = 66 },
                    new() { Rank = 2, Alias = "Ale", DisplayName = "Alejandra", Hits = 64 },
                    new() { Rank = 3, Alias = "Misa", Hits = 63 },
                    new() { Rank = 4, Alias = "Tanis", Hits = 62 }
                }
            }
        });
        return scoring;
    }

    [Fact]
    public async Task AnnounceMissingPodiums_LigaPandaScoreConWeeksCount17_NoEsLaFinalRegularYAnunciaPodioSemanal()
    {
        // Arrange: liga de proveedor (no ESPN) con WeeksCount 17 y jornada 17: no debe tratarse como final regular
        var now = new DateTime(2026, 11, 24, 17, 0, 0, DateTimeKind.Utc);
        var bulletinApp = ArrangePodiumSweep(now.AddHours(-38), alreadySent: false);
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17, Provider = "PANDASCORE" });
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        var sent = await worker.AnnounceMissingPodiumsAsync(_mockUow.Object, _mockDispatcher.Object, bulletinApp.Object, now, default);

        // Assert: se anuncia el podio semanal (clave PODIUM), no el top 3 general de temporada
        Assert.Equal(1, sent);
        bulletinApp.Verify(b => b.GetBulletinAsync(50, 100), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.GroupKey == "PODIUM:w100:q50"),
            default), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.GroupKey.StartsWith("SEASON_PODIUM")),
            default), Times.Never);
    }

    [Fact]
    public async Task AnnounceMissingPodiums_FinalRegularWeek_AnnouncesGeneralTop3NotWeeklyPodium()
    {
        // Arrange
        var now = new DateTime(2026, 11, 24, 17, 0, 0, DateTimeKind.Utc);
        var scoring = ArrangeFinalRegularWeekSweep(now, seasonAlreadySent: false);
        var bulletinApp = new Mock<IBulletinApplication>(); // el podio semanal no debe consultarse
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        var sent = await worker.AnnounceMissingPodiumsAsync(_mockUow.Object, _mockDispatcher.Object, bulletinApp.Object, now, default, scoring.Object);

        // Assert
        Assert.Equal(1, sent);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.Contains(50) &&
                b.Content.Category == NotificationCategories.Standings &&
                b.Content.GroupKey == "SEASON_PODIUM:w100:q50" &&
                b.Content.Title.Contains("campeones") &&
                b.Content.Message.Contains("🥇 Oso (66 aciertos)") && b.Content.Message.Contains("🥈 Alejandra (64 aciertos)") &&
                b.Content.Message.Contains("🥉 Misa (63 aciertos)") && !b.Content.Message.Contains("Tanis")),
            default), Times.Once);
        _mockPushNotificationLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(x =>
            x.NotificationType == "SEASON_PODIUM" && x.WeekId == 100 && x.QuinielaId == 50)), Times.Once);
        bulletinApp.Verify(b => b.GetBulletinAsync(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task AnnounceMissingPodiums_FinalRegularWeek_WhenSeasonPodiumAlreadySent_DoesNotRepeat()
    {
        // Arrange
        var now = new DateTime(2026, 11, 24, 17, 0, 0, DateTimeKind.Utc);
        var scoring = ArrangeFinalRegularWeekSweep(now, seasonAlreadySent: true);
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        var sent = await worker.AnnounceMissingPodiumsAsync(_mockUow.Object, _mockDispatcher.Object, new Mock<IBulletinApplication>().Object, now, default, scoring.Object);

        // Assert
        Assert.Equal(0, sent);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);
    }

    [Fact]
    public async Task AnnounceMissingPodiums_WhenAlreadySent_DoesNotSendAgain()
    {
        // Arrange
        var now = new DateTime(2026, 11, 24, 17, 0, 0, DateTimeKind.Utc);
        var bulletinApp = ArrangePodiumSweep(now.AddHours(-38), alreadySent: true);
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        var sent = await worker.AnnounceMissingPodiumsAsync(_mockUow.Object, _mockDispatcher.Object, bulletinApp.Object, now, default);

        // Assert
        Assert.Equal(0, sent);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);
    }

    [Fact]
    public async Task AnnounceMissingPodiums_WeekScoredMoreThan72HoursAgo_IsIgnored()
    {
        // Arrange
        var now = new DateTime(2026, 11, 24, 17, 0, 0, DateTimeKind.Utc);
        var bulletinApp = ArrangePodiumSweep(now.AddHours(-80), alreadySent: false);
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        var sent = await worker.AnnounceMissingPodiumsAsync(_mockUow.Object, _mockDispatcher.Object, bulletinApp.Object, now, default);

        // Assert
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task ProcessAutomationCycle_WhenAllMatchesFinished_ShouldPublishNextWeekIfDraft()
    {
        // Arrange
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var currentWeek = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var nextWeek = new Week { Id = 101, SeasonId = 1, WeekNumber = 6, Status = "DRAFT", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, OwnerId = 999, Active = true, Name = "Liga Master" };

        var match1 = new DbMatch { Id = 1, WeekId = 100, StatusState = "post", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { currentWeek, nextWeek });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match1 });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });

        _mockScoringApp.Setup(s => s.ScoreWeekAsync(50, 100, 999))
            .ReturnsAsync(new Response<ScoreWeekResultDto> { isSuccess = true });

        // Act
        await worker.ProcessAutomationCycleAsync(
            _mockUow.Object,
            _mockEspnSync.Object,
            _mockDispatcher.Object,
            _mockScoringApp.Object,
            default);

        // Assert
        Assert.Equal("SCORED", currentWeek.Status);
        Assert.Equal("PUBLISHED", nextWeek.Status);
        Assert.NotNull(nextWeek.PublishedAt);
        _mockWeeks.Verify(w => w.UpdateAsync(nextWeek), Times.AtLeastOnce);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.AtLeast(2));
        _mockEspnSync.Verify(e => e.SyncWeekAsync(101, It.IsAny<CancellationToken>()), Times.Once);
        // SPEC-030: week_published es UN broadcast WeekOpen con {quinielas} y la GroupKey del recordatorio.
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 50 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w101" &&
                b.Content.Title.Contains("disponible") &&
                b.Content.Message.Contains("{quinielas}")),
            default), Times.Once);
    }

    [Fact]
    public async Task ProcessAutomationCycle_AlCalificarLaUltimaJornadaRegular_NoPublicaLaJornadaDeLiguilla()
    {
        // Arrange: Liga MX con 17 jornadas regulares; la J18 (Liguilla) llegó del sync en DRAFT
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var lastRegularWeek = new Week { Id = 117, SeasonId = 1, WeekNumber = 17, Status = "LOCKED", Active = true };
        var liguillaWeek = new Week { Id = 118, SeasonId = 1, WeekNumber = 18, Status = "DRAFT", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, OwnerId = 999, Active = true, Name = "Liga Master" };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { lastRegularWeek, liguillaWeek });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(117)).ReturnsAsync(new List<DbMatch> { new() { Id = 1, WeekId = 117, StatusState = "post", Active = true } });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockScoringApp.Setup(s => s.ScoreWeekAsync(50, 117, 999))
            .ReturnsAsync(new Response<ScoreWeekResultDto> { isSuccess = true });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert: la J17 se califica, la J18 queda en DRAFT sin sync ni push de "disponible"
        Assert.Equal("SCORED", lastRegularWeek.Status);
        _mockScoringApp.Verify(s => s.ScoreWeekAsync(50, 117, 999), Times.Once);
        Assert.Equal("DRAFT", liguillaWeek.Status);
        Assert.Null(liguillaWeek.PublishedAt);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(118, It.IsAny<CancellationToken>()), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.Title.Contains("disponible")),
            default), Times.Never);
    }

    [Fact]
    public async Task ProcessAutomationCycle_JornadaDeLiguillaPublicada_NoSeBloqueaNiAutollena()
    {
        // Arrange: una jornada de Liguilla quedó PUBLISHED (p. ej. por un cambio manual) y su primer partido ya arrancó
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var liguillaWeek = new Week { Id = 118, SeasonId = 1, WeekNumber = 18, Status = "PUBLISHED", FirstGameUtc = DateTime.UtcNow.AddMinutes(-5), Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, Active = true, Name = "Liga Master" };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { liguillaWeek });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(118)).ReturnsAsync(new List<DbMatch> { new() { Id = 1, WeekId = 118, StatusState = "in", Active = true } });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        Assert.Equal("PUBLISHED", liguillaWeek.Status);
        _mockPicks.Verify(p => p.InsertAsync(It.IsAny<Pick>()), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), default), Times.Never);
    }

    [Fact]
    public async Task ProcessAutomationCycle_JornadaDeOtraTemporada_SoloAutollenaQuinielasDeEsaTemporada()
    {
        // Arrange: arranca una jornada de la temporada 1. La quiniela 50 juega la temporada 3 (H-010);
        // la quiniela 60 aún no tiene picks.
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 110, SeasonId = 1, WeekNumber = 10, Status = "PUBLISHED", FirstGameUtc = DateTime.UtcNow.AddMinutes(-5), Active = true };
        var quinielaOtraTemporada = new Quiniela { Id = 50, LeagueId = 10, Active = true, Name = "Liga MX Apertura" };
        var quinielaNueva = new Quiniela { Id = 60, LeagueId = 10, Active = true, Name = "Quiniela Nueva" };
        var match = new DbMatch { Id = 1001, WeekId = 110, StatusState = "in", HomeTeam = new Team { Abbreviation = "AME" }, AwayTeam = new Team { Abbreviation = "CHI" }, Active = true };

        var aperturaWeek = new Week { Id = 311, SeasonId = 3, WeekNumber = 11 };
        var aperturaPick = new Pick { QuinielaId = 50, MemberId = 200, MatchId = 3001, Match = new DbMatch { Id = 3001, Week = aperturaWeek, DateUtc = DateTime.UtcNow.AddDays(1) } };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(110)).ReturnsAsync(new List<DbMatch> { match });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quinielaOtraTemporada, quinielaNueva });
        _mockPicks.Setup(p => p.GetAllPicksForQuinielaAsync(50)).ReturnsAsync(new List<Pick> { aperturaPick });
        _mockPicks.Setup(p => p.GetAllPicksForQuinielaAsync(60)).ReturnsAsync(new List<Pick>());
        _mockMembers.Setup(m => m.GetMembersAsync(50)).ReturnsAsync(new List<QuinielaMember> { new() { Id = 200, QuinielaId = 50, Active = true } });
        _mockMembers.Setup(m => m.GetMembersAsync(60)).ReturnsAsync(new List<QuinielaMember> { new() { Id = 300, QuinielaId = 60, Active = true } });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(It.IsAny<int>(), 110)).ReturnsAsync(new List<Pick>());
        _mockUow.Setup(u => u.Sports.GetAsync(It.IsAny<int>())).ReturnsAsync(new Sport { HasDraw = true });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert: la quiniela 50 no recibe picks ni push; la 60 sí
        _mockPicks.Verify(p => p.InsertAsync(It.Is<Pick>(pick => pick.QuinielaId == 50)), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.QuinielaIds.Contains(50)), default), Times.Never);
        _mockPicks.Verify(p => p.InsertAsync(It.Is<Pick>(pick => pick.QuinielaId == 60 && pick.IsAutoFilled)), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.QuinielaIds.Contains(60) && b.Content.Title.Contains("bloqueada")),
            default), Times.Once);
    }

    [Fact]
    public async Task ProcessAutomationCycle_QuinielasConSeasonIdExplicito_SoloAutollenaYNotificaLasDeLaTemporadaDeLaJornada()
    {
        // Arrange (SPEC-020): la jornada es de la temporada 1. Quiniela 50 juega la temporada 3 (sin picks: la heurística
        // legada la habría incluido); quiniela 60 juega la temporada 1.
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 110, SeasonId = 1, WeekNumber = 10, Status = "PUBLISHED", FirstGameUtc = DateTime.UtcNow.AddMinutes(-5), Active = true };
        var quinielaOtraTemporada = new Quiniela { Id = 50, LeagueId = 10, Name = "Apertura", SeasonId = 3 };
        var quinielaPropia = new Quiniela { Id = 60, LeagueId = 10, Name = "Clausura", SeasonId = 1 };
        var match = new DbMatch { Id = 1001, WeekId = 110, StatusState = "in", HomeTeam = new Team { Abbreviation = "AME" }, AwayTeam = new Team { Abbreviation = "CHI" }, Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(110)).ReturnsAsync(new List<DbMatch> { match });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quinielaOtraTemporada, quinielaPropia });
        _mockPicks.Setup(p => p.GetAllPicksForQuinielaAsync(It.IsAny<int>())).ReturnsAsync(new List<Pick>());
        _mockMembers.Setup(m => m.GetMembersAsync(50)).ReturnsAsync(new List<QuinielaMember> { new() { Id = 200, QuinielaId = 50, Active = true } });
        _mockMembers.Setup(m => m.GetMembersAsync(60)).ReturnsAsync(new List<QuinielaMember> { new() { Id = 300, QuinielaId = 60, Active = true } });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(It.IsAny<int>(), 110)).ReturnsAsync(new List<Pick>());
        _mockUow.Setup(u => u.Sports.GetAsync(It.IsAny<int>())).ReturnsAsync(new Sport { HasDraw = true });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        _mockPicks.Verify(p => p.InsertAsync(It.Is<Pick>(pick => pick.QuinielaId == 50)), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.QuinielaIds.Contains(50)), default), Times.Never);
        _mockPicks.Verify(p => p.InsertAsync(It.Is<Pick>(pick => pick.QuinielaId == 60 && pick.IsAutoFilled)), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.QuinielaIds.Contains(60) && b.Content.Title.Contains("bloqueada")),
            default), Times.Once);
    }

    [Fact]
    public async Task ProcessAutomationCycle_QuinielaArchivada_NoSeAutollenaNiSeNotifica()
    {
        // Arrange (SPEC-020): quiniela de la misma temporada pero archivada (sigue IsActive) no recibe nada
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 110, SeasonId = 1, WeekNumber = 10, Status = "PUBLISHED", FirstGameUtc = DateTime.UtcNow.AddMinutes(-5), Active = true };
        var archivada = new Quiniela { Id = 70, LeagueId = 10, Name = "Archivada", SeasonId = 1, ArchivedAt = DateTime.UtcNow.AddDays(-1) };
        var match = new DbMatch { Id = 1001, WeekId = 110, StatusState = "in", HomeTeam = new Team { Abbreviation = "AME" }, AwayTeam = new Team { Abbreviation = "CHI" }, Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(110)).ReturnsAsync(new List<DbMatch> { match });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { archivada });
        _mockPicks.Setup(p => p.GetAllPicksForQuinielaAsync(70)).ReturnsAsync(new List<Pick>());
        _mockMembers.Setup(m => m.GetMembersAsync(70)).ReturnsAsync(new List<QuinielaMember> { new() { Id = 400, QuinielaId = 70, Active = true } });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(70, 110)).ReturnsAsync(new List<Pick>());
        _mockUow.Setup(u => u.Sports.GetAsync(It.IsAny<int>())).ReturnsAsync(new Sport { HasDraw = true });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        _mockPicks.Verify(p => p.InsertAsync(It.IsAny<Pick>()), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);
    }

    [Fact]
    public async Task ProcessAutomationCycle_PartidoTerminado_NoNotificaQuinielasDeOtraTemporadaNiArchivadas()
    {
        // Arrange (SPEC-020): terminó un partido de la temporada 1. Solo la quiniela 60 (temporada 1) recibe el push.
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var quinielaPropia = new Quiniela { Id = 60, LeagueId = 10, SeasonId = 1 };
        var quinielaOtraTemporada = new Quiniela { Id = 50, LeagueId = 10, SeasonId = 3 };
        var quinielaArchivada = new Quiniela { Id = 70, LeagueId = 10, SeasonId = 1, ArchivedAt = DateTime.UtcNow.AddDays(-1) };

        var preMatch = new DbMatch { Id = 1001, WeekId = 100, StatusState = "in", HomeScore = 1, AwayScore = 1, HomeTeam = new Team { Abbreviation = "AME" }, AwayTeam = new Team { Abbreviation = "CHI" }, Active = true };
        var postMatch = new DbMatch { Id = 1001, WeekId = 100, StatusState = "post", HomeScore = 2, AwayScore = 1, WinnerAbbr = "AME", HomeTeam = new Team { Abbreviation = "AME" }, AwayTeam = new Team { Abbreviation = "CHI" }, DateUtc = DateTime.UtcNow, Active = true };
        var ongoingMatch = new DbMatch { Id = 1002, WeekId = 100, StatusState = "in", HomeTeam = new Team { Abbreviation = "CRU" }, AwayTeam = new Team { Abbreviation = "PUM" }, DateUtc = DateTime.UtcNow, Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        var calls = 0;
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(() =>
        {
            calls++;
            return calls == 1 ? new List<DbMatch> { preMatch, ongoingMatch } : new List<DbMatch> { postMatch, ongoingMatch };
        });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quinielaPropia, quinielaOtraTemporada, quinielaArchivada });
        _mockPicks.Setup(p => p.GetAllPicksForQuinielaAsync(It.IsAny<int>())).ReturnsAsync(new List<Pick>());
        foreach (var qid in new[] { 50, 60, 70 })
        {
            _mockMembers.Setup(m => m.GetMembersAsync(qid)).ReturnsAsync(new List<QuinielaMember> { new() { Id = qid * 10, QuinielaId = qid, UserId = qid, Active = true } });
            _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(qid, 100)).ReturnsAsync(new List<Pick> { new() { Id = qid, MemberId = qid * 10, MatchId = 1001, PickAbbr = "AME" } });
        }

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        _mockPushNotificationLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.NotificationType == "MATCH_FINISHED_1001" && log.QuinielaId == 60)), Times.Once);
        _mockPushNotificationLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.QuinielaId == 50 || log.QuinielaId == 70)), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == 60 && r.QuinielaId == 60), default), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == 50), default), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == 70), default), Times.Never);
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaSinJornadasActivas_AutoPublicaSiguienteEnDraft_SelfHealing()
    {
        // Arrange: la temporada 1 no tiene ninguna jornada PUBLISHED ni LOCKED; la J11 está SCORED y la J12 está en DRAFT
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true, Name = "Apertura 2026" };
        var week11 = new Week { Id = 28, SeasonId = 1, WeekNumber = 11, Status = "SCORED", Active = true };
        var week12 = new Week { Id = 29, SeasonId = 1, WeekNumber = 12, Status = "DRAFT", Active = true };
        var quiniela = new Quiniela { Id = 4, LeagueId = 10, Active = true, Name = "Quiniela Oficial" };

        var match1 = new DbMatch { Id = 101, WeekId = 29, DateUtc = DateTime.UtcNow.AddDays(3), Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(new League { Id = 10, WeeksCount = 17 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week11, week12 });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(29)).ReturnsAsync(new List<DbMatch> { match1 });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockPicks.Setup(p => p.GetAllPicksForQuinielaAsync(4)).ReturnsAsync(new List<Pick>());

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert: Self-healing promueve week12 a PUBLISHED, fija FirstGameUtc, sincroniza ESPN y envía push
        Assert.Equal("PUBLISHED", week12.Status);
        Assert.NotNull(week12.PublishedAt);
        Assert.Equal(match1.DateUtc, week12.FirstGameUtc);
        _mockWeeks.Verify(w => w.UpdateAsync(week12), Times.AtLeastOnce);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(29, It.IsAny<CancellationToken>()), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 4 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w29" &&
                b.Content.Title.Contains("disponible")),
            default), Times.Once);
    }

    [Fact]
    public async Task SyncKnockoutLeagues_DosCiclosSeguidos_SincronizaLaLigaUnaSolaVez()
    {
        // Arrange
        const int leagueId = 7;
        var knockoutSync = new Mock<IEspnKnockoutSyncService>();
        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(typeof(IEspnKnockoutSyncService))).Returns(knockoutSync.Object);
        _mockLeagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League>
        {
            new() { Id = leagueId, Name = "NHL", KnockoutFormatCode = "NHL_BEST_OF_7" },
            new() { Id = 8, Name = "Premier", KnockoutFormatCode = null }
        });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(leagueId)).ReturnsAsync(new List<Quiniela> { new() { Id = 70, LeagueId = leagueId, IsActive = true } });
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        await worker.SyncKnockoutLeaguesAsync(services.Object, _mockUow.Object, CancellationToken.None);
        await worker.SyncKnockoutLeaguesAsync(services.Object, _mockUow.Object, CancellationToken.None);

        // Assert: dentro del intervalo no se repite y las ligas sin formato nunca se sincronizan
        knockoutSync.Verify(k => k.SyncLeagueAsync(leagueId, It.IsAny<CancellationToken>()), Times.Once);
        knockoutSync.Verify(k => k.SyncLeagueAsync(8, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncKnockoutLeagues_ConsultaFallida_SeRegistraYNoSeReintentaDentroDelIntervalo()
    {
        // Arrange
        const int leagueId = 7;
        var knockoutSync = new Mock<IEspnKnockoutSyncService>();
        knockoutSync.Setup(k => k.SyncLeagueAsync(leagueId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("ESPN caído"));
        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(typeof(IEspnKnockoutSyncService))).Returns(knockoutSync.Object);
        _mockLeagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League>
        {
            new() { Id = leagueId, Name = "NHL", KnockoutFormatCode = "NHL_BEST_OF_7" }
        });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(leagueId)).ReturnsAsync(new List<Quiniela> { new() { Id = 70, LeagueId = leagueId, IsActive = true } });
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        // Act
        await worker.SyncKnockoutLeaguesAsync(services.Object, _mockUow.Object, CancellationToken.None);
        await worker.SyncKnockoutLeaguesAsync(services.Object, _mockUow.Object, CancellationToken.None);

        // Assert
        knockoutSync.Verify(k => k.SyncLeagueAsync(leagueId, It.IsAny<CancellationToken>()), Times.Once);
        _mockLogger.Verify(l => l.LogError(It.Is<string>(m => m.Contains("eliminatorias")), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task ProcessAutomationCycle_WeekPublishedYRecordatorioDelLunes_CompartenGroupKeyParaLaMismaJornada()
    {
        // Arrange: el worker publica la jornada 101 (week_published) y, el lunes, QuinielaReminderApplication
        // anuncia esa misma jornada (week_opened). SPEC-030: ambos deben usar la MISMA GroupKey para que
        // el dispatcher consolide el aviso de apertura en un solo ítem por usuario.
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockLogger.Object);

        var season = new Season { Id = 1, LeagueId = 10, Active = true };
        var currentWeek = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var nextWeek = new Week { Id = 101, SeasonId = 1, WeekNumber = 6, Status = "DRAFT", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, OwnerId = 999, Active = true, Name = "Liga Master" };
        var match1 = new DbMatch { Id = 1, WeekId = 100, StatusState = "post", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { currentWeek, nextWeek });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match1 });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });
        // Sin resultado de calificación no hay broadcast de STANDINGS: el único broadcast es week_published.
        string? weekPublishedGroupKey = null;
        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationBroadcast, CancellationToken>((b, _) => weekPublishedGroupKey = b.Content.GroupKey)
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));

        // Act (parte 1): el worker concluye la J100 y auto-publica la J101.
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()), Times.Once);

        // Arrange (parte 2): el recordatorio del lunes anuncia la J101 recién publicada.
        var reminderDispatcher = new Mock<INotificationDispatcher>();
        string? weekOpenedGroupKey = null;
        reminderDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationBroadcast, CancellationToken>((b, _) => weekOpenedGroupKey = b.Content.GroupKey)
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        reminderDispatcher
            .Setup(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));

        var reminderUow = new Mock<IUnitOfWork>();
        var reminderQuinielas = new Mock<IQuinielaRepository>();
        var reminderSeasons = new Mock<ISeasonRepository>();
        var reminderWeeks = new Mock<IWeekRepository>();
        var reminderLeagues = new Mock<ILeagueRepository>();
        var reminderLogs = new Mock<IPushNotificationLogRepository>();
        var reminderMatches = new Mock<IMatchRepository>();
        reminderUow.Setup(u => u.Quinielas).Returns(reminderQuinielas.Object);
        reminderUow.Setup(u => u.Seasons).Returns(reminderSeasons.Object);
        reminderUow.Setup(u => u.Weeks).Returns(reminderWeeks.Object);
        reminderUow.Setup(u => u.Leagues).Returns(reminderLeagues.Object);
        reminderUow.Setup(u => u.PushNotificationLogs).Returns(reminderLogs.Object);
        reminderUow.Setup(u => u.Matches).Returns(reminderMatches.Object);
        reminderQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        reminderSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        reminderWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { nextWeek });
        reminderMatches.Setup(m => m.GetByWeekIdAsync(101)).ReturnsAsync(new List<DbMatch>());
        reminderLogs.Setup(l => l.HasWeekOpenedBeenSentAsync(101, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var reminder = new QuinielaReminderApplication(
            reminderUow.Object,
            reminderDispatcher.Object,
            new Mock<IAppLogger<QuinielaReminderApplication>>().Object,
            new KnockoutStrategyResolver(new IKnockoutFormatStrategy[]
            {
                new FmfLiguillaStrategy(), new NhlBestOfSevenStrategy(), new NflReseededStrategy(), new UefaTwoLegStrategy()
            }));

        // Lunes 13:00 hora de México (19:00 UTC). 2026-09-28 es Lunes.
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        // Act (parte 2)
        await reminder.ProcessDailyRemindersAsync(mondayUtc);
        reminderDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => true),
            It.IsAny<CancellationToken>()), Times.Once);

        // Assert: ambos productores usan la MISMA GroupKey para la jornada 101.
        Assert.Equal("WEEK_OPEN:w101", weekPublishedGroupKey);
        Assert.Equal("WEEK_OPEN:w101", weekOpenedGroupKey);
        Assert.Equal(weekPublishedGroupKey, weekOpenedGroupKey);
    }
}
