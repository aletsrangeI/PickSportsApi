using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using Microsoft.Extensions.Configuration;
using Moq;
using UseCases.Liguilla;
using UseCases.Liguilla.Strategies;
using UseCases.Notifications;
using Xunit;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

public class QuinielaReminderApplicationTests
{
    private const int LeagueId = 10;
    private const int FmfLiguillaWeeksCount = 17;
    private const string FmfLiguillaFormatCode = "FMF_LIGUILLA";

    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();
    private readonly Mock<IAppLogger<QuinielaReminderApplication>> _mockLogger = new();

    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();
    private readonly Mock<ILeagueRepository> _mockLeagues = new();
    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<IQuinielaMemberRepository> _mockMembers = new();
    private readonly Mock<IPickRepository> _mockPicks = new();
    private readonly Mock<IPushNotificationLogRepository> _mockLogs = new();
    private readonly Mock<ILiguillaRepository> _mockLiguilla = new();

    public QuinielaReminderApplicationTests()
    {
        _mockUow.Setup(u => u.Liguilla).Returns(_mockLiguilla.Object);
        ArrangeSeasonNodes(SeededFieldFor(FmfLiguillaFormatCode));
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
        _mockUow.Setup(u => u.Leagues).Returns(_mockLeagues.Object);
        _mockUow.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUow.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUow.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUow.Setup(u => u.QuinielaMembers).Returns(_mockMembers.Object);
        _mockUow.Setup(u => u.Picks).Returns(_mockPicks.Object);
        _mockUow.Setup(u => u.PushNotificationLogs).Returns(_mockLogs.Object);

        // SPEC-030: los envíos pasan por el dispatcher; por defecto devuelve un resumen con 1 entrega.
        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        _mockDispatcher
            .Setup(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));

        // SPEC-027: fixture por defecto de la liga de la quiniela (Liga MX, Liguilla, 17 jornadas regulares)
        _mockLeagues.Setup(l => l.GetAsync(LeagueId))
            .ReturnsAsync(new League { Id = LeagueId, KnockoutFormatCode = FmfLiguillaFormatCode, WeeksCount = FmfLiguillaWeeksCount });
    }

    private QuinielaReminderApplication CreateService() =>
        new(_mockUow.Object, _mockDispatcher.Object, _mockLogger.Object, new KnockoutStrategyResolver(new IKnockoutFormatStrategy[]
        {
            new FmfLiguillaStrategy(), new NhlBestOfSevenStrategy(), new NflReseededStrategy(), new UefaTwoLegStrategy()
        }));

    /// <summary>Primera ronda sembrada (con equipos en ambos lados) del formato indicado.</summary>
    private static List<LiguillaNode> SeededFieldFor(string? knockoutFormatCode)
    {
        var (round, count) = knockoutFormatCode switch
        {
            "NHL_BEST_OF_7" => ("R1", 8),
            "NFL_RESEEDED_SINGLE_GAME" => ("WC", 6),
            "UEFA_TWO_LEG" => ("R16", 8),
            _ => ("QF", 4)
        };

        return Enumerable.Range(1, count).Select(number => new LiguillaNode
        {
            Round = round,
            NodeNumber = number,
            TeamAId = number * 2 - 1,
            TeamBId = number * 2
        }).ToList();
    }

    private void ArrangeSeasonNodes(List<LiguillaNode> nodes) =>
        _mockLiguilla.Setup(l => l.GetNodesBySeasonAsync(5, It.IsAny<CancellationToken>())).ReturnsAsync(nodes);

    private void ArrangeFinishedRegularSeasonForLeague(string? knockoutFormatCode, int weeksCount = FmfLiguillaWeeksCount)
    {
        var quiniela = new Quiniela { Id = 1, LeagueId = LeagueId, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = LeagueId, Active = true };
        var weeks = Enumerable.Range(1, weeksCount).Select(i => new Week
        {
            Id = 100 + i,
            SeasonId = 5,
            WeekNumber = i,
            Status = "SCORED",
            Active = true
        }).ToList();

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(weeks);
        ArrangeSeasonNodes(SeededFieldFor(knockoutFormatCode));
        _mockLeagues.Setup(l => l.GetAsync(LeagueId)).ReturnsAsync(new League
        {
            Id = LeagueId,
            KnockoutFormatCode = knockoutFormatCode,
            WeeksCount = weeksCount
        });
    }

    [Fact]
    public async Task ProcessDailyReminders_OnMondayAfterNoon_ShouldSendWeekOpenedNotification()
    {
        // ARRANGE: Lunes a las 13:00 hora de México (CST = UTC-6 -> 19:00 UTC)
        // 2026-09-28 es Lunes.
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "PUBLISHED", Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });

        _mockLogs.Setup(l => l.HasWeekOpenedBeenSentAsync(100, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        Assert.True(count > 0);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w100" &&
                b.Content.Title.Contains("disponible") &&
                b.Content.Message.Contains("Jornada 8")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "WEEK_OPENED" &&
            log.WeekId == 100 &&
            log.QuinielaId == 1)),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_QuinielaConSeasonId_SoloNotificaJornadasDeSuTemporada()
    {
        // ARRANGE (SPEC-020): Lunes 13:00 CST. La liga tiene dos temporadas activas, la quiniela juega la 5.
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Apertura", SeasonId = 5 };
        var seasonOwn = new Season { Id = 5, LeagueId = 10, Active = true };
        var seasonOther = new Season { Id = 6, LeagueId = 10, Active = true };
        var weekOwn = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "PUBLISHED", Active = true };
        var weekOther = new Week { Id = 200, SeasonId = 6, WeekNumber = 3, Status = "PUBLISHED", Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { seasonOwn, seasonOther });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { weekOwn });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(6)).ReturnsAsync(new List<Week> { weekOther });

        var service = CreateService();

        // ACT
        await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT: avisa la Jornada 8 de su temporada y nunca la Jornada 3 de la otra
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "WEEK_OPENED" && log.WeekId == 100 && log.QuinielaId == 1)), Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.WeekId == 200)), Times.Never);
        _mockWeeks.Verify(w => w.GetBySeasonIdAsync(6), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.Message.Contains("Jornada 3")),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessDailyReminders_QuinielaSinSeasonId_ConservaTodasLasTemporadasDeLaLiga()
    {
        // ARRANGE: SeasonId null = comportamiento anterior (todas las temporadas activas de la liga)
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Legada" };
        var seasonA = new Season { Id = 5, LeagueId = 10, Active = true };
        var seasonB = new Season { Id = 6, LeagueId = 10, Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { seasonA, seasonB });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { new() { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "PUBLISHED", Active = true } });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(6)).ReturnsAsync(new List<Week> { new() { Id = 200, SeasonId = 6, WeekNumber = 3, Status = "PUBLISHED", Active = true } });

        var service = CreateService();

        // ACT
        await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        _mockWeeks.Verify(w => w.GetBySeasonIdAsync(5), Times.AtLeastOnce);
        _mockWeeks.Verify(w => w.GetBySeasonIdAsync(6), Times.AtLeastOnce);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.WeekId == 100)), Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.WeekId == 200)), Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_QuinielaArchivada_NoEnviaRecordatorios()
    {
        // ARRANGE: quiniela archivada (SPEC-020) aunque siga marcada IsActive y tenga jornada publicada
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var archived = new Quiniela { Id = 1, LeagueId = 10, Name = "Apertura archivada", SeasonId = 5, ArchivedAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc) };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "PUBLISHED", Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { archived });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        Assert.Equal(0, count);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockLogs.Verify(l => l.InsertAsync(It.IsAny<PushNotificationLog>()), Times.Never);
    }

    [Fact]
    public async Task ProcessDailyReminders_OnTuesdayAfter11AM_ShouldSendReminderOnlyToMembersWithIncompletePicks()
    {
        // ARRANGE: Martes a las 11:30 hora de México (CST = UTC-6 -> 17:30 UTC)
        // 2026-09-29 es Martes.
        var tuesdayUtc = new DateTime(2026, 9, 29, 17, 30, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week
        {
            Id = 100,
            SeasonId = 5,
            WeekNumber = 8,
            Status = "PUBLISHED",
            FirstGameUtc = tuesdayUtc.AddDays(3), // Arranca el viernes
            Active = true
        };

        var match1 = new DbMatch { Id = 10, WeekId = 100, DateUtc = tuesdayUtc.AddDays(3) };
        var match2 = new DbMatch { Id = 11, WeekId = 100, DateUtc = tuesdayUtc.AddDays(3) };

        var memberCompleted = new QuinielaMember { Id = 101, UserId = 201, QuinielaId = 1, Active = true };
        var memberIncomplete = new QuinielaMember { Id = 102, UserId = 202, QuinielaId = 1, Active = true };

        // Miembro 101 tiene ambos picks
        var pick1 = new Pick { MemberId = 101, MatchId = 10, QuinielaId = 1 };
        var pick2 = new Pick { MemberId = 101, MatchId = 11, QuinielaId = 1 };
        // Miembro 102 solo tiene 1 pick de 2
        var pick3 = new Pick { MemberId = 102, MatchId = 10, QuinielaId = 1 };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match1, match2 });
        _mockMembers.Setup(m => m.GetMembersAsync(1)).ReturnsAsync(new List<QuinielaMember> { memberCompleted, memberIncomplete });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(1, 100)).ReturnsAsync(new List<Pick> { pick1, pick2, pick3 });

        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("INCOMPLETE_PICKS_REMINDER", 100, 1, 202, "2026-09-29", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(tuesdayUtc);

        // ASSERT: Solo se le debió enviar al miembro con picks incompletos (User 202), NUNCA al 201
        Assert.Equal(1, count);
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                r.UserId == 202 &&
                r.QuinielaId == 1 &&
                r.Content.Category == NotificationCategories.Deadline &&
                r.Content.GroupKey == "DEADLINE_INCOMPLETE:w100:2026-09-29:q1" &&
                r.Content.Title.Contains("Completa tu quiniela") &&
                r.Content.Message.Contains("1 pronóstico(s) pendientes")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.UserId == 201),
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessDailyReminders_WhenIncompleteReminderAlreadySentToday_ShouldNotSendDuplicate()
    {
        // ARRANGE: Martes 11:30
        var tuesdayUtc = new DateTime(2026, 9, 29, 17, 30, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "PUBLISHED", Active = true };
        var match = new DbMatch { Id = 10, WeekId = 100, DateUtc = tuesdayUtc.AddDays(2) };
        var member = new QuinielaMember { Id = 102, UserId = 202, QuinielaId = 1, Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockMembers.Setup(m => m.GetMembersAsync(1)).ReturnsAsync(new List<QuinielaMember> { member });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(1, 100)).ReturnsAsync(new List<Pick>()); // 0 picks

        // Ya fue enviado hoy
        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("INCOMPLETE_PICKS_REMINDER", 100, 1, 202, "2026-09-29", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(tuesdayUtc);

        // ASSERT: 0 notificaciones enviadas
        Assert.Equal(0, count);
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessDailyReminders_OnMatchdayAfter1030AM_ShouldSendMorningRoundup()
    {
        // ARRANGE: Sábado a las 10:45 AM en hora México (16:45 UTC)
        // 2026-10-03 es Sábado.
        var saturdayUtc = new DateTime(2026, 10, 3, 16, 45, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "LOCKED", Active = true };

        // Partido hoy sábado a las 19:00 hora de México (01:00 UTC del domingo)
        // Nota: en UTC es 2026-10-04 01:00, pero en CST es 2026-10-03 19:00 (hoy!)
        var matchSaturday = new DbMatch
        {
            Id = 50,
            WeekId = 100,
            DateUtc = new DateTime(2026, 10, 4, 1, 0, 0, DateTimeKind.Utc),
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" }
        };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { matchSaturday });

        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("MATCHDAY_MORNING_ROUNDUP", 100, 1, null, "2026-10-03", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(saturdayUtc);

        // ASSERT: Se envió la cartelera del día
        Assert.True(count > 0);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Category == NotificationCategories.Roundup &&
                b.Content.GroupKey == "ROUNDUP:2026-10-03:w100" &&
                b.Content.Title.Contains("Sábado de fútbol") &&
                b.Content.Message.Contains("AME vs CHI")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "MATCHDAY_MORNING_ROUNDUP" &&
            log.WeekId == 100 &&
            log.QuinielaId == 1 &&
            log.DateLocal == "2026-10-03")),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_DosLigasConPartidosHoy_CadaQuinielaRecibeSoloLosPartidosDeSuJornada()
    {
        // ARRANGE: Sábado 10:45 hora de México. Liga MX (quiniela 1, jornada 100) y NFL (quiniela 2,
        // jornada 200) juegan hoy. Cada quiniela debe recibir SOLO los partidos de su propia jornada.
        var saturdayUtc = new DateTime(2026, 10, 3, 16, 45, 0, DateTimeKind.Utc);

        var quinielaMx = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela MX", Active = true };
        var quinielaNfl = new Quiniela { Id = 2, LeagueId = 20, Name = "Quiniela NFL", Active = true };
        var seasonMx = new Season { Id = 5, LeagueId = 10, Active = true };
        var seasonNfl = new Season { Id = 6, LeagueId = 20, Active = true };
        var weekMx = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "LOCKED", Active = true };
        var weekNfl = new Week { Id = 200, SeasonId = 6, WeekNumber = 3, Status = "LOCKED", Active = true };
        var matchMx = new DbMatch
        {
            Id = 50,
            WeekId = 100,
            DateUtc = new DateTime(2026, 10, 4, 1, 0, 0, DateTimeKind.Utc), // 19:00 hora de México de hoy
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" }
        };
        var matchNfl = new DbMatch
        {
            Id = 60,
            WeekId = 200,
            DateUtc = new DateTime(2026, 10, 4, 0, 20, 0, DateTimeKind.Utc), // 18:20 hora de México de hoy
            HomeTeam = new Team { Name = "Kansas City Chiefs" },
            AwayTeam = new Team { Name = "Las Vegas Raiders" }
        };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quinielaMx, quinielaNfl });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { seasonMx, seasonNfl });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { weekMx });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(6)).ReturnsAsync(new List<Week> { weekNfl });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { matchMx });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(200)).ReturnsAsync(new List<DbMatch> { matchNfl });
        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("MATCHDAY_MORNING_ROUNDUP", 100, 1, null, "2026-10-03", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("MATCHDAY_MORNING_ROUNDUP", 200, 2, null, "2026-10-03", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        await service.ProcessDailyRemindersAsync(saturdayUtc);

        // ASSERT: un broadcast por jornada; cada uno lleva solo su quiniela y sus partidos
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.Content.GroupKey == "ROUNDUP:2026-10-03:w100" &&
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Message.Contains("AME vs CHI") &&
                !b.Content.Message.Contains("Chiefs") &&
                b.Content.Url == "/fixtures?weekId=100"),
            It.IsAny<CancellationToken>()),
            Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.Content.GroupKey == "ROUNDUP:2026-10-03:w200" &&
                b.QuinielaIds.SequenceEqual(new[] { 2 }) &&
                b.Content.Message.Contains("Kansas City Chiefs vs Las Vegas Raiders") &&
                !b.Content.Message.Contains("AME") &&
                b.Content.Url == "/fixtures?weekId=200"),
            It.IsAny<CancellationToken>()),
            Times.Once);

        // El log de idempotencia sigue siendo uno por (jornada, quiniela) con el nombre real de la quiniela
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "MATCHDAY_MORNING_ROUNDUP" &&
            log.WeekId == 100 &&
            log.QuinielaId == 1 &&
            log.Message.Contains("Quiniela MX"))),
            Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "MATCHDAY_MORNING_ROUNDUP" &&
            log.WeekId == 200 &&
            log.QuinielaId == 2 &&
            log.Message.Contains("Quiniela NFL"))),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_DosJornadas_FallaElDespachoDeUna_LaOtraSeEnviaYSoloSeLogueaLaEnviada()
    {
        // ARRANGE: mismo escenario de sábado con Liga MX (jornada 100) y NFL (jornada 200). El despacho de la
        // jornada 100 lanza; la jornada 200 debe seguir su curso, guardar su log y el ciclo debe completar.
        var saturdayUtc = new DateTime(2026, 10, 3, 16, 45, 0, DateTimeKind.Utc);

        var quinielaMx = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela MX", Active = true };
        var quinielaNfl = new Quiniela { Id = 2, LeagueId = 20, Name = "Quiniela NFL", Active = true };
        var seasonMx = new Season { Id = 5, LeagueId = 10, Active = true };
        var seasonNfl = new Season { Id = 6, LeagueId = 20, Active = true };
        var weekMx = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "LOCKED", Active = true };
        var weekNfl = new Week { Id = 200, SeasonId = 6, WeekNumber = 3, Status = "LOCKED", Active = true };
        var matchMx = new DbMatch
        {
            Id = 50,
            WeekId = 100,
            DateUtc = new DateTime(2026, 10, 4, 1, 0, 0, DateTimeKind.Utc),
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" }
        };
        var matchNfl = new DbMatch
        {
            Id = 60,
            WeekId = 200,
            DateUtc = new DateTime(2026, 10, 4, 0, 20, 0, DateTimeKind.Utc),
            HomeTeam = new Team { Name = "Kansas City Chiefs" },
            AwayTeam = new Team { Name = "Las Vegas Raiders" }
        };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quinielaMx, quinielaNfl });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { seasonMx, seasonNfl });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { weekMx });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(6)).ReturnsAsync(new List<Week> { weekNfl });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { matchMx });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(200)).ReturnsAsync(new List<DbMatch> { matchNfl });
        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("MATCHDAY_MORNING_ROUNDUP", 100, 1, null, "2026-10-03", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("MATCHDAY_MORNING_ROUNDUP", 200, 2, null, "2026-10-03", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // El despacho de la jornada 100 falla; el de la 200 usa el resumen por defecto del Arrange.
        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(
                It.Is<NotificationBroadcast>(b => b.Content.GroupKey == "ROUNDUP:2026-10-03:w100"),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("fallo simulado del despacho"));

        var service = CreateService();

        // ACT
        var sent = await service.ProcessDailyRemindersAsync(saturdayUtc);

        // ASSERT: la jornada 200 se despacha y se registra; la 100 no deja log (se reintenta en el siguiente ciclo)
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.Content.GroupKey == "ROUNDUP:2026-10-03:w200" &&
                b.QuinielaIds.SequenceEqual(new[] { 2 })),
            It.IsAny<CancellationToken>()),
            Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "MATCHDAY_MORNING_ROUNDUP" && log.WeekId == 200 && log.QuinielaId == 2)),
            Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "MATCHDAY_MORNING_ROUNDUP" && log.WeekId == 100)),
            Times.Never);
        _mockUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        sent.Should().Be(1); // solo la jornada despachada cuenta
    }

    [Fact]
    public async Task ProcessDailyReminders_OneHourBeforeKickoff_ShouldSendLastHourAlertToMembersWithIncompletePicks()
    {
        // ARRANGE: Viernes a las 18:00 hora de México (00:00 UTC del sábado)
        // El primer partido arranca a las 19:00 hora de México (01:00 UTC del sábado) -> Falta exactamente 1 hora (60 min)
        var fridaySimulatedUtc = new DateTime(2026, 9, 26, 0, 0, 0, DateTimeKind.Utc);
        var matchKickoffUtc = new DateTime(2026, 9, 26, 1, 0, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 10, Status = "PUBLISHED", FirstGameUtc = matchKickoffUtc, Active = true };

        var match1 = new DbMatch
        {
            Id = 50,
            WeekId = 100,
            DateUtc = matchKickoffUtc,
            HomeTeam = new Team { Name = "Puebla", Abbreviation = "PUE" },
            AwayTeam = new Team { Name = "Monterrey", Abbreviation = "MTY" }
        };
        var match2 = new DbMatch
        {
            Id = 51,
            WeekId = 100,
            DateUtc = matchKickoffUtc.AddHours(2),
            HomeTeam = new Team { Name = "Tijuana", Abbreviation = "TIJ" },
            AwayTeam = new Team { Name = "Atlas", Abbreviation = "ATS" }
        };

        var memberIncomplete = new QuinielaMember { Id = 10, QuinielaId = 1, UserId = 100, Active = true };
        var memberComplete = new QuinielaMember { Id = 11, QuinielaId = 1, UserId = 101, Active = true };

        var completePicks = new List<Pick>
        {
            new() { Id = 1, MemberId = 11, MatchId = 50, PickAbbr = "PUE" },
            new() { Id = 2, MemberId = 11, MatchId = 51, PickAbbr = "ATS" }
        };
        var incompletePicks = new List<Pick>
        {
            new() { Id = 3, MemberId = 10, MatchId = 50, PickAbbr = "PUE" }
            // Le falta match 51
        };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match1, match2 });
        _mockMembers.Setup(m => m.GetMembersAsync(1)).ReturnsAsync(new List<QuinielaMember> { memberIncomplete, memberComplete });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(1, 100)).ReturnsAsync(completePicks.Concat(incompletePicks).ToList());

        // Aseguramos que la cartelera de la mañana (10:30) ya se haya enviado para aislar la regla de 1 hora
        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("MATCHDAY_MORNING_ROUNDUP", 100, 1, null, "2026-09-25", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mockLogs.Setup(l => l.HasNotificationBeenSentTodayAsync("LAST_HOUR_PICKS_REMINDER", 100, 1, 100, "2026-09-25", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(fridaySimulatedUtc);

        // ASSERT
        Assert.True(count > 0);
        // Debe enviar alerta de última hora solo a User 100 (incompleto)
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                r.UserId == 100 &&
                r.QuinielaId == 1 &&
                r.Content.Category == NotificationCategories.Deadline &&
                r.Content.GroupKey == "DEADLINE_LASTHOUR:w100:2026-09-25:q1" &&
                r.Content.Title.Contains("1 hora para el silbatazo") &&
                r.Content.Message.Contains("sin responder")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        // Debe enviar aviso de disfrute a User 101 (completo)
        _mockDispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r =>
                r.UserId == 101 &&
                r.Content.Title.Contains("1 hora para el silbatazo") &&
                r.Content.Message.Contains("están listos")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        // Debe registrar en PushNotificationLogs para ambos
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "LAST_HOUR_PICKS_REMINDER" &&
            log.UserId == 100 &&
            log.WeekId == 100 &&
            log.QuinielaId == 1)),
            Times.Once);

        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "LAST_HOUR_PICKS_REMINDER" &&
            log.UserId == 101 &&
            log.WeekId == 100 &&
            log.QuinielaId == 1)),
            Times.Once);
    }

    [Theory]
    [InlineData(2026, 11, 24, 16, 0, true)]  // Martes 10:00 CST: el campo se sembró de madrugada y el aviso debe salir
    [InlineData(2026, 11, 24, 15, 0, true)]  // Martes 09:00 CST: inicio de la ventana
    [InlineData(2026, 11, 24, 14, 59, false)] // Martes 08:59 CST: antes de la ventana
    [InlineData(2026, 11, 25, 3, 0, false)]  // Martes 21:00 CST: fin de la ventana (exclusivo)
    public async Task ProcessDailyReminders_LiguillaSeededAnyDay_SendsAnnouncementOnlyInsideWindow(
        int year, int month, int day, int hourUtc, int minuteUtc, bool shouldSend)
    {
        // ARRANGE: fase regular terminada y campo sembrado (fixture por defecto), pero NO es lunes
        var nowUtc = new DateTime(year, month, day, hourUtc, minuteUtc, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague(FmfLiguillaFormatCode);
        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _mockDispatcher.Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 5));

        var service = CreateService();

        // ACT
        await service.ProcessDailyRemindersAsync(nowUtc);

        // ASSERT
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.QuinielaIds.Contains(1) && b.Content.Url == "/liguilla"),
            It.IsAny<CancellationToken>()),
            shouldSend ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task ProcessDailyReminders_OnMondayAfterNoon_WhenRegularSeasonFinished_ShouldSendLiguillaAnnouncement()
    {
        // ARRANGE: Lunes a las 13:00 CST (19:00 UTC)
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };

        // Todas las semanas 1..17 están SCORED
        var weeks = Enumerable.Range(1, 17).Select(i => new Week
        {
            Id = 100 + i,
            SeasonId = 5,
            WeekNumber = i,
            Status = "SCORED",
            Active = true
        }).ToList();

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(weeks);

        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        Assert.True(count > 0);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:liguilla:q1" &&
                b.Content.Title.Contains("Pick'em") &&
                b.Content.Url == "/liguilla"),
            It.IsAny<CancellationToken>()),
            Times.Once);

        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "LIGUILLA_ANNOUNCED" &&
            log.WeekId == 117 && // FK a Weeks: la última jornada regular (Id 100 + 17), nunca 0
            log.QuinielaId == 1)),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_LigaFmfLiguilla_ShouldSendExactLigaMxCopy()
    {
        // ARRANGE: Lunes 13:00 CST con la fase regular de Liga MX ya calificada
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague("FMF_LIGUILLA");

        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT: el copy de Liga MX no cambia ni un carácter; categoría y clave de la Liguilla fijadas
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.Content.Title == "🏆 ¡Arrancó la Liguilla! Arma tu Pick'em" &&
                b.Content.Message == "La fase regular terminó y ya están los equipos que pelean por el título. Ahora te toca a ti: en el Pick'em eliges quién avanza en cada llave hasta coronar al campeón de Quiniela Amigos. ¡Hazlo antes de que ruede el balón y demuestra que lo viste venir! ⚽" &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:liguilla:q1"),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_LigaNhlBestOf7_ShouldAnnouncePlayoffs()
    {
        // ARRANGE: Lunes 13:00 CST con la temporada regular ya calificada en una liga de playoffs NHL
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague("NHL_BEST_OF_7");

        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        count.Should().Be(1);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:liguilla:q1" &&
                b.Content.Title.Contains("Playoffs") &&
                b.Content.Url == "/liguilla"),
            It.IsAny<CancellationToken>()),
            Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.NotificationType == "LIGUILLA_ANNOUNCED")),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_LigaNflReseededSingleGame_ShouldAnnouncePlayoffs()
    {
        // ARRANGE: Lunes 13:00 CST con la temporada regular ya calificada en una liga de playoffs NFL
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague("NFL_RESEEDED_SINGLE_GAME");

        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        count.Should().Be(1);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:liguilla:q1" &&
                b.Content.Title.Contains("Playoffs") &&
                b.Content.Message.Contains("temporada regular")),
            It.IsAny<CancellationToken>()),
            Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.NotificationType == "LIGUILLA_ANNOUNCED")),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_LigaUefaTwoLeg_ShouldAnnounceOctavosDeFinal()
    {
        // ARRANGE: Lunes 13:00 CST con la fase regular ya calificada en una liga de eliminatoria a dos vueltas
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague("UEFA_TWO_LEG");

        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        count.Should().Be(1);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:liguilla:q1" &&
                b.Content.Title.Contains("Octavos de Final") &&
                b.Content.Url == "/liguilla"),
            It.IsAny<CancellationToken>()),
            Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.NotificationType == "LIGUILLA_ANNOUNCED")),
            Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_LigaSinFormatoDeEliminatoria_ShouldNotAnnounceAnything()
    {
        // ARRANGE: Lunes 13:00 CST, fase regular terminada, pero la liga no tiene formato de Pick'em
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague(null);

        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        count.Should().Be(0);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.NotificationType == "LIGUILLA_ANNOUNCED")), Times.Never);
    }

    [Fact]
    public async Task ProcessDailyReminders_WhenWeeksScoredButFieldNotSeeded_ShouldNotAnnounceNorMarkAsSent()
    {
        // Arrange: Lunes 13:00 CST, semanas SCORED pero ESPN aun no publica los cruces (nodos sin equipos)
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague("NHL_BEST_OF_7");
        ArrangeSeasonNodes(new List<LiguillaNode>());
        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var service = CreateService();

        // Act
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // Assert
        count.Should().Be(0);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.NotificationType == "LIGUILLA_ANNOUNCED")), Times.Never);
    }

    [Fact]
    public async Task ProcessDailyReminders_WhenLeagueHasQuinielaButNoKnockoutFormat_ShouldLogWarning()
    {
        // Arrange
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague(null);
        var service = CreateService();

        // Act
        await service.ProcessDailyRemindersAsync(mondayUtc);

        // Assert
        _mockLogger.Verify(l => l.LogWarning(It.IsAny<string>(), It.IsAny<object[]>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessDailyReminders_WhenLiguillaAnnouncementAlreadySent_ShouldNotSendDuplicate()
    {
        // ARRANGE: Lunes 13:00 CST, fase regular terminada, pero el anuncio ya se envió antes
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);
        ArrangeFinishedRegularSeasonForLeague("FMF_LIGUILLA");

        _mockLogs.Setup(l => l.HasLiguillaAnnouncementBeenSentAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT
        count.Should().Be(0);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockLogs.Verify(l => l.InsertAsync(It.IsAny<PushNotificationLog>()), Times.Never);
    }

    [Fact]
    public async Task ProcessDailyReminders_OnMondayConLigaPandaScore_NoAnunciaLiguillaPeroConservaElAvisoDeJornada()
    {
        // ARRANGE: Lunes a las 13:00 CST (19:00 UTC). La liga de LoL no tiene tope fijo de jornadas
        // regulares: las 29 primeras están SCORED y la 30 está abierta. Con el tope fijo de 17 se
        // anunciaría "Llegó la Liguilla" por error (SPEC-028).
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela LCK", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true, Name = "LCK 2026" };
        var league = new League
        {
            Id = 10,
            Code = "lck",
            Name = "LCK",
            Provider = "PANDASCORE",
            EspnApiPath = string.Empty,
            WeeksCount = 17
        };

        var weeks = Enumerable.Range(1, 30).Select(i => new Week
        {
            Id = 100 + i,
            SeasonId = 5,
            WeekNumber = i,
            Status = i == 30 ? "PUBLISHED" : "SCORED",
            Active = true
        }).ToList();

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockLeagues.Setup(l => l.GetAsync(10)).ReturnsAsync(league);
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(weeks);
        _mockMatches.Setup(m => m.GetByWeekIdAsync(130)).ReturnsAsync(new List<DbMatch>());

        _mockLogs.Setup(l => l.HasWeekOpenedBeenSentAsync(130, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT: se conserva el aviso normal de jornada (J30), pero nunca el de Liguilla
        Assert.Equal(1, count);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w130" &&
                b.Content.Title.Contains("Jornada 30")),
            It.IsAny<CancellationToken>()),
            Times.Once);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.Url == "/liguilla"),
            It.IsAny<CancellationToken>()),
            Times.Never);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log => log.NotificationType == "LIGUILLA_ANNOUNCED")), Times.Never);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "WEEK_OPENED" && log.WeekId == 130)), Times.Once);
    }

    [Fact]
    public async Task ProcessDailyReminders_AperturaDeJornada_MensajeDespachadoConTokenQuinielasYLogConNombreReal()
    {
        // ARRANGE: Lunes 13:00 CST (SPEC-030): el contenido despachado lleva el token literal
        // {quinielas} para que el dispatcher consolide los nombres por usuario; el log histórico
        // de PushNotificationLogs conserva el texto con el nombre real de la quiniela.
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var quiniela = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "PUBLISHED", Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockLogs.Setup(l => l.HasWeekOpenedBeenSentAsync(100, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT: el contenido despachado usa el token literal {quinielas}, no el nombre de la quiniela.
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.Content.GroupKey == "WEEK_OPEN:w100" &&
                b.Content.Message.Contains("{quinielas}") &&
                !b.Content.Message.Contains("Quiniela Amigos")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        // ASSERT: el log de idempotencia conserva el nombre real (no el token).
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "WEEK_OPENED" &&
            log.Message.Contains("Quiniela Amigos") &&
            !log.Message.Contains("{quinielas}"))),
            Times.Once);
    }

    // ------------------------------------------------- SPEC-030 (defecto 1): claves por quiniela y consolidación

    [Fact]
    public async Task ProcessDailyReminders_OnMonday_MismaJornadaEnDosQuinielas_UnSoloBroadcastConAmbas()
    {
        // ARRANGE: Lunes 13:00 CST; la Jornada 8 está publicada en dos quinielas de la misma liga.
        // SPEC-030 (spec 3.5): una apertura = UN broadcast por jornada con todas sus quinielas.
        var mondayUtc = new DateTime(2026, 9, 28, 19, 0, 0, DateTimeKind.Utc);

        var quinielaA = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var quinielaB = new Quiniela { Id = 2, LeagueId = 10, Name = "Quiniela Trabajo", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "PUBLISHED", Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quinielaA, quinielaB });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockLogs.Setup(l => l.HasWeekOpenedBeenSentAsync(100, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // ACT
        var count = await service.ProcessDailyRemindersAsync(mondayUtc);

        // ASSERT: UN broadcast por jornada con las dos quinielas y la GroupKey WEEK_OPEN:w{weekId}
        // compartida con week_published (no se dobla el aviso de apertura); el log de idempotencia
        // sigue siendo uno por (jornada, quiniela).
        Assert.Equal(2, count);
        _mockDispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b =>
                b.QuinielaIds.SequenceEqual(new[] { 1, 2 }) &&
                b.Content.Category == NotificationCategories.WeekOpen &&
                b.Content.GroupKey == "WEEK_OPEN:w100"),
            It.IsAny<CancellationToken>()),
            Times.Once);

        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "WEEK_OPENED" && log.WeekId == 100 && log.QuinielaId == 1)), Times.Once);
        _mockLogs.Verify(l => l.InsertAsync(It.Is<PushNotificationLog>(log =>
            log.NotificationType == "WEEK_OPENED" && log.WeekId == 100 && log.QuinielaId == 2)), Times.Once);
    }

    /// <summary>
    /// Dispatcher REAL en modo On sobre el mismo IUnitOfWork del productor, con una bandeja que
    /// recuerda lo insertado: ExistsGroupAsync refleja las GroupKeys ya despachadas, así la cadena
    /// productor → dispatcher se prueba sin mockear justo lo que se quiere probar (defecto 1).
    /// El reloj se fija al instante simulado del ciclo para que la política no dependa de la hora
    /// real en que corra la prueba.
    /// </summary>
    private (NotificationDispatcher Dispatcher,
        List<(int UserId, PushNotificationPayload Payload)> Sent,
        List<NotificationInboxItem> Inserted) CreateOnDispatcher(
        DateTime simulatedNowUtc,
        params (int UserId, int QuinielaId, string Level)[] levels)
    {
        var config = new Mock<IConfiguration>();
        config.Setup(c => c["Notifications:Policy:Mode"]).Returns("On");

        var preferences = new Mock<INotificationPreferenceRepository>();
        preferences
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<int> ids, CancellationToken _) => (IReadOnlyList<NotificationPreference>)ids
                .Select(id => new NotificationPreference { UserId = id, Active = true })
                .ToList());

        var settings = new Mock<IQuinielaNotificationSettingRepository>();
        settings
            .Setup(r => r.GetByUserIdsAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<int> _, CancellationToken _) => (IReadOnlyList<QuinielaNotificationSetting>)levels
                .Select(row => new QuinielaNotificationSetting
                {
                    UserId = row.UserId,
                    QuinielaId = row.QuinielaId,
                    Level = row.Level,
                    Active = true
                })
                .ToList());

        var inserted = new List<NotificationInboxItem>();
        var inboxKeys = new HashSet<string>();
        var inbox = new Mock<INotificationInboxRepository>();
        inbox.Setup(r => r.ExistsGroupAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int userId, string groupKey, CancellationToken _) => inboxKeys.Contains($"{userId}|{groupKey}"));
        inbox.Setup(r => r.InsertAsync(It.IsAny<NotificationInboxItem>()))
            .Callback<NotificationInboxItem>(item =>
            {
                inserted.Add(item);
                inboxKeys.Add($"{item.UserId}|{item.GroupKey}");
            })
            .ReturnsAsync(true);
        inbox.Setup(r => r.CountPushedTodayAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        inbox.Setup(r => r.GetLastPushedUtcAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTime?)null);

        var subscriptions = new Mock<IPushSubscriptionRepository>();
        subscriptions.Setup(r => r.GetActiveSubscriptionsByUserAsync(It.IsAny<int>()))
            .ReturnsAsync(new List<PushSubscription> { new() { Active = true } });

        _mockUow.Setup(u => u.NotificationPreferences).Returns(preferences.Object);
        _mockUow.Setup(u => u.QuinielaNotificationSettings).Returns(settings.Object);
        _mockUow.Setup(u => u.NotificationInbox).Returns(inbox.Object);
        _mockUow.Setup(u => u.PushSubscriptions).Returns(subscriptions.Object);
        _mockUow.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var webPush = new Mock<IWebPushNotificationService>();
        var sent = new List<(int UserId, PushNotificationPayload Payload)>();
        webPush
            .Setup(w => w.SendNotificationToUserAsync(It.IsAny<int>(), It.IsAny<PushNotificationPayload>(), It.IsAny<CancellationToken>()))
            .Callback<int, PushNotificationPayload, CancellationToken>((userId, payload, _) => sent.Add((userId, payload)))
            .ReturnsAsync(2);

        var dispatcher = new NotificationDispatcher(
            _mockUow.Object,
            webPush.Object,
            config.Object,
            new Mock<IAppLogger<NotificationDispatcher>>().Object,
            () => simulatedNowUtc);

        return (dispatcher, sent, inserted);
    }

    private QuinielaReminderApplication CreateServiceWith(INotificationDispatcher dispatcher) =>
        new(_mockUow.Object, dispatcher, _mockLogger.Object, new KnockoutStrategyResolver(new IKnockoutFormatStrategy[]
        {
            new FmfLiguillaStrategy(), new NhlBestOfSevenStrategy(), new NflReseededStrategy(), new UefaTwoLegStrategy()
        }));

    [Fact]
    public async Task ProcessDailyReminders_UsuarioEnDosQuinielas_RecibeAvisoDePicksIncompletosPorCadaQuiniela()
    {
        // ARRANGE: Martes 11:30 CST; el usuario 202 está en dos quinielas de la misma liga con la
        // misma jornada publicada y sin picks en ninguna. Con la clave antigua (sin quiniela) la
        // primera quiniela consumía la GroupKey y la segunda perdía su aviso crítico.
        var tuesdayUtc = new DateTime(2026, 9, 29, 17, 30, 0, DateTimeKind.Utc);

        var quinielaA = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var quinielaB = new Quiniela { Id = 2, LeagueId = 10, Name = "Quiniela Trabajo", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week
        {
            Id = 100,
            SeasonId = 5,
            WeekNumber = 8,
            Status = "PUBLISHED",
            FirstGameUtc = tuesdayUtc.AddDays(3),
            Active = true
        };
        var match = new DbMatch { Id = 10, WeekId = 100, DateUtc = tuesdayUtc.AddDays(3) };
        var memberA = new QuinielaMember { Id = 102, UserId = 202, QuinielaId = 1, Active = true };
        var memberB = new QuinielaMember { Id = 103, UserId = 202, QuinielaId = 2, Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quinielaA, quinielaB });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockMembers.Setup(m => m.GetMembersAsync(1)).ReturnsAsync(new List<QuinielaMember> { memberA });
        _mockMembers.Setup(m => m.GetMembersAsync(2)).ReturnsAsync(new List<QuinielaMember> { memberB });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(1, 100)).ReturnsAsync(new List<Pick>());
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(2, 100)).ReturnsAsync(new List<Pick>());

        var (dispatcher, sent, inserted) = CreateOnDispatcher(tuesdayUtc);
        var service = CreateServiceWith(dispatcher);

        // ACT
        await service.ProcessDailyRemindersAsync(tuesdayUtc);

        // ASSERT: un aviso por quiniela con clave por quiniela; ninguno consume al otro.
        sent.Where(s => s.UserId == 202).Should().HaveCount(2);
        inserted.Should().Contain(i =>
            i.UserId == 202 &&
            i.GroupKey == "DEADLINE_INCOMPLETE:w100:2026-09-29:q1" &&
            i.PushState == NotificationPushStates.Sent);
        inserted.Should().Contain(i =>
            i.UserId == 202 &&
            i.GroupKey == "DEADLINE_INCOMPLETE:w100:2026-09-29:q2" &&
            i.PushState == NotificationPushStates.Sent);
    }

    [Fact]
    public async Task ProcessDailyReminders_QuinielaSilenciada_NoConsumeElAvisoCriticoDeLaOtraQuiniela()
    {
        // ARRANGE: igual que el caso anterior, pero la quiniela 1 (que se procesa primero) está en
        // MUTED para el usuario y la 2 en ALL: el INBOX_ONLY de la silenciada no puede reclamar la
        // clave y dejar sin aviso crítico a la otra.
        var tuesdayUtc = new DateTime(2026, 9, 29, 17, 30, 0, DateTimeKind.Utc);

        var quinielaA = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var quinielaB = new Quiniela { Id = 2, LeagueId = 10, Name = "Quiniela Trabajo", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week
        {
            Id = 100,
            SeasonId = 5,
            WeekNumber = 8,
            Status = "PUBLISHED",
            FirstGameUtc = tuesdayUtc.AddDays(3),
            Active = true
        };
        var match = new DbMatch { Id = 10, WeekId = 100, DateUtc = tuesdayUtc.AddDays(3) };
        var memberA = new QuinielaMember { Id = 102, UserId = 202, QuinielaId = 1, Active = true };
        var memberB = new QuinielaMember { Id = 103, UserId = 202, QuinielaId = 2, Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quinielaA, quinielaB });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockMembers.Setup(m => m.GetMembersAsync(1)).ReturnsAsync(new List<QuinielaMember> { memberA });
        _mockMembers.Setup(m => m.GetMembersAsync(2)).ReturnsAsync(new List<QuinielaMember> { memberB });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(1, 100)).ReturnsAsync(new List<Pick>());
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(2, 100)).ReturnsAsync(new List<Pick>());

        var (dispatcher, sent, inserted) = CreateOnDispatcher(tuesdayUtc, (202, 1, QuinielaNotificationLevels.Muted));
        var service = CreateServiceWith(dispatcher);

        // ACT
        await service.ProcessDailyRemindersAsync(tuesdayUtc);

        // ASSERT: solo la quiniela ALL empuja; la MUTED queda en bandeja con su razón y sin
        // bloquear el aviso de la otra.
        sent.Where(s => s.UserId == 202).Should().ContainSingle();
        sent.Should().OnlyContain(s => s.Payload.Tag == "DEADLINE_INCOMPLETE:w100:2026-09-29:q2");
        inserted.Should().Contain(i =>
            i.UserId == 202 &&
            i.GroupKey == "DEADLINE_INCOMPLETE:w100:2026-09-29:q1" &&
            i.PushState == NotificationPushStates.InboxOnly &&
            i.DecisionReason == NotificationDecisionReasons.QuinielaMuted);
        inserted.Should().Contain(i =>
            i.UserId == 202 &&
            i.GroupKey == "DEADLINE_INCOMPLETE:w100:2026-09-29:q2" &&
            i.PushState == NotificationPushStates.Sent);
    }

    [Fact]
    public async Task ProcessDailyReminders_UsuarioEnDosQuinielas_RecibeUltimaHoraPorCadaQuiniela()
    {
        // ARRANGE: Viernes 18:00 hora de México (00:00 UTC del sábado); el primer partido arranca a
        // las 19:00 (01:00 UTC): dentro de la ventana de última hora para ambas quinielas.
        var fridayUtc = new DateTime(2026, 9, 26, 0, 0, 0, DateTimeKind.Utc);
        var kickoffUtc = new DateTime(2026, 9, 26, 1, 0, 0, DateTimeKind.Utc);

        var quinielaA = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var quinielaB = new Quiniela { Id = 2, LeagueId = 10, Name = "Quiniela Trabajo", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week
        {
            Id = 100,
            SeasonId = 5,
            WeekNumber = 10,
            Status = "PUBLISHED",
            FirstGameUtc = kickoffUtc,
            Active = true
        };
        var match = new DbMatch
        {
            Id = 50,
            WeekId = 100,
            DateUtc = kickoffUtc,
            HomeTeam = new Team { Name = "Puebla", Abbreviation = "PUE" },
            AwayTeam = new Team { Name = "Monterrey", Abbreviation = "MTY" }
        };
        var memberA = new QuinielaMember { Id = 102, UserId = 202, QuinielaId = 1, Active = true };
        var memberB = new QuinielaMember { Id = 103, UserId = 202, QuinielaId = 2, Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quinielaA, quinielaB });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockMembers.Setup(m => m.GetMembersAsync(1)).ReturnsAsync(new List<QuinielaMember> { memberA });
        _mockMembers.Setup(m => m.GetMembersAsync(2)).ReturnsAsync(new List<QuinielaMember> { memberB });
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(1, 100)).ReturnsAsync(new List<Pick>());
        _mockPicks.Setup(p => p.GetAllPicksForWeekAsync(2, 100)).ReturnsAsync(new List<Pick>());

        var (dispatcher, sent, inserted) = CreateOnDispatcher(fridayUtc);
        var service = CreateServiceWith(dispatcher);

        // ACT
        await service.ProcessDailyRemindersAsync(fridayUtc);

        // ASSERT: la alerta de última hora (crítica) llega por cada quiniela con su propia clave.
        var lastHour = sent.Where(s => s.UserId == 202 && s.Payload.Tag != null && s.Payload.Tag.StartsWith("DEADLINE_LASTHOUR:"));
        lastHour.Should().HaveCount(2);
        inserted.Should().Contain(i =>
            i.GroupKey == "DEADLINE_LASTHOUR:w100:2026-09-25:q1" &&
            i.PushState == NotificationPushStates.Sent);
        inserted.Should().Contain(i =>
            i.GroupKey == "DEADLINE_LASTHOUR:w100:2026-09-25:q2" &&
            i.PushState == NotificationPushStates.Sent);
    }

    [Fact]
    public async Task ProcessDailyReminders_CarteleraConDosQuinielasDelUsuario_UnSoloDespachoQueNombraAmbas()
    {
        // ARRANGE: Sábado 10:45 hora de México; el usuario 202 pertenece a dos quinielas de la
        // misma liga y la misma jornada juega hoy. SPEC-030 (spec 3.1): UNA cartelera por usuario
        // y día que une todas sus quinielas.
        var saturdayUtc = new DateTime(2026, 10, 3, 16, 45, 0, DateTimeKind.Utc);

        var quinielaA = new Quiniela { Id = 1, LeagueId = 10, Name = "Quiniela Amigos", Active = true };
        var quinielaB = new Quiniela { Id = 2, LeagueId = 10, Name = "Quiniela Trabajo", Active = true };
        var season = new Season { Id = 5, LeagueId = 10, Active = true };
        var week = new Week { Id = 100, SeasonId = 5, WeekNumber = 8, Status = "LOCKED", Active = true };
        var match = new DbMatch
        {
            Id = 50,
            WeekId = 100,
            DateUtc = new DateTime(2026, 10, 4, 1, 0, 0, DateTimeKind.Utc), // 19:00 hora de México de hoy
            HomeTeam = new Team { Abbreviation = "AME" },
            AwayTeam = new Team { Abbreviation = "CHI" }
        };
        var memberA = new QuinielaMember { Id = 102, UserId = 202, QuinielaId = 1, Active = true };
        var memberB = new QuinielaMember { Id = 103, UserId = 202, QuinielaId = 2, Active = true };

        _mockQuinielas.Setup(q => q.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quinielaA, quinielaB });
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(100)).ReturnsAsync(new List<DbMatch> { match });
        _mockMembers.Setup(m => m.GetMembersAsync(1)).ReturnsAsync(new List<QuinielaMember> { memberA });
        _mockMembers.Setup(m => m.GetMembersAsync(2)).ReturnsAsync(new List<QuinielaMember> { memberB });
        _mockQuinielas.Setup(q => q.GetAsync(1)).ReturnsAsync(quinielaA);
        _mockQuinielas.Setup(q => q.GetAsync(2)).ReturnsAsync(quinielaB);

        var (dispatcher, sent, inserted) = CreateOnDispatcher(saturdayUtc);
        var service = CreateServiceWith(dispatcher);

        // ACT
        await service.ProcessDailyRemindersAsync(saturdayUtc);

        // ASSERT: un solo push de cartelera que nombra ambas quinielas y una sola fila de bandeja
        // con la GroupKey del día agrupando las dos.
        var roundup = sent.Where(s => s.UserId == 202 && s.Payload.Tag == "ROUNDUP:2026-10-03:w100");
        roundup.Should().ContainSingle();
        roundup.Should().OnlyContain(s => s.Payload.Message.Contains("Quiniela Amigos y Quiniela Trabajo"));

        var inboxRoundup = inserted.Where(i => i.GroupKey == "ROUNDUP:2026-10-03:w100");
        inboxRoundup.Should().ContainSingle();
        inboxRoundup.Should().OnlyContain(i =>
            i.PushState == NotificationPushStates.Sent &&
            i.QuinielaIdsCsv == "1,2");
    }
}
