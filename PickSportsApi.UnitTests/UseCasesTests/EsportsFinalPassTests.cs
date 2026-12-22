using System.Text.Json;
using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Challenges;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using Moq;
using UseCases.Challenges;
using UseCases.Liguilla;
using UseCases.Liguilla.Strategies;
using UseCases.Notifications;
using UseCases.Reports;
using UseCases.Scoring;
using UseCases.Wrapped;
using WebApi.BackgroundServices;
using Xunit;
using MatchEntity = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>
/// Pasada final de textos para quinielas de esports (PandaScore/LoL). Cada punto tiene al menos un caso de esports
/// y, cuando aplica, una prueba de no regresión para Liga MX (fútbol) que debe conservar sus textos exactos.
/// </summary>
public class EsportsFinalPassTests
{
    private const int QuinielaId = 1;
    private const int LeagueId = 10;
    private const int WeekId = 100;
    private const int AdminUserId = 99;

    // ---------- 1. Worker de esports: títulos con el nombre de la jornada ----------

    [Theory]
    [InlineData(5, null, "Semana 1", "La jornada 5")]
    [InlineData(0, 100, "Cuartos de final inferior", "Los cuartos de final inferior")]
    [InlineData(0, 100, "Semana 1", "La semana 1")]
    public void WeekSentenceName_UsaElNombreDeLaJornadaConArticuloEnMinuscula(int weekNumber, int? stageId, string name, string expected)
    {
        // Arrange
        var week = new Week { WeekNumber = weekNumber, StageId = stageId, Name = name };

        // Act
        var sentence = EspnLiveScoreBackgroundWorker.WeekSentenceName(week);

        // Assert
        sentence.Should().Be(expected);
    }

    [Fact]
    public void WeekSentenceName_LigaMx_ConservaLaJornadaConElNumero()
    {
        // Arrange: fútbol (sin etapa): el texto debe seguir siendo "La jornada 12"
        var week = new Week { WeekNumber = 12, Name = "Jornada 12", StageId = null };

        // Act
        var sentence = EspnLiveScoreBackgroundWorker.WeekSentenceName(week);

        // Assert
        sentence.Should().Be("La jornada 12");
    }

    // ---------- 2. Recordatorios: cartelera matutina y aviso de 1 hora ----------

    [Fact]
    public async Task Cartelera_SabadoConTodosLosPartidosDeEsports_UsaElTituloDeLoL()
    {
        // Arrange: sábado 10:45 CST, liga PandaScore, partido hoy 19:00 CST
        var saturdayUtc = new DateTime(2026, 10, 3, 16, 45, 0, DateTimeKind.Utc);
        var match = BuildMatch(2026, 10, 4, 1, 0, "T1", "G2");
        var (uow, dispatcher) = ArrangeReminders("PANDASCORE", BuildWeek(WeekId, "PUBLISHED", "Semana 1", 100), new List<MatchEntity> { match });

        // Act
        await new QuinielaReminderApplication(uow.Object, dispatcher.Object, new Mock<IAppLogger<QuinielaReminderApplication>>().Object, BuildResolver())
            .ProcessDailyRemindersAsync(saturdayUtc);

        // Assert
        dispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.Title == "⚡ ¡Sábado de LoL!" && b.Content.Message.Contains("T1 vs G2")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cartelera_LunesDeEsports_UsaLunesDeSeries()
    {
        // Arrange: lunes 11:00 CST, liga PandaScore
        var mondayUtc = new DateTime(2026, 10, 5, 17, 0, 0, DateTimeKind.Utc);
        var match = BuildMatch(2026, 10, 5, 20, 0, "T1", "G2");
        var (uow, dispatcher) = ArrangeReminders("PANDASCORE", BuildWeek(WeekId, "PUBLISHED", "Semana 1", 100), new List<MatchEntity> { match });

        // Act
        await new QuinielaReminderApplication(uow.Object, dispatcher.Object, new Mock<IAppLogger<QuinielaReminderApplication>>().Object, BuildResolver())
            .ProcessDailyRemindersAsync(mondayUtc);

        // Assert
        dispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.Title == "🎮 ¡Lunes de series!"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cartelera_LunesDeLigaMx_ConservaElTituloDeFutbol()
    {
        // Arrange: no regresión Liga MX (ESPN) el lunes
        var mondayUtc = new DateTime(2026, 10, 5, 17, 0, 0, DateTimeKind.Utc);
        var match = BuildMatch(2026, 10, 5, 20, 0, "AME", "CHI");
        var (uow, dispatcher) = ArrangeReminders("ESPN", BuildWeek(WeekId, "PUBLISHED", "Jornada 8", null), new List<MatchEntity> { match });

        // Act
        await new QuinielaReminderApplication(uow.Object, dispatcher.Object, new Mock<IAppLogger<QuinielaReminderApplication>>().Object, BuildResolver())
            .ProcessDailyRemindersAsync(mondayUtc);

        // Assert
        dispatcher.Verify(d => d.DispatchBroadcastAsync(
            It.Is<NotificationBroadcast>(b => b.Content.Title == "⚽ ¡Lunes de partido!"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("PANDASCORE", "🚨 ¡1 hora para que arranque!")]
    [InlineData("ESPN", "🚨 ¡1 hora para el silbatazo!")]
    public async Task AvisoUnaHora_SinPronosticos_UsaElTextoDeLaLiga(string provider, string expectedTitle)
    {
        // Arrange: miércoles 12:30 CST, el primer partido arranca en 45 minutos y el miembro no ha pronosticado
        var nowUtc = new DateTime(2026, 10, 7, 18, 30, 0, DateTimeKind.Utc);
        var match = BuildMatch(2026, 10, 7, 19, 15, "T1", "G2");
        var (uow, dispatcher) = ArrangeReminders(provider, BuildWeek(WeekId, "PUBLISHED", "Semana 1", 100), new List<MatchEntity> { match },
            new List<QuinielaMember> { new() { Id = 7, UserId = 70, Active = true } });

        // Act
        await new QuinielaReminderApplication(uow.Object, dispatcher.Object, new Mock<IAppLogger<QuinielaReminderApplication>>().Object, BuildResolver())
            .ProcessDailyRemindersAsync(nowUtc);

        // Assert
        dispatcher.Verify(d => d.DispatchToUserAsync(
            It.Is<NotificationRequest>(r => r.Content.Title == expectedTitle),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------- 3. Reporte de WhatsApp ----------

    [Fact]
    public async Task ReporteResumen_Esports_UsaControlDeMapasSinGoleadasNiEmpates()
    {
        // Arrange: liga PandaScore con un 3-0, un 0-0 y un empate fallido
        var (uow, week) = ArrangeReport("PANDASCORE", "Semana 1");

        // Act
        var result = await new WhatsAppReportService(uow.Object, new ScoringEngine()).GenerateSummaryReportAsync(QuinielaId, WeekId);

        // Assert
        var content = result.Data!.Content;
        content.Should().Contain("🎮 *RESUMEN DE MARCADORES*");
        content.Should().Contain("Gana T1");
        content.Should().NotContain("⚽");
        content.Should().NotContain("0 - 0");
        content.Should().NotContain("(EMPATE)");
        content.Should().NotContain("El Humillado");
        content.Should().NotContain("Somnífero");
        content.Should().NotContain("Empate");
        content.Should().NotContain("Humillado");
        content.Should().Contain("🎮🍻");
    }

    [Fact]
    public async Task ReporteResumen_LigaMx_ConservaElFormatoDeFutbol()
    {
        // Arrange: no regresión Liga MX
        var (uow, _) = ArrangeReport("ESPN", "Jornada 8");

        // Act
        var result = await new WhatsAppReportService(uow.Object, new ScoringEngine()).GenerateSummaryReportAsync(QuinielaId, WeekId);

        // Assert
        var content = result.Data!.Content;
        content.Should().Contain("⚽ *RESUMEN DE MARCADORES*");
        content.Should().Contain("(EMPATE)");
        content.Should().Contain("El Humillado");
        content.Should().Contain("Somnífero");
        content.Should().Contain("Empate");
        content.Should().Contain("⚽");
        content.Should().Contain("⚽🍻");
    }

    // ---------- 4. Retos: "mapas" en esports y empate rechazado en deportes sin empate ----------

    [Fact]
    public void ResolverTotalGoles_Esports_UsaMapasYElIconoDeConsola()
    {
        // Arrange: total de 4 mapas, Ana predijo 3 (no se pasa) y Beto 5 (se pasa)
        var challenge = BuildTotalGoalsChallenge("WINNER_TAKES_ALL");
        var matches = new List<MatchEntity> { BuildFinishedMatch(2, 2) };
        var picks = new List<Pick>();

        // Act
        var resolution = new ChallengeScoringEngine().ResolveChallenge(challenge, matches, picks, isEsports: true);

        // Assert
        resolution.ResolutionSummary.Should().StartWith("🎮 ¡Cálculo de cirujano!");
        resolution.ResolutionSummary.Should().Contain("un total de 4 mapas").And.Contain("ganó con 3 mapas");
        resolution.ResolutionSummary.Should().NotContain("goles");
    }

    [Fact]
    public void ResolverTotalGoles_LigaMx_ConservaGolesYElBalon()
    {
        // Arrange: no regresión Liga MX con el mismo escenario
        var challenge = BuildTotalGoalsChallenge("WINNER_TAKES_ALL");
        var matches = new List<MatchEntity> { BuildFinishedMatch(2, 2) };

        // Act
        var resolution = new ChallengeScoringEngine().ResolveChallenge(challenge, matches, new List<Pick>());

        // Assert
        resolution.ResolutionSummary.Should().StartWith("⚽ ¡Cálculo de cirujano!");
        resolution.ResolutionSummary.Should().Contain("un total de 4 goles").And.Contain("ganó con 3 goles");
    }

    [Fact]
    public void ResolverTotalGoles_EsportsTodosSePasan_ElResumenHablaDeMapas()
    {
        // Arrange: total de 4 mapas y ambos predijeron más (9 y 8)
        var challenge = BuildTotalGoalsChallenge("WINNER_TAKES_ALL", predictions: (9, 8));
        var matches = new List<MatchEntity> { BuildFinishedMatch(2, 2) };

        // Act
        var resolution = new ChallengeScoringEngine().ResolveChallenge(challenge, matches, new List<Pick>(), isEsports: true);

        // Assert
        resolution.ResolutionSummary.Should().Be("🤡 Todos se pasaron de optimistas: Hubo 4 mapas en la jornada y todos los participantes predijeron más mapas. Nadie gana la apuesta.");
    }

    [Fact]
    public void EvaluarEnVivo_TotalGolesEsports_MuestraMapasFaltantes()
    {
        // Arrange: Beto predijo 5 mapas y van 2
        var dto = new ChallengeDto
        {
            ChallengeType = "TOTAL_GOALS",
            Status = "ACTIVE",
            Participants = new List<ChallengeParticipantDto>
            {
                new() { MemberId = 2, Status = "ACCEPTED", PredictedTotalGoals = 5 }
            }
        };
        var matches = new List<MatchEntity> { BuildFinishedMatch(1, 1) };

        // Act
        new ChallengeScoringEngine().EvaluateLiveState(dto, matches, new List<Pick>(), isEsports: true);

        // Assert
        dto.Participants[0].CurrentLiveValue.Should().Be("Predijo 5 mapas (Faltan 3)");
    }

    [Fact]
    public async Task CrearReto_GanadorConEmpateEnDeporteSinEmpate_SeRechaza()
    {
        // Arrange: deporte con HasDraw = false
        var uow = ArrangeChallengeUow(hasDraw: false);
        var dto = BuildMatchWinnerDto("EMPATE");

        // Act
        var act = () => new ChallengeApplication(uow.Object).CreateChallengeAsync(QuinielaId, WeekId, AdminUserId, dto);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("En este deporte no hay empate: elige un equipo.*");
    }

    [Fact]
    public async Task CrearReto_GanadorConEmpateEnDeporteConEmpate_NoSeRechazaPorEmpate()
    {
        // Arrange: no regresión: fútbol (HasDraw = true) admite el empate
        var uow = ArrangeChallengeUow(hasDraw: true);
        var dto = BuildMatchWinnerDto("EMPATE");

        // Act
        var exception = await Record.ExceptionAsync(() => new ChallengeApplication(uow.Object).CreateChallengeAsync(QuinielaId, WeekId, AdminUserId, dto));

        // Assert
        exception?.Message.Should().NotContain("En este deporte no hay empate");
    }

    [Fact]
    public async Task CrearReto_GanadorConEmpateConDeporteNoCargado_ConservaElComportamiento()
    {
        // Arrange: el deporte no está cargado: se conserva lo actual (se permite el empate)
        var uow = ArrangeChallengeUow(hasDraw: null);
        var dto = BuildMatchWinnerDto("EMPATE");

        // Act
        var exception = await Record.ExceptionAsync(() => new ChallengeApplication(uow.Object).CreateChallengeAsync(QuinielaId, WeekId, AdminUserId, dto));

        // Assert
        exception?.Message.Should().NotContain("En este deporte no hay empate");
    }

    // ---------- 5. Wrapped: sin paliza, 0-0 ni pocos goles en esports ----------

    [Fact]
    public void Wrapped_Esports_NoMencionaGolesPalizasNiJornadas()
    {
        // Arrange: Ana es la única que acierta el primer mapa (historia "lobo solitario") y sufrió una paliza de 4
        var input = BuildWrappedInput(isEsports: true);

        // Act
        var dto = new SeasonWrappedEngine().Build(input);
        var json = Serialize(dto);

        // Assert
        json.Should().Contain("Semana 1 · único de 2");
        json.Should().NotContain("goles");
        json.Should().NotContain("paliza");
        json.Should().NotContain("0-0");
        json.Should().NotContain("Jornada");
        json.Should().NotContain("Gol del Honor");
        json.Should().NotContain("⚽");
    }

    [Fact]
    public void Wrapped_LigaMx_ConservaJornadaYPaliza()
    {
        // Arrange: no regresión Liga MX con los mismos datos
        var input = BuildWrappedInput(isEsports: false);

        // Act
        var dto = new SeasonWrappedEngine().Build(input);
        var json = Serialize(dto);

        // Assert
        json.Should().Contain("Jornada 1 · único de 2");
        json.Should().Contain("goles");
    }

    [Fact]
    public void Wrapped_SinPuntos_MuestraAciertosYOmitePuntos()
    {
        // Arrange: quinielas normales, TotalPoints = 0 en todos los miembros
        var input = BuildWrappedInput(isEsports: false, withPoints: false);

        // Act
        var json = Serialize(new SeasonWrappedEngine().Build(input));

        // Assert: la tarjeta final cambia a Aciertos y la historia de apertura no habla de "0 puntos"
        json.Should().Contain("\"Label\":\"Aciertos\"");
        json.Should().NotContain("\"Label\":\"Puntos\"");
        json.Should().NotContain("0 puntos");
        json.Should().Contain("acierto");
    }

    [Fact]
    public void Wrapped_ConPuntos_MantieneTextoYEtiquetaPuntos()
    {
        // Arrange: con puntos reales la salida no cambia
        var input = BuildWrappedInput(isEsports: false, withPoints: true);

        // Act
        var json = Serialize(new SeasonWrappedEngine().Build(input));

        // Assert
        json.Should().Contain("\"Label\":\"Puntos\"");
        json.Should().NotContain("\"Label\":\"Aciertos\"");
        json.Should().Contain("10 puntos");
    }

    // ---------- 6. Scoring: plural para "Cuartos de final" ----------

    [Fact]
    public async Task ScoreWeek_CuartosDeFinal_UsaCalificadosEnPlural()
    {
        // Arrange: jornada de eliminatoria de PandaScore ("Cuartos de final inferior")
        var week = new Week { Id = WeekId, SeasonId = 2, WeekNumber = 3, Name = "Cuartos de final inferior", StageId = 100, Status = "LOCKED" };
        var uow = BuildScoringUnitOfWork("PANDASCORE", week);

        // Act
        var result = await new ScoringApplication(uow.Object, new ScoringEngine()).ScoreWeekAsync(QuinielaId, WeekId, AdminUserId);

        // Assert
        result.isSuccess.Should().BeTrue();
        result.Message.Should().StartWith("Cuartos de final inferior calificados exitosamente.");
    }

    [Fact]
    public async Task ScoreWeek_SemanaDeEtapa_UsaCalificadaEnSingular()
    {
        // Arrange: jornada de etapa que no es eliminatoria ("Semana 1")
        var week = new Week { Id = WeekId, SeasonId = 2, WeekNumber = 1, Name = "Semana 1", StageId = 100, Status = "LOCKED" };
        var uow = BuildScoringUnitOfWork("PANDASCORE", week);

        // Act
        var result = await new ScoringApplication(uow.Object, new ScoringEngine()).ScoreWeekAsync(QuinielaId, WeekId, AdminUserId);

        // Assert
        result.Message.Should().StartWith("Semana 1 calificada exitosamente.");
    }

    // ---------- 7. Concordancia de nombres de jornada (Week.Agree / ArticleFor) ----------

    [Theory]
    [InlineData("Jornada 5", "bloqueada", "bloqueados", "bloqueada")]
    [InlineData("Semana 1", "bloqueada", "bloqueados", "bloqueada")]
    [InlineData("Final", "bloqueada", "bloqueados", "bloqueada")]
    [InlineData("Semifinal superior", "bloqueada", "bloqueados", "bloqueada")]
    [InlineData("Cuartos de final inferior", "bloqueada", "bloqueados", "bloqueados")]
    [InlineData("Octavos de final", "finalizada", "finalizados", "finalizados")]
    [InlineData("Dieciseisavos de final", "disponible", "disponibles", "disponibles")]
    [InlineData("Playoffs", "publicada", "publicados", "publicados")]
    public void Agree_ConcuerdaElParticipioConElArticuloDelNombre(string name, string singularFeminine, string pluralMasculine, string expected)
    {
        // Arrange / Act
        var form = Week.Agree(name, singularFeminine, pluralMasculine);

        // Assert
        form.Should().Be(expected);
    }

    [Theory]
    [InlineData("Jornada 5", "ya está abierta", "ya están abiertos", "ya está abierta")]
    [InlineData("Cuartos de final inferior", "ya está abierta", "ya están abiertos", "ya están abiertos")]
    public void Agree_PerifrasisVerbalConCuartos(string name, string singularFeminine, string pluralMasculine, string expected)
    {
        // Arrange / Act
        var form = Week.Agree(name, singularFeminine, pluralMasculine);

        // Assert
        form.Should().Be(expected);
    }

    [Fact]
    public void ArticleFor_CubreEliminatoriasYLaSemana()
    {
        // Arrange / Act / Assert: masculinos plurales => "los"; femeninos => "la"
        Week.ArticleFor("Dieciseisavos de final").Should().Be("los ");
        Week.ArticleFor("Playoffs").Should().Be("los ");
        Week.ArticleFor("Semifinal superior").Should().Be("la ");
        Week.ArticleFor("Final").Should().Be("la ");
        Week.ArticleFor("Semana 1").Should().Be("la ");
    }

    [Fact]
    public void Consumidor_WeeksControllerPublicada_CuartosUsaPlural()
    {
        // Arrange: jornada "Cuartos de final inferior" => "... publicados exitosamente."
        var week = new Week { WeekNumber = 3, Name = "Cuartos de final inferior", StageId = 100 };

        // Act
        var message = $"{week.DisplayName} {week.Agree("publicada", "publicados")} exitosamente.";

        // Assert
        message.Should().Be("Cuartos de final inferior publicados exitosamente.");
    }

    [Fact]
    public void Consumidor_WorkerBloqueada_LigaMxSigueSiendoLaJornada()
    {
        // Arrange: no regresión Liga MX
        var week = new Week { WeekNumber = 9, Name = "Jornada 9" };

        // Act
        var title = $"🔒 {week.DisplayName} {week.Agree("bloqueada", "bloqueados")}";

        // Assert
        title.Should().Be("🔒 Jornada 9 bloqueada");
    }

    [Fact]
    public void Consumidor_WorkerFinalizada_CuartosUsaPlural()
    {
        // Arrange
        var week = new Week { WeekNumber = 3, Name = "Cuartos de final inferior", StageId = 100 };

        // Act
        var title = $"🏆 ¡{week.DisplayName} {week.Agree("finalizada", "finalizados")}!";

        // Assert
        title.Should().Be("🏆 ¡Cuartos de final inferior finalizados!");
    }

    [Fact]
    public void Consumidor_WeekOpenAbierta_CuartosUsaPlural()
    {
        // Arrange
        var week = new Week { WeekNumber = 3, Name = "Cuartos de final inferior", StageId = 100 };

        // Act
        var message = $"{week.DisplayNameSentence} {week.Agree("ya está abierta", "ya están abiertos")} para ingresar pronósticos en {{quinielas}}.";

        // Assert
        message.Should().Be("Los cuartos de final inferior ya están abiertos para ingresar pronósticos en {quinielas}.");
    }

    [Fact]
    public void Consumidor_ReminderDisponible_CuartosUsaPlural()
    {
        // Arrange
        var week = new Week { WeekNumber = 3, Name = "Cuartos de final inferior", StageId = 100 };

        // Act
        var title = $"📋 ¡{week.DisplayName} {week.Agree("disponible", "disponibles")}!";

        // Assert
        title.Should().Be("📋 ¡Cuartos de final inferior disponibles!");
    }

    [Fact]
    public void Wrapped_Esports_CuartosNoGeneraConcordanciaFemenina()
    {
        // Arrange: jornada de eliminatoria con nombre plural masculino
        var input = BuildWrappedInput(isEsports: true, weekName: "Cuartos de final inferior");

        // Act
        var json = Serialize(new SeasonWrappedEngine().Build(input));

        // Assert
        json.Should().NotContain("la cuartos");
        json.Should().NotContain("La cuartos");
        json.Should().NotContain("en la cuartos");
        json.Should().NotContain("la cuartos de final");
    }

    // ---------- Helpers ----------

    private static KnockoutStrategyResolver BuildResolver() => new(new IKnockoutFormatStrategy[]
    {
        new FmfLiguillaStrategy(), new NhlBestOfSevenStrategy(), new NflReseededStrategy(), new UefaTwoLegStrategy()
    });

    private static Week BuildWeek(int id, string status, string name, int? stageId) => new()
    {
        Id = id,
        SeasonId = 5,
        WeekNumber = 8,
        Name = name,
        StageId = stageId,
        Status = status,
        Active = true,
        FirstGameUtc = null
    };

    private static MatchEntity BuildMatch(int year, int month, int day, int hour, int minute, string home, string away) => new()
    {
        Id = 50,
        WeekId = WeekId,
        DateUtc = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc),
        HomeTeam = new Team { Abbreviation = home, Name = home },
        AwayTeam = new Team { Abbreviation = away, Name = away }
    };

    private static (Mock<IUnitOfWork> Uow, Mock<INotificationDispatcher> Dispatcher) ArrangeReminders(
        string provider,
        Week week,
        List<MatchEntity> matches,
        List<QuinielaMember>? members = null)
    {
        var uow = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        var dispatcher = new Mock<INotificationDispatcher>();
        dispatcher.Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        dispatcher.Setup(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));

        var quiniela = new Quiniela { Id = QuinielaId, LeagueId = LeagueId, Name = "Quiniela Amigos", Active = true };
        var season = new Season { Id = 5, LeagueId = LeagueId, Active = true };

        uow.Setup(u => u.Quinielas.GetAllAsync()).ReturnsAsync(new List<Quiniela> { quiniela });
        uow.Setup(u => u.Seasons.GetAllAsync()).ReturnsAsync(new List<Season> { season });
        uow.Setup(u => u.Weeks.GetBySeasonIdAsync(5)).ReturnsAsync(new List<Week> { week });
        uow.Setup(u => u.Matches.GetByWeekIdAsync(week.Id)).ReturnsAsync(matches);
        uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, Provider = provider, WeeksCount = 0 });
        uow.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(members ?? new List<QuinielaMember>());
        uow.Setup(u => u.Picks.GetAllPicksForWeekAsync(QuinielaId, week.Id)).ReturnsAsync(new List<Pick>());
        return (uow, dispatcher);
    }

    private static (Mock<IUnitOfWork> Uow, Week Week) ArrangeReport(string provider, string weekName)
    {
        var week = new Week { Id = WeekId, SeasonId = 5, WeekNumber = 8, Name = weekName, Status = "SCORED" };
        var members = new List<QuinielaMember>
        {
            new() { Id = 1, UserId = 10, Alias = "Ana" },
            new() { Id = 2, UserId = 20, Alias = "Beto" }
        };
        var matches = new List<MatchEntity>
        {
            new() { Id = 1, WeekId = WeekId, StatusState = "post", WinnerAbbr = "T1", HomeScore = 3, AwayScore = 0,
                HomeTeam = new Team { Name = "T1", Abbreviation = "T1" }, AwayTeam = new Team { Name = "G2", Abbreviation = "G2" },
                DateUtc = new DateTime(2026, 10, 3, 1, 0, 0, DateTimeKind.Utc) },
            new() { Id = 2, WeekId = WeekId, StatusState = "post", WinnerAbbr = "EMPATE", HomeScore = 0, AwayScore = 0,
                HomeTeam = new Team { Name = "FNC", Abbreviation = "FNC" }, AwayTeam = new Team { Name = "KC", Abbreviation = "KC" },
                DateUtc = new DateTime(2026, 10, 4, 1, 0, 0, DateTimeKind.Utc) }
        };

        var uow = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        uow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, LeagueId = LeagueId, Name = "Quiniela Amigos" });
        uow.Setup(u => u.Weeks.GetAsync(WeekId)).ReturnsAsync(week);
        uow.Setup(u => u.Matches.GetByWeekIdAsync(WeekId)).ReturnsAsync(matches);
        uow.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(members);
        uow.Setup(u => u.Picks.GetAllPicksForWeekAsync(QuinielaId, WeekId)).ReturnsAsync(new List<Pick>());
        uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, Provider = provider, WeeksCount = 0 });
        return (uow, week);
    }

    private static Mock<IUnitOfWork> BuildScoringUnitOfWork(string provider, Week week)
    {
        var member = new QuinielaMember { Id = 1, UserId = 1, Alias = "Alex" };
        var match = new MatchEntity
        {
            Id = 1, WeekId = week.Id, Week = week, StatusState = "post", WinnerAbbr = "A",
            HomeScore = 2, AwayScore = 0, DateUtc = new DateTime(2026, 9, 20, 0, 0, 0, DateTimeKind.Utc)
        };
        var picks = new List<Pick> { new() { MemberId = 1, MatchId = 1, Match = match, PickAbbr = "A" } };

        var unitOfWork = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        unitOfWork.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, LeagueId = LeagueId });
        unitOfWork.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, AdminUserId)).ReturnsAsync(new QuinielaMember { Id = 50, Role = "ADMIN" });
        unitOfWork.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(new List<QuinielaMember> { member });
        unitOfWork.Setup(u => u.Weeks.GetAsync(week.Id)).ReturnsAsync(week);
        unitOfWork.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, Provider = provider, WeeksCount = 0 });
        unitOfWork.Setup(u => u.Matches.GetByWeekIdAsync(week.Id)).ReturnsAsync(new List<MatchEntity> { match });
        unitOfWork.Setup(u => u.Picks.GetAllPicksForWeekAsync(QuinielaId, week.Id)).ReturnsAsync(picks);
        unitOfWork.Setup(u => u.Picks.GetAllPicksForQuinielaAsync(QuinielaId)).ReturnsAsync(picks);
        return unitOfWork;
    }

    private static QuinielaChallenge BuildTotalGoalsChallenge(string payoutMode, (int Ana, int Beto)? predictions = null)
    {
        var (ana, beto) = predictions ?? (3, 5);
        return new QuinielaChallenge
        {
            ChallengeType = "TOTAL_GOALS",
            PayoutMode = payoutMode,
            StakesDescription = "cena",
            Status = "ACTIVE",
            Participants = new List<QuinielaChallengeParticipant>
            {
                new() { MemberId = 1, Status = "ACCEPTED", PredictedTotalGoals = ana, Member = new QuinielaMember { Id = 1, Alias = "Ana" } },
                new() { MemberId = 2, Status = "ACCEPTED", PredictedTotalGoals = beto, Member = new QuinielaMember { Id = 2, Alias = "Beto" } }
            }
        };
    }

    private static MatchEntity BuildFinishedMatch(int homeScore, int awayScore) => new()
    {
        Id = 1,
        WeekId = WeekId,
        StatusState = "post",
        HomeScore = homeScore,
        AwayScore = awayScore,
        DateUtc = new DateTime(2026, 10, 3, 1, 0, 0, DateTimeKind.Utc),
        HomeTeam = new Team { Abbreviation = "T1", Name = "T1" },
        AwayTeam = new Team { Abbreviation = "G2", Name = "G2" }
    };

    private static CreateChallengeDto BuildMatchWinnerDto(string predictedWinner) => new()
    {
        ChallengeType = "MATCH_WINNER",
        PayoutMode = "WINNER_TAKES_ALL",
        StakesDescription = "Pizza",
        InvitedMemberIds = new List<int> { 2 },
        TargetMatchId = 100,
        CreatorPredictedWinnerAbbr = predictedWinner
    };

    private static Mock<IUnitOfWork> ArrangeChallengeUow(bool? hasDraw)
    {
        var week = new Week
        {
            Id = WeekId, SeasonId = 1, WeekNumber = 5, Name = "Semana 5", Status = "PUBLISHED",
            FirstGameUtc = DateTime.UtcNow.AddDays(1), Active = true
        };
        var uow = new Mock<IUnitOfWork> { DefaultValue = DefaultValue.Mock };
        uow.Setup(u => u.Quinielas.GetAsync(QuinielaId)).ReturnsAsync(new Quiniela { Id = QuinielaId, LeagueId = LeagueId, Name = "Quiniela Amigos" });
        uow.Setup(u => u.QuinielaMembers.GetMembershipAsync(QuinielaId, AdminUserId)).ReturnsAsync(new QuinielaMember { Id = 1, UserId = AdminUserId, Alias = "Ana" });
        uow.Setup(u => u.QuinielaMembers.GetMembersAsync(QuinielaId)).ReturnsAsync(new List<QuinielaMember>
        {
            new() { Id = 1, UserId = AdminUserId, Alias = "Ana" },
            new() { Id = 2, UserId = 20, Alias = "Beto" }
        });
        uow.Setup(u => u.Weeks.GetAsync(WeekId)).ReturnsAsync(week);
        uow.Setup(u => u.Matches.GetByWeekIdAsync(WeekId)).ReturnsAsync(new List<MatchEntity>
        {
            new() { Id = 100, WeekId = WeekId, StatusState = "pre", DateUtc = DateTime.UtcNow.AddDays(1),
                HomeTeam = new Team { Abbreviation = "T1" }, AwayTeam = new Team { Abbreviation = "G2" } }
        });
        uow.Setup(u => u.Leagues.GetAsync(LeagueId)).ReturnsAsync(new League { Id = LeagueId, SportId = 1, Provider = "PANDASCORE" });
        uow.Setup(u => u.Sports.GetAsync(1)).ReturnsAsync(hasDraw is null ? null : new Sport { Id = 1, HasDraw = hasDraw.Value });
        return uow;
    }

    // Sin escapar los acentos a \uXXXX para que las aserciones compartan el texto visible.
    private static string Serialize(object value) =>
        JsonSerializer.Serialize(value, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static WrappedEngineInput BuildWrappedInput(bool isEsports, string weekName = "Semana 1", bool withPoints = true)
    {
        // Quinielas normales: TotalPoints vale 0 para todos; los aciertos siguen existiendo.
        var anaPoints = withPoints ? 10 : 0;
        var betoPoints = withPoints ? 5 : 0;
        var members = new List<WrappedMemberInfo>
        {
            new(1, 10, "Ana", null, anaPoints, 1, 0, 1, 1),
            new(2, 20, "Beto", null, betoPoints, 0, 0, 0, 0)
        };
        var matches = new List<WrappedMatchInfo>
        {
            new(1, WeekId, 1, new DateTime(2026, 9, 20, 0, 0, 0, DateTimeKind.Utc), null, "T1", "G2", "T1", "Gen.G", 3, 0, "T1", false, null, weekName),
            new(2, WeekId, 1, new DateTime(2026, 9, 21, 0, 0, 0, DateTimeKind.Utc), null, "T1", "G2", "T1", "Gen.G", 0, 4, "G2", false, null, weekName)
        };
        var picks = new List<WrappedPickInfo>
        {
            new(1, 1, "T1", false, true, false, false, false, false, new DateTime(2026, 9, 19, 0, 0, 0, DateTimeKind.Utc)),
            new(2, 1, "G2", false, false, false, false, false, false, new DateTime(2026, 9, 19, 0, 0, 0, DateTimeKind.Utc)),
            new(1, 2, "G2", false, false, false, true, false, false, new DateTime(2026, 9, 20, 0, 0, 0, DateTimeKind.Utc))
        };
        return new WrappedEngineInput(1, "Apertura", 1, members, matches, picks, new List<WrappedAwardInfo>(), isEsports);
    }
}
