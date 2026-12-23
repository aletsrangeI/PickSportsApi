using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Scoring;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using WebApi.BackgroundServices;
using Xunit;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

public class ProviderLifecycleWorkerTests
{
    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IEspnSyncService> _mockEspnSync = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();
    private readonly Mock<IScoringApplication> _mockScoringApp = new();
    private readonly Mock<IAppLogger<EspnLiveScoreBackgroundWorker>> _mockLogger = new();
    private readonly Mock<IServiceScopeFactory> _mockScopeFactory = new();

    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<ILeagueRepository> _mockLeagues = new();
    private readonly Mock<ISportRepository> _mockSports = new();
    private readonly Mock<ICompetitionStageRepository> _mockStages = new();
    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();
    private readonly Mock<IQuinielaMemberRepository> _mockMembers = new();
    private readonly Mock<IPickRepository> _mockPicks = new();
    private readonly Mock<IPushNotificationLogRepository> _mockPushNotificationLogs = new();

    public ProviderLifecycleWorkerTests()
    {
        _mockUow.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUow.Setup(u => u.Leagues).Returns(_mockLeagues.Object);
        _mockUow.Setup(u => u.Sports).Returns(_mockSports.Object);
        _mockUow.Setup(u => u.Stages).Returns(_mockStages.Object);
        _mockUow.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUow.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
        _mockUow.Setup(u => u.QuinielaMembers).Returns(_mockMembers.Object);
        _mockUow.Setup(u => u.Picks).Returns(_mockPicks.Object);
        _mockUow.Setup(u => u.PushNotificationLogs).Returns(_mockPushNotificationLogs.Object);

        // SPEC-030: los envíos pasan por el dispatcher; por defecto devuelve un resumen con 1 entrega.
        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        _mockDispatcher
            .Setup(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
    }

    private EspnLiveScoreBackgroundWorker CreateWorker() =>
        new(_mockScopeFactory.Object, _mockLogger.Object);

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaPandaScoreConLlaveIntercalada_PublicaSiguienteRegularYOmiteLlave()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "LCS", Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "LCS Spring 2026", Active = true };
        var regularStage = new CompetitionStage { Id = 100, SeasonId = 1, Kind = StageKinds.RoundRobin, Order = 1, Active = true };
        var knockoutStage = new CompetitionStage { Id = 101, SeasonId = 1, Kind = StageKinds.DoubleElim, Order = 2, Active = true };

        var week1Scored = new Week { Id = 1, SeasonId = 1, StageId = 100, WeekNumber = 1, Status = "SCORED", Active = true };
        var week2Knockout = new Week { Id = 2, SeasonId = 1, StageId = 101, WeekNumber = 2, Status = "DRAFT", Active = true };
        var week3Regular = new Week { Id = 3, SeasonId = 1, StageId = 100, WeekNumber = 3, Status = "DRAFT", Active = true };

        var matchWeek2 = new DbMatch { Id = 201, WeekId = 2, StatusState = "pre", DateUtc = DateTime.UtcNow.AddDays(1), Active = true };
        var matchWeek3 = new DbMatch { Id = 301, WeekId = 3, StatusState = "pre", DateUtc = DateTime.UtcNow.AddDays(2), Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, IsActive = true, Name = "Quiniela LoL", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { regularStage, knockoutStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week1Scored, week2Knockout, week3Regular });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(2)).ReturnsAsync(new List<DbMatch> { matchWeek2 });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(3)).ReturnsAsync(new List<DbMatch> { matchWeek3 });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        week2Knockout.Status.Should().Be("DRAFT");
        week2Knockout.PublishedAt.Should().BeNull();
        week3Regular.Status.Should().Be("PUBLISHED");
        week3Regular.PublishedAt.Should().NotBeNull();
        week3Regular.FirstGameUtc.Should().Be(matchWeek3.DateUtc);

        _mockWeeks.Verify(w => w.UpdateAsync(week3Regular), Times.Once);
        _mockWeeks.Verify(w => w.UpdateAsync(week2Knockout), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 50 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w3" &&
                b.Content.Title.Contains("disponible") &&
                b.Content.Message.Contains("3")),
            default), Times.Once);
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaPandaScore_NuncaInvocaEspnSyncService()
    {
        // Arrange: temporada de proveedor con jornada en ventana activa, jornada lista para calificar y siguiente DRAFT
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "LEC", Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "LEC Winter", Active = true };
        var regularStage = new CompetitionStage { Id = 100, SeasonId = 1, Kind = StageKinds.RoundRobin, Order = 1, Active = true };

        var weekLocked = new Week { Id = 10, SeasonId = 1, StageId = 100, WeekNumber = 1, Status = "LOCKED", Active = true };
        var weekNextDraft = new Week { Id = 11, SeasonId = 1, StageId = 100, WeekNumber = 2, Status = "DRAFT", Active = true };

        var finishedMatch = new DbMatch
        {
            Id = 1001,
            WeekId = 10,
            StatusState = "post",
            DateUtc = DateTime.UtcNow.AddHours(-2),
            LastSyncUtc = DateTime.UtcNow.AddHours(-12),
            Active = true
        };
        var nextMatch = new DbMatch
        {
            Id = 1002,
            WeekId = 11,
            StatusState = "pre",
            DateUtc = DateTime.UtcNow.AddDays(3),
            LastSyncUtc = DateTime.UtcNow.AddHours(-12),
            Active = true
        };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, OwnerId = 999, IsActive = true, Name = "Quiniela LEC", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { regularStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { weekLocked, weekNextDraft });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(10)).ReturnsAsync(new List<DbMatch> { finishedMatch });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(11)).ReturnsAsync(new List<DbMatch> { nextMatch });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockScoringApp.Setup(s => s.ScoreWeekAsync(50, 10, 999))
            .ReturnsAsync(new Response<ScoreWeekResultDto> { isSuccess = true });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        weekLocked.Status.Should().Be("SCORED");
        weekNextDraft.Status.Should().Be("PUBLISHED");
        _mockEspnSync.Verify(e => e.SyncWeekAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockEspnSync.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaProveedorJornadaPublicadaConPartidoIniciado_PasaALockedYAutollena()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "LCK", Active = true };
        var sport = new Sport { Id = 5, Code = "LOL", Name = "League of Legends", HasDraw = false, Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "LCK Spring", Active = true };
        var regularStage = new CompetitionStage { Id = 100, SeasonId = 1, Kind = StageKinds.RoundRobin, Order = 1, Active = true };
        var week = new Week
        {
            Id = 10,
            SeasonId = 1,
            StageId = 100,
            WeekNumber = 1,
            Status = "PUBLISHED",
            FirstGameUtc = DateTime.UtcNow.AddMinutes(-10),
            Active = true
        };
        var match = new DbMatch
        {
            Id = 1001,
            WeekId = 10,
            StatusState = "in",
            DateUtc = DateTime.UtcNow.AddMinutes(-10),
            HomeTeam = new Team { Abbreviation = "T1" },
            AwayTeam = new Team { Abbreviation = "GEN" },
            Active = true
        };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, IsActive = true, Name = "Quiniela LCK", Active = true };
        var member = new QuinielaMember { Id = 200, QuinielaId = 50, UserId = 99, Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockSports.Setup(s => s.GetAsync(5)).ReturnsAsync(sport);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { regularStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(10)).ReturnsAsync(new List<DbMatch> { match });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockMembers.Setup(m => m.GetMembersAsync(50)).ReturnsAsync(new List<QuinielaMember> { member });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(50, 10)).ReturnsAsync(new List<Pick>());

        // Act
        var hasActive = await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        hasActive.Should().BeTrue();
        week.Status.Should().Be("LOCKED");
        week.LockedAt.Should().NotBeNull();
        _mockPicks.Verify(p => p.InsertAsync(It.Is<Pick>(pick =>
            pick.QuinielaId == 50 &&
            pick.MemberId == 200 &&
            pick.MatchId == 1001 &&
            pick.IsAutoFilled &&
            (pick.PickAbbr == "T1" || pick.PickAbbr == "GEN"))), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 50 }) &&
                b.Content.Category == NotificationCategories.Deadline &&
                b.Content.GroupKey == "DEADLINE_LOCKED:w10:q50" &&
                b.Content.Title.Contains("bloqueada")),
            default), Times.Once);
        _mockEspnSync.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaProveedorJornadaBloqueadaTodosPost_CierraYCalifica()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "LPL", Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "LPL Spring", Active = true };
        var regularStage = new CompetitionStage { Id = 100, SeasonId = 1, Kind = StageKinds.RoundRobin, Order = 1, Active = true };
        var week = new Week { Id = 10, SeasonId = 1, StageId = 100, WeekNumber = 4, Status = "LOCKED", Active = true };
        var match1 = new DbMatch { Id = 1, WeekId = 10, StatusState = "post", DateUtc = DateTime.UtcNow.AddHours(-3), Active = true };
        var match2 = new DbMatch { Id = 2, WeekId = 10, StatusState = "post", DateUtc = DateTime.UtcNow.AddHours(-1), Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, OwnerId = 999, IsActive = true, Name = "Quiniela LPL", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { regularStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(10)).ReturnsAsync(new List<DbMatch> { match1, match2 });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockScoringApp.Setup(s => s.ScoreWeekAsync(50, 10, 999))
            .ReturnsAsync(new Response<ScoreWeekResultDto> { isSuccess = true });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        week.Status.Should().Be("SCORED");
        week.ScoredAt.Should().NotBeNull();
        _mockScoringApp.Verify(s => s.ScoreWeekAsync(50, 10, 999), Times.Once);
        _mockWeeks.Verify(w => w.UpdateAsync(week), Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 50 }) &&
                b.Content.Category == NotificationCategories.Standings &&
                b.Content.GroupKey == "STANDINGS:w10:q50" &&
                b.Content.Title.Contains("finalizada")),
            default), Times.Once);
        _mockEspnSync.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaProveedorJornadaDeLlavePublicadaOBloqueada_NoSeBloqueaNiCalifica()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "Worlds", Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "Worlds 2026", Active = true };
        var playInStage = new CompetitionStage { Id = 101, SeasonId = 1, Kind = StageKinds.PlayIn, Order = 1, Active = true };
        var doubleElimStage = new CompetitionStage { Id = 102, SeasonId = 1, Kind = StageKinds.DoubleElim, Order = 2, Active = true };

        var publishedKnockout = new Week
        {
            Id = 11,
            SeasonId = 1,
            StageId = 101,
            WeekNumber = 2,
            Status = "PUBLISHED",
            FirstGameUtc = DateTime.UtcNow.AddMinutes(-15),
            Active = true
        };
        var lockedKnockout = new Week
        {
            Id = 12,
            SeasonId = 1,
            StageId = 102,
            WeekNumber = 3,
            Status = "LOCKED",
            Active = true
        };

        var inMatch = new DbMatch { Id = 1101, WeekId = 11, StatusState = "in", DateUtc = DateTime.UtcNow.AddMinutes(-15), Active = true };
        var postMatch = new DbMatch { Id = 1201, WeekId = 12, StatusState = "post", DateUtc = DateTime.UtcNow.AddHours(-2), Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, OwnerId = 999, IsActive = true, Name = "Quiniela Worlds", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { playInStage, doubleElimStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { publishedKnockout, lockedKnockout });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(11)).ReturnsAsync(new List<DbMatch> { inMatch });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(12)).ReturnsAsync(new List<DbMatch> { postMatch });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        publishedKnockout.Status.Should().Be("PUBLISHED");
        publishedKnockout.LockedAt.Should().BeNull();
        lockedKnockout.Status.Should().Be("LOCKED");
        lockedKnockout.ScoredAt.Should().BeNull();

        _mockPicks.Verify(p => p.InsertAsync(It.IsAny<Pick>()), Times.Never);
        _mockScoringApp.Verify(s => s.ScoreWeekAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);
        _mockEspnSync.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaProveedorJornadaDraftRegularSinPartidos_NoSePublica()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "LCS", Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "LCS Summer", Active = true };
        var regularStage = new CompetitionStage { Id = 100, SeasonId = 1, Kind = StageKinds.RoundRobin, Order = 1, Active = true };
        var week1Scored = new Week { Id = 1, SeasonId = 1, StageId = 100, WeekNumber = 1, Status = "SCORED", Active = true };
        var week2EmptyDraft = new Week { Id = 2, SeasonId = 1, StageId = 100, WeekNumber = 2, Status = "DRAFT", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, IsActive = true, Name = "Quiniela LCS", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { regularStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week1Scored, week2EmptyDraft });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(2)).ReturnsAsync(new List<DbMatch>());
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        week2EmptyDraft.Status.Should().Be("DRAFT");
        week2EmptyDraft.PublishedAt.Should().BeNull();
        _mockWeeks.Verify(w => w.UpdateAsync(week2EmptyDraft), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);
        _mockEspnSync.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaEspnEnVentanaActiva_SigueInvocandoSyncWeekAsync()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 10, SportId = 1, Provider = ProviderCodes.Espn, WeeksCount = 17, Name = "Liga MX", Active = true };
        var season = new Season { Id = 1, LeagueId = 10, Name = "Clausura 2026", Active = true };
        var week = new Week { Id = 100, SeasonId = 1, WeekNumber = 5, Status = "LOCKED", Active = true };
        var match = new DbMatch { Id = 1001, WeekId = 100, StatusState = "in", DateUtc = DateTime.UtcNow, LastSyncUtc = DateTime.UtcNow, Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 10, SeasonId = 1, IsActive = true, Name = "Liga Master", Active = true };
        _mockEspnSync.Setup(e => e.SyncWeekLiveAsync(100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncResult(true, 1, 0, 0, "L1_CALENDAR", null));

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(league);
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Act
        var hasActive = await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert: ventana activa con quinielas y mantenimiento al día => sondeo en vivo, no mantenimiento
        hasActive.Should().BeTrue();
        _mockEspnSync.Verify(e => e.SyncWeekLiveAsync(100, It.IsAny<CancellationToken>()), Times.Once);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockStages.Verify(s => s.GetBySeasonAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaProveedorJornada2DraftVaciaY3ConPartido_PublicaJornada3()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "LCS", Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "LCS Summer", Active = true };
        var regularStage = new CompetitionStage { Id = 100, SeasonId = 1, Kind = StageKinds.RoundRobin, Order = 1, Active = true };

        var week1Scored = new Week { Id = 1, SeasonId = 1, StageId = 100, WeekNumber = 1, Status = "SCORED", Active = true };
        var week2EmptyDraft = new Week { Id = 2, SeasonId = 1, StageId = 100, WeekNumber = 2, Status = "DRAFT", Active = true };
        var week3DraftWithMatch = new Week { Id = 3, SeasonId = 1, StageId = 100, WeekNumber = 3, Status = "DRAFT", Active = true };

        var matchWeek3 = new DbMatch { Id = 301, WeekId = 3, StatusState = "pre", DateUtc = DateTime.UtcNow.AddDays(2), Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, IsActive = true, Name = "Quiniela LCS", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { regularStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week1Scored, week2EmptyDraft, week3DraftWithMatch });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(2)).ReturnsAsync(new List<DbMatch>());
        _mockMatches.Setup(m => m.GetByWeekIdAsync(3)).ReturnsAsync(new List<DbMatch> { matchWeek3 });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        week2EmptyDraft.Status.Should().Be("DRAFT");
        week2EmptyDraft.PublishedAt.Should().BeNull();
        week3DraftWithMatch.Status.Should().Be("PUBLISHED");
        week3DraftWithMatch.PublishedAt.Should().NotBeNull();
        week3DraftWithMatch.FirstGameUtc.Should().Be(matchWeek3.DateUtc);

        _mockWeeks.Verify(w => w.UpdateAsync(week3DraftWithMatch), Times.Once);
        _mockWeeks.Verify(w => w.UpdateAsync(week2EmptyDraft), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 50 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w3" &&
                b.Content.Title.Contains("disponible") &&
                b.Content.Message.Contains("3")),
            default), Times.Once);
        _mockEspnSync.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAutomationCycle_TemporadaProveedorTodasJornadasDraftVacias_NoPublicaNinguna()
    {
        // Arrange
        var worker = CreateWorker();
        var league = new League { Id = 20, SportId = 5, Provider = ProviderCodes.PandaScore, Name = "LCS", Active = true };
        var season = new Season { Id = 1, LeagueId = 20, Name = "LCS Summer", Active = true };
        var regularStage = new CompetitionStage { Id = 100, SeasonId = 1, Kind = StageKinds.RoundRobin, Order = 1, Active = true };

        var week1Scored = new Week { Id = 1, SeasonId = 1, StageId = 100, WeekNumber = 1, Status = "SCORED", Active = true };
        var week2EmptyDraft = new Week { Id = 2, SeasonId = 1, StageId = 100, WeekNumber = 2, Status = "DRAFT", Active = true };
        var week3EmptyDraft = new Week { Id = 3, SeasonId = 1, StageId = 100, WeekNumber = 3, Status = "DRAFT", Active = true };
        var quiniela = new Quiniela { Id = 50, LeagueId = 20, SeasonId = 1, IsActive = true, Name = "Quiniela LCS", Active = true };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(20)).ReturnsAsync(league);
        _mockStages.Setup(s => s.GetBySeasonAsync(1)).ReturnsAsync(new List<CompetitionStage> { regularStage });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week1Scored, week2EmptyDraft, week3EmptyDraft });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(2)).ReturnsAsync(new List<DbMatch>());
        _mockMatches.Setup(m => m.GetByWeekIdAsync(3)).ReturnsAsync(new List<DbMatch>());
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(20)).ReturnsAsync(new List<Quiniela> { quiniela });

        // Act
        await worker.ProcessAutomationCycleAsync(_mockUow.Object, _mockEspnSync.Object, _mockDispatcher.Object, _mockScoringApp.Object, default);

        // Assert
        week2EmptyDraft.Status.Should().Be("DRAFT");
        week2EmptyDraft.PublishedAt.Should().BeNull();
        week3EmptyDraft.Status.Should().Be("DRAFT");
        week3EmptyDraft.PublishedAt.Should().BeNull();
        _mockWeeks.Verify(w => w.UpdateAsync(It.IsAny<Week>()), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), default), Times.Never);
        _mockEspnSync.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SyncKnockoutLeagues_LigaPandaScoreConFormatoYEspnConFormato_SoloSincronizaEspn()
    {
        // Arrange
        var worker = CreateWorker();
        var pandaLeague = new League
        {
            Id = 20,
            SportId = 5,
            Provider = ProviderCodes.PandaScore,
            KnockoutFormatCode = KnockoutFormatCodes.NhlBestOf7,
            Name = "LCS",
            Active = true
        };
        var espnLeague = new League
        {
            Id = 10,
            SportId = 1,
            Provider = ProviderCodes.Espn,
            KnockoutFormatCode = KnockoutFormatCodes.FmfLiguilla,
            Name = "Liga MX",
            Active = true
        };

        _mockLeagues.Setup(l => l.GetAllAsync()).ReturnsAsync(new List<League> { pandaLeague, espnLeague });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(10)).ReturnsAsync(new List<Quiniela> { new() { Id = 50, LeagueId = 10, IsActive = true } });

        var mockKnockoutSync = new Mock<IEspnKnockoutSyncService>();
        var mockServiceProvider = new Mock<IServiceProvider>();
        mockServiceProvider
            .Setup(sp => sp.GetService(typeof(IEspnKnockoutSyncService)))
            .Returns(mockKnockoutSync.Object);

        // Act
        await worker.SyncKnockoutLeaguesAsync(mockServiceProvider.Object, _mockUow.Object, default);

        // Assert
        mockKnockoutSync.Verify(k => k.SyncLeagueAsync(10, It.IsAny<CancellationToken>()), Times.Once);
        mockKnockoutSync.Verify(k => k.SyncLeagueAsync(20, It.IsAny<CancellationToken>()), Times.Never);
        mockKnockoutSync.VerifyNoOtherCalls();
    }
}
