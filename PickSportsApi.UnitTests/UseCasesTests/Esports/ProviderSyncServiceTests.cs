using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Providers;
using FluentAssertions;
using Interface.Persistence;
using Interface.Providers;
using Moq;
using UseCases.Esports;
using Xunit;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

/// <summary>
/// Pruebas del servicio de sincronización delta de PandaScore (SPEC-028).
/// Patrón AAA y Moq sobre <see cref="IUnitOfWork"/> y <see cref="IEsportsProviderClient"/>.
/// </summary>
public class ProviderSyncServiceTests
{
    private const int LeagueId = 10;
    private const long ProviderLeagueId = 4197;
    private const long ProviderSerieId = 10756;
    private const long ProviderTournamentId = 21813;

    private static readonly DateTime BaseDate = new(2026, 7, 24, 18, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IUnitOfWork> _mockUnitOfWork = new();
    private readonly Mock<ILeagueRepository> _mockLeagues = new();
    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<ICompetitionStageRepository> _mockStages = new();
    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<ITeamRepository> _mockTeams = new();
    private readonly Mock<IProviderSyncStateRepository> _mockStates = new();
    private readonly Mock<IEsportsProviderClient> _mockClient = new();
    private readonly Mock<ILolStageClassifier> _mockClassifier = new();
    private readonly Mock<ILolWeekBuilder> _mockWeekBuilder = new();
    private readonly Mock<IProviderStatusMapper> _mockStatusMapper = new();
    private readonly Mock<IAppLogger<ProviderSyncService>> _mockLogger = new();

    private readonly List<Team> _insertedTeams = new();
    private readonly List<DbMatch> _insertedMatches = new();
    private readonly List<Week> _insertedWeeks = new();
    private Week? _week;
    private int _nextEntityId = 1000;

    public ProviderSyncServiceTests()
    {
        _mockUnitOfWork.Setup(u => u.Leagues).Returns(_mockLeagues.Object);
        _mockUnitOfWork.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUnitOfWork.Setup(u => u.Stages).Returns(_mockStages.Object);
        _mockUnitOfWork.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUnitOfWork.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUnitOfWork.Setup(u => u.Teams).Returns(_mockTeams.Object);
        _mockUnitOfWork.Setup(u => u.ProviderSyncStates).Returns(_mockStates.Object);
        _mockUnitOfWork.Setup(u => u.Save(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(Array.Empty<Season>());

        _mockWeeks.Setup(w => w.InsertAsync(It.IsAny<Week>()))
            .Callback<Week>(week =>
            {
                week.Id = ++_nextEntityId;
                _insertedWeeks.Add(week);
            })
            .ReturnsAsync(true);

        _mockTeams.Setup(t => t.GetByEspnTeamIdAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((Team?)null);
        _mockTeams.Setup(t => t.InsertAsync(It.IsAny<Team>()))
            .Callback<Team>(team =>
            {
                team.Id = ++_nextEntityId;
                _insertedTeams.Add(team);
            })
            .ReturnsAsync(true);

        _mockMatches.Setup(m => m.GetByEspnGameIdsAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(Array.Empty<DbMatch>());
        _mockMatches.Setup(m => m.InsertAsync(It.IsAny<DbMatch>()))
            .Callback<DbMatch>(match =>
            {
                match.Id = ++_nextEntityId;
                _insertedMatches.Add(match);
            })
            .ReturnsAsync(true);

        _mockStatusMapper.Setup(m => m.ToStatusState(It.IsAny<string>())).Returns("pre");
        _mockStatusMapper.Setup(m => m.ToStatusState("finished")).Returns("post");
        _mockStatusMapper.Setup(m => m.ToStatusState("running")).Returns("in");
    }

    // ── 1. Delta con un partido terminado 3-1 ──────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoTerminado_CreaEquiposYPartidoConMarcadorDeJuegos()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch();
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);
        _mockClient.SetupSequence(c => c.RequestsUsed).Returns(0).Returns(11);

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        _insertedTeams.Should().HaveCount(2);
        _insertedTeams.Should().OnlyContain(t => t.EspnTeamId.StartsWith("ps:"));
        _insertedTeams.Should().Contain(t =>
            t.EspnTeamId == "ps:11" && t.Abbreviation == "T1" && t.LogoUrl == "https://cdn.example/t1.png");

        var created = _insertedMatches.Should().ContainSingle().Subject;
        created.EspnGameId.Should().Be("ps:1001");
        created.StatusState.Should().Be("post");
        created.HomeScore.Should().Be(3);
        created.AwayScore.Should().Be(1);
        created.BestOf.Should().Be(5);
        created.WinnerAbbr.Should().Be("T1");
        created.WeekId.Should().Be(100);
        created.IsUpset.Should().BeFalse();

        result.MatchesCreated.Should().Be(1);
        result.TeamsCreated.Should().Be(2);
        result.ProviderRequestsUsed.Should().Be(11);
    }

    // ── 2. Liga desconocida ───────────────────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConLigaDesconocida_LaCuentaComoOmitidaYNoCreaNada()
    {
        // Arrange
        ArrangeState();
        var providerMatch = CreateMatch();
        ArrangeDelta(providerMatch);
        _mockLeagues.Setup(l => l.GetByProviderLeagueIdAsync(ProviderLeagueId)).ReturnsAsync((League?)null);

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        result.SkippedUnknownLeague.Should().Be(1);
        result.MatchesProcessed.Should().Be(0);
        result.MatchesCreated.Should().Be(0);
        _insertedMatches.Should().BeEmpty();
        _insertedTeams.Should().BeEmpty();
        _mockClient.Verify(c => c.GetTournamentMatchesAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── 3. Corte del delta ────────────────────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConDelta_AvanzaElCorteAlMaximoMenosDosMinutos()
    {
        // Arrange
        var state = ArrangeState(BaseDate.AddDays(-3));
        var providerMatch = CreateMatch();
        ArrangeDelta(providerMatch);
        _mockLeagues.Setup(l => l.GetByProviderLeagueIdAsync(ProviderLeagueId)).ReturnsAsync((League?)null);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        state.LastModifiedCutoffUtc.Should().Be(providerMatch.ModifiedAtUtc.AddMinutes(-2));
        state.LastError.Should().BeNull();
        state.LastRunUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task SyncDeltaAsync_SiElCorteCalculadoEsAnterior_NoRetrocede()
    {
        // Arrange
        var corteAnterior = BaseDate.AddDays(10);
        var state = ArrangeState(corteAnterior);
        var providerMatch = CreateMatch();
        ArrangeDelta(providerMatch);
        _mockLeagues.Setup(l => l.GetByProviderLeagueIdAsync(ProviderLeagueId)).ReturnsAsync((League?)null);

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        state.LastModifiedCutoffUtc.Should().Be(corteAnterior);
        result.NewCutoffUtc.Should().Be(corteAnterior);
    }

    // ── 4. El cliente falla ───────────────────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_CuandoElClienteFalla_GuardaElErrorSinAvanzarElCorteYRelanza()
    {
        // Arrange
        var corteAnterior = BaseDate.AddDays(-1);
        var state = ArrangeState(corteAnterior);
        _mockClient
            .Setup(c => c.GetModifiedMatchesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("PandaScore no responde"));

        // Act
        var act = () => CreateService().SyncDeltaAsync();

        // Assert
        await Assert.ThrowsAsync<HttpRequestException>(act);
        state.LastError.Should().Be("PandaScore no responde");
        state.LastModifiedCutoffUtc.Should().Be(corteAnterior);
        state.LastRunUtc.Should().BeNull();
        _mockUnitOfWork.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── 5. Partido con un solo oponente ───────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoDeUnSoloOponente_NoGeneraPartidoNiEquipos()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(opponents: new List<ProviderOpponentDto>
        {
            new(11, "T1", "T1 Esports", "https://cdn.example/t1.png")
        });
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        _insertedMatches.Should().BeEmpty();
        _insertedTeams.Should().BeEmpty();
        result.MatchesCreated.Should().Be(0);
    }

    // ── 6. Partido reprogramado ───────────────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoReprogramado_ActualizaLaFechaYCuentaComoActualizado()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var nuevaFecha = BaseDate.AddDays(4);
        var providerMatch = CreateMatch(scheduledAt: nuevaFecha, status: "not_started", winnerTeamId: null);
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        var existing = new DbMatch
        {
            Id = 777,
            WeekId = 100,
            EspnGameId = "ps:1001",
            DateUtc = BaseDate,
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            Active = true
        };
        _mockMatches.Setup(m => m.GetByEspnGameIdsAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new List<DbMatch> { existing });

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        existing.DateUtc.Should().Be(nuevaFecha);
        existing.WeekId.Should().Be(100);
        existing.HomeTeamId.Should().Be(1);
        existing.AwayTeamId.Should().Be(2);
        result.MatchesUpdated.Should().Be(1);
        result.MatchesCreated.Should().Be(0);
        _mockMatches.Verify(m => m.UpdateAsync(existing), Times.Once);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoQueElPlanMueveAOtraJornada_ConservaLaJornadaYLosEquiposOriginales()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch();
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>
            {
                new(1, "Semana 2", BaseDate.AddDays(2), BaseDate.AddDays(2), new List<long> { providerMatch.Id })
            });
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        var existing = new DbMatch
        {
            Id = 777,
            WeekId = 100,
            EspnGameId = "ps:1001",
            DateUtc = BaseDate,
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            Active = true
        };
        _mockMatches.Setup(m => m.GetByEspnGameIdsAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new List<DbMatch> { existing });

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var otraJornada = _insertedWeeks.Should().ContainSingle().Subject;
        otraJornada.Label.Should().Be("Semana 2");
        otraJornada.Id.Should().NotBe(100);
        existing.WeekId.Should().Be(100);
        existing.HomeTeamId.Should().Be(1);
        existing.AwayTeamId.Should().Be(2);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoAntiguoFueraDelPlan_CalculaFirstGameConTodosLosPartidosDeLaJornada()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        _week!.Matches.Add(new DbMatch
        {
            Id = 900,
            WeekId = _week.Id,
            EspnGameId = "ps:900",
            DateUtc = BaseDate.AddDays(-5),
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            Active = true
        });

        var providerMatch = CreateMatch(id: 1002, scheduledAt: BaseDate.AddDays(2));
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _week!.FirstGameUtc.Should().Be(BaseDate.AddDays(-5));
    }

    // ── 7. Jornadas: no duplicar y numerar con el máximo + 1 ──────────────────

    [Fact]
    public async Task SyncDeltaAsync_ReutilizaLaJornadaPorEtapaYEtiqueta_YNumeraLaNuevaConElMaximoMasUno()
    {
        // Arrange
        ArrangeState();
        var stage = ArrangeCompetition(existingWeekNumber: 3);
        var primerPartido = CreateMatch(id: 1001);
        var segundoPartido = CreateMatch(id: 1002);
        ArrangeDelta(primerPartido, segundoPartido);
        ArrangeTournamentMatches(primerPartido, segundoPartido);
        ArrangeSerieTournaments();

        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>
            {
                new(1, "Semana 1", BaseDate.AddDays(-1), BaseDate.AddDays(1), new List<long> { primerPartido.Id }),
                new(2, "Semana 2", BaseDate.AddDays(2), BaseDate.AddDays(4), new List<long> { segundoPartido.Id })
            });

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _insertedWeeks.Should().ContainSingle();
        var nueva = _insertedWeeks.Single();
        nueva.Label.Should().Be("Semana 2");
        nueva.WeekNumber.Should().Be(4);
        nueva.StageId.Should().Be(stage.Id);
        nueva.Status.Should().Be("DRAFT");
        _mockWeeks.Verify(w => w.InsertAsync(It.IsAny<Week>()), Times.Once);
    }

    // ── 8. Un solo Save por ciclo ─────────────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_GuardaUnaSolaVezPorCiclo()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch();
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _mockUnitOfWork.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── 9. Un torneo tocado, una llamada de partidos ──────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConDosPartidosDelMismoTorneo_ConsultaElTorneoUnaSolaVez()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var primerPartido = CreateMatch(id: 1001);
        var segundoPartido = CreateMatch(id: 1002);
        ArrangeDelta(primerPartido, segundoPartido);
        ArrangeTournamentMatches(primerPartido, segundoPartido);
        ArrangeSerieTournaments();
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>
            {
                new(1, "Semana 1", BaseDate.AddDays(-1), BaseDate.AddDays(1), new List<long> { primerPartido.Id, segundoPartido.Id })
            });

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        _mockClient.Verify(c => c.GetTournamentMatchesAsync(ProviderTournamentId, It.IsAny<CancellationToken>()), Times.Once);
        _mockClient.Verify(c => c.GetSerieTournamentsAsync(ProviderSerieId, It.IsAny<CancellationToken>()), Times.Once);
        result.MatchesCreated.Should().Be(2);
    }

    // ── 10. Partido terminado sin ganador ─────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoTerminadoSinGanador_DejaWinnerAbbrNuloYAdvierte()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(winnerTeamId: null);
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var created = _insertedMatches.Should().ContainSingle().Subject;
        created.StatusState.Should().Be("post");
        created.WinnerAbbr.Should().BeNull();
        _mockLogger.Verify(l => l.LogWarning(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    // ── 10b. Partido terminado con ganador pero sin marcador (C6) ─────────────

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoBo3TerminadoSinResultados_ReconstruyeDosACeroParaElGanadorLocal()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(
            numberOfGames: 3, winnerTeamId: 11, results: Array.Empty<ProviderResultDto>());
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var created = _insertedMatches.Should().ContainSingle().Subject;
        created.HomeScore.Should().Be(2);
        created.AwayScore.Should().Be(0);
        created.BestOf.Should().Be(3);
        created.WinnerAbbr.Should().Be("T1");
        _mockLogger.Verify(
            l => l.LogWarning(It.Is<string>(m => m.Contains("marcador reconstruido")), It.IsAny<object[]>()),
            Times.Once);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoBo5TerminadoSinResultados_ReconstruyeTresACeroParaElGanadorVisitante()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(
            numberOfGames: 5, winnerTeamId: 12, results: Array.Empty<ProviderResultDto>());
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var created = _insertedMatches.Should().ContainSingle().Subject;
        created.HomeScore.Should().Be(0);
        created.AwayScore.Should().Be(3);
        created.WinnerAbbr.Should().Be("GEN");
    }

    [Fact]
    public async Task SyncDeltaAsync_ConResultadosReales_NoReconstruyeElMarcador()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch();
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var created = _insertedMatches.Should().ContainSingle().Subject;
        created.HomeScore.Should().Be(3);
        created.AwayScore.Should().Be(1);
        created.WinnerAbbr.Should().Be("T1");
        _mockLogger.Verify(
            l => l.LogWarning(It.Is<string>(m => m.Contains("marcador reconstruido")), It.IsAny<object[]>()),
            Times.Never);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoPostSinGanadorNiResultados_ConservaCeroACeroYSinGanador()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(
            winnerTeamId: null, results: Array.Empty<ProviderResultDto>());
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var created = _insertedMatches.Should().ContainSingle().Subject;
        created.HomeScore.Should().Be(0);
        created.AwayScore.Should().Be(0);
        created.WinnerAbbr.Should().BeNull();
        _mockLogger.Verify(
            l => l.LogWarning(It.Is<string>(m => m.Contains("marcador reconstruido")), It.IsAny<object[]>()),
            Times.Never);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConGanadorQueNoEsOponenteYMarcadorVacio_NoReconstruyeNada()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(
            numberOfGames: 3, winnerTeamId: 999, results: Array.Empty<ProviderResultDto>());
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var created = _insertedMatches.Should().ContainSingle().Subject;
        created.HomeScore.Should().Be(0);
        created.AwayScore.Should().Be(0);
        created.WinnerAbbr.Should().BeNull();
        _mockLogger.Verify(
            l => l.LogWarning(It.Is<string>(m => m.Contains("marcador reconstruido")), It.IsAny<object[]>()),
            Times.Never);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoExistenteTerminadoSinResultados_ReconstruyeElMarcadorGuardado()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(
            numberOfGames: 3, winnerTeamId: 12, results: Array.Empty<ProviderResultDto>());
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        var existing = new DbMatch
        {
            Id = 777,
            WeekId = 100,
            EspnGameId = "ps:1001",
            DateUtc = BaseDate,
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            Active = true
        };
        _mockMatches.Setup(m => m.GetByEspnGameIdsAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(new List<DbMatch> { existing });

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        existing.StatusState.Should().Be("post");
        existing.HomeScore.Should().Be(0);
        existing.AwayScore.Should().Be(2);
        existing.WinnerAbbr.Should().Be("GEN");
    }

    // ── 11. La etapa existente actualiza sus extremos y se reordena ───────────

    [Fact]
    public async Task SyncDeltaAsync_ConEtapaExistente_RecalculaSusFechasYReordenaSiCambiaLaPrimera()
    {
        // Arrange
        ArrangeState();
        var stage = ArrangeCompetition();
        stage.Order = 2;

        var etapaPrevia = new CompetitionStage
        {
            Id = 501,
            SeasonId = 20,
            ProviderTournamentId = 99999,
            Name = "Fase regular",
            Kind = StageKinds.Groups,
            Order = 1,
            FirstMatchUtc = BaseDate.AddDays(5),
            LastMatchUtc = BaseDate.AddDays(6),
            Active = true
        };
        _mockStages.Setup(s => s.GetBySeasonAsync(20))
            .ReturnsAsync(new List<CompetitionStage> { etapaPrevia, stage });

        var providerMatch = CreateMatch();
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        stage.FirstMatchUtc.Should().Be(BaseDate);
        stage.LastMatchUtc.Should().Be(BaseDate);
        stage.Order.Should().Be(1);
        etapaPrevia.Order.Should().Be(2);
        _mockStages.Verify(s => s.UpdateAsync(stage), Times.AtLeastOnce);
        _mockStages.Verify(s => s.UpdateAsync(etapaPrevia), Times.Once);
    }

    // ── 12. El descubrimiento no se repite en el mismo ciclo ──────────────────

    [Fact]
    public async Task SyncDeltaAsync_CuandoElDescubrimientoCreaLaSerie_NoVuelveAProcesarSusTorneos()
    {
        // Arrange
        ArrangeState();
        var providerMatch = CreateMatch();
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        var league = new League
        {
            Id = LeagueId,
            Name = "LEC",
            Provider = ProviderSyncService.Provider,
            ProviderLeagueId = ProviderLeagueId,
            EspnApiPath = "",
            Active = true
        };

        var seasonDescubierta = new Season
        {
            Id = 20,
            LeagueId = LeagueId,
            Name = "LEC Summer 2026",
            ProviderSerieId = ProviderSerieId,
            Active = true
        };

        var serieRegistrada = false;

        _mockLeagues.Setup(l => l.GetByProviderLeagueIdAsync(ProviderLeagueId)).ReturnsAsync(league);
        _mockLeagues.Setup(l => l.GetActiveLeaguesWithSportAsync()).ReturnsAsync(new List<League> { league });
        _mockSeasons.Setup(s => s.GetByProviderSerieIdAsync(LeagueId, ProviderSerieId))
            .ReturnsAsync(() => serieRegistrada ? seasonDescubierta : (Season?)null);
        _mockSeasons.Setup(s => s.InsertAsync(It.IsAny<Season>()))
            .Callback<Season>(season =>
            {
                season.Id = seasonDescubierta.Id;
                serieRegistrada = true;
            })
            .ReturnsAsync(true);
        _mockStages.Setup(s => s.GetBySeasonAsync(It.IsAny<int>())).ReturnsAsync(new List<CompetitionStage>());
        _mockWeeks.Setup(w => w.GetBySeasonAsync(It.IsAny<int>())).ReturnsAsync(new List<Week>());
        _mockClient.Setup(c => c.GetLeagueSeriesAsync(ProviderLeagueId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ProviderSerieDto>
            {
                new(ProviderSerieId, ProviderLeagueId, "Summer 2026", 2026, "Summer",
                    DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(30))
            });

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        _mockClient.Verify(c => c.GetTournamentMatchesAsync(ProviderTournamentId, It.IsAny<CancellationToken>()), Times.Once);
        result.MatchesProcessed.Should().Be(1);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 13. TEMPORADA VIGENTE (IsCurrent) DE LA LIGA
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task DiscoverNewSeriesAsync_ConUnaSerieTerminadaYOtraEnCurso_SoloLaEnCursoQuedaVigente()
    {
        // Arrange
        var terminada = CreateSeason(101, 9001, DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(-30), isCurrent: true);
        var enCurso = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(-5), DateTime.UtcNow.AddDays(20), isCurrent: false);
        ArrangeProviderLeague(terminada, enCurso);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        enCurso.IsCurrent.Should().BeTrue();
        terminada.IsCurrent.Should().BeFalse();
        _mockSeasons.Verify(s => s.UpdateAsync(enCurso), Times.Once);
        _mockSeasons.Verify(s => s.UpdateAsync(terminada), Times.Once);
    }

    [Fact]
    public async Task DiscoverNewSeriesAsync_ConDosSeriesEnCursoSolapadas_GanaLaDeInicioMasReciente()
    {
        // Arrange
        var copa = CreateSeason(101, 9001, DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(3), isCurrent: true);
        var liga = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(30), isCurrent: false);
        ArrangeProviderLeague(copa, liga);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        liga.IsCurrent.Should().BeTrue();
        copa.IsCurrent.Should().BeFalse();
        _mockSeasons.Verify(s => s.UpdateAsync(liga), Times.Once);
        _mockSeasons.Verify(s => s.UpdateAsync(copa), Times.Once);
    }

    [Fact]
    public async Task DiscoverNewSeriesAsync_SinSeriesEnCurso_GanaLaProximaPorEmpezar()
    {
        // Arrange
        var terminada = CreateSeason(101, 9001, DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(-30), isCurrent: true);
        var proxima = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(10), DateTime.UtcNow.AddDays(40), isCurrent: false);
        ArrangeProviderLeague(terminada, proxima);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        proxima.IsCurrent.Should().BeTrue();
        terminada.IsCurrent.Should().BeFalse();
        _mockSeasons.Verify(s => s.UpdateAsync(proxima), Times.Once);
        _mockSeasons.Verify(s => s.UpdateAsync(terminada), Times.Once);
    }

    [Fact]
    public async Task DiscoverNewSeriesAsync_SinSeriesEnCursoNiProximas_GanaLaTerminadaMasReciente()
    {
        // Arrange
        var vieja = CreateSeason(101, 9001, DateTime.UtcNow.AddDays(-300), DateTime.UtcNow.AddDays(-200), isCurrent: true);
        var reciente = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(-120), DateTime.UtcNow.AddDays(-20), isCurrent: false);
        ArrangeProviderLeague(vieja, reciente);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        reciente.IsCurrent.Should().BeTrue();
        vieja.IsCurrent.Should().BeFalse();
        _mockSeasons.Verify(s => s.UpdateAsync(reciente), Times.Once);
        _mockSeasons.Verify(s => s.UpdateAsync(vieja), Times.Once);
    }

    // ── 13b. Ninguna temporada tiene fechas (C5) ──────────────────────────────

    [Fact]
    public async Task DiscoverNewSeriesAsync_ConDosTemporadasSinFechas_GanaLaDeMayorId()
    {
        // Arrange
        var antigua = CreateSeason(101, 9001, null, null, isCurrent: true);
        var reciente = CreateSeason(102, 9002, null, null, isCurrent: false);
        ArrangeProviderLeague(antigua, reciente);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        reciente.IsCurrent.Should().BeTrue();
        antigua.IsCurrent.Should().BeFalse();
        _mockSeasons.Verify(s => s.UpdateAsync(reciente), Times.Once);
        _mockSeasons.Verify(s => s.UpdateAsync(antigua), Times.Once);
    }

    [Fact]
    public async Task DiscoverNewSeriesAsync_ConTemporadaSinSerieDeProveedor_NoLaTocaNunca()
    {
        // Arrange
        var manual = CreateSeason(100, null, DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(-80), isCurrent: true);
        var enCurso = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(-5), DateTime.UtcNow.AddDays(20), isCurrent: false);
        ArrangeProviderLeague(manual, enCurso);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        manual.IsCurrent.Should().BeTrue();
        enCurso.IsCurrent.Should().BeTrue();
        _mockSeasons.Verify(s => s.UpdateAsync(manual), Times.Never);
        _mockSeasons.Verify(s => s.UpdateAsync(enCurso), Times.Once);
    }

    [Fact]
    public async Task DiscoverNewSeriesAsync_CuandoLaVigenteYaEraLaCorrecta_NoActualizaNada()
    {
        // Arrange
        var enCurso = CreateSeason(101, 9001, DateTime.UtcNow.AddDays(-5), DateTime.UtcNow.AddDays(20), isCurrent: true);
        var terminada = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(-30), isCurrent: false);
        ArrangeProviderLeague(enCurso, terminada);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        enCurso.IsCurrent.Should().BeTrue();
        terminada.IsCurrent.Should().BeFalse();
        _mockSeasons.Verify(s => s.UpdateAsync(It.IsAny<Season>()), Times.Never);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConLaLigaTocada_RefrescaSuTemporadaVigente()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch();
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        var terminada = CreateSeason(101, 9001, DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(-30), isCurrent: true);
        var enCurso = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(-5), DateTime.UtcNow.AddDays(20), isCurrent: false);
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { terminada, enCurso });

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        enCurso.IsCurrent.Should().BeTrue();
        terminada.IsCurrent.Should().BeFalse();
        _mockSeasons.Verify(s => s.UpdateAsync(enCurso), Times.Once);
        _mockSeasons.Verify(s => s.UpdateAsync(terminada), Times.Once);
    }

    // ── 14. Jornadas vacías (C8) ──────────────────────────────────────────────

    [Fact]
    public async Task SyncDeltaAsync_ConPlanCuyosPartidosNoTienenFecha_NoCreaJornada()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var sinFecha = new ProviderMatchDto(
            1001,
            "Grand final: T1 vs GEN",
            null,
            "not_started",
            5,
            ProviderTournamentId,
            ProviderSerieId,
            ProviderLeagueId,
            new List<ProviderOpponentDto>
            {
                new(11, "T1", "T1 Esports", "https://cdn.example/t1.png"),
                new(12, "GEN", "Gen.G", "https://cdn.example/gen.png")
            },
            new List<ProviderResultDto>(),
            null,
            Array.Empty<ProviderPrevMatchDto>(),
            false,
            BaseDate.AddHours(1));

        ArrangePlan(sinFecha.Id);
        ArrangeDelta(sinFecha);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(sinFecha);

        // Act
        var result = await CreateService().SyncDeltaAsync();

        // Assert
        _insertedWeeks.Should().BeEmpty();
        _mockWeeks.Verify(w => w.InsertAsync(It.IsAny<Week>()), Times.Never);
        _insertedMatches.Should().BeEmpty();
        result.WeeksCreated.Should().Be(0);
    }

    // ── 15. Concurrencia entre el worker y POST run (C7) ──────────────────────

    [Fact]
    public async Task SyncDeltaAsync_DosLlamadasConcurrentes_SeSerializanYNoSolapanLaConsulta()
    {
        // Arrange
        ArrangeState();
        _mockLeagues.Setup(l => l.GetByProviderLeagueIdAsync(ProviderLeagueId)).ReturnsAsync((League?)null);

        var providerMatch = CreateMatch();
        var primeraConsultaIniciada = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var liberarPrimeraConsulta = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var consultasIniciadas = 0;
        var consultasEnCurso = 0;
        var solapamientos = 0;

        _mockClient
            .Setup(c => c.GetModifiedMatchesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                var numero = Interlocked.Increment(ref consultasIniciadas);
                var enCurso = Interlocked.Increment(ref consultasEnCurso);
                if (enCurso > 1) Interlocked.Increment(ref solapamientos);

                if (numero == 1)
                {
                    primeraConsultaIniciada.TrySetResult(true);
                    await liberarPrimeraConsulta.Task;
                }

                Interlocked.Decrement(ref consultasEnCurso);
                return (IReadOnlyList<ProviderMatchDto>)new[] { providerMatch };
            });

        var servicio = CreateService();

        // Act: la primera llamada se queda dentro de la consulta al proveedor; la segunda debe esperar el candado.
        var primera = servicio.SyncDeltaAsync();
        await primeraConsultaIniciada.Task;

        var segunda = servicio.SyncDeltaAsync();
        await Task.Delay(200);
        var iniciadasMientrasLaPrimeraRetiene = Volatile.Read(ref consultasIniciadas);

        liberarPrimeraConsulta.TrySetResult(true);
        await Task.WhenAll(primera, segunda);

        // Assert
        iniciadasMientrasLaPrimeraRetiene.Should().Be(1);
        consultasIniciadas.Should().Be(2);
        solapamientos.Should().Be(0);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // ARRANGE
    // ═══════════════════════════════════════════════════════════════════════════

    private ProviderSyncService CreateService() => new(
        _mockUnitOfWork.Object,
        _mockClient.Object,
        _mockClassifier.Object,
        _mockWeekBuilder.Object,
        _mockStatusMapper.Object,
        _mockLogger.Object);

    private ProviderSyncState ArrangeState(DateTime? cutoff = null)
    {
        var state = new ProviderSyncState
        {
            Id = 1,
            Provider = ProviderSyncService.Provider,
            LastModifiedCutoffUtc = cutoff,
            Active = true
        };

        _mockStates.Setup(s => s.GetAsync(ProviderSyncService.Provider)).ReturnsAsync(state);
        return state;
    }

    /// <summary>Liga, temporada, etapa existente y su jornada, con el aspecto por defecto.</summary>
    private CompetitionStage ArrangeCompetition(int existingWeekNumber = 1)
    {
        var league = new League
        {
            Id = LeagueId,
            Name = "LEC",
            Provider = ProviderSyncService.Provider,
            ProviderLeagueId = ProviderLeagueId,
            EspnApiPath = "",
            Active = true
        };

        var season = new Season
        {
            Id = 20,
            LeagueId = LeagueId,
            Name = "LEC Summer 2026",
            ProviderSerieId = ProviderSerieId,
            Active = true
        };

        var stage = new CompetitionStage
        {
            Id = 500,
            SeasonId = season.Id,
            ProviderTournamentId = ProviderTournamentId,
            Name = "Playoffs",
            Kind = StageKinds.DoubleElim,
            Order = 1,
            HasBracket = false,
            Active = true
        };

        var week = new Week
        {
            Id = 100,
            SeasonId = season.Id,
            WeekNumber = existingWeekNumber,
            Name = "Semana 1",
            Label = "Semana 1",
            StageId = stage.Id,
            Status = "DRAFT",
            StartDate = BaseDate.AddDays(-1),
            EndDate = BaseDate.AddDays(1),
            Active = true
        };

        _mockLeagues.Setup(l => l.GetByProviderLeagueIdAsync(ProviderLeagueId)).ReturnsAsync(league);
        _mockSeasons.Setup(s => s.GetByProviderSerieIdAsync(LeagueId, ProviderSerieId)).ReturnsAsync(season);
        _mockStages.Setup(s => s.GetBySeasonAsync(season.Id)).ReturnsAsync(new List<CompetitionStage> { stage });
        _mockWeeks.Setup(w => w.GetBySeasonAsync(season.Id)).ReturnsAsync(new List<Week> { week });

        _week = week;
        return stage;
    }

    private void ArrangeDelta(params ProviderMatchDto[] matches)
    {
        _mockClient
            .Setup(c => c.GetModifiedMatchesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(matches);
    }

    /// <summary>Liga de proveedor sin series nuevas en el proveedor y las temporadas que devuelve el repositorio.</summary>
    private void ArrangeProviderLeague(params Season[] seasons)
    {
        var league = new League
        {
            Id = LeagueId,
            Name = "LEC",
            Provider = ProviderSyncService.Provider,
            ProviderLeagueId = ProviderLeagueId,
            EspnApiPath = "",
            Active = true
        };

        _mockLeagues.Setup(l => l.GetActiveLeaguesWithSportAsync()).ReturnsAsync(new List<League> { league });
        _mockClient.Setup(c => c.GetLeagueSeriesAsync(ProviderLeagueId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ProviderSerieDto>());
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(seasons);
    }

    /// <summary>Temporada de la liga de pruebas, con serie de proveedor opcional y bandera de vigencia.</summary>
    private static Season CreateSeason(
        int id,
        long? providerSerieId,
        DateTime? startDate,
        DateTime? endDate,
        bool isCurrent) => new()
        {
            Id = id,
            LeagueId = LeagueId,
            Name = $"LEC serie {id}",
            SeasonType = 1,
            ProviderSerieId = providerSerieId,
            StartDate = startDate,
            EndDate = endDate,
            IsCurrent = isCurrent,
            Active = true
        };

    private void ArrangeSerieTournaments()
    {
        _mockClient
            .Setup(c => c.GetSerieTournamentsAsync(ProviderSerieId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ProviderTournamentDto>
            {
                new(ProviderTournamentId, "Playoffs", ProviderSerieId, false, BaseDate, BaseDate.AddDays(20))
            });
    }

    private void ArrangeTournamentMatches(params ProviderMatchDto[] tournamentMatches)
    {
        _mockClient
            .Setup(c => c.GetTournamentMatchesAsync(ProviderTournamentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(tournamentMatches);
    }

    private void ArrangePlan(params long[] matchIds)
    {
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>
            {
                new(1, "Semana 1", BaseDate.AddDays(-1), BaseDate.AddDays(1), matchIds)
            });
    }

    /// <summary>Partido del proveedor con dos oponentes y marcador 3-1 por defecto.</summary>
    private static ProviderMatchDto CreateMatch(
        long id = 1001,
        int numberOfGames = 5,
        string status = "finished",
        long? winnerTeamId = 11,
        IReadOnlyList<ProviderOpponentDto>? opponents = null,
        DateTime? scheduledAt = null,
        IReadOnlyList<ProviderResultDto>? results = null)
    {
        opponents ??= new List<ProviderOpponentDto>
        {
            new(11, "T1", "T1 Esports", "https://cdn.example/t1.png"),
            new(12, "GEN", "Gen.G", "https://cdn.example/gen.png")
        };

        results ??= new List<ProviderResultDto> { new(11, 3), new(12, 1) };

        return new ProviderMatchDto(
            id,
            "Grand final: T1 vs GEN",
            scheduledAt ?? BaseDate,
            status,
            numberOfGames,
            ProviderTournamentId,
            ProviderSerieId,
            ProviderLeagueId,
            opponents,
            results,
            winnerTeamId,
            Array.Empty<ProviderPrevMatchDto>(),
            false,
            BaseDate.AddHours(1));
    }
}
