using Common;
using Domain.Entities;
using FluentAssertions;
using Interface.Persistence;
using Interface.UseCases;
using Moq;
using UseCases.Broadcasters;
using UseCases.Espn;
using WebApi.BackgroundServices;
using Xunit;
using DbMatch = Domain.Entities.Match;

namespace PickSportsApi.UnitTests.UseCasesTests.Esports;

/// <summary>
/// Pruebas de la guarda de proveedor (SPEC-028): el flujo de ESPN no debe tocar las ligas de PandaScore
/// ni en el worker de automatización ni en el servicio de sincronización.
/// Patrón tomado de <c>EspnLiveScoreBackgroundWorkerTests</c> (worker con Moq sobre IUnitOfWork) y de
/// <c>BroadcastServiceTests</c> (servicio real con colaboradores simulados).
/// </summary>
public class EspnProviderGuardTests
{
    private const int EspnLeagueId = 10;
    private const int PandascoreLeagueId = 20;
    private const string MensajeProveedor = "La liga no usa ESPN como proveedor";

    // ── Worker de automatización (H1) ─────────────────────────────────────────
    private readonly Mock<IUnitOfWork> _mockUow = new();
    private readonly Mock<IEspnSyncService> _mockEspnSync = new();
    private readonly Mock<INotificationDispatcher> _mockDispatcher = new();
    private readonly Mock<IScoringApplication> _mockScoringApp = new();
    private readonly Mock<IAppLogger<EspnLiveScoreBackgroundWorker>> _mockWorkerLogger = new();
    private readonly Mock<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory> _mockScopeFactory = new();

    private readonly Mock<ISeasonRepository> _mockSeasons = new();
    private readonly Mock<IWeekRepository> _mockWeeks = new();
    private readonly Mock<IMatchRepository> _mockMatches = new();
    private readonly Mock<IQuinielaRepository> _mockQuinielas = new();
    private readonly Mock<IPickRepository> _mockPicks = new();
    private readonly Mock<ILeagueRepository> _mockLeagues = new();
    private readonly Mock<ISportRepository> _mockSports = new();
    private readonly Mock<ICompetitionStageRepository> _mockStages = new();

    // ── Servicio de sincronización de ESPN (H1) ───────────────────────────────
    private readonly Mock<IHttpClientFactory> _mockHttpClientFactory = new();
    private readonly Mock<IUnitOfWork> _mockSyncUow = new();
    private readonly Mock<ISeasonRepository> _mockSyncSeasons = new();
    private readonly Mock<IWeekRepository> _mockSyncWeeks = new();
    private readonly Mock<ILeagueRepository> _mockSyncLeagues = new();
    private readonly Mock<IAppLogger<EspnSyncService>> _mockSyncLogger = new();

    public EspnProviderGuardTests()
    {
        _mockUow.Setup(u => u.Seasons).Returns(_mockSeasons.Object);
        _mockUow.Setup(u => u.Weeks).Returns(_mockWeeks.Object);
        _mockUow.Setup(u => u.Matches).Returns(_mockMatches.Object);
        _mockUow.Setup(u => u.Quinielas).Returns(_mockQuinielas.Object);
        _mockUow.Setup(u => u.Picks).Returns(_mockPicks.Object);
        _mockUow.Setup(u => u.Leagues).Returns(_mockLeagues.Object);
        _mockUow.Setup(u => u.Sports).Returns(_mockSports.Object);
        _mockUow.Setup(u => u.Stages).Returns(_mockStages.Object);

        _mockSyncUow.Setup(u => u.Seasons).Returns(_mockSyncSeasons.Object);
        _mockSyncUow.Setup(u => u.Weeks).Returns(_mockSyncWeeks.Object);
        _mockSyncUow.Setup(u => u.Leagues).Returns(_mockSyncLeagues.Object);

        // SPEC-030: los envíos pasan por el dispatcher; por defecto devuelve un resumen con 1 entrega.
        _mockDispatcher
            .Setup(d => d.DispatchBroadcastAsync(It.IsAny<NotificationBroadcast>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
        _mockDispatcher
            .Setup(d => d.DispatchToUserAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DispatchSummary(1, 1, 0, 0, 1));
    }

    [Fact]
    public async Task ProcessAutomationCycle_ConTemporadasDePandaScoreYEspn_SoloSincronizaConEspnLaDeEspn()
    {
        // Arrange: una temporada de Liga MX (ESPN) sin jornadas activas —la J11 está SCORED y la J12 en
        // DRAFT, así que el self-healing la publica y la sincroniza— y otra de LoL (PANDASCORE) con su
        // jornada publicada, que el worker procesa (consulta sus etapas y la bloquea) pero nunca sincroniza con ESPN.
        // Preparación de la temporada ESPN copiada de
        // ProcessAutomationCycle_TemporadaSinJornadasActivas_AutoPublicaSiguienteEnDraft_SelfHealing.
        var worker = new EspnLiveScoreBackgroundWorker(_mockScopeFactory.Object, _mockWorkerLogger.Object);

        var espnSeason = new Season { Id = 1, LeagueId = EspnLeagueId, Active = true, Name = "Apertura 2026" };
        var lolSeason = new Season { Id = 2, LeagueId = PandascoreLeagueId, Active = true, Name = "LCK 2026" };

        var week11 = new Week { Id = 28, SeasonId = 1, WeekNumber = 11, Status = "SCORED", Active = true };
        var week12 = new Week { Id = 29, SeasonId = 1, WeekNumber = 12, Status = "DRAFT", Active = true };
        var espnMatch = new DbMatch
        {
            Id = 101,
            WeekId = 29,
            DateUtc = DateTime.UtcNow.AddDays(3),
            Active = true
        };

        var lolWeek = new Week
        {
            Id = 200,
            SeasonId = 2,
            WeekNumber = 1,
            Name = "Semana 1",
            Status = "PUBLISHED",
            FirstGameUtc = DateTime.UtcNow.AddMinutes(-5),
            Active = true
        };
        var lolMatch = new DbMatch
        {
            Id = 2001,
            WeekId = 200,
            StatusState = "in",
            DateUtc = DateTime.UtcNow.AddMinutes(-5),
            Active = true
        };

        var quiniela = new Quiniela { Id = 4, LeagueId = EspnLeagueId, Active = true, Name = "Quiniela Oficial" };

        _mockSeasons.Setup(s => s.GetAllAsync()).ReturnsAsync(new List<Season> { espnSeason, lolSeason });
        _mockLeagues.Setup(l => l.GetAsync(EspnLeagueId))
            .ReturnsAsync(new League { Id = EspnLeagueId, Code = "mex.1", Name = "Liga MX", EspnApiPath = "sports/soccer/mex.1", Provider = "ESPN", WeeksCount = 17 });
        _mockLeagues.Setup(l => l.GetAsync(PandascoreLeagueId))
            .ReturnsAsync(new League { Id = PandascoreLeagueId, SportId = 5, Code = "lck", Name = "LCK", Provider = "PANDASCORE", EspnApiPath = string.Empty, WeeksCount = 0 });
        _mockSports.Setup(s => s.GetAsync(5))
            .ReturnsAsync(new Sport { Id = 5, Code = "LOL", Name = "League of Legends", HasDraw = false, Active = true });

        // La temporada de proveedor sí consulta sus etapas (para excluir las jornadas de llave); aquí no tiene.
        _mockStages.Setup(s => s.GetBySeasonAsync(2)).ReturnsAsync(new List<CompetitionStage>());

        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(1)).ReturnsAsync(new List<Week> { week11, week12 });
        _mockWeeks.Setup(w => w.GetBySeasonIdAsync(2)).ReturnsAsync(new List<Week> { lolWeek });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(29)).ReturnsAsync(new List<DbMatch> { espnMatch });
        _mockMatches.Setup(m => m.GetByWeekIdAsync(200)).ReturnsAsync(new List<DbMatch> { lolMatch });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(EspnLeagueId)).ReturnsAsync(new List<Quiniela> { quiniela });
        _mockQuinielas.Setup(q => q.GetByLeagueIdAsync(PandascoreLeagueId)).ReturnsAsync(new List<Quiniela>());
        _mockPicks.Setup(p => p.GetAllPicksForQuinielaAsync(4)).ReturnsAsync(new List<Pick>());

        // Act
        await worker.ProcessAutomationCycleAsync(
            _mockUow.Object,
            _mockEspnSync.Object,
            _mockDispatcher.Object,
            _mockScoringApp.Object,
            default);

        // Assert: solo la jornada de la liga ESPN se sincroniza con ESPN; la de LoL se procesa
        // (sus etapas se consultan y su jornada se bloquea) pero jamás se sincroniza contra ESPN.
        lolWeek.Status.Should().Be("LOCKED");
        _mockStages.Verify(s => s.GetBySeasonAsync(2), Times.Once);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(29, It.IsAny<CancellationToken>()), Times.Once);
        _mockEspnSync.Verify(e => e.SyncWeekAsync(200, It.IsAny<CancellationToken>()), Times.Never);
        _mockEspnSync.Verify(e => e.SyncFullSeasonAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncWeekAsync_ConLigaPandaScore_DevuelveFalloYNoLlamaAEspn()
    {
        // Arrange
        var service = CreateSyncService();

        var league = new League
        {
            Id = PandascoreLeagueId,
            Code = "lck",
            Name = "LCK",
            Provider = "PANDASCORE",
            EspnApiPath = string.Empty,
            WeeksCount = 0
        };
        var season = new Season { Id = 2, LeagueId = PandascoreLeagueId, Name = "LCK 2026" };
        var week = new Week { Id = 200, SeasonId = 2, WeekNumber = 1, Name = "Semana 1" };

        _mockSyncWeeks.Setup(w => w.GetAsync(200)).ReturnsAsync(week);
        _mockSyncSeasons.Setup(s => s.GetAsync(2)).ReturnsAsync(season);
        _mockSyncLeagues.Setup(l => l.GetAsync(PandascoreLeagueId)).ReturnsAsync(league);

        // Act
        var result = await service.SyncWeekAsync(200);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.FallbackLevel.Should().Be("ERROR");
        result.ErrorMessage.Should().Be(MensajeProveedor);
        _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
        _mockSyncUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SyncFullSeasonAsync_ConLigaPandaScore_DevuelveFalloYNoLlamaAEspn()
    {
        // Arrange
        var service = CreateSyncService();

        var league = new League
        {
            Id = PandascoreLeagueId,
            Code = "lec",
            Name = "LEC",
            Provider = "PANDASCORE",
            EspnApiPath = string.Empty,
            WeeksCount = 0
        };
        var season = new Season { Id = 2, LeagueId = PandascoreLeagueId, Name = "LEC Summer 2026" };

        _mockSyncSeasons.Setup(s => s.GetAsync(2)).ReturnsAsync(season);
        _mockSyncLeagues.Setup(l => l.GetAsync(PandascoreLeagueId)).ReturnsAsync(league);

        // Act
        var result = await service.SyncFullSeasonAsync(2);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.FallbackLevel.Should().Be("ERROR");
        result.ErrorMessage.Should().Be(MensajeProveedor);
        _mockHttpClientFactory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
        _mockSyncUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ImportManualJsonAsync_ConLigaPandaScore_DevuelveFalloYNoEscribeNada()
    {
        // Arrange
        var service = CreateSyncService();

        var league = new League
        {
            Id = PandascoreLeagueId,
            Code = "lcs",
            Name = "LCS",
            Provider = "PANDASCORE",
            EspnApiPath = string.Empty,
            WeeksCount = 0
        };
        var season = new Season { Id = 2, LeagueId = PandascoreLeagueId, Name = "LCS Summer 2026" };
        var week = new Week { Id = 200, SeasonId = 2, WeekNumber = 1, Name = "Semana 1" };

        _mockSyncWeeks.Setup(w => w.GetAsync(200)).ReturnsAsync(week);
        _mockSyncSeasons.Setup(s => s.GetAsync(2)).ReturnsAsync(season);
        _mockSyncLeagues.Setup(l => l.GetAsync(PandascoreLeagueId)).ReturnsAsync(league);

        // Act
        var result = await service.ImportManualJsonAsync(200, "{\"events\":[]}");

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be(MensajeProveedor);
        _mockSyncUow.Verify(u => u.Save(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Dominio: IsPlayoffWeek (H2) ───────────────────────────────────────────

    [Fact]
    public void IsPlayoffWeek_ConProveedorPandaScore_SiempreEsFalso()
    {
        // Arrange: en LoL no hay número fijo de jornadas; aunque la fila traiga WeeksCount = 17,
        // la fase final se decide por Week.Stage.Kind y este método no aplica.
        var league = new League { Provider = "PANDASCORE", WeeksCount = 17 };

        // Act
        var esFaseFinal = league.IsPlayoffWeek(30);

        // Assert
        esFaseFinal.Should().BeFalse();
    }

    [Fact]
    public void IsPlayoffWeek_ConEspnYJornadaPosteriorAlLimite_EsVerdadero()
    {
        // Arrange
        var league = new League { Provider = "ESPN", WeeksCount = 17 };

        // Act
        var esFaseFinal = league.IsPlayoffWeek(18);

        // Assert
        esFaseFinal.Should().BeTrue();
    }

    [Fact]
    public void IsPlayoffWeek_ConEspnYUltimaJornadaRegular_EsFalso()
    {
        // Arrange
        var league = new League { Provider = "ESPN", WeeksCount = 17 };

        // Act
        var esFaseFinal = league.IsPlayoffWeek(17);

        // Assert
        esFaseFinal.Should().BeFalse();
    }

    /// <summary>
    /// Construye el servicio real con colaboradores simulados. La fábrica de HttpClient falla si alguien
    /// intenta crear un cliente: así se demuestra que la guarda no llega a hacer HTTP.
    /// </summary>
    private EspnSyncService CreateSyncService()
    {
        _mockHttpClientFactory
            .Setup(f => f.CreateClient(It.IsAny<string>()))
            .Throws(new InvalidOperationException("Una liga de otro proveedor no debe llamar a ESPN."));

        return new EspnSyncService(
            _mockHttpClientFactory.Object,
            _mockSyncUow.Object,
            new EspnScoreboardParser(),
            _mockSyncLogger.Object,
            new BroadcastRuleEngine());
    }
}
