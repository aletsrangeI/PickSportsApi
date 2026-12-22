using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Providers;
using FluentAssertions;
using Interface.Persistence;
using Interface.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using UseCases;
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
    private readonly List<CompetitionStage> _insertedStages = new();
    private Week? _week;
    private int _nextEntityId = 1000;

    /// <summary>
    /// Filas que devuelve la relectura por identificador. Por defecto son las mismas instancias que
    /// entrega el resto de consultas; las pruebas de frescura registran aquí una copia distinta.
    /// </summary>
    private readonly Dictionary<int, Week> _freshWeeks = new();
    private readonly Dictionary<int, Season> _freshSeasons = new();
    private readonly Dictionary<int, CompetitionStage> _freshStages = new();
    private readonly Dictionary<int, DbMatch> _freshMatches = new();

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

        _mockSeasons.Setup(s => s.GetAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => _freshSeasons.TryGetValue(id, out var season) ? season : null!);
        _mockStages.Setup(s => s.GetAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => _freshStages.TryGetValue(id, out var stage) ? stage : null!);
        _mockWeeks.Setup(w => w.GetAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => _freshWeeks.TryGetValue(id, out var week) ? week : null!);
        _mockMatches.Setup(m => m.GetAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => _freshMatches.TryGetValue(id, out var match) ? match : null!);

        _mockStages.Setup(s => s.InsertAsync(It.IsAny<CompetitionStage>()))
            .Callback<CompetitionStage>(stage =>
            {
                stage.Id = ++_nextEntityId;
                _insertedStages.Add(stage);
                _freshStages[stage.Id] = stage;
            })
            .ReturnsAsync(true);

        _mockWeeks.Setup(w => w.InsertAsync(It.IsAny<Week>()))
            .Callback<Week>(week =>
            {
                week.Id = ++_nextEntityId;
                _insertedWeeks.Add(week);
                _freshWeeks[week.Id] = week;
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
                _freshMatches[match.Id] = match;
            })
            .ReturnsAsync(true);

        _mockClassifier
            .Setup(c => c.Classify(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>()))
            .Returns(StageKinds.Groups);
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
        ArrangeExistingMatches(existing);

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
    public async Task SyncDeltaAsync_ConPartidoQueElPlanMueveAOtraJornada_NoCreaJornadaYConservaLaOriginal()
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
        ArrangeExistingMatches(existing);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert: la etiqueta nueva no aporta ningún partido nuevo y no debe nacer vacía.
        _insertedWeeks.Should().BeEmpty();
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
        _mockLogger.Verify(
            l => l.LogWarning(It.Is<string>(m => m.Contains("sin ganador")), It.IsAny<object[]>()),
            Times.Once);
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
        ArrangeExistingMatches(existing);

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
        _freshStages[etapaPrevia.Id] = etapaPrevia;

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

    // ── 13c. Ventana de descubrimiento configurable (SPEC-028, ola 13) ───────

    [Fact]
    public async Task DiscoverNewSeriesAsync_SerieTerminadaHaceDiezDias_NoEntraConLosPredeterminadosYSiConTreintaDeRetrospectiva()
    {
        // Arrange: cerró hace 10 días, fuera de los 3 días predeterminados.
        var serie = new ProviderSerieDto(
            ProviderSerieId,
            ProviderLeagueId,
            "Spring 2026",
            2026,
            "Spring",
            DateTime.UtcNow.AddDays(-40),
            DateTime.UtcNow.AddDays(-10));
        ArrangeLeagueWithSeries(serie);

        // Act
        var conPredeterminados = await CreateService().DiscoverNewSeriesAsync();
        var conTreintaDias = await CreateService(WindowOptions(lookbackDays: 30)).DiscoverNewSeriesAsync();

        // Assert: la serie solo se descubre cuando la retrospectiva configurada la alcanza.
        conPredeterminados.Should().Be(0);
        conTreintaDias.Should().Be(1);
        _mockSeasons.Verify(s => s.InsertAsync(It.IsAny<Season>()), Times.Once);
    }

    [Fact]
    public async Task DiscoverNewSeriesAsync_SerieQueEmpiezaEnNoventaDias_NoEntraConSesentaDeAnticipacionYSiConCientoVeinte()
    {
        // Arrange: arranca en 90 días, fuera de los 60 predeterminados.
        var serie = new ProviderSerieDto(
            ProviderSerieId,
            ProviderLeagueId,
            "Worlds 2027",
            2027,
            "Worlds",
            DateTime.UtcNow.AddDays(90),
            DateTime.UtcNow.AddDays(120));
        ArrangeLeagueWithSeries(serie);

        // Act
        var conPredeterminados = await CreateService().DiscoverNewSeriesAsync();
        var conCientoVeinteDias = await CreateService(WindowOptions(lookaheadDays: 120)).DiscoverNewSeriesAsync();

        // Assert
        conPredeterminados.Should().Be(0);
        conCientoVeinteDias.Should().Be(1);
        _mockSeasons.Verify(s => s.InsertAsync(It.IsAny<Season>()), Times.Once);
    }

    [Fact]
    public void BuildPandaScoreOptions_ConVentanaValida_LaRespetaYDescartaNegativosYNoNumericos()
    {
        // Act
        var validas = ResolvePandaScoreOptions(
            ("PandaScore:DiscoveryLookbackDays", "30"),
            ("PandaScore:DiscoveryLookaheadDays", "120"));

        var invalidas = ResolvePandaScoreOptions(
            ("PandaScore:DiscoveryLookbackDays", "-5"),
            ("PandaScore:DiscoveryLookaheadDays", "muchos"));

        // Assert: un valor válido manda; uno negativo o no numérico deja el predeterminado.
        validas.DiscoveryLookbackDays.Should().Be(30);
        validas.DiscoveryLookaheadDays.Should().Be(120);
        invalidas.DiscoveryLookbackDays.Should().Be(3);
        invalidas.DiscoveryLookaheadDays.Should().Be(60);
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

        // El escenario debe tener realmente un partido sin fecha: el plan sí trae fechas, así que la
        // jornada solo puede evitarse mirando el partido del proveedor.
        sinFecha.ScheduledAtUtc.Should().BeNull();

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
        var primeraConsultaTerminada = 0;

        _mockClient
            .Setup(c => c.GetModifiedMatchesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                var numero = Interlocked.Increment(ref consultasIniciadas);
                var enCurso = Interlocked.Increment(ref consultasEnCurso);
                if (enCurso > 1) Interlocked.Increment(ref solapamientos);

                // La segunda consulta solo puede empezar cuando la primera ya salió de la suya.
                if (numero == 2 && Volatile.Read(ref primeraConsultaTerminada) == 0)
                {
                    Interlocked.Increment(ref solapamientos);
                }

                if (numero == 1)
                {
                    primeraConsultaIniciada.TrySetResult(true);
                    await liberarPrimeraConsulta.Task;
                    Volatile.Write(ref primeraConsultaTerminada, 1);
                }

                Interlocked.Decrement(ref consultasEnCurso);
                return (IReadOnlyList<ProviderMatchDto>)new[] { providerMatch };
            });

        var servicio = CreateService();

        // Act: la primera llamada se queda dentro de la consulta al proveedor; la segunda debe esperar el
        // candado. No hay esperas por tiempo: la cadena de la segunda llamada es síncrona hasta la consulta,
        // así que si el candado no la retuviera ya habría incrementado el contador.
        var primera = servicio.SyncDeltaAsync();
        await primeraConsultaIniciada.Task;

        var segunda = servicio.SyncDeltaAsync();
        var iniciadasMientrasLaPrimeraRetiene = Volatile.Read(ref consultasIniciadas);

        liberarPrimeraConsulta.TrySetResult(true);
        await Task.WhenAll(primera, segunda);

        // Assert
        iniciadasMientrasLaPrimeraRetiene.Should().Be(1);
        consultasIniciadas.Should().Be(2);
        solapamientos.Should().Be(0);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 16. LA ESCRITURA NO DEVUELVE LA FILA A LOS VALORES LEÍDOS AL INICIO (R1)
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task SyncDeltaAsync_ConJornadaBloqueadaDespuesDeLaLectura_ConservaElEstadoYActualizaLasFechas()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();

        // La copia del ciclo dice DRAFT; la fila fresca ya está bloqueada por el worker de ciclo de vida.
        var fresca = new Week
        {
            Id = _week!.Id,
            SeasonId = _week.SeasonId,
            WeekNumber = _week.WeekNumber,
            Name = _week.Name,
            Label = _week.Label,
            StageId = _week.StageId,
            Status = "LOCKED",
            LockedAt = BaseDate.AddHours(-2),
            StartDate = _week.StartDate,
            EndDate = _week.EndDate,
            Active = true
        };
        _mockWeeks.Setup(w => w.GetAsync(fresca.Id)).ReturnsAsync(fresca);
        _mockWeeks.Setup(w => w.UpdateAsync(It.IsAny<Week>())).ReturnsAsync(true);

        var nuevaFecha = BaseDate.AddDays(3);
        var providerMatch = CreateMatch(id: 1002, scheduledAt: nuevaFecha);
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _mockWeeks.Verify(w => w.UpdateAsync(_week!), Times.Never);
        _mockWeeks.Verify(
            w => w.UpdateAsync(It.Is<Week>(week => week.Id == fresca.Id
                && week.Status == "LOCKED"
                && week.LockedAt == BaseDate.AddHours(-2)
                && week.StartDate == nuevaFecha
                && week.EndDate == nuevaFecha
                && week.FirstGameUtc == nuevaFecha)),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConTemporadaFinalizadaDespuesDeLaLectura_ConservaIsFinishedAlRefrescarLaVigente()
    {
        // Arrange
        var terminada = CreateSeason(101, 9001, DateTime.UtcNow.AddDays(-90), DateTime.UtcNow.AddDays(-30), isCurrent: true);
        var enCurso = CreateSeason(102, 9002, DateTime.UtcNow.AddDays(-5), DateTime.UtcNow.AddDays(20), isCurrent: false);
        ArrangeProviderLeague(terminada, enCurso);

        // El administrador la finalizó entre la lectura del ciclo y la escritura.
        var fresca = CreateSeason(101, 9001, terminada.StartDate, terminada.EndDate, isCurrent: true);
        fresca.IsFinished = true;
        fresca.FinishedAtUtc = DateTime.UtcNow.AddMinutes(-5);
        _mockSeasons.Setup(s => s.GetAsync(101)).ReturnsAsync(fresca);

        var actualizadas = new List<Season>();
        _mockSeasons.Setup(s => s.UpdateAsync(It.IsAny<Season>()))
            .Callback<Season>(season => actualizadas.Add(season))
            .ReturnsAsync(true);

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert
        var actualizada = actualizadas.Single(season => season.Id == 101);
        actualizada.Should().BeSameAs(fresca);
        actualizada.IsCurrent.Should().BeFalse();
        actualizada.IsFinished.Should().BeTrue();
        actualizada.FinishedAtUtc.Should().NotBeNull();
        terminada.IsFinished.Should().BeFalse();
    }

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoMarcadoDespuesDeLaLectura_ConservaLosCamposQueNoGestiona()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch();
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        var existente = new DbMatch
        {
            Id = 777,
            WeekId = 100,
            EspnGameId = "ps:1001",
            DateUtc = BaseDate,
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            IsUpset = false,
            Venue = "Estadio viejo",
            Active = true
        };
        ArrangeExistingMatches(existente);

        var fresca = new DbMatch
        {
            Id = 777,
            WeekId = 100,
            EspnGameId = "ps:1001",
            DateUtc = BaseDate,
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            IsUpset = true,
            Venue = "Arena nueva",
            Active = true
        };
        _mockMatches.Setup(m => m.GetAsync(777)).ReturnsAsync(fresca);

        var actualizadas = new List<DbMatch>();
        _mockMatches.Setup(m => m.UpdateAsync(It.IsAny<DbMatch>()))
            .Callback<DbMatch>(match => actualizadas.Add(match))
            .ReturnsAsync(true);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var actualizada = actualizadas.Should().ContainSingle().Subject;
        actualizada.Should().BeSameAs(fresca);
        actualizada.StatusState.Should().Be("post");
        actualizada.HomeScore.Should().Be(3);
        actualizada.AwayScore.Should().Be(1);
        actualizada.IsUpset.Should().BeTrue();
        actualizada.Venue.Should().Be("Arena nueva");
        existente.IsUpset.Should().BeFalse();
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 17. JORNADAS QUE NO SE CREAN VACÍAS Y FECHAS DE SUS PARTIDOS REALES (R2)
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task SyncDeltaAsync_ConEtiquetaNuevaCuyosPartidosYaExistenEnOtraJornada_NoCreaJornada()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch();
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>
            {
                new(2, "Semana 2", BaseDate.AddDays(2), BaseDate.AddDays(4), new List<long> { providerMatch.Id })
            });
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // El partido ya existe y cuelga de la jornada 100: una reprogramación movió el hueco de la etiqueta.
        ArrangeExistingMatches(new DbMatch
        {
            Id = 777,
            WeekId = 100,
            EspnGameId = "ps:1001",
            DateUtc = BaseDate,
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            Active = true
        });

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _insertedWeeks.Should().BeEmpty();
        _mockWeeks.Verify(w => w.InsertAsync(It.IsAny<Week>()), Times.Never);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConPartidoNuevoEnJornadaExistente_ConservaSusPartidosYExtiendeElFin()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();

        var antiguo = new DbMatch
        {
            Id = 900,
            WeekId = _week!.Id,
            EspnGameId = "ps:900",
            DateUtc = BaseDate.AddDays(-3),
            StatusState = "pre",
            HomeTeamId = 1,
            AwayTeamId = 2,
            Active = true
        };
        _week.Matches.Add(antiguo);
        _freshMatches[antiguo.Id] = antiguo;

        var nuevaFecha = BaseDate.AddDays(5);
        var providerMatch = CreateMatch(id: 1002, scheduledAt: nuevaFecha);
        ArrangePlan(providerMatch.Id);
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        Week? actualizada = null;
        _mockWeeks.Setup(w => w.UpdateAsync(It.IsAny<Week>()))
            .Callback<Week>(week => actualizada = week)
            .ReturnsAsync(true);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _insertedWeeks.Should().BeEmpty();
        _week.Matches.Should().ContainSingle(match => match.EspnGameId == "ps:900");
        actualizada.Should().NotBeNull();
        actualizada!.StartDate.Should().Be(BaseDate.AddDays(-3));
        actualizada.EndDate.Should().Be(nuevaFecha);
        actualizada.FirstGameUtc.Should().Be(BaseDate.AddDays(-3));
        _insertedMatches.Should().ContainSingle().Which.WeekId.Should().Be(_week.Id);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConEtiquetaNuevaConPartidosNuevos_CreaLaJornadaConLasFechasDeSusPartidos()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        var providerMatch = CreateMatch(id: 1002, scheduledAt: BaseDate.AddDays(2));
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>
            {
                new(2, "Semana 2", BaseDate.AddDays(2), BaseDate.AddDays(4), new List<long> { providerMatch.Id })
            });
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        var nueva = _insertedWeeks.Should().ContainSingle().Subject;
        nueva.Label.Should().Be("Semana 2");
        nueva.WeekNumber.Should().Be(2);
        nueva.StartDate.Should().Be(BaseDate.AddDays(2));
        nueva.EndDate.Should().Be(BaseDate.AddDays(2));
        _insertedMatches.Should().ContainSingle().Which.WeekId.Should().Be(nueva.Id);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 18. EL KIND DEL CLASIFICADOR SE PERSISTE Y ALIMENTA AL CONSTRUCTOR DE JORNADAS (R3)
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task SyncDeltaAsync_ConTorneoConLlave_GuardaElKindDoubleElimYLoPasaAlPlanificador()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        _mockStages.Setup(s => s.GetBySeasonAsync(20)).ReturnsAsync(new List<CompetitionStage>());

        _mockClassifier
            .Setup(c => c.Classify(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>()))
            .Returns(StageKinds.DoubleElim);
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>());

        var providerMatch = CreateMatch();
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments(hasBracket: true);
        ArrangeTournamentMatches(providerMatch);
        _mockClient
            .Setup(c => c.GetBracketAsync(ProviderTournamentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ProviderMatchDto>());

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _mockStages.Verify(
            s => s.InsertAsync(It.Is<CompetitionStage>(stage => stage.Kind == StageKinds.DoubleElim)),
            Times.Once);
        _mockWeekBuilder.Verify(
            b => b.Build(
                StageKinds.DoubleElim,
                It.IsAny<IReadOnlyList<ProviderMatchDto>>(),
                It.IsAny<IReadOnlyList<ProviderMatchDto>?>()),
            Times.Once);
    }

    [Fact]
    public async Task SyncDeltaAsync_ConTorneoSinLlave_GuardaElKindRoundRobinYLoPasaAlPlanificador()
    {
        // Arrange
        ArrangeState();
        ArrangeCompetition();
        _mockStages.Setup(s => s.GetBySeasonAsync(20)).ReturnsAsync(new List<CompetitionStage>());

        _mockClassifier
            .Setup(c => c.Classify(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>()))
            .Returns(StageKinds.RoundRobin);
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns(new List<WeekPlan>());

        var providerMatch = CreateMatch();
        ArrangeDelta(providerMatch);
        ArrangeSerieTournaments();
        ArrangeTournamentMatches(providerMatch);

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert
        _mockStages.Verify(
            s => s.InsertAsync(It.Is<CompetitionStage>(stage => stage.Kind == StageKinds.RoundRobin)),
            Times.Once);
        _mockWeekBuilder.Verify(
            b => b.Build(
                StageKinds.RoundRobin,
                It.IsAny<IReadOnlyList<ProviderMatchDto>>(),
                It.IsAny<IReadOnlyList<ProviderMatchDto>?>()),
            Times.Once);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 19. LAS JORNADAS SE NUMERAN EN EL ORDEN CRONOLÓGICO REAL DE LAS ETAPAS (OC-C)
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task DiscoverNewSeriesAsync_ConPlayoffsAntesQueLaFaseRegularEnElProveedor_NumeraPrimeroLaFaseRegular()
    {
        // Arrange: el proveedor lista Playoffs primero, pero su primer partido es 20 días después.
        var serie = CreateProviderSerie();
        var playoffs = CreateTournament(21814, "Playoffs", BaseDate.AddDays(19), BaseDate.AddDays(20));
        var faseRegular = CreateTournament(21813, "Fase regular", BaseDate.AddDays(-1), BaseDate.AddDays(1));

        var partidoPlayoffs = CreateMatch(id: 2001, tournamentId: playoffs.Id, scheduledAt: BaseDate.AddDays(20));
        var partidoRegular = CreateMatch(id: 1001, tournamentId: faseRegular.Id, scheduledAt: BaseDate.AddDays(1));

        ArrangeLeagueWithTournaments(
            serie, (playoffs, new[] { partidoPlayoffs }), (faseRegular, new[] { partidoRegular }));
        ArrangePlanPerTournament();

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert: la jornada de la fase regular nace antes que la de Playoffs, no en el orden del proveedor.
        var etapaRegular = _insertedStages.Should().ContainSingle(s => s.Name == "Fase regular").Which;
        var etapaPlayoffs = _insertedStages.Should().ContainSingle(s => s.Name == "Playoffs").Which;

        _insertedWeeks.Should().HaveCount(2);
        _insertedWeeks.Single(w => w.StageId == etapaRegular.Id).WeekNumber.Should().Be(1);
        _insertedWeeks.Single(w => w.StageId == etapaPlayoffs.Id).WeekNumber.Should().Be(2);
    }

    [Fact]
    public async Task DiscoverNewSeriesAsync_ConTorneoSinFechas_ProcesaEseTorneoAlFinal()
    {
        // Arrange: el torneo sin fechas llega primero en el orden del proveedor.
        var serie = CreateProviderSerie();
        var sinFechas = CreateTournament(21815, "Torneo sin fechas", null, null);
        var playoffs = CreateTournament(21814, "Playoffs", BaseDate.AddDays(19), BaseDate.AddDays(20));
        var faseRegular = CreateTournament(21813, "Fase regular", BaseDate.AddDays(-1), BaseDate.AddDays(1));

        var partidoSinFecha = CreateMatchWithoutDate(3001, sinFechas.Id);
        var partidoPlayoffs = CreateMatch(id: 2001, tournamentId: playoffs.Id, scheduledAt: BaseDate.AddDays(20));
        var partidoRegular = CreateMatch(id: 1001, tournamentId: faseRegular.Id, scheduledAt: BaseDate.AddDays(1));

        ArrangeLeagueWithTournaments(
            serie,
            (sinFechas, new[] { partidoSinFecha }),
            (playoffs, new[] { partidoPlayoffs }),
            (faseRegular, new[] { partidoRegular }));
        ArrangePlanPerTournament();

        // Act
        await CreateService().DiscoverNewSeriesAsync();

        // Assert: el torneo sin fechas se crea al final, después de los dos que sí tienen calendario.
        _insertedStages.Should().HaveCount(3);
        _insertedStages[^1].Name.Should().Be("Torneo sin fechas");
        _insertedStages[^1].FirstMatchUtc.Should().BeNull();
        _insertedStages[..2].Select(s => s.Name).Should().Equal("Fase regular", "Playoffs");
        _insertedWeeks.Select(w => w.WeekNumber).Should().BeEquivalentTo(new[] { 1, 2 });
    }

    [Fact]
    public async Task SyncDeltaAsync_ConDosTorneosNuevosDeLaMismaSerie_NumeraAntesElDePrimerPartidoMasTemprano()
    {
        // Arrange: la temporada ya existe, pero ninguna de sus dos etapas. El delta trae primero Playoffs.
        ArrangeState();
        ArrangeCompetition();
        _mockStages.Setup(s => s.GetBySeasonAsync(20)).ReturnsAsync(new List<CompetitionStage>());
        _mockWeeks.Setup(w => w.GetBySeasonAsync(20)).ReturnsAsync(new List<Week>());

        var playoffs = CreateTournament(21814, "Playoffs", BaseDate.AddDays(19), BaseDate.AddDays(20));
        var faseRegular = CreateTournament(21813, "Fase regular", BaseDate.AddDays(-1), BaseDate.AddDays(1));

        var partidoPlayoffs = CreateMatch(id: 2001, tournamentId: playoffs.Id, scheduledAt: BaseDate.AddDays(20));
        var partidoRegular = CreateMatch(id: 1001, tournamentId: faseRegular.Id, scheduledAt: BaseDate.AddDays(1));

        ArrangeDelta(partidoPlayoffs, partidoRegular);
        _mockClient.Setup(c => c.GetSerieTournamentsAsync(ProviderSerieId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ProviderTournamentDto> { playoffs, faseRegular });
        _mockClient.Setup(c => c.GetTournamentMatchesAsync(playoffs.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { partidoPlayoffs });
        _mockClient.Setup(c => c.GetTournamentMatchesAsync(faseRegular.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { partidoRegular });
        ArrangePlanPerTournament();

        // Act
        await CreateService().SyncDeltaAsync();

        // Assert: la etapa y la jornada de la fase regular se crean antes, pese al orden del delta.
        var etapaRegular = _insertedStages.Should().ContainSingle(s => s.Name == "Fase regular").Which;
        var etapaPlayoffs = _insertedStages.Should().ContainSingle(s => s.Name == "Playoffs").Which;

        _insertedWeeks.Should().HaveCount(2);
        _insertedWeeks.Single(w => w.StageId == etapaRegular.Id).WeekNumber.Should().Be(1);
        _insertedWeeks.Single(w => w.StageId == etapaPlayoffs.Id).WeekNumber.Should().Be(2);
        etapaRegular.Order.Should().Be(1);
        etapaPlayoffs.Order.Should().Be(2);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // ARRANGE
    // ═══════════════════════════════════════════════════════════════════════════

    private ProviderSyncService CreateService(IOptions<PandaScoreOptions>? options = null) => new(
        _mockUnitOfWork.Object,
        _mockClient.Object,
        _mockClassifier.Object,
        _mockWeekBuilder.Object,
        _mockStatusMapper.Object,
        _mockLogger.Object,
        options);

    /// <summary>Opciones con solo la ventana de descubrimiento cambiada (el resto, predeterminado).</summary>
    private static IOptions<PandaScoreOptions> WindowOptions(int lookbackDays = 3, int lookaheadDays = 60) =>
        Options.Create(new PandaScoreOptions
        {
            DiscoveryLookbackDays = lookbackDays,
            DiscoveryLookaheadDays = lookaheadDays
        });

    /// <summary>
    /// Opciones reales armadas por <c>AddApplicationServices</c> desde una configuración en memoria:
    /// es la única forma de probar <c>BuildPandaScoreOptions</c> sin abrirla al público.
    /// </summary>
    private static PandaScoreOptions ResolvePandaScoreOptions(params (string Key, string Value)[] values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplicationServices();

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<PandaScoreOptions>();
    }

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

        // La relectura por identificador devuelve la misma fila salvo que una prueba registre otra copia.
        _freshSeasons[season.Id] = season;
        _freshStages[stage.Id] = stage;
        _freshWeeks[week.Id] = week;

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

    /// <summary>Liga de proveedor cuyo catálogo trae una única serie y ninguna temporada registrada.</summary>
    private void ArrangeLeagueWithSeries(ProviderSerieDto serie)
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
            .ReturnsAsync(new List<ProviderSerieDto> { serie });
        _mockClient.Setup(c => c.GetSerieTournamentsAsync(serie.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ProviderTournamentDto>());
        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season>());
        _mockSeasons.Setup(s => s.GetByProviderSerieIdAsync(LeagueId, serie.Id)).ReturnsAsync((Season?)null);
        _mockSeasons.Setup(s => s.InsertAsync(It.IsAny<Season>())).ReturnsAsync(true);
    }

    /// <summary>
    /// Liga de proveedor con una serie nueva cuyos torneos llegan en el orden indicado, cada uno con sus
    /// partidos. La temporada nace sin etapas ni jornadas registradas.
    /// </summary>
    private void ArrangeLeagueWithTournaments(
        ProviderSerieDto serie,
        params (ProviderTournamentDto Tournament, ProviderMatchDto[] Matches)[] tournaments)
    {
        ArrangeLeagueWithSeries(serie);

        _mockClient.Setup(c => c.GetSerieTournamentsAsync(serie.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(tournaments.Select(t => t.Tournament).ToList());

        foreach (var (tournament, matches) in tournaments)
        {
            _mockClient.Setup(c => c.GetTournamentMatchesAsync(tournament.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(matches);
        }

        _mockSeasons.Setup(s => s.InsertAsync(It.IsAny<Season>()))
            .Callback<Season>(season =>
            {
                season.Id = 20;
                _freshSeasons[season.Id] = season;
            })
            .ReturnsAsync(true);

        _mockWeeks.Setup(w => w.GetBySeasonAsync(It.IsAny<int>())).ReturnsAsync(new List<Week>());
    }

    /// <summary>
    /// Constructor de jornadas que devuelve una jornada por etapa con el partido recibido. Sirve para
    /// series con varios torneos: cada uno recibe su propia etiqueta, derivada de su partido.
    /// </summary>
    private void ArrangePlanPerTournament()
    {
        _mockWeekBuilder
            .Setup(b => b.Build(It.IsAny<string>(), It.IsAny<IReadOnlyList<ProviderMatchDto>>(), It.IsAny<IReadOnlyList<ProviderMatchDto>?>()))
            .Returns((string kind, IReadOnlyList<ProviderMatchDto> matches, IReadOnlyList<ProviderMatchDto>? bracket) =>
            {
                var fechas = matches
                    .Where(m => m.ScheduledAtUtc.HasValue)
                    .Select(m => m.ScheduledAtUtc!.Value)
                    .ToList();

                var inicio = fechas.Count > 0 ? fechas.Min() : BaseDate;
                var fin = fechas.Count > 0 ? fechas.Max() : BaseDate;

                return new List<WeekPlan>
                {
                    new(1, $"Semana {matches[0].Id}", inicio, fin, new List<long> { matches[0].Id })
                };
            });
    }

    /// <summary>Serie del proveedor con la ventana del descubrimiento predeterminado abierta.</summary>
    private static ProviderSerieDto CreateProviderSerie() => new(
        ProviderSerieId,
        ProviderLeagueId,
        "Summer 2026",
        2026,
        "Summer",
        DateTime.UtcNow.AddDays(-30),
        DateTime.UtcNow.AddDays(60));

    private static ProviderTournamentDto CreateTournament(
        long id, string name, DateTime? beginAt, DateTime? endAt) =>
        new(id, name, ProviderSerieId, false, beginAt, endAt);

    /// <summary>Temporada de la liga de pruebas, con serie de proveedor opcional y bandera de vigencia.</summary>
    private Season CreateSeason(
        int id,
        long? providerSerieId,
        DateTime? startDate,
        DateTime? endDate,
        bool isCurrent)
    {
        var season = new Season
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

        _freshSeasons[id] = season;
        return season;
    }

    /// <summary>Partidos ya guardados: alimentan la consulta por identificador y la relectura por id.</summary>
    private void ArrangeExistingMatches(params DbMatch[] matches)
    {
        foreach (var match in matches)
        {
            _freshMatches[match.Id] = match;
        }

        _mockMatches.Setup(m => m.GetByEspnGameIdsAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(matches.ToList());
    }

    private void ArrangeSerieTournaments(bool hasBracket = false)
    {
        _mockClient
            .Setup(c => c.GetSerieTournamentsAsync(ProviderSerieId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ProviderTournamentDto>
            {
                new(ProviderTournamentId, "Playoffs", ProviderSerieId, hasBracket, BaseDate, BaseDate.AddDays(20))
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
        IReadOnlyList<ProviderResultDto>? results = null,
        long tournamentId = ProviderTournamentId)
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
            tournamentId,
            ProviderSerieId,
            ProviderLeagueId,
            opponents,
            results,
            winnerTeamId,
            Array.Empty<ProviderPrevMatchDto>(),
            false,
            BaseDate.AddHours(1));
    }

    /// <summary>
    /// Partido del proveedor todavía sin fecha programada (el <c>begin_at</c> es nulo): no genera
    /// jornada ni partido, pero su torneo sí crea etapa.
    /// </summary>
    private static ProviderMatchDto CreateMatchWithoutDate(long id, long tournamentId) => new(
        id,
        "Semifinal: TBD vs TBD",
        null,
        "not_started",
        5,
        tournamentId,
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
        BaseDate);
}
